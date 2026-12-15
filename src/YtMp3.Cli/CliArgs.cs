using System.Globalization;
using YtMp3.Core;

namespace YtMp3.Cli;

internal enum CliCommand { Convert, Info, Check, Help }

internal sealed record CliArgs(
    CliCommand Command,
    IReadOnlyList<string> Inputs,
    ConversionOptions Options,
    string OutputDirectory,
    string FfmpegPath)
{
    public const string Usage = """
        ytmp3 - convert YouTube videos to MP3 / OGG / M4A

        Usage:
          ytmp3 <url|id> [<url|id> ...] [options]   Convert one or more videos
          ytmp3 info <url|id>                         Show video info without downloading
          ytmp3 check                                 Check that ffmpeg is available

        Options:
          -f, --format <mp3|ogg|m4a>  Output format (default: mp3)
          -b, --bitrate <kbps>        64, 96, 128, 160, 192, 256, 320 (default: 192)
          -o, --output <dir>          Output directory (default: current directory)
              --max-minutes <n>       Reject longer videos, 0 = unlimited (default: 60)
              --no-tags               Do not write title/artist/cover tags
              --no-cover              Do not embed the thumbnail as cover art
              --no-copy               Always re-encode (ogg/m4a are copied when possible)
              --ffmpeg <path>         Path to the ffmpeg binary (default: ffmpeg on PATH)
          -h, --help                  Show this help
        """;

    public static CliArgs Parse(IReadOnlyList<string> args)
    {
        var command = CliCommand.Convert;
        var inputs = new List<string>();
        var options = new ConversionOptions();
        var output = Directory.GetCurrentDirectory();
        var ffmpeg = "ffmpeg";

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            string NextValue() => i + 1 < args.Count
                ? args[++i]
                : throw new ArgumentException($"Option {arg} needs a value.");

            switch (arg)
            {
                case "-h" or "--help":
                    command = CliCommand.Help;
                    break;
                case "-f" or "--format":
                    var formatText = NextValue();
                    if (!AudioFormatExtensions.TryParse(formatText, out var format))
                        throw new ArgumentException($"Unknown format '{formatText}'. Use mp3, ogg or m4a.");
                    options = options with { Format = format };
                    break;
                case "-b" or "--bitrate":
                    options = options with { BitrateKbps = ParseInt(arg, NextValue()) };
                    break;
                case "-o" or "--output":
                    output = Path.GetFullPath(NextValue());
                    break;
                case "--max-minutes":
                    var minutes = ParseInt(arg, NextValue());
                    options = options with { MaxDuration = minutes > 0 ? TimeSpan.FromMinutes(minutes) : null };
                    break;
                case "--no-tags":
                    options = options with { EmbedMetadata = false };
                    break;
                case "--no-cover":
                    options = options with { EmbedCover = false };
                    break;
                case "--no-copy":
                    options = options with { PreferStreamCopy = false };
                    break;
                case "--ffmpeg":
                    ffmpeg = NextValue();
                    break;
                case "info" when inputs.Count == 0 && command == CliCommand.Convert:
                    command = CliCommand.Info;
                    break;
                case "check" when inputs.Count == 0 && command == CliCommand.Convert:
                    command = CliCommand.Check;
                    break;
                default:
                    if (arg.StartsWith('-') && arg.Length > 1 && !YoutubeUrl.IsValidVideoId(arg))
                        throw new ArgumentException($"Unknown option '{arg}'.");
                    inputs.Add(arg);
                    break;
            }
        }

        if (command is CliCommand.Convert or CliCommand.Info && inputs.Count == 0)
            command = CliCommand.Help;

        options.Validate();
        return new CliArgs(command, inputs, options, output, ffmpeg);
    }

    private static int ParseInt(string option, string value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw new ArgumentException($"Option {option} expects a number, got '{value}'.");
}
