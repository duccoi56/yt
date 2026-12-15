using YtMp3.Core;

namespace YtMp3.Core.Tests;

public class YoutubeUrlTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("http://youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ&t=42s")]
    [InlineData("https://music.youtube.com/watch?v=dQw4w9WgXcQ&list=RDAMVM")]
    [InlineData("https://www.youtube.com/watch?list=PL123&v=dQw4w9WgXcQ&index=3")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abcdef")]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ?feature=share")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ")]
    [InlineData("www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("youtu.be/dQw4w9WgXcQ")]
    [InlineData("  https://WWW.YOUTUBE.COM/watch?v=dQw4w9WgXcQ  ")]
    [InlineData("dQw4w9WgXcQ")]
    public void Accepts_valid_urls(string input)
    {
        Assert.True(YoutubeUrl.TryParseVideoId(input, out var id));
        Assert.Equal("dQw4w9WgXcQ", id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://youtube.com.evil.com/watch?v=dQw4w9WgXcQ")] // passed the original app's Contains() check
    [InlineData("https://evilyoutube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evil.com/?u=youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://evil.com/youtu.be/dQw4w9WgXcQ")]
    [InlineData("ftp://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://www.youtube.com/playlist?list=PL123")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ<script>")]
    [InlineData("https://www.youtube.com/@channel")]
    [InlineData("https://youtu.be/")]
    public void Rejects_invalid_urls(string? input)
    {
        Assert.False(YoutubeUrl.TryParseVideoId(input, out _));
    }

    [Fact]
    public void Bare_id_can_be_disallowed()
    {
        Assert.False(YoutubeUrl.TryParseVideoId("dQw4w9WgXcQ", out _, allowBareId: false));
    }

    [Fact]
    public void ParseVideoId_throws_InvalidUrl()
    {
        var ex = Assert.Throws<YtMp3Exception>(() => YoutubeUrl.ParseVideoId("https://example.com"));
        Assert.Equal(ErrorCode.InvalidUrl, ex.Code);
    }
}
