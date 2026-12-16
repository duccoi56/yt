using YtMp3.Core;

namespace YtMp3.Api.Infrastructure;

/// <summary>
/// ffmpeg / yt-dlp versions, looked up once and remembered. The health endpoint is called every few
/// seconds by hosting platforms; starting external programs on every call is slow on small instances,
/// and requests that time out used to kill those programs half-way.
/// </summary>
public sealed class ToolVersions(FfmpegConverter ffmpeg, ExtractorSelection extractor, IServiceProvider services)
{
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromMinutes(2);
    private readonly object _gate = new();
    private Task<Snapshot>? _lookup;

    /// <param name="FfmpegError">Set when ffmpeg could not be run at all (the app cannot convert anything).</param>
    public sealed record Snapshot(string Ffmpeg, string Extractor, string? FfmpegError);

    /// <summary>Starts the lookup on first use; a failed lookup is retried on the next call.</summary>
    public Task<Snapshot> GetAsync()
    {
        lock (_gate)
        {
            if (_lookup is null || _lookup.IsFaulted || (_lookup.IsCompletedSuccessfully && _lookup.Result.FfmpegError is not null))
                _lookup = Task.Run(LookupAsync);
            return _lookup;
        }
    }

    private async Task<Snapshot> LookupAsync()
    {
        using var timeout = new CancellationTokenSource(LookupTimeout);

        string ffmpegVersion, extractorVersion;
        string? ffmpegError = null;
        try
        {
            ffmpegVersion = await ffmpeg.GetVersionAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is YtMp3Exception or OperationCanceledException)
        {
            ffmpegVersion = "unavailable";
            ffmpegError = ex.Message;
        }

        try
        {
            extractorVersion = extractor.UseYtDlp
                ? "yt-dlp " + await services.GetRequiredService<YtDlpExtractor>().GetVersionAsync(timeout.Token)
                : "YoutubeExplode";
        }
        catch (Exception ex) when (ex is YtMp3Exception or OperationCanceledException)
        {
            extractorVersion = "error: " + ex.Message;
        }

        return new Snapshot(ffmpegVersion, extractorVersion, ffmpegError);
    }
}
