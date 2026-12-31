using System.Text.Json.Serialization;
using LlmProxy.Api;
using Microsoft.AspNetCore.DataProtection;
using LlmProxy.Api.Admin;
using LlmProxy.Api.AgentConnectivity;
using LlmProxy.Api.Identity;
using LlmProxy.Api.Observability;
using LlmProxy.Api.Multimodal;
using LlmProxy.Api.OpenAi;
using LlmProxy.Api.Product;
using LlmProxy.Api.Security;
using LlmProxy.Api.SystemOne;
using LlmProxy.Application.Abstractions;
using LlmProxy.Application.Governance;
using LlmProxy.Application.Routing;
using LlmProxy.Application.Security;
using LlmProxy.Domain.Routing;
using LlmProxy.Infrastructure.Governance;
using LlmProxy.Infrastructure.Health;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Retention;
using LlmProxy.Infrastructure.Routing;
using LlmProxy.Infrastructure.Runtime;
using LlmProxy.Infrastructure.Security;
using LlmProxy.Infrastructure.Telemetry;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Identity.Web;

var builder = WebApplication.CreateBuilder(args);
var entraEnabled = builder.Configuration.GetValue<bool>("EntraId:Enabled");
var reverseProxyEnabled = builder.Configuration.GetValue<bool>("ReverseProxy:Enabled");
var redisEnabled = builder.Configuration.GetValue<bool>("Redis:Enabled");
var configuredRoutingStrategy = ParseRoutingStrategy(builder.Configuration["Routing:Strategy"]);
var systemOneTimeoutSeconds = Math.Clamp(builder.Configuration.GetValue<int?>("SystemOne:TimeoutSeconds") ?? 30, 1, 300);

builder.AddLlmProxyOpenTelemetry();

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ReleaseDiscoveryService>();
builder.Services.AddSingleton<HuggingFaceDiscoveryService>();
builder.Services.AddSingleton<HuggingFacePopularService>();
builder.Services.AddSingleton<HuggingFaceRepositoryInspector>();
builder.Services.AddSingleton<AgentRelayHub>();
builder.Services.AddTransient<AgentRelayHttpHandler>();
builder.Services.AddSingleton<UpdateAgentClient>();
builder.Services.AddHostedService<ProductAutoUpdateWorker>();
builder.Services.AddHostedService<InferenceBenchmarkWorker>();
builder.Services.AddHostedService<ManagedInstallFinalizationWorker>();
builder.Services.AddHostedService<ManagedRoutingRecoveryWorker>();
builder.Services.AddHostedService<NodeAgentUpgradeMaintenanceWorker>();
builder.Services.AddHostedService<RuntimeEngineUpdateWorker>();

builder.Services.AddSingleton<IApiCredentialCache, InMemoryApiCredentialCache>();
builder.Services.AddSingleton<CorsPolicyState>();
builder.Services.AddHostedService<CorsSettingsRefreshWorker>();
builder.Services.AddSingleton<IRouteCatalog, InMemoryRouteCatalog>();
builder.Services.AddSingleton<IDeploymentCatalog>(services => services.GetRequiredService<IRouteCatalog>());
builder.Services.AddSingleton<InMemoryRateLimitCounterStore>();
builder.Services.AddSingleton<InMemoryOutputTokenBudgetStore>();
builder.Services.AddSingleton<InMemoryRequestLoadTracker>();
builder.Services.AddSingleton<IRequestLoadTracker>(services => services.GetRequiredService<InMemoryRequestLoadTracker>());

if (redisEnabled)
{
    builder.Services.AddSingleton<RedisCoordinationConnection>();
    builder.Services.AddSingleton<RedisAgentRelayBridge>();
    builder.Services.AddHostedService(services => services.GetRequiredService<RedisAgentRelayBridge>());
    builder.Services.AddSingleton<RedisNodeMaintenanceCoordinator>();
    builder.Services.AddSingleton<INodeMaintenanceCoordinator>(services => services.GetRequiredService<RedisNodeMaintenanceCoordinator>());
    builder.Services.AddSingleton<IRateLimitCounterStore, RedisRateLimitCounterStore>();
    builder.Services.AddSingleton<IOutputTokenBudgetStore, RedisOutputTokenBudgetStore>();
    builder.Services.AddSingleton<IRequestCapacityGate, RedisRequestCapacityGate>();
    builder.Services.AddSingleton<RedisRuntimeStateCoordinator>();
    builder.Services.AddSingleton<IRuntimeStateEventSink>(services => services.GetRequiredService<RedisRuntimeStateCoordinator>());
    builder.Services.AddSingleton<IRuntimeStateTransportPublisher, RedisRuntimeStateTransportPublisher>();
    builder.Services.AddSingleton<IRuntimeStateDurablePublisher, RuntimeStateOutboxPublisher>();
    builder.Services.AddSingleton<RuntimeStateOutboxSaveChangesInterceptor>();
    builder.Services.AddHostedService(services => services.GetRequiredService<RedisRuntimeStateCoordinator>());
    builder.Services.AddHostedService<RuntimeStateOutboxWorker>();
}
else
{
    builder.Services.AddSingleton<LocalNodeMaintenanceCoordinator>();
    builder.Services.AddSingleton<INodeMaintenanceCoordinator>(services => services.GetRequiredService<LocalNodeMaintenanceCoordinator>());
    builder.Services.AddSingleton<IRateLimitCounterStore>(services => services.GetRequiredService<InMemoryRateLimitCounterStore>());
    builder.Services.AddSingleton<IOutputTokenBudgetStore>(services => services.GetRequiredService<InMemoryOutputTokenBudgetStore>());
    builder.Services.AddSingleton<IRequestCapacityGate, LocalRequestCapacityGate>();
    builder.Services.AddSingleton<IRuntimeStateEventSink, NullRuntimeStateEventSink>();
}

builder.Services.AddSingleton<RequestRateLimiter>();
builder.Services.AddSingleton<OutputTokenBudgetLimiter>();
builder.Services.AddSingleton<ApiCredentialCacheSaveChangesInterceptor>();
builder.Services.AddSingleton<RouteCatalogSaveChangesInterceptor>();
builder.Services.AddSingleton<RateLimitPolicyRuntimeStateInterceptor>();
builder.Services.AddDbContext<GatewayDbContext>((services, options) =>
{
    options
        .UseNpgsql(builder.Configuration.GetConnectionString("Postgres"))
        .AddInterceptors(
            services.GetRequiredService<ApiCredentialCacheSaveChangesInterceptor>(),
            services.GetRequiredService<RouteCatalogSaveChangesInterceptor>(),
            services.GetRequiredService<RateLimitPolicyRuntimeStateInterceptor>());

    if (redisEnabled)
    {
        options.AddInterceptors(services.GetRequiredService<RuntimeStateOutboxSaveChangesInterceptor>());
    }
});

builder.Services.AddSingleton<ApiKeyHasher>();
builder.Services.AddSingleton<UpstreamCredentialProtector>();
builder.Services.AddSingleton<SensitiveDataProtector>();
builder.Services.AddScoped<DatabaseBootstrapper>();
builder.Services.AddScoped<DataRetentionService>();
builder.Services.AddHostedService<DataRetentionWorker>();
builder.Services.AddScoped<ContentLogRetentionService>();
builder.Services.AddHostedService<ContentLogRetentionWorker>();
builder.Services.AddSingleton<LlmProxy.Api.Jobs.AsyncJobService>();
builder.Services.AddHostedService<LlmProxy.Api.Jobs.AsyncJobMaintenanceWorker>();
builder.Services.AddSingleton<IDeploymentPerformanceTracker, InMemoryDeploymentPerformanceTracker>();
builder.Services.AddSingleton<INodeRuntimeMetricsTracker, VllmRuntimeMetricsTracker>();
builder.Services.AddSingleton<IDeploymentRuntimeMetricsTracker, DeploymentRuntimeMetricsTracker>();
builder.Services.AddSingleton<INodeHardwareMetricsTracker, NodeHardwareMetricsTracker>();
builder.Services.AddSingleton(new RoutingStrategyState(configuredRoutingStrategy));
builder.Services.AddSingleton(new RoutingTuningState(RoutingTuningSettings.Default));
builder.Services.AddSingleton<IRouteSelector, DynamicRouteSelector>();
builder.Services.AddScoped<RoutingService>();
builder.Services.AddScoped<MetricsSummaryReader>();
builder.Services.AddScoped<UsageReportingReader>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<BufferedRequestMetricsSink>();
builder.Services.AddSingleton<IRequestMetricsSink, HttpContextRequestMetricsSink>();
builder.Services.AddHostedService(services => services.GetRequiredService<BufferedRequestMetricsSink>());

builder.Services.AddSingleton<BufferedInferenceContentLogSink>();
builder.Services.AddSingleton<IInferenceContentLogSink>(services => services.GetRequiredService<BufferedInferenceContentLogSink>());
builder.Services.AddHostedService(services => services.GetRequiredService<BufferedInferenceContentLogSink>());

builder.Services.AddSingleton<BufferedCredentialUsageSink>();
builder.Services.AddSingleton<ICredentialUsageSink>(services => services.GetRequiredService<BufferedCredentialUsageSink>());
builder.Services.AddHostedService(services => services.GetRequiredService<BufferedCredentialUsageSink>());

builder.Services.AddHttpClient("vllm", client => client.Timeout = Timeout.InfiniteTimeSpan).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("health", client => client.Timeout = TimeSpan.FromSeconds(3)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("probe", client => client.Timeout = TimeSpan.FromSeconds(5)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("maintenance", client => client.Timeout = TimeSpan.FromSeconds(30)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("runtime-metrics", client => client.Timeout = TimeSpan.FromSeconds(3)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("hardware-metrics", client => client.Timeout = TimeSpan.FromSeconds(3)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("node-management", client => client.Timeout = TimeSpan.FromMinutes(30)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("huggingface-hub", client =>
{
    client.Timeout = TimeSpan.FromSeconds(12);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LlmProxy-ModelDiscovery/1.0");
    client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
});
builder.Services.AddHttpClient("github-releases", client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("LlmProxy-ReleaseDiscovery/1.0");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
});
builder.Services.AddSingleton(RequestBodyLimit.From(builder.Configuration));
// The Admin sign-in cookie is protected with Data Protection keys. They live in PostgreSQL (encrypted), not in the
// container, so an update or restart keeps everyone signed in and every replica shares the same keys.
builder.Services.AddDataProtection().SetApplicationName("LlmProxy");
builder.Services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
    .Configure<IServiceProvider>((options, services) => options.XmlRepository = new DatabaseDataProtectionRepository(
        services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<SensitiveDataProtector>(),
        services.GetRequiredService<ILogger<DatabaseDataProtectionRepository>>()));
builder.Services.AddSingleton<AdminOperationService>();
builder.Services.AddSingleton<LlmProxy.Api.Mcp.McpLoopback>();
builder.Services.AddHttpClient(LlmProxy.Api.Mcp.McpLoopback.ClientName, client => client.Timeout = TimeSpan.FromMinutes(10))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });
builder.Services.AddHttpClient("update-agent", client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("system-one", client => client.Timeout = TimeSpan.FromSeconds(systemOneTimeoutSeconds)).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHttpClient("multimodal", client => client.Timeout = Timeout.InfiniteTimeSpan).AddHttpMessageHandler<AgentRelayHttpHandler>();
builder.Services.AddHostedService<NodeHealthMonitor>();
builder.Services.AddHostedService<VllmRuntimeMetricsCollector>();
builder.Services.AddHostedService<DeploymentRuntimeMetricsCollector>();
builder.Services.AddHostedService<NodeHardwareMetricsCollector>();

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminRead", policy => policy.RequireRole("LlmProxy.Admin", "LlmProxy.Reader"));
    options.AddPolicy("AdminWrite", policy => policy.RequireRole("LlmProxy.Admin"));
    options.AddPolicy("SelfService", policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.AddRequirements(new PlatformUserAccessRequirement());
    });
});
builder.Services.AddScoped<IAuthorizationHandler, PlatformUserAccessAuthorizationHandler>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(NodeEnrollmentEndpoints.BootstrapRateLimitPolicy, httpContext =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, ApiAuthorizationMiddlewareResultHandler>();

if (reverseProxyEnabled)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor |
            ForwardedHeaders.XForwardedProto |
            ForwardedHeaders.XForwardedHost;
        options.ForwardLimit = 1;

        // The production listener is loopback-only when Cloudflare Tunnel is enabled.
        // cloudflared has a dynamic container address, so trust exactly one direct proxy hop.
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

if (entraEnabled)
{
    builder.Services.AddTransient<IClaimsTransformation, ConfiguredSuperAdminClaimsTransformation>();
    builder.Services
        .AddAuthentication(OpenIdConnectDefaults.AuthenticationScheme)
        .AddMicrosoftIdentityWebApp(builder.Configuration.GetSection("EntraId"));
}

var app = builder.Build();

if (app.Environment.IsProduction() && !entraEnabled)
{
    throw new InvalidOperationException("EntraId:Enabled must be true in Production.");
}

if (entraEnabled)
{
    // A multi-tenant authority ("common", "organizations", "consumers") would let any Microsoft account sign in,
    // which breaks the assumption behind the administrator allow-list and the user registry.
    var entraTenant = builder.Configuration["EntraId:TenantId"]?.Trim();
    if (string.IsNullOrEmpty(entraTenant) ||
        entraTenant.ToLowerInvariant() is "common" or "organizations" or "consumers")
    {
        throw new InvalidOperationException(
            "EntraId:TenantId must name your own tenant (a GUID or tenant domain), not a multi-tenant authority.");
    }

    if (ConfiguredSuperAdminClaimsTransformation.ParseEntries(builder.Configuration["EntraId:SuperAdmins"])
            .Any(entry => !entry.StartsWith("oid:", StringComparison.OrdinalIgnoreCase)))
    {
        app.Logger.LogWarning(
            "EntraId:SuperAdmins contains name or e-mail entries. Those claims can be edited by users in some tenants; " +
            "prefer 'oid:<object id>' entries.");
    }
}

using (var scope = app.Services.CreateScope())
{
    var bootstrapper = scope.ServiceProvider.GetRequiredService<DatabaseBootstrapper>();
    await bootstrapper.InitializeAsync();
    await CorsAdminEndpoints.LoadAsync(
        scope.ServiceProvider.GetRequiredService<GatewayDbContext>(),
        app.Services.GetRequiredService<CorsPolicyState>(), CancellationToken.None);
}

if (reverseProxyEnabled)
{
    app.UseForwardedHeaders();
}

app.UseStaticFiles();
app.UseMiddleware<InferencePathNormalizationMiddleware>();
app.UseMiddleware<TraceCorrelationMiddleware>();
app.UseMiddleware<AdminErrorStatusMiddleware>();
app.UseMiddleware<LlmProxy.Api.Product.ReleaseListUnavailableMiddleware>();
app.UseMiddleware<InferenceCorsMiddleware>();

if (entraEnabled)
{
    app.UseAuthentication();
}

app.UseRateLimiter();
app.UseMiddleware<ManagementKeyMiddleware>();
app.UseAuthorization();
app.UseMiddleware<InferenceApiKeyMiddleware>();
app.UseMiddleware<RequestBodyLimitMiddleware>();
app.UseMiddleware<LlmProxy.Api.Jobs.AsyncJobMiddleware>();
app.UseMiddleware<InferenceContentLoggingMiddleware>();
app.UseMiddleware<OutputTokenBudgetMiddleware>();

app.MapGet("/healthz", (RoutingStrategyState strategyState) => Results.Ok(new
{
    status = "ok",
    service = "llmproxy",
    version = ProductReleaseCatalog.GetInfo().Version,
    routingStrategy = strategyState.Current,
    utc = DateTimeOffset.UtcNow
}));

app.MapGet("/readyz", async (GatewayDbContext dbContext, CancellationToken cancellationToken) =>
    await dbContext.Database.CanConnectAsync(cancellationToken)
        ? Results.Ok(new { status = "ready" })
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

// Actively detect stale half-open Agent tunnels after WAN/Cloudflare outages.
// Without a Pong deadline an unplugged server may remain falsely "connected".
app.UseWebSockets(new WebSocketOptions
{
    // The public Cloudflare path has exhibited ~10 s WebSocket lifetimes.
    // Emit RFC 6455 Ping/Pong traffic before an aggressive intermediary idle
    // timeout, while still detecting half-open connections via a Pong deadline.
    KeepAliveInterval = TimeSpan.FromSeconds(5),
    KeepAliveTimeout = TimeSpan.FromSeconds(15)
});
((IEndpointRouteBuilder)app).MapGatewayEndpoints(entraEnabled);

if (entraEnabled)
{
    app.MapGet("/auth/login", () => Results.Challenge(
        new AuthenticationProperties { RedirectUri = "/admin/" },
        [OpenIdConnectDefaults.AuthenticationScheme]));

    app.MapGet("/auth/user-login", () => Results.Challenge(
        new AuthenticationProperties { RedirectUri = "/admin/me" },
        [OpenIdConnectDefaults.AuthenticationScheme]));

    app.MapGet("/auth/logout", () => Results.SignOut(
        new AuthenticationProperties { RedirectUri = "/" },
        [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]));
}

app.MapGet("/", () => Results.Redirect("/admin/"));

if (entraEnabled)
{
    // Make authentication a top-level browser navigation instead of an XHR/OIDC redirect.
    // The latter is blocked by browsers as a cross-origin fetch and surfaces as "Failed to fetch".
    app.MapFallbackToFile("/admin/me", "admin/index.html").RequireAuthorization("SelfService");
    app.MapFallbackToFile("/admin/{*path:nonfile}", "admin/index.html").RequireAuthorization("AdminRead");
}
else
{
    app.MapFallbackToFile("/admin/{*path:nonfile}", "admin/index.html");
}

app.Run();

static RoutingStrategy ParseRoutingStrategy(string? value)
{
    var raw = string.IsNullOrWhiteSpace(value) ? nameof(RoutingStrategy.WeightedLeastLoaded) : value.Trim();
    return Enum.TryParse<RoutingStrategy>(raw, ignoreCase: true, out var strategy) && Enum.IsDefined(strategy)
        ? strategy
        : throw new InvalidOperationException($"Unsupported Routing:Strategy '{raw}'. Supported values: {string.Join(", ", Enum.GetNames<RoutingStrategy>())}.");
}
