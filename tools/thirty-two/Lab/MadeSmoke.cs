using System.Numerics;

namespace AntiWallHack.ThirtyTwo;

/// <summary>
/// Smokes made up for the tests and the benchmark: a ball about 290 units wide that stands on the ground, dense inside,
/// thin and torn at the edge, with some cells of the engine's opaque mask. Its shape follows what the plugin's notes say
/// of a live one (about 1,200 dense cells and 1,100 opaque ones); it is not a recording.
/// </summary>
internal static class MadeSmoke
{
    /// <summary>Makes a full-grown smoke at a place, with holes when asked (bullets).</summary>
    public static SmokeVolume At(Vector3 ground, int seed, int holes = 0)
    {
        var random = new Random(seed);
        var volume = new SmokeVolume { Center = ground + new Vector3(0, 0, 60), Age = 8, StartTime = 0 };
        var tunnels = Enumerable.Range(0, holes).Select(_ => (From: Any(random) * 200, To: Any(random) * 200)).ToArray();

        for (int x = 0; x < 32; x++)
            for (int y = 0; y < 32; y++)
                for (int z = 0; z < 32; z++)
                {
                    var at = new Vector3(x - 15.5f, y - 15.5f, z - 15.5f) * 20;
                    int cell = SmokeOcclusion.Morton(x, y, z);
                    float inside = 1 - at.Length() / 145 + 0.12f * (random.NextSingle() - 0.5f);

                    // Nothing below the ground, and thin along the tunnels.
                    if (inside <= 0 || at.Z < -60 || tunnels.Any(t => Distance(at, t.From, t.To) < 14))
                        continue;

                    volume.Density[cell] = MathF.Min(60, 260 * inside);

                    if (inside > 0.25f && random.Next(10) != 0)
                        volume.Opaque[cell >> 3] |= (byte)(1 << (cell & 7));
                }

        SmokeOcclusion.Prepare(volume);
        return volume;
    }

    private static Vector3 Any(Random random) => new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);

    private static float Distance(Vector3 at, Vector3 from, Vector3 to)
    {
        var way = to - from;
        float t = Math.Clamp(Vector3.Dot(at - from, way) / way.LengthSquared(), 0, 1);
        return Vector3.Distance(at, from + way * t);
    }
}
