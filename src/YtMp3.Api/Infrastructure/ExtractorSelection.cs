using Microsoft.Extensions.Options;
using YtMp3.Core;

namespace YtMp3.Api.Infrastructure;

/// <summary>Decides once, at startup, which YouTube extractor the app uses.</summary>
public sealed class ExtractorSelection
{
    public ExtractorSelection(IOptions<YtMp3Options> options)
    {
        var o = options.Value;
        UseYtDlp = o.Extractor switch
        {
            "YtDlp" => true,
            "YoutubeExplode" => false,
            _ => IsOnPath(o.YtDlpPath),
        };
        HasCookies = UseYtDlp && !string.IsNullOrWhiteSpace(o.CookiesFile);
        HasProxy = UseYtDlp && !string.IsNullOrWhiteSpace(o.Proxy);
    }

    public bool UseYtDlp { get; }
    public bool HasCookies { get; }
    public bool HasProxy { get; }
    public string Name => UseYtDlp ? "yt-dlp" : "YoutubeExplode";

    internal static bool IsOnPath(string executable)
    {
        if (Path.IsPathRooted(executable) || executable.Contains(Path.DirectorySeparatorChar))
            return File.Exists(executable);

        var names = OperatingSystem.IsWindows() ? new[] { executable, executable + ".exe" } : [executable];
        return (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => names.Any(n => File.Exists(Path.Combine(dir, n))));
    }

    public static IYoutubeExtractor Create(IServiceProvider sp)
    {
        var selection = sp.GetRequiredService<ExtractorSelection>();
        return selection.UseYtDlp
            ? sp.GetRequiredService<YtDlpExtractor>()
            : sp.GetRequiredService<YoutubeExplodeExtractor>();
    }
}
