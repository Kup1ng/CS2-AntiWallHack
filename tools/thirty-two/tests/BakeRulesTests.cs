using AntiWallHack.Baking;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class BakeRulesTests
{
    [Theory]
    [InlineData("Default", 0, true)]
    [InlineData("default", 0, true)]
    // Bushes: no interaction named, but not a wall either.
    [InlineData("ConditionallySolid", 0, false)]
    [InlineData("", 0, false)]
    // Glass, clip brushes, what bullets pass.
    [InlineData("Default", 1, false)]
    [InlineData("conditionallysolid", 2, false)]
    public void Only_the_group_default_without_an_interaction_is_a_wall(string group, int interactions, bool wall) => Assert.Equal(wall, Rules.Stops(group, interactions));

    [Theory]
    [InlineData("de_mirage", true)]
    [InlineData("cs_office", true)]
    [InlineData("ar_pool_day", true)]
    [InlineData("de_mirage_vanity", false)]
    [InlineData("lobby_mapveto", false)]
    [InlineData("workshop_preview_dust2", false)]
    public void Maps_nobody_plays_on_are_left_out(string map, bool played) => Assert.Equal(played, Rules.NotPlayed(map) == null);
}
