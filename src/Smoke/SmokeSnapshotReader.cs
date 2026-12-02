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

internal static class SmokeSnapshotReader
{
    public const int FrameBytes = 0x80000;

    // Largest distance between the header's centre and the detonation position that still counts as the same point.
    // On build 2000951 (2026-11-30) the two were bit-identical.
    public const float CentreTolerance = 1f;

    public static SmokeRead Read(nint entity, int volumeOffset, float now, Vector3 detonation, SmokeVolume output, byte[] frameBuffer)
    {
        if (entity <= 0 || entity > nint.MaxValue - volumeOffset - 240 || !float.IsFinite(now) || !SmokeOcclusion.Finite(detonation)) 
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
                return SmokeRead.NotThisSmoke;

            long storageValue = BitConverter.ToInt64(header[112..]);
            int frame = BitConverter.ToInt32(header[236..]);
            float started = BitConverter.ToSingle(header[12..]);

            var center = new Vector3(BitConverter.ToSingle(header[212..]), BitConverter.ToSingle(header[216..]), BitConverter.ToSingle(header[220..]));

            float age = now - started;

            if (frame is not (0 or 1) || storageValue <= 0 || storageValue > long.MaxValue - 0x103008 || !SmokeOcclusion.Finite(center) || !float.IsFinite(age) || age < -0.25f || age > 30) 
                return SmokeRead.Invalid;

            nint storage = (nint)storageValue;

            if (!SmokeMemory.Read(storage + 8, output.Opaque) || !SmokeMemory.Read(storage + 0x3008 + frame * FrameBytes, frameBuffer) || !SmokeMemory.Read(volume, finalHeader)) 
                return SmokeRead.Invalid;

            if (!header.SequenceEqual(finalHeader)) 
                continue;

            if (!DecodeDensity(frameBuffer, output.Density)) 
                return SmokeRead.Invalid;

            output.Center = center; output.Age = age; output.StartTime = started;

            return SmokeRead.Ok;
        }

        return SmokeRead.Invalid;
    }

    public static bool DecodeDensity(ReadOnlySpan<byte> bytes, Span<float> density)
    {
        if (bytes.Length != FrameBytes || density.Length != 32768) 
            return false;

        var values = MemoryMarshal.Cast<byte, float>(bytes);

        for (int i = 0; i < density.Length; i++)
        {
            float value = values[i * 4];

            if (!float.IsFinite(value) || value < 0) 
                return false;
                
            density[i] = value;
        }

        return true;
    }
}
