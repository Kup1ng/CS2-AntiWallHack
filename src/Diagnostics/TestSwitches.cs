namespace AntiWallHack;

// Test-only switches set from the server console. Never read from or written to config.
internal static class TestSwitches
{
    // Lets bots count as eligible viewers so the filter's load can be measured without humans.
    public static bool BotViewers;

    // awh_test_bot_viewers 2: with no human and no CSTV client, CS2 never calls CheckTransmit, so OnTick runs the same
    // evaluation for bot viewers on each tick that had no transmit call. Nothing is withheld (there are no infos).
    public static bool TickDriver;

    // Set by every CheckTransmit post call; OnTick reads and clears it.
    public static bool TransmitSeen;
}
