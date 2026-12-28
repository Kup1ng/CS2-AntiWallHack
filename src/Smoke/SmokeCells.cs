using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace AntiWallHack;

/// <summary>
/// Turns the engine's density frame (32,768 cells of four numbers, of which only the first is the density) into what a
/// walk through the smoke needs, in one go and eight cells at a time: the same values as SmokeSnapshotReader's
/// DecodeDensity followed by <see cref="SmokeOcclusion.Prepare"/>, but for SmokeVolume.Density, which only the
/// diagnostics of the older check read.
/// </summary>
internal static unsafe class SmokeCells
{
    private const int Cells = 32768, Block = 64;

    /// <summary>
    /// Fills the volume's cells, blocks and occupied box from its opaque mask and the frame. False when the frame holds
    /// anything but finite numbers from zero up: then it is no smoke. <paramref name="dense"/> counts the cells above zero.
    /// </summary>
    [SkipLocalsInit]
    public static bool Decode(ReadOnlySpan<byte> frame, SmokeVolume volume, out int dense)
    {
        dense = 0;

        if (frame.Length != Cells * 16)
            return false;

        Array.Clear(volume.Blocks);

        fixed (byte* from = frame)
        fixed (byte* opaque = volume.Opaque)
        fixed (float* cells = volume.Cell)
        {
            for (int at = 0; at < Cells; at += Block)
            {
                float* values = (float*)from + at * 4;
                float* to = cells + at;
                var any = Vector256<uint>.Zero;

                for (int i = 0; i < Block * 4; i += 8)
                    any |= Vector256.Load((uint*)values + i);

                // Most of the cube is empty air.
                if (any == Vector256<uint>.Zero && *(ulong*)(opaque + at / 8) == 0)
                {
                    new Span<float>(to, Block).Clear();
                    continue;
                }

                bool occupied = false;

                for (int i = 0; i < Block; i += 8)
                {
                    var density = First(values + i * 4);

                    var sound = Vector256.GreaterThanOrEqual(density, Vector256<float>.Zero) & Vector256.LessThanOrEqual(density, Vector256.Create(float.MaxValue));

                    if (sound.ExtractMostSignificantBits() != 255)
                        return false;

                    dense += BitOperations.PopCount(Vector256.GreaterThan(density, Vector256<float>.Zero).ExtractMostSignificantBits());
                    var lanes = Vector256.Create(1, 2, 4, 8, 16, 32, 64, 128);
                    var full = Vector256.Equals(Vector256.Create((int)opaque[(at + i) / 8]) & lanes, lanes).AsSingle();
                    var cell = Vector256.ConditionalSelect(full, Vector256<float>.One, Vector256.Min(density / Vector256.Create(50f), Vector256<float>.One));
                    cell.Store(to + i);
                    occupied |= Vector256.GreaterThan(cell, Vector256.Create(0.1f)).ExtractMostSignificantBits() != 0;
                }

                if (occupied)
                    volume.Blocks[at >> 12] |= 1UL << ((at >> 6) & 63);
            }
        }

        SmokeOcclusion.Bound(volume);
        return true;
    }

    // The first of each four numbers, of eight cells in a row.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> First(float* v)
    {
        if (!Avx2.IsSupported)
            return Vector256.Create(v[0], v[4], v[8], v[12], v[16], v[20], v[24], v[28]);

        var low = Avx.UnpackLow(Vector256.Load(v), Vector256.Load(v + 8)).AsDouble();
        var high = Avx.UnpackLow(Vector256.Load(v + 16), Vector256.Load(v + 24)).AsDouble();
        // Cells 0 2 4 6 in the low half, 1 3 5 7 in the high one.
        return Avx2.PermuteVar8x32(Avx.UnpackLow(low, high).AsSingle(), Vector256.Create(0, 4, 1, 5, 2, 6, 3, 7));
    }
}
