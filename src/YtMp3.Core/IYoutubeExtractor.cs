namespace YtMp3.Core;

/// <summary>
/// Abstraction over the library that talks to YouTube. YouTube changes often and breaks
/// extractors, so keeping this behind an interface allows swapping YoutubeExplode for
/// yt-dlp (or a fake in tests) without touching the rest of the pipeline.
/// </summary>
public interface IYoutubeExtractor
{
    Task<VideoMetadata> GetMetadataAsync(string videoId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the best audio-only stream into <paramref name="destinationDirectory"/>.
    /// <paramref name="targetFormat"/> lets the extractor prefer a stream whose codec can be copied as-is.
    /// </summary>
    Task<DownloadedAudio> DownloadAudioAsync(
        string videoId,
        string destinationDirectory,
        AudioFormat targetFormat,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Returns raw image bytes for the best available thumbnail, or null if none could be fetched.</summary>
    Task<byte[]?> DownloadThumbnailAsync(VideoMetadata video, CancellationToken cancellationToken = default);
}
