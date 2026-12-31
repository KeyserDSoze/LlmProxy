using System.Text.Json.Nodes;

namespace LlmProxy.Api.Multimodal;

/// <summary>
/// The gateway's check of <c>/v1/audio/speech</c>. OpenAI requires a voice; models that design a voice from a description
/// or clone it from a sample (Qwen3-TTS VoiceDesign and Base, vLLM-Omni field names) do not have one, so any of those
/// fields stands in for it. What each model really accepts is decided by its runtime.
/// </summary>
public static class SpeechRequest
{
    public static bool IsValid(JsonObject json) =>
        Text(json, "input") is { } input && !string.IsNullOrWhiteSpace(input) && input.Length <= 4096 &&
        (json["voice"] is not null || new[] { "instructions", "task_type", "ref_audio" }.Any(name => !string.IsNullOrWhiteSpace(Text(json, name))));

    private static string? Text(JsonObject json, string name) =>
        json[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
