using System.Text.Json;
using LlmProxy.Domain.Nodes;
using LlmProxy.Infrastructure.Persistence;
using LlmProxy.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace LlmProxy.Api.Admin;

/// <summary>
/// Updates serving engines at the time the administrator chose. For each due policy it asks the Agent to pull (or rebuild)
/// the image, waits for the result and records it. A running model keeps the image it started from, so an update never
/// interrupts inference; models pick the new engine the next time they start. Replicas never act twice: a policy is
/// claimed with a single conditional UPDATE before anything is sent.
/// </summary>
public sealed class RuntimeEngineUpdateWorker(IServiceScopeFactory scopes, ILogger<RuntimeEngineUpdateWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaxJobTime = TimeSpan.FromMinutes(90);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunDueAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Engine auto-update pass failed."); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunDueAsync(CancellationToken token)
    {
        List<(Guid NodeId, string EngineId)> due;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var now = DateTimeOffset.UtcNow;
            due = (await db.RuntimeEnginePolicies.AsNoTracking().Where(policy => policy.AutoUpdate).ToListAsync(token))
                .Where(policy => RuntimeEngineSchedule.IsDue(policy, now))
                .Select(policy => (policy.NodeId, policy.EngineId)).ToList();
        }

        // One node at a time: an Agent runs one engine operation at a time. Own schedules first, then the server rule.
        foreach (var group in due.GroupBy(item => item.NodeId))
            foreach (var (nodeId, engineId) in group.OrderBy(item => item.EngineId == RuntimeEngineSchedule.AllEngines))
            {
                if (token.IsCancellationRequested) return;
                if (await ClaimAsync(nodeId, engineId, token)) await RunPolicyAsync(nodeId, engineId, token);
            }
    }

    /// <summary>True for exactly one replica per attempt window.</summary>
    private async Task<bool> ClaimAsync(Guid nodeId, string engineId, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var policy = await db.RuntimeEnginePolicies.AsNoTracking()
            .SingleOrDefaultAsync(item => item.NodeId == nodeId && item.EngineId == engineId, token);
        if (policy is null) return false;
        var now = DateTimeOffset.UtcNow;
        var retryBefore = now - RuntimeEngineSchedule.RetryAfter(policy);
        var claimed = await db.RuntimeEnginePolicies
            .Where(item => item.NodeId == nodeId && item.EngineId == engineId && item.AutoUpdate &&
                (item.LastAttemptAtUtc == null || item.LastAttemptAtUtc <= retryBefore))
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.LastAttemptAtUtc, now), token);
        return claimed == 1;
    }

    private sealed record Outcome(string EngineId, string Label, string Result, string Message);

    private async Task RunPolicyAsync(Guid nodeId, string policyId, CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var factory = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();
        var protector = scope.ServiceProvider.GetRequiredService<UpstreamCredentialProtector>();
        var node = await db.Nodes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == nodeId, token);
        var policies = await db.RuntimeEnginePolicies.AsNoTracking().Where(item => item.NodeId == nodeId).ToListAsync(token);
        var rule = policies.SingleOrDefault(item => item.EngineId == policyId);
        if (rule is null) return;
        var everyEngine = policyId == RuntimeEngineSchedule.AllEngines;

        var outcomes = new List<Outcome>();
        var reachedAgent = true;
        (string Result, string Message)? whole = null;
        try
        {
            if (node is null || string.IsNullOrWhiteSpace(node.ManagementBaseAddress))
                whole = ("skipped", "The server has no management Agent.");
            else
            {
                var client = factory.CreateClient("node-management");
                var engines = await NodeModelManagementEndpoints.SendAgentAsync<IReadOnlyList<AgentEngine>>(
                    client, node, protector, HttpMethod.Get, "/v1/runtime-engines", null, token);
                var own = policies.Where(item => item.AutoUpdate).Select(item => item.EngineId).ToHashSet(StringComparer.Ordinal);
                var targets = everyEngine
                    ? engines.Where(engine => engine.Installed && !own.Contains(engine.Id)).ToArray()
                    : engines.Where(engine => engine.Id == policyId).ToArray();
                if (targets.Length == 0)
                    whole = ("skipped", everyEngine ? "No installed engine follows this rule." : "This Agent does not know the engine.");
                else
                {
                    var checks = targets.Any(engine => engine.Installed && engine.Source != "built")
                        ? (await NodeModelManagementEndpoints.SendAgentAsync<IReadOnlyList<AgentEngineCheck>>(
                            client, node, protector, HttpMethod.Post, "/v1/runtime-engines/check-updates", null, token))
                            .ToDictionary(item => item.Id, item => item.Status)
                        : [];
                    foreach (var engine in targets)
                    {
                        var decision = RuntimeEngineSchedule.Decide(rule, engine.Source == "built", engine.Installed, checks.GetValueOrDefault(engine.Id));
                        var (result, message) = (decision.Result, decision.Message);
                        if (decision.Update)
                        {
                            (result, message) = await RunOnAgentAsync(node, engine.Id, client, protector, token);
                            // A new image only reaches models that start after it; bring the running ones onto it, one at a time.
                            if (result == "updated" && rule.RestartModels)
                            {
                                // The engine is updated whatever happens here: a failed restart must not hide it or skip the others.
                                try
                                {
                                    var restarted = await RuntimeEngineRestarter.RestartRunningModelsAsync(scope.ServiceProvider, nodeId, engine.Id, engine.Label, _ => { }, token);
                                    message += " " + restarted.Message;
                                    if (!restarted.Succeeded) result = "failed";
                                }
                                catch (NodeModelManagementEndpoints.AgentException error)
                                {
                                    (result, message) = ("failed", message + " The engine is updated, but the running models could not be restarted: " + error.Message);
                                }
                            }
                        }
                        outcomes.Add(new Outcome(engine.Id, engine.Label, result, message));
                    }
                }
            }
        }
        catch (NodeModelManagementEndpoints.AgentException error)
        {
            // Busy or unreachable: do not count the slot as done, it is retried after the retry interval.
            reachedAgent = error.StatusCode is not (null or StatusCodes.Status409Conflict);
            whole = error.StatusCode == StatusCodes.Status409Conflict
                ? ("waiting", "The Agent was busy with another engine operation; trying again shortly.")
                : ("waiting", "The Agent could not be reached: " + error.Message);
            if (error.StatusCode is StatusCodes.Status404NotFound or StatusCodes.Status400BadRequest)
            {
                reachedAgent = true;
                whole = ("failed", error.Message);
            }
        }

        await RecordAsync(db, node, nodeId, policyId, outcomes, whole, reachedAgent, token);
    }

    // Worst first: what the server rule's line says when its engines ended differently.
    private static readonly string[] Severity = ["failed", "waiting", "updated", "update_available", "unknown", "up_to_date", "not_checkable", "skipped"];

    private async Task RecordAsync(GatewayDbContext db, InferenceNode? node, Guid nodeId, string policyId, List<Outcome> outcomes,
        (string Result, string Message)? whole, bool reachedAgent, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var rows = await db.RuntimeEnginePolicies.Where(item => item.NodeId == nodeId).ToListAsync(token);
        var rule = rows.SingleOrDefault(item => item.EngineId == policyId);
        if (rule is null) return;

        void Write(RuntimeEnginePolicyRecord row, string engine, string result, string message)
        {
            if (message.Length > 600) message = message[..600];
            // A short interval repeats the same answer for hours: only a change is worth an audit line.
            if (result is "updated" or "failed" && (result == "updated" || row.LastResult != result || row.LastMessage != message))
                db.AuditEvents.Add(new LlmProxy.Domain.Audit.AuditEvent("scheduler", "engine.auto-update", "node", nodeId.ToString(), null,
                    JsonSerializer.Serialize(new { engine, node = node?.Name, result, message })));
            row.LastResult = result;
            row.LastMessage = message;
            if (result != "waiting" && reachedAgent) row.LastRunAtUtc = now;
            logger.LogInformation("Engine schedule {Engine} on {Node}: {Result}", engine, node?.Name, result);
        }

        if (policyId == RuntimeEngineSchedule.AllEngines)
        {
            foreach (var outcome in outcomes)
            {
                var row = rows.SingleOrDefault(item => item.EngineId == outcome.EngineId);
                if (row is null) db.RuntimeEnginePolicies.Add(row = new RuntimeEnginePolicyRecord { NodeId = nodeId, EngineId = outcome.EngineId });
                Write(row, outcome.EngineId, outcome.Result, outcome.Message);
            }
            var result = whole?.Result ?? outcomes.Select(item => item.Result).OrderBy(item => Array.IndexOf(Severity, item)).First();
            var message = whole?.Message ?? string.Join(" · ", outcomes.Select(item => $"{item.Label}: {item.Result.Replace('_', ' ')}"));
            rule.LastResult = result;
            rule.LastMessage = message.Length > 600 ? message[..600] : message;
            if (result != "waiting" && reachedAgent) rule.LastRunAtUtc = now;
        }
        else
        {
            var (result, message) = whole ?? (outcomes[0].Result, outcomes[0].Message);
            Write(rule, policyId, result, message);
        }
        await db.SaveChangesAsync(token);
    }

    private static async Task<(string Result, string Message)> RunOnAgentAsync(InferenceNode node, string engineId, HttpClient client,
        UpstreamCredentialProtector protector, CancellationToken token)
    {
        var job = await NodeModelManagementEndpoints.SendAgentAsync<AgentEngineJob>(client, node, protector, HttpMethod.Post,
            $"/v1/runtime-engines/{Uri.EscapeDataString(engineId)}/jobs", new { action = "update" }, token);

        var deadline = DateTimeOffset.UtcNow + MaxJobTime;
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(Poll, token);
            var jobs = await NodeModelManagementEndpoints.SendAgentAsync<IReadOnlyList<AgentEngineJob>>(
                client, node, protector, HttpMethod.Get, "/v1/runtime-engines/jobs", null, token);
            var current = jobs.FirstOrDefault(item => item.Id == job.Id);
            if (current is null) return ("failed", "The Agent forgot the update job.");
            switch (current.Status)
            {
                case "completed":
                    var changed = current.Result is { ValueKind: JsonValueKind.Object } result && result.TryGetProperty("changed", out var flag) && flag.ValueKind == JsonValueKind.True;
                    return (changed ? "updated" : "up_to_date", current.Detail);
                case "failed" or "cancelled" or "interrupted":
                    return ("failed", current.Error ?? current.Detail);
            }
        }
        return ("failed", "The update did not finish within 90 minutes; it may still be running on the Agent.");
    }
}
