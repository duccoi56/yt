using YtMp3.Core;
using YtMp3.Tests.Shared;

namespace YtMp3.Core.Tests;

/// <summary>End-to-end pipeline tests: fake YouTube, real ffmpeg, real TagLib.</summary>
public class ConversionPipelineTests : IDisposable
{
    private const string VideoId = "dQw4w9WgXcQ";
    private readonly TempDir _work = new();
    private readonly TempDir _output = new();

    public void Dispose()
    {
        _work.Dispose();
        _output.Dispose();
    }

    private ConversionPipeline CreatePipeline(FakeYoutubeExtractor extractor) =>
        new(extractor, new FfmpegConverter(), _work.Path);

    [Theory]
    [InlineData(AudioFormat.Mp3, "libopus", false)]
    [InlineData(AudioFormat.Ogg, "libopus", true)]  // Opus source → copied into Ogg
    [InlineData(AudioFormat.M4a, "aac", true)]      // AAC source → copied into M4A
    [InlineData(AudioFormat.M4a, "libopus", false)] // Opus source → re-encoded to AAC
    public async Task Converts_tags_and_embeds_cover(AudioFormat format, string sourceCodec, bool expectCopy)
    {
        var extractor = new FakeYoutubeExtractor(sourceCodec, thumbnailExtension: "jpg");
        var progress = new List<ConversionProgress>();

        var result = await CreatePipeline(extractor).ConvertAsync(
            $"https://youtu.be/{VideoId}", _output.Path, new ConversionOptions { Format = format },
            new SyncProgress(progress.Add));

        Assert.True(File.Exists(result.FilePath));
        Assert.Equal($"Sơn Tùng M-TP _ Chúng Ta Của Tương Lai.{format.FileExtension()}", result.FileName);
        Assert.Equal(expectCopy, result.StreamCopied);

        using var file = TagLib.File.Create(result.FilePath);
        Assert.Equal("Sơn Tùng M-TP | Chúng Ta Của Tương Lai", file.Tag.Title);
        Assert.Equal(["Sơn Tùng M-TP Official"], file.Tag.Performers);
        Assert.Equal(2024u, file.Tag.Year);
        Assert.Equal($"https://www.youtube.com/watch?v={VideoId}", file.Tag.Comment);
        var picture = Assert.Single(file.Tag.Pictures);
        Assert.Equal("image/jpeg", picture.MimeType);
        Assert.InRange(file.Properties.Duration.TotalSeconds, 2.5, 3.5);

        Assert.Equal(ConversionStage.Completed, progress[^1].Stage);
        Assert.Equal(1.0, progress[^1].Overall);
        Assert.Equal(progress.Select(p => p.Overall).Order(), progress.Select(p => p.Overall)); // monotonic
        Assert.Empty(Directory.GetFileSystemEntries(_work.Path)); // temp files cleaned up
    }

    [Fact]
    public async Task Non_jpeg_thumbnail_is_converted_to_jpeg()
    {
        var extractor = new FakeYoutubeExtractor("libopus", thumbnailExtension: "bmp");
        var result = await CreatePipeline(extractor).ConvertAsync(VideoId, _output.Path, new ConversionOptions());

        using var file = TagLib.File.Create(result.FilePath);
        var picture = Assert.Single(file.Tag.Pictures);
        Assert.Equal("image/jpeg", picture.MimeType);
        Assert.Equal(0xFF, picture.Data.Data[0]);
    }

    [Fact]
    public async Task Missing_thumbnail_does_not_fail_the_job()
    {
        var extractor = new FakeYoutubeExtractor("libopus", thumbnailExtension: null);
        var result = await CreatePipeline(extractor).ConvertAsync(VideoId, _output.Path, new ConversionOptions());

        using var file = TagLib.File.Create(result.FilePath);
        Assert.Empty(file.Tag.Pictures);
    }

    [Fact]
    public async Task No_tags_option_skips_tagging()
    {
        var extractor = new FakeYoutubeExtractor("libopus", "jpg");
        var result = await CreatePipeline(extractor).ConvertAsync(VideoId, _output.Path, new ConversionOptions { EmbedMetadata = false });

        using var file = TagLib.File.Create(result.FilePath);
        Assert.True(string.IsNullOrEmpty(file.Tag.Title));
        Assert.Equal(0, extractor.ThumbnailRequests);
    }

    [Fact]
    public async Task Same_title_twice_gets_unique_names()
    {
        var pipeline = CreatePipeline(new FakeYoutubeExtractor("libopus", null));
        var first = await pipeline.ConvertAsync(VideoId, _output.Path, new ConversionOptions());
        var second = await pipeline.ConvertAsync(VideoId, _output.Path, new ConversionOptions());

        Assert.NotEqual(first.FilePath, second.FilePath);
        Assert.EndsWith(" (2).mp3", second.FileName);
    }

    [Fact]
    public async Task Rejects_too_long_video_before_downloading()
    {
        var extractor = new FakeYoutubeExtractor("libopus", null) { Duration = TimeSpan.FromHours(2) };
        var ex = await Assert.ThrowsAsync<YtMp3Exception>(() =>
            CreatePipeline(extractor).ConvertAsync(VideoId, _output.Path, new ConversionOptions()));

        Assert.Equal(ErrorCode.VideoTooLong, ex.Code);
        Assert.Equal(0, extractor.DownloadRequests);
    }

    [Fact]
    public async Task Rejects_live_streams()
    {
        var extractor = new FakeYoutubeExtractor("libopus", null) { Duration = null };
        var ex = await Assert.ThrowsAsync<YtMp3Exception>(() =>
            CreatePipeline(extractor).ConvertAsync(VideoId, _output.Path, new ConversionOptions { MaxDuration = null }));

        Assert.Equal(ErrorCode.LiveStreamNotSupported, ex.Code);
    }

    [Fact]
    public async Task Rejects_invalid_url_without_calling_youtube()
    {
        var extractor = new FakeYoutubeExtractor("libopus", null);
        var ex = await Assert.ThrowsAsync<YtMp3Exception>(() =>
            CreatePipeline(extractor).ConvertAsync("https://youtube.com.evil.com/watch?v=" + VideoId, _output.Path, new ConversionOptions()));

        Assert.Equal(ErrorCode.InvalidUrl, ex.Code);
        Assert.Equal(0, extractor.MetadataRequests);
    }

    [Fact]
    public async Task Cancellation_cleans_up_temp_files()
    {
        using var cts = new CancellationTokenSource();
        var extractor = new FakeYoutubeExtractor("libopus", null) { OnDownloaded = cts.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreatePipeline(extractor).ConvertAsync(VideoId, _output.Path, new ConversionOptions(), cancellationToken: cts.Token));

        Assert.Empty(Directory.GetFileSystemEntries(_work.Path));
        Assert.Empty(Directory.GetFileSystemEntries(_output.Path));
    }

    private sealed class SyncProgress(Action<ConversionProgress> handler) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => handler(value);
    }
}
