using YtMp3.Core;
using YtMp3.Tests.Shared;

namespace YtMp3.Core.Tests;

public class YtDlpExtractorTests
{
    internal const string SampleJson = """
        {
          "id": "dQw4w9WgXcQ",
          "title": "Sơn Tùng M-TP | Chúng Ta Của Tương Lai",
          "channel": "Sơn Tùng M-TP Official",
          "uploader": "Sơn Tùng M-TP Official (uploader)",
          "duration": 213.0,
          "upload_date": "20240308",
          "live_status": "not_live",
          "thumbnails": [
            {"url": "https://i.ytimg.com/vi_webp/dQw4w9WgXcQ/maxresdefault.webp", "width": 1280, "height": 720, "preference": 0},
            {"url": "https://i.ytimg.com/vi/dQw4w9WgXcQ/default.jpg", "width": 120, "height": 90, "preference": -10},
            {"url": "https://i.ytimg.com/vi/dQw4w9WgXcQ/maxresdefault.jpg", "width": 1280, "height": 720, "preference": -1},
            {"url": "https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg", "width": 320, "height": 180, "preference": -5},
            {"id": "no-url"}
          ],
          "formats": [{"format_id": "251", "acodec": "opus"}]
        }
        """;

    [Fact]
    public void Parses_metadata()
    {
        var video = YtDlpExtractor.ParseMetadata(SampleJson, "dQw4w9WgXcQ");

        Assert.Equal("dQw4w9WgXcQ", video.Id);
        Assert.Equal("Sơn Tùng M-TP | Chúng Ta Của Tương Lai", video.Title);
        Assert.Equal("Sơn Tùng M-TP Official", video.Author);
        Assert.Equal(TimeSpan.FromSeconds(213), video.Duration);
        Assert.Equal(new DateTimeOffset(2024, 3, 8, 0, 0, 0, TimeSpan.Zero), video.UploadDate);
        Assert.False(video.IsLive);
        Assert.Equal(
            [
                "https://i.ytimg.com/vi/dQw4w9WgXcQ/maxresdefault.jpg",
                "https://i.ytimg.com/vi/dQw4w9WgXcQ/mqdefault.jpg",
                "https://i.ytimg.com/vi/dQw4w9WgXcQ/default.jpg",
                "https://i.ytimg.com/vi_webp/dQw4w9WgXcQ/maxresdefault.webp",
            ],
            video.ThumbnailUrls);
    }

    [Theory]
    [InlineData("is_live")]
    [InlineData("is_upcoming")]
    public void Live_streams_have_no_duration(string status)
    {
        var video = YtDlpExtractor.ParseMetadata($$"""{"id":"x","title":"t","duration":10,"live_status":"{{status}}"}""", "x");
        Assert.True(video.IsLive);
    }

    [Fact]
    public void Falls_back_to_uploader_and_single_thumbnail()
    {
        var video = YtDlpExtractor.ParseMetadata("""{"id":"x","title":"t","uploader":"U","duration":5,"thumbnail":"https://i.ytimg.com/vi/x/hq.jpg"}""", "x");
        Assert.Equal("U", video.Author);
        Assert.Equal(["https://i.ytimg.com/vi/x/hq.jpg"], video.ThumbnailUrls);
    }

    [Fact]
    public void Invalid_json_is_a_download_failure()
    {
        var ex = Assert.Throws<YtMp3Exception>(() => YtDlpExtractor.ParseMetadata("not json", "x"));
        Assert.Equal(ErrorCode.DownloadFailed, ex.Code);
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm you’re not a bot. Use --cookies", ErrorCode.BlockedByYoutube)]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm you're not a bot", ErrorCode.BlockedByYoutube)]
    [InlineData("ERROR: unable to download video data: HTTP Error 429: Too Many Requests", ErrorCode.BlockedByYoutube)]
    [InlineData("ERROR: [youtube] abc: Video unavailable. This video is private", ErrorCode.VideoUnavailable)]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access", ErrorCode.VideoUnavailable)]
    [InlineData("ERROR: [youtube] abc: Sign in to confirm your age. This video may be inappropriate", ErrorCode.VideoUnavailable)]
    [InlineData("ERROR: [youtube] abc: Join this channel to get access to members-only content", ErrorCode.VideoUnavailable)]
    [InlineData("ERROR: [youtube] abc: Requested format is not available. Use --list-formats", ErrorCode.NoAudioStream)]
    [InlineData("ERROR: something else broke", ErrorCode.DownloadFailed)]
    [InlineData("", ErrorCode.DownloadFailed)]
    public void Classifies_errors(string stderr, ErrorCode expected)
    {
        var ex = YtDlpExtractor.Classify("WARNING: noise\n" + stderr + "\n", "abc");
        Assert.Equal(expected, ex.Code);
    }

    [Fact]
    public void Cleans_carriage_returns_from_the_message()
    {
        var ex = YtDlpExtractor.Classify("ERROR: \r[download] Got error: timed out. Giving up after 10 retries\n", "abc");
        Assert.Equal("yt-dlp (abc): ERROR: [download] Got error: timed out. Giving up after 10 retries", ex.Message);
    }

    [Fact]
    public void Uses_the_last_error_line()
    {
        var ex = YtDlpExtractor.Classify("ERROR: first\nERROR: Video unavailable\n", "abc");
        Assert.Contains("Video unavailable", ex.Message);
        Assert.DoesNotContain("first", ex.Message);
    }

    [Theory]
    [InlineData("[ytmp3-progress]50/200/NA", 0.25)]
    [InlineData("[ytmp3-progress]50/NA/100", 0.5)]
    [InlineData("[ytmp3-progress]300/200/NA", 1.0)]
    [InlineData("[ytmp3-progress]1024.0/4096.0/NA", 0.25)]
    public void Parses_progress(string line, double expected)
    {
        Assert.True(YtDlpExtractor.TryParseProgress(line, out var fraction));
        Assert.Equal(expected, fraction, 3);
    }

    [Theory]
    [InlineData("[ytmp3-progress]50/NA/NA")]
    [InlineData("[ytmp3-progress]NA/100/NA")]
    [InlineData("[download] 50% of 3MiB")]
    public void Ignores_unusable_progress(string line)
    {
        Assert.False(YtDlpExtractor.TryParseProgress(line, out _));
    }

    [Fact]
    public void Parses_downloaded_file_line_with_pipes_in_path()
    {
        using var dir = new TempDir();
        var sub = Directory.CreateDirectory(Path.Combine(dir.Path, "a|b")).FullName;
        var file = Path.Combine(sub, "source.webm");
        File.WriteAllText(file, "x");

        var audio = YtDlpExtractor.ParseDownloadedFile($"{file}|opus|webm|129.5", sub)!;
        Assert.Equal((file, "opus", "webm", 129_500L), (audio.FilePath, audio.Codec, audio.Container, audio.BitrateBps));

        var unknown = YtDlpExtractor.ParseDownloadedFile($"{file}|NA|webm|NA", sub)!;
        Assert.Equal("", unknown.Codec);
    }

    [Fact]
    public void Falls_back_to_source_file_when_no_file_line()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "source.m4a.part"), "x");
        File.WriteAllText(Path.Combine(dir.Path, "source.m4a"), "x");

        var audio = YtDlpExtractor.ParseDownloadedFile(null, dir.Path)!;
        Assert.EndsWith("source.m4a", audio.FilePath);
        Assert.Equal("", audio.Codec);
    }

    [Theory]
    [InlineData(AudioFormat.Mp3, "bestaudio/best")]
    [InlineData(AudioFormat.Ogg, "bestaudio[acodec=opus]/bestaudio/best")]
    [InlineData(AudioFormat.M4a, "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio/best")]
    public void Format_selector_prefers_copyable_codec(AudioFormat format, string expected)
    {
        Assert.Equal(expected, YtDlpExtractor.FormatSelector(format));
    }

    // ---- through the (fake) yt-dlp process ----

    [Fact]
    public async Task Metadata_and_download_through_the_process()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(SampleJson);
        using var cookies = new TempDir();
        var cookieFile = Path.Combine(cookies.Path, "cookies.txt");
        await File.WriteAllTextAsync(cookieFile, "# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t0\tSID\tsecret\n");

        using var extractor = new YtDlpExtractor(new YtDlpOptions
        {
            ExecutablePath = fake.Path,
            CookiesFile = cookieFile,
            Proxy = "http://proxy.example:8080",
            CacheDirectory = "/tmp/ytdlp-cache",
        });

        Assert.Equal("2026.12.12", await extractor.GetVersionAsync());

        var video = await extractor.GetMetadataAsync("dQw4w9WgXcQ");
        Assert.Equal("Sơn Tùng M-TP | Chúng Ta Của Tương Lai", video.Title);

        using var work = new TempDir();
        var progress = new List<double>();
        var audio = await extractor.DownloadAudioAsync("dQw4w9WgXcQ", work.Path, AudioFormat.Ogg, new SyncProgress<double>(progress.Add));

        Assert.True(File.Exists(audio.FilePath));
        Assert.Equal(Path.Combine(work.Path, "source.webm"), audio.FilePath);
        Assert.Equal("opus", audio.Codec);
        Assert.Equal([0.25, 0.5, 1.0], progress);

        var args = await File.ReadAllLinesAsync(fake.ArgsLog);
        Assert.All(args.Skip(1), a => Assert.Contains("--proxy http://proxy.example:8080", a));
        Assert.All(args.Skip(1), a => Assert.Contains("--cache-dir /tmp/ytdlp-cache", a));
        Assert.All(args.Skip(1), a => Assert.EndsWith("-- https://www.youtube.com/watch?v=dQw4w9WgXcQ", a));
        Assert.Contains("--format bestaudio[acodec=opus]/bestaudio/best", args[^1]);

        // Cookies reach yt-dlp through a temp copy; the original file is never modified and the copy is deleted.
        Assert.Contains("SID\tsecret", await File.ReadAllTextAsync(fake.CookiesSeen));
        Assert.DoesNotContain(cookieFile, string.Join('\n', args));
        Assert.DoesNotContain("rewritten", await File.ReadAllTextAsync(cookieFile));
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "ytmp3-cookies-*"));
    }

    [Fact]
    public async Task Bot_check_becomes_BlockedByYoutube()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(SampleJson, mode: "bot");
        using var extractor = new YtDlpExtractor(new YtDlpOptions { ExecutablePath = fake.Path });

        var ex = await Assert.ThrowsAsync<YtMp3Exception>(() => extractor.GetMetadataAsync("dQw4w9WgXcQ"));
        Assert.Equal(ErrorCode.BlockedByYoutube, ex.Code);
        Assert.Contains("not a bot", ex.Message);
    }

    [Fact]
    public async Task Missing_cookie_file_and_missing_binary_are_reported()
    {
        using var extractor = new YtDlpExtractor(new YtDlpOptions { ExecutablePath = "/nonexistent/yt-dlp", CookiesFile = "/nonexistent/cookies.txt" });
        var cookies = await Assert.ThrowsAsync<YtMp3Exception>(() => extractor.GetMetadataAsync("dQw4w9WgXcQ"));
        Assert.Contains("Cookies file not found", cookies.Message);

        using var noBinary = new YtDlpExtractor(new YtDlpOptions { ExecutablePath = "/nonexistent/yt-dlp" });
        var binary = await Assert.ThrowsAsync<YtMp3Exception>(() => noBinary.GetMetadataAsync("dQw4w9WgXcQ"));
        Assert.Contains("Could not start yt-dlp", binary.Message);
    }

    [Fact]
    public async Task Cancellation_kills_the_process()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(SampleJson, mode: "slow");
        using var extractor = new YtDlpExtractor(new YtDlpOptions { ExecutablePath = fake.Path });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        using var work = new TempDir();

        var started = DateTime.UtcNow;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            extractor.DownloadAudioAsync("dQw4w9WgXcQ", work.Path, AudioFormat.Mp3, cancellationToken: cts.Token));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Full_pipeline_with_ytdlp_copies_opus_into_ogg()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(SampleJson.Replace("213.0", "3.0"));
        using var extractor = new YtDlpExtractor(new YtDlpOptions { ExecutablePath = fake.Path });
        using var work = new TempDir();
        using var output = new TempDir();

        var result = await new ConversionPipeline(extractor, new FfmpegConverter(), work.Path).ConvertAsync(
            "https://youtu.be/dQw4w9WgXcQ", output.Path, new ConversionOptions { Format = AudioFormat.Ogg, EmbedCover = false });

        Assert.True(result.StreamCopied);
        using var file = TagLib.File.Create(result.FilePath);
        Assert.Equal("Sơn Tùng M-TP | Chúng Ta Của Tương Lai", file.Tag.Title);
        Assert.Equal(2024u, file.Tag.Year);
    }

    /// <summary>Optional check against a real yt-dlp binary: set YTMP3_TEST_YTDLP=/path/to/yt-dlp.</summary>
    [Fact]
    public async Task Real_ytdlp_reports_its_version_when_configured()
    {
        var path = Environment.GetEnvironmentVariable("YTMP3_TEST_YTDLP");
        if (string.IsNullOrEmpty(path)) return;

        using var extractor = new YtDlpExtractor(new YtDlpOptions { ExecutablePath = path });
        Assert.Matches(@"^\d{4}\.\d{2}\.\d{2}", await extractor.GetVersionAsync());
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
