using System.Runtime.InteropServices;

namespace AntiWallHack;

// Release 1.0.5: on Linux, the VIS loader's worker thread is kept off the CPU the game thread ran on when the load
// started. It prefers CPUs 3 and 4 of the process's allowed set, else any allowed CPU but the game's; on any failure
// (other OS, a thread-pool thread, no CPU captured, a libc call failing) the worker keeps its affinity.
internal static class WorkerAffinity
{
    private const int MaskBytes = 128;

    [DllImport("libc", EntryPoint = "sched_getcpu")]
    private static extern int GetCpu();

    [DllImport("libc", EntryPoint = "sched_getaffinity")]
    private static extern unsafe int GetAffinity(int tid, nuint size, byte* mask);

    [DllImport("libc", EntryPoint = "sched_setaffinity")]
    private static extern unsafe int SetAffinity(int tid, nuint size, byte* mask);

    // The CPU the calling (game) thread runs on, -1 when unknown.
    public static int CaptureGameCpu()
    {
        try
        {
            return OperatingSystem.IsLinux() ? GetCpu() : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    internal static bool Select(ReadOnlySpan<byte> allowed, Span<byte> selected, int gameCpu)
    {
        selected.Clear();

        if (selected.Length != allowed.Length || gameCpu < 0 || gameCpu >= allowed.Length * 8)
            return false;

        bool any = false;

        for (int cpu = 3; cpu <= 4 && cpu < allowed.Length * 8; cpu++)
        {
            if (cpu != gameCpu && (allowed[cpu >> 3] & (1 << (cpu & 7))) != 0)
            {
                selected[cpu >> 3] |= (byte)(1 << (cpu & 7));
                any = true;
            }
        }

        if (!any)
        {
            for (int cpu = 0; cpu < allowed.Length * 8; cpu++)
            {
                if (cpu != gameCpu && (allowed[cpu >> 3] & (1 << (cpu & 7))) != 0)
                {
                    selected[cpu >> 3] |= (byte)(1 << (cpu & 7));
                    any = true;
                }
            }
        }

        return any;
    }

    // Applies the selection to the calling thread (tid 0); true when the affinity was set.
    public static unsafe bool ApplyToWorker(int gameCpu)
    {
        if (!OperatingSystem.IsLinux() || Thread.CurrentThread.IsThreadPoolThread || gameCpu < 0)
            return false;

        try
        {
            Span<byte> allowed = stackalloc byte[MaskBytes];
            Span<byte> selected = stackalloc byte[MaskBytes];
            allowed.Clear();

            fixed (byte* allowedMask = allowed)
            fixed (byte* selectedMask = selected)
            {
                return GetAffinity(0, MaskBytes, allowedMask) == 0 && Select(allowed, selected, gameCpu) && SetAffinity(0, MaskBytes, selectedMask) == 0;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }
}
