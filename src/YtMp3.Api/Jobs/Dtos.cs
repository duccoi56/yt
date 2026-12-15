using YtMp3.Core;

namespace YtMp3.Api.Jobs;

public sealed record CreateJobRequest(string[]? Urls, string? Format, int? Bitrate, bool? EmbedCover);

public sealed record VideoInfoDto(string Id, string Title, string Author, double? DurationSeconds, bool IsLive, string? ThumbnailUrl, string Url)
{
    public static VideoInfoDto From(VideoMetadata v) =>
        new(v.Id, v.Title, v.Author, v.Duration?.TotalSeconds, v.IsLive, PickThumbnail(v), v.Url);

    /// <summary>A medium-size thumbnail for list previews (the metadata lists the biggest first).</summary>
    public static string? PickThumbnail(VideoMetadata? video)
    {
        if (video is null || video.ThumbnailUrls.Count == 0)
            return null;

        return video.ThumbnailUrls.FirstOrDefault(u => u.Contains("mqdefault", StringComparison.Ordinal))
               ?? video.ThumbnailUrls.FirstOrDefault(u => u.Contains("hqdefault", StringComparison.Ordinal))
               ?? video.ThumbnailUrls[0];
    }
}

public sealed record JobItemDto(
    int Index,
    string Url,
    string VideoId,
    JobItemStatus Status,
    double Progress,
    string? Title,
    string? Author,
    double? DurationSeconds,
    string? ThumbnailUrl,
    string? FileName,
    long? SizeBytes,
    bool CacheHit,
    bool StreamCopied,
    JobError? Error,
    string? DownloadUrl);

public sealed record JobDto(
    string Id,
    JobStatus Status,
    long Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    string Format,
    int Bitrate,
    bool EmbedCover,
    double Progress,
    int Total,
    int Completed,
    int Failed,
    int Cancelled,
    string? DownloadUrl,
    bool DownloadIsZip,
    IReadOnlyList<JobItemDto> Items);
