using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LlmProxy.Api.Jobs;
using LlmProxy.Api.Security;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LlmProxy.UnitTests.Api;

public sealed class AsyncJobTests
{
    private static readonly byte[] Audio = Enumerable.Range(0, 4000).Select(value => (byte)(value % 251)).ToArray();

    private sealed record Rig(WebApplication App, HttpClient Client, ServiceProvider Db, List<string> Seen) : IAsyncDisposable
    {
        public AsyncJobService Jobs => App.Services.GetRequiredService<AsyncJobService>();
        public async ValueTask DisposeAsync() { Client.Dispose(); await App.StopAsync(TestContext.Current.CancellationToken); await App.DisposeAsync(); }
        public Task<int> Rows() => Task.Run(() =>
        {
            using var scope = App.Services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<GatewayDbContext>().AsyncJobs.Count();
        });
    }

    /// <summary>The real middleware and endpoints on a real socket, with a stand-in for the gateway's own song/chat handlers.</summary>
    private static async Task<Rig> Start(Dictionary<string, string?>? settings = null)
    {
        var database = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Authentication:ApiKeyPepper"] = "test-pepper" }
            .Concat(settings ?? []).ToDictionary(pair => pair.Key, pair => pair.Value));
        builder.Services.AddDbContext<GatewayDbContext>(options => options.UseInMemoryDatabase(database));
        builder.Services.AddSingleton<SensitiveDataProtector>();
        builder.Services.AddSingleton<AsyncJobService>();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        var seen = new List<string>();

        // Stands in for API-key authentication: the test says who is calling.
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-Key", out var key))
                context.Items[InferenceApiKeyMiddleware.ApiCredentialIdItem] = Guid.Parse(key.ToString());
            await next(context);
        });
        app.UseMiddleware<AsyncJobMiddleware>();
        app.MapPost("/v1/audio/songs", async (HttpContext context) =>
        {
            lock (seen) seen.Add($"songs auth={context.Request.Headers.Authorization} prefer={context.Request.Headers["Prefer"]} keepalive-off={context.Items.ContainsKey("llmproxy.keepalive.disabled")}");
            await Task.Delay(int.Parse(context.Request.Headers["X-Test-Delay"].FirstOrDefault() ?? "0"), context.RequestAborted);
            if (context.Request.Headers.ContainsKey("X-Test-Bad")) { context.Response.StatusCode = 400; await context.Response.WriteAsJsonAsync(new { error = new { code = "invalid_song_request" } }); return; }
            var size = int.Parse(context.Request.Headers["X-Test-Size"].FirstOrDefault() ?? "0");
            context.Response.ContentType = "audio/mpeg";
            context.Response.Headers.ContentDisposition = "attachment; filename=\"evening-tide.mp3\"";
            context.Response.Headers["X-Audio-Seed"] = "42";
            await context.Response.Body.WriteAsync(size > 0 ? new byte[size] : Audio, context.RequestAborted);
        });
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            await Task.Delay(int.Parse(context.Request.Headers["X-Test-Delay"].FirstOrDefault() ?? "0"), context.RequestAborted);
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}");
        });
        app.MapAsyncJobEndpoints();
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new Rig(app, new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) }, null!, seen);
    }

    private static HttpRequestMessage Post(string path, Guid key, string body = "{\"model\":\"studio\",\"style\":\"pop\"}", params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Test-Key", key.ToString());
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer sk-secret-of-" + key.ToString("N")[..6]);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    private static HttpRequestMessage Get(string path, Guid key, HttpMethod? method = null)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        request.Headers.Add("X-Test-Key", key.ToString());
        return request;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    private static async Task<JsonElement> WaitFor(Rig rig, string url, Guid key, string status)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            using var poll = await rig.Client.SendAsync(Get(url, key), TestContext.Current.CancellationToken);
            var job = await Json(poll);
            if (job.GetProperty("status").GetString() == status) return job;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        throw new Xunit.Sdk.XunitException("The job never reached " + status);
    }

    [Fact]
    public async Task A_song_that_finishes_at_once_is_answered_directly_and_leaves_nothing_behind()
    {
        await using var rig = await Start();
        var key = Guid.NewGuid();
        using var response = await rig.Client.SendAsync(Post("/v1/audio/songs", key), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("audio/mpeg", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Audio, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Contains("evening-tide.mp3", response.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal("42", response.Headers.GetValues("X-Audio-Seed").Single());
        Assert.Equal(0, await rig.Rows());
    }

    [Fact]
    public async Task A_long_song_returns_a_job_that_can_be_polled_and_downloaded_with_its_audio_headers()
    {
        await using var rig = await Start();
        var key = Guid.NewGuid();
        using var accepted = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "700")]), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.Equal("respond-async", accepted.Headers.GetValues("Preference-Applied").Single());
        var location = accepted.Headers.Location!.ToString();
        Assert.StartsWith("/v1/jobs/job_", location);
        var created = await Json(accepted);
        Assert.Equal("running", created.GetProperty("status").GetString());
        Assert.Equal("/v1/audio/songs", created.GetProperty("endpoint").GetString());
        Assert.Equal("studio", created.GetProperty("model").GetString());

        var done = await WaitFor(rig, location, key, "completed");
        Assert.Equal(200, done.GetProperty("http_status").GetInt32());
        Assert.Equal(Audio.Length, done.GetProperty("result_bytes").GetInt32());
        Assert.Equal(location + "/result", done.GetProperty("result_url").GetString());

        using var result = await rig.Client.SendAsync(Get(location + "/result", key), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal("audio/mpeg", result.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Audio, await result.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Contains("evening-tide.mp3", result.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal("42", result.Headers.GetValues("X-Audio-Seed").Single());
        Assert.Equal("no-store", result.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task The_job_runs_through_the_same_route_with_the_callers_key_and_without_the_async_preference()
    {
        await using var rig = await Start();
        var key = Guid.NewGuid();
        using var accepted = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "200")]), TestContext.Current.CancellationToken);
        await WaitFor(rig, accepted.Headers.Location!.ToString(), key, "completed");

        var seen = Assert.Single(rig.Seen);
        Assert.Contains("auth=Bearer sk-secret-of-" + key.ToString("N")[..6], seen);
        Assert.Contains("prefer= ", seen + " ");
        Assert.DoesNotContain("respond-async", seen);
        Assert.Contains("keepalive-off=True", seen);
    }

    [Fact]
    public async Task The_result_is_stored_encrypted_and_belongs_to_the_key_that_asked()
    {
        await using var rig = await Start();
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        using var accepted = await rig.Client.SendAsync(Post("/v1/audio/songs", owner, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "100")]), TestContext.Current.CancellationToken);
        var location = accepted.Headers.Location!.ToString();
        await WaitFor(rig, location, owner, "completed");

        using (var scope = rig.App.Services.CreateScope())
        {
            var record = scope.ServiceProvider.GetRequiredService<GatewayDbContext>().AsyncJobs.Single();
            Assert.NotNull(record.ResultCiphertext);
            Assert.False(record.ResultCiphertext!.AsSpan().IndexOf(Audio.AsSpan(0, 64)) >= 0, "the audio must not be stored in the clear");
            Assert.Equal("cred:" + owner, record.OwnerKey);
        }
        foreach (var path in new[] { location, location + "/result" })
        {
            using var stranger = await rig.Client.SendAsync(Get(path, other), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
        }
        using (var anonymous = await rig.Client.SendAsync(new HttpRequestMessage(HttpMethod.Get, location), TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var list = await rig.Client.SendAsync(Get("/v1/jobs", other), TestContext.Current.CancellationToken);
        Assert.Equal(0, (await Json(list)).GetProperty("data").GetArrayLength());
    }

    [Fact]
    public async Task A_request_the_runtime_refuses_at_once_returns_that_error_directly()
    {
        await using var rig = await Start();
        using var response = await rig.Client.SendAsync(Post("/v1/audio/songs", Guid.NewGuid(), headers: [("X-Test-Bad", "1")]), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_song_request", (await Json(response)).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_failure_after_the_caller_stopped_waiting_is_kept_as_the_result_of_a_failed_job()
    {
        await using var rig = await Start();
        var key = Guid.NewGuid();
        using var accepted = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "200"), ("X-Test-Bad", "1")]), TestContext.Current.CancellationToken);
        var location = accepted.Headers.Location!.ToString();
        var failed = await WaitFor(rig, location, key, "failed");
        Assert.Equal(400, failed.GetProperty("http_status").GetInt32());

        using var result = await rig.Client.SendAsync(Get(location + "/result", key), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Equal("invalid_song_request", (await Json(result)).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Chat_runs_in_the_background_only_when_asked_and_never_when_streaming()
    {
        await using var rig = await Start();
        var key = Guid.NewGuid();
        const string chat = "{\"model\":\"m\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}]}";

        using var normal = await rig.Client.SendAsync(Post("/v1/chat/completions", key, chat, ("X-Test-Delay", "50")), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, normal.StatusCode);

        using var accepted = await rig.Client.SendAsync(Post("/v1/chat/completions", key, chat, ("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "300")), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var location = accepted.Headers.Location!.ToString();
        await WaitFor(rig, location, key, "completed");
        using var result = await rig.Client.SendAsync(Get(location + "/result", key), TestContext.Current.CancellationToken);
        Assert.Equal("hello", (await Json(result)).GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString());

        using var streaming = await rig.Client.SendAsync(Post("/v1/chat/completions", key, chat.Replace("\"m\"", "\"m\",\"stream\":true"), ("Prefer", "respond-async")), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, streaming.StatusCode);
        Assert.Equal("async_not_supported_for_streaming", (await Json(streaming)).GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_running_job_can_be_canceled_and_a_finished_one_deleted()
    {
        await using var rig = await Start();
        var key = Guid.NewGuid();
        using var accepted = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "20000")]), TestContext.Current.CancellationToken);
        var location = accepted.Headers.Location!.ToString();

        using (var cancel = await rig.Client.SendAsync(Get(location, key, HttpMethod.Delete), TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        var canceled = await WaitFor(rig, location, key, "canceled");
        Assert.Equal("canceled", canceled.GetProperty("error").GetProperty("code").GetString());
        using (var result = await rig.Client.SendAsync(Get(location + "/result", key), TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.Gone, result.StatusCode);

        using (var delete = await rig.Client.SendAsync(Get(location, key, HttpMethod.Delete), TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using (var gone = await rig.Client.SendAsync(Get(location, key), TestContext.Current.CancellationToken))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task One_key_cannot_fill_the_gateway_with_jobs()
    {
        await using var rig = await Start(new() { [AsyncJobOptions.MaxPerOwnerKey] = "1" });
        var key = Guid.NewGuid();
        using var first = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "1500")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        using var second = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Equal("too_many_jobs", (await Json(second)).GetProperty("error").GetProperty("code").GetString());
        using var elsewhere = await rig.Client.SendAsync(Post("/v1/audio/songs", Guid.NewGuid(), headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Delay", "100")]), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, elsewhere.StatusCode);
    }

    [Fact]
    public async Task An_answer_larger_than_the_limit_fails_the_job_instead_of_filling_the_database()
    {
        await using var rig = await Start(new() { [AsyncJobOptions.MaxResultMegabytesKey] = "1" });
        var key = Guid.NewGuid();
        using var accepted = await rig.Client.SendAsync(Post("/v1/audio/songs", key, headers: [("Prefer", "respond-async, wait=0"), ("X-Test-Size", (2 * 1024 * 1024).ToString())]), TestContext.Current.CancellationToken);
        var failed = await WaitFor(rig, accepted.Headers.Location!.ToString(), key, "failed");
        Assert.Equal("result_too_large", failed.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task After_a_restart_the_jobs_it_killed_are_failed_and_expired_results_are_deleted()
    {
        await using var rig = await Start();
        using (var scope = rig.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var instance = rig.Jobs.Options.InstanceId;
            db.AsyncJobs.AddRange(
                new AsyncJobRecord { Id = Guid.NewGuid(), OwnerKey = "cred:x", Path = "/v1/audio/songs", Status = "running", InstanceId = instance, ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) },
                new AsyncJobRecord { Id = Guid.NewGuid(), OwnerKey = "cred:x", Path = "/v1/audio/songs", Status = "running", InstanceId = "another-replica", ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1) },
                new AsyncJobRecord { Id = Guid.NewGuid(), OwnerKey = "cred:x", Path = "/v1/audio/songs", Status = "completed", InstanceId = instance, ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1), ResultCiphertext = [1, 2, 3] });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await rig.Jobs.SweepAsync(startup: true, TestContext.Current.CancellationToken);

        using var check = rig.App.Services.CreateScope();
        var rows = check.ServiceProvider.GetRequiredService<GatewayDbContext>().AsyncJobs.ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal("gateway_restarted", rows.Single(row => row.InstanceId == rig.Jobs.Options.InstanceId).ErrorCode);
        Assert.Equal("running", rows.Single(row => row.InstanceId == "another-replica").Status);
    }

    [Theory]
    [InlineData("respond-async", true, null)]
    [InlineData("respond-async, wait=30", true, 30)]
    [InlineData("wait=5; respond-async", true, 5)]
    [InlineData("return=minimal", false, null)]
    [InlineData("", false, null)]
    [InlineData("respond-async, wait=abc", true, null)]
    public void The_prefer_header_is_read_as_rfc_7240_describes(string header, bool respondAsync, int? wait)
    {
        var prefer = AsyncJobMiddleware.Prefer.Parse(header);
        Assert.Equal(respondAsync, prefer.RespondAsync);
        Assert.Equal(wait, prefer.Wait);
    }

    [Fact]
    public void Encrypted_bytes_only_open_with_their_own_job_id()
    {
        var protector = new SensitiveDataProtector(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Authentication:ApiKeyPepper"] = "p" }).Build(),
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Production" });
        var sealedBytes = protector.ProtectBytes(Audio, "job-a");
        Assert.Equal(Audio, protector.UnprotectBytes(sealedBytes, "job-a"));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => protector.UnprotectBytes(sealedBytes, "job-b"));
        Assert.NotEqual(sealedBytes, protector.ProtectBytes(Audio, "job-a"));
    }
}
