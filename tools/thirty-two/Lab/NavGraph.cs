using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>The walkable polygons of a map with their neighbours: places to stand and ways between them.</summary>
public sealed class NavGraph
{
    private readonly List<Vector3[]> polygons;
    private readonly List<(int To, Vector3 Through)>[] ways;
    private readonly int[] walkable;
    private readonly double[] areas;
    private readonly Vector3[] centres;

    /// <summary>Polygons in the largest connected part, the only ones used.</summary>
    public int Count => walkable.Length;

    /// <summary>Share of the map's walkable area that the largest connected part holds.</summary>
    public double Share { get; }

    /// <summary>Links the polygons that share an edge (or touch along one).</summary>
    public NavGraph(List<Vector3[]> polygons)
    {
        this.polygons = polygons;
        ways = new List<(int, Vector3)>[polygons.Count];
        centres = [.. polygons.Select(p => p.Aggregate(Vector3.Zero, (s, v) => s + v) / p.Length)];
        var cells = new Dictionary<(int, int), List<int>>();

        for (int i = 0; i < polygons.Count; i++)
        {
            ways[i] = [];
            var (low, high) = Box(polygons[i]);

            for (int x = Cell(low.X - 2); x <= Cell(high.X + 2); x++)
                for (int y = Cell(low.Y - 2); y <= Cell(high.Y + 2); y++)
                {
                    if (!cells.TryGetValue((x, y), out var list))
                        cells[(x, y)] = list = [];
                    list.Add(i);
                }
        }

        foreach (var list in cells.Values)
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                    Link(list[i], list[j]);

        double[] size = [.. polygons.Select(Area)];
        walkable = Largest(size);
        areas = new double[walkable.Length];
        double sum = 0;

        for (int i = 0; i < walkable.Length; i++)
            areas[i] = sum += size[walkable[i]];

        Share = sum / size.Sum();
    }

    private static int Cell(float v) => (int)MathF.Floor(v / 256);

    private static (Vector3 Low, Vector3 High) Box(Vector3[] p) => (p.Aggregate(Vector3.Min), p.Aggregate(Vector3.Max));

    private static double Area(Vector3[] p)
    {
        double sum = 0;

        for (int k = 1; k + 1 < p.Length; k++)
            sum += 0.5 * Math.Abs((double)(p[k].X - p[0].X) * (p[k + 1].Y - p[0].Y) - (double)(p[k].Y - p[0].Y) * (p[k + 1].X - p[0].X));

        return sum;
    }

    // Two edges that lie on each other for at least eight units, at about the same height, are a way through.
    private void Link(int a, int b)
    {
        if (ways[a].Any(w => w.To == b))
            return;

        Vector3[] p = polygons[a], q = polygons[b];

        for (int i = 0; i < p.Length; i++)
        {
            Vector3 s = p[i], e = p[(i + 1) % p.Length];
            var along = new Vector2(e.X - s.X, e.Y - s.Y);
            float length = along.Length();

            if (length < 8)
                continue;

            along /= length;

            for (int j = 0; j < q.Length; j++)
            {
                Vector3 u = q[j], v = q[(j + 1) % q.Length];
                float Off(Vector3 w) => MathF.Abs((w.X - s.X) * along.Y - (w.Y - s.Y) * along.X);
                float At(Vector3 w) => (w.X - s.X) * along.X + (w.Y - s.Y) * along.Y;

                if (Off(u) > 1 || Off(v) > 1)
                    continue;

                float from = MathF.Max(0, MathF.Min(At(u), At(v))), to = MathF.Min(length, MathF.Max(At(u), At(v)));

                if (to - from < 8)
                    continue;

                var through = Vector3.Lerp(s, e, (from + to) / 2 / length);
                float there = At(v) == At(u) ? u.Z : u.Z + (v.Z - u.Z) * ((from + to) / 2 - At(u)) / (At(v) - At(u));

                if (MathF.Abs(there - through.Z) > 20)
                    continue;

                ways[a].Add((b, through));
                ways[b].Add((a, through));
                return;
            }
        }
    }

    private int[] Largest(double[] size)
    {
        var part = new int[polygons.Count];
        double most = 0;
        int best = 0;

        for (int i = 0, id = 0; i < part.Length; i++)
        {
            if (part[i] != 0)
                continue;

            part[i] = ++id;
            double sum = 0;
            var open = new Stack<int>([i]);

            while (open.TryPop(out int at))
            {
                sum += size[at];

                foreach (var (to, _) in ways[at])
                    if (part[to] == 0)
                    {
                        part[to] = id;
                        open.Push(to);
                    }
            }

            if (sum > most)
                (most, best) = (sum, id);
        }

        return [.. Enumerable.Range(0, part.Length).Where(i => part[i] == best)];
    }

    /// <summary>A random place, every square unit as likely as the next.</summary>
    public (int Polygon, Vector3 At) Place(Random random)
    {
        int i = Array.BinarySearch(areas, random.NextDouble() * areas[^1]);
        int polygon = walkable[Math.Min(i < 0 ? ~i : i, walkable.Length - 1)];
        var p = polygons[polygon];
        int k = 1 + random.Next(p.Length - 2);
        float u = random.NextSingle(), v = random.NextSingle();

        if (u + v > 1)
            (u, v) = (1 - u, 1 - v);

        return (polygon, p[0] + (p[k] - p[0]) * u + (p[k + 1] - p[0]) * v);
    }

    /// <summary>The way from one place to another as corner points, or null when there is none.</summary>
    public List<Vector3>? Way(int from, Vector3 start, int to, Vector3 end)
    {
        var cost = new Dictionary<int, float> { [from] = 0 };
        var back = new Dictionary<int, (int From, Vector3 Through)>();
        var open = new PriorityQueue<int, float>();
        open.Enqueue(from, 0);

        while (open.TryDequeue(out int at, out _))
        {
            if (at == to)
                break;

            var here = back.TryGetValue(at, out var came) ? came.Through : start;

            foreach (var (next, through) in ways[at])
            {
                float g = cost[at] + Vector3.Distance(here, through);

                if (cost.TryGetValue(next, out float known) && known <= g)
                    continue;

                cost[next] = g;
                back[next] = (at, through);
                open.Enqueue(next, g + Vector3.Distance(through, end));
            }
        }

        if (from != to && !back.ContainsKey(to))
            return null;

        var way = new List<Vector3> { end };

        for (int at = to; at != from; at = back[at].From)
            way.Add(back[at].Through);

        way.Reverse();
        return way;
    }

    /// <summary>Whether a point stands on the largest part, seen from above, near its height.</summary>
    public bool Inside(int polygon, Vector3 at)
    {
        var p = polygons[polygon];
        bool inside = false;

        for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
        {
            if ((p[i].Y > at.Y) != (p[j].Y > at.Y) && at.X < (p[j].X - p[i].X) * (at.Y - p[i].Y) / (p[j].Y - p[i].Y) + p[i].X)
                inside = !inside;
        }

        return inside;
    }

    /// <summary>The polygon a point stands on: the one given, else one of its neighbours, else -1.</summary>
    public int Step(int polygon, Vector3 at)
    {
        if (Inside(polygon, at))
            return polygon;

        foreach (var (to, _) in ways[polygon])
            if (Inside(to, at))
                return to;

        return -1;
    }

    /// <summary>The middle of a polygon.</summary>
    public Vector3 Centre(int polygon) => centres[polygon];
}
