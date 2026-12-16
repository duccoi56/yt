using System.Collections.Concurrent;
using YtMp3.Core;

namespace YtMp3.Tests.Shared;

/// <summary>
/// Stands in for YouTube: fixed metadata, and a generated tone encoded like YouTube's audio-only
/// streams (Opus/WebM or AAC/MP4). Configurable to fail, block or be slow, and counts calls.
/// </summary>
public sealed class FakeYoutubeExtractor(string sourceEncoder = "libopus", string? thumbnailExtension = "jpg") : IYoutubeExtractor
{
    public const string DefaultTitle = "Sơn Tùng M-TP | Chúng Ta Của Tương Lai";
    public const string DefaultAuthor = "Sơn Tùng M-TP Official";

    private static readonly ConcurrentDictionary<string, Task<byte[]>> Thumbnails = new();
    private int _metadataRequests, _downloadRequests, _thumbnailRequests;

    public Func<string, string> TitleFor { get; set; } = _ => DefaultTitle;
    public TimeSpan? Duration { get; set; } = TimeSpan.FromSeconds(3);
    public ConcurrentDictionary<string, TimeSpan?> DurationOverrides { get; } = new();
    public ConcurrentBag<string> UnavailableIds { get; } = [];

    /// <summary>When set, downloads wait for it (honouring cancellation) — lets tests hold jobs "in progress".</summary>
    public TaskCompletionSource? DownloadGate { get; set; }

    public Action? OnDownloaded { get; set; }

    /// <summary>Longest tone actually generated (keeps tests fast even for "long" videos).</summary>
    public double MaxToneSeconds { get; set; } = 3;

    public int MetadataRequests => Volatile.Read(ref _metadataRequests);
    public int DownloadRequests => Volatile.Read(ref _downloadRequests);
    public int ThumbnailRequests => Volatile.Read(ref _thumbnailRequests);

    public Task<VideoMetadata> GetMetadataAsync(string videoId, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _metadataRequests);
        if (UnavailableIds.Contains(videoId))
            throw new YtMp3Exception(ErrorCode.VideoUnavailable, $"Video {videoId} is unavailable.");

        var duration = DurationOverrides.TryGetValue(videoId, out var d) ? d : Duration;
        return Task.FromResult(new VideoMetadata(
            videoId,
            TitleFor(videoId),
            DefaultAuthor,
            duration,
            new DateTimeOffset(2024, 3, 8, 0, 0, 0, TimeSpan.Zero),
            [$"https://i.ytimg.com/vi/{videoId}/maxresdefault.jpg", $"https://i.ytimg.com/vi/{videoId}/mqdefault.jpg"]));
    }

    public async Task<DownloadedAudio> DownloadAudioAsync(string videoId, string destinationDirectory, AudioFormat targetFormat,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _downloadRequests);
        progress?.Report(0.1);

        if (DownloadGate is { } gate)
            await gate.Task.WaitAsync(cancellationToken);

        var (container, codec) = sourceEncoder == "aac" ? ("mp4", "mp4a.40.2") : ("webm", "opus");
        Directory.CreateDirectory(destinationDirectory);
        var path = Path.Combine(destinationDirectory, $"source.{container}");
        var seconds = (DurationOverrides.TryGetValue(videoId, out var d) ? d : Duration)?.TotalSeconds ?? 3;
        await TestMedia.CreateToneAsync(path, sourceEncoder, Math.Min(seconds, MaxToneSeconds));
        cancellationToken.ThrowIfCancellationRequested();

        progress?.Report(0.5);
        progress?.Report(1);
        OnDownloaded?.Invoke();
        return new DownloadedAudio(path, codec, container, 128_000);
    }

    public async Task<byte[]?> DownloadThumbnailAsync(VideoMetadata video, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _thumbnailRequests);
        if (thumbnailExtension is null)
            return null;

        return await Thumbnails.GetOrAdd(thumbnailExtension, async ext =>
        {
            using var dir = new TempDir();
            var path = Path.Combine(dir.Path, $"thumb.{ext}");
            await TestMedia.CreateImageAsync(path);
            return await File.ReadAllBytesAsync(path);
        });
    }
}
