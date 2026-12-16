using Microsoft.Extensions.Options;
using YtMp3.Api.Infrastructure;

namespace YtMp3.Api.Jobs;

/// <summary>Periodically forgets old finished jobs (and their zips) and deletes cached files nobody used recently.</summary>
public sealed class CleanupService(
    JobStore jobs,
    ConversionCache cache,
    IOptions<YtMp3Options> options,
    TimeProvider time,
    ILogger<CleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.CleanupIntervalSeconds), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                RunOnce();
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void RunOnce()
    {
        var now = time.GetUtcNow();
        var removedJobs = jobs.RemoveFinishedBefore(now - TimeSpan.FromMinutes(options.Value.JobTtlMinutes));
        var removedFiles = cache.EvictOlderThan(now - TimeSpan.FromMinutes(options.Value.CacheTtlMinutes))
                           + cache.EnforceSizeLimit();

        if (removedJobs + removedFiles > 0)
            logger.LogInformation("Cleanup removed {Jobs} jobs and {Files} cached files", removedJobs, removedFiles);
    }
}
