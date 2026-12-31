using LlmProxy.Infrastructure.Persistence;

namespace LlmProxy.Api.Admin;

/// <summary>When an engine's automatic update is due. Pure, so the daily schedule can be tested without a clock or a database.</summary>
public static class RuntimeEngineSchedule
{
    /// <summary>A missed slot (gateway restart, Agent unreachable) is still tried for this long, then skipped until tomorrow.</summary>
    public static readonly TimeSpan CatchUpWindow = TimeSpan.FromHours(12);

    /// <summary>Minimum gap between two attempts at the same slot, so a busy or unreachable Agent is retried without hammering.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(15);

    public static bool TryParseTime(string? value, out TimeSpan time)
    {
        time = default;
        if (value is not { Length: 5 } || value[2] != ':' || !char.IsAsciiDigit(value[0]) || !char.IsAsciiDigit(value[1]) ||
            !char.IsAsciiDigit(value[3]) || !char.IsAsciiDigit(value[4])) return false;
        var hours = (value[0] - '0') * 10 + (value[1] - '0');
        var minutes = (value[3] - '0') * 10 + (value[4] - '0');
        if (hours > 23 || minutes > 59) return false;
        time = new TimeSpan(hours, minutes, 0);
        return true;
    }

    public static TimeZoneInfo? ResolveZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    public const string Daily = "daily";
    public const string Weekly = "weekly";
    public const string Interval = "interval";
    public const int MinimumIntervalMinutes = 5;
    public const int MaximumIntervalMinutes = 1440;

    /// <summary>The policy that covers every installed engine of a server without a schedule of its own.</summary>
    public const string AllEngines = "*";

    // The worker looks once a minute: without this a five-minute interval would become six.
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);

    /// <summary>The most recent moment (not after <paramref name="nowUtc"/>) the policy was meant to run, or null if there is none.</summary>
    public static DateTimeOffset? LatestSlotUtc(string updateAtLocal, string timeZone, DateTimeOffset nowUtc, DayOfWeek? weekday = null)
    {
        if (!TryParseTime(updateAtLocal, out var time)) return null;
        var zone = ResolveZone(timeZone) ?? TimeZoneInfo.Utc;
        var localNow = TimeZoneInfo.ConvertTime(nowUtc, zone);
        DateTimeOffset? latest = null;
        for (var daysBack = 0; daysBack <= (weekday is null ? 1 : 7); daysBack++)
        {
            var local = localNow.Date.AddDays(-daysBack) + time;
            if (weekday is { } day && local.DayOfWeek != day) continue;
            // A wall-clock time skipped by the spring clock change runs one hour later.
            if (zone.IsInvalidTime(local)) local = local.AddHours(1);
            var utc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
            if (utc <= nowUtc && (latest is null || utc > latest)) latest = utc;
        }
        return latest;
    }

    /// <summary>How long after an attempt the same policy may be claimed again.</summary>
    public static TimeSpan RetryAfter(RuntimeEnginePolicyRecord policy) =>
        policy.Frequency == Interval && TimeSpan.FromMinutes(policy.IntervalMinutes) < RetryInterval
            ? TimeSpan.FromMinutes(policy.IntervalMinutes) - Slack
            : RetryInterval;

    public static bool IsDue(RuntimeEnginePolicyRecord policy, DateTimeOffset nowUtc)
    {
        if (!policy.AutoUpdate) return false;
        if (policy.LastAttemptAtUtc is { } attempt && nowUtc - attempt < RetryAfter(policy)) return false;
        if (policy.Frequency == Interval)
            return policy.LastRunAtUtc is not { } last || nowUtc - last >= TimeSpan.FromMinutes(policy.IntervalMinutes) - Slack;

        var weekday = policy.Frequency == Weekly ? (DayOfWeek?)policy.Weekday : null;
        if (LatestSlotUtc(policy.UpdateAtLocal, policy.TimeZone, nowUtc, weekday) is not { } slot) return false;
        if (nowUtc - slot >= CatchUpWindow) return false;
        return policy.LastRunAtUtc is not { } ran || ran < slot;
    }

    /// <summary>
    /// What a scheduled run does with one engine. <paramref name="check"/> is the Agent's registry answer. A short interval
    /// only downloads when the registry says there is something newer, and never rebuilds an adapter.
    /// </summary>
    public static (bool Update, string Result, string Message) Decide(RuntimeEnginePolicyRecord rule, bool built, bool installed, string? check)
    {
        // Automatic updates keep installed engines current; they never install one the administrator has not chosen.
        if (!installed) return (false, "skipped", "Not installed.");
        if (built)
        {
            if (rule.CheckOnly) return (false, "not_checkable", "Built by the Agent: a newer version comes with an Agent update.");
            return rule.Frequency == Interval
                ? (false, "not_checkable", "Built by the Agent: rebuilt only on a daily or weekly schedule.")
                : (true, "", "");
        }
        return check switch
        {
            "up_to_date" => (false, "up_to_date", "No newer image."),
            "update_available" when rule.CheckOnly => (false, "update_available", "A newer image is available."),
            "update_available" => (true, "", ""),
            _ when rule.CheckOnly || rule.Frequency == Interval => (false, "unknown", "The registry could not be checked from this server."),
            _ => (true, "", "")
        };
    }
}
