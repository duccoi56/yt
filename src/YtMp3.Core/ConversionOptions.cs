namespace YtMp3.Core;

public sealed record ConversionOptions
{
    public static readonly IReadOnlyList<int> SupportedBitrates = [64, 96, 128, 160, 192, 256, 320];

    public AudioFormat Format { get; init; } = AudioFormat.Mp3;

    /// <summary>Target bitrate in kbit/s. Ignored when the stream is copied without re-encoding.</summary>
    public int BitrateKbps { get; init; } = 192;

    /// <summary>Write title / artist / year / source URL tags.</summary>
    public bool EmbedMetadata { get; init; } = true;

    /// <summary>Embed the video thumbnail as front cover (requires <see cref="EmbedMetadata"/>).</summary>
    public bool EmbedCover { get; init; } = true;

    /// <summary>
    /// For Ogg/M4a: when YouTube already serves a matching codec, copy it instead of re-encoding
    /// (faster, no generation loss). Set to false to force <see cref="BitrateKbps"/>.
    /// </summary>
    public bool PreferStreamCopy { get; init; } = true;

    /// <summary>Reject videos longer than this. Null = unlimited.</summary>
    public TimeSpan? MaxDuration { get; init; } = TimeSpan.FromMinutes(60);

    public void Validate()
    {
        if (!Enum.IsDefined(Format))
            throw new YtMp3Exception(ErrorCode.InvalidOptions, $"Unknown format '{Format}'.");

        if (!SupportedBitrates.Contains(BitrateKbps))
            throw new YtMp3Exception(ErrorCode.InvalidOptions,
                $"Unsupported bitrate {BitrateKbps} kbps. Use one of: {string.Join(", ", SupportedBitrates)}.");

        if (MaxDuration is { } max && max <= TimeSpan.Zero)
            throw new YtMp3Exception(ErrorCode.InvalidOptions, "MaxDuration must be positive (or null for unlimited).");
    }
}
