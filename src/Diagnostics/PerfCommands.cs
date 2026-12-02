using SwiftlyS2.Shared.Commands;

namespace AntiWallHack;

public sealed partial class Plugin
{
    private readonly List<Guid> commands = [];

    private void RegisterCommands()
    {
        // Raw names: the server console types them without SwiftlyS2's sw_ prefix.
        commands.Add(Core.Command.RegisterCommand("awh_perf", OnPerfCommand, true));
    }

    private void UnregisterCommands()
    {
        foreach (var command in commands)
            Core.Command.UnregisterCommand(command);

        commands.Clear();
        Perf.End();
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
            default:
                context.Reply($"[AntiWallHack][perf] usage: awh_perf on|off|once (collecting={(Perf.Enabled ? 1 : 0)})");
                break;
        }
    }
}
