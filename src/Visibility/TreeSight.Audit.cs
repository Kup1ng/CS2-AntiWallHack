using System.Numerics;
using AntiWallHack.Sight;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

// The live audit: on every tick one line that the tree says a wall stops is asked of the engine too, of another viewer
// each time, and one that the known shape of a door or a crate stops. It costs one or two traces of the engine a tick.
internal sealed partial class TreeSight
{
    // A viewer whose eye is inside something solid sees everybody for so long: the engine answers nothing useful there,
    // and the older check shows everybody to such a viewer too.
    private const int BlindTicks = 64;

    private readonly SightAudit audit = new();
    private readonly int[] shownUntil = new int[Slots];
    private int audited, thingsAudited, thingsRefused;

    /// <summary>Lines the live audit has compared with the engine on this map, and those of them the engine let through.</summary>
    public (int Asked, int Against) Audited => (audit.Asked, audit.Against);

    /// <summary>The same for the known shapes of doors and crates: lines compared, and shapes given up because the engine let one through.</summary>
    public (int Asked, int Refused) ThingsAudited => (thingsAudited, thingsRefused);

    /// <summary>Why this tree must not be used any more; null while it may.</summary>
    public string? Fault { get; private set; }

    private void Audit()
    {
        long started = Perf.Start();

        for (int step = 0; step < Slots; step++)
        {
            audited = (audited + 1) % Slots;

            if (players[audited] is not { } viewer || !lines.Sample(audited, out int target, out int start, out var from, out var to, out int face))
                continue;

            engine.Between(viewer, players[target]);
            Judge(engine.Ask(from, to), start, from, to, face);
            break;
        }

        AuditThing();
        Perf.Stop(PerfSection.TreeAudit, started);
    }

    // A shape that changed without its thing moving (a part of it broke off) shows here on the tick it first matters.
    private void AuditThing()
    {
        if (!lines.SampleThing(out int viewer, out int target, out var from, out var to, out int piece))
            return;

        engine.Between(players[viewer], players[target]);
        var answer = engine.Ask(from, to);
        thingsAudited += answer == EngineAnswer.Unsure ? 0 : 1;

        if (answer != EngineAnswer.Clear)
            return;

        thingsRefused++;
        moving.Refuse(piece);
        core.Logger.LogInformation("[AntiWallHack] The engine lets a line through a door or prop that was found to stop it: from {From} to {To}. Things of this kind are asked about line by line from now on.", Place(from), Place(to));
    }

    private void Judge(EngineAnswer answer, int start, Vector3 from, Vector3 to, int face)
    {
        if (answer == EngineAnswer.Stopped)
        {
            audit.Agree();
            return;
        }

        if (answer == EngineAnswer.Unsure)
        {
            // Only the eye itself counts. Where the eye may soon be can lie inside a prop without the viewer being in it, and
            // whoever found such a place would see everybody.
            if (engine.Inside && start == 0)
                shownUntil[audited] = now + BlindTicks;

            return;
        }

        ref readonly var wall = ref tree.Wall(face);
        var at = from + (to - from) * tree.Fraction(from, to);

        if (audit.Disagree(at))
            core.Logger.LogWarning("[AntiWallHack] The engine lets a line through that the sight tree stops: from {From} to {To}, stopped at {At} by the wall {A} {B} {C}.", Place(from), Place(to), Place(at), Place(wall.A), Place(wall.B), Place(wall.C));

        if (audit.Broken)
            Fault ??= $"the engine let {audit.Against} of {audit.Asked} lines through that it stops";
    }

    private static string Place(Vector3 v) => FormattableString.Invariant($"({v.X:F1} {v.Y:F1} {v.Z:F1})");
}
