using System.Globalization;
using System.Text.Json;

namespace LlmProxy.NodeAgent;

/// <summary>A serving engine the Agent can run models with: a pulled public image or an adapter the Agent builds itself.</summary>
public sealed record RuntimeEngineDefinition(string Id, string Label, string Description, bool Built, string[] Serves, string? BuildFolder = null);

public sealed record RuntimeEngineState(
    string Id, string Label, string Description,
    /// <summary><c>pulled</c> from a registry or <c>built</c> by this Agent from its bundled adapter.</summary>
    string Source,
    string Image, bool Installed, string? Version, string? Revision, string? ImageId, DateTimeOffset? CreatedAtUtc, long? SizeBytes,
    int RunningContainers, int Installations, string[] Serves);

public sealed record RuntimeEngineUpdateCheck(string Id, string Status, string? Detail);

public sealed record RuntimeEngineResult(bool Changed, string? PreviousImageId, string? ImageId, string Message);

public static class RuntimeEngineCatalog
{
    public static IReadOnlyList<RuntimeEngineDefinition> All { get; } =
    [
        new("vllm", "vLLM", "High-throughput GPU server for chat models (OpenAI-compatible).", false, ["OpenAi"]),
        new("llama.cpp", "llama.cpp", "GGUF models on GPU or CPU; also serves embeddings.", false, ["OpenAi", "Embedding"]),
        new("sglang", "SGLang", "Alternative GPU server for chat models.", false, ["OpenAi"]),
        new("airllm", "AirLLM", "Layer-by-layer runner for models larger than GPU memory (slow, experimental).", true, ["OpenAi"], "airllm-runtime"),
        new("faster-whisper", "faster-whisper", "Speech to text (Whisper) on CPU.", true, ["AudioTranscription"], "faster-whisper-runtime"),
        new("kokoro", "Kokoro", "Text to speech (experimental).", true, ["SpeechSynthesis"], "kokoro-runtime"),
        new("qwen-tts", "Qwen3-TTS", "Text to speech with voice design, preset voices or voice cloning (NVIDIA GPU, experimental).", true, ["SpeechSynthesis"], "qwen-tts-runtime"),
        new("diffusers", "Diffusers", "Image generation (experimental).", true, ["ImageGeneration"], "diffusers-runtime"),
        new("acestep", "ACE-Step", "Song generation from lyrics and style (NVIDIA GPU, experimental).", true, ["MusicGeneration"], "acestep-runtime"),
        new("laya", "Laya", "System One classifier on CPU (experimental).", true, ["SystemOne"], "laya-runtime")
    ];

    public static RuntimeEngineDefinition? Find(string? id) =>
        All.FirstOrDefault(engine => string.Equals(engine.Id, id, StringComparison.Ordinal));

    public static string Image(RuntimeEngineDefinition engine, NodeAgentOptions options) =>
        ManagedRuntimeProfiles.ImageForRuntime(engine.Id, options);

    /// <summary>The GPU adapters (AirLLM, Qwen3-TTS, Diffusers, ACE-Step) have an ARM64 recipe; the other adapters build the same Dockerfile everywhere.</summary>
    public static string DockerfileName(RuntimeEngineDefinition engine, bool arm64) =>
        arm64 && engine.Id is "airllm" or "qwen-tts" or "diffusers" or "acestep" ? "Dockerfile.arm64" : "Dockerfile";
}

/// <summary>What <c>docker image inspect</c> says about an image, reduced to what the inventory shows.</summary>
public sealed record InspectedImage(string Id, DateTimeOffset? CreatedAtUtc, long? SizeBytes,
    IReadOnlyDictionary<string, string> Labels, IReadOnlyList<string> RepoDigests);

public static class RuntimeEngineParsing
{
    /// <summary>Union current-image containers with registered installations, including those on a previous image.</summary>
    public static int CountRunning(string engineId, IReadOnlyList<ManagedModelRecord> records, string containers, string ancestry)
    {
        var names = records.Where(record => record.Runtime == engineId)
            .Select(record => "llmproxy-" + record.InstallationId).ToHashSet(StringComparer.Ordinal);
        var ids = ancestry.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        foreach (var line in containers.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split('\t');
            if (fields.Length != 2) throw new InvalidOperationException("Cannot read Docker running-container inventory.");
            if (names.Contains(fields[1])) ids.Add(fields[0]);
        }
        return ids.Count;
    }

    public static InspectedImage? ParseInspect(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement.ValueKind == JsonValueKind.Array && document.RootElement.GetArrayLength() > 0
                ? document.RootElement[0] : document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Id", out var id) || id.GetString() is not { Length: > 0 } imageId)
                return null;
            DateTimeOffset? created = root.TryGetProperty("Created", out var createdValue) && createdValue.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(createdValue.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed : null;
            long? size = root.TryGetProperty("Size", out var sizeValue) && sizeValue.TryGetInt64(out var bytes) ? bytes : null;
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("Config", out var config) && config.ValueKind == JsonValueKind.Object &&
                config.TryGetProperty("Labels", out var labelObject) && labelObject.ValueKind == JsonValueKind.Object)
                foreach (var label in labelObject.EnumerateObject())
                    if (label.Value.ValueKind == JsonValueKind.String) labels[label.Name] = label.Value.GetString()!;
            var digests = root.TryGetProperty("RepoDigests", out var digestArray) && digestArray.ValueKind == JsonValueKind.Array
                ? digestArray.EnumerateArray().Select(item => item.GetString()).OfType<string>().ToArray() : [];
            return new InspectedImage(imageId, created, size, labels, digests);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The tag of an image reference, or null when there is none (a registry port is not a tag).</summary>
    public static string? TagOf(string image)
    {
        var withoutDigest = image.Split('@')[0];
        var colon = withoutDigest.LastIndexOf(':');
        return colon > withoutDigest.LastIndexOf('/') && colon >= 0 ? withoutDigest[(colon + 1)..] : null;
    }

    /// <summary>The release the image claims in its OCI labels, otherwise the tag it was pulled or built under.</summary>
    public static string? VersionOf(string image, InspectedImage inspected) =>
        inspected.Labels.GetValueOrDefault("org.opencontainers.image.version") is { Length: > 0 } label ? Readable(label) : TagOf(image);

    /// <summary>
    /// Some images put a repository path or a full commit hash in the version label (<c>vllm/vllm-openai:v5df63a72…</c>).
    /// Keep the part a person can read: drop the repository, shorten a long hash, cap anything else.
    /// </summary>
    public static string Readable(string version)
    {
        var value = version.Trim();
        var colon = value.LastIndexOf(':');
        if (colon >= 0 && colon < value.Length - 1) value = value[(colon + 1)..];
        var hash = System.Text.RegularExpressions.Regex.Match(value, "^(v?)([0-9a-f]{24,})$");
        if (hash.Success) return hash.Groups[1].Value + hash.Groups[2].Value[..12];
        return value.Length > 28 ? value[..27] + "…" : value;
    }

    public static string? RevisionOf(InspectedImage inspected) =>
        inspected.Labels.GetValueOrDefault("org.opencontainers.image.revision") is { Length: > 0 } revision
            ? (revision.Length > 12 ? revision[..12] : revision) : null;

    /// <summary>True when the registry's digest is not among the digests this image was pulled with.</summary>
    public static bool IsBehindRegistry(IReadOnlyList<string> localRepoDigests, string remoteDigest) =>
        localRepoDigests.Count > 0 && !localRepoDigests.Any(entry => entry.EndsWith("@" + remoteDigest, StringComparison.Ordinal));
}
