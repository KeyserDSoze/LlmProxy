using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;

namespace LlmProxy.Api.Product;

/// <summary>The release list cannot be read now and there is no earlier copy to use.</summary>
public sealed class ReleaseListUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class ReleaseDiscoveryService(
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    IConfiguration configuration,
    TimeProvider? timeProvider = null)
{
    // Without credentials GitHub allows 60 requests an hour per public address, shared with everything else behind it.
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private IReadOnlyList<GitHubRelease>? _releases;
    private DateTimeOffset _nextRequestAtUtc;
    private ReleaseListUnavailableException? _failure;

    private readonly string _repository = configuration["Updates:Repository"] ?? "KeyserDSoze/LlmProxy";

    /// <summary>
    /// Lightweight, cached whitelist of stable release versions that really carry
    /// both Linux Agent architectures, adjacent SHA-256 and public pairing script.
    /// Used by anonymous download endpoints without evaluating update plans.
    /// </summary>
    public async Task<IReadOnlyList<string>> GetDownloadableAgentVersionsAsync(CancellationToken token)
    {
        var entries = await ReleasesAsync(token);
        var versions = entries.Where(x => !x.Draft && !x.Prerelease)
            .Select(x => new { Version = NormalizeVersion(x.TagName),
                Assets = x.Assets?.Select(a => a.Name).ToHashSet(StringComparer.Ordinal) })
            .Where(x => x.Version is not null && x.Assets is not null &&
                x.Assets.Contains("llmproxy-connect-node.sh") &&
                x.Assets.Contains("llmproxy-connect-node.sh.sha256") &&
                new[] { "linux-x64", "linux-arm64" }.All(arch =>
                    x.Assets.Contains($"llmproxy-node-agent-{x.Version}-{arch}.tar.gz") &&
                    x.Assets.Contains($"llmproxy-node-agent-{x.Version}-{arch}.tar.gz.sha256")))
            .Select(x => x.Version!)
            .OrderByDescending(ParseVersion)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return versions;
    }

    public async Task<IReadOnlyList<AvailableProductRelease>> GetAvailableAsync(
        string currentVersion,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("github-releases");
        var releases = await ReleasesAsync(cancellationToken);

        var stable = releases
            .Where(item => !item.Draft && !item.Prerelease)
            .Select(item => (Release: item, Version: NormalizeVersion(item.TagName)))
            .Where(item => item.Version is not null)
            .ToArray();

        var plans = await Task.WhenAll(stable.Select(async item =>
        {
            var plan = await ReadPlanAsync(client, item.Release, cancellationToken);
            return new AvailableProductRelease(
                item.Version!,
                item.Release.Name ?? $"LlmProxy {item.Version}",
                item.Release.PublishedAt,
                item.Release.HtmlUrl,
                IsNewer(item.Version!, currentVersion),
                plan.Mode,
                plan.Title,
                plan.Description,
                plan.RequiresHostRestart,
                (plan.OperatorCommand ?? "sudo -E llmproxyctl update {version}").Replace("{version}", item.Version!, StringComparison.Ordinal));
        }));

        return plans
            .OrderByDescending(item => ParseVersion(item.Version))
            .ToArray();
    }

    private async Task<IReadOnlyList<GitHubRelease>> ReleasesAsync(CancellationToken cancellationToken)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            if (_time.GetUtcNow() >= _nextRequestAtUtc)
            {
                try
                {
                    _releases = await LoadReleasesAsync(httpClientFactory.CreateClient("github-releases"), cancellationToken);
                    _failure = null;
                    _nextRequestAtUtc = _time.GetUtcNow() + RefreshInterval;
                }
                catch (ReleaseListUnavailableException exception)
                {
                    _failure = exception;
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException &&
                    !cancellationToken.IsCancellationRequested)
                {
                    _failure = new ReleaseListUnavailableException(
                        "The list of releases cannot be read from GitHub right now. Try again in a minute.", exception);
                    _nextRequestAtUtc = _time.GetUtcNow() + TimeSpan.FromMinutes(1);
                }
            }

            // An older list only misses the newest releases, which is better than refusing to work.
            return _releases ?? throw new ReleaseListUnavailableException(_failure!.Message, _failure);
        }
        finally { _refresh.Release(); }
    }

    private async Task<IReadOnlyList<GitHubRelease>> LoadReleasesAsync(
        HttpClient client,
        CancellationToken cancellationToken)
    {
        const int pageSize = 100;
        const int maximumPages = 20;
        var releases = new List<GitHubRelease>();

        for (var page = 1; page <= maximumPages; page++)
        {
            using var response = await client.GetAsync(
                $"https://api.github.com/repos/{_repository}/releases?per_page={pageSize}&page={page}",
                cancellationToken);
            ThrowIfRateLimited(response);
            response.EnsureSuccessStatusCode();
            var batch = await response.Content.ReadFromJsonAsync<GitHubRelease[]>(cancellationToken) ?? [];
            releases.AddRange(batch);
            if (batch.Length < pageSize)
            {
                return releases;
            }
        }

        throw new InvalidOperationException(
            $"Release discovery exceeded {maximumPages * pageSize} releases. Refusing to construct a potentially incomplete upgrade chain.");
    }

    private void ThrowIfRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)) return;
        var now = _time.GetUtcNow();
        DateTimeOffset? retryAt = null;
        if (response.Headers.RetryAfter?.Delta is { } delay) retryAt = now + delay;
        else if (response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.FirstOrDefault() == "0" &&
                 response.Headers.TryGetValues("x-ratelimit-reset", out var reset) &&
                 long.TryParse(reset.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            retryAt = DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (retryAt is null) return;

        _nextRequestAtUtc = retryAt.Value;
        // Rounded up, so that the minute shown is never too early.
        var shown = retryAt.Value.ToUniversalTime().AddSeconds(59);
        throw new ReleaseListUnavailableException(string.Create(CultureInfo.InvariantCulture,
            $"GitHub accepts no more requests from this server's address for now, so the list of releases cannot be read. Try again after {shown:HH:mm} UTC."));
    }

    private async Task<ReleaseUpdatePlan> ReadPlanAsync(
        HttpClient client,
        GitHubRelease release,
        CancellationToken cancellationToken)
    {
        var asset = release.Assets.FirstOrDefault(item =>
            string.Equals(item.Name, "llmproxy-update-plan.json", StringComparison.OrdinalIgnoreCase));
        if (asset?.BrowserDownloadUrl is null)
        {
            return ReleaseUpdatePlan.LegacyDefault;
        }

        // A published release does not change, so its plan is downloaded once.
        var key = $"release-update-plan:{asset.BrowserDownloadUrl}";
        if (cache.TryGetValue(key, out ReleaseUpdatePlan? cached) && cached is not null) return cached;

        try
        {
            var plan = await client.GetFromJsonAsync<ReleaseUpdatePlan>(asset.BrowserDownloadUrl, cancellationToken)
                ?? ReleaseUpdatePlan.LegacyDefault;
            cache.Set(key, plan, TimeSpan.FromDays(1));
            return plan;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return ReleaseUpdatePlan.LegacyDefault;
        }
    }

    private static string? NormalizeVersion(string tag)
    {
        var value = tag.Trim().TrimStart('v');
        return Version.TryParse(value, out var parsed) && parsed.Build >= 0 ? parsed.ToString(3) : null;
    }

    private static bool IsNewer(string candidate, string current) =>
        Version.TryParse(candidate, out var candidateVersion) &&
        (!Version.TryParse(current, out var currentVersion) || candidateVersion > currentVersion);

    private static Version ParseVersion(string value) =>
        Version.TryParse(value, out var parsed) ? parsed : new Version();

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string TagName,
        string? Name,
        bool Draft,
        bool Prerelease,
        [property: JsonPropertyName("published_at")] DateTimeOffset PublishedAt,
        [property: JsonPropertyName("html_url")] string HtmlUrl,
        GitHubAsset[] Assets);

    private sealed record GitHubAsset(
        string Name,
        [property: JsonPropertyName("browser_download_url")] string? BrowserDownloadUrl);
}

public sealed record ReleaseUpdatePlan(
    int SchemaVersion,
    string Mode,
    string Title,
    string Description,
    bool RequiresHostRestart,
    string? OperatorCommand)
{
    public static ReleaseUpdatePlan LegacyDefault { get; } = new(
        1,
        "standard",
        "Standard immutable update",
        "Uses the versioned LlmProxy installer. This release predates explicit update-plan metadata.",
        false,
        "sudo -E llmproxyctl update {version}");
}

public sealed record AvailableProductRelease(
    string Version,
    string Title,
    DateTimeOffset PublishedAtUtc,
    string ReleaseUrl,
    bool IsNewer,
    string UpdateMode,
    string UpdateTitle,
    string UpdateDescription,
    bool RequiresHostRestart,
    string OperatorCommand);
