using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>
/// Plays a session through today's rule and through the new one side by side and holds both against the truth: is anybody
/// withheld who is in sight, how long before the real sight opens is a withheld player sent, and does the new rule ever
/// withhold somebody whom today's sends.
/// </summary>
internal static class Replay
{
    /// <summary>What became of one rule.</summary>
    private sealed class Score
    {
        public long Withheld, WrongTicks, Streaks, LateReveals, Reveals, Never, Plain;
        public readonly List<int> Late = [], Margins = [];

        public void Add(Score o)
        {
            Withheld += o.Withheld;
            WrongTicks += o.WrongTicks;
            Streaks += o.Streaks;
            LateReveals += o.LateReveals;
            Reveals += o.Reveals;
            Never += o.Never;
            Plain += o.Plain;
            Late.AddRange(o.Late);
            Margins.AddRange(o.Margins);
        }

        public string Line(string name, long closed)
        {
            var all = Margins.Concat(Late.Select(l => -l)).Order().ToArray();
            string At(double share) => all.Length == 0 ? "-" : $"{all[Math.Min(all.Length - 1, (int)(share * all.Length))] * 15.625:F0}";
            return $"  {name,-6} withheld {100.0 * (Withheld - WrongTicks) / Math.Max(1, closed),5:F1} % of the time out of sight | in sight but withheld: {WrongTicks} ticks in {Streaks} streaks ({Plain} ticks with 5 % of the hull or more in sight), {LateReveals} sent late (longest {(Late.Count == 0 ? 0 : Late.Max() * 15.625):F0} ms) | "
                + $"{Reveals} sendings, before the sight opens (ms): min {At(0)}, p1 {At(0.01)}, p10 {At(0.1)}, p50 {At(0.5)}; under 100 ms {all.Count(m => m * 15.625 < 100)}";
        }
    }

    // The longest wait for the sight to open after a sending, as in awh_peek (2 s).
    private const int Watch = 128;

    /// <summary>Runs one session and prints the three answers.</summary>
    public static void Run(SightTree tree, VisibilityMap? vis, Session session, int grace, SightSettings settings, int threads, bool tell, BruteForce? brute = null)
    {
        int players = session.Teams.Length, ticks = session.States.Length;
        var today = new bool[ticks][];
        var now = new bool[ticks][];
        long lines = 0, mostLines = 0, table = 0, pairs = 0, worse = 0, worseAsked = 0;

        using (var field = new SightField(tree, players, settings))
        {
            using var rule = new Today(tree, vis, field);
            Clock oldClock = new(players, grace, everyTick: false), newClock = new(players, grace, everyTick: true);

            for (int t = 0; t < ticks; t++)
            {
                today[t] = new bool[players * players];
                now[t] = new bool[players * players];
                field.BeginTick();
                rule.BeginTick();

                for (int i = 0; i < players; i++)
                {
                    field.Set(i, in session.States[t][i]);
                    rule.Set(i, in session.States[t][i], session.Grounded[t][i], settings.Padding);
                }

                for (int v = 0; v < players; v++)
                    for (int o = 0; o < players; o++)
                    {
                        if (!session.Enemy(v, o))
                            continue;

                        pairs++;
                        var sight = field.Look(v, o);
                        bool oldHidden = false, newHidden = sight == SightAnswer.Stopped;

                        if (oldClock.Due(v, o, t) && !(oldHidden = rule.Hidden(v, o)))
                        {
                            oldClock.Seen(v, o, t);
                            // The heart of it: whatever today's rule calls visible the new one calls visible (up to a padding
                            // of 38: above it today's corners lie further in).
                            worseAsked += newHidden ? 1 : 0;

                            if (newHidden && brute != null)
                                Console.WriteLine($"    tick {t}: {v} -> {o} is visible today and hidden by the new rule; {rule.Explain(v, o, brute)}");
                        }

                        if (sight != SightAnswer.Stopped)
                            newClock.Seen(v, o, t);

                        today[t][v * players + o] = oldHidden;
                        now[t][v * players + o] = newHidden;
                    }

                // As in the plugin, a clear line of any pair of this tick can still cancel a hide of the opposite one.
                for (int pair = 0; pair < players * players; pair++)
                {
                    today[t][pair] &= oldClock.Over(pair / players, pair % players, t);
                    now[t][pair] &= newClock.Over(pair / players, pair % players, t);
                    worse += now[t][pair] && !today[t][pair] ? 1 : 0;
                }

                lines += rule.Lines;
                mostLines = Math.Max(mostLines, rule.Lines);
                table += rule.Table;
            }
        }

        Score a = new(), b = new();
        long closed = 0;
        var gate = new Lock();
        Parallel.For(0, players, new ParallelOptions { MaxDegreeOfParallelism = threads }, v =>
        {
            var truth = new Truth(tree);
            Score x = new(), y = new();
            long shut = 0;
            var open = new bool[ticks];

            for (int o = 0; o < players; o++)
            {
                if (!session.Enemy(v, o))
                    continue;

                int hint = -1;

                for (int t = 0; t < ticks; t++)
                {
                    open[t] = truth.InSight(in session.States[t][v], in session.States[t][o], ref hint);
                    shut += open[t] ? 0 : 1;
                }

                Judge(t => today[t][v * players + o], open, x);
                Judge(t => now[t][v * players + o], open, y);

                for (int t = 0; t < ticks; t++)
                {
                    bool wrongNow = now[t][v * players + o];

                    if (!open[t] || !wrongNow && !today[t][v * players + o])
                        continue;

                    PlayerState from = session.States[t][v], to = session.States[t][o];
                    var (seen, one) = truth.Count(in from, in to);
                    x.Plain += seen * 20 >= Truth.Points && today[t][v * players + o] ? 1 : 0;
                    y.Plain += seen * 20 >= Truth.Points && wrongNow ? 1 : 0;

                    if (tell && wrongNow)
                        Console.WriteLine($"    tick {t}: {v} -> {o}, {(to.Origin - from.Origin).Length():F0} units, {seen} of {Truth.Points} points in sight, one at {one:F1}; viewer {from.Eye:F1} speed {from.Velocity:F0}, target {to.Origin:F1} speed {to.Velocity:F0}");
                }
            }

            lock (gate)
            {
                a.Add(x);
                b.Add(y);
                closed += shut;
            }
        });

        Console.WriteLine($"  {players} players{(session.Ffa ? ", everybody against everybody" : "")}, {ticks / 64} s, {pairs / ticks} pairs; out of sight {100.0 * closed / pairs:F1} % of the time; today's rule asks the engine for {(double)lines / ticks:F0} lines a tick (most {mostLines}), its table answers {(double)table / ticks:F0} pairs");
        Console.WriteLine(a.Line("today", closed));
        Console.WriteLine(b.Line("new", closed));
        Console.WriteLine($"  called visible today and hidden by the new rule: {worseAsked} answers; sent today and withheld by the new rule: {worse} pair ticks");
    }

    private static void Judge(Func<int, bool> withheld, bool[] open, Score score)
    {
        int wrong = 0;

        for (int t = 0; t < open.Length; t++)
        {
            bool held = withheld(t);
            score.Withheld += held ? 1 : 0;

            if (held && open[t])
            {
                score.WrongTicks++;
                score.Streaks += wrong++ == 0 ? 1 : 0;
                continue;
            }

            bool sent = t > 0 && !held && withheld(t - 1);

            if (sent && wrong > 0)
            {
                score.Reveals++;
                score.LateReveals++;
                score.Late.Add(wrong);
            }
            else if (sent)
            {
                score.Reveals++;
                int wait = 0;

                while (wait < Watch && t + wait < open.Length && !open[t + wait] && !withheld(t + wait))
                    wait++;

                if (wait < Watch && t + wait < open.Length && open[t + wait])
                    score.Margins.Add(wait);
                else
                    score.Never++;
            }

            wrong = 0;
        }
    }
}
