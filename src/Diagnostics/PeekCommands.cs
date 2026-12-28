using System.Globalization;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;

namespace AntiWallHack;

public sealed partial class Plugin
{
    // awh_peek's probe; it runs only while PeekProbe.Active is true (the hot path's only cost when off is that test).
    private PeekProbe? peek;

    // Called after a pass's withholds and before awh_compare's reference runs, so the probe sees the filter's state
    // exactly as it was decided. The probe never throws (it turns itself off).
    private void RunPeek(VisibilityMap? map, int tick)
    {
        if (peek != null && visibility != null)
            peek.Run(visibility, map, mapName, tick);
    }

    private void OnPeekCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer)
        {
            context.Reply("[AntiWallHack] awh_peek is a server console command.");
            return;
        }

        switch (Argument(context))
        {
            case "on":
                int budget = 1024;

                if (context.Args.Length > 1 && (!int.TryParse(context.Args[1].Trim().Trim('"'), NumberStyles.Integer, CultureInfo.InvariantCulture, out budget) || budget is < PeekTrace.TruthPoints or > 16384))
                {
                    context.Reply($"[awh-peek] budget must be {PeekTrace.TruthPoints}..16384 traces per tick.");
                    return;
                }

                if (visibility == null)
                {
                    context.Reply("[awh-peek] could not start: the filter is not loaded.");
                    return;
                }

                peek = new PeekProbe(Core, budget);
                PeekProbe.Active = true;
                Reply(context, $"[awh-peek] on (budget {budget} traces per tick): compares each pass's withholds with the real line of sight; the probe's traces run inside the transmit call, so do not read awh_perf timings while it is on.");
                break;
            case "off":
                PeekProbe.Active = false;

                if (peek != null && visibility != null)
                    Core.Logger.LogInformation("{Message}", peek.Status(config));

                context.Reply("[awh-peek] off (counters kept; awh_peek report still prints them, awh_peek on starts over).");
                break;
            case "status":
                Reply(context, peek == null || visibility == null ? "[awh-peek] off." : peek.Status(config));
                break;
            case "report":
                if (peek == null)
                {
                    context.Reply("[awh-peek] no data; run awh_peek on first.");
                    return;
                }

                foreach (var line in peek.Report(config))
                    Reply(context, line);

                break;
            case "reset":
                peek?.ResetCounters();
                context.Reply("[awh-peek] counters cleared.");
                break;
            default:
                context.Reply($"[awh-peek] usage: awh_peek on [budget]|off|status|report|reset (test only, not saved; now {(PeekProbe.Active ? "on" : "off")})");
                break;
        }
    }

    private void Reply(ICommandContext context, string line)
    {
        Core.Logger.LogInformation("{Message}", line);
        context.Reply(line);
    }
}
