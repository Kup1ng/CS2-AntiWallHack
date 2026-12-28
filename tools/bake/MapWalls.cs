using System.Numerics;
using AntiWallHack.Sight;
using ByDexter.Shared.Source2;

namespace AntiWallHack.Baking;

/// <summary>Takes the faces that stop a line of sight out of a map's collision, with VisBaker's readers.</summary>
public static class MapWalls
{
    /// <summary>
    /// Takes the sight geometry out of a world_physics resource: every hull and mesh that <see cref="Rules.Stops"/>
    /// takes for a wall.
    /// Solids narrower than <paramref name="least"/> units in two directions are left out (tools only).
    /// </summary>
    public static void Read(byte[] physics, FaceList sight, List<(Vector3, Vector3, Vector3)>? triangles = null, float least = 0)
    {
        var block = Source2Resource.FindBlock(physics, "PHYS") ?? Source2Resource.FindBlock(physics, "DATA")
            ?? throw new InvalidDataException("world_physics has no PHYS block");
        var document = Kv3Binary.Load(physics, block.Offset, block.Size);
        var attributes = new AttributeScanner();
        document.Walk(attributes);
        var geometry = new GeometryScanner([.. Enumerable.Range(0, attributes.Attributes.Count).Where(i => Rules.Stops(attributes.Attributes[i].Group, attributes.Attributes[i].InteractAs.Count))]);
        document.Walk(geometry);

        foreach (var mesh in geometry.Meshes)
        {
            var indices = least > 0 ? Large(mesh.Vertices, mesh.Triangles, least) : mesh.Triangles;
            sight.AddMesh(mesh.Vertices, indices);

            for (int i = 0; triangles != null && i + 2 < indices.Length; i += 3)
                triangles.Add((mesh.Vertices[indices[i]], mesh.Vertices[indices[i + 1]], mesh.Vertices[indices[i + 2]]));
        }

        foreach (var hull in geometry.Hulls)
            if (hull.Positions.Length > 0 && Wide(hull.Positions.Aggregate(Vector3.Min), hull.Positions.Aggregate(Vector3.Max), least))
                AddHull(hull, sight, triangles);
    }

    private static bool Wide(Vector3 min, Vector3 max, float least)
    {
        var size = max - min;
        return (size.X >= least ? 1 : 0) + (size.Y >= least ? 1 : 0) + (size.Z >= least ? 1 : 0) >= 2;
    }

    // The triangles of a mesh's pieces (triangles joined by shared corners) that are wide enough.
    private static int[] Large(Vector3[] vertices, int[] indices, float least)
    {
        int[] parent = [.. Enumerable.Range(0, vertices.Length)];

        int Root(int v)
        {
            while (parent[v] != v)
                v = parent[v] = parent[parent[v]];

            return v;
        }

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            parent[Root(indices[i + 1])] = Root(indices[i]);
            parent[Root(indices[i + 2])] = Root(indices[i]);
        }

        var boxes = new Dictionary<int, (Vector3 Min, Vector3 Max)>();

        for (int v = 0; v < vertices.Length; v++)
        {
            var box = boxes.GetValueOrDefault(Root(v), (new Vector3(float.MaxValue), new Vector3(float.MinValue)));
            boxes[Root(v)] = (Vector3.Min(box.Item1, vertices[v]), Vector3.Max(box.Item2, vertices[v]));
        }

        var kept = new List<int>(indices.Length);

        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            var (min, max) = boxes[Root(indices[i])];

            if (Wide(min, max, least))
                kept.AddRange(indices[i], indices[i + 1], indices[i + 2]);
        }

        return [.. kept];
    }

    // A hull's faces are loops of half edges: next, twin, vertex and face, one byte each.
    private static void AddHull(ClipHull hull, FaceList sight, List<(Vector3, Vector3, Vector3)>? triangles)
    {
        int edges = hull.Edges.Length / 4;
        var middle = hull.Positions.Aggregate(Vector3.Zero, (sum, p) => sum + p) / hull.Positions.Length;
        var done = new HashSet<int>();
        var loop = new List<Vector3>();

        for (int e = 0; e < edges; e++)
        {
            if (!done.Add(hull.Edges[e * 4 + 3]))
                continue;

            loop.Clear();
            int at = e;

            for (int guard = 0; guard < 256; guard++)
            {
                loop.Add(hull.Positions[hull.Edges[at * 4 + 2]]);
                at = hull.Edges[at * 4];

                if (at == e || at >= edges)
                    break;
            }

            if (at != e)
                throw new InvalidDataException("A hull's face is not a closed loop");

            sight.AddPolygon(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(loop), middle);

            for (int k = 1; triangles != null && k + 1 < loop.Count; k++)
            {
                var (a, b, c) = (loop[0], loop[k], loop[k + 1]);
                bool outward = Vector3.Dot(Vector3.Cross(b - a, c - a), a - middle) >= 0;
                triangles.Add(outward ? (a, b, c) : (a, c, b));
            }
        }
    }
}
