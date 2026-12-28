using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;

namespace AntiWallHack;

public sealed partial class Plugin
{
    private readonly List<Guid> commands = [];

    private void RegisterCommands()
    {
        // Raw names: the server console types them without SwiftlyS2's sw_ prefix.
        commands.Add(Core.Command.RegisterCommand("awh_perf", OnPerfCommand, true));
        commands.Add(Core.Command.RegisterCommand("awh_test_bot_viewers", OnBotViewersCommand, true));
        commands.Add(Core.Command.RegisterCommand("awh_compare", OnCompareCommand, true));
        commands.Add(Core.Command.RegisterCommand("awh_smoke_probe", OnSmokeProbeCommand, true));
        commands.Add(Core.Command.RegisterCommand("awh_peek", OnPeekCommand, true));
        commands.Add(Core.Command.RegisterCommand("awh_sight", OnSightCommand, true));
    }

    private void UnregisterCommands()
    {
        foreach (var command in commands)
            Core.Command.UnregisterCommand(command);

        commands.Clear();
        Perf.End();
        TestSwitches.BotViewers = false;
        TestSwitches.TickDriver = false;
        PeekProbe.Active = false;
        SmokeWatch.Current = null;
        lineTest = null;
    }

    private static string Argument(ICommandContext context) => context.Args.Length > 0 ? context.Args[0].Trim().Trim('"').ToLowerInvariant() : "";

    private void OnPerfCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer)
        {
            context.Reply("[AntiWallHack] awh_perf is a server console command.");
            return;
        }

        switch (Argument(context))
        {
            case "on":
                Perf.Begin();
                context.Reply("[AntiWallHack][perf] collecting; one summary line every 5 s in the server log.");
                break;
            case "off":
                Perf.End();
                context.Reply("[AntiWallHack][perf] stopped.");
                break;
            case "once":
                Perf.Report(Core.Logger);
                break;
            case "fine":
                Perf.Fine = context.Args.Length < 2 || context.Args[1].Trim().Trim('"').ToLowerInvariant() != "off";
                Core.Logger.LogInformation("[AntiWallHack][perf] fine smoke timers {State}", Perf.Fine ? "on" : "off");
                break;
            default:
                context.Reply($"[AntiWallHack][perf] usage: awh_perf on|off|once (collecting={(Perf.Enabled ? 1 : 0)})");
                break;
        }
    }

    private void OnBotViewersCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer)
        {
            context.Reply("[AntiWallHack] awh_test_bot_viewers is a server console command.");
            return;
        }

        switch (Argument(context))
        {
            case "2":
                TestSwitches.BotViewers = true;
                TestSwitches.TickDriver = true;
                ResetFilter();
                break;
            case "1":
                TestSwitches.BotViewers = true;
                TestSwitches.TickDriver = false;
                ResetFilter();
                break;
            case "0":
                TestSwitches.BotViewers = false;
                TestSwitches.TickDriver = false;
                ResetFilter();
                break;
            case "":
                break;
            default:
                context.Reply("[AntiWallHack] usage: awh_test_bot_viewers 2|1|0 (test only, not saved; 2 also drives the checks from OnTick when no client gets snapshots)");
                return;
        }

        context.Reply($"[AntiWallHack] awh_test_bot_viewers {(TestSwitches.TickDriver ? 2 : TestSwitches.BotViewers ? 1 : 0)} (test only, not saved)");
    }
}
