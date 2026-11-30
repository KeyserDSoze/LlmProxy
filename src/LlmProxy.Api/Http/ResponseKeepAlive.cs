using System.Diagnostics;
using System.Text;

namespace LlmProxy.Api.Http;

public enum KeepAliveMode
{
    None,
    /// <summary>A JSON answer: after the commit point the response is <c>200</c> with spaces, then the JSON.</summary>
    Json,
    /// <summary>A server-sent-events answer: after the commit point the response is <c>200</c> with comment lines.</summary>
    EventStream
}

/// <summary>
/// Settings of the keep-alive that stops a reverse proxy (Cloudflare Tunnel cuts a response after about 100 seconds of
/// silence) from dropping a request whose model is still working. Binary answers (audio) cannot carry filler bytes and use
/// asynchronous jobs instead.
/// </summary>
public sealed record ResponseKeepAliveOptions(bool Enabled, TimeSpan JsonCommitAfter, TimeSpan EventStreamCommitAfter, TimeSpan Interval)
{
    public const string EnabledKey = "Gateway:KeepAlive:Enabled";
    public const string JsonSecondsKey = "Gateway:KeepAlive:JsonCommitAfterSeconds";
    public const string EventStreamSecondsKey = "Gateway:KeepAlive:EventStreamCommitAfterSeconds";
    public const string IntervalSecondsKey = "Gateway:KeepAlive:IntervalSeconds";
    public static readonly ResponseKeepAliveOptions Default = new(true, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(25));

    public static ResponseKeepAliveOptions From(IConfiguration configuration) => new(
        !bool.TryParse(configuration[EnabledKey], out var enabled) || enabled,
        Seconds(configuration[JsonSecondsKey], Default.JsonCommitAfter, 1, 90),
        Seconds(configuration[EventStreamSecondsKey], Default.EventStreamCommitAfter, 1, 90),
        Seconds(configuration[IntervalSecondsKey], Default.Interval, 1, 90));

    internal static TimeSpan Seconds(string? raw, TimeSpan fallback, int minimum, int maximum) =>
        int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) &&
        seconds >= minimum && seconds <= maximum ? TimeSpan.FromSeconds(seconds) : fallback;

    public TimeSpan CommitAfter(KeepAliveMode mode) => mode == KeepAliveMode.EventStream ? EventStreamCommitAfter : JsonCommitAfter;
}

/// <summary>
/// While the gateway waits for the inference node to answer, sends the response head (<c>200</c>) and then one harmless byte
/// at an interval, so that no proxy in front sees a silent connection. Until the commit point nothing is sent, so a request
/// that fails early still returns its real status code. After it, the status is no longer ours to choose: errors travel in
/// the body (an OpenAI-style error object, or an SSE <c>data:</c> event) and the real status is kept in the metrics.
/// </summary>
public sealed class ResponseKeepAlive
{
    public const string DisabledItem = "llmproxy.keepalive.disabled";
    public const string CommittedItem = "llmproxy.keepalive.committed";
    public const string ContentStartedItem = "llmproxy.keepalive.content";

    private static readonly byte[] JsonFiller = " "u8.ToArray();
    private static readonly byte[] EventFiller = ": keep-alive\n\n"u8.ToArray();

    private readonly HttpContext _context;
    private readonly KeepAliveMode _mode;
    private readonly ResponseKeepAliveOptions _options;
    private readonly Stopwatch _requestClock;
    private CancellationTokenSource? _stop;
    private Task _loop = Task.CompletedTask;

    public ResponseKeepAlive(HttpContext context, KeepAliveMode mode, ResponseKeepAliveOptions options, Stopwatch requestClock)
    {
        _context = context;
        _options = options;
        _requestClock = requestClock;
        _mode = context.Items.ContainsKey(DisabledItem) || !options.Enabled ? KeepAliveMode.None : mode;
    }

    public KeepAliveMode Mode => _mode;

    /// <summary>The head was sent by the keep-alive, so the status code can no longer change.</summary>
    public bool Committed => _context.Items.ContainsKey(CommittedItem);

    /// <summary>Real content (not filler) has been written after the commit.</summary>
    public bool ContentStarted => _context.Items.ContainsKey(ContentStartedItem);

    public static bool IsCommitted(HttpContext context) => context.Items.ContainsKey(CommittedItem);

    public static KeepAliveMode ModeFor(bool eventStream) => eventStream ? KeepAliveMode.EventStream : KeepAliveMode.Json;

    /// <summary>Runs <paramref name="work"/> (the wait for the node) with the keep-alive active; it is stopped before any exception propagates.</summary>
    public async Task<T> WhileWaitingAsync<T>(Func<Task<T>> work)
    {
        Start();
        try { return await work(); }
        finally { await StopAsync(); }
    }

    private void Start()
    {
        if (_mode == KeepAliveMode.None || _context.Response.HasStarted && !Committed) return;
        _stop = new CancellationTokenSource();
        _loop = RunAsync(_stop.Token);
    }

    private async Task StopAsync()
    {
        if (_stop is null) return;
        _stop.Cancel();
        try { await _loop; } catch { /* the loop never throws; a client that left is seen by the caller */ }
        _stop.Dispose();
        _stop = null;
    }

    private async Task RunAsync(CancellationToken stop)
    {
        try
        {
            if (!Committed)
            {
                var wait = _options.CommitAfter(_mode) - _requestClock.Elapsed;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, stop);
                await CommitAsync();
            }
            while (!stop.IsCancellationRequested)
            {
                await WriteFillerAsync();
                await Task.Delay(_options.Interval, stop);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) when (_context.RequestAborted.IsCancellationRequested || _context.Response.HasStarted) { }
    }

    private async Task CommitAsync()
    {
        var response = _context.Response;
        if (response.HasStarted) return;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = _mode == KeepAliveMode.EventStream ? "text/event-stream" : "application/json";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        _context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        // Sent for real now: from here the status code is final, whatever happens next.
        await response.StartAsync(_context.RequestAborted);
        _context.Items[CommittedItem] = true;
    }

    private async Task WriteFillerAsync()
    {
        var filler = _mode == KeepAliveMode.EventStream ? EventFiller : JsonFiller;
        await _context.Response.Body.WriteAsync(filler, _context.RequestAborted);
        await _context.Response.Body.FlushAsync(_context.RequestAborted);
    }

    public static void MarkContentStarted(HttpContext context)
    {
        if (IsCommitted(context)) context.Items[ContentStartedItem] = true;
    }

    /// <summary>
    /// Writes a gateway error after the status code was committed: an OpenAI-style error object as JSON, or as an SSE event
    /// followed by <c>[DONE]</c>. Returns false when the response is not in the committed state (the caller answers normally).
    /// </summary>
    public static async Task<bool> TryWriteCommittedErrorAsync(HttpContext context, string rawErrorJson)
    {
        if (!IsCommitted(context) || context.Items.ContainsKey(ContentStartedItem)) return false;
        var eventStream = context.Response.ContentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true;
        var bytes = Encoding.UTF8.GetBytes(eventStream ? $"data: {rawErrorJson}\n\ndata: [DONE]\n\n" : rawErrorJson);
        await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
        context.Items[ContentStartedItem] = true;
        return true;
    }
}
