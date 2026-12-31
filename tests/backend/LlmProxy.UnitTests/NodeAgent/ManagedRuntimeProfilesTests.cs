using LlmProxy.NodeAgent;

namespace LlmProxy.UnitTests.NodeAgent;

public sealed class ManagedRuntimeProfilesTests
{
    [Fact]
    public void Vllm_profile_generates_explicit_runtime_flags()
    {
        var request = new InstallRequest("qwen3-4b", "Qwen/Qwen3-4B", null, 1, [], "vllm", 12, 8192, "fp8", 8);
        ManagedRuntimeProfiles.Validate(request);
        var args = ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()).ToArray();
        Assert.Contains("--max-num-seqs", args);
        Assert.Contains("12", args);
        Assert.Contains("--kv-cache-dtype", args);
        Assert.Contains("fp8", args);
        Assert.Contains("--cpu-offload-gb", args);
        Assert.Contains("8", args);
    }

    [Fact]
    public void Vllm_memory_fraction_is_explicit_editable_and_validated()
    {
        var request = new InstallRequest("lfm-test", "LiquidAI/LFM2.5-24B-A2B-FP8",
            null, 1, [], "vllm", 1, 16384, GpuMemoryUtilization: 0.7);
        ManagedRuntimeProfiles.Validate(request);
        var args = ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()).ToArray();
        var index = Array.IndexOf(args, "--gpu-memory-utilization");
        Assert.True(index >= 0);
        Assert.Equal("0.7", args[index + 1]);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ManagedRuntimeProfiles.Validate(request with { GpuMemoryUtilization = 0.99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ManagedRuntimeProfiles.Validate(request with { GpuMemoryUtilization = 0.01 }));
        Assert.Throws<ArgumentException>(() =>
            ManagedRuntimeProfiles.Validate(request with { Runtime = "sglang" }));
        Assert.False(ManagedRuntimeProfiles.Matches(ToRecord(request),
            request with { GpuMemoryUtilization = 0.8 }));
    }

    [Fact]
    public void Typed_memory_fraction_replaces_obsolete_extra_flag_without_duplicates()
    {
        var record = ToRecord(new InstallRequest("lfm-test", "LiquidAI/LFM2.5-24B-A2B-FP8",
            null, 1, ["--gpu-memory-utilization", "0.92", "--enforce-eager"],
            "vllm", 1, 16384, GpuMemoryUtilization: 0.7));
        var args = ManagedRuntimeProfiles.Arguments(record, Options()).ToArray();
        Assert.Equal(1, args.Count(arg => arg == "--gpu-memory-utilization"));
        Assert.DoesNotContain("0.92", args);
        Assert.Contains("--enforce-eager", args);
    }

    [Fact]
    public void Llama_profile_uses_gguf_and_correct_port_and_parallel_flag()
    {
        var request = new InstallRequest("qwen3-4b-gguf-q4", "ggml-org/Qwen3-4B-GGUF:Q4_K_M", null, 1, [], "llama.cpp", 4, 32768);
        ManagedRuntimeProfiles.Validate(request);
        var args = ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()).ToArray();
        Assert.Contains("--hf-repo", args);
        Assert.Contains("--parallel", args);
        Assert.Contains("4", args);
        Assert.Contains("--ctx-size", args);
        Assert.Contains("32768", args);
        Assert.DoesNotContain("--tensor-parallel-size", args);
    }

    [Fact]
    public void Prepared_llama_profile_starts_from_the_pinned_local_gguf_and_projector()
    {
        const string revision = "0123456789abcdef0123456789abcdef01234567";
        var request = new InstallRequest("custom", "unsloth/gemma-3-4b-it-GGUF:Q4_K_M", null, 1, [], "llama.cpp", 2, 8192);
        var record = ToRecord(request) with
        {
            SourceRevision = revision, ModelFile = "gemma-3-4b-it-Q4_K_M.gguf", MmprojFile = "mmproj-F16.gguf"
        };
        var args = ManagedRuntimeProfiles.Arguments(record, Options(), gpuAvailable: true).ToArray();
        Assert.DoesNotContain("--hf-repo", args);
        Assert.Equal("/root/.cache/huggingface/hub/models--unsloth--gemma-3-4b-it-GGUF/snapshots/" + revision +
            "/gemma-3-4b-it-Q4_K_M.gguf", args[Array.IndexOf(args, "--model") + 1]);
        Assert.EndsWith("/snapshots/" + revision + "/mmproj-F16.gguf", args[Array.IndexOf(args, "--mmproj") + 1]);
        Assert.Equal("unsloth/gemma-3-4b-it-GGUF:Q4_K_M", args[Array.IndexOf(args, "--alias") + 1]);
        Assert.Contains("--n-gpu-layers", args);
    }

    [Fact]
    public void Llama_gpu_offload_follows_the_detected_gpu_runtime_not_only_configuration()
    {
        var request = new InstallRequest("qwen3-4b-gguf-q4", "ggml-org/Qwen3-4B-GGUF:Q4_K_M", null, 1, [], "llama.cpp", 1, 8192);
        Assert.DoesNotContain("--n-gpu-layers",
            ManagedRuntimeProfiles.Arguments(ToRecord(request), Options(), gpuAvailable: false));
        Assert.Contains("--n-gpu-layers",
            ManagedRuntimeProfiles.Arguments(ToRecord(request), Options(), gpuAvailable: true));
    }

    [Theory]
    [InlineData("--model")]
    [InlineData("-m")]
    [InlineData("--hf-repo")]
    [InlineData("--port=9000")]
    [InlineData("--host")]
    [InlineData("--mmproj")]
    public void Extra_arguments_cannot_override_managed_model_source_or_listener(string argument)
    {
        var request = new InstallRequest("qwen3-4b-gguf-q4", "ggml-org/Qwen3-4B-GGUF:Q4_K_M", null, 1,
            [argument, "value"], "llama.cpp", 1, 8192);
        var error = Assert.Throws<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request));
        Assert.Contains("managed by LlmProxy", error.Message);
        ManagedRuntimeProfiles.Validate(request with { ExtraArguments = ["--flash-attn", "on"] });
    }

    [Fact]
    public void Sglang_profile_uses_server_compatible_flags()
    {
        var request = new InstallRequest("awq-sglang", "Qwen/Qwen3-4B-AWQ", null, 1, [], "sglang", 12, 8192);
        ManagedRuntimeProfiles.Validate(request);
        var args = ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()).ToArray();
        Assert.Contains("sglang.launch_server", args);
        Assert.Contains("--max-running-requests", args);
        Assert.Contains("--context-length", args);
        Assert.Contains("--enable-metrics", args);
        Assert.DoesNotContain("--max-num-seqs", args);
    }

    [Theory]
    [InlineData("airllm", "ggml-org/Qwen3-4B-GGUF:Q4_K_M", null)]
    [InlineData("llama.cpp", "Qwen/Qwen3-4B", "fp8")]
    [InlineData("sglang", "Qwen/Qwen3-4B-AWQ", "fp8")]
    public void Invalid_profiles_are_rejected(string runtime, string model, string? kv)
    {
        var request = new InstallRequest("test", model, null, 1, [], runtime, 4, 8192, kv);
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request));
    }

    [Fact]
    public void Airllm_profile_accepts_one_worker_and_rejects_vllm_flags()
    {
        var request = new InstallRequest("qwen3-4b-airllm", "Qwen/Qwen3-4B", null, 1, [], "airllm", 4, 8192);
        ManagedRuntimeProfiles.Validate(request);
        Assert.Empty(ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()));
        Assert.Equal("llmproxy-airllm:0.3", ManagedRuntimeProfiles.Image(ToRecord(request), Options()));
        Assert.Throws<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { TensorParallelSize = 2 }));
        Assert.Throws<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { KvCacheDtype = "fp8" }));
    }

    [Fact]
    public void Gpu_assignment_is_validated_and_participates_in_profile_identity()
    {
        var baseline = new InstallRequest("qwen3-4b", "Qwen/Qwen3-4B", null, 2, [], "vllm", 2, 8192,
            GpuDevices: "0,1");
        ManagedRuntimeProfiles.Validate(baseline);
        Assert.Throws<ArgumentException>(() => ManagedRuntimeProfiles.Validate(baseline with { GpuDevices = "0;rm -rf /" }));
        Assert.Throws<ArgumentException>(() => ManagedRuntimeProfiles.Validate(baseline with { GpuDevices = "0,0" }));
        Assert.Throws<ArgumentException>(() => ManagedRuntimeProfiles.Validate(baseline with { GpuDevices = "0" }));
        Assert.False(ManagedRuntimeProfiles.Matches(ToRecord(baseline), baseline with { GpuDevices = "2,3" }));
    }

    [Fact]
    public void One_catalog_supports_multiple_profiles_and_identical_reinstallation()
    {
        var first = new InstallRequest("qwen3-4b", "Qwen/Qwen3-4B", null, 1, [], "vllm", 1, 8192);
        var second = first with { MaxNumSeqs = 12 };
        var rows = new[] {
            ToRecord(first) with { InstallationId = "first", Port = 18000 },
            ToRecord(second) with { InstallationId = "second", Port = 18001 }
        };
        Assert.Equal("first", ManagedRuntimeProfiles.FindMatchingInstallation(rows, first)?.InstallationId);
        Assert.Equal("second", ManagedRuntimeProfiles.FindMatchingInstallation(rows, second)?.InstallationId);
        Assert.Null(ManagedRuntimeProfiles.FindMatchingInstallation(rows, first with { MaxModelLen = 16384 }));
        Assert.Null(ManagedRuntimeProfiles.FindMatchingInstallation(rows, second with { Port = 18002 }));
    }

    [Fact]
    public void Same_model_different_profile_cannot_be_silently_reused()
    {
        var baseline = new InstallRequest("qwen3-4b", "Qwen/Qwen3-4B", null, 1, [], "vllm", 1, 8192);
        var changed = baseline with { MaxNumSeqs = 12 };
        Assert.False(ManagedRuntimeProfiles.Matches(ToRecord(baseline), changed));
        Assert.True(ManagedRuntimeProfiles.Matches(ToRecord(baseline), baseline));
    }

    [Theory]
    [InlineData(512, 8192, true)]
    [InlineData(4096, 8192, true)]
    [InlineData(4097, 8192, false)]
    [InlineData(2048, 1024, false)]
    [InlineData(0, 8192, false)]
    public void Airllm_output_cap_respects_engine_and_context_budget(int output, int context, bool valid)
    {
        var request = new InstallRequest("qwen3-8b-airllm", "Qwen/Qwen3-8B",
            null, 1, [], "airllm", 1, context, MaxOutputTokens: output);
        if (valid) ManagedRuntimeProfiles.Validate(request);
        else Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request));
    }

    [Fact]
    public void NonAirllm_engines_must_not_claim_a_global_output_cap()
    {
        var request = new InstallRequest("qwen3-8b", "Qwen/Qwen3-8B",
            null, 1, [], "vllm", 4, 8192, MaxOutputTokens: 512);
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request));
    }

    [Fact]
    public void Output_cap_participates_in_installation_identity()
    {
        var request = new InstallRequest("qwen3-8b-airllm", "Qwen/Qwen3-8B",
            null, 1, [], "airllm", 1, 8192, MaxOutputTokens: 512);
        var record = ToRecord(request) with { MaxOutputTokens = 512 };
        Assert.True(ManagedRuntimeProfiles.Matches(record, request));
        Assert.False(ManagedRuntimeProfiles.Matches(record,
            request with { MaxOutputTokens = 256 }));
    }

    [Theory]
    [InlineData("whisper-tiny-cpu", "Systran/faster-whisper-tiny")]
    [InlineData("whisper-base-cpu", "Systran/faster-whisper-base")]
    [InlineData("whisper-small-cpu", "Systran/faster-whisper-small")]
    public void Whisper_profiles_allow_only_paired_CTranslate2_checkpoints(string catalog, string repo)
    {
        var request = new InstallRequest(catalog, repo, null, 1, [], "faster-whisper", 1);
        ManagedRuntimeProfiles.Validate(request);
        Assert.Empty(ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()));
        Assert.Equal("llmproxy-faster-whisper:0.2", ManagedRuntimeProfiles.Image(ToRecord(request), Options()));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { CatalogModelId = "whisper-tiny-cpu", ProviderModelName = "random/whisper-cpu" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { MaxModelLen = 8192 }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { MaxOutputTokens = 256 }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { GpuDevices = "0" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ExtraArguments = ["--unsafe"] }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { MaxNumSeqs = 2 }));
    }


    [Theory]
    [InlineData("laya", "laya-english-cpu", "convaiinnovations/laya", "llmproxy-laya:0.1")]
    [InlineData("kokoro", "kokoro-english-cpu", "hexgrad/Kokoro-82M", "llmproxy-kokoro:0.1")]
    public void Curated_cpu_media_profiles_reject_chat_and_gpu_options(
        string runtime, string catalogId, string repo, string expectedImage)
    {
        var request = new InstallRequest(catalogId, repo, null, 1, [], runtime, 1);
        ManagedRuntimeProfiles.Validate(request);
        Assert.Equal(expectedImage, ManagedRuntimeProfiles.Image(ToRecord(request), Options()));
        Assert.Empty(ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ProviderModelName = "untrusted/unsafe-model" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { MaxModelLen = 8192 }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { GpuDevices = "0" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ExtraArguments = ["--trust-remote-code"] }));
    }

    [Fact]
    public void Diffusers_requires_curated_ssd1b_and_exactly_one_optional_gpu()
    {
        var request = new InstallRequest("ssd-1b-image", "segmind/SSD-1B",
            null, 1, [], "diffusers", 1, GpuDevices: "0");
        ManagedRuntimeProfiles.Validate(request);
        Assert.Equal("llmproxy-diffusers:0.2", ManagedRuntimeProfiles.Image(ToRecord(request), Options()));
        Assert.Empty(ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ProviderModelName = "untrusted/unsafe-model" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { GpuDevices = "0,1" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { MaxModelLen = 8192 }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ExtraArguments = ["--trust-remote-code"] }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { TensorParallelSize = 2 }));
    }

    [Fact]
    public void AceStep_requires_the_curated_song_model_and_at_most_one_gpu()
    {
        var request = new InstallRequest("ace-step-1-5-music", "ACE-Step/Ace-Step1.5",
            null, 1, [], "acestep", 1, GpuDevices: "0");
        ManagedRuntimeProfiles.Validate(request);
        Assert.Equal("llmproxy-acestep:0.1", ManagedRuntimeProfiles.Image(ToRecord(request), Options()));
        Assert.Empty(ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ProviderModelName = "untrusted/unsafe-model" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { GpuDevices = "0,1" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { MaxModelLen = 8192 }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { ExtraArguments = ["--trust-remote-code"] }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            request with { TensorParallelSize = 2 }));
    }

    [Theory]
    [InlineData("qwen3-tts-voice-design", "Qwen/Qwen3-TTS-12Hz-1.7B-VoiceDesign")]
    [InlineData("qwen3-tts-base", "Qwen/Qwen3-TTS-12Hz-1.7B-Base")]
    [InlineData("qwen3-tts-custom-voice", "Qwen/Qwen3-TTS-12Hz-1.7B-CustomVoice")]
    [InlineData("qwen3-tts-custom-voice-0-6b", "Qwen/Qwen3-TTS-12Hz-0.6B-CustomVoice")]
    [InlineData("custom", "someone/qwen3-tts-italian")]
    public void Qwen_tts_runs_curated_and_custom_repositories_on_one_gpu(string catalog, string repo)
    {
        var request = new InstallRequest(catalog, repo, null, 1, [], "qwen-tts", 1, GpuDevices: "0");
        ManagedRuntimeProfiles.Validate(request);
        Assert.Equal("llmproxy-qwen-tts:0.1", ManagedRuntimeProfiles.Image(ToRecord(request), Options()));
        Assert.Empty(ManagedRuntimeProfiles.Arguments(ToRecord(request), Options()));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { GpuDevices = "0,1" }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { ExtraArguments = ["--trust-remote-code"] }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { MaxModelLen = 8192 }));
    }

    [Theory]
    [InlineData("diffusers", "SG161222/RealVisXL_V5.0")]
    [InlineData("faster-whisper", "deepdml/faster-whisper-large-v3-turbo-ct2")]
    public void Custom_repositories_are_allowed_only_as_custom_and_only_as_plain_repository_ids(string runtime, string repo)
    {
        var request = new InstallRequest("custom", repo, null, 1, [], runtime, 1);
        ManagedRuntimeProfiles.Validate(request);
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { CatalogModelId = "ssd-1b-image" }));
        foreach (var unsafeName in new[] { "../../etc", "org/name:Q4", "https://evil/x", "org/name/extra" })
            Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { ProviderModelName = unsafeName }));
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(request with { StartAfterInstall = true }));
    }

    [Theory]
    [InlineData("kokoro")]
    [InlineData("acestep")]
    [InlineData("laya")]
    public void Single_model_engines_refuse_custom_repositories(string runtime) =>
        Assert.ThrowsAny<ArgumentException>(() => ManagedRuntimeProfiles.Validate(
            new InstallRequest("custom", "org/other-model", null, 1, [], runtime, 1)));

    private static ManagedModelRecord ToRecord(InstallRequest r) => new()
    {
        InstallationId = "test",
        CatalogModelId = r.CatalogModelId,
        ProviderModelName = r.ProviderModelName,
        Runtime = r.Runtime,
        MaxNumSeqs = r.MaxNumSeqs,
        MaxModelLen = r.MaxModelLen,
        KvCacheDtype = r.KvCacheDtype,
        CpuOffloadGiB = r.CpuOffloadGiB,
        GpuMemoryUtilization = r.GpuMemoryUtilization,
        GpuDevices = r.GpuDevices,
        Port = 18000,
        TensorParallelSize = r.TensorParallelSize,
        ExtraArguments = r.ExtraArguments ?? []
    };

    private static NodeAgentOptions Options() =>
        new(null, "docker", "vllm/vllm-openai:latest", "/tmp/state", "/tmp/models",
            "localhost", 18000, true, true, 60, 20, "ghcr.io/ggml-org/llama.cpp:server-cuda", "lmsysorg/sglang:latest");
}
