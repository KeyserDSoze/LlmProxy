using System.Text.Json;
using LlmProxy.Api.OpenAi;
using LlmProxy.Infrastructure.Persistence;

namespace LlmProxy.Api.Jobs;

/// <summary>Polling, download and cancel for background jobs: <c>/v1/jobs</c> for API keys, <c>/api/admin/testing/jobs</c> for the Playground.</summary>
public static class AsyncJobEndpoints
{
    public static IEndpointRouteBuilder MapAsyncJobEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/v1/jobs");
        Map(group, admin: false);
        return endpoints;
    }

    public static void MapAdmin(RouteGroupBuilder group) => Map(group.MapGroup("/jobs"), admin: true);

    private static void Map(RouteGroupBuilder group, bool admin)
    {
        var baseUrl = admin ? "/api/admin/testing/jobs" : "/v1/jobs";
        group.MapGet("", async (HttpContext context, AsyncJobService jobs) =>
        {
            if (AsyncJobMiddleware.OwnerOf(context, admin) is not { } owner) return Unauthorized();
            var list = await jobs.ListAsync(owner, 50, context.RequestAborted);
            return Json(new
            {
                @object = "list",
                data = list.Select(job => Describe(job, $"{baseUrl}/{JobIds.Format(job.Id)}", jobs.Options)).ToArray()
            });
        });

        group.MapGet("{id}", async (string id, HttpContext context, AsyncJobService jobs) =>
        {
            if (AsyncJobMiddleware.OwnerOf(context, admin) is not { } owner) return Unauthorized();
            if (!JobIds.TryParse(id, out var jobId) || await jobs.GetAsync(owner, jobId, context.RequestAborted) is not { } job)
                return NotFound();
            context.Response.Headers.CacheControl = "no-store";
            if (job.Status == "running") context.Response.Headers.RetryAfter = "5";
            return Json(Describe(job, $"{baseUrl}/{JobIds.Format(job.Id)}", jobs.Options));
        });

        group.MapGet("{id}/result", async (string id, HttpContext context, AsyncJobService jobs) =>
        {
            if (AsyncJobMiddleware.OwnerOf(context, admin) is not { } owner) return Unauthorized();
            if (!JobIds.TryParse(id, out var jobId) || await jobs.GetResultAsync(owner, jobId, context.RequestAborted) is not { } found)
                return NotFound();
            var (job, outcome) = found;
            if (job.Status == "running")
            {
                context.Response.Headers.RetryAfter = "5";
                return Error(StatusCodes.Status409Conflict, "job_not_finished", "The job is still running. Poll its status and retry.");
            }
            if (outcome is null)
                return Error(job.Status == "canceled" ? StatusCodes.Status410Gone : StatusCodes.Status502BadGateway,
                    job.ErrorCode ?? "job_failed", job.Status == "canceled" ? "The job was canceled." : "The job did not produce a result.");
            return new JobOutcomeResult(outcome, JobIds.Format(job.Id));
        });

        group.MapDelete("{id}", async (string id, HttpContext context, AsyncJobService jobs) =>
        {
            if (AsyncJobMiddleware.OwnerOf(context, admin) is not { } owner) return Unauthorized();
            if (!JobIds.TryParse(id, out var jobId)) return NotFound();
            return await jobs.CancelAsync(owner, jobId, context.RequestAborted) switch
            {
                "canceling" => Results.Json(new { id = JobIds.Format(jobId), @object = "llmproxy.job", status = "canceling" }, statusCode: StatusCodes.Status202Accepted),
                "deleted" => Results.NoContent(),
                "runs_elsewhere" => Error(StatusCodes.Status409Conflict, "job_runs_elsewhere", "The job runs on another gateway instance and cannot be canceled from this one."),
                _ => NotFound()
            };
        });
    }

    /// <summary>What a client reads about a job (snake_case, like the rest of the model endpoints).</summary>
    internal static object Describe(AsyncJobRecord job, string url, AsyncJobOptions options)
    {
        var finished = job.Status != "running";
        var elapsed = ((job.CompletedAtUtc ?? DateTimeOffset.UtcNow) - job.CreatedAtUtc).TotalSeconds;
        return new
        {
            id = JobIds.Format(job.Id),
            @object = "llmproxy.job",
            status = job.Status,
            endpoint = job.Path,
            model = job.LogicalModel,
            created_at = job.CreatedAtUtc.ToUnixTimeSeconds(),
            completed_at = job.CompletedAtUtc?.ToUnixTimeSeconds(),
            expires_at = finished ? job.ExpiresAtUtc.ToUnixTimeSeconds() : (long?)null,
            elapsed_seconds = Math.Round(Math.Max(0, elapsed), 1),
            http_status = job.ResultStatusCode,
            content_type = job.ResultContentType,
            result_bytes = job.ResultLength,
            error = job.ErrorCode is null ? null : new { code = job.ErrorCode },
            url,
            result_url = finished && job.ResultLength is not null ? url + "/result" : null
        };
    }

    private static IResult Json(object value) => Results.Text(JsonSerializer.Serialize(value, ModelDetails.Json), "application/json");
    private static IResult Unauthorized() => Error(StatusCodes.Status401Unauthorized, "invalid_api_key", "A valid credential is required.");
    private static IResult NotFound() => Error(StatusCodes.Status404NotFound, "job_not_found", "No such job, or it expired.");
    private static IResult Error(int status, string code, string message) =>
        Results.Json(new { error = new { message, type = "invalid_request_error", code } }, statusCode: status);
}

internal sealed class JobOutcomeResult(JobOutcome outcome, string jobId) : IResult
{
    public async Task ExecuteAsync(HttpContext context)
    {
        context.Response.Headers["X-LlmProxy-Job-Id"] = jobId;
        await AsyncJobMiddleware.WriteOutcomeAsync(context, outcome);
    }
}
