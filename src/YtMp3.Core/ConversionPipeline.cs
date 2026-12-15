namespace YtMp3.Core;

/// <summary>
/// URL → metadata → audio-only download → ffmpeg → tags → final file.
/// Free of any UI code (the original mixed MessageBox/SaveFileDialog into the download logic),
/// so the same pipeline serves the CLI now and the web API in phase 1.
/// </summary>
public sealed class ConversionPipeline
{
    // Share of the overall progress bar given to each stage.
    private const double ResolveEnd = 0.05, DownloadEnd = 0.70, ConvertEnd = 0.95;

    private readonly IYoutubeExtractor _extractor;
    private readonly FfmpegConverter _ffmpeg;
    private readonly string _workRoot;

    /// <param name="workRoot">Where per-job temp directories are created. Defaults to the system temp folder.</param>
    public ConversionPipeline(IYoutubeExtractor extractor, FfmpegConverter ffmpeg, string? workRoot = null)
    {
        _extractor = extractor;
        _ffmpeg = ffmpeg;
        _workRoot = workRoot ?? Path.GetTempPath();
    }

    public async Task<VideoMetadata> GetInfoAsync(string urlOrId, CancellationToken cancellationToken = default)
    {
        var id = YoutubeUrl.ParseVideoId(urlOrId);
        return await _extractor.GetMetadataAsync(id, cancellationToken);
    }

    public async Task<ConversionResult> ConvertAsync(
        string urlOrId,
        string outputDirectory,
        ConversionOptions options,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options.Validate();
        var videoId = YoutubeUrl.ParseVideoId(urlOrId);

        Report(progress, ConversionStage.Resolving, 0);
        var video = await _extractor.GetMetadataAsync(videoId, cancellationToken);
        EnsureAllowed(video, options);
        Report(progress, ConversionStage.Resolving, 1);

        var workDir = Path.Combine(_workRoot, "ytmp3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var audio = await _extractor.DownloadAudioAsync(
                videoId, workDir, options.Format,
                new InlineProgress<double>(p => Report(progress, ConversionStage.Downloading, p)),
                cancellationToken);

            var streamCopy = options.PreferStreamCopy && options.Format.CanStreamCopyFrom(audio.Codec);
            var extension = options.Format.FileExtension();
            var converted = Path.Combine(workDir, $"output.{extension}");

            Report(progress, ConversionStage.Converting, 0);
            await _ffmpeg.ConvertAudioAsync(
                audio.FilePath, converted, options, streamCopy, video.Duration,
                new InlineProgress<double>(p => Report(progress, ConversionStage.Converting, p)),
                cancellationToken);

            if (options.EmbedMetadata)
            {
                Report(progress, ConversionStage.Tagging, 0);
                var cover = options.EmbedCover ? await TryGetCoverAsync(video, workDir, cancellationToken) : null;
                AudioTagger.Apply(converted, video, cover);
            }

            Directory.CreateDirectory(outputDirectory);
            var baseName = FileNameSanitizer.Sanitize(video.Title, fallback: video.Id);
            var finalPath = FileNameSanitizer.GetUniquePath(outputDirectory, baseName, extension);
            File.Move(converted, finalPath);

            Report(progress, ConversionStage.Completed, 1);
            return new ConversionResult(
                finalPath,
                Path.GetFileName(finalPath),
                video,
                options.Format,
                new FileInfo(finalPath).Length,
                streamCopy);
        }
        finally
        {
            TryDeleteDirectory(workDir);
        }
    }

    private static void EnsureAllowed(VideoMetadata video, ConversionOptions options)
    {
        if (video.IsLive)
            throw new YtMp3Exception(ErrorCode.LiveStreamNotSupported, $"'{video.Title}' is a live stream and cannot be converted.");

        if (options.MaxDuration is { } max && video.Duration > max)
            throw new YtMp3Exception(ErrorCode.VideoTooLong,
                $"'{video.Title}' is {video.Duration:g} long; the limit is {max:g}.");
    }

    /// <summary>Cover art is best-effort: any failure (network, unknown image format) just means no cover.</summary>
    private async Task<CoverArt?> TryGetCoverAsync(VideoMetadata video, string workDir, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await _extractor.DownloadThumbnailAsync(video, cancellationToken);
            if (bytes is null || bytes.Length == 0)
                return null;

            if (AudioTagger.DetectImageMimeType(bytes) is { } mime)
                return new CoverArt(bytes, mime);

            // e.g. WebP: most players can't show it inside ID3, so convert to JPEG.
            var source = Path.Combine(workDir, "cover.src");
            var jpeg = Path.Combine(workDir, "cover.jpg");
            await File.WriteAllBytesAsync(source, bytes, cancellationToken);
            await _ffmpeg.ConvertImageToJpegAsync(source, jpeg, cancellationToken);
            return new CoverArt(await File.ReadAllBytesAsync(jpeg, cancellationToken), "image/jpeg");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private static void Report(IProgress<ConversionProgress>? progress, ConversionStage stage, double fraction)
    {
        if (progress is null)
            return;

        fraction = Math.Clamp(fraction, 0, 1);
        var overall = stage switch
        {
            ConversionStage.Resolving => ResolveEnd * fraction,
            ConversionStage.Downloading => ResolveEnd + (DownloadEnd - ResolveEnd) * fraction,
            ConversionStage.Converting => DownloadEnd + (ConvertEnd - DownloadEnd) * fraction,
            ConversionStage.Tagging => ConvertEnd + (1 - ConvertEnd) * fraction,
            _ => 1,
        };
        progress.Report(new ConversionProgress(stage, fraction, overall));
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Reports synchronously on the caller's thread. <see cref="Progress{T}"/> posts to the thread pool,
    /// which can deliver reports out of order (e.g. 80% after 100%).
    /// </summary>
    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
