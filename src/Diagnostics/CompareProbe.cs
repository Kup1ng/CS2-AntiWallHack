using System.Globalization;
using System.Reflection;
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
    private static readonly FieldInfo? OldPlayers = typeof(Reference.PlayerVisibility).GetField("players", Private);
    private static readonly FieldInfo? OldPairs = typeof(Reference.PlayerVisibility).GetField("pairs", Private);
    private static readonly FieldInfo? PairValues = typeof(PairVisibility).GetField("values", Private);
    private static readonly FieldInfo? PairDeadlines = typeof(PairVisibility).GetField("deadlines", Private);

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
