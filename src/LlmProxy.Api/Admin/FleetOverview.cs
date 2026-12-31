using System.Globalization;
using System.Text.Json.Serialization;
using LlmProxy.Application.Abstractions;
using LlmProxy.Domain.Deployments;
using LlmProxy.Domain.Models;
using LlmProxy.Domain.Nodes;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using static LlmProxy.Api.Admin.NodeModelManagementEndpoints;

namespace LlmProxy.Api.Admin;

/// <summary>Kinds: <c>model</c>, <c>other</c>, <c>system</c> (nobody measured owns it), <c>reserve</c>, <c>free</c>.</summary>
public sealed record FleetSegment(string Kind, string? Label, [property: JsonPropertyName("gib")] double GiB);
/// <summary><c>unified</c> (CPU and GPU share it), <c>system</c> or <c>gpu</c>.</summary>
public sealed record FleetPool(string Kind, double TotalGiB, double FreeGiB, IReadOnlyList<FleetSegment> Segments);
public sealed record FleetModel(Guid? DeploymentId, string? InstallationId, string Name, string? ProviderModelName,
    string Surface, string? Runtime, string Status, bool Active, bool Routed, double? MemoryGiB,
    int? ContextTokens, int? Parallel, double? GpuMemoryFraction,
    long RequestsLast7Days, DateTimeOffset? LastRequestAtUtc,
    double? RunningRequests, double? WaitingRequests, double? CacheUsageRatio);
/// <summary><c>Source</c>: <c>gpu</c> (GPU allocation), <c>process</c> (host RAM) or <c>container</c> (not started by LlmProxy).</summary>
public sealed record FleetProcess(string Name, string? Unit, [property: JsonPropertyName("gib")] double GiB, string Source);
public sealed record FleetAdvice(string Code, string Severity, string? Model = null, string? Surface = null,
    [property: JsonPropertyName("gib")] double? GiB = null, IReadOnlyDictionary<string, string>? Values = null);
public sealed record FleetNode(Guid Id, string Name, string Status, bool Enabled, bool Managed, bool AgentOnline,
    string? AgentVersion, string? Error, bool MemoryAttributed, string? Accelerator,
    double? DiskFreeGiB, double? DiskTotalGiB, double? HeadroomGiB,
    IReadOnlyList<FleetPool> Pools, IReadOnlyList<FleetModel> Models, IReadOnlyList<FleetProcess> Others,
    IReadOnlyList<FleetAdvice> Advice);
public sealed record FleetOverview(DateTimeOffset ObservedAtUtc, IReadOnlyList<FleetNode> Nodes);

// What the Agent answers on /v1/system/resources. Everything added after the first release is nullable.
public sealed record AgentContainer(string Name, string? InstallationId, string? ModelName, string? Runtime,
    double? DockerMemoryGiB, double? ProcessMemoryGiB = null, double? GpuMemoryGiB = null);
public sealed record AgentGpuProcess(int Pid, string ProcessName, double? ReportedGpuMemoryGiB,
    string? ContainerName = null, string? Unit = null);
public sealed record AgentHostProcess(int Pid, string Name, string? Unit, double MemoryGiB);
public sealed record AgentResources(IReadOnlyList<AgentContainer>? Containers, IReadOnlyList<AgentGpuProcess>? GpuProcesses,
    IReadOnlyList<AgentHostProcess>? HostProcesses = null, double? HostProcessMemoryGiB = null);

public sealed record FleetTraffic(long RequestsLast7Days, DateTimeOffset? LastRequestAtUtc);
public sealed record DeploymentTraffic(Guid DeploymentId, long RequestsLast7Days, DateTimeOffset LastRequestAtUtc);

public sealed record FleetNodeInput(
    InferenceNode Node, string? AgentVersion, bool AgentOnline, string? Error,
    HardwareInventory? Hardware, IReadOnlyList<ManagedModelState> Installed, AgentResources? Resources,
    IReadOnlyList<ModelDeployment> Deployments, IReadOnlyDictionary<Guid, ModelDefinition> Models,
    IReadOnlyDictionary<Guid, FleetTraffic> Traffic,
    Func<Guid, DeploymentRuntimeMetricsSnapshot?>? Runtime = null);

/// <summary>Turns what one server reports into "what runs here, what holds its memory and what could be done about it".</summary>
public static class FleetOverviewBuilder
{
    private const double NoticeableGiB = 4;
    private const int LongContextTokens = 65_536;
    private const int ManyParallel = 8;

    public static FleetNode Build(FleetNodeInput input)
    {
        var hardware = input.Hardware;
        var containers = input.Resources?.Containers ?? [];
        var gpuProcesses = input.Resources?.GpuProcesses ?? [];
        // Only an Agent that matches processes to containers can say which model holds what.
        var attributed = input.Resources?.HostProcessMemoryGiB is not null;
        var unified = hardware?.Gpus is { Count: > 0 } gpus && gpus.All(gpu => gpu.MemoryType == "unified");

        var models = Models(input, containers, attributed, unified);
        var managed = input.Installed.Select(model => "llmproxy-" + model.InstallationId).ToHashSet(StringComparer.Ordinal);
        var others = Others(containers, gpuProcesses, input.Resources?.HostProcesses ?? [], managed, attributed);
        var pools = hardware is null ? [] : Pools(hardware, models, containers, gpuProcesses, input.Resources, managed, attributed, unified);
        double? headroom = hardware is null ? null
            : Math.Max(0, hardware.SystemMemoryAvailableGiB - HostReserveGiB(hardware.SystemMemoryTotalGiB));

        return new FleetNode(input.Node.Id, input.Node.Name, input.Node.Status.ToString(), input.Node.Enabled,
            !string.IsNullOrWhiteSpace(input.Node.ManagementBaseAddress), input.AgentOnline, input.AgentVersion, input.Error,
            attributed, hardware?.Gpus is { Count: > 0 } found ? string.Join(", ", found.Select(gpu => gpu.Name)) : null,
            hardware?.DiskAvailableGiB, hardware?.DiskTotalGiB, Round(headroom), pools, models, others,
            Advice(input, models, pools, headroom, attributed));
    }

    private static IReadOnlyList<FleetModel> Models(FleetNodeInput input, IReadOnlyList<AgentContainer> containers,
        bool attributed, bool unified)
    {
        var result = new List<FleetModel>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deployment in input.Deployments)
        {
            input.Models.TryGetValue(deployment.ModelId, out var logical);
            var state = input.Installed.FirstOrDefault(item =>
                string.Equals(item.InstallationId, deployment.ManagedInstallationId, StringComparison.Ordinal));
            if (state is not null) listed.Add(state.InstallationId);
            // A deployment the Agent does not own is a runtime somebody else runs: only its routing is known.
            var status = state?.Status ?? (deployment.ManagedInstallationId is null ? "external" : "unknown");
            result.Add(Model(input, deployment.Id, state, containers, attributed, unified,
                logical?.PublicName ?? state?.ProviderModelName ?? deployment.ManagedInstallationId ?? "?",
                logical?.ProviderModelName ?? state?.ProviderModelName,
                (logical?.Surface ?? ModelSurface.OpenAi).ToString(), status, deployment.Enabled));
        }
        foreach (var state in input.Installed.Where(state => !listed.Contains(state.InstallationId)))
            result.Add(Model(input, null, state, containers, attributed, unified,
                state.ProviderModelName ?? state.InstallationId, state.ProviderModelName,
                SurfaceOfRuntime(state.Runtime), state.Status, false));
        return result.OrderByDescending(model => model.Active).ThenByDescending(model => model.MemoryGiB ?? 0)
            .ThenBy(model => model.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static FleetModel Model(FleetNodeInput input, Guid? deploymentId, ManagedModelState? state,
        IReadOnlyList<AgentContainer> containers, bool attributed, bool unified, string name, string? providerName,
        string surface, string status, bool routed)
    {
        var container = state is null ? null
            : containers.FirstOrDefault(item => item.Name == "llmproxy-" + state.InstallationId);
        double? memory = attributed && container is not null
            ? Round((container.ProcessMemoryGiB ?? 0) + (container.GpuMemoryGiB ?? 0)) : null;
        var active = container is not null || status is "running" or "starting" || (status == "external" && routed);
        var traffic = deploymentId is { } id && input.Traffic.TryGetValue(id, out var seen) ? seen : new FleetTraffic(0, null);
        var live = deploymentId is { } key ? input.Runtime?.Invoke(key) : null;
        if (live is { Available: false }) live = null;
        return new FleetModel(deploymentId, state?.InstallationId, name, providerName, surface, state?.Runtime, status,
            active, routed, memory, state?.MaxModelLen, state?.MaxNumSeqs, state?.GpuMemoryUtilization,
            traffic.RequestsLast7Days, traffic.LastRequestAtUtc,
            live?.RunningRequests, live?.WaitingRequests, live?.CacheUsageRatio);
    }

    private static string SurfaceOfRuntime(string runtime) => (runtime switch
    {
        "qwen-tts" or "kokoro" => ModelSurface.SpeechSynthesis,
        "diffusers" => ModelSurface.ImageGeneration,
        "faster-whisper" => ModelSurface.AudioTranscription,
        "acestep" => ModelSurface.MusicGeneration,
        "laya" => ModelSurface.SystemOne,
        _ => ModelSurface.OpenAi
    }).ToString();

    /// <summary>Everything holding memory that no managed model accounts for, largest first.</summary>
    private static IReadOnlyList<FleetProcess> Others(IReadOnlyList<AgentContainer> containers,
        IReadOnlyList<AgentGpuProcess> gpuProcesses, IReadOnlyList<AgentHostProcess> hostProcesses,
        IReadOnlySet<string> managed, bool attributed)
    {
        var result = new List<FleetProcess>();
        result.AddRange(gpuProcesses
            .Where(process => process.ReportedGpuMemoryGiB is > 0 &&
                              (process.ContainerName is null || !managed.Contains(process.ContainerName)))
            .Select(process => new FleetProcess(process.ContainerName ?? process.ProcessName, process.Unit,
                Round(process.ReportedGpuMemoryGiB!.Value), "gpu")));
        result.AddRange(containers.Where(container => !managed.Contains(container.Name))
            .Select(container => new FleetProcess(container.Name, null,
                Round(attributed ? container.ProcessMemoryGiB ?? 0 : container.DockerMemoryGiB ?? 0), "container")));
        result.AddRange(hostProcesses.Select(process =>
            new FleetProcess(process.Name, process.Unit, Round(process.MemoryGiB), "process")));
        return result.Where(item => item.GiB >= 0.1).OrderByDescending(item => item.GiB).Take(20).ToArray();
    }

    private static IReadOnlyList<FleetPool> Pools(HardwareInventory hardware, IReadOnlyList<FleetModel> models,
        IReadOnlyList<AgentContainer> containers, IReadOnlyList<AgentGpuProcess> gpuProcesses, AgentResources? resources,
        IReadOnlySet<string> managed, bool attributed, bool unified)
    {
        double Ram(string? installation) => containers
            .FirstOrDefault(item => item.Name == "llmproxy-" + installation)?.ProcessMemoryGiB ?? 0;
        double Gpu(string? installation) => containers
            .FirstOrDefault(item => item.Name == "llmproxy-" + installation)?.GpuMemoryGiB ?? 0;
        var outsideRam = attributed
            ? (resources!.HostProcessMemoryGiB ?? 0) +
              containers.Where(item => !managed.Contains(item.Name)).Sum(item => item.ProcessMemoryGiB ?? 0)
            : 0;
        var outsideGpu = attributed
            ? gpuProcesses.Where(item => item.ContainerName is null || !managed.Contains(item.ContainerName))
                .Sum(item => item.ReportedGpuMemoryGiB ?? 0)
            : 0;
        var installed = models.Where(model => model.InstallationId is not null)
            .DistinctBy(model => model.InstallationId).ToArray();

        var total = hardware.SystemMemoryTotalGiB;
        var free = Math.Clamp(hardware.SystemMemoryAvailableGiB, 0, total);
        var reserve = Math.Min(free, HostReserveGiB(total));
        var ram = Pool(unified ? "unified" : "system", total, free,
            attributed ? installed.Select(model => new FleetSegment("model", model.Name,
                unified ? Ram(model.InstallationId) + Gpu(model.InstallationId) : Ram(model.InstallationId))) : [],
            outsideRam + (unified ? outsideGpu : 0), reserve);
        if (unified || hardware.Gpus is not { Count: > 0 } gpus || gpus.Sum(gpu => gpu.MemoryTotalGiB) <= 0)
            return [ram];
        var gpuTotal = gpus.Sum(gpu => gpu.MemoryTotalGiB);
        return [ram, Pool("gpu", gpuTotal, Math.Clamp(gpus.Sum(gpu => gpu.MemoryFreeGiB), 0, gpuTotal),
            attributed ? installed.Select(model => new FleetSegment("model", model.Name, Gpu(model.InstallationId))) : [],
            outsideGpu, 0)];
    }

    private static FleetPool Pool(string kind, double total, double free, IEnumerable<FleetSegment> modelSegments,
        double other, double reserve)
    {
        var segments = modelSegments.Where(segment => segment.GiB >= 0.05)
            .OrderByDescending(segment => segment.GiB).Select(segment => segment with { GiB = Round(segment.GiB) }).ToList();
        var known = segments.Sum(segment => segment.GiB) + other;
        if (other >= 0.05) segments.Add(new("other", null, Round(other)));
        // Measurements of different tools overlap a little, so the rest is never negative.
        var rest = Math.Max(0, total - free - known);
        if (rest >= 0.05) segments.Add(new("system", null, Round(rest)));
        if (reserve >= 0.05) segments.Add(new("reserve", null, Round(reserve)));
        if (free - reserve >= 0.05) segments.Add(new("free", null, Round(free - reserve)));
        return new FleetPool(kind, Round(total), Round(free), segments);
    }

    private static IReadOnlyList<FleetAdvice> Advice(FleetNodeInput input, IReadOnlyList<FleetModel> models,
        IReadOnlyList<FleetPool> pools, double? headroom, bool attributed)
    {
        var advice = new List<FleetAdvice>();
        var managedNode = !string.IsNullOrWhiteSpace(input.Node.ManagementBaseAddress);
        if (managedNode && !input.AgentOnline) advice.Add(new("agent_offline", "warning"));
        else if (managedNode && !attributed) advice.Add(new("agent_update", "warning"));

        foreach (var model in models.Where(model => model.Active && model.InstallationId is not null))
        {
            FleetAdvice About(string code, string severity, IReadOnlyDictionary<string, string>? values = null) =>
                new(code, severity, model.Name, model.Surface, model.MemoryGiB, values);

            if (model.DeploymentId is null) advice.Add(About("not_registered", "warning"));
            else if (!model.Routed) advice.Add(About("not_routed", "warning"));
            else if (model.RequestsLast7Days == 0) advice.Add(About("idle", "info"));

            if (model.Runtime is "vllm" or "sglang")
                advice.Add(About("reservation", "info", model.GpuMemoryFraction is double fraction
                    ? new Dictionary<string, string> { ["percent"] = Math.Round(fraction * 100).ToString(CultureInfo.InvariantCulture) }
                    : null));
            if (model.Runtime is "vllm" or "sglang" or "llama.cpp" && model.Surface == nameof(ModelSurface.OpenAi) &&
                (model.ContextTokens >= LongContextTokens || model.Parallel >= ManyParallel))
                advice.Add(About("context", "info", new Dictionary<string, string>
                {
                    ["context"] = model.ContextTokens?.ToString(CultureInfo.InvariantCulture) ?? "-",
                    ["parallel"] = model.Parallel?.ToString(CultureInfo.InvariantCulture) ?? "-"
                }));
        }

        var main = pools.FirstOrDefault();
        if (attributed && main is not null)
        {
            var other = main.Segments.Where(segment => segment.Kind == "other").Sum(segment => segment.GiB);
            if (other >= NoticeableGiB) advice.Add(new("other_memory", "warning", GiB: other));
            var rest = main.Segments.Where(segment => segment.Kind == "system").Sum(segment => segment.GiB);
            if (rest >= Math.Max(16, main.TotalGiB * 0.15)) advice.Add(new("unexplained", "info", GiB: rest));
        }
        if (headroom is < 8) advice.Add(new("low_headroom", "warning", GiB: Round(headroom)));
        return advice.OrderByDescending(item => item.Severity == "warning").ToArray();
    }

    private static double Round(double value) => Math.Round(value, 1);
    private static double? Round(double? value) => value is null ? null : Round(value.Value);
}

public static class FleetOverviewEndpoints
{
    private static readonly TimeSpan AgentBudget = TimeSpan.FromSeconds(25);

    internal static IQueryable<DeploymentTraffic> TrafficQuery(GatewayDbContext db, DateTimeOffset since, DateTimeOffset week) =>
        db.RequestMetrics.AsNoTracking()
            .Where(metric => metric.DeploymentId != null && metric.StartedAtUtc >= since)
            .GroupBy(metric => metric.DeploymentId!.Value)
            .Select(group => new DeploymentTraffic(group.Key,
                group.LongCount(metric => metric.StartedAtUtc >= week),
                group.Max(metric => metric.StartedAtUtc)));

    public static IEndpointRouteBuilder MapFleetOverviewEndpoints(this IEndpointRouteBuilder endpoints, bool entraEnabled)
    {
        var group = endpoints.MapGroup("/api/admin/fleet");
        if (entraEnabled) group.RequireAuthorization("AdminRead");

        group.MapGet("/overview", async (GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, IDeploymentRuntimeMetricsTracker runtime, CancellationToken token) =>
        {
            var now = DateTimeOffset.UtcNow;
            var week = now.AddDays(-7);
            var since = now.AddDays(-90);
            var nodes = await db.Nodes.AsNoTracking().OrderBy(node => node.Name).ToListAsync(token);
            var deployments = await db.Deployments.AsNoTracking().ToListAsync(token);
            var models = await db.Models.AsNoTracking().ToDictionaryAsync(model => model.Id, token);
            var enrollments = await db.NodeEnrollments.AsNoTracking()
                .Select(x => new { x.NodeId, x.AgentVersion }).ToListAsync(token);
            var traffic = (await TrafficQuery(db, since, week).ToListAsync(token))
                .ToDictionary(item => item.DeploymentId, item => new FleetTraffic(item.RequestsLast7Days, item.LastRequestAtUtc));
            var cached = new Dictionary<Guid, HardwareInventory?>();
            foreach (var node in nodes) cached[node.Id] = await ReadCachedInventoryAsync(db, node.Id, token);

            // Servers are asked in parallel: one that does not answer must not delay or hide the others.
            var result = await Task.WhenAll(nodes.Select(async node =>
            {
                var version = enrollments.FirstOrDefault(x => x.NodeId == node.Id)?.AgentVersion;
                HardwareInventory? hardware = null;
                IReadOnlyList<ManagedModelState> installed = [];
                AgentResources? resources = null;
                string? error = null;
                var online = false;
                if (!string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(AgentBudget);
                    try
                    {
                        var client = factory.CreateClient("node-management");
                        hardware = await SendAgentAsync<HardwareInventory>(client, node, protector, HttpMethod.Get, "/v1/system", null, deadline.Token);
                        installed = (await SendAgentAsync<ManagedModelsResponse>(client, node, protector, HttpMethod.Get, "/v1/models", null, deadline.Token)).Models ?? [];
                        online = true;
                        resources = await SendAgentAsync<AgentResources>(client, node, protector, HttpMethod.Get, "/v1/system/resources", null, deadline.Token);
                    }
                    catch (Exception exception) when (!token.IsCancellationRequested)
                    {
                        error = exception is OperationCanceledException ? "The Agent did not answer in time." : exception.Message;
                    }
                }
                return FleetOverviewBuilder.Build(new FleetNodeInput(node, version, online, error,
                    hardware ?? cached[node.Id], installed, resources,
                    deployments.Where(item => item.NodeId == node.Id).ToArray(), models, traffic, runtime.GetSnapshot));
            }));
            return Results.Ok(new FleetOverview(now, result));
        });
        return endpoints;
    }
}
