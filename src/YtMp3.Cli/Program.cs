using YtMp3.Cli;
using YtMp3.Core;

Console.OutputEncoding = System.Text.Encoding.UTF8;

CliArgs cli;
try
{
    cli = CliArgs.Parse(args);
}
catch (Exception ex) when (ex is ArgumentException or YtMp3Exception)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    Console.Error.WriteLine("Run 'ytmp3 --help' for usage.");
    return 2;
}

if (cli.Command == CliCommand.Help)
{
    Console.WriteLine(CliArgs.Usage);
    return 0;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var ffmpeg = new FfmpegConverter(cli.FfmpegPath);
using var extractor = new YoutubeExplodeExtractor();
var pipeline = new ConversionPipeline(extractor, ffmpeg);

try
{
    switch (cli.Command)
    {
        case CliCommand.Check:
            Console.WriteLine(await ffmpeg.GetVersionAsync(cts.Token));
            return 0;

        case CliCommand.Info:
            foreach (var input in cli.Inputs)
            {
                var video = await pipeline.GetInfoAsync(input, cts.Token);
                Console.WriteLine($"Id:       {video.Id}");
                Console.WriteLine($"Title:    {video.Title}");
                Console.WriteLine($"Channel:  {video.Author}");
                Console.WriteLine($"Duration: {(video.IsLive ? "live" : video.Duration?.ToString(@"hh\:mm\:ss"))}");
                Console.WriteLine($"Uploaded: {video.UploadDate:yyyy-MM-dd}");
                Console.WriteLine($"Url:      {video.Url}");
                Console.WriteLine();
            }
            return 0;
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled.");
    return 130;
}
catch (YtMp3Exception ex)
{
    Console.Error.WriteLine($"error [{ex.Code}]: {ex.Message}");
    return 1;
}

// Convert: process sequentially, keep going on failure, summarize at the end.
var failures = 0;
for (var i = 0; i < cli.Inputs.Count; i++)
{
    var input = cli.Inputs[i];
    var prefix = cli.Inputs.Count > 1 ? $"[{i + 1}/{cli.Inputs.Count}] " : "";
    var reporter = new ConsoleProgress(prefix);

    try
    {
        var result = await pipeline.ConvertAsync(input, cli.OutputDirectory, cli.Options, reporter, cts.Token);
        reporter.Finish();
        var mode = result.StreamCopied ? "stream copy" : $"{cli.Options.BitrateKbps} kbps";
        Console.WriteLine($"{prefix}✔ {result.FileName}  ({result.SizeBytes / 1024.0 / 1024.0:0.0} MB, {mode})");
    }
    catch (OperationCanceledException)
    {
        reporter.Finish();
        Console.Error.WriteLine("Cancelled.");
        return 130;
    }
    catch (YtMp3Exception ex)
    {
        reporter.Finish();
        Console.Error.WriteLine($"{prefix}✘ {input}: [{ex.Code}] {ex.Message}");
        failures++;
    }
}

if (cli.Inputs.Count > 1)
    Console.WriteLine($"Done: {cli.Inputs.Count - failures} succeeded, {failures} failed. Output: {cli.OutputDirectory}");

return failures == 0 ? 0 : 1;
