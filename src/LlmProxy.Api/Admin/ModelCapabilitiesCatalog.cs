namespace LlmProxy.Api.Admin;

/// <summary>
/// Conservative, inspectable capability declarations. These are NOT benchmarks
/// and do not imply that a given host has passed a live Chat/Tools/SSE test.
/// Do not infer model features from the runtime alone or vice versa.
/// </summary>
public static class ModelCapabilitiesCatalog
{
    public sealed record Feature(string Model, string Serving, string Explanation);
    public sealed record Profile(
        string ProviderModelName,
        string Runtime,
        string Source,
        string? ModelCardUrl,
        Feature Chat,
        Feature ToolCalling,
        Feature Streaming,
        Feature Vision,
        Feature Thinking,
        int? NativeContextTokens,
        int? ExtendedContextTokens,
        int? ServingContextTokens,
        int? MaximumOutputTokens,
        string Notes,
        Feature? AudioTranscription = null);

    /// <summary>
    /// Runtimes such as llama.cpp serve Chat by default, so a profile resolved from the runtime alone would claim Chat for an
    /// embedding model. For those surfaces the model-level features are declared unsupported and the notes say what it serves.
    /// </summary>
    public static Profile ForSurface(Profile profile, LlmProxy.Domain.Models.ModelSurface surface)
    {
        if (surface != LlmProxy.Domain.Models.ModelSurface.Embedding) return profile;
        var unsupported = new Feature("unsupported", "unsupported", "This model returns embedding vectors; it does not generate text.");
        return profile with
        {
            Chat = unsupported, ToolCalling = unsupported, Streaming = unsupported, Vision = unsupported, Thinking = unsupported,
            MaximumOutputTokens = null,
            Notes = "Text embeddings only: POST /v1/embeddings (OpenAI-compatible). Inputs longer than the served context are rejected by the runtime."
        };
    }

    /// <summary>
    /// For a checkpoint the curated catalog does not know, use what its Hugging Face repository declares. A publisher's
    /// declaration upgrades "unknown" to "supported" for the model; serving stays "unverified" until a live check passes.
    /// </summary>
    public static Profile WithHubHints(Profile profile, ModelFeatureHints.Detected? hints)
    {
        if (hints is null || hints.Evidence.Count == 0 || !profile.Source.StartsWith("Unknown", StringComparison.Ordinal))
            return profile;
        var servesChat = profile.Runtime is "vllm" or "sglang" or "llama.cpp";
        Feature upgrade(Feature current, bool detected, string text) =>
            detected && current.Model == "unknown"
                ? new Feature("supported", servesChat ? "unverified" : current.Serving, text + " Run Verify capabilities after the model is started to confirm it.")
                : current;
        return profile with
        {
            Source = "Hugging Face repository metadata (declared by the publisher)",
            ToolCalling = upgrade(profile.ToolCalling, hints.Tools, "The chat template of this checkpoint renders tool definitions and tool calls."),
            Vision = upgrade(profile.Vision, hints.Vision, "The repository declares image input (pipeline, config or projector file)."),
            Thinking = upgrade(profile.Thinking, hints.Reasoning, "The chat template has a reasoning channel."),
            NativeContextTokens = profile.NativeContextTokens ?? hints.ContextWindow,
            Notes = "Capabilities come from the publisher's repository metadata, not from a feature probe on this host."
        };
    }

    public static Profile Resolve(string providerModelName, string runtime, int? maxModelLen = null, int? maxOutputTokens = null)
    {
        var name = providerModelName?.Trim() ?? "";
        var serving = runtime?.Trim().ToLowerInvariant() ?? "";
        var qwen3 = name is
            "Qwen/Qwen3-4B" or "Qwen/Qwen3-8B" or "Qwen/Qwen3-14B" or "Qwen/Qwen3-32B"
            or "Qwen/Qwen3-4B-AWQ" or "Qwen/Qwen3-8B-AWQ"
            or "ggml-org/Qwen3-4B-GGUF:Q4_K_M";
        var standardQwen = name is
            "Qwen/Qwen3-4B" or "Qwen/Qwen3-8B" or "Qwen/Qwen3-14B" or "Qwen/Qwen3-32B";
        var liquid25 = name is "LiquidAI/LFM2.5-24B-A2B" or
            "LiquidAI/LFM2.5-24B-A2B-FP8" or "LiquidAI/LFM2.5-24B-A2B-GGUF:Q4_K_M";
        var mistralText = name == "mistralai/Mistral-7B-Instruct-v0.3";
        var knownText = qwen3 || liquid25 || mistralText;
        var modelCardUrl = name.Contains(':')
            ? "https://huggingface.co/" + name.Split(':')[0]
            : name.Contains('/') && name.Length <= 220
                ? "https://huggingface.co/" + name
                : null;

        if (serving is "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep")
        {
            var unsupported = new Feature("unsupported", "unsupported",
                "This typed inference runtime does not serve OpenAI Chat, vision, tools or reasoning.");
            var note = serving switch {
                "laya" => "Typed POST /v1/systemone classifier; CPU English profile, with explicit logical model routing.",
                "kokoro" => "OpenAI-compatible POST /v1/audio/speech; English af_heart voice and WAV output only.",
                "qwen-tts" => "POST /v1/audio/speech (mp3, wav, flac). The model variant decides how the voice is chosen: a preset voice, a description in instructions (VoiceDesign) or a ref_audio sample (Base).",
                "acestep" => "POST /v1/audio/songs; lyrics (or an instrumental) plus a style become one audio file, 10 to 600 seconds, on NVIDIA CUDA.",
                _ => "OpenAI-compatible POST /v1/images/generations; b64_json PNG only, n=1 and 512/768/1024 square sizes on NVIDIA CUDA."
            };
            return new Profile(name, serving, "Experimental " + serving + " adapter",
                modelCardUrl, unsupported, unsupported, unsupported, unsupported, unsupported,
                null, null, null, null, note);
        }
        if (serving == "faster-whisper")
        {
            var unsupported = new Feature("unsupported", "unsupported",
                "This checkpoint and runtime handle audio input only, not Chat, vision, tools, image generation or TTS.");
            return new Profile(name, serving, "faster-whisper CTranslate2 checkpoints + local CPU adapter",
                modelCardUrl, unsupported, unsupported, unsupported, unsupported, unsupported,
                null, null, null, null,
                "Speech transcription and English translation only. Audio upload limit 25 MiB. " +
                "CPU int8 on x64/ARM64; no promised GPU speedup or Chat token context. " +
                "Verify actual audio latency and transcript correctness before routing traffic.",
                new Feature("supported", "supported",
                    "OpenAI-compatible POST /v1/audio/transcriptions and /v1/audio/translations, " +
                    "file upload with json, verbose_json, text, srt or vtt output."));
        }

        // Runtime properties are adapter/API facts; model properties are separate.
        // Unknown checkpoints never inherit Qwen3 claims from similar-looking names.
        var chat = new Feature(knownText ? "supported" : "unknown",
            serving is "vllm" or "sglang" or "llama.cpp" or "airllm" ? "supported" : "unknown",
            "OpenAI-compatible text Chat endpoint; a successful generation is still required for runtime acceptance.");

        Feature tools = qwen3 || liquid25
            ? new("supported", serving == "airllm" ? "unsupported" : "unverified",
                serving == "airllm"
                    ? "The AirLLM adapter does not accept or parse tool calls."
                    : liquid25
                        ? "LFM2.5 emits special tool-call delimiters and Pythonic calls by default. The engine's OpenAI structured tool_calls parser still needs acceptance."
                        : "The model supports tool use; the managed launch has not verified its tool-call parser and structured API responses.")
            : new("unknown", serving == "airllm" ? "unsupported" : "unverified",
                "Tool calling has not been established for this checkpoint and serving configuration.");

        Feature streaming = new("not-applicable",
            serving == "airllm" ? "unsupported" :
                serving is "vllm" or "sglang" or "llama.cpp" ? "supported" : "unknown",
            serving == "airllm"
                ? "This AirLLM API explicitly rejects stream=true; loading layers is not token streaming."
                : "SSE is a serving-API feature; verify the actual endpoint before advertising it in production.");

        Feature vision = new(knownText ? "unsupported" : "unknown",
            serving == "airllm" || knownText ? "unsupported" : "unverified",
            knownText
                ? "This is a text-only checkpoint, not a vision-language variant."
                : "Vision needs a verified multimodal checkpoint, processor, and compatible runtime.");

        Feature thinking = qwen3
            ? new("supported", "partial",
                serving == "airllm"
                    ? "Qwen3 can emit <think> text using its chat template, but AirLLM exposes no per-request thinking switch or structured reasoning_content."
                    : "Qwen3 supports thinking and non-thinking modes, but a managed runtime needs verified thinking controls and a reasoning parser for structured client integration.")
            : liquid25
                ? new("supported", "partial",
                    "LFM2.5 always reasons and emits <think> text; structured reasoning_content parsing is not verified for this serving image.")
                : new("unknown", "unverified",
                    "Dedicated reasoning mode has not been established for this checkpoint and adapter.");

        int? nativeContext = liquid25 ? 131072 : qwen3 ? 32768 : mistralText ? 32768 : null;
        int? extendedContext = standardQwen ? 131072 : null;
        // The embedded AirLLM adapter enforces MAX_CONTEXT at tokenization and
        // caps max_tokens to the configured per-installation limit (default 256).
        int? activeContext = serving == "airllm" ? maxModelLen ?? 8192 : maxModelLen;
        int? maxOutput = serving == "airllm" ? maxOutputTokens ?? 256 : null;
        var notes = serving == "airllm"
            ? "Experimental single-generator AirLLM. Max input context includes prompt/template tokens. Health 200 is not a verified tools/SSE/multimodal response."
            : "Capabilities are catalog/documentation declarations, not a successful feature probe. Unverified entries require a real serving test.";

        return new Profile(name, serving,
            qwen3 ? "Qwen3 published model card + local adapter contract" :
                liquid25 ? "Liquid AI LFM2.5 published model card + local adapter contract" :
                mistralText ? "Curated text model + local adapter contract" :
                "Unknown checkpoint; no trusted feature declaration",
            modelCardUrl, chat, tools, streaming, vision, thinking,
            nativeContext, extendedContext, activeContext, maxOutput, notes);
    }
}
