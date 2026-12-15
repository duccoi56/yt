using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace YtMp3.Core;

/// <summary>
/// Runs the ffmpeg binary directly. Replaces MediaToolkit, which bundled an old Windows-only ffmpeg
/// and offered no progress or cancellation. Arguments are passed via <see cref="ProcessStartInfo.ArgumentList"/>,
/// never concatenated into a command string, so file names cannot inject options.
/// </summary>
public sealed class FfmpegConverter
{
    private const int StderrTailLength = 4000;

    public string FfmpegPath { get; }

    public FfmpegConverter(string ffmpegPath = "ffmpeg")
    {
        FfmpegPath = ffmpegPath;
    }

    /// <summary>Builds the ffmpeg arguments for an audio conversion (exposed for testing).</summary>
    public static IReadOnlyList<string> BuildAudioArguments(string input, string output, ConversionOptions options, bool streamCopy)
    {
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-nostats", "-loglevel", "error", "-y",
            "-i", input,
            "-map", "0:a:0", "-vn", "-sn", "-dn",
            "-map_metadata", "-1", // drop source container tags; we write our own
        };

        var bitrate = $"{options.BitrateKbps}k";

        if (streamCopy)
        {
            args.AddRange(["-c:a", "copy"]);
        }
        else
        {
            args.AddRange(options.Format switch
            {
                AudioFormat.Mp3 => ["-c:a", "libmp3lame", "-b:a", bitrate],
                AudioFormat.Ogg => ["-c:a", "libopus", "-b:a", bitrate],
                AudioFormat.M4a => ["-c:a", "aac", "-b:a", bitrate],
                _ => throw new ArgumentOutOfRangeException(nameof(options)),
            });
        }

        args.AddRange(options.Format switch
        {
            AudioFormat.Mp3 => ["-f", "mp3"],
            AudioFormat.Ogg => ["-f", "ogg"],
            AudioFormat.M4a => ["-f", "ipod", "-movflags", "+faststart"],
            _ => throw new ArgumentOutOfRangeException(nameof(options)),
        });

        args.AddRange(["-progress", "pipe:1", output]);
        return args;
    }

    public Task ConvertAudioAsync(
        string input,
        string output,
        ConversionOptions options,
        bool streamCopy,
        TimeSpan? duration,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildAudioArguments(input, output, options, streamCopy);
        return RunAsync(args, duration, progress, cancellationToken);
    }

    /// <summary>Converts any image ffmpeg can decode (webp, bmp, ...) to JPEG.</summary>
    public Task ConvertImageToJpegAsync(string input, string output, CancellationToken cancellationToken = default)
    {
        string[] args =
        [
            "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
            "-i", input,
            "-frames:v", "1", "-c:v", "mjpeg", "-q:v", "2", "-pix_fmt", "yuvj420p",
            "-f", "image2", output,
        ];
        return RunAsync(args, null, null, cancellationToken);
    }

    /// <summary>Returns the first line of <c>ffmpeg -version</c>, or throws <see cref="ErrorCode.FfmpegNotFound"/>.</summary>
    public async Task<string> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        using var process = Start(["-hide_banner", "-version"]);
        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return stdout.Split('\n', 2)[0].Trim();
    }

    private async Task RunAsync(IReadOnlyList<string> args, TimeSpan? duration, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Start(args);

        var stderrTask = ReadTailAsync(process.StandardError);
        var stdoutTask = ReadProgressAsync(process.StandardOutput, duration, progress);

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        await Task.WhenAll(stdoutTask, stderrTask);

        if (process.ExitCode != 0)
        {
            var stderr = (await stderrTask).Trim();
            throw new YtMp3Exception(ErrorCode.ConversionFailed,
                $"ffmpeg exited with code {process.ExitCode}: {(stderr.Length > 0 ? stderr : "(no output)")}");
        }

        progress?.Report(1);
    }

    private Process Start(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(FfmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            throw new YtMp3Exception(ErrorCode.FfmpegNotFound,
                $"Could not start ffmpeg at '{FfmpegPath}'. Install ffmpeg or pass its path. ({ex.Message})", ex);
        }

        return process;
    }

    /// <summary>Parses <c>-progress pipe:1</c> output (key=value lines) into a 0..1 fraction.</summary>
    private static async Task ReadProgressAsync(StreamReader reader, TimeSpan? duration, IProgress<double>? progress)
    {
        var totalUs = duration is { } d && d > TimeSpan.Zero ? d.TotalMicroseconds : 0;

        while (await reader.ReadLineAsync() is { } line)
        {
            if (progress is null || totalUs <= 0)
                continue;

            if (TryParseOutTimeUs(line, out var us))
                progress.Report(Math.Clamp(us / totalUs, 0, 1));
        }
    }

    internal static bool TryParseOutTimeUs(string line, out double microseconds)
    {
        microseconds = 0;
        const string key = "out_time_us=";
        return line.StartsWith(key, StringComparison.Ordinal)
               && double.TryParse(line.AsSpan(key.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out microseconds)
               && microseconds >= 0;
    }

    private static async Task<string> ReadTailAsync(StreamReader reader)
    {
        var text = await reader.ReadToEndAsync();
        return text.Length > StderrTailLength ? text[^StderrTailLength..] : text;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }
}
