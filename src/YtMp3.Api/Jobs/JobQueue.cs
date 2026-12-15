using System.Threading.Channels;
using Microsoft.Extensions.Options;
using YtMp3.Api.Infrastructure;

namespace YtMp3.Api.Jobs;

public sealed record WorkItem(Job Job, JobItem Item);

/// <summary>In-memory FIFO of videos waiting for a worker, with a capacity limit across all jobs.</summary>
public sealed class JobQueue(IOptions<YtMp3Options> options)
{
    private readonly Channel<WorkItem> _channel = Channel.CreateUnbounded<WorkItem>();
    private int _pending;

    public int Pending => Volatile.Read(ref _pending);

    /// <summary>Enqueues every item of the job, or nothing if the queue would exceed its capacity.</summary>
    public bool TryEnqueue(Job job)
    {
        var count = job.Items.Count;
        if (Interlocked.Add(ref _pending, count) > options.Value.QueueCapacity)
        {
            Interlocked.Add(ref _pending, -count);
            return false;
        }

        foreach (var item in job.Items)
            _channel.Writer.TryWrite(new WorkItem(job, item));

        return true;
    }

    public async ValueTask<WorkItem> DequeueAsync(CancellationToken cancellationToken)
    {
        var work = await _channel.Reader.ReadAsync(cancellationToken);
        Interlocked.Decrement(ref _pending);
        return work;
    }
}
