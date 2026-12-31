using System.Text.Json;
using LlmProxy.Api.Security;
using LlmProxy.Domain.Audit;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Admin;

public sealed record CreateManagementKeyRequest(string? Name, string? Access, int? ExpiresInDays);

public static class ManagementKeyAdminEndpoints
{
    public const int DefaultLifetimeDays = 30;
    public const int MaximumLifetimeDays = 365;

    public static IEndpointRouteBuilder MapManagementKeyAdminEndpoints(this IEndpointRouteBuilder endpoints, bool entraEnabled)
    {
        var group = endpoints.MapGroup("/api/admin/management-keys");
        if (entraEnabled) group.RequireAuthorization("AdminRead");

        group.MapGet("", async (GatewayDbContext db, CancellationToken token) =>
        {
            var now = DateTimeOffset.UtcNow;
            var keys = await db.ManagementKeys.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).ToListAsync(token);
            return Results.Ok(keys.Select(x => new
            {
                x.Id, x.Name, x.KeyPrefix, x.Access, x.CreatedAtUtc, x.CreatedBy, x.ExpiresAtUtc, x.RevokedAtUtc, x.LastUsedAtUtc,
                status = x.RevokedAtUtc is not null ? "revoked" : x.ExpiresAtUtc <= now ? "expired" : "active"
            }));
        });

        var create = group.MapPost("", async (CreateManagementKeyRequest request, GatewayDbContext db, ApiKeyHasher hasher,
            HttpContext context, CancellationToken token) =>
        {
            // The middleware already refuses keys here; this keeps the rule true even if the route is ever moved.
            if (ManagementKeyMiddleware.IsKeyRequest(context)) return Results.Forbid();
            var name = request.Name?.Trim() ?? "";
            if (name.Length is 0 or > 100 || name.Any(char.IsControl))
                return Results.BadRequest(new { error = "invalid_name", message = "Give the key a name of 1 to 100 characters." });
            var access = request.Access ?? ManagementAccessPolicy.Read;
            if (access is not (ManagementAccessPolicy.Read or ManagementAccessPolicy.Manage))
                return Results.BadRequest(new { error = "invalid_access", message = "Access is 'read' or 'manage'." });
            var days = request.ExpiresInDays ?? DefaultLifetimeDays;
            if (days is < 1 or > MaximumLifetimeDays)
                return Results.BadRequest(new { error = "invalid_expiry", message = $"Expiry is 1 to {MaximumLifetimeDays} days." });

            var secret = ApiKeyHasher.GenerateSecret(ManagementKeyMiddleware.Prefix);
            var now = DateTimeOffset.UtcNow;
            var key = new ManagementKeyRecord
            {
                Id = Guid.NewGuid(), Name = name, KeyPrefix = secret[..12], KeyHash = hasher.Hash(secret), Access = access,
                CreatedAtUtc = now, CreatedBy = Actor(context), ExpiresAtUtc = now.AddDays(days)
            };
            db.ManagementKeys.Add(key);
            Audit(db, context, "management_key.create", key, new { key.Name, key.Access, key.ExpiresAtUtc });
            await db.SaveChangesAsync(token);
            context.Response.Headers.CacheControl = "no-store";
            // The only time the value exists outside the caller: it is not stored and cannot be shown again.
            return Results.Ok(new { key.Id, key.Name, key.Access, key.ExpiresAtUtc, secret });
        });

        var revoke = group.MapPost("/{id:guid}/revoke", async (Guid id, GatewayDbContext db, HttpContext context, CancellationToken token) =>
        {
            if (ManagementKeyMiddleware.IsKeyRequest(context)) return Results.Forbid();
            var key = await db.ManagementKeys.SingleOrDefaultAsync(x => x.Id == id, token);
            if (key is null) return Results.NotFound();
            key.RevokedAtUtc ??= DateTimeOffset.UtcNow;
            Audit(db, context, "management_key.revoke", key, new { key.Name });
            await db.SaveChangesAsync(token);
            return Results.NoContent();
        });

        if (entraEnabled)
        {
            create.RequireAuthorization("AdminWrite");
            revoke.RequireAuthorization("AdminWrite");
        }
        return endpoints;
    }

    private static string Actor(HttpContext context)
    {
        var name = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirst("preferred_username")?.Value ?? context.User.Identity.Name ?? "administrator"
            : "local-development";
        return name.Length > 200 ? name[..200] : name;
    }

    private static void Audit(GatewayDbContext db, HttpContext context, string action, ManagementKeyRecord key, object details) =>
        db.AuditEvents.Add(new AuditEvent(Actor(context), action, "management_key", key.Id.ToString(),
            context.Connection.RemoteIpAddress?.ToString(), JsonSerializer.Serialize(details)));
}
