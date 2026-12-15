using YtMp3.Core;

namespace YtMp3.Core.Tests;

public class FormatAndOptionsTests
{
    [Theory]
    [InlineData("mp3", AudioFormat.Mp3)]
    [InlineData(".MP3", AudioFormat.Mp3)]
    [InlineData("ogg", AudioFormat.Ogg)]
    [InlineData("opus", AudioFormat.Ogg)]
    [InlineData("aac", AudioFormat.M4a)]
    [InlineData("m4a", AudioFormat.M4a)]
    public void Parses_formats(string input, AudioFormat expected)
    {
        Assert.True(AudioFormatExtensions.TryParse(input, out var format));
        Assert.Equal(expected, format);
    }

    [Theory]
    [InlineData(AudioFormat.Ogg, "opus", true)]
    [InlineData(AudioFormat.M4a, "mp4a.40.2", true)]
    [InlineData(AudioFormat.Ogg, "mp4a.40.2", false)]
    [InlineData(AudioFormat.M4a, "opus", false)]
    [InlineData(AudioFormat.Mp3, "opus", false)]
    [InlineData(AudioFormat.Mp3, "mp4a.40.2", false)]
    public void Stream_copy_compatibility(AudioFormat format, string codec, bool expected)
    {
        Assert.Equal(expected, format.CanStreamCopyFrom(codec));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(1000)]
    public void Rejects_unsupported_bitrates(int kbps)
    {
        var ex = Assert.Throws<YtMp3Exception>(() => new ConversionOptions { BitrateKbps = kbps }.Validate());
        Assert.Equal(ErrorCode.InvalidOptions, ex.Code);
    }
}
