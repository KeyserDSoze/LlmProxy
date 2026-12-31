using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmProxy.NodeAgent;

/// <summary>Explicit, inspectable launch profiles. No shell interpretation or implicit model conversion.</summary>
public static class ManagedRuntimeProfiles
{
    // Switches that select served weights or the listener belong to the managed profile.
    private static readonly string[] ReservedSwitches =
    [
        "--model", "-m", "--model-path", "--hf-repo", "-hf", "-hfr", "--hf-file", "-hff",
        "--model-url", "-mu", "--docker-repo", "-dr", "--mmproj", "-mm", "--host", "--port"
    ];

    public static bool IsReservedSwitch(string argument)
    {
        var name = argument.Split('=', 2)[0].Trim();
        return ReservedSwitches.Contains(name, StringComparer.Ordinal);
    }

    public static void Validate(InstallRequest request)
    {
        if (request.StartAfterInstall && request.CatalogModelId == "custom")
            throw new ArgumentException("Custom checkpoints require explicit start after review.");
        if (string.IsNullOrWhiteSpace(request.CatalogModelId) || request.CatalogModelId.Length > 200)
            throw new ArgumentException("catalogModelId is required and must be at most 200 characters.");
        if (string.IsNullOrWhiteSpace(request.ProviderModelName) || request.ProviderModelName.Length > 300)
            throw new ArgumentException("providerModelName is required and must be at most 300 characters.");
        if (request.Runtime is not ("vllm" or "llama.cpp" or "sglang" or "airllm" or "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep"))
            throw new ArgumentException("Unsupported runtime. Only vllm, llama.cpp, sglang and experimental airllm are managed.");
        if (request.TensorParallelSize < 1 || request.TensorParallelSize > 64)
            throw new ArgumentOutOfRangeException(nameof(request.TensorParallelSize));
        if (request.Port is < 1024 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(request.Port));
        if (request.ExtraArguments is { Count: > 64 } || request.ExtraArguments?.Any(arg => arg.Length > 500) == true)
            throw new ArgumentException("Too many or too-long runtime arguments.");
        if (request.ExtraArguments?.FirstOrDefault(IsReservedSwitch) is { } reserved)
            throw new ArgumentException(
                $"Runtime argument '{reserved}' is managed by LlmProxy (model source, host, port) and cannot be overridden.");
        if (request.MaxNumSeqs is < 1 or > 128)
            throw new ArgumentOutOfRangeException(nameof(request.MaxNumSeqs), "Allowed concurrent sequence configuration: 1–128.");
        if (request.MaxModelLen is < 256 or > 262144)
            throw new ArgumentOutOfRangeException(nameof(request.MaxModelLen));
        if (request.MaxOutputTokens is not null &&
            (request.Runtime != "airllm" || request.MaxOutputTokens is < 1 or > 4096))
            throw new ArgumentOutOfRangeException(nameof(request.MaxOutputTokens),
                "Maximum output token configuration is supported by AirLLM only (1–4096).");
        if (request.Runtime == "airllm" && request.MaxOutputTokens is int output &&
            output > (request.MaxModelLen ?? 8192))
            throw new ArgumentOutOfRangeException(nameof(request.MaxOutputTokens),
                "Maximum output cannot exceed the configured model context.");
        if (request.KvCacheDtype is not null && request.KvCacheDtype is not ("auto" or "fp8"))
            throw new ArgumentException("KV cache dtype must be auto or fp8.");
        if (request.CpuOffloadGiB is < 0 or > 1024 or double.NaN or double.PositiveInfinity or double.NegativeInfinity)
            throw new ArgumentOutOfRangeException(nameof(request.CpuOffloadGiB));
        if (request.GpuMemoryUtilization is double memoryFraction &&
            (!double.IsFinite(memoryFraction) || memoryFraction < 0.1 || memoryFraction > 0.95))
            throw new ArgumentOutOfRangeException(nameof(request.GpuMemoryUtilization),
                "vLLM GPU memory fraction must be between 0.10 and 0.95.");
        if (request.GpuMemoryUtilization is not null && request.Runtime != "vllm")
            throw new ArgumentException("GPU memory utilization setting is supported for vLLM only.");

        if (!string.IsNullOrEmpty(request.GpuDevices))
        {
            if (request.GpuDevices.Length > 80 ||
                !Regex.IsMatch(request.GpuDevices, @"^[0-9]{1,2}(?:,[0-9]{1,2})*$"))
                throw new ArgumentException("GPU assignment must be comma-separated numeric indices, e.g. 0,1.");
            var devices = request.GpuDevices.Split(',');
            if (devices.Distinct(StringComparer.Ordinal).Count() != devices.Length)
                throw new ArgumentException("GPU assignment may not repeat a device.");
            if (request.Runtime is "vllm" or "sglang" && devices.Length < request.TensorParallelSize)
                throw new ArgumentException("Assigned GPU count is smaller than requested tensor parallel size.");
            if (request.Runtime == "airllm" && devices.Length != 1)
                throw new ArgumentException("AirLLM experimental runtime uses exactly one selected GPU.");
        }

        if (request.Runtime == "sglang" && (request.KvCacheDtype is not null || request.CpuOffloadGiB is not null))
            throw new ArgumentException("vLLM-only KV cache and CPU weight offload flags are not supported for SGLang.");
        if (request.Runtime == "airllm")
        {
            if (request.TensorParallelSize != 1)
                throw new ArgumentException("Experimental AirLLM is single worker, tensor-parallel size must be one.");
            if (request.KvCacheDtype is not null || request.CpuOffloadGiB is not null)
                throw new ArgumentException("vLLM-only flags are not supported for AirLLM.");
            if (request.ExtraArguments is { Count: > 0 })
                throw new ArgumentException("Arbitrary AirLLM startup arguments are not permitted.");
            if (!Regex.IsMatch(request.ProviderModelName, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
                throw new ArgumentException("AirLLM requires a valid Hugging Face repository ID.");
        }
        // An operator's own repository, on the engines whose adapter can load any model of its family.
        var custom = request.CatalogModelId == "custom" && request.Runtime is "faster-whisper" or "qwen-tts" or "diffusers";
        if (custom && !Regex.IsMatch(request.ProviderModelName, @"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$"))
            throw new ArgumentException("A custom media model needs a Hugging Face repository ID (org/model).");
        if (request.Runtime == "faster-whisper")
        {
            if (!custom && (request.CatalogModelId, request.ProviderModelName) is not (
                    ("whisper-tiny-cpu", "Systran/faster-whisper-tiny") or
                    ("whisper-base-cpu", "Systran/faster-whisper-base") or
                    ("whisper-small-cpu", "Systran/faster-whisper-small")))
                throw new ArgumentException("Whisper runtime only allows matching curated CTranslate2 checkpoints.");
            if (request.TensorParallelSize != 1 || request.GpuDevices is not null ||
                request.MaxNumSeqs is not null and not 1 ||
                request.MaxModelLen is not null || request.MaxOutputTokens is not null ||
                request.CpuOffloadGiB is not null || request.KvCacheDtype is not null ||
                request.ExtraArguments is { Count: > 0 })
                throw new ArgumentException("CPU Whisper runtime accepts no Chat/GPU/token settings; concurrency is one.");
        }
        // Non-Chat profiles are intentionally allowlisted; arbitrary runtime code is forbidden.
        if (request.Runtime is "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep")
        {
            var curated = (request.Runtime, request.CatalogModelId, request.ProviderModelName) is
                ("laya", "laya-english-cpu", "convaiinnovations/laya") or
                ("kokoro", "kokoro-english-cpu", "hexgrad/Kokoro-82M") or
                ("acestep", "ace-step-1-5-music", "ACE-Step/Ace-Step1.5") or
                ("diffusers", "ssd-1b-image", "segmind/SSD-1B") or
                ("qwen-tts", "qwen3-tts-voice-design", "Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign") or
                ("qwen-tts", "qwen3-tts-base", "Qwen/Qwen3-TTS-12Hz-1.7B-Base") or
                ("qwen-tts", "qwen3-tts-custom-voice", "Qwen/Qwen3-TTS-12Hz-1.7B-CustomVoice") or
                ("qwen-tts", "qwen3-tts-custom-voice-0-6b", "Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice");
            if (!curated && !custom)
                throw new ArgumentException("Managed media runtime requires its matching curated checkpoint.");
            if (request.TensorParallelSize != 1 || request.MaxNumSeqs is not null and not 1 ||
                request.MaxModelLen is not null || request.MaxOutputTokens is not null ||
                request.CpuOffloadGiB is not null || request.KvCacheDtype is not null ||
                request.ExtraArguments is { Count: > 0 })
                throw new ArgumentException("Managed media runtime uses a fixed one-worker profile without Chat settings.");
            if ((request.Runtime is "laya" or "kokoro") && request.GpuDevices is not null)
                throw new ArgumentException("CPU media models cannot select GPUs.");
            if (request.Runtime is "qwen-tts" or "diffusers" or "acestep" && request.GpuDevices is not null &&
                !Regex.IsMatch(request.GpuDevices, @"^[0-9]{1,2}$"))
                throw new ArgumentException(request.Runtime switch {
                    "acestep" => "ACE-Step supports only one selected NVIDIA GPU.",
                    "qwen-tts" => "Qwen3-TTS supports only one selected NVIDIA GPU.",
                    _ => "Diffusers supports only one selected NVIDIA GPU." });
        }
        if (request.Runtime == "llama.cpp")
        {
            if (request.TensorParallelSize != 1)
                throw new ArgumentException("llama.cpp does not use vLLM tensor parallel size.");
            if (request.KvCacheDtype is not null || request.CpuOffloadGiB is not null)
                throw new ArgumentException("vLLM KV cache and CPU weight offload flags cannot be applied to llama.cpp.");
            if (!Regex.IsMatch(request.ProviderModelName, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+(:[A-Za-z0-9_.-]+)?$"))
                throw new ArgumentException("llama.cpp requires a trusted Hugging Face GGUF repo[/model] with optional :quant tag.");
        }
    }

    /// <summary>
    /// A llama.cpp embedding model carries a physical batch as large as the per-slot context (it refuses a longer input).
    /// When the context or the slot count changes, that batch has to follow, or the new context could not be used.
    /// The formula is the one the gateway applies at install time.
    /// </summary>
    public static IReadOnlyList<string> WithEmbeddingBatch(string runtime, IReadOnlyList<string> arguments, int context, int sequences)
    {
        if (runtime != "llama.cpp" || !arguments.Contains("--embedding", StringComparer.Ordinal)) return arguments;
        var kept = new List<string>();
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];
            if (argument is "--batch-size" or "--ubatch-size" or "-b" or "-ub") { i++; continue; }
            if (argument.StartsWith("--batch-size=", StringComparison.Ordinal) || argument.StartsWith("--ubatch-size=", StringComparison.Ordinal)) continue;
            kept.Add(argument);
        }
        var batch = Math.Clamp(context / Math.Max(1, sequences), 512, 8192).ToString(CultureInfo.InvariantCulture);
        kept.AddRange(["--batch-size", batch, "--ubatch-size", batch]);
        return kept;
    }

    /// <summary>Why this installation cannot take these limits, or null when it can. Checked before anything is stopped.</summary>
    public static string? LimitsProblem(ManagedModelRecord record, ManagedProfileUpdate update)
    {
        try
        {
            Validate(new InstallRequest(record.CatalogModelId, record.ProviderModelName, record.Port, record.TensorParallelSize,
                record.ExtraArguments, record.Runtime, update.MaxNumSeqs, update.MaxModelLen, record.KvCacheDtype, record.CpuOffloadGiB,
                null, record.GpuDevices, update.MaxOutputTokens, false, update.GpuMemoryUtilization));
            return null;
        }
        catch (ArgumentException error) { return error.Message; }
    }

    public static ManagedModelRecord WithLimits(ManagedModelRecord record, ManagedProfileUpdate update) => record with
    {
        MaxModelLen = update.MaxModelLen,
        MaxNumSeqs = update.MaxNumSeqs,
        MaxOutputTokens = update.MaxOutputTokens,
        GpuMemoryUtilization = update.GpuMemoryUtilization,
        ExtraArguments = WithEmbeddingBatch(record.Runtime, record.ExtraArguments, update.MaxModelLen, update.MaxNumSeqs)
    };

    /// <summary>Puts back the limits of an earlier record while keeping everything else of the current one.</summary>
    public static ManagedModelRecord RestoreLimits(ManagedModelRecord current, ManagedModelRecord previous) => current with
    {
        MaxModelLen = previous.MaxModelLen,
        MaxNumSeqs = previous.MaxNumSeqs,
        MaxOutputTokens = previous.MaxOutputTokens,
        GpuMemoryUtilization = previous.GpuMemoryUtilization,
        ExtraArguments = previous.ExtraArguments
    };

    public static ManagedModelRecord? FindMatchingInstallation(IReadOnlyList<ManagedModelRecord> rows, InstallRequest request) =>
        rows.FirstOrDefault(record =>
            string.Equals(record.CatalogModelId, request.CatalogModelId.Trim(), StringComparison.OrdinalIgnoreCase) &&
            Matches(record, request) &&
            (request.Port is null || record.Port == request.Port));

    public static bool Matches(ManagedModelRecord record, InstallRequest request) =>
        record.Runtime == request.Runtime &&
        record.ProviderModelName == request.ProviderModelName.Trim() &&
        record.TensorParallelSize == request.TensorParallelSize &&
        record.MaxNumSeqs == request.MaxNumSeqs &&
        record.MaxModelLen == request.MaxModelLen &&
        record.MaxOutputTokens == request.MaxOutputTokens &&
        record.KvCacheDtype == request.KvCacheDtype &&
        record.CpuOffloadGiB == request.CpuOffloadGiB &&
        record.GpuMemoryUtilization == request.GpuMemoryUtilization &&
        record.GpuDevices == request.GpuDevices &&
        record.ExtraArguments.SequenceEqual(request.ExtraArguments ?? []);

    public static string Image(ManagedModelRecord record, NodeAgentOptions options) => ImageForRuntime(record.Runtime, options);

    /// <summary>The Docker image a runtime engine runs from. Shared with the engine inventory so both always agree.</summary>
    public static string ImageForRuntime(string? runtime, NodeAgentOptions options) =>
        runtime switch
        {
            "llama.cpp" => options.LlamaCppDockerImage,
            "sglang" => options.SglangDockerImage,
            "airllm" => "llmproxy-airllm:0.3",
            // A changed adapter gets a new tag: an image already on the server is never rebuilt under the same one.
            "faster-whisper" => "llmproxy-faster-whisper:0.2",
            "laya" => "llmproxy-laya:0.1",
            "kokoro" => "llmproxy-kokoro:0.1",
            "qwen-tts" => "llmproxy-qwen-tts:0.1",
            "diffusers" => "llmproxy-diffusers:0.2",
            "acestep" => "llmproxy-acestep:0.1",
            _ => options.DockerImage
        };

    public static IReadOnlyList<string> Arguments(ManagedModelRecord record, NodeAgentOptions options,
        bool? gpuAvailable = null)
    {
        var args = new List<string>();
        if (record.Runtime is "airllm" or "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep")
        {
            // Entrypoint in the locally-built, allowlisted serving image.
            // Queued requests must never be mistaken for GPU-parallel inference.
        }
        else if (record.Runtime == "llama.cpp")
        {
            if (record.ModelFile is { Length: > 0 } file && record.SourceRevision is { Length: 40 } revision)
            {
                // Pinned local GGUF prepared by the Agent: llama-server never resolves -hf at start.
                var (repository, _) = GgufFileSelector.SplitRepositoryTag(record.ProviderModelName);
                args.AddRange(["--model", GgufModelStore.ContainerPath(repository, revision, file)]);
                if (record.MmprojFile is { Length: > 0 } mmproj)
                    args.AddRange(["--mmproj", GgufModelStore.ContainerPath(repository, revision, mmproj)]);
            }
            else args.AddRange(["--hf-repo", record.ProviderModelName]);
            args.AddRange(["--alias", record.ProviderModelName,
                "--host", "0.0.0.0", "--port", "8080", "--cont-batching", "--metrics"]);
            if (gpuAvailable ?? options.UseNvidiaGpus) args.AddRange(["--n-gpu-layers", "-1"]);
            if (record.MaxNumSeqs is int parallel) args.AddRange(["--parallel", parallel.ToString(CultureInfo.InvariantCulture)]);
            if (record.MaxModelLen is int context) args.AddRange(["--ctx-size", context.ToString(CultureInfo.InvariantCulture)]);
        }
        else if (record.Runtime == "sglang")
        {
            args.AddRange(["python3", "-m", "sglang.launch_server", "--model-path", record.ProviderModelName,
                "--host", "0.0.0.0", "--port", "30000", "--tp-size",
                record.TensorParallelSize.ToString(CultureInfo.InvariantCulture), "--enable-metrics"]);
            if (record.MaxNumSeqs is int parallel) args.AddRange(["--max-running-requests", parallel.ToString(CultureInfo.InvariantCulture)]);
            if (record.MaxModelLen is int context) args.AddRange(["--context-length", context.ToString(CultureInfo.InvariantCulture)]);
        }
        else
        {
            args.AddRange(["--model", record.ProviderModelName, "--tensor-parallel-size",
                record.TensorParallelSize.ToString(CultureInfo.InvariantCulture)]);
            if (record.MaxNumSeqs is int parallel) args.AddRange(["--max-num-seqs", parallel.ToString(CultureInfo.InvariantCulture)]);
            if (record.MaxModelLen is int context) args.AddRange(["--max-model-len", context.ToString(CultureInfo.InvariantCulture)]);
            if (record.KvCacheDtype is not null) args.AddRange(["--kv-cache-dtype", record.KvCacheDtype]);
            if (record.CpuOffloadGiB is double cpu) args.AddRange(["--cpu-offload-gb", cpu.ToString(CultureInfo.InvariantCulture)]);
            if (record.GpuMemoryUtilization is double fraction)
                args.AddRange(["--gpu-memory-utilization", fraction.ToString(CultureInfo.InvariantCulture)]);
        }
        // Family knowledge (parsers, sampling) goes before the operator's arguments, and a flag the operator
        // already set is never added twice, so an explicit choice always wins.
        args.AddRange(ModelFamilyProfile.ArgumentsFor(
            record.ProviderModelName, record.Runtime, record.ExtraArguments, options.ApplyModelFamilyProfiles));

        // The typed safety setting is authoritative when an older profile
        // already contains the same vLLM flag as a free-form extra argument.
        for (var i = 0; i < record.ExtraArguments.Count; i++)
        {
            var arg = record.ExtraArguments[i];
            if (record.Runtime == "vllm" && record.GpuMemoryUtilization is not null &&
                (arg == "--gpu-memory-utilization" || arg.StartsWith("--gpu-memory-utilization=", StringComparison.Ordinal)))
            {
                if (arg == "--gpu-memory-utilization" && i + 1 < record.ExtraArguments.Count) i++;
                continue;
            }
            args.Add(arg);
        }
        return args;
    }
}
