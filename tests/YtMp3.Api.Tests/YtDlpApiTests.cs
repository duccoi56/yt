using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YtMp3.Api.Jobs;
using YtMp3.Tests.Shared;

namespace YtMp3.Api.Tests;

/// <summary>The app wired to yt-dlp (a fake yt-dlp script), exactly as the Docker image runs it.</summary>
public class YtDlpApiTests
{
    private const string Meta = """
        {"id":"dQw4w9WgXcQ","title":"Sơn Tùng M-TP | Chúng Ta Của Tương Lai","channel":"Sơn Tùng M-TP Official",
         "duration":3.0,"upload_date":"20240308","live_status":"not_live",
         "thumbnails":[{"url":"http://127.0.0.1:9/none.jpg","width":320,"height":180}]}
        """;

    private static ApiFactory Create(FakeYtDlp fake, Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>
        {
            ["YtMp3:Extractor"] = "YtDlp",
            ["YtMp3:YtDlpPath"] = fake.Path,
        };
        foreach (var (k, v) in extra ?? [])
            settings[k] = v;
        return new ApiFactory(settings: settings, replaceExtractor: false);
    }

    [Fact]
    public async Task Health_reports_ytdlp_version_and_cookies()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(Meta);
        using var dir = new TempDir();
        var cookies = Path.Combine(dir.Path, "cookies.txt");
        await File.WriteAllTextAsync(cookies, "# Netscape HTTP Cookie File\n");

        using var factory = Create(fake, new() { ["YtMp3:CookiesFile"] = cookies });
        var health = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/health");

        Assert.Equal("yt-dlp 2026.12.12", health.GetProperty("extractor").GetString());
        Assert.True(health.GetProperty("cookies").GetBoolean());
        Assert.False(health.GetProperty("proxy").GetBoolean());
    }

    [Fact]
    public async Task Auto_uses_YoutubeExplode_when_ytdlp_is_not_installed()
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:YtDlpPath"] = "/nonexistent/yt-dlp" }, replaceExtractor: false);
        var health = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/health");

        Assert.Equal("YoutubeExplode", health.GetProperty("extractor").GetString());
        Assert.False(health.GetProperty("cookies").GetBoolean());
    }

    [Fact]
    public async Task Auto_uses_ytdlp_when_found()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(Meta);
        using var factory = new ApiFactory(settings: new() { ["YtMp3:YtDlpPath"] = fake.Path }, replaceExtractor: false);
        var health = await factory.CreateClient().GetFromJsonAsync<JsonElement>("/api/health");

        Assert.Equal("yt-dlp 2026.12.12", health.GetProperty("extractor").GetString());
    }

    [Fact]
    public async Task Converts_through_ytdlp()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(Meta);
        using var factory = Create(fake);
        var client = factory.CreateClient();

        var info = await client.GetFromJsonAsync<JsonElement>("/api/info?url=https%3A%2F%2Fyoutu.be%2FdQw4w9WgXcQ");
        Assert.Equal("Sơn Tùng M-TP | Chúng Ta Của Tương Lai", info.GetProperty("title").GetString());

        var created = await factory.CreateJobAsync(client, new { urls = new[] { "https://youtu.be/dQw4w9WgXcQ" }, format = "ogg" });
        var job = await ApiFactory.WaitForFinishAsync(client, created.Id);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.True(job.Items[0].StreamCopied);
        var bytes = await client.GetByteArrayAsync(job.DownloadUrl);
        Assert.Equal("OggS"u8.ToArray(), bytes[..4]);
    }

    [Fact]
    public async Task Bot_check_is_reported_as_BlockedByYoutube()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync(Meta, mode: "bot");
        using var factory = Create(fake);
        var client = factory.CreateClient();

        var info = await client.GetAsync("/api/info?url=dQw4w9WgXcQ");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, info.StatusCode);
        Assert.Equal("BlockedByYoutube", await ApiFactory.ErrorCodeAsync(info));

        var created = await factory.CreateJobAsync(client, new { urls = new[] { "dQw4w9WgXcQ" } });
        var job = await ApiFactory.WaitForFinishAsync(client, created.Id);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Equal("BlockedByYoutube", job.Items[0].Error!.Code);
    }

    [Fact]
    public void Unknown_extractor_setting_fails_at_startup()
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:Extractor"] = "Bogus" });
        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }
}
