using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace YtMp3.Core;

public sealed record YtDlpOptions
{
    /// <summary>yt-dlp executable (name on PATH or full path).</summary>
    public string ExecutablePath { get; init; } = "yt-dlp";

    /// <summary>
    /// Optional Netscape-format cookies.txt from a logged-in YouTube session. Helps get past
    /// "Sign in to confirm you're not a bot" on cloud servers. Copied to a private temp file
    /// for every call, because yt-dlp rewrites the jar and the original may be read-only
    /// (e.g. Render secret files).
    /// </summary>
    public string? CookiesFile { get; init; }

    /// <summary>Optional proxy URL, e.g. a residential proxy: http://user:pass@host:port.</summary>
    public string? Proxy { get; init; }

    /// <summary>Where yt-dlp may cache YouTube player data between calls. Null = yt-dlp's default.</summary>
    public string? CacheDirectory { get; init; }
}

/// <summary>
/// <see cref="IYoutubeExtractor"/> backed by the yt-dlp command-line tool, which is updated far more
/// often than any library when YouTube changes, and supports cookies and proxies.
/// Needs a JavaScript runtime (Deno) on PATH for current YouTube pages.
/// </summary>
public sealed class YtDlpExtractor : IYoutubeExtractor, IDisposable
{
    private const string ProgressPrefix = "[ytmp3-progress]";
    private const string FilePrefix = "[ytmp3-file]";

    private readonly YtDlpOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public YtDlpExtractor(YtDlpOptions options, HttpClient? httpClient = null)
    {
        _options = options;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient();
    }

    public async Task<string> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(["--version"], null, captureStdout: true, cancellationToken);
        return result.Stdout.Trim();
    }

    public async Task<VideoMetadata> GetMetadataAsync(string videoId, CancellationToken cancellationToken = default)
    {
        var result = await RunAsync(
            [.. CommonArguments(), "--dump-single-json", "--skip-download", "--", YoutubeUrl.ToWatchUrl(videoId)],
            null, captureStdout: true, cancellationToken);

        ThrowIfFailed(result, videoId);
        return ParseMetadata(result.Stdout, videoId);
    }

    public async Task<DownloadedAudio> DownloadAudioAsync(
        string videoId,
        string destinationDirectory,
        AudioFormat targetFormat,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        string? fileLine = null;

        var result = await RunAsync(
            [
                .. CommonArguments(),
                "--format", FormatSelector(targetFormat),
                "--output", Path.Combine(destinationDirectory, "source.%(ext)s"),
                "--no-mtime", "--newline", "--progress", "--no-simulate",
                "--progress-template", $"download:{ProgressPrefix}%(progress.downloaded_bytes)s/%(progress.total_bytes)s/%(progress.total_bytes_estimate)s",
                "--print", $"after_move:{FilePrefix}%(filepath)s|%(acodec)s|%(ext)s|%(abr)s",
                "--", YoutubeUrl.ToWatchUrl(videoId),
            ],
            line =>
            {
                if (line.StartsWith(FilePrefix, StringComparison.Ordinal))
                    fileLine = line[FilePrefix.Length..];
                else if (progress is not null && TryParseProgress(line, out var fraction))
                    progress.Report(fraction);
            },
            captureStdout: false,
            cancellationToken);

        ThrowIfFailed(result, videoId);
        return ParseDownloadedFile(fileLine, destinationDirectory)
               ?? throw new YtMp3Exception(ErrorCode.DownloadFailed, $"yt-dlp reported success but produced no file for {videoId}.");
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
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }

    // ---- arguments -------------------------------------------------------------------------

    private List<string> CommonArguments()
    {
        var args = new List<string> { "--ignore-config", "--no-playlist", "--no-warnings", "--no-color" };

        if (!string.IsNullOrWhiteSpace(_options.Proxy))
            args.AddRange(["--proxy", _options.Proxy]);

        if (!string.IsNullOrWhiteSpace(_options.CacheDirectory))
            args.AddRange(["--cache-dir", _options.CacheDirectory]);

        return args;
    }

    /// <summary>Prefer a stream whose codec can be copied into the target container, else the best audio.</summary>
    internal static string FormatSelector(AudioFormat target) => target switch
    {
        AudioFormat.Ogg => "bestaudio[acodec=opus]/bestaudio/best",
        AudioFormat.M4a => "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio/best",
        _ => "bestaudio/best",
    };

    private async Task<ExternalProcess.Result> RunAsync(
        List<string> args, Action<string>? onLine, bool captureStdout, CancellationToken cancellationToken)
    {
        string? cookieCopy = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(_options.CookiesFile) && args[0] != "--version")
            {
                if (!File.Exists(_options.CookiesFile))
                    throw new YtMp3Exception(ErrorCode.DownloadFailed, $"Cookies file not found: {_options.CookiesFile}");

                cookieCopy = Path.Combine(Path.GetTempPath(), $"ytmp3-cookies-{Guid.NewGuid():N}.txt");
                File.Copy(_options.CookiesFile, cookieCopy);
                args.InsertRange(0, ["--cookies", cookieCopy]);
            }

            return await ExternalProcess.RunAsync(_options.ExecutablePath, args, onLine, captureStdout, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            throw new YtMp3Exception(ErrorCode.DownloadFailed,
                $"Could not start yt-dlp at '{_options.ExecutablePath}'. Install it or set its path. ({ex.Message})", ex);
        }
        finally
        {
            if (cookieCopy is not null)
            {
                try { File.Delete(cookieCopy); } catch (IOException) { }
            }
        }
    }

    // ---- parsing ---------------------------------------------------------------------------

    internal static bool TryParseProgress(string line, out double fraction)
    {
        fraction = 0;
        if (!line.StartsWith(ProgressPrefix, StringComparison.Ordinal))
            return false;

        var parts = line[ProgressPrefix.Length..].Split('/');
        if (parts.Length != 3 || !TryParseNumber(parts[0], out var done))
            return false;

        var total = TryParseNumber(parts[1], out var t) && t > 0 ? t
            : TryParseNumber(parts[2], out var e) && e > 0 ? e
            : 0;
        if (total <= 0)
            return false;

        fraction = Math.Clamp(done / total, 0, 1);
        return true;
    }

    internal static DownloadedAudio? ParseDownloadedFile(string? fileLine, string directory)
    {
        if (fileLine is not null)
        {
            // filepath|acodec|ext|abr — the path itself may contain '|', so split from the right.
            var parts = fileLine.Split('|');
            if (parts.Length >= 4)
            {
                var path = string.Join('|', parts[..^3]);
                var codec = parts[^3] is "NA" or "none" ? "" : parts[^3];
                var ext = parts[^2];
                var abrBps = TryParseNumber(parts[^1], out var abr) ? (long)(abr * 1000) : 0;
                if (File.Exists(path))
                    return new DownloadedAudio(path, codec, ext, abrBps);
            }
        }

        // Fallback: whatever "source.*" file was written.
        var file = Directory.EnumerateFiles(directory, "source.*")
            .FirstOrDefault(f => !f.EndsWith(".part", StringComparison.Ordinal) && !f.EndsWith(".ytdl", StringComparison.Ordinal));
        return file is null ? null : new DownloadedAudio(file, "", Path.GetExtension(file).TrimStart('.'), 0);
    }

    internal static VideoMetadata ParseMetadata(string json, string requestedId)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new YtMp3Exception(ErrorCode.DownloadFailed, "yt-dlp returned invalid metadata.", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            var liveStatus = GetString(root, "live_status");
            var isLive = liveStatus is "is_live" or "is_upcoming" || GetBool(root, "is_live");

            TimeSpan? duration = !isLive && root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
                ? TimeSpan.FromSeconds(d.GetDouble())
                : null;

            DateTimeOffset? uploaded = null;
            if (GetString(root, "upload_date") is { Length: 8 } ymd
                && DateTime.TryParseExact(ymd, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
            {
                uploaded = new DateTimeOffset(date, TimeSpan.Zero);
            }

            var thumbnails = new List<(string Url, long Area, int Preference)>();
            if (root.TryGetProperty("thumbnails", out var thumbs) && thumbs.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in thumbs.EnumerateArray())
                {
                    if (GetString(t, "url") is not { Length: > 0 } url)
                        continue;
                    var area = (long)GetNumber(t, "width") * (long)GetNumber(t, "height");
                    thumbnails.Add((url, area, (int)GetNumber(t, "preference")));
                }
            }

            if (thumbnails.Count == 0 && GetString(root, "thumbnail") is { Length: > 0 } single)
                thumbnails.Add((single, 0, 0));

            var ordered = thumbnails
                .OrderByDescending(t => YoutubeExplodeExtractor.IsJpegUrl(t.Url))
                .ThenByDescending(t => t.Area)
                .ThenByDescending(t => t.Preference)
                .Select(t => t.Url)
                .Distinct()
                .ToList();

            return new VideoMetadata(
                GetString(root, "id") ?? requestedId,
                GetString(root, "title") ?? requestedId,
                GetString(root, "channel") ?? GetString(root, "uploader") ?? "",
                duration,
                uploaded,
                ordered);
        }
    }

    internal static bool LooksLikeBotCheck(string message) =>
        message.Contains("not a bot", StringComparison.OrdinalIgnoreCase)
        || message.Contains("HTTP Error 429", StringComparison.OrdinalIgnoreCase)
        || message.Contains("Too Many Requests", StringComparison.OrdinalIgnoreCase)
        || message.Contains("rate-limited", StringComparison.OrdinalIgnoreCase);

    /// <summary>Turns a failed yt-dlp run into a <see cref="YtMp3Exception"/> with the right code.</summary>
    internal static YtMp3Exception Classify(string stderr, string videoId)
    {
        var error = stderr.Split('\n')
            .Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal))
            ?? stderr.Trim();
        // yt-dlp redraws progress with carriage returns; keep the message on one clean line.
        error = string.Join(' ', error.Split(new[] { '\r', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries));
        if (error.Length == 0)
            error = "yt-dlp failed without an error message.";

        var code = LooksLikeBotCheck(error) ? ErrorCode.BlockedByYoutube
            : error.Contains("Requested format is not available", StringComparison.OrdinalIgnoreCase)
                ? ErrorCode.NoAudioStream
            : error.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase)
              || error.Contains("Private video", StringComparison.OrdinalIgnoreCase)
              || error.Contains("This video is unavailable", StringComparison.OrdinalIgnoreCase)
              || error.Contains("has been removed", StringComparison.OrdinalIgnoreCase)
              || error.Contains("members", StringComparison.OrdinalIgnoreCase)
              || error.Contains("confirm your age", StringComparison.OrdinalIgnoreCase)
              || error.Contains("not available", StringComparison.OrdinalIgnoreCase)
                ? ErrorCode.VideoUnavailable
            : ErrorCode.DownloadFailed;

        return new YtMp3Exception(code, $"yt-dlp ({videoId}): {error}");
    }

    private static void ThrowIfFailed(ExternalProcess.Result result, string videoId)
    {
        if (result.ExitCode != 0)
            throw Classify(result.Stderr, videoId);
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double GetNumber(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private static bool GetBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
