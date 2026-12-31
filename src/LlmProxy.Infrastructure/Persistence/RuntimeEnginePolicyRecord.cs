namespace LlmProxy.Infrastructure.Persistence;

/// <summary>
/// How one serving engine (a Docker image such as llama.cpp or vLLM) is kept up to date on one server. Without a row the
/// engine is only updated by hand. The scheduled time is a wall-clock time in an IANA time zone, so it follows daylight saving.
/// </summary>
public sealed class RuntimeEnginePolicyRecord
{
    public Guid NodeId { get; set; }
    public string EngineId { get; set; } = string.Empty;
    public bool AutoUpdate { get; set; }
    /// <summary>Local time of day, <c>HH:mm</c>.</summary>
    public string UpdateAtLocal { get; set; } = "03:00";
    public string TimeZone { get; set; } = "UTC";
    /// <summary><c>daily</c>, <c>weekly</c> or <c>interval</c>.</summary>
    public string Frequency { get; set; } = "daily";
    public int IntervalMinutes { get; set; } = 60;
    /// <summary>For a weekly schedule, 0 (Sunday) to 6.</summary>
    public int Weekday { get; set; }
    /// <summary>Only say whether a newer version exists; change nothing.</summary>
    public bool CheckOnly { get; set; }
    /// <summary>After an update that changed the image, restart the running models that use the engine (one at a time) so they use it.</summary>
    public bool RestartModels { get; set; } = true;
    /// <summary>The last time a replica claimed the schedule; gates retries so replicas never act twice.</summary>
    public DateTimeOffset? LastAttemptAtUtc { get; set; }
    /// <summary>The last scheduled run that reached the Agent (finished, failed or skipped on purpose).</summary>
    public DateTimeOffset? LastRunAtUtc { get; set; }
    /// <summary><c>updated</c>, <c>up_to_date</c>, <c>update_available</c>, <c>not_checkable</c>, <c>unknown</c>, <c>skipped</c>, <c>failed</c> or <c>waiting</c>.</summary>
    public string? LastResult { get; set; }
    public string? LastMessage { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
