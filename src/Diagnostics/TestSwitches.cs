namespace AntiWallHack;

// Test-only switches set from the server console. Never read from or written to config.
internal static class TestSwitches
{
    // Lets bots count as eligible viewers so the filter's load can be measured without humans.
    public static bool BotViewers;
}
