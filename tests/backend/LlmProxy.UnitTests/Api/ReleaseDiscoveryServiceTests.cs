using System.Net;
using System.Text;
using LlmProxy.Api.Product;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace LlmProxy.UnitTests.Api;

public sealed class ReleaseDiscoveryServiceTests
{
    [Fact]
    public async Task Published_releases_expose_standard_and_custom_update_plans()
    {
        using var client = new HttpClient(new StubHandler(request =>
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (url.Contains("/releases?", StringComparison.Ordinal))
            {
                return Json("""
                    [
                      {
                        "tag_name":"v0.0.8",
                        "name":"LlmProxy 0.0.8",
                        "draft":false,
                        "prerelease":false,
                        "published_at":"2026-10-03T16:00:00Z",
                        "html_url":"https://example.test/v0.0.8",
                        "assets":[
                          {
                            "name":"llmproxy-update-plan.json",
                            "browser_download_url":"https://assets.example.test/v0.0.8.json"
                          }
                        ]
                      },
                      {
                        "tag_name":"v0.0.7",
                        "name":"LlmProxy 0.0.7",
                        "draft":false,
                        "prerelease":false,
                        "published_at":"2026-10-03T15:00:00Z",
                        "html_url":"https://example.test/v0.0.7",
                        "assets":[]
                      },
                      {
                        "tag_name":"v0.0.5",
                        "name":"LlmProxy 0.0.5",
                        "draft":false,
                        "prerelease":false,
                        "published_at":"2026-10-02T15:00:00Z",
                        "html_url":"https://example.test/v0.0.5",
                        "assets":[]
                      }
                    ]
                    """);
            }

            if (url == "https://assets.example.test/v0.0.8.json")
            {
                return Json("""
                    {
                      "schemaVersion":1,
                      "mode":"custom",
                      "title":"Host service migration",
                      "description":"Runs the release-bundled migration before deployment.",
                      "requiresHostRestart":true,
                      "operatorCommand":"sudo -E llmproxyctl update {version}"
                    }
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var factory = new SingleClientFactory(client);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Updates:Repository"] = "KeyserDSoze/LlmProxy"
            })
            .Build();
        var service = new ReleaseDiscoveryService(factory, cache, configuration);

        var releases = await service.GetAvailableAsync("0.0.6", CancellationToken.None);

        Assert.Equal(3, releases.Count);
        Assert.Equal("0.0.8", releases[0].Version);
        Assert.True(releases[0].IsNewer);
        Assert.Equal("custom", releases[0].UpdateMode);
        Assert.True(releases[0].RequiresHostRestart);
        Assert.Equal("sudo -E llmproxyctl update 0.0.8", releases[0].OperatorCommand);

        Assert.Equal("0.0.7", releases[1].Version);
        Assert.True(releases[1].IsNewer);
        Assert.Equal("standard", releases[1].UpdateMode);
        Assert.Equal("sudo -E llmproxyctl update 0.0.7", releases[1].OperatorCommand);

        Assert.Equal("0.0.5", releases[2].Version);
        Assert.False(releases[2].IsNewer);
    }

    [Fact]
    public async Task The_release_list_is_shared_and_outlives_githubs_hourly_limit()
    {
        var clock = new Clock();
        var calls = 0;
        var limited = false;
        using var client = new HttpClient(new StubHandler(_ =>
        {
            calls++;
            if (!limited)
                return Json("""[{"tag_name":"v0.0.8","draft":false,"prerelease":false,"published_at":"2026-10-03T16:00:00Z","html_url":"https://example.test/v0.0.8","assets":[]}]""");
            var refused = new HttpResponseMessage(HttpStatusCode.Forbidden);
            refused.Headers.Add("x-ratelimit-remaining", "0");
            refused.Headers.Add("x-ratelimit-reset", clock.Now.AddMinutes(30).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            return refused;
        }));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var service = new ReleaseDiscoveryService(new SingleClientFactory(client), cache, new ConfigurationBuilder().Build(), clock);
        var token = TestContext.Current.CancellationToken;

        await service.GetAvailableAsync("0.0.6", token);
        await service.GetAvailableAsync("0.0.7", token);
        await service.GetDownloadableAgentVersionsAsync(token);
        Assert.Equal(1, calls);

        limited = true;
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Equal("0.0.8", Assert.Single(await service.GetAvailableAsync("0.0.6", token)).Version);
        Assert.Single(await service.GetAvailableAsync("0.0.7", token));
        Assert.Equal(2, calls);

        // Nothing to fall back on after a restart: say when to come back, without asking GitHub again before then.
        var restarted = new ReleaseDiscoveryService(new SingleClientFactory(client), cache, new ConfigurationBuilder().Build(), clock);
        var refusal = await Assert.ThrowsAsync<ReleaseListUnavailableException>(() => restarted.GetAvailableAsync("0.0.6", token));
        Assert.Contains("Try again after 12:36 UTC", refusal.Message);
        await Assert.ThrowsAsync<ReleaseListUnavailableException>(() => restarted.GetAvailableAsync("0.0.6", token));
        Assert.Equal(3, calls);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 3, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
