using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo.Tests;

/// <summary>Made-up map geometry: the same faces for the fast tree and for the slow method.</summary>
internal sealed class World
{
    public FaceList Faces { get; } = new();

    public List<(Vector3 A, Vector3 B, Vector3 C)> Triangles { get; } = [];

    /// <summary>A quad seen from the side its corners run counter-clockwise on, cut into so many cells each way.</summary>
    public World Sheet(Vector3 corner, Vector3 u, Vector3 v, int cells = 1, Func<int, int, bool>? skip = null)
    {
        var vertices = new List<Vector3>();
        var indices = new List<int>();

        for (int y = 0; y <= cells; y++)
            for (int x = 0; x <= cells; x++)
                vertices.Add(corner + u * x / cells + v * y / cells);

        for (int y = 0; y < cells; y++)
            for (int x = 0; x < cells; x++)
            {
                if (skip?.Invoke(x, y) == true)
                    continue;

                int a = y * (cells + 1) + x, b = a + 1, c = b + cells + 1, d = a + cells + 1;
                indices.AddRange([a, b, c, a, c, d]);
                Triangles.Add((vertices[a], vertices[b], vertices[c]));
                Triangles.Add((vertices[a], vertices[c], vertices[d]));
            }

        Faces.AddMesh(vertices.ToArray(), indices.ToArray());
        return this;
    }

    /// <summary>A closed box, its faces looking outwards.</summary>
    public World Box(Vector3 min, Vector3 max, Quaternion? turn = null)
    {
        var middle = (min + max) / 2;
        var q = turn ?? Quaternion.Identity;
        Vector3 At(float x, float y, float z) => middle + Vector3.Transform(new Vector3(x, y, z) - middle, q);
        Vector3 X(float l) => Vector3.Transform(new(l, 0, 0), q);
        Vector3 Y(float l) => Vector3.Transform(new(0, l, 0), q);
        Vector3 Z(float l) => Vector3.Transform(new(0, 0, l), q);
        var s = max - min;
        Sheet(At(min.X, min.Y, max.Z), X(s.X), Y(s.Y));
        Sheet(At(min.X, max.Y, min.Z), X(s.X), Y(-s.Y));
        Sheet(At(max.X, min.Y, min.Z), Y(s.Y), Z(s.Z));
        Sheet(At(min.X, max.Y, min.Z), Y(-s.Y), Z(s.Z));
        Sheet(At(min.X, min.Y, min.Z), X(s.X), Z(s.Z));
        Sheet(At(max.X, max.Y, min.Z), X(-s.X), Z(s.Z));
        return this;
    }

    /// <summary>Many boxes, some leaning, in a cube of 2,000 units about a middle.</summary>
    public static World Clutter(int boxes, int seed, Vector3 middle = default)
    {
        var random = new Random(seed);
        var world = new World();
        Vector3 Any(float least, float most) => new(least + (most - least) * random.NextSingle(), least + (most - least) * random.NextSingle(), least + (most - least) * random.NextSingle());

        for (int i = 0; i < boxes; i++)
        {
            var at = middle + Any(-1000, 1000);
            world.Box(at, at + Any(5, 250), random.Next(2) == 0 ? null : Quaternion.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 6, random.NextSingle() * 6));
        }

        return world;
    }

    /// <summary>A standing player.</summary>
    public static PlayerState Stand(Vector3 feet, Vector3 velocity = default) =>
        new(feet, feet + new Vector3(0, 0, 64), new(-16, -16, 0), new(16, 16, 72), velocity, Vector3.UnitX, 0, 0);
}
