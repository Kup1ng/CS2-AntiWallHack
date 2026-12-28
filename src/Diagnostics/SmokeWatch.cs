using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

/// <summary>
/// Test only (<c>awh_smoke_probe watch on|off</c>): how fast a smoke really changes. On every tick it reads the oldest
/// living smoke out of the game and compares it with what it was 1, 2, 4 and 8 ticks before: how many cells that would
/// have stopped a line no longer would, and whether its header tells of every change. One line a second. A copy of a smoke
/// is used for as long as the header stays the same, and this is what shows that it may be.
/// </summary>
internal sealed class SmokeWatch(ISwiftlyCore core)
{
    private static readonly int[] Back = [1, 2, 4, 8];

    /// <summary>The watch that runs now; null when it is off.</summary>
    public static SmokeWatch? Current;

    private readonly byte[] frame = new byte[SmokeSnapshotReader.FrameBytes];
    private readonly byte[] header = new byte[240], before = new byte[240];
    private readonly SmokeVolume volume = new();
    private readonly float[][] history = Enumerable.Range(0, 9).Select(_ => new float[32768]).ToArray();
    private readonly int[] opened = new int[Back.Length], most = new int[Back.Length];
    private readonly HashSet<int> places = [];
    private nint smoke;
    private int seen, heads, flips, changed, silent, shots;

    /// <summary>Looks once; called on every tick.</summary>
    public void Tick()
    {
        CSmokeGrenadeProjectile? oldest = null;

        foreach (var entity in core.EntitySystem.GetAllEntitiesByClass<CSmokeGrenadeProjectile>())
            if (entity.IsValid && entity.DidSmokeEffect && (oldest == null || entity.SmokeEffectTickBegin < oldest.SmokeEffectTickBegin))
                oldest = entity;

        if (oldest == null)
            return;

        if (oldest.Address != smoke)
            (smoke, seen) = (oldest.Address, 0);

        float now = core.Engine.GlobalVars.CurrentTime, started = oldest.SmokeEffectTickBegin / 64f;
        var at = oldest.SmokeDetonationPos;
        int offset = OperatingSystem.IsWindows() ? SmokeCompatibility.WindowsVolumeOffset : SmokeCompatibility.LinuxVolumeOffset;

        if (SmokeSnapshotReader.Read(oldest.Address, offset, now, new Vector3(at.X, at.Y, at.Z), started, volume, frame) != SmokeRead.Ok || !SmokeMemory.Read(oldest.Address + offset, header))
            return;

        SmokeOcclusion.Prepare(volume);
        var cells = history[seen % 9];
        volume.Cell.CopyTo(cells, 0);

        if (seen > 0)
        {
            bool head = false;

            for (int i = 0; i < header.Length; i++)
                if (header[i] != before[i])
                {
                    places.Add(i & ~3);
                    head = true;
                }

            heads += head ? 1 : 0;
            flips += BitConverter.ToInt32(header, 236) != BitConverter.ToInt32(before, 236) ? 1 : 0;
            bool other = !cells.AsSpan().SequenceEqual(history[(seen + 8) % 9]);
            changed += other ? 1 : 0;
            silent += other && !head ? 1 : 0;
        }

        header.CopyTo(before, 0);

        for (int b = 0; b < Back.Length; b++)
        {
            if (seen < Back[b])
                continue;

            var then = history[(seen + 9 - Back[b]) % 9];
            int open = 0;

            for (int i = 0; i < cells.Length; i++)
                open += then[i] >= 0.8f && cells[i] < 0.8f ? 1 : 0;

            opened[b] += open;
            most[b] = Math.Max(most[b], open);
        }

        foreach (var player in core.PlayerManager.GetAllPlayers())
            if (player.IsValid && player.PlayerPawn is { IsValid: true, ShotsFired: > 0 })
                shots++;

        if (++seen % 64 != 0)
            return;

        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"[awh-smoke] watch age={volume.Age:F1} stopping={cells.Count(c => c >= 0.8f)} in 64 ticks: header changed {heads} (at {string.Join(' ', places.Order())}), frame flipped {flips}, cells changed {changed}, without the header {silent}, shooting {shots}; opened after");

        for (int b = 0; b < Back.Length; b++)
            line.Append(CultureInfo.InvariantCulture, $" {Back[b]}: {opened[b] / 64f:F1}/{most[b]}");

        core.Logger.LogInformation("{Message}", line.ToString());
        (heads, flips, changed, silent, shots) = (0, 0, 0, 0, 0);
        places.Clear();
        Array.Clear(opened);
        Array.Clear(most);
    }
}
