using System.Diagnostics;
using LlmProxy.Api.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LlmProxy.UnitTests.Api;

public sealed class ResponseKeepAliveTests
{
    private static readonly ResponseKeepAliveOptions Quick =
        new(true, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(100));

    /// <summary>A gateway endpoint in miniature: waits for "the model", then answers like the real handlers do.</summary>
    private static async Task<(WebApplication App, HttpClient Client)> Start(ResponseKeepAliveOptions options, Func<HttpContext, Task>? onCommittedAnswer = null)
    {
        var builder = WebApplication.CreateBuilder();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapPost("/work", async (HttpContext context) =>
        {
            var clock = Stopwatch.StartNew();
            var mode = context.Request.Query["mode"] == "sse" ? KeepAliveMode.EventStream : KeepAliveMode.Json;
            if (context.Request.Query.ContainsKey("off")) context.Items[ResponseKeepAlive.DisabledItem] = true;
            var keepAlive = new ResponseKeepAlive(context, mode, options, clock);
            var delay = int.Parse(context.Request.Query["ms"]!);
            await keepAlive.WhileWaitingAsync(async () => { await Task.Delay(delay, context.RequestAborted); return 0; });

            if (context.Request.Query.ContainsKey("fail"))
            {
                // What a handler does when the node fails: a real status before the commit, an error in the body after it.
                if (!context.Response.HasStarted) { context.Response.StatusCode = 503; await context.Response.WriteAsync("{\"error\":\"down\"}"); }
                else await ResponseKeepAlive.TryWriteCommittedErrorAsync(context, "{\"error\":{\"code\":\"upstream_error\"}}");
                return;
            }
            if (!context.Response.HasStarted) { context.Response.StatusCode = 200; context.Response.ContentType = mode == KeepAliveMode.EventStream ? "text/event-stream" : "application/json"; }
            ResponseKeepAlive.MarkContentStarted(context);
            await context.Response.WriteAsync(mode == KeepAliveMode.EventStream ? "data: {\"ok\":true}\n\n" : "{\"ok\":true}");
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(20) });
    }

    private static async Task<(HttpResponseMessage Response, TimeSpan HeadersAfter, string Body)> Call(HttpClient client, string query)
    {
        var clock = Stopwatch.StartNew();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/work?" + query);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var headers = clock.Elapsed;
        return (response, headers, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_slow_json_answer_gets_its_status_early_then_spaces_then_the_json_which_still_parses()
    {
        var (app, client) = await Start(Quick);
        try
        {
            var (response, headersAfter, body) = await Call(client, "ms=1200");
            Assert.Equal(200, (int)response.StatusCode);
            Assert.True(headersAfter < TimeSpan.FromMilliseconds(900), $"head arrived after {headersAfter}");
            Assert.StartsWith(" ", body);
            Assert.True(body.Length - body.TrimStart().Length >= 3, "several filler bytes while waiting");
            Assert.True(System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("ok").GetBoolean());
        }
        finally { client.Dispose(); await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public async Task A_slow_event_stream_gets_comment_lines_that_clients_ignore_then_the_data()
    {
        var (app, client) = await Start(Quick);
        try
        {
            var (response, headersAfter, body) = await Call(client, "ms=900&mode=sse");
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            Assert.True(headersAfter < TimeSpan.FromMilliseconds(600));
            Assert.Contains(": keep-alive\n\n", body);
            Assert.EndsWith("data: {\"ok\":true}\n\n", body);
            Assert.All(body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries), block => Assert.True(block.StartsWith(':') || block.StartsWith("data:")));
        }
        finally { client.Dispose(); await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public async Task A_request_that_answers_before_the_commit_point_is_not_touched()
    {
        var (app, client) = await Start(Quick);
        try
        {
            var (response, _, body) = await Call(client, "ms=50");
            Assert.Equal(200, (int)response.StatusCode);
            Assert.Equal("{\"ok\":true}", body);
        }
        finally { client.Dispose(); await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public async Task An_early_failure_keeps_its_real_status_code()
    {
        var (app, client) = await Start(Quick);
        try
        {
            var (response, _, body) = await Call(client, "ms=50&fail=1");
            Assert.Equal(503, (int)response.StatusCode);
            Assert.Equal("{\"error\":\"down\"}", body);
        }
        finally { client.Dispose(); await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public async Task A_late_failure_travels_in_the_body_as_an_error_object_or_an_event()
    {
        var (app, client) = await Start(Quick);
        try
        {
            var (json, _, jsonBody) = await Call(client, "ms=900&fail=1");
            Assert.Equal(200, (int)json.StatusCode);
            Assert.Equal("upstream_error", System.Text.Json.JsonDocument.Parse(jsonBody).RootElement.GetProperty("error").GetProperty("code").GetString());

            var (_, _, sseBody) = await Call(client, "ms=900&fail=1&mode=sse");
            Assert.Contains("data: {\"error\":{\"code\":\"upstream_error\"}}\n\ndata: [DONE]\n\n", sseBody);
        }
        finally { client.Dispose(); await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public async Task The_keep_alive_can_be_switched_off_globally_or_for_one_request()
    {
        var (app, client) = await Start(Quick with { Enabled = false });
        var (other, otherClient) = await Start(Quick);
        try
        {
            var (_, _, body) = await Call(client, "ms=700");
            Assert.Equal("{\"ok\":true}", body);
            var (_, _, one) = await Call(otherClient, "ms=700&off=1");
            Assert.Equal("{\"ok\":true}", one);
        }
        finally { client.Dispose(); otherClient.Dispose(); await app.StopAsync(TestContext.Current.CancellationToken); await other.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public void Settings_read_from_configuration_with_safe_bounds()
    {
        var empty = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        Assert.Equal(ResponseKeepAliveOptions.Default, ResponseKeepAliveOptions.From(empty));
        var custom = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ResponseKeepAliveOptions.EnabledKey] = "false", [ResponseKeepAliveOptions.JsonSecondsKey] = "45",
            [ResponseKeepAliveOptions.EventStreamSecondsKey] = "999", [ResponseKeepAliveOptions.IntervalSecondsKey] = "20"
        }).Build();
        var options = ResponseKeepAliveOptions.From(custom);
        Assert.False(options.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(45), options.JsonCommitAfter);
        Assert.Equal(TimeSpan.FromSeconds(15), options.EventStreamCommitAfter);
        Assert.Equal(TimeSpan.FromSeconds(20), options.Interval);
    }
}
