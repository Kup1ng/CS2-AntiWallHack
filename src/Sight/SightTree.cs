using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace AntiWallHack.Sight;

/// <summary>
/// A map's static sight geometry in an eight-way box tree, held in native memory (nothing for the garbage collector to
/// walk). It answers which face stops a line (<see cref="Blocker"/>) and how far a line gets (<see cref="Fraction"/>).
/// Reading is free of locks and of the engine: any thread may ask, as long as nobody disposes the tree meanwhile.
/// </summary>
/// <remarks>
/// The face test is watertight: two faces that share an edge compute that edge from the same numbers with only the sign
/// changed, and a line exactly on it belongs to both, so no line slips between them. A line that meets no face, starts
/// behind one, or overruns the walk's stack is reported as clear, never as blocked.
/// </remarks>
public sealed unsafe partial class SightTree : IDisposable
{
    // A node: min x, max x, min y, max y, min z, max z of eight children (48 floats), then their eight links.
    private const int NodeFloats = 64, LinkFloats = 48;

    // A block: four faces as corner[4] x axis[3] x lane[4].
    private const int BlockFloats = 48;
    private const int Empty = int.MinValue;
    private const int StackSize = 256;

    /// <summary>A line that gets this far is clear (the rule of the plugin: 0.99 of the way counts as arrived).</summary>
    public const float Arrived = 0.99f;

    // How far a wall's fourth corner may be from the plane of the others; less than what it is drawn in by.
    private const float Uneven = 1f / 64;

    // Boxes are widened by this much, which is more than the rounding of a coordinate inside a CS2 map.
    private const float Widen = 1f / 32;

    // One piece of memory, our own or a mapped file: the nodes, the blocks, for every lane of every block the number of
    // its grown wall, and the walls (twelve floats each).
    private byte* memory;
    private readonly float* nodes, blocks, walls;
    private readonly int* wallOf;
    private readonly int nodeCount, blockCount;

    /// <summary>Faces in the tree.</summary>
    public int Faces { get; }

    /// <summary>Grown walls (see <see cref="WallGrower"/>); fewer than faces.</summary>
    public int Walls { get; }

    /// <summary>Bytes of native memory held.</summary>
    public long Bytes => Size(nodeCount, blockCount, Walls);

    private static long Size(long nodeCount, long blockCount, long wallCount) => 4 * (nodeCount * NodeFloats + blockCount * (BlockFloats + BlockLanes) + wallCount * 12);

    /// <summary>Builds the tree. Throws when the list is empty.</summary>
    public SightTree(FaceList list, CancellationToken cancellation = default)
    {
        var built = new SightTreeBuilder(list, cancellation);
        var grower = new WallGrower(list.Faces, cancellation);
        var numbers = new Dictionary<int, int>();

        for (int face = 0; face < list.Faces.Count; face++)
            numbers.TryAdd(grower.Root(face), numbers.Count);

        (Faces, Walls, nodeCount, blockCount) = (list.Faces.Count, numbers.Count, built.WideNodes.Count, built.Blocks.Count);
        memory = (byte*)NativeMemory.AlignedAlloc((nuint)Bytes, 64);
        nodes = (float*)memory;
        blocks = nodes + (long)nodeCount * NodeFloats;
        wallOf = (int*)(blocks + (long)blockCount * BlockFloats);
        walls = (float*)(wallOf + (long)blockCount * BlockLanes);

        for (int n = 0; n < built.WideNodes.Count; n++)
        {
            float* node = nodes + (long)n * NodeFloats;
            var children = built.WideNodes[n].Children;

            for (int i = 0; i < 8; i++)
            {
                bool some = i < children.Count;

                for (int axis = 0; axis < 3; axis++)
                {
                    // An empty slot is a box turned inside out, which no line meets.
                    node[axis * 16 + i] = some ? children[i].Min[axis] - Widen : 1e30f;
                    node[axis * 16 + 8 + i] = some ? children[i].Max[axis] + Widen : -1e30f;
                }

                ((int*)node)[LinkFloats + i] = some ? children[i].Link : Empty;
                node[LinkFloats + 8 + i] = 0;
            }
        }

        for (int b = 0; b < built.Blocks.Count; b++)
        {
            float* block = blocks + (long)b * BlockFloats;
            var faces = built.Blocks[b];

            for (int i = 0; i < BlockLanes; i++)
            {
                wallOf[b * BlockLanes + i] = i < faces.Length ? numbers[grower.Root(faces[i])] : -1;

                // An unused lane is a face shrunk to a point: it has no plane, so nothing hits it.
                var f = i < faces.Length ? list.Faces[faces[i]] : Point(list.Faces[faces[0]].A);
                Put(block, 0, i, f.A);
                Put(block, 1, i, f.B);
                Put(block, 2, i, f.C);
                Put(block, 3, i, f.D);
            }
        }

        foreach (var (root, number) in numbers)
        {
            var wall = grower.Wall(root).DrawnIn(1f / 64);

            // A wall used with a wrong plane would hide what stands in front of it. Shrunk to a point it hides nobody, and the
            // faces it was made of still stop their lines.
            if (!(wall.Unevenness <= Uneven))
                wall = Point(wall.A);

            var to = new Span<Vector3>(walls + (long)number * 12, 4);
            (to[0], to[1], to[2], to[3]) = (wall.A, wall.B, wall.C, wall.D);
        }
    }

    private static FaceList.Face Point(Vector3 at) => new(at, at, at, at);

    private const int BlockLanes = SightTreeBuilder.BlockFaces;

    private static void Put(float* block, int corner, int lane, Vector3 value)
    {
        block[corner * 12 + lane] = value.X;
        block[corner * 12 + 4 + lane] = value.Y;
        block[corner * 12 + 8 + lane] = value.Z;
    }

    /// <summary>Numbers a face can have, some of them of none (tools and tests).</summary>
    public int Lanes => blockCount * BlockLanes;

    /// <summary>Whether a number below <see cref="Lanes"/> is a face's.</summary>
    public bool Holds(int face) => wallOf[face] >= 0;

    /// <summary>
    /// The grown wall that holds a face found by <see cref="Blocker"/>, a sixty-fourth of a unit smaller all round: a line
    /// along its edge is left to the tree, so that a remembered wall stops no line the tree lets through.
    /// </summary>
    public ref readonly FaceList.Face Wall(int face) => ref *(FaceList.Face*)(walls + (long)wallOf[face] * 12);

    // What a walk needs of its line: the axis it runs along most (z), the two others in the order that keeps the turning
    // sense, and the shear that lays the line onto that axis.
    private readonly struct Line
    {
        public readonly Vector128<float> Ox, Oy, Oz, Sx, Sy;
        public readonly int X, Y, Z;
        public readonly Vector3 Origin, Direction;

        public Line(Vector3 from, Vector3 direction)
        {
            Origin = from;
            Direction = direction;
            var size = Vector3.Abs(direction);
            Z = size.X > size.Y ? (size.X > size.Z ? 0 : 2) : (size.Y > size.Z ? 1 : 2);
            X = Z == 2 ? 0 : Z + 1;
            Y = X == 2 ? 0 : X + 1;

            if (direction[Z] < 0)
                (X, Y) = (Y, X);

            Ox = Vector128.Create(from[X]);
            Oy = Vector128.Create(from[Y]);
            Oz = Vector128.Create(from[Z]);
            Sx = Vector128.Create(direction[X] / direction[Z]);
            Sy = Vector128.Create(direction[Y] / direction[Z]);
        }
    }

    /// <summary>
    /// A face that stops the line from <paramref name="from"/> to <paramref name="to"/> before it has arrived, or -1 when
    /// the line is clear. Not the nearest one: the first the walk meets.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization), SkipLocalsInit]
    public int Blocker(Vector3 from, Vector3 to)
    {
        var direction = to - from;

        if (!Walkable(from, direction))
            return -1;

        var line = new Line(from, direction);
        var box = new Slabs(from, direction, Arrived);
        int* stack = stackalloc int[StackSize];
        int top = 1;
        stack[0] = 0;

        while (top > 0)
        {
            float* node = nodes + (long)stack[--top] * NodeFloats;
            uint bits = box.Meets(node, box.Limit);

            while (bits != 0)
            {
                int link = ((int*)node)[LinkFloats + BitOperations.TrailingZeroCount(bits)];
                bits &= bits - 1;

                if (link >= 0)
                {
                    if (top == StackSize)
                        return -1;

                    stack[top++] = link;
                    continue;
                }

                uint hits = Hits(blocks + (long)~link * BlockFloats, in line, Vector128.Create(Arrived), out _);

                if (hits != 0)
                    return ~link * 4 + BitOperations.TrailingZeroCount(hits);
            }
        }

        return -1;
    }

    /// <summary>How much of the way from one point to the other is clear: 1 when no face is in the way.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization), SkipLocalsInit]
    public float Fraction(Vector3 from, Vector3 to)
    {
        var direction = to - from;

        if (!Walkable(from, direction))
            return 1;

        var line = new Line(from, direction);
        var box = new Slabs(from, direction, 1);
        float best = 1;
        int* stack = stackalloc int[StackSize];
        int top = 1;
        stack[0] = 0;

        while (top > 0)
        {
            float* node = nodes + (long)stack[--top] * NodeFloats;
            uint bits = box.Meets(node, Vector256.Create(best));

            while (bits != 0)
            {
                int link = ((int*)node)[LinkFloats + BitOperations.TrailingZeroCount(bits)];
                bits &= bits - 1;

                if (link >= 0)
                {
                    if (top == StackSize)
                        return 1;

                    stack[top++] = link;
                    continue;
                }

                uint hits = Hits(blocks + (long)~link * BlockFloats, in line, Vector128.Create(best), out var at);

                for (; hits != 0; hits &= hits - 1)
                    best = MathF.Min(best, at[BitOperations.TrailingZeroCount(hits)]);
            }
        }

        return best;
    }

    private static bool Walkable(Vector3 from, Vector3 direction) =>
        float.IsFinite(from.X + from.Y + from.Z) && float.IsFinite(direction.X + direction.Y + direction.Z) && direction.LengthSquared() > 1e-8f;

    // The line against eight boxes at once.
    private readonly struct Slabs
    {
        private readonly Vector256<float> ox, oy, oz, ix, iy, iz;
        private readonly int nx, ny, nz;
        public readonly Vector256<float> Limit;

        public Slabs(Vector3 from, Vector3 direction, float limit)
        {
            ox = Vector256.Create(from.X);
            oy = Vector256.Create(from.Y);
            oz = Vector256.Create(from.Z);
            ix = Vector256.Create(Inverse(direction.X));
            iy = Vector256.Create(Inverse(direction.Y));
            iz = Vector256.Create(Inverse(direction.Z));
            nx = direction.X < 0 ? 8 : 0;
            ny = direction.Y < 0 ? 24 : 16;
            nz = direction.Z < 0 ? 40 : 32;
            Limit = Vector256.Create(limit);
        }

        private static float Inverse(float d) => MathF.Abs(d) < 1e-20f ? 1e20f : 1 / d;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint Meets(float* node, Vector256<float> limit)
        {
            // The near side of a child is its minimum or its maximum by the direction's sign; "^ 8" is the other one.
            var enter = Vector256.MaxNative(
                Vector256.MaxNative((Vector256.LoadAligned(node + nx) - ox) * ix, (Vector256.LoadAligned(node + ny) - oy) * iy),
                Vector256.MaxNative((Vector256.LoadAligned(node + nz) - oz) * iz, Vector256<float>.Zero));
            var leave = Vector256.MinNative(
                Vector256.MinNative((Vector256.LoadAligned(node + (nx ^ 8)) - ox) * ix, (Vector256.LoadAligned(node + (ny ^ 8)) - oy) * iy),
                Vector256.MinNative((Vector256.LoadAligned(node + (nz ^ 8)) - oz) * iz, limit));
            return Vector256.LessThanOrEqual(enter, leave).ExtractMostSignificantBits();
        }
    }

    // The line against four faces: inside all four edges, coming from the front, and before the limit. The edges are
    // tested in the line's own sheared frame, so most faces end after a few operations.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Hits(float* block, in Line line, Vector128<float> limit, out Vector128<float> at)
    {
        int x = line.X * 4, y = line.Y * 4, z = line.Z * 4;
        var az = Vector128.LoadAligned(block + z) - line.Oz;
        var bz = Vector128.LoadAligned(block + 12 + z) - line.Oz;
        var cz = Vector128.LoadAligned(block + 24 + z) - line.Oz;
        var dz = Vector128.LoadAligned(block + 36 + z) - line.Oz;
        var ax = (Vector128.LoadAligned(block + x) - line.Ox) - line.Sx * az;
        var ay = (Vector128.LoadAligned(block + y) - line.Oy) - line.Sy * az;
        var bx = (Vector128.LoadAligned(block + 12 + x) - line.Ox) - line.Sx * bz;
        var by = (Vector128.LoadAligned(block + 12 + y) - line.Oy) - line.Sy * bz;
        var cx = (Vector128.LoadAligned(block + 24 + x) - line.Ox) - line.Sx * cz;
        var cy = (Vector128.LoadAligned(block + 24 + y) - line.Oy) - line.Sy * cz;
        var dx = (Vector128.LoadAligned(block + 36 + x) - line.Ox) - line.Sx * dz;
        var dy = (Vector128.LoadAligned(block + 36 + y) - line.Oy) - line.Sy * dz;
        var zero = Vector128<float>.Zero;
        // Each product pair is written so that the neighbour's edge gives the exact opposite (no fused operations here).
        var inside = Vector128.LessThanOrEqual(ax * by - bx * ay, zero) & Vector128.LessThanOrEqual(bx * cy - cx * by, zero)
            & Vector128.LessThanOrEqual(cx * dy - dx * cy, zero) & Vector128.LessThanOrEqual(dx * ay - ax * dy, zero);

        if (inside == Vector128<float>.Zero)
        {
            at = zero;
            return 0;
        }

        return Planes(block, in line, limit, inside, out at);
    }

    private static uint Planes(float* block, in Line line, Vector128<float> limit, Vector128<float> inside, out Vector128<float> at)
    {
        var ax = Vector128.LoadAligned(block);
        var ay = Vector128.LoadAligned(block + 4);
        var az = Vector128.LoadAligned(block + 8);
        var ux = Vector128.LoadAligned(block + 12) - ax;
        var uy = Vector128.LoadAligned(block + 16) - ay;
        var uz = Vector128.LoadAligned(block + 20) - az;
        var vx = Vector128.LoadAligned(block + 24) - ax;
        var vy = Vector128.LoadAligned(block + 28) - ay;
        var vz = Vector128.LoadAligned(block + 32) - az;
        var nx = uy * vz - uz * vy;
        var ny = uz * vx - ux * vz;
        var nz = ux * vy - uy * vx;
        var speed = nx * line.Direction.X + ny * line.Direction.Y + nz * line.Direction.Z;
        var gap = nx * (ax - Vector128.Create(line.Origin.X)) + ny * (ay - Vector128.Create(line.Origin.Y)) + nz * (az - Vector128.Create(line.Origin.Z));
        at = gap / speed;
        var zero = Vector128<float>.Zero;
        return (inside & Vector128.LessThan(speed, zero) & Vector128.LessThan(gap, zero) & Vector128.LessThan(at, limit)).ExtractMostSignificantBits();
    }

    /// <summary>Frees the native memory; the tree answers nothing after this.</summary>
    public void Dispose()
    {
        Free();
        GC.SuppressFinalize(this);
    }

    ~SightTree() => Free();

    private void Free()
    {
        if (memory != null && mapping == null)
            NativeMemory.AlignedFree(memory);

        memory = null;
        Unmap();
    }
}
