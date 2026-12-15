using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace YtMp3.Core;

/// <summary>Runs a command-line tool with arguments passed one by one (never through a shell).</summary>
internal static class ExternalProcess
{
    private const int StderrTailLength = 4000;

    public sealed record Result(int ExitCode, string Stdout, string Stderr);

    /// <param name="onStdoutLine">Called for every stdout line as it arrives.</param>
    /// <param name="captureStdout">Keep the whole stdout in <see cref="Result.Stdout"/>.</param>
    /// <exception cref="Win32Exception">The executable could not be started.</exception>
    public static async Task<Result> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        Action<string>? onStdoutLine,
        bool captureStdout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);
        // yt-dlp is Python: make sure it writes UTF-8 even where the locale is not set (e.g. minimal containers).
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdout = new StringBuilder();
        var stdoutTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (captureStdout)
                    stdout.AppendLine(line);
                onStdoutLine?.Invoke(line);
            }
        });
        var stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw;
        }

        await stdoutTask;
        var stderr = await stderrTask;
        if (stderr.Length > StderrTailLength)
            stderr = stderr[^StderrTailLength..];

        return new Result(process.ExitCode, stdout.ToString(), stderr);
    }
}
