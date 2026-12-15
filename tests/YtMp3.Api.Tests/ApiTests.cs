using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using YtMp3.Api.Jobs;
using YtMp3.Tests.Shared;

namespace YtMp3.Api.Tests;

public class ApiTests
{
    private const string Id1 = "aaaaaaaaaaa", Id2 = "bbbbbbbbbbb", Id3 = "ccccccccccc";
    private static string Url(string id) => $"https://www.youtube.com/watch?v={id}";

    [Fact]
    public async Task Serves_the_web_ui()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var html = await client.GetStringAsync("/");
        Assert.Contains("Chuyển YouTube sang MP3", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/app.js")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/styles.css")).StatusCode);
    }

    [Fact]
    public async Task Health_and_config()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var health = await client.GetFromJsonAsync<JsonElement>("/api/health");
        Assert.StartsWith("ffmpeg version", health.GetProperty("ffmpeg").GetString());

        var config = await client.GetFromJsonAsync<JsonElement>("/api/config");
        Assert.Equal(20, config.GetProperty("maxUrlsPerJob").GetInt32());
        Assert.Equal(192, config.GetProperty("defaultBitrate").GetInt32());
    }

    [Fact]
    public async Task Info_returns_metadata_and_maps_errors()
    {
        using var factory = new ApiFactory();
        factory.Extractor.UnavailableIds.Add(Id2);
        var client = factory.CreateClient();

        var info = await client.GetFromJsonAsync<JsonElement>($"/api/info?url={Uri.EscapeDataString("https://youtu.be/" + Id1)}");
        Assert.Equal(Id1, info.GetProperty("id").GetString());
        Assert.Equal(FakeYoutubeExtractor.DefaultTitle, info.GetProperty("title").GetString());
        Assert.Equal(3, info.GetProperty("durationSeconds").GetDouble());
        Assert.Contains("mqdefault", info.GetProperty("thumbnailUrl").GetString());

        var invalid = await client.GetAsync("/api/info?url=https%3A%2F%2Fyoutube.com.evil.com%2Fwatch%3Fv%3DaaaaaaaaaaA");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("InvalidUrl", await ApiFactory.ErrorCodeAsync(invalid));

        var unavailable = await client.GetAsync($"/api/info?url={Id2}");
        Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
        Assert.Equal("VideoUnavailable", await ApiFactory.ErrorCodeAsync(unavailable));
    }

    [Theory]
    [InlineData("""{"urls":[]}""", "InvalidUrl")]
    [InlineData("""{"urls":["https://evil.com/watch?v=aaaaaaaaaaa"]}""", "InvalidUrl")]
    [InlineData("""{"urls":["aaaaaaaaaaa","bbbbbbbbbbb","ccccccccccc"]}""", "TooManyUrls")]
    [InlineData("""{"urls":["aaaaaaaaaaa"],"format":"wav"}""", "InvalidOptions")]
    [InlineData("""{"urls":["aaaaaaaaaaa"],"bitrate":999}""", "InvalidOptions")]
    public async Task Create_job_validates_input(string body, string expectedCode)
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:MaxUrlsPerJob"] = "2" });
        var client = factory.CreateClient();

        var response = await client.PostAsync("/api/jobs", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expectedCode, await ApiFactory.ErrorCodeAsync(response));
        Assert.Equal(0, factory.Extractor.DownloadRequests);
    }

    [Fact]
    public async Task Invalid_urls_are_listed()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/jobs", new { urls = new[] { Url(Id1), "not a url" } });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["not a url"], body.GetProperty("invalidUrls").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task Single_video_converts_and_downloads_with_utf8_file_name()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var created = await factory.CreateJobAsync(client, new { urls = new[] { Url(Id1) }, format = "mp3", bitrate = 128 });
        Assert.Equal(JobStatus.Queued, created.Status);
        Assert.Equal(1, created.Total);

        var job = await ApiFactory.WaitForFinishAsync(client, created.Id);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal(1.0, job.Progress);
        var item = Assert.Single(job.Items);
        Assert.Equal(JobItemStatus.Completed, item.Status);
        Assert.Equal("Sơn Tùng M-TP _ Chúng Ta Của Tương Lai.mp3", item.FileName);
        Assert.False(item.CacheHit);
        Assert.False(job.DownloadIsZip);

        var response = await client.GetAsync(job.DownloadUrl);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("audio/mpeg", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(item.FileName, response.Content.Headers.ContentDisposition!.FileNameStar);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal("ID3"u8.ToArray(), bytes[..3]);
        Assert.Equal(item.SizeBytes, bytes.Length);

        // Per-item URL serves the same file.
        Assert.Equal(bytes, await client.GetByteArrayAsync(item.DownloadUrl));
    }

    [Fact]
    public async Task Batch_returns_zip_and_reports_failures_per_item()
    {
        using var factory = new ApiFactory();
        factory.Extractor.TitleFor = id => $"Bài {id[0]}";
        factory.Extractor.UnavailableIds.Add(Id2);
        factory.Extractor.DurationOverrides[Id3] = TimeSpan.FromHours(3);
        var client = factory.CreateClient();

        var created = await factory.CreateJobAsync(client, new
        {
            urls = new[] { Url(Id1), Url(Id2), Url(Id3), "https://youtu.be/ddddddddddd" },
            format = "ogg",
        });
        var job = await ApiFactory.WaitForFinishAsync(client, created.Id);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal((4, 2, 2), (job.Total, job.Completed, job.Failed));
        Assert.Equal("VideoUnavailable", job.Items[1].Error!.Code);
        Assert.Equal("VideoTooLong", job.Items[2].Error!.Code);
        Assert.True(job.Items[0].StreamCopied); // Opus source copied into Ogg
        Assert.True(job.DownloadIsZip);

        var response = await client.GetAsync(job.DownloadUrl);
        Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        Assert.Equal(["Bài a.ogg", "Bài d.ogg"], zip.Entries.Select(e => e.FullName).Order());
    }

    [Fact]
    public async Task Same_title_twice_gets_distinct_names_in_zip()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var created = await factory.CreateJobAsync(client, new { urls = new[] { Id1, Id2 } });
        var job = await ApiFactory.WaitForFinishAsync(client, created.Id);

        using var zip = new ZipArchive(await client.GetStreamAsync(job.DownloadUrl));
        Assert.Equal(2, zip.Entries.Select(e => e.FullName).Distinct().Count());
    }

    [Fact]
    public async Task Duplicate_links_to_the_same_video_are_merged()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var job = await factory.CreateJobAsync(client, new { urls = new[] { Url(Id1), "https://youtu.be/" + Id1, Id1 } });

        Assert.Equal(1, job.Total);
    }

    [Fact]
    public async Task Converted_files_are_reused_from_the_cache()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        var first = await ApiFactory.WaitForFinishAsync(client, (await factory.CreateJobAsync(client, new { urls = new[] { Id1 } })).Id);
        var second = await ApiFactory.WaitForFinishAsync(client, (await factory.CreateJobAsync(client, new { urls = new[] { Url(Id1) } })).Id);

        Assert.False(first.Items[0].CacheHit);
        Assert.True(second.Items[0].CacheHit);
        Assert.Equal(1, factory.Extractor.DownloadRequests);

        // Different options → different cache entry.
        await ApiFactory.WaitForFinishAsync(client, (await factory.CreateJobAsync(client, new { urls = new[] { Id1 }, format = "m4a" })).Id);
        Assert.Equal(2, factory.Extractor.DownloadRequests);
    }

    [Fact]
    public async Task Concurrent_jobs_for_the_same_video_share_one_conversion()
    {
        using var factory = new ApiFactory();
        factory.Extractor.DownloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = factory.CreateClient();

        var a = await factory.CreateJobAsync(client, new { urls = new[] { Id1 } });
        var b = await factory.CreateJobAsync(client, new { urls = new[] { Id1 } });
        await ApiFactory.WaitForAsync(client, a.Id, j => j.Items[0].Status == JobItemStatus.Downloading);
        await ApiFactory.WaitForAsync(client, b.Id, j => j.Items[0].Status == JobItemStatus.Downloading);

        factory.Extractor.DownloadGate.SetResult();
        var jobA = await ApiFactory.WaitForFinishAsync(client, a.Id);
        var jobB = await ApiFactory.WaitForFinishAsync(client, b.Id);

        Assert.Equal(JobStatus.Completed, jobA.Status);
        Assert.Equal(JobStatus.Completed, jobB.Status);
        Assert.Equal(1, factory.Extractor.DownloadRequests);
    }

    [Fact]
    public async Task Cancel_stops_running_and_queued_items()
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:MaxConcurrentConversions"] = "1" });
        factory.Extractor.DownloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = factory.CreateClient();

        var created = await factory.CreateJobAsync(client, new { urls = new[] { Id1, Id2 } });
        await ApiFactory.WaitForAsync(client, created.Id, j => j.Items[0].Status == JobItemStatus.Downloading);

        var notReady = await client.GetAsync($"/api/jobs/{created.Id}/file");
        Assert.Equal(HttpStatusCode.Conflict, notReady.StatusCode);

        var cancel = await client.PostAsync($"/api/jobs/{created.Id}/cancel", null);
        var job = (await cancel.Content.ReadFromJsonAsync<JobDto>(ApiFactory.Json))!;

        Assert.Equal(JobStatus.Cancelled, job.Status);
        Assert.All(job.Items, i => Assert.Equal(JobItemStatus.Cancelled, i.Status));
        Assert.Null(job.DownloadUrl);
        Assert.Equal("NoFiles", await ApiFactory.ErrorCodeAsync(await client.GetAsync($"/api/jobs/{created.Id}/file")));

        // The shared conversion is aborted and its scratch folder removed; the second video never starts.
        await ApiFactory.WaitUntilAsync(() => Directory.GetFileSystemEntries(Path.Combine(factory.DataDirectory, "work")).Length == 0);
        await Task.Delay(200);
        Assert.Equal(1, factory.Extractor.DownloadRequests);
    }

    [Fact]
    public async Task Server_sent_events_stream_progress_until_done()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();
        var created = await factory.CreateJobAsync(client, new { urls = new[] { Id1, Id2 } });

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/jobs/{created.Id}/events");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        var events = new List<(string Name, string Data)>();
        string? name = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("event: ")) name = line[7..];
            else if (line.StartsWith("data: ")) events.Add((name!, line[6..]));
            if (name == "done" && events.Count > 0 && events[^1].Name == "done") break;
        }

        Assert.Equal("done", events[^1].Name);
        var jobs = events.Where(e => e.Name == "job").Select(e => JsonSerializer.Deserialize<JobDto>(e.Data, ApiFactory.Json)!).ToList();
        Assert.True(jobs.Count >= 2);
        Assert.Equal(JobStatus.Completed, jobs[^1].Status);
        Assert.Equal(jobs.Select(j => j.Version).Order(), jobs.Select(j => j.Version)); // increasing
    }

    [Fact]
    public async Task Full_queue_returns_503()
    {
        using var factory = new ApiFactory(settings: new()
        {
            ["YtMp3:MaxConcurrentConversions"] = "1",
            ["YtMp3:MaxUrlsPerJob"] = "2",
            ["YtMp3:QueueCapacity"] = "2",
        });
        factory.Extractor.DownloadGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var client = factory.CreateClient();

        var first = await factory.CreateJobAsync(client, new { urls = new[] { Id1, Id2 } });
        await ApiFactory.WaitForAsync(client, first.Id, j => j.Items[0].Status == JobItemStatus.Downloading);

        var response = await client.PostAsJsonAsync("/api/jobs", new { urls = new[] { Id3, "ddddddddddd" } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("QueueFull", await ApiFactory.ErrorCodeAsync(response));
    }

    [Fact]
    public async Task Unknown_job_returns_404()
    {
        using var factory = new ApiFactory();
        var client = factory.CreateClient();

        foreach (var path in new[] { "/api/jobs/nope", "/api/jobs/nope/events", "/api/jobs/nope/file", "/api/jobs/nope/items/0/file" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("JobNotFound", await ApiFactory.ErrorCodeAsync(response));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/jobs/nope/cancel", null)).StatusCode);
    }

    [Fact]
    public async Task Cleanup_expires_jobs_then_cached_files()
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:JobTtlMinutes"] = "60", ["YtMp3:CacheTtlMinutes"] = "120" });
        var client = factory.CreateClient();
        var cleanup = factory.Services.GetRequiredService<CleanupService>();
        var cache = factory.Services.GetRequiredService<ConversionCache>();

        var job = await ApiFactory.WaitForFinishAsync(client, (await factory.CreateJobAsync(client, new { urls = new[] { Id1, Id2 } })).Id);
        await client.GetByteArrayAsync(job.DownloadUrl); // builds the zip
        var jobDir = Path.Combine(factory.DataDirectory, "jobs", job.Id);
        Assert.True(Directory.Exists(jobDir));

        factory.Time.Advance(TimeSpan.FromMinutes(30));
        cleanup.RunOnce();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/jobs/{job.Id}")).StatusCode);

        factory.Time.Advance(TimeSpan.FromMinutes(31));
        cleanup.RunOnce();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/jobs/{job.Id}")).StatusCode);
        Assert.False(Directory.Exists(jobDir));
        Assert.Equal(2, cache.Count); // cache outlives the job

        factory.Time.Advance(TimeSpan.FromMinutes(60));
        cleanup.RunOnce();
        Assert.Equal(0, cache.Count);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(factory.DataDirectory, "cache")));
    }

    [Fact]
    public async Task Invalid_configuration_fails_at_startup()
    {
        using var factory = new ApiFactory(settings: new() { ["YtMp3:JobTtlMinutes"] = "120", ["YtMp3:CacheTtlMinutes"] = "60" });
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains("YtMp3", ex.ToString());
        await Task.CompletedTask;
    }
}
