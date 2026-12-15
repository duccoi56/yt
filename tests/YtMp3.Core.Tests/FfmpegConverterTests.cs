using YtMp3.Core;
using YtMp3.Tests.Shared;

namespace YtMp3.Core.Tests;

public class FfmpegConverterTests
{
    [Fact]
    public void Mp3_arguments_reencode_with_lame()
    {
        var args = FfmpegConverter.BuildAudioArguments("in.webm", "out.mp3", new ConversionOptions { BitrateKbps = 320 }, streamCopy: false);
        var joined = string.Join(' ', args);

        Assert.Contains("-c:a libmp3lame -b:a 320k", joined);
        Assert.Contains("-f mp3", joined);
        Assert.Contains("-map 0:a:0", joined);
        Assert.Equal("out.mp3", args[^1]);
    }

    [Fact]
    public void Stream_copy_has_no_bitrate()
    {
        var args = FfmpegConverter.BuildAudioArguments("in.webm", "out.ogg", new ConversionOptions { Format = AudioFormat.Ogg }, streamCopy: true);

        Assert.Contains("copy", args);
        Assert.DoesNotContain("-b:a", args);
    }

    [Fact]
    public void Hostile_file_name_stays_a_single_argument()
    {
        const string evil = "x.mp3 -f lavfi -i anything; rm -rf /";
        var args = FfmpegConverter.BuildAudioArguments("in.webm", evil, new ConversionOptions(), streamCopy: false);
        Assert.Equal(evil, args[^1]);
    }

    [Theory]
    [InlineData("out_time_us=1500000", 1500000)]
    [InlineData("out_time_us=0", 0)]
    public void Parses_progress_lines(string line, double expected)
    {
        Assert.True(FfmpegConverter.TryParseOutTimeUs(line, out var us));
        Assert.Equal(expected, us);
    }

    [Theory]
    [InlineData("out_time_us=N/A")]
    [InlineData("out_time_us=-5")]
    [InlineData("progress=end")]
    public void Ignores_other_progress_lines(string line)
    {
        Assert.False(FfmpegConverter.TryParseOutTimeUs(line, out _));
    }

    [Fact]
    public async Task Missing_binary_reports_FfmpegNotFound()
    {
        var converter = new FfmpegConverter("/nonexistent/ffmpeg");
        var ex = await Assert.ThrowsAsync<YtMp3Exception>(() => converter.GetVersionAsync());
        Assert.Equal(ErrorCode.FfmpegNotFound, ex.Code);
    }

    [Fact]
    public async Task Corrupt_input_reports_ConversionFailed()
    {
        using var dir = new TempDir();
        var input = Path.Combine(dir.Path, "bad.webm");
        await File.WriteAllTextAsync(input, "not audio");

        var ex = await Assert.ThrowsAsync<YtMp3Exception>(() => new FfmpegConverter().ConvertAudioAsync(
            input, Path.Combine(dir.Path, "out.mp3"), new ConversionOptions(), false, null));
        Assert.Equal(ErrorCode.ConversionFailed, ex.Code);
    }
}
