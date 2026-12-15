namespace YtMp3.Core;

public sealed record VideoMetadata(
    string Id,
    string Title,
    string Author,
    TimeSpan? Duration,
    DateTimeOffset? UploadDate,
    IReadOnlyList<string> ThumbnailUrls)
{
    public string Url => YoutubeUrl.ToWatchUrl(Id);

    /// <summary>YouTube reports no duration for ongoing live streams.</summary>
    public bool IsLive => Duration is null;
}

/// <summary>An audio-only stream downloaded to disk, before conversion.</summary>
public sealed record DownloadedAudio(string FilePath, string Codec, string Container, long BitrateBps);

public sealed record CoverArt(byte[] Data, string MimeType);

public enum ConversionStage
{
    Resolving,
    Downloading,
    Converting,
    Tagging,
    Completed,
}

/// <param name="Stage">Current stage.</param>
/// <param name="StageFraction">Progress within the stage, 0..1.</param>
/// <param name="Overall">Weighted progress of the whole job, 0..1.</param>
public readonly record struct ConversionProgress(ConversionStage Stage, double StageFraction, double Overall);

public sealed record ConversionResult(
    string FilePath,
    string FileName,
    VideoMetadata Video,
    AudioFormat Format,
    long SizeBytes,
    bool StreamCopied);
