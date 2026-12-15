using Microsoft.Extensions.Options;
using YtMp3.Api.Infrastructure;
using YtMp3.Core;

namespace YtMp3.Api.Jobs;

/// <summary>Runs <see cref="YtMp3Options.MaxConcurrentConversions"/> consumers that take videos off the queue.</summary>
public sealed class ConversionWorker(
    JobQueue queue,
    ConversionCache cache,
    IYoutubeExtractor extractor,
    IOptions<YtMp3Options> options,
    ILogger<ConversionWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, options.Value.MaxConcurrentConversions).Select(_ => ConsumeAsync(stoppingToken)));

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            WorkItem work;
            try
            {
                work = await queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await ProcessAsync(work.Job, work.Item, stoppingToken);
        }
    }

    internal async Task ProcessAsync(Job job, JobItem item, CancellationToken stoppingToken)
    {
        if (job.IsTerminal(item))
            return; // cancelled while waiting in the queue

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(job.CancellationToken, stoppingToken);
        var ct = linked.Token;

        try
        {
            var key = ConversionCache.GetKey(item.VideoId, job.Options);
            if (cache.TryGet(key, out var hit))
            {
                job.Complete(item, hit, cacheHit: true);
                return;
            }

            job.SetResolving(item);
            var video = await extractor.GetMetadataAsync(item.VideoId, ct);
            job.SetVideo(item, video);

            var (audio, cacheHit) = await cache.GetOrConvertAsync(
                item.VideoId, job.Options, new InlineProgress(p => job.ReportProgress(item, p)), ct);
            job.Complete(item, audio, cacheHit);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            job.MarkCancelled(item);
        }
        catch (YtMp3Exception ex)
        {
            logger.LogWarning("Job {JobId} item {Index} ({VideoId}) failed: {Code} {Message}", job.Id, item.Index, item.VideoId, ex.Code, ex.Message);
            job.Fail(item, ex.Code.ToString(), ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Job {JobId} item {Index} ({VideoId}) crashed", job.Id, item.Index, item.VideoId);
            job.Fail(item, "InternalError", "Unexpected server error.");
        }
    }

    private sealed class InlineProgress(Action<ConversionProgress> handler) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => handler(value);
    }
}
