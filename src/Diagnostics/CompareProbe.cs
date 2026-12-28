using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SwiftlyS2.Shared.SchemaDefinitions;

namespace AntiWallHack;

/// <summary>
/// awh_compare's detail lines (at most 20 per map): reads both pipelines' private snapshots and pair state through
/// reflection, so neither PlayerVisibility (and not the upstream copy at all) needs an accessor. Read-only.
/// </summary>
internal static class CompareProbe
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly FieldInfo? RealPlayers = typeof(PlayerVisibility).GetField("players", Private);
    private static readonly FieldInfo? RealPairs = typeof(PlayerVisibility).GetField("pairs", Private);
    private static readonly FieldInfo? RealFilterSameTeam = typeof(PlayerVisibility).GetField("filterSameTeam", Private);
    private static readonly FieldInfo? OldPlayers = typeof(Reference.PlayerVisibility).GetField("players", Private);
    private static readonly FieldInfo? OldPairs = typeof(Reference.PlayerVisibility).GetField("pairs", Private);
    private static readonly FieldInfo? PairValues = typeof(PairVisibility).GetField("values", Private);
    private static readonly FieldInfo? PairDeadlines = typeof(PairVisibility).GetField("deadlines", Private);
    private static readonly FieldInfo? RealSight = typeof(PlayerVisibility).GetField("sight", Private);
    private static readonly FieldInfo? OldSight = typeof(Reference.PlayerVisibility).GetField("sight", Private);
    private static readonly FieldInfo? RealSmoke = typeof(LineOfSight).GetField("smoke", Private);
    private static readonly FieldInfo? OldSmoke = typeof(Reference.LineOfSight).GetField("smoke", Private);
    private static readonly FieldInfo? SmokeAvailable = typeof(SmokeManager).GetField("available", Private);
    private static readonly FieldInfo? SmokeCount = typeof(SmokeManager).GetField("count", Private);
    private static readonly FieldInfo? SmokeCaptured = typeof(SmokeManager).GetField("captured", Private);
    private static readonly FieldInfo? SmokeExplosions = typeof(SmokeManager).GetField("explosions", Private);
    private static readonly FieldInfo? SmokeDisabledUntil = typeof(SmokeManager).GetField("disabledUntil", Private);
    private static readonly FieldInfo? SmokePreviousTime = typeof(SmokeManager).GetField("previousTime", Private);

    /// <summary>The fork's SmokeManager (PlayerVisibility.sight.smoke), or null when reflection cannot reach it.</summary>
    public static SmokeManager? Smoke(PlayerVisibility real) =>
        RealSight?.GetValue(real) is LineOfSight sight ? RealSmoke?.GetValue(sight) as SmokeManager : null;

    /// <summary>The reference's own SmokeManager (PlayerVisibility.sight.smoke), or null when reflection cannot reach it.</summary>
    public static SmokeManager? Smoke(Reference.PlayerVisibility old) =>
        OldSight?.GetValue(old) is Reference.LineOfSight sight ? OldSmoke?.GetValue(sight) as SmokeManager : null;

    /// <summary>The reference's pairs, or null when reflection cannot reach them.</summary>
    public static PairVisibility? Pairs(Reference.PlayerVisibility old) => OldPairs?.GetValue(old) as PairVisibility;

    /// <summary>SmokeManager.available: whether smoke filtering is on (on at load and nothing disabled it since), null when unreadable.</summary>
    public static bool? SmokeOn(SmokeManager? smoke) => smoke != null && SmokeAvailable?.GetValue(smoke) is bool on ? on : null;

    /// <summary>SmokeManager.count: the smoke volumes captured on the current tick (0 until the tick's first IsBlocked), -1 when unreadable.</summary>
    public static int SmokeVolumes(SmokeManager? smoke) => smoke != null && SmokeCount?.GetValue(smoke) is int count ? count : -1;

    /// <summary>
    /// Copies the fork's smoke memory (the HE explosion list, the cap cooldown disabledUntil and previousTime, the only
    /// SmokeManager state that survives Reset) into the reference's own SmokeManager. Writes only the reference; the
    /// fork's SmokeManager is read. Called at the arming reset, so the reference starts with the explosion history it
    /// would hold had it run since plugin load (both run the same SmokeManager code and both got every HE event).
    /// False when reflection cannot reach a field.
    /// </summary>
    public static bool SyncSmokeMemory(SmokeManager? real, SmokeManager? reference)
    {
        if (real == null || reference == null || ReferenceEquals(real, reference) || SmokeDisabledUntil == null || SmokePreviousTime == null ||
            SmokeExplosions?.GetValue(real) is not List<(Vector3 Center, float Time)> from ||
            SmokeExplosions.GetValue(reference) is not List<(Vector3 Center, float Time)> to)
            return false;

        to.Clear();
        to.AddRange(from);
        SmokeDisabledUntil.SetValue(reference, SmokeDisabledUntil.GetValue(real));
        SmokePreviousTime.SetValue(reference, SmokePreviousTime.GetValue(real));
        return true;
    }

    /// <summary>
    /// Null when both SmokeManagers hold the same state (available, captured, count, disabledUntil, previousTime and the
    /// explosion list, entry by entry, floats compared bit for bit); otherwise "new=... old=..." describing both.
    /// </summary>
    public static string? SmokeDiff(SmokeManager? real, SmokeManager? old)
    {
        if (!TryReadSmoke(real, out var a) || !TryReadSmoke(old, out var b))
            return "new=" + (TryReadSmoke(real, out a) ? a.Describe() : "unreadable") + " old=" + (TryReadSmoke(old, out b) ? b.Describe() : "unreadable");

        int first = -1;

        for (int i = 0; i < Math.Min(a.Explosions.Count, b.Explosions.Count) && first < 0; i++)
        {
            if (!Same(a.Explosions[i], b.Explosions[i]))
                first = i;
        }

        if (a.Available == b.Available && a.Captured == b.Captured && a.Count == b.Count && Same(a.DisabledUntil, b.DisabledUntil) &&
            Same(a.PreviousTime, b.PreviousTime) && a.Explosions.Count == b.Explosions.Count && first < 0)
            return null;

        string entry = first < 0 ? "" : string.Create(CultureInfo.InvariantCulture,
            $" first_diff={first} new_entry={Entry(a.Explosions[first])} old_entry={Entry(b.Explosions[first])}");
        return "new=" + a.Describe() + " old=" + b.Describe() + entry;
    }

    private static bool TryReadSmoke(SmokeManager? smoke, out SmokeState state)
    {
        state = default;

        if (smoke == null || SmokeAvailable?.GetValue(smoke) is not bool available || SmokeCaptured?.GetValue(smoke) is not bool captured ||
            SmokeCount?.GetValue(smoke) is not int count || SmokeDisabledUntil?.GetValue(smoke) is not float disabledUntil ||
            SmokePreviousTime?.GetValue(smoke) is not float previousTime || SmokeExplosions?.GetValue(smoke) is not List<(Vector3 Center, float Time)> explosions)
            return false;

        state = new SmokeState(available, captured, count, disabledUntil, previousTime, explosions);
        return true;
    }

    private static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static bool Same((Vector3 Center, float Time) a, (Vector3 Center, float Time) b) =>
        Same(a.Center.X, b.Center.X) && Same(a.Center.Y, b.Center.Y) && Same(a.Center.Z, b.Center.Z) && Same(a.Time, b.Time);

    private static string Entry((Vector3 Center, float Time) e) =>
        string.Create(CultureInfo.InvariantCulture, $"({e.Center.X:R},{e.Center.Y:R},{e.Center.Z:R})@{e.Time:R}");

    private readonly record struct SmokeState(bool Available, bool Captured, int Count, float DisabledUntil, float PreviousTime, List<(Vector3 Center, float Time)> Explosions)
    {
        public string Describe() => string.Create(CultureInfo.InvariantCulture,
            $"available={(Available ? 1 : 0)}/captured={(Captured ? 1 : 0)}/volumes={Count}/disabled_until={DisabledUntil:R}/previous_time={PreviousTime:R}/explosions={Explosions.Count}");
    }

    /// <summary>
    /// The viewers whose NetChannel.EngineLatency both pipelines read in this frame (a human with corner prediction on,
    /// prepared by both), and how many of those reads differ bit for bit; the first such slot and both values go to
    /// slot, fork and reference. The two pipelines read the engine separately, so a drift between the reads (not a fork
    /// defect) changes the lead and can show as only_new/only_old/pair_diff/trace_diff on that pass. -1 when unreadable.
    /// </summary>
    public static int LatencyReads(PlayerVisibility real, Reference.PlayerVisibility old, out int drift, out int slot, out float fork, out float reference)
    {
        drift = 0;
        slot = -1;
        fork = reference = float.NaN;

        if (RealPlayers?.GetValue(real) is not PlayerSnapshot?[] players || OldPlayers?.GetValue(old) is not Reference.PlayerSnapshot?[] oldPlayers)
            return -1;

        int reads = 0;

        for (int i = 0; i < Math.Min(players.Length, oldPlayers.Length); i++)
        {
            if (players[i] is not { } a || oldPlayers[i] is not { } b || float.IsNaN(a.EngineLatency) || float.IsNaN(b.EngineLatency))
                continue;

            reads++;

            if (!Same(a.EngineLatency, b.EngineLatency) && drift++ == 0)
            {
                slot = i;
                fork = a.EngineLatency;
                reference = b.EngineLatency;
            }
        }

        return reads;
    }

    /// <summary>The fork's PlayerVisibility.filterSameTeam (whether teammates are filtered), null when unreadable.</summary>
    public static bool? FilterSameTeam(PlayerVisibility real) => RealFilterSameTeam?.GetValue(real) is bool on ? on : null;

    /// <summary>"1", "0", or "?" when the flag could not be read.</summary>
    public static string Flag(bool? value) => value switch { true => "1", false => "0", null => "?" };

    /// <summary>The recipient's team from the fork's snapshot, else the reference's, else "?".</summary>
    public static string Team(PlayerVisibility real, Reference.PlayerVisibility old, int slot)
    {
        if (RealPlayers?.GetValue(real) is PlayerSnapshot?[] players && players[slot] is { } snapshot)
            return snapshot.Team.ToString(CultureInfo.InvariantCulture);

        if (OldPlayers?.GetValue(old) is Reference.PlayerSnapshot?[] oldPlayers && oldPlayers[slot] is { } oldSnapshot)
            return oldSnapshot.Team.ToString(CultureInfo.InvariantCulture);

        return "?";
    }

    /// <summary>One mismatch: the entity, which side withheld it, its owner's slot and both pipelines' pair verdicts.</summary>
    public static string Describe(int tick, int slot, int index, string side, PlayerVisibility real, Reference.PlayerVisibility old)
    {
        int owner = -1;
        string name = "?";

        if (RealPlayers?.GetValue(real) is PlayerSnapshot?[] players)
        {
            for (int i = 0; i < players.Length && owner < 0; i++)
            {
                if (players[i] is { } snapshot && Find(snapshot.Entities, index) is { } entity)
                {
                    owner = snapshot.Slot;
                    name = entity.DesignerName;
                }
            }
        }

        if (owner < 0 && OldPlayers?.GetValue(old) is Reference.PlayerSnapshot?[] oldPlayers)
        {
            for (int i = 0; i < oldPlayers.Length && owner < 0; i++)
            {
                if (oldPlayers[i] is { } snapshot && Find(snapshot.Entities, index) is { } entity)
                {
                    owner = snapshot.Player.PlayerID;
                    name = entity.DesignerName;
                }
            }
        }

        string withheldBy = side == "new" ? "fork_only" : "upstream_only";
        string pairs = owner < 0 ? "pair_new=? pair_old=?" : $"pair_new={Pair(RealPairs?.GetValue(real), slot, owner, tick)} pair_old={Pair(OldPairs?.GetValue(old), slot, owner, tick)}";

        return string.Create(CultureInfo.InvariantCulture,
            $"[awh-compare] mismatch tick={tick} recipient={slot} team={Team(real, old, slot)} entity={index} name={name} withheld_by={withheldBy} owner={owner} {pairs}");
    }

    /// <summary>
    /// The (viewer, target) cells where the two pipelines' PairVisibility differs in value or deadline, all 64x64 of
    /// them; the first such cell in row order goes to viewer and target. -1 when reflection cannot reach the arrays.
    /// </summary>
    public static int PairDiff(PlayerVisibility real, Reference.PlayerVisibility old, out int viewer, out int target)
    {
        viewer = target = -1;

        if (RealPairs?.GetValue(real) is not PairVisibility a || OldPairs?.GetValue(old) is not PairVisibility b ||
            PairValues?.GetValue(a) is not DirectVisibility[,] newValues || PairValues.GetValue(b) is not DirectVisibility[,] oldValues ||
            PairDeadlines?.GetValue(a) is not long[,] newDeadlines || PairDeadlines.GetValue(b) is not long[,] oldDeadlines)
            return -1;

        // Fast path: both arrays equal byte for byte (the usual case), checked as flat spans.
        if (Bytes(newValues).SequenceEqual(Bytes(oldValues)) && Bytes(newDeadlines).SequenceEqual(Bytes(oldDeadlines)))
            return 0;

        int diff = 0;

        for (int v = 0; v < newValues.GetLength(0); v++)
        {
            for (int t = 0; t < newValues.GetLength(1); t++)
            {
                if (newValues[v, t] != oldValues[v, t] || newDeadlines[v, t] != oldDeadlines[v, t])
                {
                    if (diff++ == 0)
                    {
                        viewer = v;
                        target = t;
                    }
                }
            }
        }

        return diff;
    }

    /// <summary>One pair_diff detail line: both pipelines' value, deadline and Hidden for viewer -> target.</summary>
    public static string PairLine(int tick, int cells, int viewer, int target, PlayerVisibility real, Reference.PlayerVisibility old) =>
        string.Create(CultureInfo.InvariantCulture,
            $"[awh-compare] pair tick={tick} cells={cells} viewer={viewer} target={target} new={Pair(RealPairs?.GetValue(real), viewer, target, tick)} old={Pair(OldPairs?.GetValue(old), viewer, target, tick)}");

    private static ReadOnlySpan<byte> Bytes<T>(T[,] array) where T : unmanaged =>
        MemoryMarshal.CreateReadOnlySpan(ref MemoryMarshal.GetArrayDataReference(array), array.Length * Unsafe.SizeOf<T>());

    private static CEntityInstance? Find(List<CEntityInstance> entities, int index)
    {
        foreach (var entity in entities)
        {
            if (entity.IsValid && (int)entity.Index == index)
                return entity;
        }

        return null;
    }

    // value/deadline/hidden for viewer -> target, hidden being PairVisibility.Hidden at this tick.
    private static string Pair(object? field, int viewer, int target, int tick)
    {
        if (field is not PairVisibility pairs || PairValues?.GetValue(pairs) is not DirectVisibility[,] values || PairDeadlines?.GetValue(pairs) is not long[,] deadlines)
            return "?";

        return string.Create(CultureInfo.InvariantCulture,
            $"{values[viewer, target]}/deadline={deadlines[viewer, target]}/hidden={(pairs.Hidden(viewer, target, tick) ? 1 : 0)}");
    }
}
