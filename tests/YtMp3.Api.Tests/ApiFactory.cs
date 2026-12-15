using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using YtMp3.Api.Jobs;
using YtMp3.Core;
using YtMp3.Tests.Shared;

namespace YtMp3.Api.Tests;

/// <summary>Runs the real app in memory with a fake YouTube, a fake clock and a private data directory.</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly TempDir _data = new();
    private readonly Dictionary<string, string> _settings;

    private readonly bool _replaceExtractor;

    /// <param name="replaceExtractor">False = keep the app's own extractor selection (yt-dlp / YoutubeExplode).</param>
    public ApiFactory(FakeYoutubeExtractor? extractor = null, Dictionary<string, string>? settings = null, bool replaceExtractor = true)
    {
        Extractor = extractor ?? new FakeYoutubeExtractor();
        _settings = settings ?? [];
        _replaceExtractor = replaceExtractor;
    }

    public FakeYoutubeExtractor Extractor { get; }
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    public string DataDirectory => _data.Path;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("YtMp3:DataDirectory", _data.Path);
        builder.UseSetting("YtMp3:CleanupIntervalSeconds", "86400");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        builder.UseSetting("Logging:LogLevel:YtMp3.Api.Jobs.ConversionWorker", "Error");
        foreach (var (key, value) in _settings)
            builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            if (_replaceExtractor)
            {
                services.RemoveAll<IYoutubeExtractor>();
                services.AddSingleton<IYoutubeExtractor>(Extractor);
            }

            services.AddSingleton<TimeProvider>(Time);
        });
    }

    protected override void Dispose(bool disposing)
    {
        // Let anything blocked on the gate finish so the host can stop.
        Extractor.DownloadGate?.TrySetResult();
        base.Dispose(disposing);
        if (disposing)
            _data.Dispose();
    }

    public async Task<JobDto> CreateJobAsync(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/jobs", request);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JobDto>(Json))!;
    }

    public static async Task<JobDto> GetJobAsync(HttpClient client, string id) =>
        (await client.GetFromJsonAsync<JobDto>($"/api/jobs/{id}", Json))!;

    public static async Task<JobDto> WaitForAsync(HttpClient client, string id, Func<JobDto, bool> condition, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            var job = await GetJobAsync(client, id);
            if (condition(job))
                return job;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Job {id} did not reach the expected state. Last: {JsonSerializer.Serialize(job, Json)}");
            await Task.Delay(50);
        }
    }

    public static Task<JobDto> WaitForFinishAsync(HttpClient client, string id) =>
        WaitForAsync(client, id, j => j.FinishedAt is not null);

    public static async Task WaitUntilAsync(Func<bool> condition, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not met in time.");
            await Task.Delay(20);
        }
    }

    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
