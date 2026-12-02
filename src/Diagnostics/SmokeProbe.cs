using System.Numerics;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Natives;
using SwiftlyS2.Shared.Players;
using SwiftlyS2.Shared.SchemaDefinitions;
using Vector = SwiftlyS2.Shared.Natives.Vector;

namespace AntiWallHack;

// Test only (awh_smoke_probe spawn|scan): finds where this CS2 build keeps a smoke's private volume (the 240-byte
// header SmokeSnapshotReader reads: start time at +12, voxel storage pointer at +112, centre at +212, frame at +236),
// so the binary whitelist in SmokeCompatibility can be replaced by a check that works on any build. Reads memory
// only; never writes it, and never changes filtering.
public sealed partial class Plugin
{
    private const int ProbeBytes = 12288;
    private const int ProbeChunk = 256;

    private void OnSmokeProbeCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer)
        {
            context.Reply("[AntiWallHack] awh_smoke_probe is a server console command.");
            return;
        }

        try
        {
            if (Argument(context) == "spawn")
                SpawnProbeSmoke();
            else
                ProbeSmokes();
        }
        catch (Exception error)
        {
            Core.Logger.LogWarning(error, "[awh-smoke] probe failed");
        }
    }

    // Emits one smoke grenade, standing still, just above the first alive player.
    private void SpawnProbeSmoke()
    {
        foreach (var player in Core.PlayerManager.GetAllPlayers())
        {
            if (!player.IsValid || player.PlayerPawn is not { IsValid: true } pawn || pawn.Health <= 0)
                continue;

            if (pawn.CBodyComponent?.SceneNode is not { } scene)
                continue;

            Vector origin = scene.AbsOrigin;
            var at = new Vector(origin.X, origin.Y, origin.Z + 40);
            var smoke = Core.Game.EmitSmokeGrenade(at, new QAngle(0, 0, 0), new Vector(0, 0, 0), Team.T, null);
            Core.Logger.LogInformation("[awh-smoke] spawned a smoke above slot {Slot} at ({X:F0} {Y:F0} {Z:F0}), entity {Index}", player.PlayerID, at.X, at.Y, at.Z, smoke?.Index);
            return;
        }

        Core.Logger.LogInformation("[awh-smoke] no alive player to spawn a smoke at");
    }

    private void ProbeSmokes()
    {
        float now = Core.Engine.GlobalVars.CurrentTime;
        float interval = Core.Engine.GlobalVars.IntervalPerTick;
        var memory = new byte[ProbeBytes];
        var readable = new bool[ProbeBytes / ProbeChunk];
        var volume = new SmokeVolume();
        var frame = new byte[SmokeSnapshotReader.FrameBytes];
        int smokes = 0;

        foreach (var smoke in Core.EntitySystem.GetAllEntitiesByClass<CSmokeGrenadeProjectile>())
        {
            if (!smoke.IsValid)
                continue;

            smokes++;
            nint address = smoke.Address;
            Vector det = smoke.SmokeDetonationPos;
            int tickBegin = smoke.SmokeEffectTickBegin;
            float started = tickBegin * interval;
            var centre = new Vector3(det.X, det.Y, det.Z);

            int chunks = 0;
            for (int i = 0; i < readable.Length; i++)
            {
                readable[i] = SmokeMemory.Read(address + i * ProbeChunk, memory.AsSpan(i * ProbeChunk, ProbeChunk));
                if (readable[i]) chunks++;
            }

            Core.Logger.LogInformation("[awh-smoke] entity {Index} did={Did} tick_begin={Tick} start={Start:F3} now={Now:F3} det=({X:F1} {Y:F1} {Z:F1}) readable={Chunks}/{All} chunks",
                smoke.Index, smoke.DidSmokeEffect, tickBegin, started, now, det.X, det.Y, det.Z, chunks, readable.Length);

            if (!smoke.DidSmokeEffect)
                continue;

            Report(address, "upstream", SmokeCompatibility.LinuxVolumeOffset, now, volume, frame, centre);

            // Every place the detonation position appears; a header has its centre at +212.
            int matches = 0;
            for (int p = 0; p + 12 <= ProbeBytes; p += 4)
            {
                if (!readable[p / ProbeChunk] || !readable[(p + 11) / ProbeChunk])
                    continue;

                var v = new Vector3(BitConverter.ToSingle(memory, p), BitConverter.ToSingle(memory, p + 4), BitConverter.ToSingle(memory, p + 8));
                if (!SmokeOcclusion.Finite(v) || Vector3.DistanceSquared(v, centre) > 4096)
                    continue;

                matches++;
                int header = p - 212;
                string near = Vector3.Distance(v, centre).ToString("F2");
                if (header < 0 || header + 240 > ProbeBytes || !readable[header / ProbeChunk] || !readable[(header + 239) / ProbeChunk])
                {
                    Core.Logger.LogInformation("[awh-smoke]   centre-like at +{P} (off {Near}), no room for a header", p, near);
                    continue;
                }

                float hStart = BitConverter.ToSingle(memory, header + 12);
                long hStorage = BitConverter.ToInt64(memory, header + 112);
                int hFrame = BitConverter.ToInt32(memory, header + 236);
                Core.Logger.LogInformation("[awh-smoke]   centre-like at +{P} (off {Near}): header +{H} start={S:F3} storage={Ptr} frame={F}",
                    p, near, header, hStart, hStorage == 0 ? "null" : (hStorage & 7) == 0 ? "aligned" : "odd", hFrame);
                Report(address, $"candidate +{header}", header, now, volume, frame, centre);
            }

            // Floats equal to the start time (the header's +12), to place a header whose centre moved.
            var starts = new List<int>();
            for (int p = 0; p + 4 <= ProbeBytes && starts.Count < 24; p += 4)
            {
                if (readable[p / ProbeChunk] && MathF.Abs(BitConverter.ToSingle(memory, p) - started) < 0.02f)
                    starts.Add(p);
            }

            Core.Logger.LogInformation("[awh-smoke]   centre-like places={Matches}; start-time floats at {Starts}", matches, string.Join(",", starts.Select(s => "+" + s)));
        }

        Core.Logger.LogInformation("[awh-smoke] probe done: {Smokes} smoke projectiles", smokes);
    }

    private void Report(nint address, string label, int offset, float now, SmokeVolume volume, byte[] frame, Vector3 centre)
    {
        if (!SmokeSnapshotReader.Read(address, offset, now, volume, frame))
        {
            Core.Logger.LogInformation("[awh-smoke]   {Label} (+{Offset}): rejected by SmokeSnapshotReader", label, offset);
            return;
        }

        int dense = 0, opaque = 0, both = 0, opaqueOnly = 0, denseOnly = 0;
        float max = 0, sum = 0;
        for (int i = 0; i < volume.Density.Length; i++)
        {
            float d = volume.Density[i];
            bool o = (volume.Opaque[i >> 3] & (1 << (i & 7))) != 0;
            if (d > 0) { dense++; sum += d; max = MathF.Max(max, d); }
            if (o) opaque++;
            if (o && d > 0) both++; else if (o) opaqueOnly++; else if (d > 0) denseOnly++;
        }

        Core.Logger.LogInformation("[awh-smoke]   {Label} (+{Offset}): ok age={Age:F2} centre_off={Off:F2} dense_cells={Dense} max={Max:F1} sum={Sum:F0} opaque_bits={Opaque} both={Both} opaque_only={OpaqueOnly} dense_only={DenseOnly}",
            label, offset, volume.Age, Vector3.Distance(volume.Center, centre), dense, max, sum, opaque, both, opaqueOnly, denseOnly);
    }
}
