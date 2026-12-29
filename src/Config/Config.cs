using System.Text.Json;
using System.Text.Json.Serialization;

namespace AntiWallHack;

public sealed class Config
{
    public bool Enabled { get; set; } = true;
    public bool Debug { get; set; } = false;
    // 1.0.5: also filter teammates (FFA servers set mp_teammates_are_enemies instead; either one turns it on).
    public bool FilterTeammates { get; set; } = false;
    public bool SmokeOcclusion { get; set; } = true;
    public int VisibleGraceTicks { get; set; } = 20;
    // The author's newer 1.0.5 build (2026-12-03): BoundsPadding 28, CornerPredictionSeconds 0.2, CornerMaxDistance 48.
    public float BoundsPadding { get; set; } = 28;
    public bool CornerPrediction { get; set; } = true;
    public float CornerPredictionSeconds { get; set; } = 0.2f;
    public float CornerMaxDistance { get; set; } = 48;
    // 1.0.6: "auto" asks the map's sight tree about every pair on every tick (src/Sight) when the machine has a valid one;
    // "off", or no valid tree, is the way of 1.0.5: the VIS table and the engine's traces after each grace time. Anything that
    // does not say off is auto: a slip in this one word must not leave a server without any protection.
    [JsonConverter(typeof(TreeSwitch))]
    public string SightTree { get; set; } = "auto";

    // The padding of the older check, for its VIS table and its lines alike: BoundsPadding as far as the tables are proven.
    // With a wider body no table could be used at all, and the engine would have to trace every pair. The sight tree has no
    // such limit and takes BoundsPadding as it is. (1.0.5, and this fork before 1.0.7, dropped the table instead.)
    internal float TablePadding => Math.Min(BoundsPadding, VisibilityMap.WidestPadding);

    internal bool UseSightTree => SightTree != "off";

    internal static bool CanFilterWithConvar(string? value)
    {
        if (value == null)
        {
            return true;
        }

        value = value.Trim();

        return value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase);
    }

    internal static Config Parse(string text)
    {
        var value = JsonSerializer.Deserialize<Config>(text, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        }) ?? throw new InvalidDataException("config.jsonc cannot be null.");

        if (value.VisibleGraceTicks is < 0 or > 640 || !float.IsFinite(value.BoundsPadding) || value.BoundsPadding is < 0 or > 256 || !float.IsFinite(value.CornerPredictionSeconds) || value.CornerPredictionSeconds is < 0 or > 0.2f || !float.IsFinite(value.CornerMaxDistance) || value.CornerMaxDistance is < 0 or > 64)
        {
            throw new InvalidDataException("Config bounds: VisibleGraceTicks 0..640; BoundsPadding 0..256; CornerPredictionSeconds 0..0.2; CornerMaxDistance 0..64.");
        }

        return value;
    }

    // "off" and false are off; every other value of any kind is auto.
    private sealed class TreeSwitch : JsonConverter<string>
    {
        public override bool HandleNull => true;

        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            bool off = reader.TokenType == JsonTokenType.False || (reader.TokenType == JsonTokenType.String && reader.GetString()!.Trim().Equals("off", StringComparison.OrdinalIgnoreCase));
            reader.Skip();
            return off ? "off" : "auto";
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    // The newer 1.0.5 build's text and SightTree (CRLF line breaks whatever the checkout's line endings are; the file
    // written from it still ends with Environment.NewLine).
    internal const string DefaultText = "{\r\n  \"Enabled\": true,\r\n  \"Debug\": false,\r\n  \"FilterTeammates\": false,\r\n  \"SmokeOcclusion\": true,\r\n  \"VisibleGraceTicks\": 20,\r\n  \"BoundsPadding\": 28,\r\n  \"CornerPrediction\": true,\r\n  \"CornerPredictionSeconds\": 0.2,\r\n  \"CornerMaxDistance\": 48,\r\n  \"SightTree\": \"auto\"\r\n}";
}

