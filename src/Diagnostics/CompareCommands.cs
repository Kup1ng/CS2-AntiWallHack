using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;

namespace AntiWallHack;

public sealed partial class Plugin
{
    // awh_compare's harness while it is on, null when off (the only cost on the hot path is this null test).
    private CompareHarness? compare;

    private void OnCompareCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer)
        {
            context.Reply("[AntiWallHack] awh_compare is a server console command.");
            return;
        }

        switch (Argument(context))
        {
            case "on":
                if (compare != null)
                {
                    context.Reply("[awh-compare] already on. " + compare.Status());
                    return;
                }

                if (visibility == null)
                {
                    context.Reply("[awh-compare] could not start: the filter is not loaded.");
                    return;
                }

                try
                {
                    compare = new CompareHarness(Core, config, visibility);
                }
                catch (Exception error)
                {
                    Core.Logger.LogError(error, "[awh-compare] could not create the upstream reference; compare stays off.");
                    context.Reply("[awh-compare] could not start: " + error.Message);
                    return;
                }

                context.Reply("[awh-compare] on: upstream (the newer 1.0.5 build) runs after the fork on every pass; counting starts at the next filter reset (round start or end, freeze time, warmup, map change) at which both sides' smoke state agrees (armed=1). One line every 5 s in the server log.");
                break;
            case "off":
                if (compare != null)
                    Core.Logger.LogInformation("{Message}", compare.Status());

                compare = null;
                context.Reply("[awh-compare] off.");
                break;
            case "selftest":
                if (compare == null)
                {
                    context.Reply("[awh-compare] off; run awh_compare on first.");
                    return;
                }

                compare.RequestSelftest();
                context.Reply("[awh-compare] selftest set: the next recipient both pipelines filter with a shared hidden entity gets one index dropped from and one added to the fork's copied set; look for the selftest line.");
                break;
            case "status":
                string status = compare?.Status() ?? "[awh-compare] off.";
                Core.Logger.LogInformation("{Message}", status);
                context.Reply(status);
                break;
            default:
                context.Reply($"[awh-compare] usage: awh_compare on|off|selftest|status (test only, not saved; now {(compare != null ? "on" : "off")})");
                break;
        }
    }
}
