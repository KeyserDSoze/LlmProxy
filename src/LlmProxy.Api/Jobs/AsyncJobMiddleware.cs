using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using LlmProxy.Api.Http;
using LlmProxy.Api.Multimodal;
using LlmProxy.Api.OpenAi;
using LlmProxy.Api.Security;

namespace LlmProxy.Api.Jobs;

/// <summary>
/// <c>Prefer: respond-async</c> (RFC 7240) runs a long request in the background: the caller gets <c>202</c> with a job to poll
/// instead of holding a connection that a reverse proxy cuts after about 100 seconds. <c>wait=N</c> keeps the connection for up
/// to N seconds so a quick request (or an immediate error) is still answered directly. Songs are always asynchronous.
/// </summary>
public sealed class AsyncJobMiddleware(RequestDelegate next)
{
    private const int MaxBodyBytes = 32 * 1024 * 1024;
    private static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(55);

    private static readonly HashSet<string> PublicPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/v1/chat/completions", "/v1/responses", "/v1/images/generations", "/v1/audio/speech", "/v1/audio/songs",
        "/v1/audio/transcriptions", "/v1/audio/translations", "/v1/embeddings"
    };
    private static readonly HashSet<string> AdminPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/admin/testing/images", "/api/admin/testing/speech", "/api/admin/testing/songs",
        "/api/admin/testing/transcriptions", "/api/admin/testing/embeddings"
    };

    public async Task InvokeAsync(HttpContext context, AsyncJobService jobs)
    {
        var path = context.Request.Path.Value?.TrimEnd('/') ?? string.Empty;
        var admin = AdminPaths.Contains(path);
        if (!HttpMethods.IsPost(context.Request.Method) || !admin && !PublicPaths.Contains(path))
        {
            await next(context);
            return;
        }

        // The job's own call comes back through this same pipeline: it is the real request, answered as usual.
        if (context.Request.Headers.TryGetValue(AsyncJobService.InnerHeader, out var inner) && jobs.IsInnerRequest(inner.ToString()))
        {
            context.Items[ResponseKeepAlive.DisabledItem] = true;
            await next(context);
            return;
        }

        var always = path.EndsWith("/songs", StringComparison.OrdinalIgnoreCase);
        var prefer = Prefer.Parse(context.Request.Headers["Prefer"].ToString());
        if (!prefer.RespondAsync && !always)
        {
            await next(context);
            return;
        }

        var owner = OwnerOf(context, admin);
        if (owner is null)
        {
            await next(context);
            return;
        }

        byte[] body;
        try { body = await MultimodalEndpoints.ReadBoundedAsync(context.Request.Body, MaxBodyBytes, context.RequestAborted); }
        catch (InvalidDataException)
        {
            await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "payload_too_large", "The request is too large to run in the background.");
            return;
        }

        string? model = null;
        if (context.Request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject json)
                {
                    model = json["model"] is JsonValue name && name.TryGetValue<string>(out var value) ? value : null;
                    if (json["stream"] is JsonValue stream && stream.TryGetValue<bool>(out var streaming) && streaming)
                    {
                        await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "async_not_supported_for_streaming",
                            "A streamed answer cannot run in the background. Remove stream, or remove Prefer: respond-async.");
                        return;
                    }
                }
            }
            catch (JsonException) { /* the real handler reports the malformed body */ }
        }

        var host = context.Request.Host.HasValue ? context.Request.Host.Value : null;
        var spec = new JobSpec(owner, path, context.Request.PathBase + context.Request.Path + context.Request.QueryString,
            LoopbackAddress(context), host, context.Request.ContentType,
            context.Request.Headers.Select(header => new KeyValuePair<string, string[]>(header.Key, header.Value.ToArray()!)).ToList(),
            body, model is { Length: > 160 } ? model[..160] : model);
        var start = await jobs.StartAsync(spec, context.RequestAborted);
        if (start.Job is null)
        {
            context.Response.Headers.RetryAfter = "10";
            await WriteErrorAsync(context, StatusCodes.Status429TooManyRequests, start.RejectedCode!, start.RejectedMessage!);
            return;
        }

        var wait = prefer.Wait is int seconds ? TimeSpan.FromSeconds(Math.Clamp(seconds, 0, (int)MaxWait.TotalSeconds)) : DefaultWait;
        var outcome = await start.WaitInline!(wait, context.RequestAborted);
        if (outcome is not null)
        {
            await WriteOutcomeAsync(context, outcome);
            return;
        }

        var jobUrl = admin ? $"/api/admin/testing/jobs/{JobIds.Format(start.Job.Id)}" : $"/v1/jobs/{JobIds.Format(start.Job.Id)}";
        context.Response.StatusCode = StatusCodes.Status202Accepted;
        context.Response.Headers.Location = jobUrl;
        context.Response.Headers.RetryAfter = "5";
        context.Response.Headers["Preference-Applied"] = "respond-async";
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(
            AsyncJobEndpoints.Describe(start.Job, jobUrl, jobs.Options), ModelDetails.Json));
    }

    internal static string? OwnerOf(HttpContext context, bool admin)
    {
        if (admin)
        {
            var subject = context.User.FindFirst("oid")?.Value ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? context.User.Identity?.Name ?? "anonymous";
            return "admin:" + (subject.Length > 100 ? subject[..100] : subject);
        }
        return context.Items.TryGetValue(InferenceApiKeyMiddleware.ApiCredentialIdItem, out var credential) && credential is Guid id
            ? "cred:" + id : null;
    }

    private static Uri LoopbackAddress(HttpContext context)
    {
        var address = context.Connection.LocalIpAddress;
        string host = "127.0.0.1";
        if (address is not null && !System.Net.IPAddress.IsLoopback(address) && !address.Equals(System.Net.IPAddress.Any) && !address.Equals(System.Net.IPAddress.IPv6Any))
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            host = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
        }
        var port = context.Connection.LocalPort > 0 ? context.Connection.LocalPort : context.Request.Host.Port ?? 8080;
        return new Uri($"{context.Request.Scheme}://{host}:{port}");
    }

    internal static async Task WriteOutcomeAsync(HttpContext context, JobOutcome outcome)
    {
        context.Response.StatusCode = outcome.StatusCode;
        if (outcome.ContentType is not null) context.Response.ContentType = outcome.ContentType;
        foreach (var header in outcome.Headers) context.Response.Headers[header.Key] = header.Value;
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.Body.WriteAsync(outcome.Body, context.RequestAborted);
    }

    internal static Task WriteErrorAsync(HttpContext context, int status, string code, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsJsonAsync(new { error = new { message, type = "invalid_request_error", code } });
    }

    /// <summary>The parts of <c>Prefer</c> (RFC 7240) this gateway understands: <c>respond-async</c> and <c>wait=N</c>.</summary>
    internal readonly record struct Prefer(bool RespondAsync, int? Wait)
    {
        public static Prefer Parse(string header)
        {
            var respondAsync = false;
            int? wait = null;
            foreach (var part in header.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Equals("respond-async", StringComparison.OrdinalIgnoreCase)) respondAsync = true;
                else if (part.StartsWith("wait=", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(part[5..].Trim('"'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                    wait = seconds;
            }
            return new Prefer(respondAsync, wait);
        }
    }
}

internal static class JobIds
{
    public static string Format(Guid id) => "job_" + id.ToString("N");

    public static bool TryParse(string? value, out Guid id)
    {
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.StartsWith("job_", StringComparison.OrdinalIgnoreCase) ? value[4..] : value;
        return Guid.TryParse(text, out id);
    }
}
