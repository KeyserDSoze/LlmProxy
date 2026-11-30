using System.Text.Json;
using System.Text.Json.Nodes;
using LlmProxy.Api.Admin;
using LlmProxy.Api.Multimodal;
using LlmProxy.Api.OpenAi;
using LlmProxy.Application.Routing;
using LlmProxy.Domain.Models;

namespace LlmProxy.UnitTests.Api;

public sealed class MusicGenerationTests
{
    private static string? Validate(string json) => SongRequest.Validate(JsonNode.Parse(json)!.AsObject());

    [Theory]
    [InlineData("{\"style\":\"lo-fi hip hop\"}")]
    [InlineData("{\"style\":\"pop\",\"title\":\"Notte\",\"lyrics\":\"[Verse]\\nciao\",\"duration\":180,\"response_format\":\"WAV\",\"language\":\"it\"}")]
    [InlineData("{\"style\":\"pop\",\"duration\":10}")]
    [InlineData("{\"style\":\"pop\",\"duration\":600}")]
    public void A_song_brief_with_a_style_is_accepted(string json) => Assert.Null(Validate(json));

    [Theory]
    [InlineData("{}", "style")]
    [InlineData("{\"style\":\"  \"}", "style")]
    [InlineData("{\"style\":5}", "style must be a string")]
    [InlineData("{\"style\":\"pop\",\"lyrics\":[\"a\"]}", "lyrics must be a string")]
    [InlineData("{\"style\":\"pop\",\"title\":null}", null)]
    [InlineData("{\"style\":\"pop\",\"duration\":9}", "between 10 and 600")]
    [InlineData("{\"style\":\"pop\",\"duration\":601}", "between 10 and 600")]
    [InlineData("{\"style\":\"pop\",\"duration\":\"long\"}", "number of seconds")]
    [InlineData("{\"style\":\"pop\",\"response_format\":\"ogg\"}", "response_format")]
    [InlineData("{\"style\":\"pop\",\"response_format\":3}", "response_format")]
    public void A_malformed_song_brief_is_refused_with_a_reason(string json, string? reason)
    {
        var problem = Validate(json);
        if (reason is null) Assert.Null(problem);
        else Assert.Contains(reason, problem);
    }

    [Fact]
    public void Text_fields_are_bounded()
    {
        Assert.Contains("2000", Validate(JsonSerializer.Serialize(new { style = new string('a', SongRequest.MaxStyleLength + 1) })));
        Assert.Contains("10000", Validate(JsonSerializer.Serialize(new { style = "pop", lyrics = new string('a', SongRequest.MaxLyricsLength + 1) })));
        Assert.Contains("200", Validate(JsonSerializer.Serialize(new { style = "pop", title = new string('a', SongRequest.MaxTitleLength + 1) })));
        Assert.Null(Validate(JsonSerializer.Serialize(new { style = new string('a', SongRequest.MaxStyleLength) })));
    }

    [Fact]
    public void Music_models_are_listed_as_audio_producing_text_input_on_the_song_endpoint()
    {
        var model = JsonSerializer.SerializeToElement(
            ModelDetails.From(new PublicModel(Guid.NewGuid(), "studio", false, false, ModelSurface.MusicGeneration)), ModelDetails.Json);
        Assert.Equal("music", model.GetProperty("type").GetString());
        Assert.Equal("text", model.GetProperty("input_modalities")[0].GetString());
        Assert.Equal("audio", model.GetProperty("output_modalities")[0].GetString());
        Assert.Equal("/v1/audio/songs", model.GetProperty("endpoints")[0].GetString());
        Assert.Equal(JsonValueKind.Null, model.GetProperty("context_window").ValueKind);
    }

    [Fact]
    public void The_modalities_listing_offers_music_with_its_running_models()
    {
        var root = JsonSerializer.SerializeToElement(ModelDetails.Modalities(
            [new PublicModel(Guid.NewGuid(), "studio", false, false, ModelSurface.MusicGeneration)]), ModelDetails.Json);
        var music = root.GetProperty("data").EnumerateArray().Single(item => item.GetProperty("type").GetString() == "music");
        Assert.Equal("studio", music.GetProperty("models")[0].GetProperty("id").GetString());
        Assert.Equal("/v1/audio/songs", music.GetProperty("endpoints")[0].GetString());
    }

    [Fact]
    public void ACE_Step_is_a_gpu_song_model_that_is_not_a_chat_checkpoint()
    {
        var descriptor = DeployableModelCatalog.Find("ace-step-1-5-music");
        Assert.NotNull(descriptor);
        Assert.Equal("acestep", descriptor.Runtime);
        Assert.Equal("ACE-Step/Ace-Step1.5", descriptor.ProviderModelName);
        Assert.Equal(ModelSurface.MusicGeneration, descriptor.Surface);
        Assert.Equal("MIT", descriptor.License);
        Assert.False(descriptor.SupportsTools);
        Assert.False(descriptor.SupportsStreaming);
        Assert.Equal(1, descriptor.MinimumGpuCount);

        var caps = ModelCapabilitiesCatalog.Resolve(descriptor.ProviderModelName, descriptor.Runtime);
        Assert.Equal("unsupported", caps.Chat.Serving);
        Assert.Contains("/v1/audio/songs", caps.Notes);
    }
}
