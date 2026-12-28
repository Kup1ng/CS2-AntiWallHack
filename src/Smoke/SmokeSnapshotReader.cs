using System.Numerics;
using System.Runtime.InteropServices;

namespace AntiWallHack;

// Fork: Read no longer relies on a list of known server binaries (SmokeCompatibility). Every smoke must prove the
// layout itself: its private volume header's centre must equal the engine's own m_vSmokeDetonationPos (a schema
// field, so its offset follows every CS2 build) before anything else in the header is trusted.
internal enum SmokeRead
{
    Ok,
    // The header's centre is not this smoke's detonation position: this build keeps the volume elsewhere, or the
    // header is not written yet. The smoke is not used (it hides nobody); filtering goes on.
    NotThisSmoke,
    // The centre matches but the rest is invalid or unreadable: upstream's case, smoke filtering is turned off.
    Invalid,
}

// Which per-smoke check a NotThisSmoke failed (for the log).
internal enum SmokeMismatch
{
    None,
    Input,
    Centre,
    Start,
    Opaque,
}

internal static class SmokeSnapshotReader
{
    // The check behind the last NotThisSmoke (game thread only).
    public static SmokeMismatch LastMismatch;

    public const int FrameBytes = 0x80000;

    public const int HeaderBytes = 240;

    // Largest distance between the header's centre and the detonation position that still counts as the same point.
    // On build 2000951 (2026-11-30) the two were bit-identical.
    public const float CentreTolerance = 1f;

    // Largest gap between the header's start time and m_nSmokeEffectTickBegin's time (two ticks). On build 2000951 the
    // header held 58.891 for tick 3769 (3769 / 64 = 58.8906).
    public const float StartTolerance = 2f / 64 + 0.001f;

    // detonation and expectedStart come from schema fields (m_vSmokeDetonationPos, m_nSmokeEffectTickBegin x tick
    // interval): two fingerprints of the same smoke the private header must repeat before it is trusted. With cells the
    // volume is ready for a walk at once and its Density is left alone (SmokeCells); else the caller prepares it. headerCopy
    // takes the header this copy belongs to, for Unchanged.
    public static SmokeRead Read(nint entity, int volumeOffset, float now, Vector3 detonation, float expectedStart, SmokeVolume output, byte[] frameBuffer, bool cells = false, byte[]? headerCopy = null)
    {
        LastMismatch = SmokeMismatch.None;

        if (!SmokeOcclusion.Finite(detonation) || !float.IsFinite(expectedStart))
        {
            LastMismatch = SmokeMismatch.Input;
            return SmokeRead.NotThisSmoke;
        }

        if (entity <= 0 || entity > nint.MaxValue - volumeOffset - 240 || !float.IsFinite(now)) 
            return SmokeRead.Invalid;

        nint volume = entity + volumeOffset;
        Span<byte> header = stackalloc byte[240];
        Span<byte> finalHeader = stackalloc byte[240];

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!SmokeMemory.Read(volume, header)) 
                return SmokeRead.Invalid;

            var headerCentre = new Vector3(BitConverter.ToSingle(header[212..]), BitConverter.ToSingle(header[216..]), BitConverter.ToSingle(header[220..]));

            if (!SmokeOcclusion.Finite(headerCentre) || Vector3.DistanceSquared(headerCentre, detonation) > CentreTolerance * CentreTolerance)
            {
                LastMismatch = SmokeMismatch.Centre;
                return SmokeRead.NotThisSmoke;
            }

            long storageValue = BitConverter.ToInt64(header[112..]);
            int frame = BitConverter.ToInt32(header[236..]);
            float started = BitConverter.ToSingle(header[12..]);

            if (!float.IsFinite(started) || MathF.Abs(started - expectedStart) > StartTolerance)
            {
                LastMismatch = SmokeMismatch.Start;
                return SmokeRead.NotThisSmoke;
            }

            var center = headerCentre;

            float age = now - started;

            if (frame is not (0 or 1) || storageValue <= 0 || storageValue > long.MaxValue - 0x103008 || !float.IsFinite(age) || age < -0.25f || age > 30) 
                return SmokeRead.Invalid;

            nint storage = (nint)storageValue;

            if (!SmokeMemory.Read(storage + 8, output.Opaque) || !SmokeMemory.Read(storage + 0x3008 + frame * FrameBytes, frameBuffer) || !SmokeMemory.Read(volume, finalHeader)) 
                return SmokeRead.Invalid;

            if (!header.SequenceEqual(finalHeader)) 
                continue;

            output.Center = center; output.Age = age; output.StartTime = started;

            if (!(cells ? SmokeCells.Decode(frameBuffer, output, out int dense) : DecodeDensity(frameBuffer, output.Density, out dense)))
                return SmokeRead.Invalid;

            // The opaque mask has no range to check, and one set bit blocks a sight line: a mask beside an all-empty
            // density frame is not a smoke (on build 2000951 a live smoke had 1232 dense cells and 1117 opaque bits).
            if (dense == 0 && OpaqueBits(output.Opaque) > 0)
            {
                LastMismatch = SmokeMismatch.Opaque;
                return SmokeRead.NotThisSmoke;
            }

            if (headerCopy != null)
                header.CopyTo(headerCopy);

            return SmokeRead.Ok;
        }

        return SmokeRead.Invalid;
    }

    /// <summary>
    /// Whether a smoke still is as it was when the copy with this header was made. The game writes a smoke's cells
    /// between 2 and 27 times a second, bullets and all, and its header changes with every write (awh_smoke_probe watch).
    /// </summary>
    public static bool Unchanged(nint entity, int volumeOffset, ReadOnlySpan<byte> headerCopy)
    {
        Span<byte> header = stackalloc byte[HeaderBytes];
        return entity > 0 && entity <= nint.MaxValue - volumeOffset - HeaderBytes && SmokeMemory.Read(entity + volumeOffset, header) && header.SequenceEqual(headerCopy);
    }

    public static bool DecodeDensity(ReadOnlySpan<byte> bytes, Span<float> density, out int dense)
    {
        dense = 0;

        if (bytes.Length != FrameBytes || density.Length != 32768) 
            return false;

        var values = MemoryMarshal.Cast<byte, float>(bytes);

        for (int i = 0; i < density.Length; i++)
        {
            float value = values[i * 4];

            if (!float.IsFinite(value) || value < 0) 
                return false;
                
            density[i] = value;

            if (value > 0)
                dense++;
        }

        return true;
    }

    public static int OpaqueBits(ReadOnlySpan<byte> opaque)
    {
        int bits = 0;

        foreach (ulong word in MemoryMarshal.Cast<byte, ulong>(opaque))
            bits += System.Numerics.BitOperations.PopCount(word);

        return bits;
    }
}
