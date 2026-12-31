// The in-process server of these tests ends with them; per-call cancellation adds nothing.
#pragma warning disable xUnit1051
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using LlmProxy.Api.Admin;
using LlmProxy.Api.Mcp;
using LlmProxy.Api.Security;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LlmProxy.UnitTests.Api;

public sealed class ManagementAccessPolicyTests
{
    [Fact]
    public void What_no_management_key_can_ever_call_is_exactly_this_list()
    {
        // A new admin route that returns a stored secret or payload belongs here; review it before changing the list.
        var forbidden = EndpointAuthorizationContractTests.AdminRoutes()
            .Where(route => ManagementAccessPolicy.ForbiddenReason(route.Method, route.Pattern) is not null)
            .Select(route => route.Method + " " + ManagementAccessPolicy.Normalize(route.Pattern))
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(new[]
        {
            "GET /api/admin/api-credentials/{id}/secret",
            "GET /api/admin/content-logs",
            "GET /api/admin/content-logs/query",
            "GET /api/admin/content-logs/settings",
            "GET /api/admin/content-logs/summary-settings",
            "GET /api/admin/content-logs/{id}",
            "GET /api/admin/content-logs/{id}/summary",
            "POST /api/admin/api-credentials/{id}/rotate",
            "POST /api/admin/content-logs/retention/run",
            "POST /api/admin/content-logs/{id}/summary",
            "POST /api/admin/management-keys",
            "POST /api/admin/management-keys/{id}/revoke",
            "POST /api/admin/node-enrollment/nodes/{nodeid}/recovery/reveal",
            "POST /api/admin/node-enrollment/nodes/{nodeid}/recovery/rotate",
            "POST /api/admin/nodes/{sourceid}/consolidate-into/{targetid}",
            "PUT /api/admin/content-logs/settings",
            "PUT /api/admin/content-logs/summary-settings"
        }.Order(StringComparer.Ordinal).ToArray(), forbidden);
    }

    [Fact]
    public void A_read_key_changes_nothing_and_a_manage_key_confirms_every_change_that_matters()
    {
        var writes = EndpointAuthorizationContractTests.AdminRoutes().Where(route => route.Method != "GET").ToArray();
        Assert.NotEmpty(writes);
        foreach (var (method, pattern) in writes)
        {
            Assert.NotEqual(ManagementDecision.Allow, ManagementAccessPolicy.Evaluate(method, pattern, "read", confirmed: true));
            if (ManagementAccessPolicy.ForbiddenReason(method, pattern) is null && !ManagementAccessPolicy.IsHarmlessWrite(pattern))
                Assert.Equal(ManagementDecision.NeedsConfirmation, ManagementAccessPolicy.Evaluate(method, pattern, "manage", confirmed: false));
        }
        Assert.Equal(ManagementDecision.NeedsConfirmation, ManagementAccessPolicy.Evaluate("POST", "/api/admin/updates", "manage", false));
        Assert.Contains("No database backup", ManagementAccessPolicy.Effect("POST", "/api/admin/updates"), StringComparison.Ordinal);
    }
}

public sealed class ManagementKeyPipelineTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var database = "management-" + Guid.NewGuid();
        builder.Services.AddDbContext<GatewayDbContext>(options => options.UseInMemoryDatabase(database));
        builder.Services.AddSingleton<ApiKeyHasher>();
        builder.Services.AddSingleton<McpLoopback>();
        builder.Services.AddHttpClient();
        builder.Services.AddHttpClient(McpLoopback.ClientName);
        builder.Services.AddAuthentication("none").AddCookie("none");
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("AdminRead", policy => policy.RequireRole("LlmProxy.Admin", "LlmProxy.Reader"));
            options.AddPolicy("AdminWrite", policy => policy.RequireRole("LlmProxy.Admin"));
        });
        _app = builder.Build();
        _app.UseRouting();
        // Stands in for the Entra sign-in of an administrator.
        _app.Use((context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Test-Admin"))
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("preferred_username", "owner@example.test"), new Claim(ClaimTypes.Role, "LlmProxy.Admin")], "test"));
            return next(context);
        });
        _app.UseMiddleware<ManagementKeyMiddleware>();
        _app.UseAuthorization();
        _app.MapManagementKeyAdminEndpoints(entraEnabled: true);
        _app.MapMcpEndpoints();
        _app.MapGet("/api/admin/models", () => Results.Ok(new[] { "chat" })).RequireAuthorization("AdminRead");
        _app.MapPost("/api/admin/updates", () => Results.Ok(new { queued = true })).RequireAuthorization("AdminWrite");
        _app.MapGet("/api/admin/content-logs", () => Results.Ok("secret prompt")).RequireAuthorization("AdminRead");
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpMethod method, string path, string? key = null,
        object? body = null, bool admin = false, bool confirm = false)
    {
        using var request = new HttpRequestMessage(method, path);
        if (key is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (admin) request.Headers.Add("X-Test-Admin", "1");
        if (confirm) request.Headers.Add(ManagementAccessPolicy.ConfirmHeader, "yes");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') || text.StartsWith('[') ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    private async Task<string> CreateKeyAsync(string access)
    {
        var (status, body) = await SendAsync(HttpMethod.Post, "/api/admin/management-keys", body: new { name = access + " agent", access }, admin: true);
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("secret").GetString()!;
    }

    private async Task<List<string>> AuditAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().AuditEvents
            .OrderBy(item => item.Id).Select(item => item.Actor + " " + item.Action + " " + item.DetailsJson).ToListAsync();
    }

    [Fact]
    public async Task A_key_is_shown_once_stored_as_a_hash_and_stops_working_when_revoked()
    {
        var key = await CreateKeyAsync("read");
        Assert.StartsWith("lpm_", key, StringComparison.Ordinal);

        var (_, list) = await SendAsync(HttpMethod.Get, "/api/admin/management-keys", admin: true);
        Assert.DoesNotContain(key, list.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("keyHash", list.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "/api/admin/models", key)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/admin/models", "lpm_wrong")).Status);

        var id = list[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, $"/api/admin/management-keys/{id}/revoke", admin: true)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/admin/models", key)).Status);
    }

    [Fact]
    public async Task An_expired_key_is_refused()
    {
        var key = await CreateKeyAsync("manage");
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            (await db.ManagementKeys.SingleAsync()).ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "/api/admin/models", key)).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public async Task A_key_cannot_be_created_without_a_bounded_expiry(int days)
    {
        var (status, _) = await SendAsync(HttpMethod.Post, "/api/admin/management-keys",
            body: new { name = "agent", access = "read", expiresInDays = days }, admin: true);

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task No_key_creates_keys_reads_prompts_or_changes_anything_without_the_right_access_and_confirmation()
    {
        var read = await CreateKeyAsync("read");
        var manage = await CreateKeyAsync("manage");

        var (denied, reason) = await SendAsync(HttpMethod.Post, "/api/admin/management-keys", manage,
            new { name = "another", access = "manage" }, confirm: true);
        Assert.Equal(HttpStatusCode.Forbidden, denied);
        Assert.Equal("not_allowed_for_management_keys", reason.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/admin/content-logs", manage)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/API/Admin/Content-Logs", manage)).Status);
        Assert.Equal("read_only_key", (await SendAsync(HttpMethod.Post, "/api/admin/updates", read, confirm: true)).Body.GetProperty("error").GetString());

        var (unconfirmed, ask) = await SendAsync(HttpMethod.Post, "/api/admin/updates", manage);
        Assert.Equal(HttpStatusCode.PreconditionRequired, unconfirmed);
        Assert.Contains("No database backup", ask.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/admin/updates", manage, confirm: true)).Status);

        var audit = await AuditAsync();
        Assert.Contains(audit, line => line.StartsWith("management-key:manage agent management.request ", StringComparison.Ordinal)
            && line.Contains("POST /api/admin/updates", StringComparison.Ordinal));
        Assert.Contains(audit, line => line.StartsWith("management-key:read agent management.request.denied", StringComparison.Ordinal));
        Assert.Contains(audit, line => line.StartsWith("owner@example.test management_key.create", StringComparison.Ordinal));
    }

    private async Task<JsonElement> McpAsync(string key, string method, object? parameters = null)
    {
        var (status, body) = await SendAsync(HttpMethod.Post, "/mcp", key,
            new { jsonrpc = "2.0", id = 1, method, @params = parameters ?? new { } });
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private static string Text(JsonElement answer) => answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

    [Fact]
    public async Task Mcp_needs_a_management_key_and_offers_only_what_the_key_may_do()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Post, "/mcp", body: new { }, admin: true)).Status);
        var read = await CreateKeyAsync("read");
        var manage = await CreateKeyAsync("manage");

        var initialized = await McpAsync(read, "initialize", new { protocolVersion = "2025-06-18" });
        Assert.Equal("2025-06-18", initialized.GetProperty("result").GetProperty("protocolVersion").GetString());
        string[] Names(JsonElement answer) => answer.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!).ToArray();
        Assert.DoesNotContain("admin_write", Names(await McpAsync(read, "tools/list")));
        Assert.Contains("admin_write", Names(await McpAsync(manage, "tools/list")));

        var listed = Text(await McpAsync(manage, "tools/call", new { name = "list_operations", arguments = new { } }));
        Assert.Contains("POST /api/admin/updates | needs confirm", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("content-logs", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("admin/updates", Text(await McpAsync(read, "tools/call", new { name = "list_operations", arguments = new { } })), StringComparison.Ordinal);

        var write = await McpAsync(read, "tools/call", new { name = "admin_write", arguments = new { method = "POST", path = "/api/admin/updates", confirm = true } });
        Assert.True(write.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task Mcp_tools_go_through_the_same_checks_as_the_api()
    {
        var manage = await CreateKeyAsync("manage");
        async Task<string> Call(string tool, object arguments) => Text(await McpAsync(manage, "tools/call", new { name = tool, arguments }));

        Assert.StartsWith("HTTP 200", await Call("admin_read", new { path = "/api/admin/models" }), StringComparison.Ordinal);
        Assert.StartsWith("HTTP 403", await Call("admin_read", new { path = "/api/admin/content-logs" }), StringComparison.Ordinal);
        Assert.StartsWith("HTTP 428", await Call("admin_write", new { method = "POST", path = "/api/admin/updates" }), StringComparison.Ordinal);
        Assert.StartsWith("HTTP 200", await Call("admin_write", new { method = "POST", path = "/api/admin/updates", confirm = true }), StringComparison.Ordinal);
        foreach (var path in new[] { "/api/me", "/api/admin/../me", "/api/admin/%2e%2e/me", "http://evil.test/api/admin/models", "//evil.test/api/admin/models", "/api/admin/models?x=1" })
            Assert.StartsWith("path must be", await Call("admin_read", new { path }), StringComparison.Ordinal);
    }
}
