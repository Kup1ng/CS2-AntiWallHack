using System.Numerics;

namespace AntiWallHack;

internal static class CornerPrediction
{
    // The newer 1.0.5 build (2026-12-03): a human viewer's lead grows with the round trip of its connection
    // (NetChannel.EngineLatency, seconds). Up to 0.2 s of latency adds up to 0.1 s of lead time (capped at 0.2 s) and up to
    // 16 units of distance (scaled down below 32 units, capped at max(distance, 48)). Same float operations, same order.
    public static (float Seconds, float Distance) Compensate(float seconds, float distance, float roundTripSeconds)
    {
        if (seconds <= 0 || distance <= 0 || !float.IsFinite(roundTripSeconds))
        {
            return (seconds, distance);
        }

        float scale = Math.Clamp(roundTripSeconds / 0.2f, 0f, 1f);
        return (Math.Min(0.2f, seconds + 0.1f * scale), Math.Min(distance + 16f * scale * Math.Min(1f, distance / 32f), Math.Max(distance, 48f)));
    }

    public static Vector3 Lead(Vector3 velocity, float yaw, ulong buttons, float seconds, float maximum)
    {
        if (!Finite(velocity) || !float.IsFinite(yaw) || !float.IsFinite(seconds) || !float.IsFinite(maximum) || seconds <= 0 || maximum <= 0)
        {
            return Vector3.Zero;
        }

        seconds = Math.Min(seconds, 0.2f);
        maximum = Math.Min(maximum, 64);
        Vector3 lead = velocity * seconds;

        int forward = ((buttons & 8) != 0 ? 1 : 0) - ((buttons & 16) != 0 ? 1 : 0);
        int side = ((buttons & 0x400) != 0 ? 1 : 0) - ((buttons & 0x200) != 0 ? 1 : 0);

        if (forward != 0 || side != 0)
        {
            float angle = yaw * (MathF.PI / 180);
            Vector2 direction = Vector2.Normalize(new Vector2(MathF.Cos(angle) * forward + MathF.Sin(angle) * side, MathF.Sin(angle) * forward - MathF.Cos(angle) * side));
            float distance = Math.Min(maximum, Math.Max(Math.Min(16, maximum), new Vector2(lead.X, lead.Y).Length()));

            lead.X = direction.X * distance;
            lead.Y = direction.Y * distance;
        }

        float length = lead.Length();

        if (!float.IsFinite(length))
        {
            return Vector3.Zero;
        }

        if (length > maximum)
        {
            lead *= maximum / length;
        }

        return lead;
    }

    public static float ClipScale(float distance, float fraction, bool solid)
    {
        if (!float.IsFinite(distance) || distance <= 0 || solid || !float.IsFinite(fraction) || fraction < 0 || fraction > 1)
        {
            return 0;
        }
        
        return fraction == 1 ? 1 : Math.Max(0, fraction - 2 / distance);
    }

    public static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
