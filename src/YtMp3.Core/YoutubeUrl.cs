using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using System.Web;

namespace YtMp3.Core;

/// <summary>
/// Strict YouTube URL parsing. Unlike the original desktop app (which used
/// <c>host.Contains("youtube.com")</c> and therefore accepted <c>youtube.com.evil.com</c>),
/// the host must match an allow-list exactly.
/// </summary>
public static partial class YoutubeUrl
{
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtu.be",
        "www.youtube-nocookie.com",
    };

    // Path prefixes that carry the video id as the next segment: /shorts/{id}, /embed/{id}, ...
    private static readonly HashSet<string> IdPathPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "shorts", "embed", "live", "v",
    };

    [GeneratedRegex("^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdRegex();

    public static bool IsValidVideoId(string? value) => value is not null && VideoIdRegex().IsMatch(value);

    /// <summary>Extracts the 11-character video id from a YouTube URL (or a bare id when <paramref name="allowBareId"/> is set).</summary>
    public static bool TryParseVideoId(string? input, [NotNullWhen(true)] out string? videoId, bool allowBareId = true)
    {
        videoId = null;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        input = input.Trim();

        if (allowBareId && IsValidVideoId(input))
        {
            videoId = input;
            return true;
        }

        if (!TryCreateUri(input, out var uri))
            return false;

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return false;

        if (!AllowedHosts.Contains(uri.Host))
            return false;

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string? candidate = null;

        if (uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase))
        {
            candidate = segments.Length >= 1 ? segments[0] : null;
        }
        else if (segments.Length == 1 && segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            candidate = HttpUtility.ParseQueryString(uri.Query)["v"];
        }
        else if (segments.Length >= 2 && IdPathPrefixes.Contains(segments[0]))
        {
            candidate = segments[1];
        }

        if (!IsValidVideoId(candidate))
            return false;

        videoId = candidate!;
        return true;
    }

    /// <summary>Like <see cref="TryParseVideoId"/> but throws <see cref="YtMp3Exception"/> with <see cref="ErrorCode.InvalidUrl"/>.</summary>
    public static string ParseVideoId(string? input, bool allowBareId = true) =>
        TryParseVideoId(input, out var id, allowBareId)
            ? id
            : throw new YtMp3Exception(ErrorCode.InvalidUrl, $"Not a valid YouTube video URL: '{input}'.");

    public static string ToWatchUrl(string videoId) => $"https://www.youtube.com/watch?v={videoId}";

    private static bool TryCreateUri(string input, [NotNullWhen(true)] out Uri? uri)
    {
        // Accept "youtube.com/watch?v=..." without a scheme, as users often paste that.
        if (!input.Contains("://", StringComparison.Ordinal))
            input = "https://" + input;

        return Uri.TryCreate(input, UriKind.Absolute, out uri);
    }
}
