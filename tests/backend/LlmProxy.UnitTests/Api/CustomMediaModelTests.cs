using System.Text.Json;
using System.Text.Json.Nodes;
using LlmProxy.Api.Admin;
using LlmProxy.Api.Multimodal;
using LlmProxy.Domain.Models;

namespace LlmProxy.UnitTests.Api;

public sealed class CustomMediaModelTests
{
    private static NodeModelManagementEndpoints.InstallManagedModelRequest Custom(string runtime, string repo, bool force = true) =>
        new("my-model", null, force, null, null, null, null, null, runtime, ProviderModelName: repo);

    [Theory]
    [InlineData("qwen-tts", "someone/qwen3-tts-italian", ModelSurface.SpeechSynthesis, 1)]
    [InlineData("diffusers", "SG161222/RealVisXL_V5.0", ModelSurface.ImageGeneration, 1)]
    [InlineData("faster-whisper", "deepdml/faster-whisper-large-v3-turbo-ct2", ModelSurface.AudioTranscription, 0)]
    public void The_engine_gives_a_custom_media_model_its_kind(string runtime, string repo, ModelSurface surface, int gpus)
    {
        var descriptor = NodeModelManagementEndpoints.ResolveDescriptor("custom", Custom(runtime, repo));
        Assert.NotNull(descriptor);
        Assert.Equal((surface, runtime, gpus), (descriptor.Surface, descriptor.Runtime, descriptor.MinimumGpuCount));
        Assert.Equal(runtime, NodeModelManagementEndpoints.ResolveRuntime(descriptor, runtime));
        Assert.Null(NodeModelManagementEndpoints.ResolveRuntime(descriptor, "vllm"));
        // Like every unverified repository, it needs the explicit acknowledgement.
        Assert.Null(NodeModelManagementEndpoints.ResolveDescriptor("custom", Custom(runtime, repo, force: false)));
        Assert.Null(NodeModelManagementEndpoints.ResolveDescriptor("custom", Custom(runtime, repo + ":Q4_K_M")));
    }

    [Theory]
    [InlineData("kokoro")]
    [InlineData("acestep")]
    [InlineData("laya")]
    public void Single_model_engines_take_no_custom_repository(string runtime) =>
        Assert.Null(NodeModelManagementEndpoints.ResolveDescriptor("custom", Custom(runtime, "org/model")));

    [Fact]
    public void Qwen_tts_catalog_lists_design_cloning_and_preset_voices()
    {
        var models = DeployableModelCatalog.All.Where(model => model.Runtime == "qwen-tts").ToArray();
        Assert.Equal(["qwen3-tts-voice-design", "qwen3-tts-base", "qwen3-tts-custom-voice", "qwen3-tts-custom-voice-0-6b"],
            models.Select(model => model.Id));
        Assert.All(models, model =>
        {
            Assert.Equal(ModelSurface.SpeechSynthesis, model.Surface);
            Assert.Equal("Apache-2.0", model.License);
            Assert.Equal(1, model.MinimumGpuCount);
        });
        Assert.Contains("/v1/audio/speech", ModelCapabilitiesCatalog.Resolve(models[0].ProviderModelName, "qwen-tts").Notes);
    }

    [Fact]
    public void A_Spark_with_34_GiB_free_can_take_a_Qwen_tts_model()
    {
        var spark = new NodeModelManagementEndpoints.HardwareInventory("spark", null, "arm64", 20, 121.6, 34, 900, 500,
            [new("GB10", 121.6, 34, MemoryType: "unified")], null, null);
        Assert.All(DeployableModelCatalog.All.Where(model => model.Runtime == "qwen-tts"),
            model => Assert.NotEqual("insufficient", NodeModelManagementEndpoints.EvaluateCompatibility(model, spark).Status));
    }

    [Theory]
    [InlineData("""{"input":"Hi","voice":"ryan"}""", true)]
    [InlineData("""{"input":"Ciao","instructions":"a calm old man","language":"Italian"}""", true)]
    [InlineData("""{"input":"Hi","task_type":"VoiceDesign"}""", true)]
    [InlineData("""{"input":"Hi","ref_audio":"UklGRg=="}""", true)]
    [InlineData("""{"input":"Hi"}""", false)]
    [InlineData("""{"input":"Hi","instructions":"  "}""", false)]
    [InlineData("""{"input":"Hi","instructions":42}""", false)]
    [InlineData("""{"instructions":"a calm old man"}""", false)]
    public void Speech_needs_a_voice_or_another_way_to_choose_one(string body, bool valid) =>
        Assert.Equal(valid, SpeechRequest.IsValid(JsonNode.Parse(body)!.AsObject()));

    private static HuggingFacePopularService.PopularModel Judge(ModelSurface kind, string json)
    {
        using var document = JsonDocument.Parse(json);
        return HuggingFacePopularService.Evaluate(kind, document.RootElement)!;
    }

    private static string Entry(string id, string[] files, string? tag = null, string? config = null, string? library = null, long downloads = 10) =>
        JsonSerializer.Serialize(new
        {
            id,
            downloads,
            library_name = library,
            tags = tag is null ? new[] { "license:apache-2.0" } : ["license:apache-2.0", tag],
            siblings = files.Select(file => new { rfilename = file }),
            config = config is null ? null : JsonNode.Parse(config)
        });

    [Fact]
    public void Music_shows_five_publishers_and_no_repackaged_copies()
    {
        static HuggingFacePopularService.PopularModel Model(string id, long downloads, string? runtime = null, string? reason = "no_engine") =>
            new(id, downloads, 0, null, null, false, "https://huggingface.co/" + id, runtime, null, runtime is null ? reason : null);

        var result = HuggingFacePopularService.Rank(ModelSurface.MusicGeneration,
        [
            Model("facebook/musicgen-medium", 900), Model("facebook/musicgen-small", 800),
            Model("Comfy-Org/ACE-Step", 700, reason: "format"),
            Model("ACE-Music/acestep-xl", 600), Model("ACE-Music/Ace-Step1.5", 500, "acestep"),
            Model("stabilityai/stable-audio", 400), Model("google/magenta", 300), Model("m-a-p/YuE2", 200), Model("other/sixth", 100)
        ]);

        Assert.Equal("ACE-Music/Ace-Step1.5", Assert.Single(result.Installable).Id);
        Assert.Equal(["facebook/musicgen-medium", "stabilityai/stable-audio", "google/magenta", "m-a-p/YuE2"],
            result.Other.Select(model => model.Id));
    }

    [Fact]
    public void Ranking_knows_what_each_engine_can_load_and_why_not()
    {
        string[] sdxl = ["model_index.json", "unet/diffusion_pytorch_model.safetensors"];
        var good = Judge(ModelSurface.ImageGeneration, Entry("org/xl", sdxl, config: """{"diffusers":{"_class_name":"StableDiffusionXLPipeline"}}"""));
        Assert.Equal(("diffusers", (string?)null, "apache-2.0"), (good.Runtime, good.Reason, good.License));
        Assert.Equal("newer_engine", Judge(ModelSurface.ImageGeneration,
            Entry("org/z", sdxl, config: """{"diffusers":{"_class_name":"ZImagePipeline"}}""")).Reason);
        Assert.Equal("adapter", Judge(ModelSurface.ImageGeneration, Entry("org/lora", ["x.safetensors"], tag: "lora")).Reason);
        Assert.Equal("format", Judge(ModelSurface.ImageGeneration, Entry("org/repack", ["all-in-one.safetensors"])).Reason);

        string[] qwen = ["config.json", "model.safetensors", "speech_tokenizer/model.safetensors"];
        Assert.Equal("qwen-tts", Judge(ModelSurface.SpeechSynthesis, Entry("org/q", qwen, config: """{"model_type":"qwen3_tts"}""")).Runtime);
        Assert.Equal("format", Judge(ModelSurface.SpeechSynthesis,
            Entry("org/q-mlx", qwen, config: """{"model_type":"qwen3_tts"}""", library: "mlx-audio")).Reason);
        Assert.Equal("no_engine", Judge(ModelSurface.SpeechSynthesis, Entry("coqui/XTTS-v2", ["model.pth"])).Reason);

        Assert.Equal("faster-whisper", Judge(ModelSurface.AudioTranscription,
            Entry("org/whisper-ct2", ["model.bin", "config.json"], library: "ctranslate2")).Runtime);
        Assert.Equal("format", Judge(ModelSurface.AudioTranscription, Entry("openai/whisper-large", ["model.safetensors"])).Reason);
        Assert.Equal("llama.cpp", Judge(ModelSurface.Embedding, Entry("org/e-GGUF", ["e-Q8_0.gguf"], tag: "gguf")).Runtime);
        Assert.Equal("format", Judge(ModelSurface.Embedding, Entry("org/e", ["model.safetensors"])).Reason);
        Assert.Equal("vllm", Judge(ModelSurface.OpenAi, Entry("org/chat", ["model.safetensors"])).Runtime);
        Assert.Equal("format", Judge(ModelSurface.OpenAi, Entry("org/chat-mlx", ["model.safetensors"], library: "mlx")).Reason);
        Assert.Equal("llama.cpp", Judge(ModelSurface.OpenAi, Entry("org/merged-GGUF", ["m-Q4_K_M.gguf", "m-LoRA.gguf"], tag: "lora")).Runtime);
        Assert.Equal("adapter", Judge(ModelSurface.OpenAi, Entry("org/only-lora", ["m-LoRA-F16.gguf"], tag: "lora")).Reason);
        Assert.Equal("adapter", Judge(ModelSurface.OpenAi, Entry("org/peft", ["adapter_config.json", "adapter_model.safetensors"])).Reason);
        Assert.Equal("no_engine", Judge(ModelSurface.MusicGeneration, Entry("facebook/musicgen", ["model.safetensors"])).Reason);
    }

    [Fact]
    public void Curated_repositories_open_their_curated_profile_and_test_fixtures_are_hidden()
    {
        var kokoro = Judge(ModelSurface.SpeechSynthesis, Entry("hexgrad/Kokoro-82M", ["kokoro-v1_0.pth"]));
        Assert.Equal(("kokoro", "kokoro-english-cpu"), (kokoro.Runtime, kokoro.CatalogModelId));
        var ace = Judge(ModelSurface.MusicGeneration, Entry("ACE-Music/Ace-Step1.5", ["config.json"]));
        Assert.Equal("ace-step-1-5-music", ace.CatalogModelId);
        using var fixture = JsonDocument.Parse(Entry("optimum-intel-internal-testing/tiny-random-qwen3-tts", ["config.json"]));
        Assert.Null(HuggingFacePopularService.Evaluate(ModelSurface.SpeechSynthesis, fixture.RootElement));
    }

    [Fact]
    public void Top_ten_is_ordered_by_downloads_and_split_from_the_rest()
    {
        var models = Enumerable.Range(1, 30).Select(index => Judge(ModelSurface.Embedding,
            Entry("org/e" + index, [index % 2 == 0 ? "e.gguf" : "model.safetensors"], downloads: index)));
        var result = HuggingFacePopularService.Rank(ModelSurface.Embedding, models);
        Assert.Equal(10, result.Installable.Count);
        Assert.Equal("org/e30", result.Installable[0].Id);
        Assert.Equal("org/e29", result.Other[0].Id);
        Assert.All(result.Other, model => Assert.NotNull(model.Reason));
    }

    [Fact]
    public void Only_kinds_with_an_engine_ask_the_hub()
    {
        Assert.Empty(HuggingFacePopularService.Queries(ModelSurface.Realtime));
        Assert.Empty(HuggingFacePopularService.Queries(ModelSurface.SystemOne));
        Assert.Contains("filter=qwen3_tts&limit=60", HuggingFacePopularService.Queries(ModelSurface.SpeechSynthesis));
    }
}
