using System.Numerics;

namespace AntiWallHack.Sight;

/// <summary>One player as the engine had it this tick.</summary>
/// <param name="Origin">The feet.</param>
/// <param name="Eye">The eye.</param>
/// <param name="Mins">The collision hull's low corner, relative to the feet.</param>
/// <param name="Maxs">The collision hull's high corner, relative to the feet.</param>
/// <param name="Velocity">Units per second.</param>
/// <param name="Forward">The unit view direction.</param>
/// <param name="Yaw">The view's yaw in degrees.</param>
/// <param name="Buttons">The movement buttons held.</param>
/// <param name="Rise">How much higher the eye comes when a ducked player stands up; 0 for one who stands.</param>
/// <param name="Delay">Seconds the player's own screen may be ahead of the server beyond the usual (a slow connection).</param>
public readonly record struct PlayerState(Vector3 Origin, Vector3 Eye, Vector3 Mins, Vector3 Maxs, Vector3 Velocity, Vector3 Forward, float Yaw, ulong Buttons, float Rise = 0, float Delay = 0);

/// <summary>The settings of the plugin that decide what is in sight.</summary>
/// <param name="Padding">BoundsPadding.</param>
/// <param name="LeadSeconds">CornerPredictionSeconds.</param>
/// <param name="LeadDistance">CornerMaxDistance.</param>
/// <param name="SideLead">Also try the target where it will soon be (new; only ever shows earlier).</param>
public readonly record struct SightSettings(float Padding = 28, float LeadSeconds = 0.2f, float LeadDistance = 48, bool SideLead = true)
{
    /// <summary>The plugin's own defaults. Without this a struct made of nothing is all zeros, whatever is written above.</summary>
    public SightSettings() : this(28, 0.2f, 48, true)
    {
    }
}

/// <summary>What a tick found out about a pair.</summary>
public enum SightAnswer
{
    /// <summary>A line arrives: show the target, and keep showing it for the grace time.</summary>
    Clear,

    /// <summary>Every line ends at a wall: withhold the target once its grace time is over.</summary>
    Stopped,

    /// <summary>The tick's allowance ran out before the answer: to be treated as clear, because in doubt a target is shown.</summary>
    Undecided,
}

/// <summary>Counts of what one tick cost.</summary>
public struct SightCounts
{
    /// <summary>Pairs asked about.</summary>
    public int Pairs;

    /// <summary>Pairs found hidden.</summary>
    public int Hidden;

    /// <summary>Walks of the tree.</summary>
    public int Walks;

    /// <summary>Remembered faces tried.</summary>
    public int Covers;

    /// <summary>Pairs hidden by smoke alone.</summary>
    public int InSmoke;

    /// <summary>Pairs left undecided because the tick's walks or its engine lines were used up.</summary>
    public int Undecided;

    /// <summary>Walks spent on pairs that had not been answered since one of the two was put where it is.</summary>
    public int FirstWalks;
}
