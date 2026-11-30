namespace LlmProxy.Api.Jobs;

/// <summary>Limits of the asynchronous jobs (<c>Prefer: respond-async</c>, and always for songs).</summary>
public sealed record AsyncJobOptions(TimeSpan Retention, long MaxResultBytes, int MaxRunning, int MaxPerOwner, TimeSpan MaxDuration, string InstanceId)
{
    public const string RetentionHoursKey = "AsyncJobs:RetentionHours";
    public const string MaxResultMegabytesKey = "AsyncJobs:MaxResultMegabytes";
    public const string MaxRunningKey = "AsyncJobs:MaxRunning";
    public const string MaxPerOwnerKey = "AsyncJobs:MaxPerOwner";
    public const string MaxMinutesKey = "AsyncJobs:MaxMinutes";

    public static AsyncJobOptions From(IConfiguration configuration) => new(
        TimeSpan.FromHours(Read(configuration[RetentionHoursKey], 24, 1, 168)),
        Read(configuration[MaxResultMegabytesKey], 100, 1, 512) * 1024L * 1024L,
        Read(configuration[MaxRunningKey], 16, 1, 256),
        Read(configuration[MaxPerOwnerKey], 4, 1, 64),
        TimeSpan.FromMinutes(Read(configuration[MaxMinutesKey], 45, 1, 240)),
        InstanceIdFrom(configuration));

    private static string InstanceIdFrom(IConfiguration configuration)
    {
        var configured = configuration["LLMPROXY_INSTANCE_ID"] ?? configuration["Gateway:InstanceId"];
        var value = string.IsNullOrWhiteSpace(configured) ? Environment.MachineName : configured.Trim();
        return value.Length > 100 ? value[..100] : value;
    }

    internal static int Read(string? raw, int fallback, int minimum, int maximum) =>
        int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) &&
        value >= minimum && value <= maximum ? value : fallback;
}
