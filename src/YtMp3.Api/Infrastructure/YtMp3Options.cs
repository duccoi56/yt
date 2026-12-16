namespace YtMp3.Api.Infrastructure;

/// <summary>Bound from the "YtMp3" configuration section (appsettings.json or env vars such as YtMp3__MaxUrlsPerJob=10).</summary>
public sealed class YtMp3Options
{
    public const string Section = "YtMp3";

    /// <summary>Root for temp work files, the conversion cache and zip files. Empty = system temp folder.</summary>
    public string DataDirectory { get; set; } = "";

    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>"Auto" (yt-dlp if installed, else YoutubeExplode), "YtDlp" or "YoutubeExplode".</summary>
    public string Extractor { get; set; } = "Auto";

    public string YtDlpPath { get; set; } = "yt-dlp";

    /// <summary>Netscape cookies.txt from a logged-in YouTube session (yt-dlp only). Empty = no cookies.</summary>
    public string CookiesFile { get; set; } = "";

    /// <summary>Proxy for yt-dlp, e.g. http://user:pass@host:port. Empty = direct.</summary>
    public string Proxy { get; set; } = "";

    /// <summary>How many videos are downloaded/converted at the same time.</summary>
    public int MaxConcurrentConversions { get; set; } = 2;

    public int MaxUrlsPerJob { get; set; } = 20;

    /// <summary>Maximum number of videos waiting in the queue; new jobs get 503 beyond this.</summary>
    public int QueueCapacity { get; set; } = 100;

    /// <summary>0 = unlimited.</summary>
    public int MaxDurationMinutes { get; set; } = 60;

    public int DefaultBitrate { get; set; } = 192;

    /// <summary>A finished job (and its zip) is forgotten this long after it finished.</summary>
    public int JobTtlMinutes { get; set; } = 60;

    /// <summary>A converted file is deleted when nobody has used it for this long. Must be ≥ JobTtlMinutes.</summary>
    public int CacheTtlMinutes { get; set; } = 180;

    public int CleanupIntervalSeconds { get; set; } = 300;

    /// <summary>
    /// Upper bound for converted files kept in the cache, in MB. When exceeded, the least recently
    /// used files are deleted. 0 = unlimited. Useful on hosts with small disks (Render free: 2 GB).
    /// </summary>
    public int MaxCacheSizeMB { get; set; }

    public string ResolveDataDirectory() =>
        string.IsNullOrWhiteSpace(DataDirectory)
            ? Path.Combine(Path.GetTempPath(), "ytmp3")
            : Path.GetFullPath(DataDirectory);

    public IEnumerable<string> Validate()
    {
        if (MaxConcurrentConversions < 1) yield return "MaxConcurrentConversions must be ≥ 1.";
        if (MaxUrlsPerJob < 1) yield return "MaxUrlsPerJob must be ≥ 1.";
        if (QueueCapacity < MaxUrlsPerJob) yield return "QueueCapacity must be ≥ MaxUrlsPerJob.";
        if (MaxDurationMinutes < 0) yield return "MaxDurationMinutes must be ≥ 0.";
        if (!Core.ConversionOptions.SupportedBitrates.Contains(DefaultBitrate)) yield return "DefaultBitrate is not a supported bitrate.";
        if (JobTtlMinutes < 1) yield return "JobTtlMinutes must be ≥ 1.";
        if (CacheTtlMinutes < JobTtlMinutes) yield return "CacheTtlMinutes must be ≥ JobTtlMinutes (finished jobs point at cached files).";
        if (CleanupIntervalSeconds < 1) yield return "CleanupIntervalSeconds must be ≥ 1.";
        if (MaxCacheSizeMB < 0) yield return "MaxCacheSizeMB must be ≥ 0 (0 = unlimited).";
        if (Extractor is not ("Auto" or "YtDlp" or "YoutubeExplode")) yield return "Extractor must be Auto, YtDlp or YoutubeExplode.";
    }
}
