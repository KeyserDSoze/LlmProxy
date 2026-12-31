using System.Text.Json;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Admin;

/// <summary>
/// What runs on a server without LlmProxy having started it, and the means to stop it, keep it from starting at boot and
/// bring it back. The Agent decides what exists and what is protected; the gateway authorizes and audits.
/// </summary>
public static class HostWorkloadAdminEndpoints
{
    public sealed record StopRequest(string Key, bool DisableAtBoot = false);
    public sealed record RestoreRequest(string Key);

    internal sealed record Port(string Address, [property: System.Text.Json.Serialization.JsonPropertyName("port")] int Number, bool Network);
    internal sealed record Workload(string Key, string Kind, string Name, string? Programs, string? User, double MemoryGiB,
        bool? StartsAtBoot, IReadOnlyList<Port> Ports, string? Protected);
    internal sealed record Stopped(string Key, string Kind, string Name, string? User, bool DisabledAtBoot, DateTimeOffset StoppedAtUtc);
    internal sealed record Listing(IReadOnlyList<Workload> Workloads, IReadOnlyList<Stopped> Stopped);
    internal sealed record Outcome(string Message);

    public static IEndpointRouteBuilder MapHostWorkloadAdminEndpoints(this IEndpointRouteBuilder endpoints, bool entraEnabled)
    {
        var group = endpoints.MapGroup("/api/admin/host-workloads");
        if (entraEnabled) group.RequireAuthorization("AdminRead");

        group.MapGet("/nodes/{id:guid}", async (Guid id, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, CancellationToken token) =>
        {
            var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
            if (node is null) return Results.NotFound();
            object Unavailable(string message) => new { supported = false, message, workloads = Array.Empty<Workload>(), stopped = Array.Empty<Stopped>() };
            if (string.IsNullOrWhiteSpace(node.ManagementBaseAddress)) return Results.Ok(Unavailable("This server has no management Agent."));
            try
            {
                var listing = await NodeModelManagementEndpoints.SendAgentAsync<Listing>(factory.CreateClient("node-management"),
                    node, protector, HttpMethod.Get, "/v1/host/workloads", null, token);
                return Results.Ok(new { supported = true, message = (string?)null, workloads = listing.Workloads, stopped = listing.Stopped });
            }
            catch (NodeModelManagementEndpoints.AgentException error)
            {
                return Results.Ok(Unavailable(error.StatusCode == StatusCodes.Status404NotFound
                    ? "Update this server's Agent to see ports and to stop programs from here." : error.Message));
            }
        });

        var stop = group.MapPost("/nodes/{id:guid}/stop", (Guid id, StopRequest request, GatewayDbContext db, IHttpClientFactory factory,
            UpstreamCredentialProtector protector, HttpContext http, CancellationToken token) =>
            ActAsync(id, request.Key, "stop", new { key = request.Key, disableAtBoot = request.DisableAtBoot }, db, factory, protector, http, token));

        var restore = group.MapPost("/nodes/{id:guid}/restore", (Guid id, RestoreRequest request, GatewayDbContext db,
            IHttpClientFactory factory, UpstreamCredentialProtector protector, HttpContext http, CancellationToken token) =>
            ActAsync(id, request.Key, "restore", new { key = request.Key }, db, factory, protector, http, token));

        if (entraEnabled)
        {
            stop.RequireAuthorization("AdminWrite");
            restore.RequireAuthorization("AdminWrite");
        }

        return endpoints;
    }

    private static async Task<IResult> ActAsync(Guid id, string key, string action, object body, GatewayDbContext db,
        IHttpClientFactory factory, UpstreamCredentialProtector protector, HttpContext http, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 300) return Results.BadRequest(new { error = "invalid_workload" });
        var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id, token);
        if (node is null) return Results.NotFound();

        string result;
        IResult answer;
        try
        {
            var outcome = await NodeModelManagementEndpoints.SendAgentAsync<Outcome>(factory.CreateClient("node-management"),
                node, protector, HttpMethod.Post, "/v1/host/workloads/" + action, body, token);
            result = outcome.Message;
            answer = Results.Ok(outcome);
        }
        catch (NodeModelManagementEndpoints.AgentException error)
        {
            result = "failed: " + error.Message;
            answer = error.StatusCode switch
            {
                StatusCodes.Status409Conflict => Results.Conflict(new { error = "workload_refused", message = AgentSentence(error.Message) }),
                StatusCodes.Status404NotFound => Results.NotFound(new { error = "not_found", message = AgentSentence(error.Message) }),
                _ => Results.Problem(error.Message, statusCode: StatusCodes.Status502BadGateway)
            };
        }

        // Also when it failed: a stop can be half done (stopped, not disabled).
        NodeModelManagementEndpoints.AddAudit(db, ManagedModelOperations.Caller.From(http), "host.workload." + action, "node", id.ToString(),
            new { node = node.Name, request = body, result = result.Length > 500 ? result[..500] : result });
        await db.SaveChangesAsync(token);
        return answer;
    }

    private static string AgentSentence(string message)
    {
        var brace = message.IndexOf('{');
        if (brace < 0) return message;
        try
        {
            using var document = JsonDocument.Parse(message[brace..]);
            if (document.RootElement.TryGetProperty("error", out var text) && text.ValueKind == JsonValueKind.String) return text.GetString()!;
        }
        catch (JsonException) { /* keep the raw message */ }
        return message;
    }
}
