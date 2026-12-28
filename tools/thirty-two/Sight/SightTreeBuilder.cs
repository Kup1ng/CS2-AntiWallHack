using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>
/// Builds the eight-way box tree of <see cref="SightTree"/> from a <see cref="FaceList"/>: a binary tree split by the
/// surface area heuristic over 16 bins, folded into eight-way nodes, its leaves blocks of up to four faces. It runs once
/// per map, on the loader's thread.
/// </summary>
internal sealed class SightTreeBuilder
{
    private const int Bins = 16;

    /// <summary>Faces per leaf block.</summary>
    public const int BlockFaces = 4;

    private struct Node
    {
        public Vector3 Min, Max;
        public int Left, First, Count;
    }

    private readonly int[] order;
    private readonly Vector3[] mins, maxs, centres;
    private readonly List<Node> nodes = [];

    /// <summary>The folded nodes, each up to eight children.</summary>
    public List<Wide> WideNodes { get; } = [];

    /// <summary>The leaf blocks, each the numbers of up to four faces.</summary>
    public List<int[]> Blocks { get; } = [];

    /// <summary>One child of a folded node: a node (index at or above 0) or a block (the complement of its index).</summary>
    public readonly record struct Child(Vector3 Min, Vector3 Max, int Link);

    /// <summary>One folded node.</summary>
    public sealed class Wide
    {
        /// <summary>Its children, at most eight.</summary>
        public readonly List<Child> Children = [];
    }

    public SightTreeBuilder(FaceList list, CancellationToken cancellation)
    {
        var faces = list.Faces;

        if (faces.Count == 0)
            throw new InvalidDataException("The map has no face that stops a line of sight");

        order = new int[faces.Count];
        mins = new Vector3[faces.Count];
        maxs = new Vector3[faces.Count];
        centres = new Vector3[faces.Count];

        for (int i = 0; i < faces.Count; i++)
        {
            var f = faces[i];
            order[i] = i;
            mins[i] = Vector3.Min(Vector3.Min(f.A, f.B), Vector3.Min(f.C, f.D));
            maxs[i] = Vector3.Max(Vector3.Max(f.A, f.B), Vector3.Max(f.C, f.D));
            centres[i] = (mins[i] + maxs[i]) * 0.5f;
        }

        nodes.Add(Bound(0, faces.Count));
        var pending = new Stack<int>();
        pending.Push(0);

        while (pending.TryPop(out int at))
        {
            if ((at & 1023) == 0)
                cancellation.ThrowIfCancellationRequested();

            if (Split(at))
            {
                pending.Push(nodes[at].Left);
                pending.Push(nodes[at].Left + 1);
            }
        }

        Fold(cancellation);
    }

    private Node Bound(int first, int count)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        for (int i = first; i < first + count; i++)
        {
            min = Vector3.Min(min, mins[order[i]]);
            max = Vector3.Max(max, maxs[order[i]]);
        }

        return new Node { Min = min, Max = max, Left = -1, First = first, Count = count };
    }

    private static float Area(Vector3 min, Vector3 max)
    {
        var s = max - min;
        return s.X * s.Y + s.Y * s.Z + s.Z * s.X;
    }

    // Leaves are read as whole blocks, so a side costs its number of blocks, not of faces.
    private static float Cost(int count) => (count + BlockFaces - 1) / BlockFaces + 0.25f * count / BlockFaces;

    private bool Split(int at)
    {
        var node = nodes[at];

        if (node.Count <= BlockFaces)
            return false;

        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);

        for (int i = node.First; i < node.First + node.Count; i++)
        {
            low = Vector3.Min(low, centres[order[i]]);
            high = Vector3.Max(high, centres[order[i]]);
        }

        float best = float.MaxValue, cut = 0;
        int axis = -1;
        Span<int> count = stackalloc int[Bins];
        Span<Vector3> min = stackalloc Vector3[Bins], max = stackalloc Vector3[Bins];
        Span<float> rightCost = stackalloc float[Bins];

        for (int a = 0; a < 3; a++)
        {
            float from = low[a], width = high[a] - from;

            if (!(width > 1e-4f))
                continue;

            count.Clear();
            min.Fill(new Vector3(float.MaxValue));
            max.Fill(new Vector3(float.MinValue));
            float scale = Bins / width;

            for (int i = node.First; i < node.First + node.Count; i++)
            {
                int f = order[i], bin = Math.Clamp((int)((centres[f][a] - from) * scale), 0, Bins - 1);
                count[bin]++;
                min[bin] = Vector3.Min(min[bin], mins[f]);
                max[bin] = Vector3.Max(max[bin], maxs[f]);
            }

            var sideMin = new Vector3(float.MaxValue);
            var sideMax = new Vector3(float.MinValue);
            int side = 0;

            for (int b = Bins - 1; b > 0; b--)
            {
                side += count[b];
                sideMin = Vector3.Min(sideMin, min[b]);
                sideMax = Vector3.Max(sideMax, max[b]);
                rightCost[b] = side == 0 ? float.NaN : Cost(side) * Area(sideMin, sideMax);
            }

            sideMin = new Vector3(float.MaxValue);
            sideMax = new Vector3(float.MinValue);
            side = 0;

            for (int b = 1; b < Bins; b++)
            {
                side += count[b - 1];
                sideMin = Vector3.Min(sideMin, min[b - 1]);
                sideMax = Vector3.Max(sideMax, max[b - 1]);

                if (side == 0 || float.IsNaN(rightCost[b]))
                    continue;

                float cost = Cost(side) * Area(sideMin, sideMax) + rightCost[b];

                if (cost < best)
                {
                    best = cost;
                    axis = a;
                    cut = from + b / scale;
                }
            }
        }

        int left = node.First;

        if (axis >= 0)
        {
            for (int i = node.First; i < node.First + node.Count; i++)
            {
                if (centres[order[i]][axis] < cut)
                {
                    (order[i], order[left]) = (order[left], order[i]);
                    left++;
                }
            }
        }

        // Faces with one centre (or a cut that rounding put at an end) are halved by their order.
        if (left == node.First || left == node.First + node.Count)
            left = node.First + node.Count / 2;

        node.Left = nodes.Count;
        nodes[at] = node;
        nodes.Add(Bound(node.First, left - node.First));
        nodes.Add(Bound(left, node.First + node.Count - left));
        return true;
    }

    // Opens the child with the largest surface until a node has eight, then lays the nodes out depth first, so that a
    // walk down the tree reads memory that lies close together.
    private void Fold(CancellationToken cancellation)
    {
        var pending = new Stack<(int Binary, Wide Parent, int Slot)>();
        pending.Push((0, null!, -1));

        while (pending.TryPop(out var item))
        {
            if ((WideNodes.Count & 1023) == 0)
                cancellation.ThrowIfCancellationRequested();

            int link = WideNodes.Count;
            var wide = new Wide();
            WideNodes.Add(wide);

            if (item.Parent != null)
                item.Parent.Children[item.Slot] = item.Parent.Children[item.Slot] with { Link = link };

            var open = new List<int>(8);

            if (nodes[item.Binary].Left < 0)
                open.Add(item.Binary);
            else
                open.AddRange([nodes[item.Binary].Left, nodes[item.Binary].Left + 1]);

            while (open.Count < 8)
            {
                int best = -1;
                float area = -1;

                for (int i = 0; i < open.Count; i++)
                {
                    var n = nodes[open[i]];

                    if (n.Left >= 0 && Area(n.Min, n.Max) > area)
                    {
                        area = Area(n.Min, n.Max);
                        best = i;
                    }
                }

                if (best < 0)
                    break;

                int left = nodes[open[best]].Left;
                open[best] = left;
                open.Add(left + 1);
            }

            // The largest child is walked first (the walk takes the last slot first): the biggest walls hide the most.
            open.Sort((x, y) => Area(nodes[x].Min, nodes[x].Max).CompareTo(Area(nodes[y].Min, nodes[y].Max)));

            foreach (int binary in open)
            {
                var n = nodes[binary];

                if (n.Left < 0)
                {
                    wide.Children.Add(new Child(n.Min, n.Max, ~Blocks.Count));
                    Blocks.Add(order[n.First..(n.First + n.Count)]);
                }
                else
                {
                    wide.Children.Add(new Child(n.Min, n.Max, 0));
                    pending.Push((binary, wide, wide.Children.Count - 1));
                }
            }
        }
    }
}
