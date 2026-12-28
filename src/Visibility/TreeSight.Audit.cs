using System.Numerics;
using AntiWallHack.Sight;
using Microsoft.Extensions.Logging;

namespace AntiWallHack;

// The live audit: on every tick one line that the tree says a wall stops is asked of the engine too, of another viewer
// each time. It costs one trace of the engine a tick.
internal sealed partial class TreeSight
{
    // A viewer whose eye is inside something solid sees everybody for so long: the engine answers nothing useful there,
    // and the older check shows everybody to such a viewer too.
    private const int BlindTicks = 64;

    private readonly SightAudit audit = new();
    private readonly int[] shownUntil = new int[Slots];
    private int audited;

    /// <summary>Lines the live audit has compared with the engine on this map, and those of them the engine let through.</summary>
    public (int Asked, int Against) Audited => (audit.Asked, audit.Against);

    /// <summary>Why this tree must not be used any more; null while it may.</summary>
    public string? Fault { get; private set; }

    private void Audit()
    {
        long started = Perf.Start();

        for (int step = 0; step < Slots; step++)
        {
            audited = (audited + 1) % Slots;

            if (players[audited] is not { } viewer || !lines.Sample(audited, out int target, out var from, out var to, out int face))
                continue;

            engine.Between(viewer, players[target]);
            Judge(engine.Ask(from, to), from, to, face);
            break;
        }

        Perf.Stop(PerfSection.TreeAudit, started);
    }

    private void Judge(EngineAnswer answer, Vector3 from, Vector3 to, int face)
    {
        if (answer == EngineAnswer.Stopped)
        {
            audit.Agree();
            return;
        }

        if (answer == EngineAnswer.Unsure)
        {
            if (engine.Inside)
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
