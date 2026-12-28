using System.Numerics;
using System.Runtime.InteropServices;

namespace AntiWallHack.ThirtyTwo.Tests;

public sealed class SmokeCellsTests
{
    // The engine keeps four numbers for each cell and the density is the first.
    private static byte[] Frame(float[] density, Random random)
    {
        var values = new float[density.Length * 4];

        for (int i = 0; i < density.Length; i++)
        {
            values[i * 4] = density[i];

            // The others hold whatever they hold, also in cells without smoke.
            for (int j = 1; j < 4 && random.Next(3) == 0; j++)
                values[i * 4 + j] = random.NextSingle() * 100 - 50;
        }

        return MemoryMarshal.AsBytes<float>(values).ToArray();
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3)]
    public void Gives_the_same_cells_as_the_slow_way(int seed)
    {
        var random = new Random(seed);
        var slow = MadeSmoke.At(new(100, 200, 300), seed, seed);

        // Also at the ends of the cube, and the values around which a cell starts to count.
        for (int i = 0; i < 300; i++)
            slow.Density[random.Next(32768)] = (random.Next(6)) switch { 0 => 5, 1 => MathF.BitIncrement(5), 2 => 40, 3 => 50, 4 => 1e30f, _ => 60 * random.NextSingle() };

        for (int i = 0; i < 50; i++)
            slow.Opaque[random.Next(4096)] |= (byte)(1 << random.Next(8));

        SmokeOcclusion.Prepare(slow);
        var fast = new SmokeVolume { Center = slow.Center };
        slow.Opaque.CopyTo(fast.Opaque, 0);
        Array.Fill(fast.Cell, 7);
        Assert.True(SmokeCells.Decode(Frame(slow.Density, random), fast, out int dense));
        Assert.Equal(slow.Density.Count(d => d > 0), dense);
        Assert.Equal(slow.Cell, fast.Cell);
        Assert.Equal(slow.Blocks, fast.Blocks);
        Assert.Equal((slow.OccupiedMin, slow.OccupiedMax), (fast.OccupiedMin, fast.OccupiedMax));
    }

    [Theory, InlineData(float.NaN), InlineData(float.PositiveInfinity), InlineData(-0.001f)]
    public void Refuses_what_no_smoke_holds(float value)
    {
        var density = new float[32768];
        density[20001] = value;
        Assert.False(SmokeCells.Decode(Frame(density, new Random(1)), new SmokeVolume(), out _));
        Assert.False(SmokeCells.Decode(new byte[100], new SmokeVolume(), out _));
    }

    [Fact]
    public void Empty_air_is_empty()
    {
        var volume = new SmokeVolume();
        Array.Fill(volume.Cell, 1);
        Array.Fill(volume.Blocks, ulong.MaxValue);
        Assert.True(SmokeCells.Decode(new byte[SmokeBytes], volume, out int dense));
        Assert.Equal(0, dense);
        Assert.All(volume.Cell, c => Assert.Equal(0, c));
        Assert.All(volume.Blocks, b => Assert.Equal(0u, b));
        Assert.True(volume.OccupiedMin.X > volume.OccupiedMax.X);
    }

    private const int SmokeBytes = 32768 * 16;

    [Fact]
    public void Only_a_smoke_in_a_clear_line_is_wanted_and_one_that_was_not_read_hides_nobody()
    {
        var smokes = new Sight.SmokeWalls { Allowed = int.MaxValue };
        var near = MadeSmoke.At(Vector3.Zero, 1);
        int one = smokes.Add(near), two = smokes.Add(new(0, 3000, 60), 8, null);
        Assert.False(smokes.Wanted(one) || smokes.Wanted(two));
        Assert.True(smokes.Meets(new(-600, 0, 64), new(600, 0, 64)));
        Assert.True(smokes.Wanted(one) && !smokes.Wanted(two));
        Assert.False(smokes.Meets(new(-600, 3000, 64), new(600, 3000, 64)));
        Assert.True(smokes.Wanted(two));
        Assert.False(smokes.Stops(new(-600, 3000, 64), new(600, 3000, 64), 0));
        Assert.True(smokes.Stops(new(-600, 0, 64), new(600, 0, 64), 0));
        smokes.BeginTick();
        Assert.False(smokes.Wanted(one));
        Assert.False(smokes.Meets(new(-600, 0, 64), new(600, 0, 64)));
    }
}
