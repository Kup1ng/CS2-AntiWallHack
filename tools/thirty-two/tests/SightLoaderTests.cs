using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SightLoaderTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("sight").FullName;
    private readonly List<string> log = [];
    private long now;

    private string Trees => Path.Combine(root, "sight");

    public SightLoaderTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "maps"));
        Directory.CreateDirectory(Trees);
        Archive("one", 1);
        Archive("two", 2);
    }

    private void Archive(string map, int seed)
    {
        var bytes = new byte[100000];
        new Random(seed).NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(root, "maps", map + ".vpk"), bytes);
    }

    private void Bake(string map, string from)
    {
        using var tree = new SightTree(new World().Box(new(0, 0, 0), new(10, 10, 10)).Faces);
        tree.Save(Path.Combine(Trees, map + SightTree.Extension), SightSource.Of(Path.Combine(root, "maps", from + ".vpk")));
    }

    private SightLoader Make(bool wanted = true, Action<SightTree, CancellationToken>? warm = null) => new(root, Trees, wanted, log.Add, warm ?? ((_, _) => { }));

    // As the game does: a look on every tick, the clock running fast.
    private void Run(SightLoader loader, Func<bool> until)
    {
        for (int i = 0; i < 2000 && !until(); i++, Thread.Sleep(5))
            loader.Tick(now += 1000);

        Assert.True(until());
    }

    [Fact]
    public void A_map_with_a_tree_says_so_once()
    {
        Bake("one", "one");
        using var loader = Make();
        loader.ChangeMap("one");
        Run(loader, () => loader.Current != null);

        for (int i = 0; i < 20; i++)
            loader.Tick(now += 6000);

        Assert.Equal(["[AntiWallHack] Sight tree active for one"], log);
        Assert.Equal("", loader.Reason);
    }

    [Fact]
    public void Without_a_tree_it_says_why_once_and_picks_one_up_that_comes_later()
    {
        using var loader = Make();
        loader.ChangeMap("one");

        for (int i = 0; i < 20; i++)
            loader.Tick(now += 6000);

        Assert.Equal(["[AntiWallHack] No sight tree for one: there is none on this machine; the older check is used"], log);
        Bake("one", "one");
        Run(loader, () => loader.Current != null);
        Assert.Equal("[AntiWallHack] Sight tree active for one", log[^1]);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void A_tree_of_another_version_of_the_map_is_refused_and_the_right_one_taken()
    {
        Bake("one", "two");
        using var loader = Make();
        loader.ChangeMap("one");
        Run(loader, () => log.Count == 1);
        Assert.Equal("[AntiWallHack] No sight tree for one: the map has changed since it was made; the older check is used", log[0]);
        Assert.Null(loader.Current);
        File.SetLastWriteTimeUtc(Path.Combine(Trees, "one" + SightTree.Extension), DateTime.UtcNow.AddHours(-1));
        Bake("one", "one");
        Run(loader, () => loader.Current != null);
    }

    [Fact]
    public void Turned_off_it_opens_nothing()
    {
        Bake("one", "one");
        using var loader = Make(wanted: false);
        loader.ChangeMap("one");

        for (int i = 0; i < 50; i++, Thread.Sleep(2))
            loader.Tick(now += 6000);

        Assert.Null(loader.Current);
        Assert.Equal(["[AntiWallHack] No sight tree for one: the setting SightTree is off; the older check is used"], log);
    }

    [Fact]
    public void After_the_audit_refused_a_tree_the_map_goes_on_without_and_the_next_map_starts_afresh()
    {
        Bake("one", "one");
        Bake("two", "two");
        using var loader = Make();
        loader.ChangeMap("one");
        Run(loader, () => loader.Current != null);
        loader.Refuse("the engine disagrees");
        Assert.Null(loader.Current);

        for (int i = 0; i < 50; i++, Thread.Sleep(2))
            loader.Tick(now += 6000);

        Assert.Null(loader.Current);
        Assert.Equal("[AntiWallHack] No sight tree for one: the engine disagrees; the older check is used", log[^1]);
        loader.ChangeMap("two");
        Run(loader, () => loader.Current != null);
        Assert.Equal("[AntiWallHack] Sight tree active for two", log[^1]);
    }

    [Fact]
    public void A_tree_that_is_ready_after_its_map_is_over_is_not_used()
    {
        Bake("one", "one");
        using var going = new ManualResetEventSlim();
        using var let = new ManualResetEventSlim();
        SightTree? first = null;
        using var loader = Make(warm: (tree, _) =>
        {
            first ??= tree;
            going.Set();
            let.Wait();
        });
        loader.ChangeMap("one");
        loader.Tick(now += 6000);
        going.Wait();
        loader.ChangeMap("two");
        let.Set();
        Run(loader, () => log.Count == 1);
        Assert.Null(loader.Current);
        Assert.StartsWith("[AntiWallHack] No sight tree for two: ", log[0]);
    }

    [Fact]
    public void The_warm_up_runs_on_any_tree()
    {
        using var tree = new SightTree(World.Clutter(200, 5).Faces);
        SightWarmUp.Run(tree, default);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
