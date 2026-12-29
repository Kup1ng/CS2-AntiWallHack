using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

/// <summary>A BoundsPadding above what the VIS tables are baked for: the older check stays inside them, the sight tree takes it whole.</summary>
public sealed class PaddingTests
{
    private static readonly Vector3 Mins = new(-16, -16, 0), Maxs = new(16, 16, 72);

    [Theory]
    [InlineData("0", 0)]
    [InlineData("28", 28)]
    [InlineData("38", 38)]
    [InlineData("38.5", 38)]
    [InlineData("48", 38)]
    [InlineData("256", 38)]
    public void The_older_check_keeps_its_table_at_every_padding(string setting, float used)
    {
        var config = Config.Parse($"{{ \"BoundsPadding\": {setting} }}");
        Assert.Equal((float.Parse(setting, System.Globalization.CultureInfo.InvariantCulture), used), (config.BoundsPadding, config.TablePadding));
        Assert.True(VisibilityMap.TrustHull(Mins, Maxs, 64, config.TablePadding, true));
    }

    [Fact]
    public void The_tables_are_not_trusted_further_than_they_are_baked_for()
    {
        Assert.True(VisibilityMap.TrustHull(Mins, Maxs, 64, 38, true));
        Assert.False(VisibilityMap.TrustHull(Mins, Maxs, 64, 38.01f, true));
        Assert.False(VisibilityMap.TrustHull(Mins, Maxs, 64, 48, true));
    }

    [Fact]
    public void The_sight_tree_takes_the_whole_padding()
    {
        // The wall ends 60 units beside the target's middle: past the corners that 38 gives it, short of those of 48.
        using var tree = new SightTree(new World().Box(new(190, -600, -50), new(196, 60, 300)).Faces);
        var viewer = World.Stand(new(-600, 0, 0));
        var target = World.Stand(new(200 + 16 + 50, 0, 0));
        var config = Config.Parse("{ \"BoundsPadding\": 48 }");
        Assert.Equal(SightAnswer.Stopped, Look(config.TablePadding));
        Assert.Equal(SightAnswer.Clear, Look(config.BoundsPadding));

        SightAnswer Look(float padding)
        {
            using var field = new SightField(tree, 2, new SightSettings(padding));
            field.BeginTick();
            field.Set(0, in viewer);
            field.Set(1, in target);
            return field.Look(0, 1);
        }
    }
}
