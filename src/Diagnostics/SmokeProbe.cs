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
            var args = context.Args.Select(a => a.Trim().Trim('"').ToLowerInvariant()).ToArray();

            switch (args.Length > 0 ? args[0] : "")
            {
                case "spawn":
                    SpawnProbeSmoke();
                    break;
                case "check" when args.Length > 1 && args[1] == "on":
                    SmokeCheck.Reset();
                    SmokeCheck.On = true;
                    Core.Logger.LogInformation("[awh-smoke] check on: every smoke walk is compared with upstream's");
                    break;
                case "check" when args.Length > 1 && args[1] == "off":
                    SmokeCheck.On = false;
                    Core.Logger.LogInformation("[awh-smoke] check off: walks={Calls} mismatches={Mismatches}", SmokeCheck.Calls, SmokeCheck.Mismatches);
                    break;
                case "check":
                    Core.Logger.LogInformation("[awh-smoke] check {On}: walks={Calls} mismatches={Mismatches}", SmokeCheck.On ? "on" : "off", SmokeCheck.Calls, SmokeCheck.Mismatches);
                    break;
                case "watch":
                    SmokeWatch.Current = args.Length > 1 && args[1] == "on" ? new SmokeWatch(Core) : null;
                    break;
                case "record":
                    SmokeCheck.Recorded = 0;
                    SmokeCheck.Recording = true;
                    Core.Logger.LogInformation("[awh-smoke] record on: the next {Lines} smoke lines are kept", SmokeCheck.RecordedStart.Length);
                    break;
                case "replay":
                    ReplaySmokeLines();
                    break;
                case "bench":
                    BenchSmokes(args.Length > 1 && int.TryParse(args[1], out int benchLines) ? Math.Clamp(benchLines, 1, 1000000) : 100000);
                    break;
                case "sweep":
                    SweepSmokes(args.Length > 1 && int.TryParse(args[1], out int lines) ? Math.Clamp(lines, 1, 1000000) : 200000);
                    break;
                default:
                    ProbeSmokes();
                    break;
            }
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
            float started = tickBegin / 64f;
            Core.Logger.LogInformation("[awh-smoke] GlobalVars.IntervalPerTick reads {Interval} (not used)", interval);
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

            bool anchors = SmokeCompatibility.LayoutMatches(smoke, SmokeCompatibility.LinuxVolumeOffset, out string layoutDetail);
            Core.Logger.LogInformation("[awh-smoke]   layout anchors {Ok}: {Detail}", anchors ? "match" : "DO NOT match", layoutDetail);
            Report(address, "upstream", SmokeCompatibility.LinuxVolumeOffset, now, tickBegin / 64f, volume, frame, centre);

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
                Report(address, $"candidate +{header}", header, now, tickBegin / 64f, volume, frame, centre);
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

    private void Report(nint address, string label, int offset, float now, float expectedStart, SmokeVolume volume, byte[] frame, Vector3 centre)
    {
        var read = SmokeSnapshotReader.Read(address, offset, now, centre, expectedStart, volume, frame);
        if (read != SmokeRead.Ok)
        {
            Core.Logger.LogInformation("[awh-smoke]   {Label} (+{Offset}): rejected by SmokeSnapshotReader ({Read}, {Check})", label, offset, read, SmokeSnapshotReader.LastMismatch);
            return;
        }

        SmokeOcclusion.Prepare(volume);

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

        // Where the cells are, in 20-unit cells from the grid's centre (16, 16, 16): a real smoke is a blob around it.
        double denseRadius = 0, opaqueRadius = 0;
        int zLow = 32, zHigh = -1;
        for (int x = 0; x < 32; x++)
            for (int y = 0; y < 32; y++)
                for (int z = 0; z < 32; z++)
                {
                    int i = SmokeOcclusion.Morton(x, y, z);
                    double r = Math.Sqrt((x - 15.5) * (x - 15.5) + (y - 15.5) * (y - 15.5) + (z - 15.5) * (z - 15.5));
                    bool o = (volume.Opaque[i >> 3] & (1 << (i & 7))) != 0;
                    if (volume.Density[i] > 0) { denseRadius += r; zLow = Math.Min(zLow, z); zHigh = Math.Max(zHigh, z); }
                    if (o) { opaqueRadius += r; zLow = Math.Min(zLow, z); zHigh = Math.Max(zHigh, z); }
                }

        Core.Logger.LogInformation("[awh-smoke]   cells: dense mean radius {D:F1}, opaque mean radius {O:F1}, z cells {Low}..{High}",
            dense > 0 ? denseRadius / dense : 0, opaque > 0 ? opaqueRadius / opaque : 0, zLow, zHigh);

        // Sight lines at eye height through and beside the smoke, as the filter would test them (advance 0).
        var c = volume.Center;
        (string Name, Vector3 From, Vector3 To)[] lines =
        [
            ("through x", c + new Vector3(-400, 0, 40), c + new Vector3(400, 0, 40)),
            ("through y", c + new Vector3(0, -400, 40), c + new Vector3(0, 400, 40)),
            ("beside 100", c + new Vector3(-400, 100, 40), c + new Vector3(400, 100, 40)),
            ("beside 200", c + new Vector3(-400, 200, 40), c + new Vector3(400, 200, 40)),
            ("beside 300", c + new Vector3(-400, 300, 40), c + new Vector3(400, 300, 40)),
            ("above 250", c + new Vector3(-400, 0, 250), c + new Vector3(400, 0, 250)),
        ];

        foreach (var line in lines)
        {
            float contribution = SmokeOcclusion.Contribution(volume, line.From, line.To, 0);
            float upstream = SmokeOcclusion.ContributionUpstream(volume, line.From, line.To, 0);
            Core.Logger.LogInformation("[awh-smoke]   line {Name}: contribution {C:F2} (upstream {U:F2}) -> {Verdict}", line.Name, contribution, upstream, contribution >= 0.2f ? "blocked" : "clear");
        }
    }

    // Every live smoke: `lines` deterministic pseudo-random sight lines through and around its 640-unit box (ends up to
    // 500 units outside it, some vertical or axis-parallel, some from 5000 units to 1e8 away, advances 0 to 0.5 s),
    // each walked by the fast and by upstream's Contribution; the two floats must be bit-identical. Also times both walks.
    private void SweepSmokes(int lines)
    {
        float now = Core.Engine.GlobalVars.CurrentTime;
        var volume = new SmokeVolume();
        var frame = new byte[SmokeSnapshotReader.FrameBytes];
        int smokes = 0;

        foreach (var smoke in Core.EntitySystem.GetAllEntitiesByClass<CSmokeGrenadeProjectile>())
        {
            if (!smoke.IsValid || !smoke.DidSmokeEffect)
                continue;

            Vector det = smoke.SmokeDetonationPos;
            var centre = new Vector3(det.X, det.Y, det.Z);

            if (SmokeSnapshotReader.Read(smoke.Address, SmokeCompatibility.LinuxVolumeOffset, now, centre, smoke.SmokeEffectTickBegin / 64f, volume, frame) != SmokeRead.Ok)
                continue;

            smokes++;
            SmokeOcclusion.Prepare(volume);
            var random = new Random(12345 + smokes);
            long mismatches = 0, blocked = 0, nonzero = 0;
            long fastTicks = 0, upstreamTicks = 0;
            Vector3 Point() => volume.Center + new Vector3(random.NextSingle() * 1640 - 820, random.NextSingle() * 1640 - 820, random.NextSingle() * 1640 - 820);

            for (int i = 0; i < lines; i++)
            {
                Vector3 a = Point(), b = Point();
                switch (i % 8)
                {
                    case 5: b = new Vector3(a.X, a.Y, b.Z); break;
                    case 6: b = new Vector3(b.X, a.Y, a.Z); break;
                    case 7: b = new Vector3(a.X, b.Y, a.Z); break;
                }

                // Long lines ending near the box: from 5000 to 60000 units away (the box shortcut applies), and one in
                // 64 from up to 1e8 away (past 65536 the walk always runs, as upstream's).
                if (i % 16 == 9 || i % 64 == 41)
                {
                    var away = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) + new Vector3(1e-3f));
                    float distance = i % 64 == 41 ? MathF.Pow(10, 5 + random.NextSingle() * 3) : 5000 + random.NextSingle() * 55000;
                    a = b + away * distance;
                }

                float advance = (i % 3) switch { 0 => 0, 1 => 0.25f, _ => random.NextSingle() * 0.5f };
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                float fast = SmokeOcclusion.Contribution(volume, a, b, advance);
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                float upstream = SmokeOcclusion.ContributionUpstream(volume, a, b, advance);
                long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                fastTicks += t1 - t0;
                upstreamTicks += t2 - t1;

                if (BitConverter.SingleToInt32Bits(fast) != BitConverter.SingleToInt32Bits(upstream))
                {
                    if (mismatches++ < 5)
                        Core.Logger.LogWarning("[awh-smoke] sweep mismatch: fast {F:R} upstream {U:R} line ({Ax} {Ay} {Az}) -> ({Bx} {By} {Bz}) advance {Adv:R}", fast, upstream, a.X, a.Y, a.Z, b.X, b.Y, b.Z, advance);
                }

                if (fast >= 0.2f) blocked++;
                if (fast != 0) nonzero++;
            }

            double us = 1e6 / System.Diagnostics.Stopwatch.Frequency;
            Core.Logger.LogInformation("[awh-smoke] sweep smoke {Index} age {Age:F1}: lines={Lines} mismatches={Mismatches} blocked={Blocked} nonzero={Nonzero} fast={Fast:F2} us/line upstream={Upstream:F2} us/line",
                smoke.Index, volume.Age, lines, mismatches, blocked, nonzero, fastTicks * us / lines, upstreamTicks * us / lines);
        }

        Core.Logger.LogInformation("[awh-smoke] sweep done: {Smokes} smokes", smokes);
    }

    // Every live smoke: times batches of `lines` precomputed sight lines (no clock read per line) to split a smoke line's
    // cost into the clock reads, the box clip and the walk: one clock read, Contribution alone, Clip then Contribution
    // (as SmokeManager.IsBlockedLine does), and Contribution between two clock reads (as the smkwalk timer does).
    private void BenchSmokes(int lines)
    {
        static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        double ns = 1e9 / System.Diagnostics.Stopwatch.Frequency;
        long sink = 0;
        long c0 = Now();
        for (int i = 0; i < lines; i++) sink += Now();
        long c1 = Now();
        Core.Logger.LogInformation("[awh-smoke] bench clock: {Ns:F1} ns per Stopwatch.GetTimestamp over {Lines} reads", (c1 - c0) * ns / lines, lines);

        float now = Core.Engine.GlobalVars.CurrentTime;
        var volume = new SmokeVolume();
        var frame = new byte[SmokeSnapshotReader.FrameBytes];
        var starts = new Vector3[lines];
        var ends = new Vector3[lines];
        var advances = new float[lines];
        int smokes = 0;

        foreach (var smoke in Core.EntitySystem.GetAllEntitiesByClass<CSmokeGrenadeProjectile>())
        {
            if (!smoke.IsValid || !smoke.DidSmokeEffect)
                continue;

            Vector det = smoke.SmokeDetonationPos;
            var centre = new Vector3(det.X, det.Y, det.Z);

            if (SmokeSnapshotReader.Read(smoke.Address, SmokeCompatibility.LinuxVolumeOffset, now, centre, smoke.SmokeEffectTickBegin / 64f, volume, frame) != SmokeRead.Ok)
                continue;

            smokes++;
            SmokeOcclusion.Prepare(volume);
            var random = new Random(777 + smokes);
            Vector3 Point() => volume.Center + new Vector3(random.NextSingle() * 1640 - 820, random.NextSingle() * 1640 - 820, random.NextSingle() * 1640 - 820);

            for (int i = 0; i < lines; i++)
            {
                starts[i] = Point();
                ends[i] = Point();
                advances[i] = (i % 3) switch { 0 => 0, 1 => 0.25f, _ => random.NextSingle() * 0.5f };
            }

            float total = 0;
            long t0 = Now();
            for (int i = 0; i < lines; i++)
                total += SmokeOcclusion.Contribution(volume, starts[i], ends[i], advances[i]);
            long t1 = Now();
            for (int i = 0; i < lines; i++)
                if (SmokeOcclusion.Clip(volume.Center, starts[i], ends[i] - starts[i], out _, out _))
                    total += SmokeOcclusion.Contribution(volume, starts[i], ends[i], advances[i]);
            long t2 = Now();
            long timed = 0;
            for (int i = 0; i < lines; i++)
            {
                long w = Now();
                total += SmokeOcclusion.Contribution(volume, starts[i], ends[i], advances[i]);
                timed += Now() - w;
            }
            long t3 = Now();

            Core.Logger.LogInformation("[awh-smoke] bench smoke {Index} age {Age:F1}: lines={Lines} walk={Walk:F0} ns clip+walk={Clip:F0} ns timed-walk={Timed:F0} ns (inside the timer {Inside:F0} ns) sum={Sum:F1}",
                smoke.Index, volume.Age, lines, (t1 - t0) * ns / lines, (t2 - t1) * ns / lines, (t3 - t2) * ns / lines, timed * ns / lines, total + (sink & 1));
        }

        Core.Logger.LogInformation("[awh-smoke] bench done: {Smokes} smokes", smokes);
    }

    // Replays the recorded game lines through the filter's own IsBlockedLine on the volumes it captured last (run it while
    // those smokes are still up, with awh_perf off), five times over as one timed batch, three rounds: the cost per line
    // of the code alone, to set against smkline's in-game cost per line.
    private void ReplaySmokeLines()
    {
        var smoke = CompareProbe.Smoke(visibility);
        int lines = SmokeCheck.Recorded;
        SmokeCheck.Recording = false;

        if (smoke == null || lines == 0)
        {
            Core.Logger.LogInformation("[awh-smoke] replay: nothing recorded or no smoke manager");
            return;
        }

        static long Now() => System.Diagnostics.Stopwatch.GetTimestamp();
        double ns = 1e9 / System.Diagnostics.Stopwatch.Frequency;

        for (int round = 0; round < 3; round++)
        {
            int blocked = 0;
            long t0 = Now();
            for (int repeat = 0; repeat < 5; repeat++)
                for (int i = 0; i < lines; i++)
                    if (smoke.ReplayLine(SmokeCheck.RecordedStart[i], SmokeCheck.RecordedEnd[i], SmokeCheck.RecordedPrediction[i]))
                        blocked++;
            long t1 = Now();
            int clipped = 0;
            for (int repeat = 0; repeat < 5; repeat++)
                for (int i = 0; i < lines; i++)
                    for (int v = 0; v < smoke.CapturedVolumes; v++)
                        if (SmokeOcclusion.Clip(smoke.CapturedVolume(v).Center, SmokeCheck.RecordedStart[i], SmokeCheck.RecordedEnd[i] - SmokeCheck.RecordedStart[i], out _, out _))
                            clipped++;
            long t2 = Now();
            int clippedFast = 0;
            for (int repeat = 0; repeat < 5; repeat++)
                for (int i = 0; i < lines; i++)
                    for (int v = 0; v < smoke.CapturedVolumes; v++)
                        if (SmokeOcclusion.ClipFast(smoke.CapturedVolume(v).Center, SmokeCheck.RecordedStart[i], SmokeCheck.RecordedEnd[i] - SmokeCheck.RecordedStart[i], out _, out _))
                            clippedFast++;
            long tf = Now();
            Core.Logger.LogInformation("[awh-smoke] replay clip round {Round}: Clip {Clip:F0} ns, ClipFast {Fast:F0} ns per call ({A}/{B} passed)",
                round, (t2 - t1) * ns / Math.Max(1, 5.0 * lines * smoke.CapturedVolumes), (tf - t2) * ns / Math.Max(1, 5.0 * lines * smoke.CapturedVolumes), clipped / 5, clippedFast / 5);
            t2 = Now();
            float sum = 0;
            int walks = 0;
            for (int repeat = 0; repeat < 5; repeat++)
                for (int i = 0; i < lines; i++)
                    for (int v = 0; v < smoke.CapturedVolumes; v++)
                    {
                        sum += SmokeOcclusion.Contribution(smoke.CapturedVolume(v), SmokeCheck.RecordedStart[i], SmokeCheck.RecordedEnd[i], SmokeCheck.RecordedPrediction[i]);
                        walks++;
                    }
            long t3 = Now();
            Core.Logger.LogInformation("[awh-smoke] replay round {Round}: lines={Lines} volumes={Volumes} blocked={Blocked} line={Ns:F0} ns; clips={Clips} per line {ClipNs:F0} ns; every volume walked={Walks} per walk {WalkNs:F0} ns (sum {Sum:F0})",
                round, lines, smoke.CapturedVolumes, blocked / 5, (t1 - t0) * ns / (5.0 * lines), clipped / 5, (tf - t1) * ns / (5.0 * lines), walks / 5, (t3 - t2) * ns / Math.Max(1, walks), sum);
        }

        // ClipFast against Clip, bit for bit (result, entry, exit), on the recorded lines against every captured centre
        // and on deterministic edge lines: axis-parallel, at the 1e-7 direction threshold, on box faces, zero, huge,
        // infinite and NaN components.
        long compared = 0, differ = 0;
        void Same(Vector3 centre, Vector3 origin, Vector3 direction)
        {
            bool a = SmokeOcclusion.Clip(centre, origin, direction, out float ea, out float xa);
            bool b = SmokeOcclusion.ClipFast(centre, origin, direction, out float eb, out float xb);
            compared++;

            if (a != b || BitConverter.SingleToInt32Bits(ea) != BitConverter.SingleToInt32Bits(eb) || BitConverter.SingleToInt32Bits(xa) != BitConverter.SingleToInt32Bits(xb))
            {
                if (differ++ < 5)
                    Core.Logger.LogWarning("[awh-smoke] clip differs: {A}/{B} entry {Ea:R}/{Eb:R} exit {Xa:R}/{Xb:R} centre {C} origin {O} direction {D}", a, b, ea, eb, xa, xb, centre, origin, direction);
            }
        }

        for (int v = 0; v < smoke.CapturedVolumes; v++)
            for (int i = 0; i < lines; i++)
                Same(smoke.CapturedVolume(v).Center, SmokeCheck.RecordedStart[i], SmokeCheck.RecordedEnd[i] - SmokeCheck.RecordedStart[i]);

        float[] values = [0f, -0f, 1e-7f, -1e-7f, 9.9999e-8f, 1.00001e-7f, 1e-30f, 1f, -1f, 320f, -320f, 319.99997f, 640f, 1e30f, -1e30f, float.PositiveInfinity, float.NegativeInfinity, float.NaN, float.Epsilon, 12.5f];
        var edge = new Random(4242);
        var centre0 = new Vector3(100, -200, 50);
        float Pick() => edge.Next(3) == 0 ? edge.NextSingle() * 2000 - 1000 : values[edge.Next(values.Length)];

        for (int i = 0; i < 400000; i++)
        {
            var origin = new Vector3(Pick(), Pick(), Pick()) + (i % 2 == 0 ? centre0 : Vector3.Zero);
            Same(centre0, origin, new Vector3(Pick(), Pick(), Pick()));
        }

        Core.Logger.LogInformation("[awh-smoke] replay clip check: compared={Compared} differ={Differ}", compared, differ);
    }
}
