using LlmProxy.Api.Security;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using LlmProxy.Api.AgentConnectivity;
using LlmProxy.Application.Abstractions;
using LlmProxy.Domain.Audit;
using LlmProxy.Domain.Deployments;
using LlmProxy.Domain.Models;
using LlmProxy.Domain.Nodes;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Admin;

public static class NodeModelManagementEndpoints
{
    public static IEndpointRouteBuilder MapNodeModelManagementEndpoints(this IEndpointRouteBuilder endpoints, bool entraEnabled)
    {
        var group = endpoints.MapGroup("/api/admin/model-management");
        if (entraEnabled) group.RequireAuthorization("AdminRead");

        group.MapGet("/catalog", () => Results.Ok(DeployableModelCatalog.All));
        group.MapGet("/hugging-face", async (
            string? search, string? sort, int? limit,
            HuggingFaceDiscoveryService hub, CancellationToken token) =>
        {
            try {
                var models = await hub.DiscoverAsync(search ?? "", sort ?? "trending",
                    limit ?? 20, token);
                return Results.Ok(new {
                    source = "Hugging Face Hub public models",
                    discoveredAtUtc = DateTimeOffset.UtcNow,
                    verifiedForLocalRuntime = false,
                    models
                });
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            { return Results.Problem("Hugging Face is unavailable; curated catalog remains accessible.",
                statusCode: StatusCodes.Status503ServiceUnavailable); }
        });

        group.MapGet("/hugging-face/popular", async (
            string? kind, HuggingFacePopularService popular, CancellationToken token) =>
        {
            if (!Enum.TryParse<LlmProxy.Domain.Models.ModelSurface>(kind, out var surface) || !Enum.IsDefined(surface))
                return Results.BadRequest(new { error = "invalid_model_kind" });
            try { return Results.Ok(await popular.PopularAsync(surface, token)); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            { return Results.Problem("Hugging Face is unavailable; curated catalog remains accessible.",
                statusCode: StatusCodes.Status503ServiceUnavailable); }
        });

        group.MapGet("/hugging-face/inspect", async (
            string repository, HuggingFaceRepositoryInspector inspector, CancellationToken token) =>
        {
            repository = HuggingFaceRepositoryReference.Parse(repository)?.Repository ?? repository;
            try
            {
                var buildsTask = inspector.QuantizedBuildsAsync(repository, token);
                var inspection = await inspector.InspectAsync(repository, token);
                IReadOnlyList<HuggingFaceRepositoryInspector.QuantizedDerivative> builds = [];
                try { builds = await buildsTask; }
                catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
                { /* The quantized-build list is a convenience; the inspection stands without it. */ }
                return Results.Ok(new { inspection, quantizedBuilds = builds });
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "invalid_hugging_face_repository" });
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            {
                return Results.Problem("Could not read this repository from Hugging Face; you can still enter its settings manually.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        group.MapGet("/hugging-face/gguf-variants", async (
            string repository, HuggingFaceDiscoveryService hub, CancellationToken token) =>
        {
            try
            {
                var variants = await hub.GgufVariantsAsync(repository, token);
                return Results.Ok(new { repository, variants });
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "invalid_hugging_face_repository" });
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            {
                return Results.Problem("Could not retrieve GGUF filenames from Hugging Face; enter a valid :quant manually or retry.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        group.MapGet("/nodes/{id:guid}/upstream-updates", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HuggingFaceDiscoveryService hub,
            CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                var remote = await SendAgentAsync<ManagedModelsResponse>(
                    factory.CreateClient("node-management"), node, protector,
                    HttpMethod.Get, "/v1/models", null, token);
                var entries = (remote.Models ?? []).Where(m =>
                    m.ProviderModelName is not null &&
                    HuggingFaceDiscoveryService.ValidRepository(m.ProviderModelName))
                    .Take(20).ToArray();
                var result = new List<object>();
                foreach (var model in entries)
                {
                    var comparison = await hub.CompareAsync(model.ProviderModelName!,
                        model.SourceRevision, token);
                    result.Add(new {
                        model.InstallationId,
                        model.ProviderModelName,
                        model.SourceRevision,
                        update = comparison
                    });
                }
                return Results.Ok(result);
            }
            catch (AgentException error) { return Results.Problem(error.Message, statusCode: 502); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            { return Results.Problem("Upstream model revisions could not be checked. No changes were applied.",
                statusCode: StatusCodes.Status503ServiceUnavailable); }
        });

        // Model facts and runtime API support must be presented separately.
        // No network fetch or unverified capability inference for custom IDs.
        group.MapGet("/capabilities", async (string providerModelName, string runtime, int? maxModelLen, int? maxOutputTokens,
            HuggingFaceRepositoryInspector inspector, CancellationToken token) =>
        {
            if (string.IsNullOrWhiteSpace(providerModelName) || providerModelName.Length > 400 ||
                runtime is not ("vllm" or "sglang" or "llama.cpp" or "airllm" or "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep") ||
                maxModelLen is < 256 or > 10_000_000 || maxOutputTokens is < 1 or > 4096)
                return Results.BadRequest(new { error = "invalid_capability_lookup" });
            var reference = HuggingFaceRepositoryReference.Parse(providerModelName);
            var profile = ModelCapabilitiesCatalog.Resolve(reference?.ProviderModelName ?? providerModelName, runtime, maxModelLen, maxOutputTokens);
            var hints = await ReadHintsAsync(inspector, reference, profile.Source, token);
            return Results.Ok(ModelCapabilitiesCatalog.WithHubHints(profile, hints));
        });

        // One call that returns every property a model is published with, suggested from the curated catalog and the
        // repository's own metadata, so the install form can be filled in and the operator only reviews it.
        group.MapGet("/suggested-properties", async (string providerModelName, string runtime, int? maxModelLen, int? maxNumSeqs,
            int? maxOutputTokens, HuggingFaceRepositoryInspector inspector, CancellationToken token) =>
        {
            var reference = HuggingFaceRepositoryReference.Parse(providerModelName);
            if (reference is null || runtime is not ("vllm" or "sglang" or "llama.cpp" or "airllm") ||
                maxModelLen is < 256 or > 10_000_000 || maxNumSeqs is < 1 or > 128 || maxOutputTokens is < 1 or > 4096)
                return Results.BadRequest(new { error = "invalid_property_lookup" });
            var profile = ModelCapabilitiesCatalog.Resolve(reference.ProviderModelName, runtime, maxModelLen, maxOutputTokens);
            var hints = await ReadHintsAsync(inspector, reference, profile.Source, token);
            var suggestion = ModelPropertyResolver.Suggest(reference.ProviderModelName, runtime, hints, maxModelLen, maxNumSeqs, maxOutputTokens);
            return Results.Ok(new { repository = reference.Repository, quantization = reference.Quantization, suggestion.Properties, suggestion.Source, suggestion.Evidence, hubContextTokens = hints?.ContextWindow });
        });

        group.MapGet("/nodes/{id:guid}/overview", async (
            Guid id,
            GatewayDbContext dbContext,
            IHttpClientFactory httpClientFactory,
            UpstreamCredentialProtector protector,
            IDeploymentRuntimeMetricsTracker runtimeMetrics,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (node is null) return Results.NotFound();

            var deployments = await dbContext.Deployments.AsNoTracking()
                .Where(item => item.NodeId == id && item.ManagedInstallationId != null)
                .ToListAsync(cancellationToken);
            var models = await dbContext.Models.AsNoTracking().ToDictionaryAsync(item => item.Id, cancellationToken);

            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
            {
                var cached = await ReadCachedInventoryAsync(dbContext, id, cancellationToken);
                return Results.Ok(BuildOverview(node, cached, [], deployments, models,
                    "Management agent is not configured.", runtimeMetrics, live: false));
            }

            try
            {
                var client = httpClientFactory.CreateClient("node-management");
                var hardware = await SendAgentAsync<HardwareInventory>(
                    client, node, protector, HttpMethod.Get, "/v1/system", null, cancellationToken);
                var installed = await SendAgentAsync<ManagedModelsResponse>(
                    client, node, protector, HttpMethod.Get, "/v1/models", null, cancellationToken);

                return Results.Ok(BuildOverview(node, hardware, installed.Models ?? [], deployments, models, null, runtimeMetrics));
            }
            catch (AgentException exception)
            {
                var cached = await ReadCachedInventoryAsync(dbContext, id, cancellationToken);
                return Results.Ok(BuildOverview(node, cached, [], deployments, models, exception.Message, runtimeMetrics, live: false));
            }
        });

        group.MapGet("/nodes/{id:guid}/resources", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                var data = await SendAgentAsync<JsonElement>(
                    factory.CreateClient("node-management"), node, protector,
                    HttpMethod.Get, "/v1/system/resources", null, token);
                return Results.Ok(data);
            }
            catch (AgentException error)
            {
                return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        var prepare = group.MapPost("/nodes/{id:guid}/prepare", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HttpContext context, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            if (await db.Deployments.AnyAsync(d => d.NodeId == id && d.Enabled, token))
                return Results.Conflict(new { error = "stop_active_models_before_host_repair",
                    message = "Stop or disable active models from Admin before changing Docker host prerequisites." });
            try
            {
                var result = await SendAgentAsync<HostPrepareResult>(
                    factory.CreateClient("node-management"), node, protector,
                    HttpMethod.Post, "/v1/system/prepare", new { requested = true }, token);
                AddAudit(db, context, "node.host.prepare", "node", id.ToString(),
                    new { result.Success, result.Code });
                await db.SaveChangesAsync(token);
                return Results.Ok(result);
            }
            catch (AgentException e)
            { return Results.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway); }
        });

        // Host preparation can install packages for minutes: run it in the background and report through /api/admin/operations.
        var prepareJob = group.MapPost("/nodes/{id:guid}/prepare-jobs", async (
            Guid id, GatewayDbContext db, AdminOperationService operations, HttpContext context) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, context.RequestAborted);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            if (await db.Deployments.AnyAsync(d => d.NodeId == id && d.Enabled, context.RequestAborted))
                return Results.Conflict(new { error = "stop_active_models_before_host_repair",
                    message = "Stop or disable active models from Admin before changing Docker host prerequisites." });
            var caller = ManagedModelOperations.Caller.From(context);
            var operation = operations.Start("node.prepare", "Prepare host · " + node.Name, id, null, async (services, token) =>
            {
                var scopedDb = services.GetRequiredService<GatewayDbContext>();
                var target = await scopedDb.Nodes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, token);
                if (target is null) return new AdminOperationOutcome(false, "The server no longer exists.");
                try
                {
                    var result = await SendAgentAsync<HostPrepareResult>(
                        services.GetRequiredService<IHttpClientFactory>().CreateClient("node-management"), target,
                        services.GetRequiredService<UpstreamCredentialProtector>(),
                        HttpMethod.Post, "/v1/system/prepare", new { requested = true }, token);
                    AddAudit(scopedDb, caller, "node.host.prepare", "node", id.ToString(), new { result.Success, result.Code });
                    await scopedDb.SaveChangesAsync(token);
                    return new AdminOperationOutcome(result.Success, result.Success ? "Host prerequisites are ready." : "Host preparation reported: " + result.Code, result);
                }
                catch (AgentException error)
                {
                    return new AdminOperationOutcome(false, error.Message);
                }
            });
            return Results.Accepted($"/api/admin/operations/{operation!.Id}", operation);
        });

        // Hugging Face access token for gated/private repositories. Write-only: the Agent stores it
        // owner-only on the inference host and never returns it; neither audit nor logs contain it.
        group.MapGet("/nodes/{id:guid}/huggingface-access", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                return Results.Ok(await SendAgentAsync<JsonElement>(factory.CreateClient("node-management"), node,
                    protector, HttpMethod.Get, "/v1/settings/huggingface", null, token));
            }
            catch (AgentException error)
            { return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway); }
        });

        var setHuggingFace = group.MapPut("/nodes/{id:guid}/huggingface-access", async (
            Guid id, HuggingFaceAccessRequest request, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HttpContext context, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            if (string.IsNullOrWhiteSpace(request.Token) || request.Token.Length > 256)
                return Results.BadRequest(new { error = "invalid_huggingface_token",
                    message = "Paste a Hugging Face access token (it normally starts with 'hf_')." });
            try
            {
                var status = await SendAgentAsync<JsonElement>(factory.CreateClient("node-management"), node, protector,
                    HttpMethod.Put, "/v1/settings/huggingface", new { token = request.Token.Trim() }, token);
                AddAudit(db, context, "node.huggingface_token.set", "node", id.ToString(), new
                {
                    node.Name,
                    account = status.TryGetProperty("account", out var account) ? account.GetString() : null,
                    verified = status.TryGetProperty("verified", out var verified) && verified.ValueKind == JsonValueKind.True
                });
                await db.SaveChangesAsync(token);
                return Results.Ok(status);
            }
            catch (AgentException error) when (AgentRejection(error.Message) is { } rejection)
            { return Results.BadRequest(new { error = "huggingface_token_rejected", message = rejection }); }
            catch (AgentException error)
            { return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway); }
        });

        var clearHuggingFace = group.MapDelete("/nodes/{id:guid}/huggingface-access", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HttpContext context, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                var status = await SendAgentAsync<JsonElement>(factory.CreateClient("node-management"), node, protector,
                    HttpMethod.Delete, "/v1/settings/huggingface", null, token);
                AddAudit(db, context, "node.huggingface_token.clear", "node", id.ToString(), new { node.Name });
                await db.SaveChangesAsync(token);
                return Results.Ok(status);
            }
            catch (AgentException error)
            { return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway); }
        });

        var configure = group.MapPut("/nodes/{id:guid}/configuration", async (
            Guid id,
            ConfigureManagementRequest request,
            GatewayDbContext dbContext,
            UpstreamCredentialProtector protector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var node = await dbContext.Nodes.FindAsync([id], cancellationToken);
            if (node is null) return Results.NotFound();
            if (ManagementKeyMiddleware.IsKeyRequest(httpContext) && node.ManagementBearerTokenCiphertext is not null &&
                !request.ClearBearerToken && string.IsNullOrWhiteSpace(request.BearerToken) &&
                !ManagementKeyMiddleware.SameAddress(node.ManagementBaseAddress, request.ManagementBaseAddress))
                return ManagementKeyMiddleware.AddressChangeRefused();

            try
            {
                node.SetManagementBaseAddress(request.ManagementBaseAddress);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = "managementBaseAddress", message = exception.Message });
            }

            if (request.ClearBearerToken)
            {
                node.SetManagementBearerTokenCiphertext(null);
            }
            else if (!string.IsNullOrWhiteSpace(request.BearerToken))
            {
                if (!protector.IsConfigured)
                {
                    return Results.Problem(
                        "Security:UpstreamCredentialEncryptionKey must be configured before storing a management-agent bearer.",
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
                node.SetManagementBearerTokenCiphertext(protector.Protect(request.BearerToken));
            }

            AddAudit(dbContext, httpContext, "node.management.configure", "node", node.Id.ToString(), new
            {
                node.Name,
                node.ManagementBaseAddress,
                hasManagementCredential = !string.IsNullOrWhiteSpace(node.ManagementBearerTokenCiphertext)
            });
            await dbContext.SaveChangesAsync(cancellationToken);

            return Results.Ok(new
            {
                node.Id,
                node.ManagementBaseAddress,
                hasManagementCredential = !string.IsNullOrWhiteSpace(node.ManagementBearerTokenCiphertext)
            });
        });

        var install = group.MapPost("/nodes/{id:guid}/models/{catalogId}/install", async (
            Guid id,
            string catalogId,
            InstallManagedModelRequest request,
            GatewayDbContext dbContext,
            IHttpClientFactory httpClientFactory,
            UpstreamCredentialProtector protector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var customError = ExplainInvalidCustomRepository(catalogId, request);
            if (customError is not null)
                return Results.BadRequest(new { error = "invalid_custom_model", message = customError });
            var descriptor = ResolveDescriptor(catalogId, request);
            if (request.StartAfterInstall && catalogId == "custom")
                return Results.BadRequest(new { error = "custom_autostart_not_supported" });
            if (descriptor?.Runtime is "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep" &&
                (request.MaxModelLen is not null || request.MaxOutputTokens is not null ||
                 request.KvCacheDtype is not null || request.CpuOffloadGiB is not null ||
                 request.ExtraArguments is { Count: > 0 } ||
                 request.MaxNumSeqs is not null and not 1 ||
                 request.TensorParallelSize is not null and not 1 ||
                 (descriptor.Runtime is "laya" or "kokoro" && request.GpuDevices is not null)))
                return Results.BadRequest(new { error = "invalid_media_runtime_settings",
                    message = "Curated media models use one worker and reject Chat, GPU-for-CPU, and arbitrary flags." });
            // Whisper is a dedicated audio server: never pass Chat context,
            // quantization, GPU or arbitrary launch flags to its Agent profile.
            if (descriptor?.Runtime == "faster-whisper" &&
                (request.MaxModelLen is not null || request.MaxOutputTokens is not null ||
                 request.GpuDevices is not null || request.KvCacheDtype is not null ||
                 request.CpuOffloadGiB is not null || request.ExtraArguments is { Count: > 0 } ||
                 request.MaxNumSeqs is not null and not 1 ||
                 request.TensorParallelSize is not null and not 1))
                return Results.BadRequest(new { error = "invalid_audio_runtime_settings",
                    message = "Whisper CPU accepts one worker and no Chat token/GPU/runtime flags." });
            if (descriptor is null) return Results.NotFound(new { error = "catalog_model_not_found" });

            var node = await dbContext.Nodes.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.BadRequest(new { error = "management_agent_not_configured" });

            try
            {
                var client = httpClientFactory.CreateClient("node-management");
                var hardware = await SendAgentAsync<HardwareInventory>(
                    client, node, protector, HttpMethod.Get, "/v1/system", null, cancellationToken);
                if (hardware.Readiness is { DockerDaemonReady: false })
                    return Results.Conflict(new { error = "docker_daemon_unavailable",
                        message = "The remote Agent reports no operational Docker daemon. Check the Node host prerequisite inventory." });
                var compatibility = descriptor.Id == "custom"
                    ? new ModelCompatibility("unknown", "Custom checkpoint has no verified hardware requirements.", ["Benchmark and inspect the model license before production use."], 1)
                    : EvaluateCompatibility(descriptor, hardware);
                if (request.MaxModelLen is int requestedContext && requestedContext > descriptor.ContextTokens)
                    return Results.BadRequest(new { error = "context_exceeds_model", maxContextTokens = descriptor.ContextTokens });
                if (!request.Force && compatibility.Status == "insufficient")
                {
                    return Results.BadRequest(new
                    {
                        error = "hardware_insufficient",
                        compatibility,
                        message = "The observed free hardware does not satisfy the model's minimum planning requirements. Use force only after validating the target manually."
                    });
                }

                var runtime = ResolveRuntime(descriptor, request.Runtime);
                if (runtime is null)
                    return Results.BadRequest(new { error = "incompatible_runtime", message = "Choose a runtime compatible with the checkpoint format." });
                var installRequest = new AgentInstallRequest(
                    descriptor.Id,
                    descriptor.ProviderModelName,
                    request.Port,
                    runtime is "llama.cpp" or "airllm" or "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep" ? 1 : (request.TensorParallelSize ?? Math.Max(1, compatibility.SuggestedTensorParallelSize)),
                    LaunchArguments(descriptor, request),
                    runtime,
                    request.MaxNumSeqs,
                    request.MaxModelLen,
                    runtime == "vllm" ? request.KvCacheDtype : null,
                    runtime == "vllm" ? request.CpuOffloadGiB : null,
                    request.PublicName, request.GpuDevices, request.MaxOutputTokens);
                var state = await SendAgentAsync<ManagedModelState>(
                    client, node, protector, HttpMethod.Post, "/v1/models/install", installRequest, cancellationToken);

                return await RegisterManagedInstallationAsync(state, request, descriptor, compatibility,
                    node, dbContext, httpContext, cancellationToken);
            }
            catch (AgentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });


        // Background Agent jobs: downloads continue even if the Admin browser disconnects.
        // Registration happens only after a completed job is finalized (safe/idempotent).
        var startJob = group.MapPost("/nodes/{id:guid}/models/{catalogId}/install-jobs", async (
            Guid id, string catalogId, InstallManagedModelRequest request, GatewayDbContext db,
            IHttpClientFactory factory, UpstreamCredentialProtector protector,
            HuggingFaceDiscoveryService hub, CancellationToken token) =>
        {
            var customError = ExplainInvalidCustomRepository(catalogId, request);
            if (customError is not null)
                return Results.BadRequest(new { error = "invalid_custom_model", message = customError });
            var descriptor = ResolveDescriptor(catalogId, request);
            if (request.StartAfterInstall && catalogId == "custom")
                return Results.BadRequest(new { error = "custom_autostart_not_supported" });
            if (descriptor?.Runtime is "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep" &&
                (request.MaxModelLen is not null || request.MaxOutputTokens is not null ||
                 request.KvCacheDtype is not null || request.CpuOffloadGiB is not null ||
                 request.ExtraArguments is { Count: > 0 } ||
                 request.MaxNumSeqs is not null and not 1 ||
                 request.TensorParallelSize is not null and not 1 ||
                 (descriptor.Runtime is "laya" or "kokoro" && request.GpuDevices is not null)))
                return Results.BadRequest(new { error = "invalid_media_runtime_settings",
                    message = "Curated media models use one worker and reject Chat, GPU-for-CPU, and arbitrary flags." });
            // Whisper is a dedicated audio server: never pass Chat context,
            // quantization, GPU or arbitrary launch flags to its Agent profile.
            if (descriptor?.Runtime == "faster-whisper" &&
                (request.MaxModelLen is not null || request.MaxOutputTokens is not null ||
                 request.GpuDevices is not null || request.KvCacheDtype is not null ||
                 request.CpuOffloadGiB is not null || request.ExtraArguments is { Count: > 0 } ||
                 request.MaxNumSeqs is not null and not 1 ||
                 request.TensorParallelSize is not null and not 1))
                return Results.BadRequest(new { error = "invalid_audio_runtime_settings",
                    message = "Whisper CPU accepts one worker and no Chat token/GPU/runtime flags." });
            if (descriptor is null) return Results.NotFound(new { error = "catalog_model_not_found" });
            var runtime = ResolveRuntime(descriptor, request.Runtime);
            if (runtime is null) return Results.BadRequest(new { error = "incompatible_runtime" });
            if (runtime == "llama.cpp")
            {
                var ggufError = await ExplainUnresolvableGgufAsync(hub, descriptor.ProviderModelName, token);
                if (ggufError is not null)
                    return Results.BadRequest(new { error = "gguf_not_resolvable", message = ggufError });
            }
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.BadRequest(new { error = "management_agent_not_configured" });
            try
            {
                var client = factory.CreateClient("node-management");
                var hardware = await SendAgentAsync<HardwareInventory>(client, node, protector,
                    HttpMethod.Get, "/v1/system", null, token);
                if (hardware.Readiness is { DockerDaemonReady: false })
                    return Results.Conflict(new { error = "docker_daemon_unavailable" });
                var compatibility = descriptor.Id == "custom"
                    ? new ModelCompatibility("unknown", "Custom checkpoint has no verified hardware requirements.", ["Benchmark and inspect the model license before production use."], 1)
                    : EvaluateCompatibility(descriptor, hardware);
                if (request.MaxModelLen is int context && context > descriptor.ContextTokens)
                    return Results.BadRequest(new { error = "context_exceeds_model", maxContextTokens = descriptor.ContextTokens });
                if (!request.Force && compatibility.Status == "insufficient")
                    return Results.BadRequest(new { error = "hardware_insufficient", compatibility });
                var payload = new AgentInstallRequest(descriptor.Id, descriptor.ProviderModelName,
                    request.Port, runtime is "llama.cpp" or "airllm" or "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep" ? 1 : (request.TensorParallelSize ?? Math.Max(1, compatibility.SuggestedTensorParallelSize)),
                    LaunchArguments(descriptor, request), runtime, request.MaxNumSeqs, request.MaxModelLen,
                    runtime == "vllm" ? request.KvCacheDtype : null,
                    runtime == "vllm" ? request.CpuOffloadGiB : null, request.PublicName, request.GpuDevices, request.MaxOutputTokens,
                    request.StartAfterInstall && descriptor.Id != "custom");
                var job = await SendAgentAsync<ModelInstallJob>(client, node, protector, HttpMethod.Post,
                    "/v1/models/install-jobs", payload, token);
                if (request.Declared is not null)
                {
                    // The Agent job does not carry what the operator declared; keep it until the download is registered.
                    db.ManagedInstallDeclarations.Add(new ManagedInstallDeclarationRecord
                    {
                        JobId = job.Id, NodeId = id, DeclaredJson = JsonSerializer.Serialize(request.Declared, DeclarationJson)
                    });
                    await db.SaveChangesAsync(token);
                }
                return Results.Accepted($"/api/admin/model-management/nodes/{id}/install-jobs/{job.Id}", job);
            }
            catch (AgentException error) { return Results.Problem(error.Message, statusCode: 502); }
        });

        group.MapGet("/nodes/{id:guid}/install-jobs", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory, UpstreamCredentialProtector protector,
            CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Ok(Array.Empty<ModelInstallJob>());
            try {
                var jobs = await SendAgentAsync<IReadOnlyList<ModelInstallJob>>(factory.CreateClient("node-management"),
                    node, protector, HttpMethod.Get, "/v1/models/install-jobs", null, token);
                var ids = jobs.Select(job => job.Id).ToList();
                var declarations = await db.ManagedInstallDeclarations.AsNoTracking().Where(x => ids.Contains(x.JobId)).ToDictionaryAsync(x => x.JobId, x => x.DeclaredJson, token);
                return Results.Ok(jobs.Select(job => job with { Surface = SurfaceOf(job, declarations.GetValueOrDefault(job.Id)) }).ToList());
            }
            catch (AgentException error) { return Results.Problem(error.Message, statusCode: 502); }
        });

        // Repeat an interrupted/failed installation with its exact immutable
        // original profile. The Node Agent reuses cached Docker/HF layers.
        var retryJob = group.MapPost("/nodes/{id:guid}/install-jobs/{jobId:guid}/retry", async (
            Guid id, Guid jobId, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                var client = factory.CreateClient("node-management");
                var oldJob = await SendAgentAsync<ModelInstallJob>(client, node, protector,
                    HttpMethod.Get, "/v1/models/install-jobs/" + jobId, null, token);
                if (oldJob.Status is not ("failed" or "interrupted" or "cancelled"))
                    return Results.Conflict(new { error = "job_not_retryable",
                        message = "Only failed, cancelled or interrupted installations can be retried." });
                var known = await SendAgentAsync<IReadOnlyList<ModelInstallJob>>(client, node, protector,
                    HttpMethod.Get, "/v1/models/install-jobs", null, token);
                if (known.Any(row => row.Id != jobId && row.Status is ("queued" or "running") &&
                    row.Request.CatalogModelId == oldJob.Request.CatalogModelId &&
                    row.Request.ProviderModelName == oldJob.Request.ProviderModelName))
                    return Results.Conflict(new { error = "matching_job_active" });
                // Never allow a stale Agent job to bypass current curated catalog
                // policy or retroactively opt into unknown model installation.
                var descriptor = ResolveDescriptor(oldJob.Request.CatalogModelId,
                    new InstallManagedModelRequest(oldJob.Request.PublicName, oldJob.Request.Port,
                        oldJob.Request.CatalogModelId == "custom", oldJob.Request.ExtraArguments,
                        oldJob.Request.MaxNumSeqs, oldJob.Request.MaxModelLen,
                        oldJob.Request.KvCacheDtype, oldJob.Request.CpuOffloadGiB,
                        oldJob.Request.Runtime, oldJob.Request.TensorParallelSize,
                        oldJob.Request.ProviderModelName, oldJob.Request.GpuDevices,
                        oldJob.Request.MaxOutputTokens));
                if (descriptor is null || descriptor.ProviderModelName != oldJob.Request.ProviderModelName ||
                    ResolveRuntime(descriptor, oldJob.Request.Runtime) is null)
                    return Results.Conflict(new { error = "profile_no_longer_supported" });

                var next = await SendAgentAsync<ModelInstallJob>(
                    client, node, protector, HttpMethod.Post, "/v1/models/install-jobs",
                    oldJob.Request, token);
                var earlier = await db.ManagedInstallDeclarations.AsNoTracking().SingleOrDefaultAsync(x => x.JobId == jobId, token);
                if (earlier is not null)
                {
                    db.ManagedInstallDeclarations.Add(new ManagedInstallDeclarationRecord { JobId = next.Id, NodeId = id, DeclaredJson = earlier.DeclaredJson });
                    await db.SaveChangesAsync(token);
                }
                return Results.Accepted($"/api/admin/model-management/nodes/{id}/install-jobs/{next.Id}", next);
            }
            catch (AgentException error) { return Results.Problem(error.Message, statusCode: 502); }
        });

        var finalizeJob = group.MapPost("/nodes/{id:guid}/install-jobs/{jobId:guid}/finalize", async (
            Guid id, Guid jobId, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HttpContext context, CancellationToken token) =>
        {
            var node = await db.Nodes.SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                var client = factory.CreateClient("node-management");
                var job = await SendAgentAsync<ModelInstallJob>(client, node, protector, HttpMethod.Get,
                    "/v1/models/install-jobs/" + jobId, null, token);
                if (job.Status != "completed" || job.Result is null)
                    return Results.Conflict(new { error = "job_not_completed" });
                var declaration = await db.ManagedInstallDeclarations.SingleOrDefaultAsync(x => x.JobId == jobId, token);
                var declared = declaration is null ? null
                    : JsonSerializer.Deserialize<ModelPropertyResolver.DeclaredProperties>(declaration.DeclaredJson, DeclarationJson);
                var descriptor = ResolveDescriptor(job.Request.CatalogModelId,
                    new InstallManagedModelRequest(job.Request.PublicName, job.Request.Port, true,
                        job.Request.ExtraArguments, job.Request.MaxNumSeqs, job.Request.MaxModelLen,
                        job.Request.KvCacheDtype, job.Request.CpuOffloadGiB, job.Request.Runtime,
                        job.Request.TensorParallelSize, job.Request.ProviderModelName,
                    job.Request.GpuDevices, job.Request.MaxOutputTokens, Declared: declared));
                if (descriptor is null || ResolveRuntime(descriptor, job.Request.Runtime) != job.Result.Runtime ||
                    job.Result.CatalogModelId != descriptor.Id ||
                    job.Result.ProviderModelName != descriptor.ProviderModelName)
                    return Results.Conflict(new { error = "job_model_mismatch" });
                var request = new InstallManagedModelRequest(job.Request.PublicName,
                    job.Request.Port, false, job.Request.ExtraArguments, job.Request.MaxNumSeqs,
                    job.Request.MaxModelLen, job.Request.KvCacheDtype, job.Request.CpuOffloadGiB,
                    job.Request.Runtime, MaxOutputTokens: job.Request.MaxOutputTokens);
                if (declared is not null) request = request with { Declared = declared };
                // Trust a running job only when it is still listed as running
                // by the Agent. Never republish a stale completed-job snapshot.
                var current = await SendAgentAsync<ManagedModelsResponse>(client, node, protector,
                    HttpMethod.Get, "/v1/models", null, token);
                // The Agent keeps completed jobs as history. A job whose installation was
                // uninstalled must never recreate the deployment (custom models included).
                if (!IsInstallationOnAgent(job, current.Models ?? []))
                    return Results.Conflict(new
                    {
                        error = "installation_removed",
                        message = "This installation no longer exists on the Agent (it was uninstalled), so it was not registered again."
                    });
                var live = ResolveVerifiedCompletedState(job, current.Models ?? []);
                var registered = await RegisterManagedInstallationAsync(live, request, descriptor,
                    new ModelCompatibility("unknown", "Installed by the remote Agent", [], job.Request.TensorParallelSize),
                    node, db, context, token);
                if (declaration is not null && registered is IStatusCodeHttpResult { StatusCode: 200 })
                {
                    db.ManagedInstallDeclarations.Remove(declaration);
                    await db.SaveChangesAsync(token);
                }
                return registered;
            }
            catch (AgentException error) { return Results.Problem(error.Message, statusCode: 502); }
        });

        var cancelJob = group.MapDelete("/nodes/{id:guid}/install-jobs/{jobId:guid}", async (
            Guid id, Guid jobId, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            try
            {
                // Agent returns Accepted with empty body; send without deserializing a response.
                var client = factory.CreateClient("node-management");
                using var request = new HttpRequestMessage(HttpMethod.Delete,
                    InferenceEndpoint.Combine(node.ManagementBaseAddress!, "/v1/models/install-jobs/" + jobId));
                protector.ApplyBearer(request, node.ManagementBearerTokenCiphertext);
                using var response = await client.SendAsync(request, token);
                return response.IsSuccessStatusCode ? Results.Accepted() : Results.StatusCode((int)response.StatusCode);
            }
            catch (HttpRequestException error) { return Results.Problem(error.Message, statusCode: 502); }
        });

        // Start is a potentially 20-minute GPU initialization. Enqueue on
        // the Agent and return immediately: browser/Cloudflare/relay disconnects
        // MUST NOT cancel an already accepted Docker startup.
        var enqueueModelStart = group.MapPost("/deployments/{id:guid}/start-jobs", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HttpContext context, CancellationToken token) =>
        {
            var deployment = await db.Deployments.FindAsync([id], token);
            if (deployment is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(deployment.ManagedInstallationId))
                return Results.BadRequest(new { error = "deployment_not_agent_managed" });
            var node = await db.Nodes.FindAsync([deployment.NodeId], token);
            if (node is null || string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            if (!node.Enabled || node.Status == LlmProxy.Domain.Nodes.NodeStatus.Draining)
                return Results.Conflict(new { error = "node_not_routable",
                    message = "Enable the node and exit maintenance before starting models." });
            try
            {
                var requestedId = Guid.NewGuid();
                var previousRouting = (deployment.Enabled, deployment.RoutingDesired, deployment.ActivationStartJobId);
                deployment.AwaitStart(requestedId);
                // Persist before contacting the Agent: a disconnect after acceptance must not lose activation intent.
                await db.SaveChangesAsync(token);
                var path = "/v1/models/" +
                    Uri.EscapeDataString(deployment.ManagedInstallationId) + "/start-jobs";
                ModelStartJob job;
                try
                {
                    job = await SendAgentAsync<ModelStartJob>(
                        factory.CreateClient("node-management"), node, protector,
                        HttpMethod.Post, path, new { jobId = requestedId }, token);
                }
                catch (AgentException refused) when (refused.StatusCode is not null)
                {
                    // The Agent answered with an error, so no job exists: do not leave activation waiting for it.
                    deployment.RestoreRouting(previousRouting.Enabled, previousRouting.RoutingDesired, previousRouting.ActivationStartJobId);
                    await db.SaveChangesAsync(CancellationToken.None);
                    throw;
                }
                if (job.Id != requestedId)
                    throw new AgentException("Upgrade the Agent to support durable start-job identity, then check health and activate this model.");
                AddAudit(db, context, "model.start_queued", "deployment", id.ToString(),
                    new { nodeId = node.Id, deployment.ManagedInstallationId, jobId = job.Id });
                await db.SaveChangesAsync(token);
                return Results.Accepted(value: job);
            }
            catch (AgentException error)
            {
                return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapGet("/nodes/{id:guid}/start-jobs", async (
            Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Ok(Array.Empty<ModelStartJob>());
            try
            {
                var jobs = await SendAgentAsync<IReadOnlyList<ModelStartJob>>(
                    factory.CreateClient("node-management"), node, protector,
                    HttpMethod.Get, "/v1/models/start-jobs", null, token);
                return Results.Ok(jobs);
            }
            catch (AgentException error)
            {
                return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        var cancelModelStart = group.MapDelete("/nodes/{id:guid}/start-jobs/{jobId:guid}", async (
            Guid id, Guid jobId, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            if (node is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                await SendAgentAsync<JsonElement>(factory.CreateClient("node-management"),
                    node, protector, HttpMethod.Delete,
                    "/v1/models/start-jobs/" + jobId, null, token);
                return Results.Accepted();
            }
            catch (AgentException error)
            {
                return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        var start = group.MapPost("/deployments/{id:guid}/start", async (
            Guid id,
            GatewayDbContext dbContext,
            IHttpClientFactory httpClientFactory,
            UpstreamCredentialProtector protector,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var deployment = await dbContext.Deployments.FindAsync([id], cancellationToken);
            if (deployment is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(deployment.ManagedInstallationId))
                return Results.BadRequest(new { error = "deployment_not_agent_managed" });
            var node = await dbContext.Nodes.FindAsync([deployment.NodeId], cancellationToken);
            if (node is null || string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.BadRequest(new { error = "management_agent_not_configured" });

            if (!node.Enabled || node.Status == LlmProxy.Domain.Nodes.NodeStatus.Draining)
                return Results.Conflict(new { error = "node_not_routable",
                    message = "Enable this server and leave maintenance/drain mode before starting routing." });
            try
            {
                var client = httpClientFactory.CreateClient("node-management");
                var path = $"/v1/models/{Uri.EscapeDataString(deployment.ManagedInstallationId)}/start";
                var state = await SendAgentAsync<ManagedModelState>(client, node, protector, HttpMethod.Post, path, new { action = "start" }, cancellationToken);
                if (string.IsNullOrWhiteSpace(state.RuntimeBaseAddress))
                    return Results.Problem("The management agent started the model but did not return a runtimeBaseAddress.", statusCode: StatusCodes.Status502BadGateway);

                var runtimeAddress = OutboundRuntimeAddress(node, state);
                deployment.ConfigureRuntime(runtimeAddress, deployment.CatalogModelId, deployment.ManagedInstallationId);
                if (IsOutboundNode(node))
                    node.Update(node.Name, runtimeAddress!, node.Weight, node.MaxConcurrency);
                // The Agent's Start only returns after runtime /health is ready.
                // Clear stale node-unhealthy state immediately instead of waiting
                // for several periodic health checks before Playground can route.
                node.RecordHealthSuccess(DateTimeOffset.UtcNow, 0, 1);
                deployment.Enable();
                AddAudit(dbContext, httpContext, "model.start", "deployment", deployment.Id.ToString(), new { node.Name, deployment.ManagedInstallationId, state.RuntimeBaseAddress });
                await dbContext.SaveChangesAsync(cancellationToken);
                return Results.Ok(new { deployment, state });
            }
            catch (AgentException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // A container may be running without an enabled deployment after a long
        // AirLLM layer warm-up, an interrupted Start request, or Docker restart.
        // Never enable routing based on Docker status alone: probe /health first.
        var activate = group.MapPost("/deployments/{id:guid}/activate", async (
            Guid id,
            GatewayDbContext db,
            IHttpClientFactory factory,
            UpstreamCredentialProtector protector,
            HttpContext context,
            CancellationToken token) =>
        {
            var deployment = await db.Deployments.FindAsync([id], token);
            if (deployment is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(deployment.ManagedInstallationId))
                return Results.BadRequest(new { error = "deployment_not_agent_managed" });
            var node = await db.Nodes.FindAsync([deployment.NodeId], token);
            if (node is null || string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "management_agent_not_configured" });
            if (!node.Enabled || node.Status == LlmProxy.Domain.Nodes.NodeStatus.Draining)
                return Results.Conflict(new { error = "node_not_routable",
                    message = "Enable the physical node and exit maintenance before activation." });
            try
            {
                var agent = factory.CreateClient("node-management");
                var inventory = await SendAgentAsync<ManagedModelsResponse>(agent, node, protector,
                    HttpMethod.Get, "/v1/models", null, token);
                var state = inventory.Models?.SingleOrDefault(row =>
                    string.Equals(row.InstallationId, deployment.ManagedInstallationId, StringComparison.Ordinal));
                if (state is null)
                    return Results.Conflict(new { error = "installation_missing",
                        message = "The Agent no longer has this installation; reinstall on the selected hardware." });
                if (!IsAgentRuntimeRunnable(state))
                    return Results.Conflict(new { error = "runtime_not_running",
                        message = "The Agent reports that this runtime is not running. Start it before activating routing.",
                        agentStatus = state.Status, agentError = state.Error });

                var runtimeAddress = OutboundRuntimeAddress(node, state);
                if (string.IsNullOrWhiteSpace(runtimeAddress))
                    return Results.Conflict(new { error = "runtime_address_missing" });

                // AirLLM's /health returns 503 during layer preparation or on
                // initialization failure. Only a 2xx result is permission to route.
                using var probe = new HttpRequestMessage(HttpMethod.Get,
                    InferenceEndpoint.Combine(runtimeAddress, "/health"));
                protector.ApplyBearer(probe, deployment.UpstreamBearerTokenCiphertext ??
                    node.UpstreamBearerTokenCiphertext);
                using var response = await factory.CreateClient("probe")
                    .SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                {
                    var detail = await response.Content.ReadAsStringAsync(token);
                    if (detail.Length > 500) detail = detail[..500];
                    return Results.Conflict(new { error = "runtime_not_ready",
                        message = $"Runtime /health returned HTTP {(int)response.StatusCode}; routing remains disabled.",
                        healthDetail = detail });
                }

                deployment.ConfigureRuntime(runtimeAddress, deployment.CatalogModelId,
                    deployment.ManagedInstallationId);
                if (IsOutboundNode(node))
                    node.Update(node.Name, runtimeAddress, node.Weight, node.MaxConcurrency);
                node.RecordHealthSuccess(DateTimeOffset.UtcNow, 0, 1);
                deployment.Enable();
                AddAudit(db, context, "model.activate", "deployment", deployment.Id.ToString(),
                    new { node.Id, deployment.ManagedInstallationId, state.RuntimeBaseAddress });
                await db.SaveChangesAsync(token);
                return Results.Ok(new { deployment, state });
            }
            catch (AgentException error)
            {
                return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway);
            }
            catch (HttpRequestException error)
            {
                return Results.Conflict(new { error = "runtime_health_unreachable",
                    message = "The container is running but its HTTP health endpoint is unreachable. " +
                        error.Message });
            }
            catch (TaskCanceledException) when (!token.IsCancellationRequested)
            {
                return Results.Conflict(new { error = "runtime_health_timeout",
                    message = "Runtime health did not respond in time. AirLLM may still be warming up; retry later." });
            }
        });

        var configureProfile = group.MapPut("/deployments/{id:guid}/configuration", async (
            Guid id, ManagedLimitsRequest settings,
            GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, AdminOperationService operations,
            HttpContext context, CancellationToken token) =>
        {
            if (ManagedLimits.OutOfRange(settings))
                return Results.BadRequest(new { error = "invalid_runtime_limits" });
            var deployment = await db.Deployments.FindAsync([id], token);
            if (deployment is null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(deployment.ManagedInstallationId))
                return Results.BadRequest(new { error = "not_a_managed_installation" });
            var node = await db.Nodes.FindAsync([deployment.NodeId], token);
            if (node is null || string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                return Results.Conflict(new { error = "agent_not_configured" });
            try
            {
                var client = factory.CreateClient("node-management");
                var existing = await SendAgentAsync<ManagedModelsResponse>(
                    client, node, protector, HttpMethod.Get, "/v1/models", null, token);
                var state = existing.Models?.FirstOrDefault(x =>
                    string.Equals(x.InstallationId, deployment.ManagedInstallationId, StringComparison.Ordinal));
                if (state is null) return Results.Conflict(new { error = "installation_not_found" });
                if (ManagedLimits.Problem(settings, state, DeployableModelCatalog.Find(deployment.CatalogModelId ?? "")) is { } problem)
                    return problem;
                var running = string.Equals(state.Status, "running", StringComparison.OrdinalIgnoreCase);

                if (ManagedLimits.WantsRestart(settings, running))
                {
                    if (!node.Enabled || node.Status == LlmProxy.Domain.Nodes.NodeStatus.Draining)
                        return Results.Conflict(new { error = "node_not_routable",
                            message = "Enable the node and exit maintenance before restarting models." });
                    var logical = await db.Models.AsNoTracking().SingleOrDefaultAsync(item => item.Id == deployment.ModelId, token);
                    var caller = ManagedModelOperations.Caller.From(context);
                    var operation = operations.StartWithProgress("model.limits",
                        $"Apply limits · {logical?.PublicName ?? deployment.ManagedInstallationId}", node.Id, id,
                        (services, progress, operationToken) => ManagedLimits.ApplyAsync(services, id, settings, caller, progress, operationToken),
                        TimeSpan.FromMinutes(60));
                    return operation is null
                        ? Results.Conflict(new { error = "operation_in_progress", message = "Another operation is already running for this model." })
                        : Results.Accepted($"/api/admin/operations/{operation.Id}", operation);
                }

                if (running)
                    return Results.Conflict(new { error = "stop_runtime_first",
                        message = "The model is running. Use Apply and restart to change its limits now, or stop it first to save them for the next start. No model files are deleted." });
                var merged = ManagedLimits.Merge(settings, state);
                var path = $"/v1/models/{Uri.EscapeDataString(deployment.ManagedInstallationId)}/configuration";
                var updated = await SendAgentAsync<ManagedModelState>(client, node, protector,
                    HttpMethod.Put, path, merged, token);
                deployment.Disable();
                if (settings.SyncPublishedContext)
                    await ManagedLimits.SyncPublishedContextAsync(db, deployment, state.Runtime, merged, token);
                AddAudit(db, context, "model.runtime.configure", "deployment", id.ToString(),
                    new { node.Id, deployment.ManagedInstallationId, merged.MaxModelLen,
                        merged.MaxNumSeqs, merged.MaxOutputTokens, merged.GpuMemoryUtilization,
                        applyNow = false, syncedPublishedContext = settings.SyncPublishedContext });
                await db.SaveChangesAsync(token);
                return Results.Ok(new { deployment, state = updated });
            }
            catch (AgentException e) { return Results.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway); }
        });

        static IResult ToResult(AdminOperationOutcome outcome, bool noContent = false) => outcome.Succeeded
            ? (noContent ? Results.NoContent() : Results.Ok(new { message = outcome.Message }))
            : Results.Problem(outcome.Message, statusCode: StatusCodes.Status502BadGateway);

        var stop = group.MapPost("/deployments/{id:guid}/stop", async (
            Guid id, IServiceProvider services, HttpContext context, CancellationToken token) =>
            ToResult(await ManagedModelOperations.RunAsync(services, ManagedModelOperations.Kind.Stop, id, ManagedModelOperations.Caller.From(context), token)));

        // Explicit administrative last resort. No untracked Docker processes can
        // be killed: the Agent resolves the registered installation ID itself.
        var forceStop = group.MapPost("/deployments/{id:guid}/force-stop", async (
            Guid id, IServiceProvider services, HttpContext context, CancellationToken token) =>
            ToResult(await ManagedModelOperations.RunAsync(services, ManagedModelOperations.Kind.ForceStop, id, ManagedModelOperations.Caller.From(context), token)));

        var remove = group.MapDelete("/deployments/{id:guid}", async (
            Guid id, IServiceProvider services, HttpContext context, CancellationToken token) =>
            ToResult(await ManagedModelOperations.RunAsync(services, ManagedModelOperations.Kind.Remove, id, ManagedModelOperations.Caller.From(context), token), noContent: true));

        // Background versions: answer 202 at once and report the outcome through /api/admin/operations, so a slow Agent or a
        // proxy that cuts long requests cannot hide what happened.
        var operationJobs = new List<RouteHandlerBuilder>();
        foreach (var kind in new[] { ManagedModelOperations.Kind.Stop, ManagedModelOperations.Kind.ForceStop, ManagedModelOperations.Kind.Remove })
        {
            operationJobs.Add(group.MapPost($"/deployments/{{id:guid}}/{ManagedModelOperations.Slug(kind)}-jobs", async (
                Guid id, GatewayDbContext db, AdminOperationService operations, HttpContext context) =>
            {
                var deployment = await db.Deployments.FindAsync([id], context.RequestAborted);
                if (deployment is null) return Results.NotFound();
                if (string.IsNullOrWhiteSpace(deployment.ManagedInstallationId))
                    return Results.BadRequest(new { error = "deployment_not_agent_managed" });
                var caller = ManagedModelOperations.Caller.From(context);
                var operation = operations.Start("model." + ManagedModelOperations.Slug(kind), $"{ManagedModelOperations.Verb(kind)} · {deployment.ManagedInstallationId}",
                    deployment.NodeId, id, (services, token) => ManagedModelOperations.RunAsync(services, kind, id, caller, token));
                return operation is null
                    ? Results.Conflict(new { error = "operation_in_progress", message = "Another operation is already running for this model." })
                    : Results.Accepted($"/api/admin/operations/{operation.Id}", operation);
            }));
        }

        if (entraEnabled)
        {
            configure.RequireAuthorization("AdminWrite");
            prepare.RequireAuthorization("AdminWrite");
            prepareJob.RequireAuthorization("AdminWrite");
            setHuggingFace.RequireAuthorization("AdminWrite");
            clearHuggingFace.RequireAuthorization("AdminWrite");
            install.RequireAuthorization("AdminWrite");
            startJob.RequireAuthorization("AdminWrite");
            finalizeJob.RequireAuthorization("AdminWrite");
            retryJob.RequireAuthorization("AdminWrite");
            cancelJob.RequireAuthorization("AdminWrite");
            enqueueModelStart.RequireAuthorization("AdminWrite");
            cancelModelStart.RequireAuthorization("AdminWrite");
            start.RequireAuthorization("AdminWrite");
            activate.RequireAuthorization("AdminWrite");
            stop.RequireAuthorization("AdminWrite");
            forceStop.RequireAuthorization("AdminWrite");
            remove.RequireAuthorization("AdminWrite");
            foreach (var job in operationJobs) job.RequireAuthorization("AdminWrite");
            configureProfile.RequireAuthorization("AdminWrite");
        }

        return endpoints;
    }


    // Agent jobs are durable across Gateway/browser restarts. The Gateway may
    // only register a completed job while the installation still exists on its
    // originating Agent; this prevents a removed model from reappearing after
    // an old completed job is scanned.
    public static bool CanReconcileJob(ModelInstallJob job, IReadOnlyList<ManagedModelState> currentModels)
    {
        if (!string.Equals(job.Status, "completed", StringComparison.OrdinalIgnoreCase) ||
            job.Result is null || job.Request.CatalogModelId == "custom" ||
            job.Result.Status is not ("stopped" or "running"))
            return false;
        return currentModels.Any(item =>
            item.InstallationId == job.Result.InstallationId &&
            item.CatalogModelId == job.Request.CatalogModelId &&
            item.ProviderModelName == job.Request.ProviderModelName &&
            item.Runtime == job.Request.Runtime &&
            item.Status is "stopped" or "running");
    }

    public static bool IsInstallationOnAgent(ModelInstallJob job, IReadOnlyList<ManagedModelState> currentModels) =>
        job.Result is not null && currentModels.Any(item =>
            string.Equals(item.InstallationId, job.Result.InstallationId, StringComparison.Ordinal));

    // An opt-in install may become routable without an Admin browser. Only
    // trust current Agent inventory, a matching installation and a healthy
    // runtime address; never revive removed, failed or manually stopped jobs.
    public static ManagedModelState ResolveVerifiedCompletedState(
        ModelInstallJob job, IReadOnlyList<ManagedModelState> currentModels)
    {
        if (job.Result is null)
            throw new ArgumentException("A completed Agent installation result is required.", nameof(job));
        var stopped = job.Result with { Status = "stopped", RuntimeBaseAddress = null };
        if (!job.Request.StartAfterInstall) return stopped;
        var state = currentModels.FirstOrDefault(x =>
            x.InstallationId == job.Result.InstallationId &&
            x.CatalogModelId == job.Request.CatalogModelId &&
            x.ProviderModelName == job.Request.ProviderModelName &&
            x.Runtime == job.Request.Runtime &&
            IsAgentRuntimeRunnable(x));
        return state ?? stopped;
    }

    internal static async Task ReconcileCompletedJobsAsync(
        IServiceScopeFactory scopes, IHttpClientFactory clients,
        UpstreamCredentialProtector protector, ILogger logger, CancellationToken token)
    {
        IReadOnlyList<InferenceNode> nodes;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            nodes = await db.Nodes.AsNoTracking()
                .Where(node => node.ManagementBaseAddress != null)
                .ToListAsync(token);
        }

        foreach (var node in nodes)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress)) continue;
            // A disconnected outbound Agent must not stall reconciliation of
            // every other node for the management HTTP client's long timeout.
            using var nodeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            nodeTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            var nodeToken = nodeTimeout.Token;
            try
            {
                var client = clients.CreateClient("node-management");
                var jobs = await SendAgentAsync<IReadOnlyList<ModelInstallJob>>(
                    client, node, protector, HttpMethod.Get, "/v1/models/install-jobs", null, nodeToken);
                var candidates = jobs.Where(job => job.Status == "completed" &&
                    job.Result is not null && job.Request.CatalogModelId != "custom").ToArray();
                if (candidates.Length == 0) continue;

                // Page only *unregistered* jobs. A permanent backlog of old
                // completed jobs must never starve newly completed installs.
                HashSet<string?> registered;
                await using (var registryScope = scopes.CreateAsyncScope())
                {
                    var registryDb = registryScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                    registered = await registryDb.Deployments.AsNoTracking()
                        .Where(row => row.NodeId == node.Id && row.ManagedInstallationId != null)
                        .Select(row => row.ManagedInstallationId)
                        .ToHashSetAsync(nodeToken);
                }
                var inventory = await SendAgentAsync<ManagedModelsResponse>(
                    client, node, protector, HttpMethod.Get, "/v1/models", null, nodeToken);
                var current = inventory.Models ?? Array.Empty<ManagedModelState>();
                var pending = candidates
                    .Where(job => !registered.Contains(job.Result!.InstallationId))
                    .Where(job => CanReconcileJob(job, current))
                    .OrderBy(job => job.CreatedAtUtc).Take(100).ToArray();
                if (pending.Length == 0) continue;
                foreach (var job in pending)
                {
                    nodeToken.ThrowIfCancellationRequested();
                    if (!CanReconcileJob(job, current)) continue;

                    // An independent DB context avoids poisoning the rest of the
                    // cycle after a database race or alias conflict.
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                    if (await db.Deployments.AnyAsync(item =>
                        item.NodeId == node.Id &&
                        item.ManagedInstallationId == job.Result!.InstallationId, nodeToken))
                        continue;

                    var descriptor = DeployableModelCatalog.Find(job.Request.CatalogModelId);
                    if (descriptor is null || descriptor.Id != job.Result!.CatalogModelId ||
                        descriptor.ProviderModelName != job.Result.ProviderModelName ||
                        descriptor.Runtime != job.Result.Runtime)
                    {
                        logger.LogWarning("Refusing mismatched completed Agent job {JobId} on node {NodeId}",
                            job.Id, node.Id);
                        continue;
                    }

                    var request = new InstallManagedModelRequest(
                        PublicName: job.Request.PublicName,
                        Port: job.Request.Port,
                        Force: false,
                        ExtraArguments: job.Request.ExtraArguments,
                        MaxNumSeqs: job.Request.MaxNumSeqs,
                        MaxModelLen: job.Request.MaxModelLen,
                        KvCacheDtype: job.Request.KvCacheDtype,
                        CpuOffloadGiB: job.Request.CpuOffloadGiB,
                        Runtime: job.Request.Runtime,
                        TensorParallelSize: job.Request.TensorParallelSize,
                        ProviderModelName: job.Request.ProviderModelName,
                        GpuDevices: job.Request.GpuDevices,
                        MaxOutputTokens: job.Request.MaxOutputTokens);
                    var systemContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity(
                            [new Claim(ClaimTypes.Name, "node-agent-job-finalizer")], "system"))
                    };
                    try
                    {
                        var state = ResolveVerifiedCompletedState(job, current);
                        var result = await RegisterManagedInstallationAsync(
                            state, request, descriptor,
                            new ModelCompatibility("unknown",
                                "Registered from completed persistent Node Agent job", [],
                                job.Request.TensorParallelSize),
                            node, db, systemContext, nodeToken);
                        if (result is IStatusCodeHttpResult { StatusCode: 200 })
                        {
                            logger.LogInformation(
                                "Reconciled completed Agent installation {InstallationId} on node {NodeId}",
                                job.Result.InstallationId, node.Id);
                        }
                        else
                        {
                            logger.LogWarning(
                                "Completed Agent installation {InstallationId} could not be registered; check conflicting model aliases",
                                job.Result.InstallationId);
                        }
                    }
                    catch (DbUpdateException error)
                    {
                        // Concurrent workers may race across Gateway replicas;
                        // never crash or invent a healthy deployment on a conflict.
                        logger.LogWarning(error,
                            "Concurrent or conflicting install finalization {InstallationId} on node {NodeId}",
                            job.Result.InstallationId, node.Id);
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                logger.LogDebug("Timed out reconciling installation jobs on node {NodeId}", node.Id);
            }
            catch (AgentException error)
            {
                logger.LogDebug("Agent {NodeId} is not reachable for install reconciliation: {Error}",
                    node.Id, error.Message);
            }
            catch (HttpRequestException error)
            {
                logger.LogDebug(error, "Agent {NodeId} install reconciliation transport failed", node.Id);
            }
            catch (JsonException error)
            {
                logger.LogWarning(error, "Agent {NodeId} returned invalid install job data", node.Id);
            }
        }
    }

    // Shared by synchronous legacy installation and persistent-download finalization.
    internal static async Task<IResult> RegisterManagedInstallationAsync(
        ManagedModelState state, InstallManagedModelRequest request, DeployableModelDescriptor descriptor,
        ModelCompatibility compatibility, InferenceNode node, GatewayDbContext dbContext,
        HttpContext httpContext, CancellationToken cancellationToken)
    {
        var publicName = string.IsNullOrWhiteSpace(request.PublicName) ? descriptor.Id : request.PublicName.Trim();
        var deployment = await dbContext.Deployments.SingleOrDefaultAsync(
            item => item.NodeId == node.Id && item.ManagedInstallationId == state.InstallationId, cancellationToken);
        // Installation identity wins over the old name in an immutable Agent job after an administrator renames it.
        var model = deployment is not null
            ? await dbContext.Models.SingleAsync(item => item.Id == deployment.ModelId, cancellationToken)
            : await dbContext.Models.SingleOrDefaultAsync(item => item.PublicName == publicName, cancellationToken);
        if (model is null)
        {
            model = new ModelDefinition(publicName, descriptor.ProviderModelName, descriptor.SupportsStreaming, descriptor.SupportsTools, descriptor.Surface);
            dbContext.Models.Add(model);
            await ApplyModelPropertiesAsync(model, descriptor, state, request, httpContext, cancellationToken);
        }
        else if (!string.Equals(model.ProviderModelName, descriptor.ProviderModelName, StringComparison.Ordinal) || model.Surface != descriptor.Surface)
        {
            return Results.Conflict(new { error = "logical_model_name_conflict", publicName, model.ProviderModelName });
        }
        else if (deployment is null && request.Declared is not null)
        {
            await ApplyModelPropertiesAsync(model, descriptor, state, request, httpContext, cancellationToken);
        }
        var newlyRegistered = deployment is null;
        if (deployment is null)
        {
            deployment = new ModelDeployment(node.Id, model.Id);
            dbContext.Deployments.Add(deployment);
        }
        else if (deployment.ModelId != model.Id)
        {
            return Results.Conflict(new { error = "installation_owned_by_another_logical_model" });
        }
        var runtimeAddress = OutboundRuntimeAddress(node, state);
        deployment.ConfigureRuntime(runtimeAddress,
            descriptor.Id == "custom" ? "custom:" + state.Runtime : descriptor.Id, state.InstallationId);
        if (newlyRegistered && IsAgentRuntimeRunnable(state) && node.Enabled &&
            node.Status != LlmProxy.Domain.Nodes.NodeStatus.Draining && runtimeAddress is not null)
        {
            // The Agent finished a real Start/health check. Reconcile routing
            // atomically with deployment registration, just as an explicit Start.
            var trackedNode = await dbContext.Nodes.FindAsync([node.Id], cancellationToken);
            if (trackedNode is not null)
            {
                if (IsOutboundNode(trackedNode))
                    trackedNode.Update(trackedNode.Name, runtimeAddress,
                        trackedNode.Weight, trackedNode.MaxConcurrency);
                trackedNode.RecordHealthSuccess(DateTimeOffset.UtcNow, 0, 1);
            }
            deployment.Enable();
        }
        else if (newlyRegistered) deployment.Disable();
        // Replaying a completed install must not undo a Stop, a rename or an activation barrier.
        AddAudit(dbContext, httpContext, "model.install", "deployment", deployment.Id.ToString(), new
        {
            nodeId = node.Id,
            node.Name,
            catalogModelId = descriptor.Id,
            descriptor.ProviderModelName,
            publicName = model.PublicName,
            state.InstallationId,
            agentStatus = state.Status,
            state.RuntimeBaseAddress,
            compatibilityStatus = compatibility.Status,
            runtime = state.Runtime,
            request.MaxNumSeqs,
            request.MaxModelLen,
            request.KvCacheDtype,
            request.CpuOffloadGiB
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return Results.Ok(new
        {
            deployment,
            model,
            state,
            compatibility
        });
    }

    // Best effort: Hub outages never block, the Agent re-checks before downloading.
    private static async Task<string?> ExplainUnresolvableGgufAsync(HuggingFaceDiscoveryService hub,
        string providerModelName, CancellationToken token)
    {
        var colon = providerModelName.IndexOf(':');
        var repository = colon < 0 ? providerModelName : providerModelName[..colon];
        var tag = colon < 0 ? null : providerModelName[(colon + 1)..];
        if (!HuggingFaceDiscoveryService.ValidRepository(repository)) return null;
        try
        {
            var details = await hub.GgufRepositoryAsync(repository, token);
            return HuggingFaceDiscoveryService.ExplainUnresolvableGguf(details, repository, tag);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public static string? ExplainInvalidCustomRepository(string catalogId, InstallManagedModelRequest request)
    {
        if (catalogId != "custom") return null;
        // llama.cpp supports --hf-repo owner/model without :quant.
        // Its documented default is Q4_K_M, falling back to the first GGUF
        // if Q4_K_M is absent. Offer an explicit file choice in the UI
        // rather than rejecting valid repo identifiers as model-not-found.
        if (request.Runtime != "llama.cpp" && request.ProviderModelName?.Contains(':') == true)
            return "A GGUF :quant tag requires llama.cpp. Choose llama.cpp instead of vLLM, SGLang or AirLLM.";
        return null;
    }

    internal static string SurfaceOf(ModelInstallJob job, string? declarationJson)
    {
        if (DeployableModelCatalog.Find(job.Request.CatalogModelId) is { } curated) return curated.Surface.ToString();
        if (MediaSurfaceOf(job.Request.Runtime) is { } media) return media.ToString();
        try
        {
            var declared = declarationJson is null ? null : JsonSerializer.Deserialize<ModelPropertyResolver.DeclaredProperties>(declarationJson, DeclarationJson);
            if (declared?.Surface is { Length: > 0 } surface) return surface;
        }
        catch (JsonException) { /* An unreadable declaration means the default kind. */ }
        return nameof(LlmProxy.Domain.Models.ModelSurface.OpenAi);
    }

    internal static readonly JsonSerializerOptions DeclarationJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Publishes what the model can do. What the operator declared at install wins; the rest is suggested from the curated
    /// catalog and the repository's own metadata (a slow Hub never blocks registration). Only Chat models carry these.
    /// </summary>
    private static async Task ApplyModelPropertiesAsync(
        ModelDefinition model, DeployableModelDescriptor descriptor, ManagedModelState state,
        InstallManagedModelRequest request, HttpContext httpContext, CancellationToken cancellationToken)
    {
        if (descriptor.Surface == LlmProxy.Domain.Models.ModelSurface.Embedding)
        {
            // Embedding models take text in and return vectors: only the context window is meaningful.
            model.UpdateCapabilities(false, false, false, false,
                request.Declared?.ContextWindow ?? request.MaxModelLen ?? state.MaxModelLen ?? Math.Min(descriptor.ContextTokens, 8192), null);
            return;
        }
        if (descriptor.Surface != LlmProxy.Domain.Models.ModelSurface.OpenAi) return;
        var runtime = string.IsNullOrWhiteSpace(state.Runtime) ? request.Runtime ?? descriptor.Runtime : state.Runtime;
        var inspector = httpContext.RequestServices?.GetService<HuggingFaceRepositoryInspector>();
        ModelFeatureHints.Detected? hints = null;
        if (inspector is not null && descriptor.Id == "custom")
        {
            var reference = HuggingFaceRepositoryReference.Parse(descriptor.ProviderModelName);
            hints = await ReadHintsAsync(inspector, reference, "Unknown", cancellationToken);
        }

        var suggestion = ModelPropertyResolver.Suggest(descriptor.ProviderModelName, runtime, hints,
            request.MaxModelLen ?? state.MaxModelLen, request.MaxNumSeqs ?? state.MaxNumSeqs, request.MaxOutputTokens ?? state.MaxOutputTokens);
        var suggested = suggestion.Properties;
        if (descriptor.Id != "custom")
            suggested = suggested with { Streaming = descriptor.SupportsStreaming && runtime != "airllm", Tools = descriptor.SupportsTools || suggested.Tools };
        var final = ModelPropertyResolver.Apply(suggested, request.Declared);
        model.UpdateCapabilities(final.Streaming, final.Tools, final.Vision, final.Reasoning, final.ContextWindow, final.MaxOutputTokens);
    }

    /// <summary>
    /// Flags the model's kind always needs (embedding models need <c>--embedding</c> and a physical batch large enough for
    /// the longest input), followed by the operator's own arguments, which can repeat nothing already set.
    /// </summary>
    internal static List<string> LaunchArguments(DeployableModelDescriptor descriptor, InstallManagedModelRequest request)
    {
        var args = new List<string>(descriptor.LaunchArguments ?? []);
        if (descriptor.Surface == LlmProxy.Domain.Models.ModelSurface.Embedding && descriptor.Runtime == "llama.cpp")
        {
            // llama.cpp refuses an input longer than the physical batch (default 512 tokens) and splits the context among slots.
            var perSlot = (request.MaxModelLen ?? Math.Min(descriptor.ContextTokens, 8192)) / Math.Max(1, request.MaxNumSeqs ?? 1);
            var batch = Math.Clamp(perSlot, 512, 8192).ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["--batch-size", batch, "--ubatch-size", batch]);
        }
        foreach (var extra in request.ExtraArguments ?? [])
            if (!args.Contains(extra, StringComparer.Ordinal) || !extra.StartsWith("--", StringComparison.Ordinal)) args.Add(extra);
        return args;
    }

    // The Hub lookup is a convenience: a slow or unreachable Hub must never block the form.
    private static async Task<ModelFeatureHints.Detected?> ReadHintsAsync(
        HuggingFaceRepositoryInspector inspector, HuggingFaceRepositoryReference.Reference? reference, string curatedSource, CancellationToken token)
    {
        if (reference is null || !curatedSource.StartsWith("Unknown", StringComparison.Ordinal)) return null;
        try { return (await inspector.InspectAsync(reference.Repository, token)).Detected; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or ArgumentException)
        { return null; }
    }

    /// <summary>The engines whose adapter serves any repository of its family; the engine alone says what kind of model it is.</summary>
    private static LlmProxy.Domain.Models.ModelSurface? MediaSurfaceOf(string? runtime) => runtime switch
    {
        "qwen-tts" => LlmProxy.Domain.Models.ModelSurface.SpeechSynthesis,
        "diffusers" => LlmProxy.Domain.Models.ModelSurface.ImageGeneration,
        "faster-whisper" => LlmProxy.Domain.Models.ModelSurface.AudioTranscription,
        _ => null
    };

    internal static DeployableModelDescriptor? ResolveDescriptor(string catalogId, InstallManagedModelRequest request)
    {
        if (catalogId != "custom") return DeployableModelCatalog.Find(catalogId);
        // Explicit Admin-only unsafe/unknown-hardware opt-in. No arbitrary repository URLs or shell.
        if (!request.Force || string.IsNullOrWhiteSpace(request.PublicName) ||
            request.PublicName.Length > 160 ||
            request.Runtime is not ("vllm" or "sglang" or "llama.cpp" or "airllm" or "faster-whisper" or "qwen-tts" or "diffusers") ||
            string.IsNullOrWhiteSpace(request.ProviderModelName) ||
            !System.Text.RegularExpressions.Regex.IsMatch(request.ProviderModelName,
                @"^[A-Za-z0-9][A-Za-z0-9_.-]{0,98}/[A-Za-z0-9][A-Za-z0-9_.-]{0,98}(:[A-Za-z0-9_.-]{1,50})?$"))
            return null;
        // llama.cpp accepts a bare repo and selects a default quant itself.
        if (request.Runtime != "llama.cpp" && request.ProviderModelName.Contains(':'))
            return null;
        if (MediaSurfaceOf(request.Runtime) is { } media)
            return new DeployableModelDescriptor("custom", request.PublicName, request.ProviderModelName,
                "Custom Hugging Face", "Unverified: review checkpoint license",
                "https://huggingface.co/" + request.ProviderModelName,
                0, 0, "Unverified", 0, 0, 0, 0, 0, request.Runtime == "faster-whisper" ? 0 : 1, 1,
                false, false, ["custom", "unverified"],
                "Resources, license and output quality have not been verified. Test it before routing production traffic.",
                request.Runtime, media);
        // An embedding model is a GGUF served by llama.cpp with --embedding; the kind travels with the install declaration.
        var embedding = string.Equals(request.Declared?.Surface, nameof(LlmProxy.Domain.Models.ModelSurface.Embedding), StringComparison.Ordinal);
        if (embedding && request.Runtime != "llama.cpp") return null;
        return new DeployableModelDescriptor("custom", request.PublicName, request.ProviderModelName,
            "Custom Hugging Face", "Unverified: review checkpoint license",
            "https://huggingface.co/" + request.ProviderModelName.Split(':')[0],
            0, request.MaxModelLen ?? 8192, "Unverified", 0, 0, 0, 0, 0,
            request.Runtime == "llama.cpp" ? 0 : 1, 1,
            false, false, embedding ? ["custom", "unverified", "embeddings"] : ["custom", "unverified"],
            "Resources, streaming, license and safety have not been verified. Use a controlled test before routing production traffic.",
            request.Runtime,
            embedding ? LlmProxy.Domain.Models.ModelSurface.Embedding : LlmProxy.Domain.Models.ModelSurface.OpenAi,
            embedding ? ["--embedding"] : null);
    }

    internal static string? ResolveRuntime(DeployableModelDescriptor descriptor, string? requested)
    {
        var runtime = string.IsNullOrWhiteSpace(requested) ? descriptor.Runtime : requested.Trim();
        if (descriptor.Runtime is "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep")
            return runtime == descriptor.Runtime ? runtime : null;
        if (runtime is "faster-whisper" or "laya" or "kokoro" or "qwen-tts" or "diffusers" or "acestep") return null;
        if (runtime == "llama.cpp")
            return descriptor.Runtime == "llama.cpp" ? runtime : null;
        if (runtime is "vllm" or "sglang" or "airllm")
            return descriptor.Runtime == "llama.cpp" || descriptor.Runtime == "airllm" && runtime != "airllm" ||
                runtime == "airllm" && descriptor.Runtime != "airllm"
                ? null : runtime;
        return null;
    }

    internal static async Task<HardwareInventory?> ReadCachedInventoryAsync(
        GatewayDbContext db, Guid nodeId, CancellationToken token)
    {
        var data = await db.NodeEnrollments.AsNoTracking()
            .Where(x => x.NodeId == nodeId)
            .Select(x => x.HardwareInventoryJson).FirstOrDefaultAsync(token);
        if (string.IsNullOrWhiteSpace(data)) return null;
        try { return JsonSerializer.Deserialize<HardwareInventory>(data, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { return null; }
    }

    internal static bool IsOutboundNode(InferenceNode node) =>
        Uri.TryCreate(node.ManagementBaseAddress, UriKind.Absolute, out var uri) &&
        AgentRelayHub.TryParseNode(uri, out var nodeId) && nodeId == node.Id;

    public static bool IsAgentRuntimeRunnable(ManagedModelState state) =>
        string.Equals(state.Status, "running", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(state.RuntimeBaseAddress) &&
        state.Port is >= 1024 and <= 65535;

    internal static string? OutboundRuntimeAddress(InferenceNode node, ManagedModelState state) =>
        IsOutboundNode(node)
            ? AgentRelayHub.Root(node.Id) + "/runtime/" + state.Port
            : state.RuntimeBaseAddress;

    private static object BuildOverview(
        InferenceNode node,
        HardwareInventory? hardware,
        IReadOnlyList<ManagedModelState> agentModels,
        IReadOnlyList<ModelDeployment> deployments,
        IReadOnlyDictionary<Guid, ModelDefinition> models,
        string? agentError,
        IDeploymentRuntimeMetricsTracker runtimeMetrics,
        bool live = true) =>
        new
        {
            node = new
            {
                node.Id,
                node.Name,
                node.ManagementBaseAddress,
                hasManagementCredential = !string.IsNullOrWhiteSpace(node.ManagementBearerTokenCiphertext)
            },
            agentAvailable = live && hardware is not null,
            inventoryStale = !live && hardware is not null,
            agentError,
            hardware,
            catalog = DeployableModelCatalog.All.Select(item => new
            {
                model = item,
                compatibility = EvaluateCompatibility(item, hardware),
                capabilities = ModelCapabilitiesCatalog.ForSurface(ModelCapabilitiesCatalog.Resolve(item.ProviderModelName, item.Runtime,
                    item.Runtime == "airllm" ? 8192 : null), item.Surface)
            }),
            installations = deployments.Select(deployment =>
            {
                models.TryGetValue(deployment.ModelId, out var logicalModel);
                var agentState = agentModels.FirstOrDefault(item =>
                    string.Equals(item.InstallationId, deployment.ManagedInstallationId, StringComparison.Ordinal));
                var installedRuntime = agentState?.Runtime ??
                    (deployment.CatalogModelId?.StartsWith("custom:", StringComparison.Ordinal) == true
                        ? deployment.CatalogModelId["custom:".Length..]
                        : DeployableModelCatalog.Find(deployment.CatalogModelId ?? "")?.Runtime ?? "vllm");
                var providerName = logicalModel?.ProviderModelName ??
                    agentState?.ProviderModelName ?? "";
                return new
                {
                    deployment.Id,
                    deployment.ModelId,
                    logicalModel = logicalModel?.PublicName,
                    providerModelName = logicalModel?.ProviderModelName,
                    deployment.CatalogModelId,
                    deployment.ManagedInstallationId,
                    deployment.RuntimeBaseAddress,
                    deployment.Enabled,
                    agentStatus = agentState?.Status ?? (deployment.Enabled ? "unknown" : "stopped"),
                    agentState,
                    runtimeMetrics = runtimeMetrics.GetSnapshot(deployment.Id),
                    runtime = installedRuntime,
                    surface = (logicalModel?.Surface ?? LlmProxy.Domain.Models.ModelSurface.OpenAi).ToString(),
                    // What /v1/models/details publishes for this model (declared by the operator).
                    properties = logicalModel is null ? null : new
                    {
                        streaming = logicalModel.SupportsStreaming, tools = logicalModel.SupportsTools,
                        vision = logicalModel.SupportsVision, reasoning = logicalModel.SupportsReasoning,
                        contextWindow = logicalModel.ContextWindowTokens, maxOutputTokens = logicalModel.MaxOutputTokens
                    },
                    capabilities = ModelCapabilitiesCatalog.ForSurface(ModelCapabilitiesCatalog.Resolve(providerName, installedRuntime,
                        agentState?.MaxModelLen, agentState?.MaxOutputTokens), logicalModel?.Surface ?? LlmProxy.Domain.Models.ModelSurface.OpenAi)
                };
            })
        };

    /// <summary>Memory left to the host itself when judging whether another model fits.</summary>
    internal static double HostReserveGiB(double totalGiB) => Math.Max(8d, totalGiB * 0.10d);

    public static ModelCompatibility EvaluateCompatibility(DeployableModelDescriptor model, HardwareInventory? hardware)
    {
        if (hardware is null)
            return new("unknown", "Hardware inventory unavailable.", ["Connect the management agent to calculate fit."], 1);

        var gpus = hardware.Gpus ?? [];
        var gpuCount = gpus.Count;
        var freeGpu = gpus.Sum(gpu => gpu.MemoryFreeGiB);
        var totalGpu = gpus.Sum(gpu => gpu.MemoryTotalGiB);
        var unifiedMemory = gpuCount > 0 && gpus.All(gpu => gpu.MemoryType == "unified");
        var unknownGpuMemory = gpus.Any(gpu => gpu.MemoryType == "unknown");
        var reasons = new List<string>();

        if (gpuCount < model.MinimumGpuCount)
            reasons.Add($"Needs at least {model.MinimumGpuCount} GPU(s); {gpuCount} detected.");

        // DGX Spark / GB10 has physically shared CPU/GPU memory, NOT a second
        // pool of dedicated GPU VRAM. Require the combined model memory budgets
        // from a single available-RAM pool and keep host headroom untouched.
        var hostReserve = HostReserveGiB(hardware.SystemMemoryTotalGiB);
        var sharedBudget = Math.Max(0d, hardware.SystemMemoryAvailableGiB - hostReserve);
        if (unifiedMemory)
        {
            var minimumShared = model.MinimumGpuMemoryGiB + model.MinimumSystemMemoryGiB;
            if (sharedBudget < minimumShared)
                reasons.Add($"Needs about {minimumShared:0.#} GiB combined CPU/GPU unified memory " +
                    $"({model.MinimumSystemMemoryGiB:0.#} RAM + {model.MinimumGpuMemoryGiB:0.#} GPU estimate); " +
                    $"{sharedBudget:0.#} GiB is available after reserving {hostReserve:0.#} GiB for the host.");
        }
        else
        {
            // Unknown GPU memory is not zero VRAM: it cannot be used to prove
            // either sufficient or insufficient GPU capacity.
            if (!unknownGpuMemory && freeGpu < model.MinimumGpuMemoryGiB)
                reasons.Add($"Needs about {model.MinimumGpuMemoryGiB:0.#} GiB free aggregate GPU memory; {freeGpu:0.#} GiB is free ({totalGpu:0.#} GiB total).");
            if (hardware.SystemMemoryAvailableGiB < model.MinimumSystemMemoryGiB)
                reasons.Add($"Needs about {model.MinimumSystemMemoryGiB:0.#} GiB free system RAM; {hardware.SystemMemoryAvailableGiB:0.#} GiB is free.");
        }

        if (hardware.DiskAvailableGiB < model.DiskGiB)
            reasons.Add($"Needs about {model.DiskGiB:0.#} GiB free disk; {hardware.DiskAvailableGiB:0.#} GiB is free.");

        var suggestedTp = Math.Max(1, Math.Min(gpuCount == 0 ? 1 : gpuCount, model.RecommendedGpuCount));
        if (reasons.Count > 0)
            return new("insufficient", "Below one or more minimum planning requirements.", reasons, suggestedTp);

        if (!unifiedMemory && unknownGpuMemory && freeGpu < model.MinimumGpuMemoryGiB)
            return new("unknown", "NVIDIA GPU detected, but available GPU memory could not be measured.",
                ["Inspect the accelerator on the host before installing a model."], suggestedTp);

        if (unifiedMemory)
        {
            var recommendedShared = model.RecommendedGpuMemoryGiB + model.RecommendedSystemMemoryGiB;
            return sharedBudget >= recommendedShared && gpuCount >= model.RecommendedGpuCount
                ? new("fits", $"Unified CPU/GPU RAM budget {sharedBudget:0.#} GiB (after {hostReserve:0.#} GiB host reserve) meets the recommended combined {recommendedShared:0.#} GiB planning estimate. Not dedicated VRAM.", [], suggestedTp)
                : new("tight", $"Unified CPU/GPU RAM budget {sharedBudget:0.#} GiB (after {hostReserve:0.#} GiB host reserve) meets the minimum, but not the recommended combined {recommendedShared:0.#} GiB estimate.", ["Benchmark startup, context length and concurrency on this unified-memory host."], suggestedTp);
        }

        var recommended =
            freeGpu >= model.RecommendedGpuMemoryGiB &&
            hardware.SystemMemoryAvailableGiB >= model.RecommendedSystemMemoryGiB &&
            gpuCount >= model.RecommendedGpuCount;

        return recommended
            ? new("fits", "Observed free resources meet the recommended planning envelope.", [], suggestedTp)
            : new("tight", "Minimum requirements fit, but recommended headroom is not fully available.", ["Benchmark context length and concurrency before production use."], suggestedTp);
    }

    // Agent 400 bodies are {"error": "..."}; relay them as a user-facing validation message.
    private static string? AgentRejection(string agentMessage)
    {
        const string prefix = "Management agent returned HTTP 400: ";
        if (!agentMessage.StartsWith(prefix, StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(agentMessage[prefix.Length..]);
            return document.RootElement.TryGetProperty("error", out var value) ? value.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    internal static async Task<T> SendAgentAsync<T>(
        HttpClient client,
        InferenceNode node,
        UpstreamCredentialProtector protector,
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
            throw new AgentException("Management agent is not configured.");

        using var request = new HttpRequestMessage(method, InferenceEndpoint.Combine(node.ManagementBaseAddress, path));
        protector.ApplyBearer(request, node.ManagementBearerTokenCiphertext);
        if (body is not null) request.Content = JsonContent.Create(body);

        HttpResponseMessage response;
        try { response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (HttpRequestException error) { throw new AgentException("Agent connectivity failed: " + error.Message); }
        catch (IOException error) { throw new AgentException("Agent connectivity failed: " + error.Message); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new AgentException("Agent request timed out."); }
        using (response)
        {
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(cancellationToken);
            if (detail.Length > 1000) detail = detail[..1000];
            throw new AgentException($"Management agent returned HTTP {(int)response.StatusCode}: {detail}", (int)response.StatusCode);
        }

        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return default!;

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken)
                ?? throw new AgentException("Management agent returned an empty response.");
        }
        catch (IOException error)
        {
            throw new AgentException("Agent response stream was interrupted: " + error.Message);
        }
        catch (JsonException)
        {
            throw new AgentException("Agent response was incomplete or invalid JSON. Retry the read after the tunnel reconnects.");
        }
        }
    }

    private static void AddAudit(GatewayDbContext dbContext, HttpContext httpContext, string action, string entityType, string entityId, object details) =>
        AddAudit(dbContext, ManagedModelOperations.Caller.From(httpContext), action, entityType, entityId, details);

    internal static void AddAudit(GatewayDbContext dbContext, ManagedModelOperations.Caller caller, string action, string entityType, string entityId, object details) =>
        dbContext.AuditEvents.Add(new AuditEvent(caller.Actor, action, entityType, entityId, caller.SourceIp, JsonSerializer.Serialize(details)));

    public sealed record ManagedProfileUpdate(int MaxModelLen, int MaxNumSeqs, int? MaxOutputTokens,
        double? GpuMemoryUtilization = null);
    /// <summary>
    /// What the operator asks for in Installed → Capacity. A missing output cap or GPU fraction keeps the current value, so changing
    /// the context never clears a setting this runtime has. <see cref="ApplyNow"/> restarts the model (or starts it) with the
    /// new limits; without it the limits are saved for the next start and the model must be stopped. <see cref="KeepStopped"/>
    /// makes <see cref="ApplyNow"/> leave a stopped model stopped (it only saves), for servers that were not the one being worked on.
    /// </summary>
    public sealed record ManagedLimitsRequest(int MaxModelLen, int MaxNumSeqs, int? MaxOutputTokens,
        double? GpuMemoryUtilization = null, bool ApplyNow = false, bool SyncPublishedContext = false, bool KeepStopped = false);
    public sealed record ConfigureManagementRequest(string? ManagementBaseAddress, string? BearerToken = null, bool ClearBearerToken = false);
    public sealed record HuggingFaceAccessRequest(string? Token);
    public sealed record InstallManagedModelRequest(string? PublicName = null, int? Port = null, bool Force = false,
        IReadOnlyList<string>? ExtraArguments = null, int? MaxNumSeqs = null, int? MaxModelLen = null,
        string? KvCacheDtype = null, double? CpuOffloadGiB = null, string? Runtime = null,
        int? TensorParallelSize = null, string? ProviderModelName = null,
        string? GpuDevices = null, int? MaxOutputTokens = null,
        bool StartAfterInstall = false,
        ModelPropertyResolver.DeclaredProperties? Declared = null);
    public sealed record AgentInstallRequest(string CatalogModelId, string ProviderModelName, int? Port, int TensorParallelSize,
        IReadOnlyList<string> ExtraArguments, string Runtime, int? MaxNumSeqs, int? MaxModelLen,
        string? KvCacheDtype, double? CpuOffloadGiB, string? PublicName = null,
        string? GpuDevices = null, int? MaxOutputTokens = null,
        bool StartAfterInstall = false);
    public sealed record ModelStartJob(Guid Id, string InstallationId, string Status, string Detail,
        string? Error, ManagedModelState? Result, DateTimeOffset CreatedAtUtc,
        DateTimeOffset? CompletedAtUtc = null, bool Restart = false,
        ManagedProfileUpdate? Profile = null, bool RolledBack = false);
    public sealed record ModelInstallJob(Guid Id, AgentInstallRequest Request, string Status, string Stage,
        double? Percent, string Detail, long? CompletedBytes, long? TotalBytes,
        ManagedModelState? Result, string? Error, DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc = null,
        /// <summary>Kind of model the job installs (set by the gateway, not the Agent) so Admin can show it under the right workspace.</summary>
        string? Surface = null);
    public sealed record ModelCompatibility(string Status, string Summary, IReadOnlyList<string> Reasons, int SuggestedTensorParallelSize);
    public sealed record GpuInventory(string Name, double MemoryTotalGiB, double MemoryFreeGiB, string? DriverVersion = null, string? ComputeCapability = null, string MemoryType = "dedicated", double? UtilizationPercent = null, double? TemperatureCelsius = null, double? PowerWatts = null);
    public sealed record HostReadiness(
        bool DockerInstalled, bool DockerDaemonReady, bool NvidiaDriverDetected,
        bool NvidiaToolkitReady, IReadOnlyList<string>? Issues);
    public sealed record HostPrepareResult(bool Success, string Code);
    public sealed record HardwareInventory(
        string Hostname,
        string? OperatingSystem,
        string? Architecture,
        int CpuLogicalCores,
        double SystemMemoryTotalGiB,
        double SystemMemoryAvailableGiB,
        double DiskTotalGiB,
        double DiskAvailableGiB,
        IReadOnlyList<GpuInventory>? Gpus,
        string? Runtime,
        string? RuntimeVersion,
        HostReadiness? Readiness = null,
        double? CpuUtilizationPercent = null);
    public sealed record ManagedModelsResponse(IReadOnlyList<ManagedModelState>? Models);
    public sealed record FamilyProfileView(
        string Id, string Title, string Source, string VerifiedOn,
        IReadOnlyList<string> AppliedArguments, IReadOnlyList<string> OverriddenByOperator,
        string? Requirement, bool Enabled);

    public sealed record ManagedModelState(
        string InstallationId,
        string? CatalogModelId,
        string? ProviderModelName,
        string Status,
        string? RuntimeBaseAddress,
        int? Port = null,
        string? Error = null,
        string Runtime = "vllm",
        int? MaxNumSeqs = null,
        int? MaxModelLen = null,
        string? KvCacheDtype = null,
        double? CpuOffloadGiB = null,
        string? GpuDevices = null, int? MaxOutputTokens = null,
        string? SourceRevision = null,
        double? GpuMemoryUtilization = null,
        string? ModelFile = null,
        FamilyProfileView? FamilyProfile = null,
        bool? DesiredRunning = null,
        string? AutoStart = null,
        string? AutoStartDetail = null);
    internal sealed class AgentException(string message, int? statusCode = null) : Exception(message)
    {
        public int? StatusCode { get; } = statusCode;
    }
}
