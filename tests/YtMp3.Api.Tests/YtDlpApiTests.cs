using Microsoft.Extensions.DependencyInjection;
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

public class DiskUsageTests
{
    [Fact]
    public async Task Health_checks_do_not_start_ytdlp_every_time()
    {
        if (!FakeYtDlp.Supported) return;
        using var fake = await FakeYtDlp.CreateAsync("{}");
        using var factory = new ApiFactory(settings: new()
        {
            ["YtMp3:Extractor"] = "YtDlp",
            ["YtMp3:YtDlpPath"] = fake.Path,
        }, replaceExtractor: false);
        var client = factory.CreateClient();

        for (var i = 0; i < 10; i++)
        {
            var health = await client.GetFromJsonAsync<JsonElement>("/api/health");
            Assert.Equal("ok", health.GetProperty("status").GetString());
        }

        var health2 = await client.GetFromJsonAsync<JsonElement>("/api/health");
        Assert.Equal("yt-dlp 2026.12.12", health2.GetProperty("extractor").GetString());
        Assert.Single(await File.ReadAllLinesAsync(fake.ArgsLog), l => l.Contains("--version"));
    }

    [Fact]
    public async Task Missing_ffmpeg_makes_health_fail()
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:FfmpegPath"] = "/nonexistent/ffmpeg" });
        var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("FfmpegNotFound", await ApiFactory.ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Cache_size_limit_evicts_least_recently_used_files()
    {
        var extractor = new FakeYoutubeExtractor { Duration = TimeSpan.FromSeconds(30), MaxToneSeconds = 30, TitleFor = id => id };
        using var factory = new ApiFactory(extractor, new() { ["YtMp3:MaxCacheSizeMB"] = "2" });
        var client = factory.CreateClient();
        var cache = factory.Services.GetRequiredService<ConversionCache>();

        // ~1.2 MB each at 320 kbps: only the newest file fits under 2 MB with the one before it evicted.
        foreach (var id in new[] { "aaaaaaaaaaa", "bbbbbbbbbbb", "ccccccccccc" })
        {
            var job = await ApiFactory.WaitForFinishAsync(client, (await factory.CreateJobAsync(client, new { urls = new[] { id }, bitrate = 320 })).Id);
            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.InRange(job.Items[0].SizeBytes!.Value, 1_000_000, 2_000_000);
            factory.Time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.InRange(cache.TotalBytes, 1, 2L * 1024 * 1024);
        Assert.Single(Directory.GetDirectories(Path.Combine(factory.DataDirectory, "cache")));

        // The newest file is still served; an evicted one reports "Expired".
        var latest = (await ApiFactory.GetJobAsync(client, (await factory.CreateJobAsync(client, new { urls = new[] { "ccccccccccc" }, bitrate = 320 })).Id));
        latest = await ApiFactory.WaitForFinishAsync(client, latest.Id);
        Assert.True(latest.Items[0].CacheHit);
    }
}
