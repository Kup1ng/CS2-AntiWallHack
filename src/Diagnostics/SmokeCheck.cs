using System.Numerics;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

namespace AntiWallHack;

// Test only (awh_smoke_probe check on|off|status): on every smoke walk the filter makes, also runs upstream's walk
// (SmokeOcclusion.ContributionUpstream) on the same volume and line and compares the two floats bit for bit. The
// filter always uses the fast walk's value; this only counts and logs.
internal static class SmokeCheck
{
    public static bool On;

    /// <summary>Test only (awh_smoke_probe record): IsBlocked stores its lines here until the buffer is full.</summary>
    public static bool Recording;
    public static int Recorded;
    public static readonly Vector3[] RecordedStart = new Vector3[8192];
    public static readonly Vector3[] RecordedEnd = new Vector3[8192];
    public static readonly float[] RecordedPrediction = new float[8192];

    public static void Record(Vector3 start, Vector3 end, float prediction)
    {
        if (Recorded >= RecordedStart.Length)
        {
            Recording = false;
            return;
        }

        RecordedStart[Recorded] = start;
        RecordedEnd[Recorded] = end;
        RecordedPrediction[Recorded] = prediction;
        Recorded++;
    }

    public static long Calls;
    public static long Mismatches;
    private static int logged;

    public static void Reset()
    {
        Calls = 0;
        Mismatches = 0;
        logged = 0;
    }

    public static void Compare(ISwiftlyCore core, SmokeVolume volume, Vector3 start, Vector3 end, float advance, float fast)
    {
        float upstream = SmokeOcclusion.ContributionUpstream(volume, start, end, advance);
        Calls++;

        if (BitConverter.SingleToInt32Bits(upstream) == BitConverter.SingleToInt32Bits(fast))
            return;

        Mismatches++;

        if (logged < 10)
        {
            logged++;
            core.Logger.LogWarning("[awh-smoke] check mismatch: fast {Fast:R} upstream {Upstream:R} line ({Ax} {Ay} {Az}) -> ({Bx} {By} {Bz}) advance {Advance:R} centre ({Cx} {Cy} {Cz}) age {Age:R}",
                fast, upstream, start.X, start.Y, start.Z, end.X, end.Y, end.Z, advance, volume.Center.X, volume.Center.Y, volume.Center.Z, volume.Age);
        }
    }
}
