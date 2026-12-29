using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared;

namespace AntiWallHack;

/// <summary>
/// awh_peek (test only): after each pass's withhold decisions, compares what the filter withholds from each evaluated
/// viewer with the real line of sight (PeekTrace.Truth) and measures how many ticks before the real sight opens each
/// reveal comes. It only reads the filter's state (see PeekAccess) and uses its own traces and budget, so no withheld
/// set, pair verdict, deadline, trace counter or smoke budget of the filter changes. Any exception turns it off.
/// </summary>
internal sealed partial class PeekProbe
{
    /// <summary>The hot path's only test: false unless awh_peek is on.</summary>
    public static bool Active;

    /// <summary>Ticks a reveal is watched for the truth to open.</summary>
    public const int WatchTicks = 128;

    /// <summary>Horizontal speed (units/s) from which a player counts as moving.</summary>
    public const float MovingSpeed = 30;

    private const int EventCapacity = 256;
    private const int LogCapacity = 300;
    private const int Pairs = 64 * 64;

    private readonly ISwiftlyCore core;
    private readonly PeekTrace tracer;

    // Per pair (viewer * 64 + target).
    private readonly int[] seenTick = new int[Pairs];
    private readonly int[] lastTick = new int[Pairs];
    private readonly bool[] wasWithheld = new bool[Pairs];
    private readonly int[] truthTick = new int[Pairs];
    private readonly bool[] truthVisible = new bool[Pairs];
    private readonly PeekEvent?[] open = new PeekEvent?[Pairs];
    private readonly int[] watchFrom = new int[Pairs];
    private readonly byte[] watchClass = new byte[Pairs];
    private readonly bool[] watchHuman = new bool[Pairs];
    private readonly int[] watchPing = new int[Pairs];

    private int currentTick = int.MinValue;
    private string map = "";
    private bool failed;

    public PeekProbe(ISwiftlyCore core, int budget)
    {
        this.core = core;
        tracer = new PeekTrace(core) { Budget = budget };
        ClearPairs();
        Started = DateTime.UtcNow;
    }

    /// <summary>The per-tick trace budget.</summary>
    public int Budget => tracer.Budget;

    /// <summary>Runs once per pass, after TryGetHidden and the withholds. Never throws.</summary>
    public void Run(PlayerVisibility visibility, VisibilityMap? visMap, string mapName, int tick)
    {
        if (failed)
            return;

        try
        {
            RunPass(visibility, visMap, mapName, tick);
        }
        catch (Exception error)
        {
            failed = true;
            Active = false;
            core.Logger.LogError(error, "[awh-peek] probe error; awh_peek turned itself off (the filter is not affected).");
        }
    }

    private void RunPass(PlayerVisibility visibility, VisibilityMap? visMap, string mapName, int tick)
    {
        if (tick != currentTick)
        {
            if (tick < currentTick)
                CloseAll();

            currentTick = tick;
            tracer.BeginTick();
            Ticks++;
        }

        map = mapName;
        Passes++;
        int rotation = tick & 63;

        for (int offset = 0; offset < 64; offset++)
        {
            int v = (offset + rotation) & 63;

            if (!visibility.PeekViewer(v) || visibility.PeekSnapshot(v) is not { } viewer)
                continue;

            for (int t = 0; t < 64; t++)
            {
                if (visibility.PeekFilters(v, t) && visibility.PeekSnapshot(t) is { } target)
                    Process(visibility, visMap, viewer, target, v, t, tick);
            }
        }

        tracer.Clear();
    }

    private void Process(PlayerVisibility visibility, VisibilityMap? visMap, PlayerSnapshot viewer, PlayerSnapshot target, int v, int t, int tick)
    {
        int i = v * 64 + t;

        // One look per pair per tick: a second pass in the same tick reuses the frame and the pair verdicts.
        if (seenTick[i] == tick)
            return;

        seenTick[i] = tick;

        if (lastTick[i] != tick - 1)
            Restart(i);

        lastTick[i] = tick;
        PairTicks++;

        bool pairHidden = visibility.PeekPairHidden(v, t, tick);
        bool withheld = pairHidden && visibility.PeekBundle(t);

        if (withheld)
            WithheldTicks++;

        var truth = PeekSight.Skipped;
        int point = -1;

        if (withheld || wasWithheld[i] || watchFrom[i] >= 0)
        {
            truth = tracer.Truth(viewer, target, tick, out point);

            if (truth == PeekSight.Skipped)
                BudgetSkips++;
        }

        bool human = !viewer.Player.IsFakeClient;

        if (withheld)
        {
            if (watchFrom[i] >= 0)
            {
                Rehidden++;
                watchFrom[i] = -1;
            }

            if (truth == PeekSight.Visible)
            {
                FalseHiddenTicks++;

                if (human)
                    Viewer(v).FalseHiddenTicks++;

                var current = open[i] ??= Open(visibility, visMap, viewer, target, tick, point);
                current.Length++;
            }
            else if (open[i] != null)
            {
                Close(i, truth == PeekSight.Hidden ? PeekStreakEnd.Unseen : PeekStreakEnd.Cut);
            }
        }
        else if (wasWithheld[i])
        {
            Reveals++;
            RevealBy[(int)Cause(visibility, v, t, pairHidden)]++;
            byte motion = Motion(viewer, target);
            int ping = human ? Ping(viewer) : -1;

            if (open[i] is { } late)
            {
                int length = late.Length;
                late.Ping = ping;
                Close(i, PeekStreakEnd.Revealed);
                Margin(v, -length, motion, human, ping);
            }
            else if (truthTick[i] == tick - 1 && !truthVisible[i] && truth != PeekSight.Skipped)
            {
                if (truth == PeekSight.Visible)
                {
                    Margin(v, 0, motion, human, ping);
                }
                else
                {
                    watchFrom[i] = tick;
                    watchClass[i] = motion;
                    watchHuman[i] = human;
                    watchPing[i] = ping;
                }
            }
            else
            {
                RevealUnmeasured++;
            }
        }
        else if (watchFrom[i] >= 0)
        {
            if (truth == PeekSight.Visible)
            {
                Margin(v, tick - watchFrom[i], watchClass[i], watchHuman[i], watchPing[i]);
                watchFrom[i] = -1;
            }
            else if (truth == PeekSight.Skipped)
            {
                WatchDropped++;
                watchFrom[i] = -1;
            }
            else if (tick - watchFrom[i] >= WatchTicks)
            {
                Never(v, watchClass[i], watchHuman[i], watchPing[i]);
                watchFrom[i] = -1;
            }
        }

        wasWithheld[i] = withheld;
        truthTick[i] = truth == PeekSight.Skipped ? int.MinValue : tick;
        truthVisible[i] = truth == PeekSight.Visible;
    }

    // What the filter answered for a pair that is no longer withheld this tick.
    private static PeekCause Cause(PlayerVisibility visibility, int v, int t, bool pairHidden) => visibility.PeekValue(v, t) switch
    {
        DirectVisibility.Visible => PeekCause.Visible,
        DirectVisibility.Unknown => PeekCause.Unknown,
        DirectVisibility.Held => PeekCause.Held,
        DirectVisibility.Hidden => pairHidden ? PeekCause.Bundle : PeekCause.Grace,
        _ => PeekCause.Unchecked
    };

    private PeekEvent Open(PlayerVisibility visibility, VisibilityMap? visMap, PlayerSnapshot viewer, PlayerSnapshot target, int tick, int point)
    {
        var settings = visibility.PeekSettings;
        PeekReason reason;
        float padding = settings.TablePadding;

        if (visibility.PeekWalled(viewer.Slot, target.Slot) is { } walled)
        {
            // The sight tree decided: its own lines tell a wall from a smoke.
            reason = walled ? PeekReason.Walls : PeekReason.Smoke;
            padding = settings.BoundsPadding;
        }
        else if (visMap != null && visMap.Blocked(viewer.Cell, viewer.PeekCell, target.Cell))
        {
            reason = PeekReason.Vis;
        }
        else
        {
            reason = tracer.FilterLines(viewer, target, padding) switch
            {
                PeekSight.Visible => PeekReason.Smoke,
                PeekSight.Hidden => PeekReason.Walls,
                _ => PeekReason.Unknown
            };
        }

        var smoke = visibility.PeekSmoke;
        var e = new PeekEvent
        {
            Map = map,
            Tick = tick,
            Viewer = viewer.Slot,
            Target = target.Slot,
            ViewerBot = viewer.Player.IsFakeClient,
            TargetBot = target.Player.IsFakeClient,
            Reason = reason,
            Distance = (target.Eye - viewer.Eye).Length(),
            ViewerSpeed = Horizontal(viewer),
            TargetSpeed = Horizontal(target),
            Lead = viewer.EyeLead.Length(),
            Padding = padding,
            SmokeVolumes = smoke.PeekAvailable ? smoke.PeekVolumes : -2,
            Point = point,
            ViewerX = (int)MathF.Round(viewer.Eye.X),
            ViewerY = (int)MathF.Round(viewer.Eye.Y),
            ViewerZ = (int)MathF.Round(viewer.Eye.Z),
            TargetX = (int)MathF.Round(target.Origin.X),
            TargetY = (int)MathF.Round(target.Origin.Y),
            TargetZ = (int)MathF.Round(target.Origin.Z)
        };

        Streaks++;
        StreaksBy[(int)reason]++;
        StreaksByPoint[point switch { 0 => 0, 1 => 1, PeekTrace.WeaponTipPoint => 2, _ => 3 }]++;
        events[eventNext++ % EventCapacity] = e;
        return e;
    }

    private void Close(int i, PeekStreakEnd end)
    {
        if (open[i] is not { } e)
            return;

        open[i] = null;
        e.End = end;

        switch (end)
        {
            case PeekStreakEnd.Revealed: LateStreaks.Add(e.Length); break;
            case PeekStreakEnd.Unseen: UnseenStreaks.Add(e.Length); break;
            default: CutStreaks++; break;
        }

        if (logged < LogCapacity)
        {
            logged++;
            core.Logger.LogInformation("{Message}", e.ToString());
        }
    }

    // Tracking of a pair starts over: an open streak is cut and a watched reveal is dropped.
    private void Restart(int i)
    {
        Close(i, PeekStreakEnd.Cut);

        if (watchFrom[i] >= 0)
            WatchDropped++;

        watchFrom[i] = -1;
        wasWithheld[i] = false;
        truthTick[i] = int.MinValue;
        truthVisible[i] = false;
    }

    /// <summary>A per-player invalidation (spawn, death, disconnect): every pair of the slot starts over.</summary>
    public void OnInvalidate(int slot)
    {
        if (slot is < 0 or >= 64)
            return;

        for (int other = 0; other < 64; other++)
        {
            Restart(slot * 64 + other);
            Restart(other * 64 + slot);
            lastTick[slot * 64 + other] = lastTick[other * 64 + slot] = int.MinValue;
        }
    }

    /// <summary>A filter reset: every pair starts over.</summary>
    public void OnFilterReset() => CloseAll();

    private void CloseAll()
    {
        for (int i = 0; i < Pairs; i++)
        {
            Restart(i);
            lastTick[i] = int.MinValue;
        }
    }

    private void ClearPairs()
    {
        Array.Fill(seenTick, int.MinValue);
        Array.Fill(lastTick, int.MinValue);
        Array.Fill(truthTick, int.MinValue);
        Array.Fill(watchFrom, -1);
        Array.Clear(wasWithheld);
        Array.Clear(truthVisible);
        Array.Clear(open);
    }

    private static float Horizontal(PlayerSnapshot s) => MathF.Sqrt(s.Velocity.X * s.Velocity.X + s.Velocity.Y * s.Velocity.Y);

    // 0 neither moving, 1 the viewer, 2 the target, 3 both.
    private static byte Motion(PlayerSnapshot viewer, PlayerSnapshot target) =>
        (byte)((Horizontal(viewer) >= MovingSpeed ? 1 : 0) | (Horizontal(target) >= MovingSpeed ? 2 : 0));

    // CCSPlayerController.m_iPing (ms, as the scoreboard shows it); -1 when unreadable.
    private static int Ping(PlayerSnapshot viewer)
    {
        try
        {
            return viewer.Player.Controller is { IsValid: true } controller ? (int)Math.Min(controller.Ping, 100000u) : -1;
        }
        catch (Exception)
        {
            return -1;
        }
    }
}
