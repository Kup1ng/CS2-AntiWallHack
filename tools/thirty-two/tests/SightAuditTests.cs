using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SightAuditTests
{
    [Fact]
    public void A_few_lines_that_graze_an_edge_do_not_break_the_tree_but_a_wrong_wall_does_at_once()
    {
        var audit = new SightAudit();

        for (int i = 1; i <= 20000; i++)
        {
            if (i % 1000 == 0)
                audit.Disagree(new(i, 0, 0));
            else
                audit.Agree();

            Assert.False(audit.Broken);
        }

        Assert.Equal((20000, 20), (audit.Asked, audit.Against));
        audit = new SightAudit();
        int lines = 0;

        // A map whose tree is of an older version: every tenth line says so.
        for (; !audit.Broken; lines++)
            if (lines % 10 == 9)
                audit.Disagree(new(lines, 0, 0));
            else
                audit.Agree();

        Assert.InRange(lines, 40, 80);
    }

    [Fact]
    public void One_place_is_told_once()
    {
        var audit = new SightAudit();
        Assert.True(audit.Disagree(new(10, 10, 10)));
        Assert.False(audit.Disagree(new(12, 9, 10)));
        Assert.True(audit.Disagree(new(-10, 10, 10)));
    }

    [Fact]
    public void A_line_that_hid_somebody_can_be_looked_at_again()
    {
        using var tree = new SightTree(new World().Box(new(0, -500, -10), new(10, 0, 300)).Faces);
        using var field = new SightField(tree, 3, new SightSettings());
        field.BeginTick();
        field.Set(0, World.Stand(new(-200, -300, 0)));
        field.Set(1, World.Stand(new(200, -300, 0)));
        field.Set(2, World.Stand(new(-200, 300, 0)));
        Assert.False(field.Sample(0, out _, out _, out _, out _, out _));
        Assert.Equal(SightAnswer.Stopped, field.Look(0, 1));
        Assert.Equal(SightAnswer.Clear, field.Look(0, 2));

        for (int i = 0; i < 50; i++)
        {
            Assert.True(field.Sample(0, out int target, out int start, out var from, out var to, out int face));
            Assert.Equal((1, 0), (target, start));
            Assert.True(from.X < 0 && to.X > 10 && face >= 0);
        }

        // Nothing is kept for the next tick.
        field.BeginTick();
        Assert.False(field.Sample(0, out _, out _, out _, out _, out _));
    }
}
