using AntiWallHack.Sight;

namespace AntiWallHack;

/// <summary>
/// Looks for the sight tree of the map being played (<c>sight/&lt;map&gt;.awsight</c> beside the plugin, made by
/// tools/bake), opens it on a thread of its own and hands it to the game thread. Everything public here is for the game
/// thread only; the worker touches nothing but files and the tree nobody else knows yet. A tree that appears while the
/// map is running is picked up within seconds.
/// </summary>
internal sealed class SightLoader : IDisposable
{
    private const long PollMilliseconds = 5000;

    private readonly string root, directory;
    private readonly bool wanted;
    private readonly Action<string> log;
    private readonly Action<SightTree, CancellationToken> warm;
    private CancellationTokenSource? cancellation;
    private Task<SightTree>? pending;
    private string map = "", told = "";
    private long generation, loadingGeneration, nextPoll;
    private (long Size, DateTime Time)? seen;
    private bool refused;

    /// <summary>The tree in use; null while the older check is.</summary>
    public SightTree? Current { get; private set; }

    /// <summary>Why there is no tree, for <c>awh_sight</c>; empty when there is one.</summary>
    public string Reason => Current != null ? "" : told.Length != 0 ? told : "still loading";

    /// <summary>Makes a loader.</summary>
    /// <param name="root">The game's csgo folder.</param>
    /// <param name="directory">The folder of the trees.</param>
    /// <param name="wanted">False when the setting SightTree is off: then nothing is ever opened.</param>
    /// <param name="log">Writes one line to the server's log.</param>
    /// <param name="warm">Runs on the worker with a tree nobody uses yet, to have the code compiled before a tick needs it.</param>
    public SightLoader(string root, string directory, bool wanted, Action<string> log, Action<SightTree, CancellationToken> warm)
    {
        this.root = root;
        this.directory = directory;
        this.wanted = wanted;
        this.log = log;
        this.warm = warm;
    }

    /// <summary>Another map, or none. Whoever used <see cref="Current"/> must have let go of it.</summary>
    public void ChangeMap(string identity)
    {
        cancellation?.Cancel();
        generation++;
        map = identity;
        told = "";
        seen = null;
        refused = false;
        nextPoll = 0;
        Drop();
    }

    /// <summary>
    /// The map goes on without its tree, by today's older check (the live audit found the engine to disagree with it).
    /// Whoever used <see cref="Current"/> must have let go of it.
    /// </summary>
    public void Refuse(string reason)
    {
        refused = true;
        Drop();
        Missing(reason);
    }

    /// <summary>Takes a finished tree in and starts looking for one. <see cref="Current"/> changes only here, from null.</summary>
    public void Tick(long now)
    {
        if (pending is { IsCompleted: true })
            Finish();

        if (map.Length == 0 || Current != null || pending != null || refused || now < nextPoll)
            return;

        nextPoll = now + PollMilliseconds;

        if (!wanted)
        {
            Missing("the setting SightTree is off");
            refused = true;
            return;
        }

        var file = new FileInfo(Path.Combine(directory, map + SightTree.Extension));

        if (!file.Exists)
        {
            seen = null;
            Missing("there is none on this machine");
            return;
        }

        // A file that was refused is not read again before it is another one.
        if (seen == (file.Length, file.LastWriteTimeUtc))
            return;

        seen = (file.Length, file.LastWriteTimeUtc);
        loadingGeneration = generation;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        string identity = map, path = file.FullName;
        int gameCpu = WorkerAffinity.CaptureGameCpu();
        pending = Task.Factory.StartNew(() => Load(identity, path, gameCpu, token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private SightTree Load(string identity, string path, int gameCpu, CancellationToken token)
    {
        WorkerAffinity.ApplyToWorker(gameCpu);

        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        }
        catch (Exception)
        {
            // Only a kindness to the game thread, which the worker's CPU already keeps away from.
        }

        var tree = SightTree.Open(path, SightSource.Of(MapIdentity.Archive(root, identity, token), token), token);

        try
        {
            warm(tree, token);
            token.ThrowIfCancellationRequested();
            return tree;
        }
        catch
        {
            tree.Dispose();
            throw;
        }
    }

    private void Finish()
    {
        var task = pending!;
        pending = null;
        cancellation?.Dispose();
        cancellation = null;

        if (loadingGeneration != generation || refused)
        {
            // For a map that is over.
            if (task.IsCompletedSuccessfully)
                task.Result.Dispose();

            _ = task.Exception;
            nextPoll = 0;
            return;
        }

        if (!task.IsCompletedSuccessfully)
        {
            Missing(task.Exception?.GetBaseException().Message ?? "its loading was stopped");
            return;
        }

        Current = task.Result;
        told = "";
        log($"[AntiWallHack] Sight tree active for {map}");
    }

    // The line the machine's state page reads: at every map start one of the two, and again only when that changes.
    private void Missing(string reason)
    {
        if (told == reason)
            return;

        told = reason;
        log($"[AntiWallHack] No sight tree for {map}: {reason}; the older check is used");
    }

    private void Drop()
    {
        Current?.Dispose();
        Current = null;
    }

    /// <summary>Stops the worker, waits for it and lets go of the tree.</summary>
    public void Dispose()
    {
        cancellation?.Cancel();

        try
        {
            pending?.GetAwaiter().GetResult().Dispose();
        }
        catch (Exception)
        {
            // Cancelled or failed: there is nothing to let go of.
        }

        pending = null;
        cancellation?.Dispose();
        cancellation = null;
        Drop();
    }
}
