using Microsoft.Extensions.Caching.Memory;
using YtMp3.Core;

namespace YtMp3.Api.Infrastructure;

/// <summary>
/// Caches video metadata for a few minutes: the UI previews a link (/api/info), then the job
/// resolves the same video again, and the pipeline asks once more. Only successes are cached.
/// </summary>
public sealed class CachedMetadataExtractor(IYoutubeExtractor inner, IMemoryCache cache) : IYoutubeExtractor
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    public async Task<VideoMetadata> GetMetadataAsync(string videoId, CancellationToken cancellationToken = default)
    {
        var key = "meta:" + videoId;
        if (cache.TryGetValue(key, out VideoMetadata? cached) && cached is not null)
            return cached;

        var video = await inner.GetMetadataAsync(videoId, cancellationToken);
        cache.Set(key, video, Lifetime);
        return video;
    }

    public Task<DownloadedAudio> DownloadAudioAsync(string videoId, string destinationDirectory, AudioFormat targetFormat,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default) =>
        inner.DownloadAudioAsync(videoId, destinationDirectory, targetFormat, progress, cancellationToken);

    public Task<byte[]?> DownloadThumbnailAsync(VideoMetadata video, CancellationToken cancellationToken = default) =>
        inner.DownloadThumbnailAsync(video, cancellationToken);
}
