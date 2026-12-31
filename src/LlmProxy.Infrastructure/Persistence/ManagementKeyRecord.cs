namespace LlmProxy.Infrastructure.Persistence;

/// <summary>
/// A key that lets a script or an agent use the administration API and MCP server. Kept apart from the inference
/// credentials so that no inference key can ever gain that permission. Only the hash is stored.
/// </summary>
public sealed class ManagementKeyRecord
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string KeyPrefix { get; set; } = "";
    public string KeyHash { get; set; } = "";
    /// <summary><c>read</c> or <c>manage</c>.</summary>
    public string Access { get; set; } = "read";
    public DateTimeOffset CreatedAtUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public DateTimeOffset? LastUsedAtUtc { get; set; }
}
