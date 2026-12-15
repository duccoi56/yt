using Microsoft.Extensions.Options;

namespace YtMp3.Api.Infrastructure;

/// <summary>
/// Layout of the data directory. Job and cache state live in memory, so whatever is left on disk
/// from a previous run is orphaned and wiped at startup (only these three sub-folders are touched).
/// </summary>
public sealed class DataDirectories
{
    public string Root { get; }

    /// <summary>Per-conversion scratch folders used by the pipeline.</summary>
    public string Work { get; }

    /// <summary>Finished audio files, one folder per cache key.</summary>
    public string Cache { get; }

    /// <summary>Per-job files (zip archives).</summary>
    public string Jobs { get; }

    /// <summary>yt-dlp's cache of YouTube player code (kept across restarts, speeds up calls).</summary>
    public string YtDlpCache { get; }

    public DataDirectories(IOptions<YtMp3Options> options)
    {
        Root = options.Value.ResolveDataDirectory();
        YtDlpCache = Path.Combine(Root, "ytdlp-cache");
        Directory.CreateDirectory(YtDlpCache);
        Work = Path.Combine(Root, "work");
        Cache = Path.Combine(Root, "cache");
        Jobs = Path.Combine(Root, "jobs");

        foreach (var dir in new[] { Work, Cache, Jobs })
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
        }
    }

    public string JobDirectory(string jobId) => Path.Combine(Jobs, jobId);
}
