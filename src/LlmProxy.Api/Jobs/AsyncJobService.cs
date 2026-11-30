using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Jobs;

/// <summary>What a finished job answered: exactly what a synchronous call would have returned.</summary>
public sealed record JobOutcome(int StatusCode, string? ContentType, IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>What the caller asked to run in the background.</summary>
public sealed record JobSpec(string OwnerKey, string Path, string PathAndQuery, Uri BaseAddress, string? Host, string? ContentType,
    IReadOnlyList<KeyValuePair<string, string[]>> Headers, byte[] Body, string? LogicalModel);

/// <param name="WaitInline">Waits a short time for the answer; null result means the job is still running and now belongs to polling.</param>
public sealed record JobStart(AsyncJobRecord? Job, string? RejectedCode, string? RejectedMessage,
    Func<TimeSpan, CancellationToken, Task<JobOutcome?>>? WaitInline = null);

/// <summary>
/// Runs long requests in the background. The job calls the gateway's own public route over loopback with the caller's original
/// headers, so authentication, governance, routing, capacity, metrics and content logging are exactly the ones of a normal call and
/// nothing is counted twice. The answer is kept encrypted until the owner downloads it or it expires.
/// </summary>
public sealed class AsyncJobService : IDisposable
{
    public const string InnerHeader = "X-LlmProxy-Async-Inner";
    private static readonly HashSet<string> NotForwarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection", "Keep-Alive", "Proxy-Connection", "TE", "Trailer",
        "Upgrade", "Expect", "Prefer", "Accept-Encoding", "Range", "If-None-Match", "If-Modified-Since", InnerHeader
    };
    private static readonly string[] KeptResponseHeaders =
        ["Content-Disposition", "Cache-Control", "X-LlmProxy-Request-Id", "X-Audio-Format", "X-Audio-Duration", "X-Audio-Seed", "Retry-After"];

    private sealed class Running(Guid id, string owner)
    {
        public Guid Id { get; } = id;
        public string Owner { get; } = owner;
        public CancellationTokenSource Cts { get; } = new();
        public TaskCompletionSource<JobOutcome> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>1 the original request may still take the answer inline (until it gives up), 2 it gave up, 3 the answer was handed over.</summary>
        public int InlineState = 1;
        public bool UserCanceled;
    }

    private readonly ConcurrentDictionary<Guid, Running> _running = new();
    private readonly IServiceScopeFactory _scopes;
    private readonly SensitiveDataProtector _protector;
    private readonly ILogger<AsyncJobService> _logger;
    private readonly HttpClient _loopback;
    private readonly byte[] _innerSecret = RandomNumberGenerator.GetBytes(32);

    public AsyncJobService(IServiceScopeFactory scopes, IConfiguration configuration, SensitiveDataProtector protector, ILogger<AsyncJobService> logger)
    {
        _scopes = scopes;
        _protector = protector;
        _logger = logger;
        Options = AsyncJobOptions.From(configuration);
        _loopback = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            // The target is this very process on loopback: its certificate (if any) cannot match 127.0.0.1.
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public AsyncJobOptions Options { get; }
    public string InnerSecret => Convert.ToHexString(_innerSecret);

    public bool IsInnerRequest(string? supplied) =>
        !string.IsNullOrEmpty(supplied) && supplied.Length == _innerSecret.Length * 2 &&
        CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(supplied), System.Text.Encoding.ASCII.GetBytes(InnerSecret));

    public async Task<JobStart> StartAsync(JobSpec spec, CancellationToken cancellationToken)
    {
        if (_running.Count >= Options.MaxRunning)
            return new JobStart(null, "job_queue_full", "The gateway is already running as many background jobs as it allows. Retry shortly.");
        if (_running.Values.Count(job => job.Owner == spec.OwnerKey) >= Options.MaxPerOwner)
            return new JobStart(null, "too_many_jobs", $"At most {Options.MaxPerOwner} jobs of one key can run at the same time. Wait for one to finish or cancel it.");

        var record = new AsyncJobRecord
        {
            Id = Guid.NewGuid(), OwnerKey = spec.OwnerKey, Path = spec.Path, LogicalModel = spec.LogicalModel, Status = "running",
            CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow + Options.Retention + Options.MaxDuration,
            InstanceId = Options.InstanceId
        };
        using (var scope = _scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            db.AsyncJobs.Add(record);
            await db.SaveChangesAsync(cancellationToken);
        }

        var job = new Running(record.Id, spec.OwnerKey);
        _running[record.Id] = job;
        _ = Task.Run(() => RunAsync(job, spec));
        return new JobStart(record, null, null, (wait, token) => WaitInlineAsync(job, wait, token));
    }

    /// <summary>
    /// Waits for the job for a short time so a request that finishes quickly (or fails at once) is answered directly.
    /// Null means the job is still running and now belongs to the caller's polling.
    /// </summary>
    private static async Task<JobOutcome?> WaitInlineAsync(Running job, TimeSpan wait, CancellationToken cancellationToken)
    {
        try
        {
            if (wait > TimeSpan.Zero)
            {
                var finished = await Task.WhenAny(job.Done.Task, Task.Delay(wait, cancellationToken));
                if (finished == job.Done.Task) return await job.Done.Task;
            }
        }
        catch (OperationCanceledException) { /* the caller left: the job goes on */ }
        // Gave up waiting: the runner keeps the result for polling, unless it just handed it over.
        return Interlocked.CompareExchange(ref job.InlineState, 2, 1) == 1 ? null : await job.Done.Task;
    }

    private async Task RunAsync(Running job, JobSpec spec)
    {
        JobOutcome? outcome = null;
        string? errorCode = null;
        var status = "failed";
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(job.Cts.Token);
            deadline.CancelAfter(Options.MaxDuration);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(spec.BaseAddress, spec.PathAndQuery))
            {
                Content = new ByteArrayContent(spec.Body)
            };
            if (spec.ContentType is not null && MediaTypeHeaderValue.TryParse(spec.ContentType, out var contentType))
                request.Content.Headers.ContentType = contentType;
            foreach (var header in spec.Headers)
                if (!NotForwarded.Contains(header.Key))
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (!string.IsNullOrEmpty(spec.Host)) request.Headers.Host = spec.Host;
            request.Headers.TryAddWithoutValidation(InnerHeader, InnerSecret);

            using var response = await _loopback.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(chunk, deadline.Token);
                if (read == 0) break;
                if (buffer.Length + read > Options.MaxResultBytes) throw new InvalidDataException("result_too_large");
                buffer.Write(chunk, 0, read);
            }

            var kept = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in KeptResponseHeaders)
                if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
                    kept[name] = string.Join(", ", values);
            outcome = new JobOutcome((int)response.StatusCode, response.Content.Headers.ContentType?.ToString(), kept, buffer.ToArray());
            status = response.IsSuccessStatusCode ? "completed" : "failed";
            if (!response.IsSuccessStatusCode) errorCode = "upstream_" + (int)response.StatusCode;
        }
        catch (OperationCanceledException) when (job.UserCanceled) { status = "canceled"; errorCode = "canceled"; }
        catch (OperationCanceledException) { errorCode = "job_timeout"; }
        catch (InvalidDataException) { errorCode = "result_too_large"; }
        catch (Exception exception)
        {
            errorCode = "job_failed";
            _logger.LogWarning("Background job {JobId} failed: {Error}", job.Id, exception.GetType().Name);
        }

        try
        {
            await FinishAsync(job, status, errorCode, outcome);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Background job {JobId} finished but its state could not be saved.", job.Id);
        }
        finally
        {
            _running.TryRemove(job.Id, out _);
            job.Done.TrySetResult(outcome ?? new JobOutcome(502, "application/json", new Dictionary<string, string>(),
                JsonSerializer.SerializeToUtf8Bytes(new { error = new { message = "The background job did not complete.", type = "gateway_error", code = errorCode ?? "job_failed" } })));
            job.Cts.Dispose();
        }
    }

    private async Task FinishAsync(Running job, string status, string? errorCode, JobOutcome? outcome)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var record = await db.AsyncJobs.FirstOrDefaultAsync(item => item.Id == job.Id);
        if (record is null) return;

        // The original request is still waiting and takes the answer straight away: there is nothing to keep.
        if (outcome is not null && status == "completed" && Interlocked.CompareExchange(ref job.InlineState, 3, 1) == 1)
        {
            db.AsyncJobs.Remove(record);
            await db.SaveChangesAsync();
            return;
        }
        record.Status = status;
        record.ErrorCode = errorCode;
        record.CompletedAtUtc = DateTimeOffset.UtcNow;
        record.ExpiresAtUtc = DateTimeOffset.UtcNow + Options.Retention;
        if (outcome is not null)
        {
            record.ResultStatusCode = outcome.StatusCode;
            record.ResultContentType = outcome.ContentType is { Length: > 200 } ct ? ct[..200] : outcome.ContentType;
            record.ResultHeadersJson = JsonSerializer.Serialize(outcome.Headers);
            record.ResultLength = outcome.Body.LongLength;
            record.ResultCiphertext = _protector.ProtectBytes(outcome.Body, Purpose(job.Id));
        }
        await db.SaveChangesAsync();

        // A caller that is still waiting inline for a failure gets it directly as well.
        Interlocked.CompareExchange(ref job.InlineState, 3, 1);
    }

    private static string Purpose(Guid id) => "llmproxy-async-job-result:" + id.ToString("N");

    public async Task<AsyncJobRecord?> GetAsync(string owner, Guid id, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var record = await db.AsyncJobs.AsNoTracking().Where(item => item.Id == id && item.OwnerKey == owner)
            .Select(item => new AsyncJobRecord
            {
                Id = item.Id, OwnerKey = item.OwnerKey, Path = item.Path, LogicalModel = item.LogicalModel, Status = item.Status,
                CreatedAtUtc = item.CreatedAtUtc, CompletedAtUtc = item.CompletedAtUtc, ExpiresAtUtc = item.ExpiresAtUtc,
                InstanceId = item.InstanceId, ResultStatusCode = item.ResultStatusCode, ResultContentType = item.ResultContentType,
                ResultLength = item.ResultLength, ErrorCode = item.ErrorCode
            }).FirstOrDefaultAsync(cancellationToken);
        return record is not null && record.Status != "running" && record.ExpiresAtUtc < DateTimeOffset.UtcNow ? null : record;
    }

    public async Task<IReadOnlyList<AsyncJobRecord>> ListAsync(string owner, int limit, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var now = DateTimeOffset.UtcNow;
        return await db.AsyncJobs.AsNoTracking().Where(item => item.OwnerKey == owner && (item.Status == "running" || item.ExpiresAtUtc >= now))
            .OrderByDescending(item => item.CreatedAtUtc).Take(Math.Clamp(limit, 1, 100))
            .Select(item => new AsyncJobRecord
            {
                Id = item.Id, OwnerKey = item.OwnerKey, Path = item.Path, LogicalModel = item.LogicalModel, Status = item.Status,
                CreatedAtUtc = item.CreatedAtUtc, CompletedAtUtc = item.CompletedAtUtc, ExpiresAtUtc = item.ExpiresAtUtc,
                InstanceId = item.InstanceId, ResultStatusCode = item.ResultStatusCode, ResultContentType = item.ResultContentType,
                ResultLength = item.ResultLength, ErrorCode = item.ErrorCode
            }).ToListAsync(cancellationToken);
    }

    /// <summary>The stored answer of a finished job; null when there is none (still running, canceled, expired or not yours).</summary>
    public async Task<(AsyncJobRecord Record, JobOutcome? Outcome)?> GetResultAsync(string owner, Guid id, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var record = await db.AsyncJobs.AsNoTracking().FirstOrDefaultAsync(item => item.Id == id && item.OwnerKey == owner, cancellationToken);
        if (record is null || record.Status != "running" && record.ExpiresAtUtc < DateTimeOffset.UtcNow) return null;
        if (record.ResultCiphertext is null) return (record, null);
        byte[] body;
        try { body = _protector.UnprotectBytes(record.ResultCiphertext, Purpose(id)); }
        catch (CryptographicException) { return (record, null); }
        var headers = string.IsNullOrEmpty(record.ResultHeadersJson)
            ? new Dictionary<string, string>()
            : JsonSerializer.Deserialize<Dictionary<string, string>>(record.ResultHeadersJson) ?? new Dictionary<string, string>();
        return (record, new JobOutcome(record.ResultStatusCode ?? 200, record.ResultContentType, headers, body));
    }

    /// <summary>Cancels a running job (this gateway replica only) or deletes a finished one with its stored result.</summary>
    public async Task<string> CancelAsync(string owner, Guid id, CancellationToken cancellationToken)
    {
        if (_running.TryGetValue(id, out var job))
        {
            if (job.Owner != owner) return "not_found";
            job.UserCanceled = true;
            job.Cts.Cancel();
            return "canceling";
        }
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var record = await db.AsyncJobs.FirstOrDefaultAsync(item => item.Id == id && item.OwnerKey == owner, cancellationToken);
        if (record is null) return "not_found";
        if (record.Status == "running") return "runs_elsewhere";
        db.AsyncJobs.Remove(record);
        await db.SaveChangesAsync(cancellationToken);
        return "deleted";
    }

    /// <summary>
    /// At start-up a job this replica left running died with the process. Any running job past its deadline is dead as well
    /// (a replaced container has a different name). Finished jobs past their retention are deleted with their results.
    /// </summary>
    public async Task SweepAsync(bool startup, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var now = DateTimeOffset.UtcNow;
        var staleBefore = now - Options.MaxDuration - TimeSpan.FromMinutes(5);
        var dead = await db.AsyncJobs.Where(item => item.Status == "running" &&
            (item.CreatedAtUtc < staleBefore || startup && item.InstanceId == Options.InstanceId)).ToListAsync(cancellationToken);
        foreach (var item in dead)
        {
            if (_running.ContainsKey(item.Id)) continue;
            item.Status = "failed";
            item.ErrorCode = "gateway_restarted";
            item.CompletedAtUtc = now;
            item.ExpiresAtUtc = now + Options.Retention;
        }
        db.AsyncJobs.RemoveRange(await db.AsyncJobs.Where(item => item.Status != "running" && item.ExpiresAtUtc < now).ToListAsync(cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
    }

    public void Dispose() => _loopback.Dispose();
}
