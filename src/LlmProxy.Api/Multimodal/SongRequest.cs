using System.Text.Json.Nodes;

namespace LlmProxy.Api.Multimodal;

/// <summary>
/// The public contract of <c>POST /v1/audio/songs</c>, checked at the gateway so a malformed brief never occupies a GPU for
/// minutes. The music runtime validates the same limits again (it is the authority on the model-specific ones).
/// </summary>
public static class SongRequest
{
    public const int MaxStyleLength = 2000;
    public const int MaxLyricsLength = 10_000;
    public const int MaxTitleLength = 200;
    public const double MinDurationSeconds = 10;
    public const double MaxDurationSeconds = 600;
    public static readonly string[] ResponseFormats = ["mp3", "wav", "flac", "opus"];

    /// <summary>Null when the body is acceptable; otherwise a message that is safe to return to the caller.</summary>
    public static string? Validate(JsonObject body)
    {
        var style = Text(body, "style", MaxStyleLength, out var problem);
        if (problem is not null) return problem;
        if (string.IsNullOrWhiteSpace(style)) return "style is required: describe the genre, mood and instruments.";
        Text(body, "lyrics", MaxLyricsLength, out problem);
        if (problem is not null) return problem;
        Text(body, "title", MaxTitleLength, out problem);
        if (problem is not null) return problem;
        Text(body, "language", 16, out problem);
        if (problem is not null) return problem;

        if (body["duration"] is { } duration)
        {
            if (duration is not JsonValue number || !number.TryGetValue<double>(out var seconds) || double.IsNaN(seconds))
                return "duration must be a number of seconds.";
            if (seconds is < MinDurationSeconds or > MaxDurationSeconds)
                return $"duration must be between {MinDurationSeconds:0} and {MaxDurationSeconds:0} seconds.";
        }
        if (body["response_format"] is { } format &&
            (format is not JsonValue value || !value.TryGetValue<string>(out var name) ||
             !ResponseFormats.Contains(name, StringComparer.OrdinalIgnoreCase)))
            return "response_format must be one of: " + string.Join(", ", ResponseFormats) + ".";
        return null;
    }

    private static string? Text(JsonObject body, string field, int maximum, out string? problem)
    {
        problem = null;
        if (body[field] is not { } node) return null;
        if (node is not JsonValue value || !value.TryGetValue<string>(out var text))
        {
            problem = field + " must be a string.";
            return null;
        }
        if (text.Length > maximum) problem = $"{field} must be at most {maximum} characters.";
        return text;
    }
}
