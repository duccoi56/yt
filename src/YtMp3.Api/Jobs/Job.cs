using System.IO.Compression;
using YtMp3.Core;

namespace YtMp3.Api.Jobs;

public enum JobItemStatus { Queued, Resolving, Downloading, Converting, Tagging, Completed, Failed, Cancelled }

public enum JobStatus { Queued, Running, Completed, Failed, Cancelled }

public sealed record JobError(string Code, string Message);

/// <summary>One URL inside a job. Mutated only under the owning job's lock.</summary>
public sealed class JobItem(int index, string url, string videoId)
{
    public int Index { get; } = index;
    public string Url { get; } = url;
    public string VideoId { get; } = videoId;
    public JobItemStatus Status { get; internal set; } = JobItemStatus.Queued;
    public double Progress { get; internal set; }
    public VideoMetadata? Video { get; internal set; }
    public CachedAudio? Audio { get; internal set; }
    public bool CacheHit { get; internal set; }
    public JobError? Error { get; internal set; }

    public bool IsTerminal => Status is JobItemStatus.Completed or JobItemStatus.Failed or JobItemStatus.Cancelled;
}

/// <summary>
/// A batch of videos converted with the same options. Thread-safe: workers update items,
/// SSE readers wait for changes via a version counter.
/// </summary>
public sealed class Job
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly TimeProvider _time;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<string>? _zipTask;

    public Job(string id, IReadOnlyList<(string Url, string VideoId)> videos, ConversionOptions options, TimeProvider time)
    {
        Id = id;
        Options = options;
        _time = time;
        CreatedAt = time.GetUtcNow();
        Items = videos.Select((v, i) => new JobItem(i, v.Url, v.VideoId)).ToList();
    }

    public string Id { get; }
    public ConversionOptions Options { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public IReadOnlyList<JobItem> Items { get; }
    public long Version { get; private set; }
    public CancellationToken CancellationToken => _cancellation.Token;

    public bool IsFinished
    {
        get
        {
            lock (_gate)
                return FinishedAt is not null;
        }
    }

    public bool IsTerminal(JobItem item)
    {
        lock (_gate)
            return item.IsTerminal;
    }

    public void SetResolving(JobItem item) => Mutate(item, i => i.Status = JobItemStatus.Resolving);

    public void SetVideo(JobItem item, VideoMetadata video) => Mutate(item, i => i.Video = video);

    public void ReportProgress(JobItem item, ConversionProgress progress)
    {
        var status = progress.Stage switch
        {
            ConversionStage.Resolving => JobItemStatus.Resolving,
            ConversionStage.Downloading => JobItemStatus.Downloading,
            ConversionStage.Converting => JobItemStatus.Converting,
            _ => JobItemStatus.Tagging, // "Completed" is set by Complete(), together with the file
        };

        lock (_gate)
        {
            if (item.IsTerminal)
                return;

            // Throttle: only publish when the stage changes or progress moves by ≥1%.
            var changed = status != item.Status || progress.Overall - item.Progress >= 0.01;
            item.Status = status;
            item.Progress = Math.Max(item.Progress, Math.Min(progress.Overall, 0.99));
            if (changed)
                SignalChanged();
        }
    }

    public void Complete(JobItem item, CachedAudio audio, bool cacheHit) => Mutate(item, i =>
    {
        i.Status = JobItemStatus.Completed;
        i.Progress = 1;
        i.Audio = audio;
        i.Video = audio.Video;
        i.CacheHit = cacheHit;
    });

    public void Fail(JobItem item, string code, string message) => Mutate(item, i =>
    {
        i.Status = JobItemStatus.Failed;
        i.Error = new JobError(code, message);
    });

    public void MarkCancelled(JobItem item) => Mutate(item, i => i.Status = JobItemStatus.Cancelled);

    /// <summary>Cancels running work and marks every unfinished item as cancelled right away.</summary>
    public void Cancel()
    {
        _cancellation.Cancel();
        lock (_gate)
        {
            var any = false;
            foreach (var item in Items.Where(i => !i.IsTerminal))
            {
                item.Status = JobItemStatus.Cancelled;
                any = true;
            }

            if (any)
                SignalChanged();
        }
    }

    /// <summary>Completes when <see cref="Version"/> moves past <paramref name="knownVersion"/>.</summary>
    public Task WaitForChangeAsync(long knownVersion, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (Version != knownVersion)
                return Task.CompletedTask;
            return _changed.Task.WaitAsync(cancellationToken);
        }
    }

    public IReadOnlyList<JobItem> CompletedItems()
    {
        lock (_gate)
            return Items.Where(i => i.Status == JobItemStatus.Completed && i.Audio is not null).ToList();
    }

    /// <summary>Builds the zip once (lazily, on first download) in <paramref name="jobDirectory"/>.</summary>
    public Task<string> GetOrCreateZipAsync(string jobDirectory)
    {
        lock (_gate)
        {
            if (_zipTask is null || _zipTask.IsFaulted)
            {
                var items = Items.Where(i => i.Status == JobItemStatus.Completed && i.Audio is not null).ToList();
                _zipTask = Task.Run(() => BuildZip(jobDirectory, items));
            }

            return _zipTask;
        }
    }

    public JobDto ToDto(string pathBase)
    {
        lock (_gate)
        {
            var api = $"{pathBase}/api/jobs/{Id}";
            var items = Items.Select(i => new JobItemDto(
                i.Index,
                i.Url,
                i.VideoId,
                i.Status,
                Math.Round(i.Progress, 3),
                i.Video?.Title,
                i.Video?.Author,
                i.Video?.Duration?.TotalSeconds,
                VideoInfoDto.PickThumbnail(i.Video),
                i.Audio?.FileName,
                i.Audio?.SizeBytes,
                i.CacheHit,
                i.Audio?.StreamCopied ?? false,
                i.Error,
                i.Audio is null ? null : $"{api}/items/{i.Index}/file")).ToList();

            var completed = items.Count(i => i.Status == JobItemStatus.Completed);
            var failed = items.Count(i => i.Status == JobItemStatus.Failed);
            var cancelled = items.Count(i => i.Status == JobItemStatus.Cancelled);
            var finished = FinishedAt is not null;

            var status = !finished
                ? items.All(i => i.Status == JobItemStatus.Queued) ? JobStatus.Queued : JobStatus.Running
                : completed > 0 ? JobStatus.Completed
                : cancelled > 0 ? JobStatus.Cancelled
                : JobStatus.Failed;

            return new JobDto(
                Id,
                status,
                Version,
                CreatedAt,
                FinishedAt,
                Options.Format.FileExtension(),
                Options.BitrateKbps,
                Options.EmbedCover,
                Math.Round(items.Average(i => i.Status is JobItemStatus.Failed or JobItemStatus.Cancelled ? 1 : i.Progress), 3),
                items.Count,
                completed,
                failed,
                cancelled,
                finished && completed > 0 ? $"{api}/file" : null,
                finished && completed > 1,
                items);
        }
    }

    private void Mutate(JobItem item, Action<JobItem> change)
    {
        lock (_gate)
        {
            if (item.IsTerminal)
                return; // e.g. a worker finishing an item the user already cancelled

            change(item);
            SignalChanged();
        }
    }

    // Caller holds _gate.
    private void SignalChanged()
    {
        if (FinishedAt is null && Items.All(i => i.IsTerminal))
            FinishedAt = _time.GetUtcNow();

        Version++;
        var previous = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.TrySetResult();
    }

    private string BuildZip(string jobDirectory, IReadOnlyList<JobItem> items)
    {
        Directory.CreateDirectory(jobDirectory);
        var path = Path.Combine(jobDirectory, $"ytmp3-{CreatedAt:yyyyMMdd-HHmmss}.zip");
        var temp = path + ".tmp";

        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var audio = item.Audio!;
                var name = audio.FileName;
                for (var n = 2; !used.Add(name); n++)
                    name = $"{Path.GetFileNameWithoutExtension(audio.FileName)} ({n}){Path.GetExtension(audio.FileName)}";

                // Audio is already compressed; storing is much faster and barely bigger.
                zip.CreateEntryFromFile(audio.FilePath, name, CompressionLevel.NoCompression);
            }
        }

        File.Move(temp, path, overwrite: true);
        return path;
    }
}
