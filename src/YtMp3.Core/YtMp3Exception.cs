namespace YtMp3.Core;

/// <summary>Machine-readable error categories, so the web API can map them to HTTP responses / UI messages.</summary>
public enum ErrorCode
{
    InvalidUrl,
    InvalidOptions,
    VideoUnavailable,

    /// <summary>YouTube refused this server (bot check / rate limit). Common on cloud hosting.</summary>
    BlockedByYoutube,
    VideoTooLong,
    LiveStreamNotSupported,
    NoAudioStream,
    DownloadFailed,
    FfmpegNotFound,
    ConversionFailed,
}

public class YtMp3Exception : Exception
{
    public ErrorCode Code { get; }

    public YtMp3Exception(ErrorCode code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }
}
