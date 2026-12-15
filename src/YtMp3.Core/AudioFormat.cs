namespace YtMp3.Core;

public enum AudioFormat
{
    /// <summary>MP3 (libmp3lame). Always re-encoded: YouTube never serves MP3.</summary>
    Mp3,

    /// <summary>Opus in an Ogg container. Stream-copied when YouTube serves Opus (the usual case).</summary>
    Ogg,

    /// <summary>AAC in an MP4 (.m4a) container. Replaces the original app's raw .aac, which cannot hold tags/cover art.</summary>
    M4a,
}

public static class AudioFormatExtensions
{
    public static string FileExtension(this AudioFormat format) => format switch
    {
        AudioFormat.Mp3 => "mp3",
        AudioFormat.Ogg => "ogg",
        AudioFormat.M4a => "m4a",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    public static string MimeType(this AudioFormat format) => format switch
    {
        AudioFormat.Mp3 => "audio/mpeg",
        AudioFormat.Ogg => "audio/ogg",
        AudioFormat.M4a => "audio/mp4",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    /// <summary>True when YouTube's source codec can be put into the target container without re-encoding.</summary>
    public static bool CanStreamCopyFrom(this AudioFormat format, string? sourceCodec)
    {
        if (string.IsNullOrEmpty(sourceCodec))
            return false;

        return format switch
        {
            AudioFormat.Ogg => sourceCodec.Equals("opus", StringComparison.OrdinalIgnoreCase),
            AudioFormat.M4a => sourceCodec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase)
                               || sourceCodec.Equals("aac", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>Parses user input such as "mp3", ".ogg", "opus", "aac", "m4a".</summary>
    public static bool TryParse(string? value, out AudioFormat format)
    {
        switch (value?.Trim().TrimStart('.').ToLowerInvariant())
        {
            case "mp3":
                format = AudioFormat.Mp3;
                return true;
            case "ogg" or "opus":
                format = AudioFormat.Ogg;
                return true;
            case "m4a" or "aac" or "mp4":
                format = AudioFormat.M4a;
                return true;
            default:
                format = default;
                return false;
        }
    }
}
