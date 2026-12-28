namespace AntiWallHack.Baking;

/// <summary>What is baked, in terms that need neither a map nor VisBaker's readers.</summary>
public static class Rules
{
    /// <summary>
    /// Whether shapes of a collision attribute stop a line of sight: only those of the group Default that list no
    /// interaction of their own. Glass, clip brushes, ladders, the sky and what bullets pass all name one; bushes name none
    /// but are in the group ConditionallySolid. None of these hides anybody. The VIS tables are baked by the same rule
    /// (<c>tools/visbaker/wall-rule.patch</c>).
    /// </summary>
    /// <param name="group">The attribute's m_CollisionGroupString; maps write it in either case.</param>
    /// <param name="interactions">How many names its m_InteractAsStrings holds.</param>
    public static bool Stops(string group, int interactions) => interactions == 0 && group.Equals("default", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why nobody plays on a map of this name, or null: menus' backgrounds, the lobby and the workshop's previews.</summary>
    public static string? NotPlayed(string name) =>
        name.EndsWith("_vanity", StringComparison.Ordinal) ? "background of a menu"
        : name.StartsWith("lobby_", StringComparison.Ordinal) ? "lobby"
        : name.StartsWith("workshop_preview_", StringComparison.Ordinal) ? "preview of the workshop" : null;
}
