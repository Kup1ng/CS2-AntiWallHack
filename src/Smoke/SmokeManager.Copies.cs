using System.Numerics;
using AntiWallHack.Sight;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

/// <summary>
/// The smokes for the sight tree. Reading one out of the game costs far more than asking about it, so a smoke is read
/// only while a line that no wall stops runs from one living player to an opponent through it, a few of them on each
/// tick, and a copy is used for a few ticks when nothing disturbs the smoke. A smoke without a copy hides nobody.
/// </summary>
internal sealed partial class SmokeManager
{
    // Copies made in one tick, and for how many ticks a smoke counts as wanted after a line last ran through it.
    private const int CopiesPerTick = 2, WantedTicks = 8;

    // How old a copy may be, of a smoke nobody disturbs and of one that is being torn open, and from what age on a new one
    // is made in time.
    private const int CalmTicks = 8, TornTicks = 0, RenewTicks = 4;

    // A smoke whose data failed a check is tried again after so many ticks.
    private const int RetryTicks = 16;

    private const long Never = long.MinValue / 2;

    private sealed class Copy
    {
        public readonly SmokeVolume Volume = new();
        public CSmokeGrenadeProjectile? Entity;
        public nint Address;
        public Vector3 Center;
        public float Started;
        public int Begin, Number;
        public long Taken, Wanted, TornUntil, NotBefore;
        public bool Alive;
    }

    private readonly List<Copy> copies = [];

    /// <summary>Smokes read out of the game on this tick, and those that can hide somebody on it.</summary>
    public (int Read, int Usable) Copied { get; private set; }

    /// <summary>Takes in a tick's smokes and reads those that stood in a line of sight lately.</summary>
    public void Follow(int tick, List<CSmokeGrenadeProjectile> smokes, SmokeWalls walls)
    {
        foreach (var copy in copies)
        {
            if (copy.Number >= 0 && walls.Wanted(copy.Number))
                copy.Wanted = tick;

            (copy.Number, copy.Alive) = (-1, false);
        }

        walls.BeginTick();
        Copied = default;

        if (!available || !settings.SmokeOcclusion || !Clock())
            return;

        long timed = Perf.Start();
        int read = 0, usable = 0;

        try
        {
            Match(smokes);

            while (read < CopiesPerTick && Next(tick) is { } copy)
            {
                read++;

                if (!Take(copy, tick))
                    return;
            }

            foreach (var copy in copies)
            {
                if (!copy.Alive || Cleared(copy))
                    continue;

                bool fresh = Fresh(copy, tick);
                usable += fresh ? 1 : 0;
                copy.Number = walls.Add(copy.Center, now - copy.Started, fresh ? copy.Volume : null);
            }
        }
        catch (Exception e)
        {
            Disable(e.Message);
            walls.BeginTick();
        }
        finally
        {
            Copied = (read, usable);
            Perf.Stop(PerfSection.SmokeCapture, timed, PerfCounter.SmokeVolumes, read);
        }
    }

    // This tick's time, and the explosions that still clear a smoke; false while smoke hides nobody.
    private bool Clock()
    {
        now = core.Engine.GlobalVars.CurrentTime;

        if (!float.IsFinite(now))
            return false;

        if (now < previousTime)
        {
            explosions.Clear();
            disabledUntil = 0;
        }

        previousTime = now;

        if (now < disabledUntil)
            return false;

        for (int i = explosions.Count - 1; i >= 0; i--)
            if (now - explosions[i].Time > 3 || now < explosions[i].Time)
                explosions.RemoveAt(i);

        return true;
    }

    // Gives every smoke that has gone off its copy; the memory of one that is over goes to the next.
    private void Match(List<CSmokeGrenadeProjectile> smokes)
    {
        bool missing = false;

        foreach (var smoke in smokes)
        {
            if (!smoke.IsValid || !smoke.DidSmokeEffect)
                continue;

            var copy = Of(smoke.Address, smoke.SmokeEffectTickBegin);
            missing |= copy == null;

            if (copy != null)
                copy.Alive = true;
        }

        foreach (var copy in copies)
            if (!copy.Alive)
                (copy.Entity, copy.Address) = (null, 0);

        if (!missing)
            return;

        foreach (var smoke in smokes)
        {
            if (!smoke.IsValid || !smoke.DidSmokeEffect || Of(smoke.Address, smoke.SmokeEffectTickBegin) != null)
                continue;

            var copy = copies.Find(static c => c.Address == 0);

            if (copy == null)
            {
                if (copies.Count == volumes.Length)
                    return;

                copies.Add(copy = new Copy());
            }

            var at = smoke.SmokeDetonationPos;
            (copy.Entity, copy.Address, copy.Begin) = (smoke, smoke.Address, smoke.SmokeEffectTickBegin);
            // CS2 runs 64 ticks a second; see CaptureVolumes for why that is not read from the engine.
            (copy.Center, copy.Started) = (new Vector3(at.X, at.Y, at.Z), copy.Begin / 64f);
            copy.Taken = copy.Wanted = copy.TornUntil = copy.NotBefore = Never;
            (copy.Alive, copy.Number) = (true, -1);
        }
    }

    private Copy? Of(nint address, int begin)
    {
        foreach (var copy in copies)
            if (copy.Address == address && copy.Begin == begin)
                return copy;

        return null;
    }

    private static bool Fresh(Copy copy, int tick) => tick - copy.Taken <= (tick < copy.TornUntil ? TornTicks : CalmTicks);

    // The wanted smoke whose copy is the oldest, or none when all copies are new enough.
    private Copy? Next(int tick)
    {
        Copy? best = null;

        foreach (var copy in copies)
        {
            if (!copy.Alive || tick - copy.Wanted > WantedTicks || tick < copy.NotBefore || tick - copy.Taken < (tick < copy.TornUntil ? 1 : RenewTicks))
                continue;

            // Too young or too old to hide anybody.
            if (SmokeOcclusion.AgeScale(now - copy.Started + 0.3f) <= 0 || Cleared(copy))
                continue;

            if (best == null || copy.Taken < best.Taken)
                best = copy;
        }

        return best;
    }

    private bool Cleared(Copy copy)
    {
        foreach (var (center, time) in explosions)
            if (SmokeOcclusion.ClearedByExplosion(copy.Center, copy.Started, center, time, now))
                return true;

        return false;
    }

    // Reads one smoke; false when smoke filtering had to be turned off.
    private bool Take(Copy copy, int tick)
    {
        var entity = copy.Entity!;
        int offset = OperatingSystem.IsWindows() ? SmokeCompatibility.WindowsVolumeOffset : SmokeCompatibility.LinuxVolumeOffset;

        if (!LayoutHolds(entity, offset))
            return false;

        var read = SmokeSnapshotReader.Read(copy.Address, offset, now, copy.Center, copy.Started, copy.Volume, frameBuffer, cells: true);

        if (read == SmokeRead.Ok)
        {
            copy.Taken = tick;
            return true;
        }

        if (read != SmokeRead.NotThisSmoke)
        {
            Disable("invalid or unreadable smoke snapshot");
            return false;
        }

        (copy.Taken, copy.NotBefore) = (Never, tick + RetryTicks);
        Unmatched(copy.Center, copy.Started);
        return true;
    }
}
