using System.Text.Json;
using LlmProxy.Domain.Models;
using Microsoft.Extensions.Caching.Memory;

namespace LlmProxy.Api.Admin;

/// <summary>
/// The most downloaded Hugging Face repositories of each model kind, split between the ones an engine of this product can
/// load and the popular ones it cannot (with the reason). The rules read only public Hub metadata: they are a filter for
/// the form, not a guarantee. The Agent's adapter checks the repository again before it downloads anything.
/// </summary>
public sealed class HuggingFacePopularService(IHttpClientFactory clients, IMemoryCache cache)
{
    public const int Top = 10;
    /// <summary>Music shows one short list: few publishers make these models and many others only repackage them.</summary>
    public const int MusicTop = 5;
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    /// <summary>Why a popular repository is not offered. The Admin translates the code.</summary>
    public static class Reasons
    {
        public const string Adapter = "adapter";           // LoRA or other add-on, not a full model
        public const string Format = "format";             // packaging no engine here reads
        public const string NewerEngine = "newer_engine";  // architecture newer than the installed engine
        public const string NoEngine = "no_engine";        // no engine here serves this family
    }

    public sealed record PopularModel(string Id, long Downloads, long Likes, DateTimeOffset? LastModified, string? License,
        bool Gated, string Url, string? Runtime, string? CatalogModelId, string? Reason);

    public sealed record Result(string Kind, IReadOnlyList<PopularModel> Installable, IReadOnlyList<PopularModel> Other);

    public static IReadOnlyList<string> Queries(ModelSurface kind) => kind switch
    {
        // "conversational" is the Hub's mark for a repository with a chat template; base and captioning models lack it.
        ModelSurface.OpenAi => ["pipeline_tag=text-generation&filter=conversational&limit=40",
            "pipeline_tag=image-text-to-text&filter=conversational&limit=40"],
        ModelSurface.ImageGeneration => ["pipeline_tag=text-to-image&filter=diffusers&limit=100", "pipeline_tag=text-to-image&limit=30"],
        // Some speech models carry no task tag (Qwen3-TTS Base among them), so the family is asked for by its own tag.
        ModelSurface.SpeechSynthesis => ["filter=qwen3_tts&limit=60", "pipeline_tag=text-to-speech&limit=30"],
        ModelSurface.AudioTranscription => ["pipeline_tag=automatic-speech-recognition&filter=ctranslate2&limit=40",
            "pipeline_tag=automatic-speech-recognition&limit=30"],
        ModelSurface.Embedding => ["pipeline_tag=feature-extraction&filter=gguf&limit=30",
            "pipeline_tag=sentence-similarity&filter=gguf&limit=30", "pipeline_tag=sentence-similarity&limit=15"],
        ModelSurface.MusicGeneration => ["pipeline_tag=text-to-audio&limit=100"],
        _ => []
    };

    public async Task<Result> PopularAsync(ModelSurface kind, CancellationToken token)
    {
        var key = "huggingface:popular:" + kind;
        if (cache.TryGetValue(key, out Result? cached) && cached is not null) return cached;
        var pages = await Task.WhenAll(Queries(kind).Select(query => FetchAsync(query, token)));
        var models = pages.SelectMany(page => page).DistinctBy(model => model.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var result = Rank(kind, models);
        cache.Set(key, result, TimeSpan.FromMinutes(10));
        return result;
    }

    private async Task<IReadOnlyList<PopularModel>> FetchAsync(string query, CancellationToken token)
    {
        using var response = await clients.CreateClient("huggingface-hub").GetAsync(
            "https://huggingface.co/api/models?" + query + "&sort=downloads&direction=-1&full=true&config=true",
            HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
            throw new HttpRequestException("Hugging Face answered with an oversized model list.");
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Hub discovery response must contain a model list.");
        var kind = KindOf(query);
        return document.RootElement.EnumerateArray().Select(item => Evaluate(kind, item)).OfType<PopularModel>().ToArray();
    }

    private static ModelSurface KindOf(string query) => Enum.GetValues<ModelSurface>().First(kind => Queries(kind).Contains(query));

    public static Result Rank(ModelSurface kind, IEnumerable<PopularModel> models)
    {
        var ordered = models.OrderByDescending(model => model.Downloads).ToArray();
        if (kind == ModelSurface.MusicGeneration)
            ordered = ordered.Where(model => model.Reason is not (Reasons.Format or Reasons.Adapter))
                .GroupBy(model => model.Id.Split('/')[0], StringComparer.OrdinalIgnoreCase)
                .Select(publisher => publisher.FirstOrDefault(model => model.Runtime is not null) ?? publisher.First())
                .OrderByDescending(model => model.Downloads).Take(MusicTop).ToArray();
        return new(kind.ToString(),
            ordered.Where(model => model.Runtime is not null).Take(Top).ToArray(),
            ordered.Where(model => model.Runtime is null).Take(Top).ToArray());
    }

    /// <summary>One Hub list entry (<c>full=true&amp;config=true</c>) judged for one kind; null for entries never worth showing.</summary>
    public static PopularModel? Evaluate(ModelSurface kind, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "id") is not { } id ||
            !HuggingFaceDiscoveryService.ValidRepository(id) || Flag(item, "private")) return null;
        // Test fixtures published by library authors are downloaded by CI systems, not used.
        if (id.Contains("internal-testing/", StringComparison.OrdinalIgnoreCase) ||
            id[(id.IndexOf('/') + 1)..].StartsWith("tiny-random", StringComparison.OrdinalIgnoreCase)) return null;

        var tags = Strings(item, "tags");
        var files = item.TryGetProperty("siblings", out var siblings) && siblings.ValueKind == JsonValueKind.Array
            ? siblings.EnumerateArray().Select(file => Text(file, "rfilename") ?? "").ToArray() : [];
        var gated = item.TryGetProperty("gated", out var gate) && gate.ValueKind is not (JsonValueKind.False or JsonValueKind.Null) &&
                    !(gate.ValueKind == JsonValueKind.String && gate.GetString() is "false" or "");
        var (runtime, catalogId, reason) = Judge(kind, id, Text(item, "library_name"), tags, files, item);
        return new(id,
            item.TryGetProperty("downloads", out var downloads) && downloads.TryGetInt64(out var count) ? count : 0,
            item.TryGetProperty("likes", out var likes) && likes.TryGetInt64(out var liked) ? liked : 0,
            DateTimeOffset.TryParse(Text(item, "lastModified"), out var modified) ? modified : null,
            tags.FirstOrDefault(tag => tag.StartsWith("license:", StringComparison.Ordinal))?["license:".Length..],
            gated, "https://huggingface.co/" + id, runtime, catalogId, reason);
    }

    private static (string? Runtime, string? CatalogModelId, string? Reason) Judge(ModelSurface kind, string id,
        string? library, string[] tags, string[] files, JsonElement item)
    {
        if (CuratedFor(kind, id) is { } curated) return (curated.Runtime, curated.Id, null);
        bool Tagged(params string[] names) => names.Any(name =>
            tags.Contains(name, StringComparer.OrdinalIgnoreCase) || string.Equals(library, name, StringComparison.OrdinalIgnoreCase));
        bool Has(Func<string, bool> match) => files.Any(match);

        // Merged fine-tunes keep the "lora" tag: it is an add-on only when the repository has no complete model beside it.
        var complete = kind == ModelSurface.ImageGeneration ? files.Contains("model_index.json")
            : files.Contains("config.json") || Has(file => file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) &&
                !file.Contains("lora", StringComparison.OrdinalIgnoreCase) && !file.Contains("adapter", StringComparison.OrdinalIgnoreCase));
        if (files.Contains("adapter_config.json") || Tagged("lora", "peft") && !complete) return (null, null, Reasons.Adapter);
        if (Tagged("mlx", "mlx-audio", "coreml", "whisperkit", "openvino", "audio.cpp", "transformers.js"))
            return (null, null, Reasons.Format);
        var gguf = Tagged("gguf") || Has(file => file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase));
        var safetensors = Has(file => file.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase));
        var config = item.TryGetProperty("config", out var value) && value.ValueKind == JsonValueKind.Object ? value : default;

        switch (kind)
        {
            case ModelSurface.OpenAi:
                if (Has(file => file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))) return ("llama.cpp", null, null);
                return safetensors ? ("vllm", null, null) : (null, null, Reasons.Format);
            case ModelSurface.ImageGeneration:
            {
                if (gguf || !files.Contains("model_index.json") ||
                    !Has(file => file.StartsWith("unet/", StringComparison.Ordinal) || file.StartsWith("transformer/", StringComparison.Ordinal)))
                    return (null, null, Reasons.Format);
                var pipeline = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("diffusers", out var diffusers) &&
                    diffusers.ValueKind == JsonValueKind.Object ? Text(diffusers, "_class_name") : null;
                if (pipeline is not ("StableDiffusionPipeline" or "StableDiffusionXLPipeline")) return (null, null, Reasons.NewerEngine);
                return Has(file => file.StartsWith("unet/", StringComparison.Ordinal) && file.EndsWith(".safetensors", StringComparison.Ordinal))
                    ? ("diffusers", null, null) : (null, null, Reasons.Format);
            }
            case ModelSurface.SpeechSynthesis:
            {
                var qwen = Tagged("qwen3_tts") || config.ValueKind == JsonValueKind.Object && Text(config, "model_type") == "qwen3_tts";
                if (!qwen) return (null, null, gguf ? Reasons.Format : Reasons.NoEngine);
                var quantized = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("quantization_config", out _);
                return !gguf && !quantized && safetensors && Has(file => file.StartsWith("speech_tokenizer/", StringComparison.Ordinal))
                    ? ("qwen-tts", null, null) : (null, null, Reasons.Format);
            }
            case ModelSurface.AudioTranscription:
            {
                var whisper = id.Contains("whisper", StringComparison.OrdinalIgnoreCase);
                if (Tagged("ctranslate2") && files.Contains("model.bin") && files.Contains("config.json"))
                    return whisper ? ("faster-whisper", null, null) : (null, null, Reasons.NoEngine);
                return (null, null, whisper ? Reasons.Format : Reasons.NoEngine);
            }
            case ModelSurface.Embedding:
                return Has(file => file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                    ? ("llama.cpp", null, null) : (null, null, Reasons.Format);
            case ModelSurface.MusicGeneration:
                return (null, null, gguf || Tagged("diffusion-single-file") ? Reasons.Format : Reasons.NoEngine);
            default:
                return (null, null, Reasons.NoEngine);
        }
    }

    private static DeployableModelDescriptor? CuratedFor(ModelSurface kind, string id)
    {
        // The ACE-Step organisation was renamed on the Hub; the curated profile keeps the reviewed name, which redirects.
        if (id.Equals("ACE-Music/Ace-Step1.5", StringComparison.OrdinalIgnoreCase)) id = "ACE-Step/Ace-Step1.5";
        return DeployableModelCatalog.All.FirstOrDefault(model => model.Surface == kind &&
            model.ProviderModelName.Split(':')[0].Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string[] Strings(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.String).Select(entry => entry.GetString() ?? "").ToArray()
            : [];
}
