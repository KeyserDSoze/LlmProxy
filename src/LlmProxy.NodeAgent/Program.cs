using LlmProxy.NodeAgent;

var builder = WebApplication.CreateBuilder(args);
var options = NodeAgentOptions.From(builder.Configuration);

if (builder.Environment.IsProduction() && string.IsNullOrWhiteSpace(options.BearerToken))
{
    throw new InvalidOperationException("NodeAgent:BearerToken is required in Production.");
}

Directory.CreateDirectory(options.DataDirectory);
Directory.CreateDirectory(options.ModelCacheDirectory);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<ProcessRunner>();
builder.Services.AddSingleton<HardwareInventoryReader>();
builder.Services.AddSingleton<NodeResourceDiagnostics>();
builder.Services.AddSingleton<HostWorkloadService>();
builder.Services.AddSingleton<GpuRuntimeSafety>();
builder.Services.AddSingleton<NodeHostPreparer>();
builder.Services.AddSingleton<ManagedModelRegistry>();
builder.Services.AddSingleton<HuggingFaceCredentialStore>();
builder.Services.AddSingleton<GgufModelStore>();
builder.Services.AddSingleton<DockerModelRuntimeManager>();
builder.Services.AddSingleton<ModelInstallJobManager>();
builder.Services.AddSingleton<ModelStartJobManager>();
builder.Services.AddSingleton<RuntimeEngineService>();
builder.Services.AddSingleton<RuntimeEngineJobManager>();
builder.Services.AddSingleton<BootstrapTracker>();
builder.Services.AddHostedService<ManagedModelBootstrapWorker>();
builder.Services.AddHttpClient("gateway", client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHostedService<ManagedRuntimeRestartGuard>();
builder.Services.AddHostedService<OutboundNodeConnectionWorker>();
builder.Services.AddHostedService<OutboundAgentRelayWorker>();
builder.Services.AddHttpClient("relay-local", client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("runtime-health", client => client.Timeout = TimeSpan.FromSeconds(5));
// Multi-GB GGUF transfers: GgufModelStore applies its own request and stall timeouts.
builder.Services.AddHttpClient("huggingface", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
    client.DefaultRequestHeaders.UserAgent.TryParseAdd("llmproxy-node-agent/" + NodeAgentVersion.Current);
});

var app = builder.Build();
app.UseMiddleware<BearerTokenMiddleware>();

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "llmproxy-node-agent", version = NodeAgentVersion.Current }));
app.MapGet("/v1/system", async (HardwareInventoryReader inventory, CancellationToken cancellationToken) =>
    Results.Ok(await inventory.ReadAsync(cancellationToken)));
app.MapPost("/v1/system/prepare", async (NodeHostPreparer preparer, CancellationToken token) =>
    Results.Ok(await preparer.RunAsync(token)));
app.MapGet("/v1/system/resources", async (NodeResourceDiagnostics diagnostics, CancellationToken token) =>
    Results.Ok(await diagnostics.ReadAsync(token)));
app.MapGet("/v1/models", async (DockerModelRuntimeManager manager, BootstrapTracker bootstrap, CancellationToken cancellationToken) =>
    Results.Ok(bootstrap.Annotate(await manager.ListAsync(cancellationToken))));
// Programs and containers LlmProxy did not start: list, stop (optionally not at boot), bring back.
app.MapGet("/v1/host/workloads", async (HostWorkloadService workloads, CancellationToken token) => Results.Ok(await workloads.ListAsync(token)));
app.MapPost("/v1/host/workloads/stop", (HostWorkloadStopRequest request, HostWorkloadService workloads, CancellationToken token) =>
    Run(() => workloads.StopAsync(request.Key, request.DisableAtBoot, token)));
app.MapPost("/v1/host/workloads/restore", (HostWorkloadRestoreRequest request, HostWorkloadService workloads, CancellationToken token) =>
    Run(() => workloads.RestoreAsync(request.Key, token)));
// Write-only: the token is never returned, only whether and for which account it is configured.
app.MapGet("/v1/settings/huggingface", (HuggingFaceCredentialStore store) => Results.Ok(store.Status()));
app.MapPut("/v1/settings/huggingface", async (HuggingFaceTokenRequest request, HuggingFaceCredentialStore store,
    CancellationToken cancellationToken) =>
{
    try { return Results.Ok(await store.SetAsync(request.Token, cancellationToken)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
});
app.MapDelete("/v1/settings/huggingface", async (HuggingFaceCredentialStore store, CancellationToken cancellationToken) =>
    Results.Ok(await store.ClearAsync(cancellationToken)));
// Serving engines (Docker images): inventory, install/update jobs, removal.
app.MapGet("/v1/runtime-engines", async (RuntimeEngineService engines, CancellationToken token) => Results.Ok(await engines.ListAsync(token)));
app.MapPost("/v1/runtime-engines/check-updates", async (RuntimeEngineService engines, CancellationToken token) => Results.Ok(await engines.CheckUpdatesAsync(token)));
app.MapGet("/v1/runtime-engines/jobs", (RuntimeEngineJobManager jobs) => Results.Ok(jobs.List()));
app.MapPost("/v1/runtime-engines/{engineId}/jobs", (string engineId, RuntimeEngineJobRequest request, RuntimeEngineJobManager jobs) =>
{
    try { return Results.Accepted(value: jobs.Enqueue(engineId, request.Action)); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
});
app.MapDelete("/v1/runtime-engines/jobs/{jobId:guid}", (Guid jobId, RuntimeEngineJobManager jobs) =>
    jobs.Cancel(jobId) ? Results.Ok(new { cancelled = true }) : Results.NotFound());
app.MapDelete("/v1/runtime-engines/{engineId}", async (string engineId, RuntimeEngineService engines, CancellationToken token) =>
{
    try { return Results.Ok(new { message = await engines.RemoveAsync(engineId, token) }); }
    catch (KeyNotFoundException error) { return Results.NotFound(new { error = error.Message }); }
    catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
});
app.MapGet("/v1/models/install-jobs", (ModelInstallJobManager jobs) => Results.Ok(jobs.List()));
app.MapGet("/v1/models/start-jobs", (ModelStartJobManager jobs) => Results.Ok(jobs.List()));
app.MapPost("/v1/models/{installationId}/restart-jobs", async (string installationId, ModelStartJobManager jobs,
    DockerModelRuntimeManager manager, ModelStartJobRequest? request, CancellationToken token) =>
{
    try
    {
        // A value the model cannot take is refused here, before anything is stopped.
        if (request?.Profile is { } profile) await manager.ValidateLimitsAsync(installationId, profile, token);
        return Results.Accepted(value: jobs.Enqueue(installationId, restart: true, jobId: request?.JobId, profile: request?.Profile));
    }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
    catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
});
app.MapPost("/v1/models/{installationId}/start-jobs", async (string installationId, ModelStartJobManager jobs,
    DockerModelRuntimeManager manager, ModelStartJobRequest? request, CancellationToken token) =>
{
    try
    {
        if (request?.Profile is { } profile) await manager.ValidateLimitsAsync(installationId, profile, token);
        return Results.Accepted(value: jobs.Enqueue(installationId, jobId: request?.JobId, profile: request?.Profile));
    }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
app.MapDelete("/v1/models/start-jobs/{jobId:guid}", (Guid jobId, ModelStartJobManager jobs) =>
    jobs.Cancel(jobId) ? Results.Ok(new { cancelRequested = true }) : Results.NotFound());
app.MapGet("/v1/models/install-jobs/{id:guid}", (Guid id, ModelInstallJobManager jobs) =>
    jobs.Get(id) is { } job ? Results.Ok(job) : Results.NotFound());
app.MapPost("/v1/models/install-jobs", (InstallRequest request, ModelInstallJobManager jobs) =>
{
    try { return Results.Accepted(value: jobs.Enqueue(request)); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
    catch (InvalidOperationException ex) { return Results.Conflict(new { error = ex.Message }); }
});
app.MapDelete("/v1/models/install-jobs/{id:guid}", (Guid id, ModelInstallJobManager jobs) =>
    jobs.Cancel(id) ? Results.Accepted() : Results.NotFound());
app.MapPost("/v1/models/install", async (InstallRequest request, DockerModelRuntimeManager manager, CancellationToken cancellationToken) =>
{
    try { return Results.Ok(await manager.InstallAsync(request, cancellationToken)); }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
    catch (InvalidOperationException exception) { return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway); }
});
app.MapPost("/v1/models/{installationId}/start", async (string installationId, DockerModelRuntimeManager manager, CancellationToken cancellationToken) =>
{
    try { return Results.Ok(await manager.StartAsync(installationId, cancellationToken)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (Exception exception) when (exception is InvalidOperationException or TimeoutException or OperationCanceledException)
    { return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway); }
});
app.MapPut("/v1/models/{installationId}/configuration", async (
    string installationId, ManagedProfileUpdate profile,
    DockerModelRuntimeManager manager, CancellationToken cancellationToken) =>
{
    try { return Results.Ok(await manager.ConfigureAsync(installationId, profile, cancellationToken)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
    catch (InvalidOperationException exception) { return Results.Conflict(new { error = exception.Message }); }
});
app.MapPost("/v1/models/{installationId}/stop", async (string installationId, DockerModelRuntimeManager manager, ModelStartJobManager jobs, CancellationToken cancellationToken) =>
{
    jobs.CancelInstallation(installationId);
    try { return Results.Ok(await manager.StopAsync(installationId, cancellationToken)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
    { return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway); }
});
app.MapPost("/v1/models/{installationId}/force-stop", async (string installationId, DockerModelRuntimeManager manager, ModelStartJobManager jobs, CancellationToken cancellationToken) =>
{
    jobs.CancelInstallation(installationId);
    try { return Results.Ok(await manager.StopAsync(installationId, cancellationToken, force: true)); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
    { return Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway); }
});
app.MapDelete("/v1/models/{installationId}", async (string installationId, DockerModelRuntimeManager manager, CancellationToken cancellationToken) =>
{
    try { await manager.RemoveAsync(installationId, cancellationToken); return Results.NoContent(); }
    catch (KeyNotFoundException) { return Results.NotFound(); }
    catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
    { return Results.Conflict(new { error = error.Message }); }
});

app.Run();

static async Task<IResult> Run(Func<Task<HostWorkloadResult>> work)
{
    try { return Results.Ok(await work()); }
    catch (KeyNotFoundException error) { return Results.NotFound(new { error = error.Message }); }
    catch (Exception error) when (error is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
    { return Results.Conflict(new { error = error.Message }); }
}
