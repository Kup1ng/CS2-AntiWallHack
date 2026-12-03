namespace AntiWallHack;

internal static class VisibilityRules
{
    // Release 1.0.5: whether viewer -> target is filtered at all. Both slots in 0..63 and different, both players on a
    // playing team (2 or 3), and either teammates are included (sameTeam) or the teams differ.
    public static bool FilterTarget(int viewer, int target, byte viewerTeam, byte targetTeam, bool sameTeam) =>
        viewer is >= 0 and < 64 && target is >= 0 and < 64 && viewer != target && viewerTeam is 2 or 3 && targetTeam is 2 or 3 && (sameTeam || viewerTeam != targetTeam);

    // Release 1.0.5: teammates are filtered when FilterTeammates is set or mp_teammates_are_enemies is "1" or "true"
    // (any case, surrounding white space ignored).
    public static bool IncludeTeammates(bool configured, string? ffa) =>
        configured || ffa?.Trim() == "1" || string.Equals(ffa?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    // Move one sample to the front without repeating or dropping any others.
    public static int OrderedSample(int order, int preferred) => order == 0 ? preferred : order <= preferred ? order - 1 : order;

    public static bool IsOccluded(float fraction, bool startSolid) => !startSolid && float.IsFinite(fraction) && fraction > 0 && fraction < 0.99f;
}
