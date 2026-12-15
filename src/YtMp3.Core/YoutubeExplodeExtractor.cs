using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Videos.Streams;

namespace YtMp3.Core;

public sealed class YoutubeExplodeExtractor : IYoutubeExtractor, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly YoutubeClient _youtube;

    public YoutubeExplodeExtractor(HttpClient? httpClient = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient();
        _youtube = new YoutubeClient(_http);
    }

    public async Task<VideoMetadata> GetMetadataAsync(string videoId, CancellationToken cancellationToken = default)
    {
        try
        {
            var video = await _youtube.Videos.GetAsync(videoId, cancellationToken);

            // Prefer JPEG thumbnails (directly embeddable), highest resolution first.
            var thumbnails = video.Thumbnails
                .OrderByDescending(t => IsJpegUrl(t.Url))
                .ThenByDescending(t => t.Resolution.Area)
                .Select(t => t.Url)
                .ToList();

            return new VideoMetadata(
                video.Id.Value,
                video.Title,
                video.Author.ChannelTitle,
                video.Duration,
                video.UploadDate,
                thumbnails);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not YtMp3Exception)
        {
            throw Translate(ex, videoId);
        }
    }

    public async Task<DownloadedAudio> DownloadAudioAsync(
        string videoId,
        string destinationDirectory,
        AudioFormat targetFormat,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var manifest = await _youtube.Videos.Streams.GetManifestAsync(videoId, cancellationToken);
            var stream = SelectAudioStream(manifest.GetAudioOnlyStreams().ToList(), targetFormat)
                         ?? throw new YtMp3Exception(ErrorCode.NoAudioStream, $"Video {videoId} has no audio-only stream.");

            Directory.CreateDirectory(destinationDirectory);
            var path = Path.Combine(destinationDirectory, $"source.{stream.Container.Name}");

            await _youtube.Videos.Streams.DownloadAsync(stream, path, progress, cancellationToken);

            return new DownloadedAudio(path, stream.AudioCodec, stream.Container.Name, stream.Bitrate.BitsPerSecond);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not YtMp3Exception)
        {
            throw Translate(ex, videoId);
        }
    }

    public async Task<byte[]?> DownloadThumbnailAsync(VideoMetadata video, CancellationToken cancellationToken = default)
    {
        foreach (var url in video.ThumbnailUrls)
        {
            try
            {
                using var response = await _http.GetAsync(url, cancellationToken);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsByteArrayAsync(cancellationToken);
            }
            catch (HttpRequestException)
            {
                // Try the next thumbnail; cover art is best-effort.
            }
        }

        return null;
    }

    /// <summary>
    /// Picks the audio stream to download. The original app downloaded the highest-quality
    /// *muxed video* stream and then extracted audio; we only ever download audio.
    /// If a stream with a copy-compatible codec exists and its bitrate is within ~10% of the
    /// best one, prefer it to avoid re-encoding.
    /// </summary>
    internal static AudioOnlyStreamInfo? SelectAudioStream(IReadOnlyList<AudioOnlyStreamInfo> streams, AudioFormat target)
    {
        if (streams.Count == 0)
            return null;

        // Skip dubbed / auto-translated tracks when an original-language track exists.
        var candidates = streams.Where(s => s.IsAudioLanguageDefault != false).ToList();
        if (candidates.Count == 0)
            candidates = streams.ToList();

        var best = candidates.MaxBy(s => s.Bitrate.BitsPerSecond)!;
        var copyable = candidates
            .Where(s => target.CanStreamCopyFrom(s.AudioCodec))
            .MaxBy(s => s.Bitrate.BitsPerSecond);

        if (copyable is not null && copyable.Bitrate.BitsPerSecond >= best.Bitrate.BitsPerSecond * 0.9)
            return copyable;

        return best;
    }

    internal static bool IsJpegUrl(string url)
    {
        var path = url.Split('?', 2)[0];
        return path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private static YtMp3Exception Translate(Exception ex, string videoId) => ex switch
    {
        RequestLimitExceededException =>
            new YtMp3Exception(ErrorCode.BlockedByYoutube, $"YouTube is rate-limiting this server: {ex.Message}", ex),
        _ when YtDlpExtractor.LooksLikeBotCheck(ex.Message) =>
            new YtMp3Exception(ErrorCode.BlockedByYoutube, $"YouTube is blocking this server: {ex.Message}", ex),
        VideoUnavailableException or VideoUnplayableException or VideoRequiresPurchaseException =>
            new YtMp3Exception(ErrorCode.VideoUnavailable,
                $"Video {videoId} is unavailable: {ex.Message} " +
                "If it plays in a browser, YouTube is probably blocking this machine's IP with a bot check " +
                "(common on cloud/VPS servers).", ex),
        _ => new YtMp3Exception(ErrorCode.DownloadFailed, $"Failed to fetch video {videoId}: {ex.Message}", ex),
    };

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
