using System.Text.RegularExpressions;

namespace LlmProxy.Api.Security;

public enum ManagementDecision { Allow, Forbidden, ReadOnlyKey, NeedsConfirmation }

/// <summary>
/// What a management key may do on the administration API, decided from the method and the route pattern (never the raw
/// path, so encoding tricks do not apply). New routes are covered by default: reads are allowed, every change needs a
/// manage key and an explicit confirmation.
/// </summary>
public static partial class ManagementAccessPolicy
{
    public const string Read = "read";
    public const string Manage = "manage";
    public const string ConfirmHeader = "X-LlmProxy-Confirm";

    [GeneratedRegex(@"\{(\w+)[^}]*\}")]
    private static partial Regex Parameter();

    public static string Normalize(string pattern) =>
        Parameter().Replace("/" + pattern.Trim('/'), "{$1}").ToLowerInvariant();

    public static bool IsRead(string method) => method is "GET" or "HEAD";

    /// <summary>Why no key may call this, or null. These stay with a person signed in through Entra.</summary>
    public static string? ForbiddenReason(string method, string pattern)
    {
        var route = Normalize(pattern);
        if (route.StartsWith("/api/admin/content-logs", StringComparison.Ordinal))
            return "Prompts and answers can be read only by a signed-in administrator.";
        if (route == "/api/admin/api-credentials/{id}/secret")
            return "Stored key values are never returned to a management key.";
        if (route == "/api/admin/api-credentials/{id}/rotate")
            return "Rotating returns a new value for a key somebody else holds. Create a new key and revoke the old one.";
        if (route.StartsWith("/api/admin/node-enrollment/nodes/{nodeid}/recovery/", StringComparison.Ordinal))
            return "Server recovery tokens are shown only to a signed-in administrator.";
        if (route.StartsWith("/api/admin/management-keys", StringComparison.Ordinal) && !IsRead(method))
            return "A management key cannot create, change or revoke management keys.";
        if (route.Contains("/consolidate-into/", StringComparison.Ordinal))
            return "Moving servers together also moves stored credentials: do it signed in.";
        return null;
    }

    /// <summary>Writes that change nothing anyone depends on: checks and test calls.</summary>
    public static bool IsHarmlessWrite(string pattern)
    {
        var route = Normalize(pattern);
        return route.StartsWith("/api/admin/testing/", StringComparison.Ordinal) || route is
            "/api/admin/nodes/{id}/test-connection" or
            "/api/admin/model-management/deployments/{id}/verify" or
            "/api/admin/model-management/deployments/{id}/verify-jobs" or
            "/api/admin/engines/nodes/{id}/check-updates";
    }

    /// <summary>What the caller is about to do, for the confirmation request and the operation list.</summary>
    public static string Effect(string method, string pattern) => Normalize(pattern) switch
    {
        "/api/admin/updates" when !IsRead(method) =>
            "Updates the production gateway and restarts it. No database backup is taken first.",
        "/api/admin/updates/policy" =>
            "Lets the production gateway update itself on a schedule, without a database backup.",
        "/api/admin/host-workloads/nodes/{id}/stop" =>
            "Stops a program LlmProxy did not start on a server, and can keep it from starting at boot.",
        "/api/admin/engines/nodes/{id}/policy" or "/api/admin/engines/nodes/{id}/{engineid}/policy" when !IsRead(method) =>
            "Lets a server update its engines on a schedule, which can restart running models.",
        _ when method == "DELETE" => "Deletes or removes something on the production gateway.",
        _ => "Changes the production gateway."
    };

    public static ManagementDecision Evaluate(string method, string pattern, string access, bool confirmed)
    {
        if (ForbiddenReason(method, pattern) is not null) return ManagementDecision.Forbidden;
        if (IsRead(method)) return ManagementDecision.Allow;
        if (access != Manage) return ManagementDecision.ReadOnlyKey;
        return confirmed || IsHarmlessWrite(pattern) ? ManagementDecision.Allow : ManagementDecision.NeedsConfirmation;
    }
}
