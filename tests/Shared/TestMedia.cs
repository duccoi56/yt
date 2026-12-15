using System.Diagnostics;

namespace YtMp3.Tests.Shared;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ytmp3-test-").FullName;

    public void Dispose()
    {
        if (Directory.Exists(Path))
            Directory.Delete(Path, recursive: true);
    }
}

/// <summary>Generates media with ffmpeg so tests need no network and no checked-in binaries.</summary>
public static class TestMedia
{
    /// <summary>A sine tone encoded like YouTube's audio-only streams: Opus in WebM, or AAC in MP4.</summary>
    public static Task CreateToneAsync(string path, string codec, double seconds) =>
        RunAsync("-f", "lavfi", "-i", $"sine=frequency=440:duration={seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            "-c:a", codec, "-b:a", "128k", path);

    /// <summary>A small solid-colour image; the format follows the extension (.jpg, .png, .bmp).</summary>
    public static Task CreateImageAsync(string path) =>
        RunAsync("-f", "lavfi", "-i", "color=c=red:s=64x36", "-frames:v", "1", path);

    private static async Task RunAsync(params string[] args)
    {
        var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args))
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var err = await p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg failed: {err}");
    }
}
