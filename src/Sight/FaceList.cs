using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>
/// The one-sided faces of a map's static collision that stop a line of sight. Every face is a convex quad A B C D
/// (a triangle has D == C), wound counter-clockwise as seen from the side it blocks from. A line that starts behind a
/// face passes through it: a start inside a convex solid therefore meets no face of that solid, and the answer is
/// "clear", which is the direction this plugin may be wrong in.
/// </summary>
public sealed class FaceList
{
    /// <summary>One convex face; D equals C for a triangle.</summary>
    public readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, Vector3 D)
    {
        /// <summary>Whether the face is a triangle.</summary>
        public bool IsTriangle => C == D;

        /// <summary>How far D lies from the plane of A, B and C, which is the plane a line is tested against; not a number when those three have none.</summary>
        public float Unevenness => MathF.Abs(Vector3.Dot(D - A, Vector3.Normalize(Vector3.Cross(B - A, C - A))));

        /// <summary>The face with every edge moved inwards; a point when nothing would be left of it.</summary>
        public Face DrawnIn(float by)
        {
            Vector3[] corners = IsTriangle ? [A, B, C] : [A, B, C, D];
            var inner = new Vector3[corners.Length];
            var normal = Vector3.Cross(B - A, C - A);

            for (int i = 0; i < corners.Length; i++)
            {
                Vector3 back = corners[(i + corners.Length - 1) % corners.Length] - corners[i], on = corners[(i + 1) % corners.Length] - corners[i];
                (back, on) = (Vector3.Normalize(back), Vector3.Normalize(on));
                inner[i] = corners[i] + (back + on) * (by / Vector3.Cross(on, back).Length());
            }

            // Every corner has to stay inside the edges it was moved away from.
            for (int i = 0; i < corners.Length; i++)
            {
                Vector3 from = inner[i], to = inner[(i + 1) % corners.Length], next = inner[(i + 2) % corners.Length];

                if (!(Vector3.Dot(Vector3.Cross(to - from, next - to), normal) > 0) || !(Vector3.Dot(to - from, corners[(i + 1) % corners.Length] - corners[i]) > 0))
                    return new Face(A, A, A, A);
            }

            return new Face(inner[0], inner[1], inner[2], inner[^1]);
        }
    }

    // How far a fourth corner may lie from the plane of the first three before two triangles stay two triangles. The
    // sight test uses the plane of A B C, so this is also the largest error a merged face can bring (units).
    private const float PlaneTolerance = 1e-3f;

    private readonly List<Face> faces = [];

    /// <summary>The faces added so far.</summary>
    public IReadOnlyList<Face> Faces => faces;

    /// <summary>How many triangles were added; merging makes the number of faces smaller.</summary>
    public int Triangles { get; private set; }

    /// <summary>Adds an indexed mesh whose triangles are counter-clockwise from their blocking side.</summary>
    public void AddMesh(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices)
    {
        var mesh = new List<(int A, int B, int C)>(indices.Length / 3);

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];

            if ((uint)a >= (uint)vertices.Length || (uint)b >= (uint)vertices.Length || (uint)c >= (uint)vertices.Length)
                throw new InvalidDataException("A mesh triangle names a vertex the mesh does not have");

            if (Usable(vertices[a], vertices[b], vertices[c]))
                mesh.Add((a, b, c));
        }

        Triangles += mesh.Count;
        Merge(vertices, mesh);
    }

    /// <summary>Adds one flat convex polygon (a face of a convex solid), turned so that it blocks from outside.</summary>
    public void AddPolygon(ReadOnlySpan<Vector3> polygon, Vector3 inside)
    {
        if (polygon.Length < 3)
            return;

        var normal = Vector3.Zero;

        for (int i = 1; i + 1 < polygon.Length; i++)
            normal += Vector3.Cross(polygon[i] - polygon[0], polygon[i + 1] - polygon[0]);

        bool turn = Vector3.Dot(normal, polygon[0] - inside) < 0;
        Vector3 At(ReadOnlySpan<Vector3> p, int i) => turn ? p[p.Length - 1 - i] : p[i];

        for (int i = 1; i + 1 < polygon.Length;)
        {
            Vector3 a = At(polygon, 0), b = At(polygon, i), c = At(polygon, i + 1);
            bool quad = i + 2 < polygon.Length && FitsQuad(a, b, c, At(polygon, i + 2));
            var d = quad ? At(polygon, i + 2) : c;

            if (Usable(a, b, c) || (quad && Usable(a, c, d)))
                faces.Add(new Face(a, b, c, d));

            Triangles += quad ? 2 : 1;
            i += quad ? 2 : 1;
        }
    }

    private static bool Usable(Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        return float.IsFinite(normal.X + normal.Y + normal.Z) && normal.LengthSquared() > 1e-10f;
    }

    // Pairs triangles that share an edge, lie in one plane and form a convex quad. A wall made of two triangles then is
    // one face, so one remembered face covers a player whose silhouette crosses the diagonal.
    private void Merge(ReadOnlySpan<Vector3> vertices, List<(int A, int B, int C)> mesh)
    {
        var edges = new Dictionary<(int, int), int>(mesh.Count * 3);

        for (int i = 0; i < mesh.Count; i++)
        {
            var (a, b, c) = mesh[i];
            edges[(a, b)] = i;
            edges[(b, c)] = i;
            edges[(c, a)] = i;
        }

        var used = new bool[mesh.Count];

        for (int i = 0; i < mesh.Count; i++)
        {
            if (used[i])
                continue;

            used[i] = true;
            var (a, b, c) = mesh[i];
            int best = -1;
            float bestArea = 0;
            Face merged = default;

            foreach (var (x, y, z) in new[] { (a, b, c), (b, c, a), (c, a, b) })
            {
                // The neighbour across y -> z holds the edge the other way round.
                if (!edges.TryGetValue((z, y), out int other) || used[other])
                    continue;

                var t = mesh[other];
                int far = t.A != y && t.A != z ? t.A : t.B != y && t.B != z ? t.B : t.C;
                Vector3 px = vertices[x], py = vertices[y], pz = vertices[z], pf = vertices[far];

                if (!FitsQuad(px, py, pf, pz))
                    continue;

                float area = Vector3.Cross(py - pf, pz - pf).Length();

                if (area > bestArea)
                {
                    bestArea = area;
                    best = other;
                    merged = new Face(px, py, pf, pz);
                }
            }

            if (best >= 0)
            {
                used[best] = true;
                faces.Add(merged);
            }
            else
            {
                faces.Add(new Face(vertices[a], vertices[b], vertices[c], vertices[c]));
            }
        }
    }

    // Whether A B C D is flat, convex and turned the same way at every corner.
    private static bool FitsQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        var normal = Vector3.Cross(b - a, c - a);
        float length = normal.Length();

        if (!(length > 1e-5f))
            return false;

        normal /= length;

        return MathF.Abs(Vector3.Dot(d - a, normal)) <= PlaneTolerance
            && Vector3.Dot(Vector3.Cross(b - a, c - b), normal) > 0
            && Vector3.Dot(Vector3.Cross(c - b, d - c), normal) > 0
            && Vector3.Dot(Vector3.Cross(d - c, a - d), normal) > 0
            && Vector3.Dot(Vector3.Cross(a - d, b - a), normal) > 0;
    }
}
