namespace LlmProxy.Infrastructure.Persistence;

/// <summary>
/// A long request the gateway accepted with <c>202</c> and runs in the background (<c>Prefer: respond-async</c>, always for songs).
/// The caller polls it and downloads the result. The result is an answer to a prompt, so it is stored only as application-encrypted
/// bytes bound to the job id, readable only by the credential that asked for it, and deleted when it expires.
/// </summary>
public sealed class AsyncJobRecord
{
    public Guid Id { get; set; }
    /// <summary><c>cred:{apiCredentialId}</c> or <c>admin:{subject}</c>: only this owner can see the job.</summary>
    public string OwnerKey { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string? LogicalModel { get; set; }
    /// <summary><c>running</c>, <c>completed</c>, <c>failed</c> or <c>canceled</c>.</summary>
    public string Status { get; set; } = "running";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    /// <summary>The gateway replica that runs the job; after a restart its unfinished jobs are marked failed.</summary>
    public string InstanceId { get; set; } = string.Empty;
    public int? ResultStatusCode { get; set; }
    public string? ResultContentType { get; set; }
    /// <summary>The few response headers worth keeping (Content-Disposition, X-Audio-*, X-LlmProxy-Request-Id), as JSON.</summary>
    public string? ResultHeadersJson { get; set; }
    public byte[]? ResultCiphertext { get; set; }
    public long? ResultLength { get; set; }
    public string? ErrorCode { get; set; }
}
