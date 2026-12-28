using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

/// <summary>
/// While awh_perf collects: says of a tick that took long what took long in it, and what else happened to the game's thread
/// meanwhile. A tick that was slow because the thread had to wait (another process on its core, a page that was not in memory,
/// the garbage collector) is told apart from one in which the plugin had much to do.
/// </summary>
internal static class SlowTicks
{
    private const double SlowMilliseconds = 2.5;
    private const int Lines = 200, This = 1;

    private static int told;
    private static Usage before;
    private static TimeSpan pause, jit;
    private static long methods;
    private static string after = "";

    /// <summary>The plugin's work of a tick begins.</summary>
    public static void Begin()
    {
        (pause, jit, methods) = (GC.GetTotalPauseDuration(), JitInfo.GetCompilationTime(true), JitInfo.GetCompiledMethodCount(true));
        before = Read();
    }

    /// <summary>The tick is over; its times are still there.</summary>
    public static void End(ILogger logger, long whole, ReadOnlySpan<long> times, ReadOnlySpan<long> longest, ReadOnlySpan<string> names, long walks, long engine)
    {
        double milliseconds = whole * 1000.0 / Stopwatch.Frequency;

        if (milliseconds < SlowMilliseconds || told >= Lines)
            return;

        told++;
        var line = new StringBuilder(512);
        var culture = CultureInfo.InvariantCulture;
        line.Append(culture, $"[AntiWallHack][perf] slow tick {milliseconds:F2} ms, walks {walks}, engine lines {engine}, {after} | us (longest single call):");

        for (int i = 0; i < times.Length; i++)
            if (times[i] * 10_000 >= Stopwatch.Frequency)
                line.Append(culture, $" {names[i]}={times[i] * 1e6 / Stopwatch.Frequency:F0}({longest[i] * 1e6 / Stopwatch.Frequency:F0})");

        logger.LogInformation("{Message}", line.ToString());
    }

    /// <summary>The plugin's work of the tick has ended; only counted further when it was slow.</summary>
    public static void Stop(long whole)
    {
        if (whole * 1000.0 / Stopwatch.Frequency < SlowMilliseconds)
            return;

        var now = Read();
        after = string.Create(CultureInfo.InvariantCulture, $"on the processor {(now.Busy - before.Busy) / 1000.0:F2} ms, taken off it {now.Taken - before.Taken}, waited {now.Waited - before.Waited}, page faults {now.Soft - before.Soft}+{now.Hard - before.Hard}, gc {(GC.GetTotalPauseDuration() - pause).TotalMilliseconds:F2} ms, compiled here {JitInfo.GetCompiledMethodCount(true) - methods} in {(JitInfo.GetCompilationTime(true) - jit).TotalMilliseconds:F2} ms");
    }

    private static Usage Read()
    {
        var usage = default(Usage);
        return OperatingSystem.IsLinux() && getrusage(This, ref usage) == 0 ? usage : default;
    }

    // struct rusage of Linux on x64: times in seconds and microseconds, then counts.
    [StructLayout(LayoutKind.Sequential, Size = 144)]
    private struct Usage
    {
        public long UserSeconds, UserMicros, SystemSeconds, SystemMicros, Peak, Shared, Data, Stack, Soft, Hard, Swaps, In, Out, Sent, Received, Signals, Waited, Taken;

        public readonly long Busy => (UserSeconds + SystemSeconds) * 1_000_000 + UserMicros + SystemMicros;
    }

    [DllImport("libc", EntryPoint = "getrusage")]
    private static extern int getrusage(int who, ref Usage usage);
}
