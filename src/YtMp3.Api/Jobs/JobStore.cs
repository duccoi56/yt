using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using YtMp3.Api.Infrastructure;

namespace YtMp3.Api.Jobs;

public sealed class JobStore(DataDirectories directories)
{
    private readonly ConcurrentDictionary<string, Job> _jobs = new();

    public int Count => _jobs.Count;

    public void Add(Job job) => _jobs[job.Id] = job;

    public bool TryGet(string id, [NotNullWhen(true)] out Job? job) => _jobs.TryGetValue(id, out job);

    /// <summary>Forgets finished jobs older than <paramref name="cutoff"/> and deletes their zip files.</summary>
    public int RemoveFinishedBefore(DateTimeOffset cutoff)
    {
        var removed = 0;
        foreach (var (id, job) in _jobs)
        {
            if (job.FinishedAt is not { } finished || finished >= cutoff || !_jobs.TryRemove(id, out _))
                continue;

            try
            {
                var dir = directories.JobDirectory(id);
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }

            removed++;
        }

        return removed;
    }
}
