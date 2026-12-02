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
