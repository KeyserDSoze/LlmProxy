using System.Security.Claims;
using System.Text.Json;
using LlmProxy.Domain.Audit;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Security;

/// <summary>
/// Authenticates management keys on <c>/api/admin</c> and <c>/mcp</c>, applies <see cref="ManagementAccessPolicy"/> and
/// records every change in the audit trail. Runs before authorization, so the Entra policies then see the key's role.
/// </summary>
public sealed class ManagementKeyMiddleware(RequestDelegate next, IServiceScopeFactory scopes, ILogger<ManagementKeyMiddleware> logger)
{
    public const string Prefix = "lpm_";
    public const string KeyClaim = "llmproxy.management_key";
    public const string ExpiryClaim = "llmproxy.management_key_expires";
    private const string AccessClaim = "llmproxy.management_key_access";

    public static bool IsKeyRequest(HttpContext context) => context.User.HasClaim(claim => claim.Type == KeyClaim);
    public static string? Access(HttpContext context) => context.User.FindFirst(AccessClaim)?.Value;

    /// <summary>A stored credential follows its address, so a key must not be able to send it somewhere else.</summary>
    public static IResult AddressChangeRefused() => Results.Json(new
    {
        error = "not_allowed_for_management_keys",
        message = "This address has a stored credential, which would be sent to the new one. Change it signed in, or set a new credential."
    }, statusCode: StatusCodes.Status403Forbidden);

    public static bool SameAddress(string? current, string? requested) =>
        string.Equals(current?.Trim().TrimEnd('/'), requested?.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    public static bool SameHost(string current, string requested) =>
        Uri.TryCreate(current, UriKind.Absolute, out var left) && Uri.TryCreate(requested, UriKind.Absolute, out var right) &&
        string.Equals(left.Host, right.Host, StringComparison.OrdinalIgnoreCase) && left.Scheme == right.Scheme;

    public async Task InvokeAsync(HttpContext context, ApiKeyHasher hasher)
    {
        var isMcp = context.Request.Path.StartsWithSegments("/mcp");
        if (!isMcp && !context.Request.Path.StartsWithSegments("/api/admin"))
        {
            await next(context);
            return;
        }

        var header = context.Request.Headers.Authorization.ToString();
        var supplied = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : "";
        if (!supplied.StartsWith(Prefix, StringComparison.Ordinal))
        {
            // MCP has no other way in: a browser cookie is never accepted there.
            if (isMcp) await RejectAsync(context, StatusCodes.Status401Unauthorized, "management_key_required",
                "Send a management key as 'Authorization: Bearer lpm_…'.");
            else await next(context);
            return;
        }

        ManagementKeyRecord? key;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var hash = hasher.Hash(supplied);
            var now = DateTimeOffset.UtcNow;
            key = await db.ManagementKeys.SingleOrDefaultAsync(x => x.KeyHash == hash, context.RequestAborted);
            if (key is null || key.RevokedAtUtc is not null || key.ExpiresAtUtc <= now)
            {
                await RejectAsync(context, StatusCodes.Status401Unauthorized, "invalid_management_key",
                    "The management key is invalid, revoked or expired.");
                return;
            }
            if (key.LastUsedAtUtc is null || now - key.LastUsedAtUtc > TimeSpan.FromMinutes(1))
            {
                key.LastUsedAtUtc = now;
                await db.SaveChangesAsync(context.RequestAborted);
            }
        }

        var actor = "management-key:" + key.Name;
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("preferred_username", actor),
            new Claim(ClaimTypes.Role, key.Access == ManagementAccessPolicy.Manage ? "LlmProxy.Admin" : "LlmProxy.Reader"),
            new Claim(KeyClaim, key.Id.ToString()),
            new Claim(AccessClaim, key.Access),
            new Claim(ExpiryClaim, key.ExpiresAtUtc.ToString("O"))
        ], "ManagementKey", "preferred_username", ClaimTypes.Role));

        if (isMcp || context.GetEndpoint() is not RouteEndpoint endpoint)
        {
            await next(context);
            return;
        }

        var method = context.Request.Method.ToUpperInvariant();
        var pattern = endpoint.RoutePattern.RawText ?? "";
        var confirmed = string.Equals(context.Request.Headers[ManagementAccessPolicy.ConfirmHeader], "yes", StringComparison.OrdinalIgnoreCase);
        var operation = method + " " + context.Request.Path;
        var decision = ManagementAccessPolicy.Evaluate(method, pattern, key.Access, confirmed);
        switch (decision)
        {
            case ManagementDecision.Forbidden:
                await AuditAsync(context, actor, key.Id, "management.request.denied", operation, "forbidden");
                await RejectAsync(context, StatusCodes.Status403Forbidden, "not_allowed_for_management_keys",
                    ManagementAccessPolicy.ForbiddenReason(method, pattern)!);
                return;
            case ManagementDecision.ReadOnlyKey:
                await AuditAsync(context, actor, key.Id, "management.request.denied", operation, "read_only_key");
                await RejectAsync(context, StatusCodes.Status403Forbidden, "read_only_key",
                    "This management key can only read.");
                return;
            case ManagementDecision.NeedsConfirmation:
                await RejectAsync(context, StatusCodes.Status428PreconditionRequired, "confirmation_required",
                    $"{ManagementAccessPolicy.Effect(method, pattern)} Ask the owner first, then repeat the request with the header " +
                    $"'{ManagementAccessPolicy.ConfirmHeader}: yes'.");
                return;
        }

        if (ManagementAccessPolicy.IsRead(method))
        {
            await next(context);
            return;
        }

        // Written before the change: an update restarts the gateway and would take a later record with it.
        await AuditAsync(context, actor, key.Id, "management.request", operation, null);
        await next(context);
        if (context.Response.StatusCode >= 400)
            await AuditAsync(context, actor, key.Id, "management.request.failed", operation,
                context.Response.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task AuditAsync(HttpContext context, string actor, Guid keyId, string action, string operation, string? outcome)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            db.AuditEvents.Add(new AuditEvent(actor, action, "management_key", keyId.ToString(),
                context.Connection.RemoteIpAddress?.ToString(), JsonSerializer.Serialize(new { operation, outcome })));
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogError(error, "Could not audit {Action} {Operation} by {Actor}", action, operation, actor);
            throw;
        }
    }

    private static Task RejectAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        if (status == StatusCodes.Status401Unauthorized) context.Response.Headers.WWWAuthenticate = "Bearer";
        return context.Response.WriteAsJsonAsync(new { error = code, message });
    }
}
