using YtMp3.Core;
using YtMp3.Tests.Shared;

namespace YtMp3.Core.Tests;

public class FileNameSanitizerTests
{
    [Theory]
    [InlineData("Sơn Tùng M-TP | Chúng Ta Của Tương Lai", "Sơn Tùng M-TP _ Chúng Ta Của Tương Lai")]
    [InlineData("AC/DC: Back in Black?", "AC_DC_ Back in Black")]
    [InlineData("a<>:\"/\\|?*b", "a_b")]
    [InlineData("  lots   of\tspace  ", "lots of space")]
    [InlineData("ends with dots...", "ends with dots")]
    [InlineData("line\nbreak", "line break")]
    [InlineData("bell\u0007char", "bell_char")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.txt", "_nul.txt")]
    [InlineData("???", "audio")]
    [InlineData("", "audio")]
    [InlineData(null, "audio")]
    public void Sanitizes(string? input, string expected)
    {
        Assert.Equal(expected, FileNameSanitizer.Sanitize(input));
    }

    [Fact]
    public void Normalizes_decomposed_vietnamese_to_nfc()
    {
        var decomposed = "Tiếng Việt".Normalize(System.Text.NormalizationForm.FormD);
        Assert.Equal("Tiếng Việt".Normalize(System.Text.NormalizationForm.FormC), FileNameSanitizer.Sanitize(decomposed));
    }

    [Fact]
    public void Truncates_without_splitting_surrogate_pairs()
    {
        var name = new string('a', 9) + "😀😀";
        var result = FileNameSanitizer.Sanitize(name, maxLength: 10);
        Assert.Equal(new string('a', 9), result);
    }

    [Fact]
    public void GetUniquePath_appends_counter()
    {
        var dir = Directory.CreateTempSubdirectory("ytmp3-test-").FullName;
        try
        {
            var first = FileNameSanitizer.GetUniquePath(dir, "song", "mp3");
            File.WriteAllText(first, "");
            var second = FileNameSanitizer.GetUniquePath(dir, "song", "mp3");

            Assert.Equal(Path.Combine(dir, "song.mp3"), first);
            Assert.Equal(Path.Combine(dir, "song (2).mp3"), second);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
