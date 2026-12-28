using System.Numerics;
using System.Runtime.CompilerServices;

namespace AntiWallHack;

// density: false for a copy whose cells come straight from the game's bytes (SmokeCells) and that no slow walk reads.
internal sealed class SmokeVolume(bool density = true)
{
    public Vector3 Center;
    public float Age;
    public float StartTime;
    public readonly byte[] Opaque = new byte[4096];
    public readonly float[] Density = density ? new float[32768] : [];

    // Fork (speed): what Contribution needs from a cell, prepared once per tick by SmokeOcclusion.Prepare. Cell[i] is 1
    // for an opaque cell, else Math.Clamp(Density[i] / 50, 0, 1), the same expression upstream evaluates per step.
    // Blocks has one bit per 4x4x4 block (Morton index >> 6), set when any of its cells is above 0.1: a cell at or
    // below 0.1 changes nothing in the walk, so a clear block's cells are not loaded at all.
    public readonly float[] Cell = new float[32768];
    public readonly ulong[] Blocks = new ulong[8];

    // Fork (speed): world-space box around every block with a cell above 0.1, one cell wider on each side (Prepare).
    // A line that misses it visits no such cell, so the walk would return 0; Contribution returns 0 without walking.
    // Empty when no cell is above 0.1 (OccupiedMin > OccupiedMax).
    public Vector3 OccupiedMin;
    public Vector3 OccupiedMax;

    // For the sight tree: boxes in which every cell stops a line by itself (SmokeWalls), low x y z and high x y z each,
    // and whether they were drawn from the cells as they are now.
    public readonly float[] Boxes = new float[24];
    public bool Measured;
}

internal static class SmokeOcclusion
{
    public static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    private static bool WorldSized(Vector3 p) => MathF.Abs(p.X) <= 65536 && MathF.Abs(p.Y) <= 65536 && MathF.Abs(p.Z) <= 65536;

    public static int Morton(int x, int y, int z)
    {
        int result = 0;

        for (int bit = 0; bit < 5; bit++)
            result |= ((x >> bit) & 1) << (bit * 3) | ((y >> bit) & 1) << (bit * 3 + 1) | ((z >> bit) & 1) << (bit * 3 + 2);

        return result;
    }

    // Morton(x, y, z) == MortonX[x] | MortonY[y] | MortonZ[z]: the three interleaved bit sets are disjoint.
    private static readonly int[] MortonX = BuildMorton(0), MortonY = BuildMorton(1), MortonZ = BuildMorton(2);

    private static int[] BuildMorton(int shift)
    {
        var table = new int[32];

        for (int v = 0; v < 32; v++)
            for (int bit = 0; bit < 5; bit++)
                table[v] |= ((v >> bit) & 1) << (bit * 3 + shift);

        return table;
    }

    // Fork (speed): fills volume.Cell and volume.Blocks from Opaque and Density. Called once per captured volume per tick.
    public static void Prepare(SmokeVolume volume)
    {
        var cells = volume.Cell;
        var density = volume.Density;
        var opaque = volume.Opaque;
        var blocks = volume.Blocks;

        Array.Clear(blocks);

        for (int i = 0; i < cells.Length; i++)
        {
            float cell = (opaque[i >> 3] & (1 << (i & 7))) != 0 ? 1f : Math.Clamp(density[i] / 50, 0, 1);
            cells[i] = cell;

            if (cell > 0.1f)
                blocks[i >> 12] |= 1UL << ((i >> 6) & 63);
        }

        Bound(volume);
    }

    // Fork (speed): the box around the volume's occupied blocks.
    public static void Bound(SmokeVolume volume)
    {
        var blocks = volume.Blocks;
        volume.Measured = false;

        // Block b (Morton index >> 6) covers cells 4 * (bx, by, bz) to + 3, its coordinates interleaved in b's 9 bits.
        int lowX = 8, lowY = 8, lowZ = 8, highX = -1, highY = -1, highZ = -1;

        for (int b = 0; b < 512; b++)
        {
            if ((blocks[b >> 6] & (1UL << (b & 63))) == 0)
                continue;

            int bx = (b & 1) | ((b >> 2) & 2) | ((b >> 4) & 4);
            int by = ((b >> 1) & 1) | ((b >> 3) & 2) | ((b >> 5) & 4);
            int bz = ((b >> 2) & 1) | ((b >> 4) & 2) | ((b >> 6) & 4);
            lowX = Math.Min(lowX, bx); lowY = Math.Min(lowY, by); lowZ = Math.Min(lowZ, bz);
            highX = Math.Max(highX, bx); highY = Math.Max(highY, by); highZ = Math.Max(highZ, bz);
        }

        var minimum = volume.Center - new Vector3(320);

        if (highX < 0)
        {
            volume.OccupiedMin = new Vector3(1);
            volume.OccupiedMax = new Vector3(-1);
            return;
        }

        // Cells (4 * low - 1) to (4 * high + 4) inclusive: one cell of margin covers the walk's clamped start cell and
        // rounding at cell edges.
        volume.OccupiedMin = minimum + new Vector3(lowX * 4 - 1, lowY * 4 - 1, lowZ * 4 - 1) * 20;
        volume.OccupiedMax = minimum + new Vector3(highX * 4 + 5, highY * 4 + 5, highZ * 4 + 5) * 20;
    }

    // True when the segment origin + direction * [entry, exit] meets the box (slab test, as Clip).
    private static bool Touches(Vector3 low, Vector3 high, Vector3 origin, Vector3 direction, float entry, float exit)
    {
        if (low.X > high.X)
            return false;

        return TouchesAxis(low.X, high.X, origin.X, direction.X, ref entry, ref exit)
            && TouchesAxis(low.Y, high.Y, origin.Y, direction.Y, ref entry, ref exit)
            && TouchesAxis(low.Z, high.Z, origin.Z, direction.Z, ref entry, ref exit);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TouchesAxis(float lo, float hi, float p, float d, ref float entry, ref float exit)
    {
        if (MathF.Abs(d) < 1e-7f) return !(p < lo || p > hi);
        float a = (lo - p) / d, b = (hi - p) / d;

        entry = MathF.Max(entry, MathF.Min(a, b));
        exit = MathF.Min(exit, MathF.Max(a, b));

        return !(entry > exit);
    }

    // Fork (speed): Clip unrolled over X, Y and Z with the components read directly instead of through Vector3's
    // indexer, which costs about 1.2 us per call on the server (awh_smoke_probe replay). The same float operations in
    // the same order on the same values, so the result and both outs are bit-identical to Clip's (also checked by
    // awh_smoke_probe replay).
    public static bool ClipFast(Vector3 center, Vector3 origin, Vector3 direction, out float entry, out float exit)
    {
        entry = 0; exit = 1;

        return ClipAxis(center.X, origin.X, direction.X, ref entry, ref exit)
            && ClipAxis(center.Y, origin.Y, direction.Y, ref entry, ref exit)
            && ClipAxis(center.Z, origin.Z, direction.Z, ref entry, ref exit);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ClipAxis(float c, float p, float d, ref float entry, ref float exit)
    {
        float lo = c - 320, hi = c + 320;

        if (MathF.Abs(d) < 1e-7f) return !(p < lo || p > hi);
        float a = (lo - p) / d, b = (hi - p) / d;

        entry = MathF.Max(entry, MathF.Min(a, b));
        exit = MathF.Min(exit, MathF.Max(a, b));

        return !(entry >= exit);
    }

    private static float Smooth(float x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    public static float AgeScale(float age) => Smooth((age - 0.6f) / 1.4f) * Smooth((21.5f - age) / 5);

    public static bool ClearedByExplosion(SmokeVolume volume, Vector3 center, float time, float now) => ClearedByExplosion(volume.Center, volume.StartTime, center, time, now);

    public static bool ClearedByExplosion(Vector3 smoke, float started, Vector3 center, float time, float now) => time >= started && now >= time && now - time <= 3 && Vector3.DistanceSquared(center, Vector3.Clamp(center, smoke - new Vector3(320), smoke + new Vector3(320))) <= 10000;

    public static bool Clip(Vector3 center, Vector3 origin, Vector3 direction, out float entry, out float exit)
    {
        entry = 0; exit = 1;

        for (int axis = 0; axis < 3; axis++)
        {
            float lo = center[axis] - 320, hi = center[axis] + 320;
            float d = direction[axis], p = origin[axis];

            if (MathF.Abs(d) < 1e-7f) { if (p < lo || p > hi) return false; continue; }
            float a = (lo - p) / d, b = (hi - p) / d;

            entry = MathF.Max(entry, MathF.Min(a, b));
            exit = MathF.Min(exit, MathF.Max(a, b));

            if (entry >= exit) 
                return false;
        }

        return true;
    }

    // Fork (speed): the same walk as ContributionUpstream with the same float operations in the same order, returning
    // the bit-identical value; it reads volume.Cell and volume.Blocks (Prepare) instead of Opaque and Density, keeps the
    // walk state in locals instead of stackalloc spans, and looks Morton indices up. awh_smoke_check compares the two on
    // every call.
    public static float Contribution(SmokeVolume volume, Vector3 origin, Vector3 target, float advance)
    {
        var direction = target - origin;

        if (!Finite(origin) || !Finite(target) || !Finite(direction) || !float.IsFinite(advance)) return 0;

        float scale = AgeScale(volume.Age + MathF.Max(advance, 0));

        if (scale <= 0 || direction.LengthSquared() < 1e-8f || !ClipFast(volume.Center, origin, direction, out float entry, out float exit)) return 0;

        // No cell above 0.1 near the segment: upstream's walk would end with accumulated == 0 and return 0 * scale.
        // The box's one-cell margin covers the walk's float error only for world-sized lines: past about 1e8 units its
        // steps drift by more than a cell (review of 2026-12-03), so lines with a coordinate beyond 65536 (CS2's world
        // ends at 16384) always walk.
        if (WorldSized(origin) && WorldSized(target) && !Touches(volume.OccupiedMin, volume.OccupiedMax, origin, direction, entry, exit)) return 0;

        var minimum = volume.Center - new Vector3(320);

        float t = entry;

        if (entry > 0) t += MathF.Min(1 / direction.Length(), exit - entry);

        var start = origin + direction * t;

        int cellX = Math.Clamp((int)MathF.Floor((start.X - minimum.X) / 20), 0, 31);
        int cellY = Math.Clamp((int)MathF.Floor((start.Y - minimum.Y) / 20), 0, 31);
        int cellZ = Math.Clamp((int)MathF.Floor((start.Z - minimum.Z) / 20), 0, 31);

        float dx = direction.X, dy = direction.Y, dz = direction.Z;
        int stepX = Math.Sign(dx), stepY = Math.Sign(dy), stepZ = Math.Sign(dz);
        float nextX = dx == 0 ? float.PositiveInfinity : t + (minimum.X + (cellX + (dx > 0 ? 1 : 0)) * 20 - start.X) / dx;
        float nextY = dy == 0 ? float.PositiveInfinity : t + (minimum.Y + (cellY + (dy > 0 ? 1 : 0)) * 20 - start.Y) / dy;
        float nextZ = dz == 0 ? float.PositiveInfinity : t + (minimum.Z + (cellZ + (dz > 0 ? 1 : 0)) * 20 - start.Z) / dz;
        float deltaX = dx == 0 ? float.PositiveInfinity : 20 / MathF.Abs(dx);
        float deltaY = dy == 0 ? float.PositiveInfinity : 20 / MathF.Abs(dy);
        float deltaZ = dz == 0 ? float.PositiveInfinity : 20 / MathF.Abs(dz);

        var cells = volume.Cell;
        var blocks = volume.Blocks;
        float accumulated = 0;

        for (int visited = 0; visited < 128; visited++)
        {
            if ((uint)cellX >= 32 || (uint)cellY >= 32 || (uint)cellZ >= 32) break;

            int index = MortonX[cellX] | MortonY[cellY] | MortonZ[cellZ];

            if ((blocks[index >> 12] & (1UL << ((index >> 6) & 63))) != 0)
            {
                float cell = cells[index];

                if (cell >= 0.8f) 
                    return scale;

                if (cell > 0.1f)
                {
                    accumulated += cell;

                    if (accumulated >= 0.2f) 
                        return scale;
                }
            }

            float crossing = MathF.Min(nextX, MathF.Min(nextY, nextZ));

            if (crossing >= exit) 
                break;

            if (nextX == crossing) { cellX += stepX; nextX += deltaX; }
            if (nextY == crossing) { cellY += stepY; nextY += deltaY; }
            if (nextZ == crossing) { cellZ += stepZ; nextZ += deltaZ; }
        }
        
        return accumulated * scale;
    }

    // Upstream's walk, unchanged (the reference for awh_smoke_check). Returns an approximate density contribution, not a
    // renderer opacity value.
    public static float ContributionUpstream(SmokeVolume volume, Vector3 origin, Vector3 target, float advance)
    {
        var direction = target - origin;

        if (!Finite(origin) || !Finite(target) || !Finite(direction) || !float.IsFinite(advance)) return 0;

        float scale = AgeScale(volume.Age + MathF.Max(advance, 0));

        if (scale <= 0 || direction.LengthSquared() < 1e-8f || !Clip(volume.Center, origin, direction, out float entry, out float exit)) return 0;

        var minimum = volume.Center - new Vector3(320);

        float t = entry;

        if (entry > 0) t += MathF.Min(1 / direction.Length(), exit - entry);

        var start = origin + direction * t;

        Span<int> cell = stackalloc int[3];
        Span<int> step = stackalloc int[3];
        Span<float> next = stackalloc float[3];
        Span<float> delta = stackalloc float[3];

        for (int axis = 0; axis < 3; axis++)
        {
            cell[axis] = Math.Clamp((int)MathF.Floor((start[axis] - minimum[axis]) / 20), 0, 31);

            float d = direction[axis];

            step[axis] = Math.Sign(d);
            next[axis] = d == 0 ? float.PositiveInfinity : t + (minimum[axis] + (cell[axis] + (d > 0 ? 1 : 0)) * 20 - start[axis]) / d;
            delta[axis] = d == 0 ? float.PositiveInfinity : 20 / MathF.Abs(d);
        }

        float accumulated = 0;

        for (int visited = 0; visited < 128; visited++)
        {
            if ((uint)cell[0] >= 32 || (uint)cell[1] >= 32 || (uint)cell[2] >= 32) break;

            int index = Morton(cell[0], cell[1], cell[2]);

            if ((volume.Opaque[index >> 3] & (1 << (index & 7))) != 0) 
                return scale;

            float density = Math.Clamp(volume.Density[index] / 50, 0, 1);

            if (density >= 0.8f) 
                return scale;

            if (density > 0.1f)
            {
                accumulated += density;

                if (accumulated >= 0.2f) 
                    return scale;
            }

            float crossing = MathF.Min(next[0], MathF.Min(next[1], next[2]));

            if (crossing >= exit) 
                break;
                
            // Advance tied axes together, avoiding cells touched only at an edge.
            for (int axis = 0; axis < 3; axis++)
                if (next[axis] == crossing) { cell[axis] += step[axis]; next[axis] += delta[axis]; }
        }
        
        return accumulated * scale;
    }
}
