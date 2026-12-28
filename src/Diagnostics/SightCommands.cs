using System.Globalization;
using Microsoft.Extensions.Logging;
using SwiftlyS2.Shared.Commands;

namespace AntiWallHack;

public sealed partial class Plugin
{
    private SightLineTest? lineTest;

    // awh_sight: which way the filter works now and what the live audit has seen; awh_sight lines N [seed] (test only):
    // so many random lines of the tree beside the engine's.
    private void OnSightCommand(ICommandContext context)
    {
        if (context.IsSentByPlayer)
        {
            context.Reply("[AntiWallHack] awh_sight is a server console command.");
            return;
        }

        if (Argument(context) == "lines")
        {
            if (sights?.Current is not { } tree)
            {
                Reply(context, "[awh-sight] there is no sight tree for this map: " + sights?.Reason);
                return;
            }

            lineTest = new SightLineTest(Core, tree, mapName, Number(context, 1, 100000), Number(context, 2, 1));
            return;
        }

        Reply(context, sights?.Current == null || visibility?.Tree is not { } way
            ? $"[awh-sight] map={mapName} tree=0 reason=\"{sights?.Reason}\""
            : string.Create(CultureInfo.InvariantCulture, $"[awh-sight] map={mapName} tree=1 faces={sights.Current.Faces} things={way.Things} boxes={way.Boxes} audited={way.Audited.Asked} against={way.Audited.Against} known={way.Shapes.Walls} unknown={way.Shapes.Unknown} learnt={way.Shapes.Lines} things_audited={way.ThingsAudited.Asked} things_refused={way.ThingsAudited.Refused}"));
    }

    private static int Number(ICommandContext context, int place, int otherwise) =>
        context.Args.Length > place && int.TryParse(context.Args[place].Trim().Trim('"'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) && number > 0 ? number : otherwise;

    // The line test of the running map goes on; one whose tree is gone is dropped with it.
    private void TickLineTest()
    {
        if (lineTest == null)
            return;

        if (sights?.Current == null)
            lineTest = null;
        else
            lineTest.Tick();

        if (lineTest?.Done == true)
            lineTest = null;
    }
}
