using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>
/// Joins faces that lie in one plane and share a whole edge into larger convex quads, as long as the outcome is again a
/// convex quad. The tree keeps the map's own faces (they meet edge to edge, without a gap); the grown ones are what a
/// pair remembers, because one wide wall hides a whole player where its pieces would each hide a part. A grown wall is
/// the union of its pieces to within a few thousandths of a unit; <see cref="SightTree.Wall"/> gives it out smaller by more
/// than that.
/// </summary>
internal sealed class WallGrower
{
    private const float Tolerance = 1e-3f;

    // How far a grown wall's fourth corner may lie from the plane of its first three, which is the plane it is used with.
    private const float Flat = 1f / 128;
    private readonly List<Vector3[]?> walls = [];
    private readonly List<Vector3> normals = [];
    private readonly List<int> parents = [];
    private readonly Dictionary<(Vector3, Vector3), int> edges = [];

    /// <summary>Grows every face as far as it goes.</summary>
    public WallGrower(IReadOnlyList<FaceList.Face> faces, CancellationToken cancellation)
    {
        var open = new Queue<int>(faces.Count);

        foreach (var f in faces)
            open.Enqueue(Add(f.IsTriangle ? [f.A, f.B, f.C] : [f.A, f.B, f.C, f.D]));

        for (int step = 0; open.TryDequeue(out int at); step++)
        {
            if ((step & 4095) == 0)
                cancellation.ThrowIfCancellationRequested();

            if (walls[at] is not { } wall)
                continue;

            for (int i = 0; i < wall.Length; i++)
            {
                if (!edges.TryGetValue((wall[(i + 1) % wall.Length], wall[i]), out int other) || other == at || walls[other] is not { } next || Join(at, wall, i, other, next) is not { } joined)
                    continue;

                walls[at] = walls[other] = null;
                int grown = Add(joined);
                parents[at] = parents[other] = grown;
                open.Enqueue(grown);
                break;
            }
        }
    }

    /// <summary>The grown wall that holds a face, as a face.</summary>
    public FaceList.Face Wall(int face)
    {
        int at = Root(face);
        return AsFace(walls[at]!);
    }

    private static FaceList.Face AsFace(Vector3[] w) => new(w[0], w[1], w[2], w.Length == 4 ? w[3] : w[2]);

    /// <summary>The number of the grown wall that holds a face.</summary>
    public int Root(int face)
    {
        while (parents[face] >= 0)
            face = parents[face];

        return face;
    }

    // The corners in the same order, begun where the first three span the most: they give the wall its plane, and three that
    // lie almost on one line would give any.
    private static Vector3[] Steady(Vector3[] wall)
    {
        int best = 0;
        float most = -1;

        for (int i = 0; i < wall.Length; i++)
        {
            float area = Vector3.Cross(wall[(i + 1) % wall.Length] - wall[i], wall[(i + 2) % wall.Length] - wall[i]).LengthSquared();

            if (area > most)
                (best, most) = (i, area);
        }

        return [.. wall[best..], .. wall[..best]];
    }

    private int Add(Vector3[] wall)
    {
        wall = Steady(wall);
        int id = walls.Count;
        walls.Add(wall);
        parents.Add(-1);
        var normal = Vector3.Cross(wall[1] - wall[0], wall[2] - wall[0]);
        normals.Add(Vector3.Normalize(normal));

        for (int i = 0; i < wall.Length; i++)
            edges[(wall[i], wall[(i + 1) % wall.Length])] = id;

        return id;
    }

    // The two loops walked as one around their shared edge, without the corners that became straight; null when the
    // outcome is not a flat convex quad (or triangle).
    private Vector3[]? Join(int a, Vector3[] wall, int edge, int b, Vector3[] next)
    {
        var normal = normals[a];

        if (!(Vector3.Dot(normal, normals[b]) > 0.99999f))
            return null;

        int entry = Array.IndexOf(next, wall[edge]);
        var loop = new List<Vector3>(8);

        // All of wall from the end of the shared edge round to its start, then what next adds between the two.
        for (int i = 1; i <= wall.Length; i++)
            loop.Add(wall[(edge + i) % wall.Length]);

        for (int i = 1; i < next.Length - 1; i++)
            loop.Add(next[(entry + i) % next.Length]);

        foreach (var corner in next)
            if (MathF.Abs(Vector3.Dot(corner - wall[0], normal)) > Tolerance)
                return null;

        for (int i = 0; i < loop.Count && loop.Count > 3;)
        {
            Vector3 before = loop[(i + loop.Count - 1) % loop.Count], after = loop[(i + 1) % loop.Count];
            var along = after - before;
            float length = along.Length();

            if (length < 1e-3f)
                return null;

            float turn = Vector3.Dot(Vector3.Cross(loop[i] - before, after - loop[i]), normal) / length;

            if (turn < -Tolerance)
                return null;

            if (turn <= Tolerance && Vector3.Dot(loop[i] - before, along) > 0 && Vector3.Dot(after - loop[i], along) > 0)
                loop.RemoveAt(i);
            else
                i++;
        }

        if (loop.Count > 4)
            return null;

        for (int i = 0; i < loop.Count; i++)
        {
            Vector3 p = loop[i], q = loop[(i + 1) % loop.Count], r = loop[(i + 2) % loop.Count];

            if (!(Vector3.Dot(Vector3.Cross(q - p, r - q), normal) > 0))
                return null;
        }

        var grown = Steady([.. loop]);
        return AsFace(grown).Unevenness <= Flat ? grown : null;
    }
}
