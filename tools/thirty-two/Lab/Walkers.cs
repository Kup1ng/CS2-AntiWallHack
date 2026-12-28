using System.Numerics;
using AntiWallHack.Sight;

namespace AntiWallHack.ThirtyTwo;

/// <summary>Made paths: what every player does at every tick of a session, all of them alive throughout.</summary>
public sealed class Session
{
    /// <summary>States by tick, then by player.</summary>
    public required PlayerState[][] States { get; init; }

    /// <summary>Whether a player stands on the ground, by tick, then by player.</summary>
    public required bool[][] Grounded { get; init; }

    /// <summary>Team 2 or 3 of each player.</summary>
    public required byte[] Teams { get; init; }

    /// <summary>Whether everybody is everybody's enemy.</summary>
    public required bool Ffa { get; init; }

    /// <summary>Ticks of a round; at the start of each everybody is put somewhere else at once.</summary>
    public required int Round { get; init; }

    /// <summary>Whether <paramref name="viewer"/> is filtered against <paramref name="target"/>.</summary>
    public bool Enemy(int viewer, int target) => viewer != target && (Ffa || Teams[viewer] != Teams[target]);
}

/// <summary>
/// Players that walk a map's navigation mesh the way people do: they run or walk along the shortest way, stop and hold
/// an angle, jiggle left and right at a corner, crouch, and jump now and then, with CS2's speeds and acceleration.
/// </summary>
public sealed class Walkers
{
    private const float Tick = 1f / 64;
    private const ulong Forward = 8, Back = 16, Left = 0x200, Right = 0x400;

    private readonly NavGraph nav;
    private readonly SightTree floor;
    private readonly Random random;
    private readonly bool crowd;
    private Vector3 middle;

    private enum Doing { Travel, Hold, Jiggle }

    private sealed class Walker
    {
        public Vector3 At, Velocity;
        public int Polygon, Next;
        public List<Vector3> Way = [];
        public Doing Doing;
        public float Until, Speed, Yaw, Turn, Air, Rise;
        public bool Crouched, FaceEnemy;
    }

    /// <summary>Makes walkers for a map. With <paramref name="crowd"/> everybody heads for the same part of the map.</summary>
    public Walkers(NavGraph nav, SightTree floor, int seed, bool crowd)
    {
        this.nav = nav;
        this.floor = floor;
        this.crowd = crowd;
        random = new Random(seed);
    }

    /// <summary>
    /// Plays a session of so many players for so many seconds. A round starts every <paramref name="round"/> seconds: each
    /// team side by side at a place of its own, or, all against all, everybody anywhere.
    /// </summary>
    public Session Play(int players, float seconds, bool ffa, float round = 20)
    {
        int ticks = (int)(seconds * 64), roundTicks = (int)(round * 64);
        var walkers = new Walker[players];
        byte[] teams = [.. Enumerable.Range(0, players).Select(i => (byte)(i < players / 2 ? 2 : 3))];
        var states = new PlayerState[ticks][];
        var grounded = new bool[ticks][];

        for (int t = 0; t < ticks; t++)
        {
            float now = t * Tick;

            if (t % roundTicks == 0)
                Spawn(walkers, teams, ffa);

            states[t] = new PlayerState[players];
            grounded[t] = new bool[players];

            for (int i = 0; i < players; i++)
            {
                states[t][i] = Step(walkers[i], now, Nearest(walkers, i, teams, ffa));
                grounded[t][i] = walkers[i].Air <= 0;
            }
        }

        return new Session { States = states, Grounded = grounded, Teams = teams, Ffa = ffa, Round = roundTicks };
    }

    private void Spawn(Walker[] walkers, byte[] teams, bool ffa)
    {
        middle = nav.Place(random).At;
        var (one, other) = (nav.Place(random), nav.Place(random));

        for (int attempt = 0; attempt < 100 && Vector3.Distance(one.At, other.At) < 1500; attempt++)
            other = nav.Place(random);

        for (int i = 0; i < walkers.Length; i++)
        {
            var home = teams[i] == 2 ? one : other;
            var (polygon, at) = nav.Place(random);

            for (int attempt = 0; !ffa && Vector3.Distance(at, home.At) > 350; attempt++)
                (polygon, at) = attempt < 2000 ? nav.Place(random) : home;

            walkers[i] = new Walker { At = at, Polygon = polygon };
            Travel(walkers[i]);
        }
    }

    private static Vector3 Nearest(Walker[] all, int me, byte[] teams, bool ffa)
    {
        float best = float.MaxValue;
        var at = all[me].At + Vector3.UnitX;

        for (int i = 0; i < all.Length; i++)
        {
            float d = Vector3.DistanceSquared(all[i].At, all[me].At);

            if (i != me && (ffa || teams[i] != teams[me]) && d < best)
                (best, at) = (d, all[i].At);
        }

        return at;
    }

    private void Travel(Walker w)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            var (polygon, at) = nav.Place(random);

            if (crowd && attempt < 150 && Vector3.Distance(at, middle) > 900)
                continue;

            if (nav.Way(w.Polygon, w.At, polygon, at) is not { } way)
                continue;

            w.Way = way;
            w.Next = 0;
            w.Doing = Doing.Travel;
            w.Speed = random.NextSingle() < 0.25f ? 130 : 215 + 35 * random.NextSingle();
            w.Crouched = false;
            w.FaceEnemy = random.NextSingle() < 0.5f;
            return;
        }

        w.Doing = Doing.Hold;
        w.Until = float.MaxValue;
    }

    private PlayerState Step(Walker w, float now, Vector3 enemy)
    {
        if (w.Doing != Doing.Travel && now >= w.Until)
            Travel(w);

        if (w.Doing == Doing.Travel && random.NextSingle() < Tick / 6)
            Stop(w, now);

        var wish = Wish(w, now);
        // sv_accelerate 5.5 at 250 units a second, and friction as strong: full speed in about 0.2 s.
        var change = wish - w.Velocity with { Z = 0 };
        float most = 1375 * Tick;
        var velocity = w.Velocity with { Z = 0 } + (change.Length() > most ? Vector3.Normalize(change) * most : change);
        var next = w.At + velocity * Tick;
        int polygon = nav.Step(w.Polygon, next);

        if (polygon >= 0)
        {
            w.Polygon = polygon;
        }
        else if (w.Doing == Doing.Travel && w.Next < w.Way.Count)
        {
            // Off the mesh at a bend: straight to the next corner of the way.
            var to = (w.Way[w.Next] - w.At) with { Z = 0 };
            next = w.At + (to.Length() > 1 ? Vector3.Normalize(to) : Vector3.Zero) * w.Speed * Tick;
            velocity = (next - w.At) / Tick;
            int there = nav.Step(w.Polygon, next + (to.Length() > 1 ? Vector3.Normalize(to) * 4 : Vector3.Zero));
            w.Polygon = there >= 0 ? there : w.Polygon;
        }
        else
        {
            (next, velocity) = (w.At, Vector3.Zero);
        }

        var above = new Vector3(next.X, next.Y, w.At.Z + 40);
        float drop = floor.Fraction(above, above - new Vector3(0, 0, 120));
        next.Z = drop < 1 ? above.Z - 120 * drop : w.At.Z;
        w.At = next;
        w.Velocity = velocity;
        Jump(w);

        var look = w.FaceEnemy || w.Doing != Doing.Travel ? enemy - w.At : velocity.Length() > 10 ? velocity : enemy - w.At;
        float yaw = MathF.Atan2(look.Y, look.X) * 180 / MathF.PI;
        // A person turns at most some 700 degrees a second.
        float turn = MathF.IEEERemainder(yaw - w.Yaw, 360);
        w.Yaw += Math.Clamp(turn, -11, 11);
        var (sin, cos) = MathF.SinCos(w.Yaw * MathF.PI / 180);
        float slope = Math.Clamp((enemy.Z - w.At.Z) / MathF.Max(64, (enemy - w.At).Length()), -0.7f, 0.7f);
        var forward = Vector3.Normalize(new Vector3(cos, sin, w.FaceEnemy || w.Doing != Doing.Travel ? slope : 0));
        var feet = w.At + new Vector3(0, 0, w.Air);
        return new PlayerState(feet, feet + new Vector3(0, 0, w.Crouched ? 46 : 64.0625f), new Vector3(-16, -16, 0), new Vector3(16, 16, w.Crouched ? 54 : 72),
            velocity with { Z = w.Rise }, forward, w.Yaw, Keys(wish, cos, sin));
    }

    private void Stop(Walker w, float now)
    {
        w.Doing = random.NextSingle() < 0.6f ? Doing.Jiggle : Doing.Hold;
        w.Until = now + 1 + 3 * random.NextSingle();
        w.Crouched = w.Doing == Doing.Hold && random.NextSingle() < 0.3f;
        w.Turn = 0.25f + 0.5f * random.NextSingle();
        w.Speed = 215 + 35 * random.NextSingle();
    }

    private static Vector3 Wish(Walker w, float now)
    {
        if (w.Doing == Doing.Hold)
            return Vector3.Zero;

        if (w.Doing == Doing.Jiggle)
        {
            var (sin, cos) = MathF.SinCos(w.Yaw * MathF.PI / 180);
            return new Vector3(sin, -cos, 0) * ((int)((w.Until - now) / w.Turn) % 2 == 0 ? w.Speed : -w.Speed);
        }

        while (w.Next < w.Way.Count && ((w.Way[w.Next] - w.At) with { Z = 0 }).Length() < 10)
            w.Next++;

        if (w.Next == w.Way.Count)
        {
            w.Doing = Doing.Hold;
            w.Until = now + 2;
            return Vector3.Zero;
        }

        return Vector3.Normalize((w.Way[w.Next] - w.At) with { Z = 0 }) * w.Speed;
    }

    private void Jump(Walker w)
    {
        if (w.Air <= 0 && w.Rise == 0 && w.Doing == Doing.Travel && random.NextSingle() < Tick / 15)
            w.Rise = 301;

        if (w.Rise == 0 && w.Air <= 0)
            return;

        w.Air += w.Rise * Tick;
        w.Rise -= 800 * Tick;

        if (w.Air <= 0)
            (w.Air, w.Rise) = (0, 0);
    }

    private static ulong Keys(Vector3 wish, float cos, float sin)
    {
        if (wish.Length() < 1)
            return 0;

        wish = Vector3.Normalize(wish);
        float ahead = wish.X * cos + wish.Y * sin, side = wish.X * sin - wish.Y * cos;
        return (ahead > 0.38f ? Forward : ahead < -0.38f ? Back : 0) | (side > 0.38f ? Right : side < -0.38f ? Left : 0);
    }
}
