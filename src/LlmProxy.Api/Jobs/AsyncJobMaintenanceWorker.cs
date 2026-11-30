namespace LlmProxy.Api.Jobs;

/// <summary>Marks the jobs a restart killed as failed and deletes expired results (every ten minutes).</summary>
public sealed class AsyncJobMaintenanceWorker(AsyncJobService jobs, ILogger<AsyncJobMaintenanceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var startup = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await jobs.SweepAsync(startup, stoppingToken); startup = false; }
            catch (OperationCanceledException) { return; }
            catch (Exception exception) { logger.LogWarning("Background job maintenance failed: {Error}", exception.GetType().Name); }
            try { await Task.Delay(startup ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(10), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
