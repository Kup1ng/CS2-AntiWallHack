using System.Numerics;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

internal sealed partial class SmokeManager
{
    private readonly ISwiftlyCore core;
    private readonly Config settings;
    private readonly SmokeVolume?[] volumes = new SmokeVolume?[32];
    private readonly byte[] frameBuffer = new byte[SmokeSnapshotReader.FrameBytes];
    private readonly List<(Vector3 Center, float Time)> explosions = [];
    private bool available;
    private bool captured;
    private int count;
    private int cellBudget;
    private float now;
    private float disabledUntil;
    private float previousTime;
    private int unmatched;
    // Fork: 0 until the first smoke, then 1 when the schema anchors match the volume offset, -1 when they do not.
    private int layout;

    public SmokeManager(ISwiftlyCore core, Config settings)
    {
        this.core = core;
        this.settings = settings;

        if (!settings.SmokeOcclusion) 
            return;

        string reason;

        try
        {
            nint address = core.Memory.GetVTableAddress("server", "CSource2GameEntities") ?? 0;
            available = SmokeCompatibility.Verify(address, out reason);
        }
        catch (Exception e) { available = false; reason = e.Message; }
        
        if (!available)
            core.Logger.LogInformation("Smoke filtering disabled: {Reason}.", reason);
        else
            core.Logger.LogInformation("Smoke filtering on: {Reason}.", reason);
    }

    public void BeginTick()
    {
        captured = false;
        count = 0;
        // Separate fixed ceiling for voxel work, uncertainty always reveals.
        cellBudget = 262144;
    }

    public void OnExplosion(Vector3 center, float time)
    {
        if (!available || !SmokeOcclusion.Finite(center) || !float.IsFinite(time)) 
            return;

        if (explosions.Count >= 64) { explosions.Clear(); disabledUntil = time + 3; }
        explosions.Add((center, time));
        captured = false;
    }

    private void Capture()
    {
        long timed = Perf.Start();
        try { CaptureVolumes(); }
        finally { Perf.Stop(PerfSection.SmokeCapture, timed, PerfCounter.SmokeVolumes, count); }
    }

    private void CaptureVolumes()
    {
        captured = true;
        count = 0;
        now = core.Engine.GlobalVars.CurrentTime;

        if (!float.IsFinite(now)) 
            return;

        if (now < previousTime) { explosions.Clear(); disabledUntil = 0; unmatched = 0; }
        previousTime = now;

        if (now < disabledUntil) 
            return;

        explosions.RemoveAll(e => now - e.Time > 3 || now < e.Time);
        try
        {
            foreach (var entity in core.EntitySystem.GetAllEntitiesByClass<CSmokeGrenadeProjectile>())
            {
                if (!entity.IsValid || !entity.DidSmokeEffect) 
                    continue;

                if (count == volumes.Length) 
                { 
                    count = 0; 
                    return; 
                }

                int volumeOffset = OperatingSystem.IsWindows() ? SmokeCompatibility.WindowsVolumeOffset : SmokeCompatibility.LinuxVolumeOffset;

                if (layout == 0)
                {
                    layout = SmokeCompatibility.LayoutMatches(entity, volumeOffset, out string detail) ? 1 : -1;

                    if (layout < 0)
                    {
                        Disable($"smoke layout moved: {detail}");
                        return;
                    }

                    core.Logger.LogInformation("Smoke layout matches this CS2 build: {Detail}.", detail);
                }

                var volume = volumes[count] ??= new SmokeVolume();
                var detonation = entity.SmokeDetonationPos;
                // CS2 runs 64 ticks per second. SwiftlyS2's GlobalVars.IntervalPerTick is not used: on build 2000951 it
                // read 0 on one tick and 0.0995 on another.
                float started = entity.SmokeEffectTickBegin / 64f;
                var read = SmokeSnapshotReader.Read(entity.Address, volumeOffset, now, new Vector3(detonation.X, detonation.Y, detonation.Z), started, volume, frameBuffer);

                if (read == SmokeRead.NotThisSmoke)
                {
                    // Fork: this smoke hides nobody (fail-open), the others still count.
                    // Below 0.6 s a smoke's AgeScale is 0, so it could not block anything yet; its first tick (density
                    // still empty beside the opaque mask) is not worth a warning.
                    if (unmatched < 3 && now - started >= 0.6f)
                    {
                        unmatched++;
                        core.Logger.LogWarning("Smoke at ({X:F0} {Y:F0} {Z:F0}) not used this tick: its volume data failed the {Check} check (start {Start:F3}, now {Now:F3}).", detonation.X, detonation.Y, detonation.Z, SmokeSnapshotReader.LastMismatch, started, now);
                    }

                    continue;
                }

                if (read != SmokeRead.Ok)
                {
                    Disable("invalid or unreadable smoke snapshot"); 
                    return;
                }
                // Preserve HE openings across player death/spawn resets.
                if (!explosions.Any(e => SmokeOcclusion.ClearedByExplosion(volume, e.Center, e.Time, now)))
                {
                    SmokeOcclusion.Prepare(volume);
                    count++;
                }
            }
        }
        catch (Exception e) { Disable(e.Message); }
    }

    private void Disable(string reason)
    {
        count = 0; available = false;
        core.Logger.LogWarning("Smoke filtering disabled until plugin reload: {Reason}. Wall filtering continues.", reason);
    }

    public bool IsBlocked(Vector3 start, Vector3 end, float prediction)
    {
        if (!available || !settings.SmokeOcclusion || !float.IsFinite(prediction)) return false;
        if (!captured) Capture();
        Perf.Count(PerfCounter.SmokeLines);
        if (SmokeCheck.Recording) SmokeCheck.Record(start, end, prediction);
        long line = Perf.StartFine();
        try { return IsBlockedLine(start, end, prediction); }
        finally { Perf.Stop(PerfSection.SmokeLine, line); }
    }

    /// <summary>Test only (awh_smoke_probe replay): IsBlockedLine on the volumes captured last, with the cell budget kept.</summary>
    internal bool ReplayLine(Vector3 start, Vector3 end, float prediction)
    {
        int saved = cellBudget;
        cellBudget = int.MaxValue;
        try { return IsBlockedLine(start, end, prediction); }
        finally { cellBudget = saved; }
    }

    /// <summary>Test only: the volumes captured last (awh_smoke_probe replay).</summary>
    internal int CapturedVolumes => count;

    /// <summary>Test only: one of the volumes captured last (awh_smoke_probe replay).</summary>
    internal SmokeVolume CapturedVolume(int index) => volumes[index]!;

    private bool IsBlockedLine(Vector3 start, Vector3 end, float prediction)
    {
        float total = 0;

        for (int i = 0; i < count; i++)
        {
            var volume = volumes[i]!;

            if (!SmokeOcclusion.ClipFast(volume.Center, start, end - start, out _, out _)) 
                continue;

            if (cellBudget < 128) 
                return false;

            cellBudget -= 128;

            long walked = Perf.StartFine();
            float contribution = SmokeOcclusion.Contribution(volume, start, end, prediction);
            Perf.Stop(PerfSection.SmokeWalk, walked, PerfCounter.SmokeWalks, 1);

            if (SmokeCheck.On)
                SmokeCheck.Compare(core, volume, start, end, prediction, contribution);

            total += contribution;

            if (total >= 0.2f) 
                return true;
        }
        
        return false;
    }
}

