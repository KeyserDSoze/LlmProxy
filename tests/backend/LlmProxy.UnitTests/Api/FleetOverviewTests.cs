using LlmProxy.Api.Admin;
using LlmProxy.Domain.Deployments;
using LlmProxy.Domain.Models;
using LlmProxy.Domain.Nodes;
using LlmProxy.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static LlmProxy.Api.Admin.NodeModelManagementEndpoints;

namespace LlmProxy.UnitTests.Api;

public sealed class FleetOverviewTests
{
    private static InferenceNode Spark()
    {
        var node = new InferenceNode("spark-01", "http://10.0.0.5:8000");
        node.SetManagementBaseAddress("http://10.0.0.5:9000");
        return node;
    }

    private static HardwareInventory Hardware(double available = 34, string memoryType = "unified") => new(
        "spark", "Ubuntu", "Arm64", 20, 120, available, 1900, 1300,
        [new GpuInventory("NVIDIA GB10", memoryType == "unified" ? 0 : 48, memoryType == "unified" ? 0 : 20, MemoryType: memoryType)],
        "docker", "29");

    private static (ModelDefinition Model, ModelDeployment Deployment) Published(InferenceNode node, string name,
        string installation, bool routed = true, ModelSurface surface = ModelSurface.OpenAi)
    {
        var model = new ModelDefinition(name, "org/" + name, surface: surface);
        var deployment = new ModelDeployment(node.Id, model.Id);
        deployment.ConfigureRuntime("http://10.0.0.5:8100", "custom", installation);
        if (routed) deployment.Enable(); else deployment.Disable();
        return (model, deployment);
    }

    private static ManagedModelState State(string installation, string runtime = "llama.cpp", string status = "running",
        int? context = 8192, int? parallel = 2, double? fraction = null) =>
        new(installation, "custom", "org/" + installation, status, null, 8100, Runtime: runtime,
            MaxModelLen: context, MaxNumSeqs: parallel, GpuMemoryUtilization: fraction);

    private static FleetNodeInput Input(InferenceNode node, HardwareInventory? hardware,
        IReadOnlyList<ManagedModelState> installed, AgentResources? resources,
        IReadOnlyList<(ModelDefinition Model, ModelDeployment Deployment)> published,
        Dictionary<Guid, FleetTraffic>? traffic = null, bool online = true) =>
        new(node, "0.3.0", online, null, hardware, installed, resources,
            published.Select(item => item.Deployment).ToArray(), published.ToDictionary(item => item.Model.Id, item => item.Model),
            traffic ?? []);

    [Fact]
    public void Unified_memory_is_split_between_models_other_processes_system_reserve_and_free()
    {
        var node = Spark();
        var chat = Published(node, "chat", "chat-1");
        var resources = new AgentResources(
            [new("llmproxy-chat-1", "chat-1", "org/chat", "llama.cpp", 2, ProcessMemoryGiB: 3, GpuMemoryGiB: 27),
             new("comfyui", null, null, null, 6, ProcessMemoryGiB: 5, GpuMemoryGiB: 20)],
            [new(1, "llama-server", 27, "llmproxy-chat-1"), new(2, "python3", 20, "comfyui"), new(3, "ollama", 10, null, "ollama.service")],
            [new(3, "ollama", "ollama.service", 1)], HostProcessMemoryGiB: 4);

        var result = FleetOverviewBuilder.Build(Input(node, Hardware(), [State("chat-1", context: 131072)], resources, [chat],
            new() { [chat.Deployment.Id] = new(12, DateTimeOffset.UtcNow) }));

        var pool = Assert.Single(result.Pools);
        Assert.Equal("unified", pool.Kind);
        double Segment(string kind) => pool.Segments.Where(segment => segment.Kind == kind).Sum(segment => segment.GiB);
        Assert.Equal(30, Segment("model"));
        Assert.Equal(39, Segment("other"));       // host RAM 4 + unmanaged container RAM 5 + GPU outside managed models 30
        Assert.Equal(17, Segment("system"));      // 120 - 34 free - 30 - 39
        Assert.Equal(12, Segment("reserve"));
        Assert.Equal(22, Segment("free"));
        Assert.Equal(120, pool.Segments.Sum(segment => segment.GiB), 1);
        Assert.Equal(22, result.HeadroomGiB);
        Assert.True(result.MemoryAttributed);
        Assert.Equal(30, Assert.Single(result.Models).MemoryGiB);
        Assert.Equal(["comfyui", "ollama", "comfyui", "ollama"], result.Others.Select(item => item.Name));
        Assert.Equal(["gpu", "gpu", "container", "process"], result.Others.Select(item => item.Source));
        Assert.Contains(result.Advice, item => item is { Code: "other_memory", GiB: 39 });
        Assert.Contains(result.Advice, item => item is { Code: "context", Model: "chat" });
        // 17 of 120 GiB is below the share at which the unmeasured rest is worth a warning.
        Assert.DoesNotContain(result.Advice, item => item.Code == "unexplained");
        Assert.DoesNotContain(result.Advice, item => item.Code is "idle" or "not_routed" or "agent_update");
    }

    [Fact]
    public void An_older_agent_still_shows_who_holds_gpu_memory_without_guessing_the_owner()
    {
        var node = Spark();
        var chat = Published(node, "chat", "chat-1");
        var resources = new AgentResources(
            [new("llmproxy-chat-1", "chat-1", "org/chat", "vllm", 2)],
            [new(1, "python3", 60)]);

        var result = FleetOverviewBuilder.Build(Input(node, Hardware(), [State("chat-1", "vllm")], resources, [chat]));

        Assert.False(result.MemoryAttributed);
        Assert.Null(Assert.Single(result.Models).MemoryGiB);
        Assert.Equal(["system", "reserve", "free"], Assert.Single(result.Pools).Segments.Select(segment => segment.Kind));
        Assert.Contains(result.Others, item => item is { Name: "python3", GiB: 60, Source: "gpu" });
        Assert.Contains(result.Advice, item => item.Code == "agent_update");
        Assert.DoesNotContain(result.Advice, item => item.Code is "other_memory" or "unexplained");
    }

    [Fact]
    public void Advice_points_at_models_that_hold_memory_without_serving()
    {
        var node = Spark();
        var idle = Published(node, "idle-model", "idle-1");
        var off = Published(node, "off-model", "off-1", routed: false);
        var stopped = Published(node, "stopped-model", "stopped-1", routed: false);
        var reserving = Published(node, "vllm-model", "vllm-1");
        var installed = new[]
        {
            State("idle-1"), State("off-1"), State("stopped-1", status: "stopped"),
            State("vllm-1", "vllm", fraction: 0.6), State("orphan-1", "qwen-tts", context: null, parallel: null)
        };
        var resources = new AgentResources(installed.Where(state => state.Status == "running")
            .Select(state => new AgentContainer("llmproxy-" + state.InstallationId, state.InstallationId, null, state.Runtime, 1, 5, 0))
            .ToArray(), [], [], 0);

        var result = FleetOverviewBuilder.Build(Input(node, Hardware(available: 15), installed, resources,
            [idle, off, stopped, reserving],
            new() { [reserving.Deployment.Id] = new(3, DateTimeOffset.UtcNow) }));

        Assert.Contains(result.Advice, item => item is { Code: "idle", Model: "idle-model", GiB: 5 });
        Assert.Contains(result.Advice, item => item is { Code: "not_routed", Model: "off-model" });
        Assert.Contains(result.Advice, item => item.Code == "reservation" && item.Values!["percent"] == "60");
        Assert.Contains(result.Advice, item => item is { Code: "not_registered", Surface: "SpeechSynthesis" });
        Assert.Contains(result.Advice, item => item.Code == "low_headroom");
        Assert.DoesNotContain(result.Advice, item => item.Model == "stopped-model");
        var stoppedModel = result.Models.Single(model => model.Name == "stopped-model");
        Assert.False(stoppedModel.Active);
        Assert.Null(stoppedModel.MemoryGiB);
        // Running models come first, so the page never buries what holds memory under what does not.
        Assert.Equal("stopped-model", result.Models[^1].Name);
    }

    [Fact]
    public void Dedicated_gpus_have_their_own_pool_and_external_runtimes_are_listed_without_memory()
    {
        var node = Spark();
        var chat = Published(node, "chat", "chat-1");
        var external = new ModelDefinition("external", "org/external");
        var runtime = new ModelDeployment(node.Id, external.Id);
        runtime.Enable();
        var resources = new AgentResources(
            [new("llmproxy-chat-1", "chat-1", null, "vllm", 4, 6, 24)], [], [], 2);

        var result = FleetOverviewBuilder.Build(Input(node, Hardware(memoryType: "dedicated"), [State("chat-1", "vllm")],
            resources, [chat, (external, runtime)]));

        Assert.Equal(["system", "gpu"], result.Pools.Select(pool => pool.Kind));
        Assert.Equal(6, result.Pools[0].Segments.Single(segment => segment.Kind == "model").GiB);
        Assert.Equal(24, result.Pools[1].Segments.Single(segment => segment.Kind == "model").GiB);
        var listed = result.Models.Single(model => model.Name == "external");
        Assert.Equal("external", listed.Status);
        Assert.True(listed.Active);
        Assert.Null(listed.MemoryGiB);
        Assert.DoesNotContain(result.Advice, item => item.Model == "external");
    }

    [Fact]
    public void A_silent_server_is_reported_and_keeps_its_models()
    {
        var node = Spark();
        var chat = Published(node, "chat", "chat-1");

        var result = FleetOverviewBuilder.Build(Input(node, null, [], null, [chat], online: false));

        Assert.False(result.AgentOnline);
        Assert.Empty(result.Pools);
        Assert.Equal("unknown", Assert.Single(result.Models).Status);
        Assert.Equal("agent_offline", Assert.Single(result.Advice).Code);
    }

    [Fact]
    public void Sizes_keep_the_names_the_Admin_reads()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new FleetPool("unified", 120, 34, [new("free", null, 34)]),
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        Assert.Contains("\"totalGiB\":120", json, StringComparison.Ordinal);
        Assert.Contains("\"gib\":34", json, StringComparison.Ordinal);
    }

    [Fact]
    public void The_traffic_query_is_one_PostgreSQL_statement()
    {
        using var db = new GatewayDbContext(new DbContextOptionsBuilder<GatewayDbContext>()
            .UseNpgsql("Host=localhost;Database=probe;Username=x;Password=x").Options);

        var sql = FleetOverviewEndpoints.TrafficQuery(db, DateTimeOffset.UtcNow.AddDays(-90), DateTimeOffset.UtcNow.AddDays(-7))
            .ToQueryString();

        Assert.Contains("GROUP BY", sql, StringComparison.Ordinal);
        Assert.Contains("max(", sql, StringComparison.Ordinal);
    }
}
