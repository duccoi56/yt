using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using YtMp3.Api.Infrastructure;
using YtMp3.Api.Jobs;
using YtMp3.Core;
using JsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace YtMp3.Api.Endpoints;

public static class ApiEndpoints
{
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(150);

    public static IEndpointRouteBuilder MapYtMp3Api(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", GetHealthAsync);
        api.MapGet("/config", GetConfig);
        api.MapGet("/info", GetInfoAsync);
        api.MapPost("/jobs", CreateJob);
        api.MapGet("/jobs/{id}", GetJob);
        api.MapGet("/jobs/{id}/events", StreamEventsAsync);
        api.MapPost("/jobs/{id}/cancel", CancelJob);
        api.MapGet("/jobs/{id}/file", DownloadJobFileAsync);
        api.MapGet("/jobs/{id}/items/{index:int}/file", DownloadItemFile);

        return app;
    }

    private static async Task<IResult> GetHealthAsync(
        FfmpegConverter ffmpeg, ExtractorSelection extractor, IServiceProvider services,
        JobQueue queue, JobStore jobs, ConversionCache cache, CancellationToken ct)
    {
        try
        {
            var version = await ffmpeg.GetVersionAsync(ct);
            string extractorVersion;
            try
            {
                extractorVersion = extractor.UseYtDlp
                    ? "yt-dlp " + await services.GetRequiredService<YtDlpExtractor>().GetVersionAsync(ct)
                    : "YoutubeExplode";
            }
            catch (YtMp3Exception ex)
            {
                extractorVersion = "error: " + ex.Message;
            }

            return Results.Ok(new
            {
                status = "ok",
                ffmpeg = version,
                extractor = extractorVersion,
                cookies = extractor.HasCookies,
                proxy = extractor.HasProxy,
                queued = queue.Pending,
                jobs = jobs.Count,
                cachedFiles = cache.Count,
                cachedBytes = cache.TotalBytes,
            });
        }
        catch (YtMp3Exception ex)
        {
            return ApiErrors.Problem(StatusCodes.Status503ServiceUnavailable, ex.Code.ToString(), ex.Message);
        }
    }

    /// <summary>Limits and choices the UI needs to render its form.</summary>
    private static IResult GetConfig(IOptions<YtMp3Options> options) => Results.Ok(new
    {
        formats = new[] { "mp3", "ogg", "m4a" },
        bitrates = ConversionOptions.SupportedBitrates,
        defaultBitrate = options.Value.DefaultBitrate,
        maxUrlsPerJob = options.Value.MaxUrlsPerJob,
        maxDurationMinutes = options.Value.MaxDurationMinutes,
    });

    private static async Task<IResult> GetInfoAsync(string? url, IYoutubeExtractor extractor, CancellationToken ct)
    {
        if (!YoutubeUrl.TryParseVideoId(url, out var videoId))
            return ApiErrors.Problem(StatusCodes.Status400BadRequest, nameof(ErrorCode.InvalidUrl), "Not a valid YouTube video URL.");

        try
        {
            return Results.Ok(VideoInfoDto.From(await extractor.GetMetadataAsync(videoId, ct)));
        }
        catch (YtMp3Exception ex)
        {
            return ApiErrors.From(ex);
        }
    }

    private static IResult CreateJob(
        CreateJobRequest request,
        HttpContext http,
        JobStore jobs,
        JobQueue queue,
        IOptions<YtMp3Options> options,
        TimeProvider time)
    {
        var settings = options.Value;
        var urls = (request.Urls ?? []).Select(u => u?.Trim()).Where(u => !string.IsNullOrEmpty(u)).Cast<string>().ToList();

        if (urls.Count == 0)
            return ApiErrors.Problem(StatusCodes.Status400BadRequest, nameof(ErrorCode.InvalidUrl), "Provide at least one URL.");

        var invalid = urls.Where(u => !YoutubeUrl.TryParseVideoId(u, out _)).ToList();
        if (invalid.Count > 0)
            return ApiErrors.Problem(StatusCodes.Status400BadRequest, nameof(ErrorCode.InvalidUrl),
                "Some URLs are not valid YouTube video URLs.", new Dictionary<string, object?> { ["invalidUrls"] = invalid });

        // The same video twice in one batch is converted (and zipped) once.
        var videos = urls
            .Select(u => (Url: u, VideoId: YoutubeUrl.ParseVideoId(u)))
            .DistinctBy(v => v.VideoId)
            .ToList();

        if (videos.Count > settings.MaxUrlsPerJob)
            return ApiErrors.Problem(StatusCodes.Status400BadRequest, "TooManyUrls",
                $"At most {settings.MaxUrlsPerJob} videos per job.", new Dictionary<string, object?> { ["max"] = settings.MaxUrlsPerJob });

        AudioFormat format = AudioFormat.Mp3;
        if (request.Format is not null && !AudioFormatExtensions.TryParse(request.Format, out format))
            return ApiErrors.Problem(StatusCodes.Status400BadRequest, nameof(ErrorCode.InvalidOptions), $"Unknown format '{request.Format}'.");

        var conversion = new ConversionOptions
        {
            Format = format,
            BitrateKbps = request.Bitrate ?? settings.DefaultBitrate,
            EmbedMetadata = true,
            EmbedCover = request.EmbedCover ?? true,
            MaxDuration = settings.MaxDurationMinutes > 0 ? TimeSpan.FromMinutes(settings.MaxDurationMinutes) : null,
        };

        try
        {
            conversion.Validate();
        }
        catch (YtMp3Exception ex)
        {
            return ApiErrors.From(ex);
        }

        var job = new Job(Guid.NewGuid().ToString("N"), videos, conversion, time);
        if (!queue.TryEnqueue(job))
            return ApiErrors.Problem(StatusCodes.Status503ServiceUnavailable, "QueueFull", "The server is busy. Please try again in a few minutes.");

        jobs.Add(job);
        return Results.Accepted($"{http.Request.PathBase}/api/jobs/{job.Id}", job.ToDto(http.Request.PathBase));
    }

    private static IResult GetJob(string id, HttpContext http, JobStore jobs) =>
        jobs.TryGet(id, out var job) ? Results.Ok(job.ToDto(http.Request.PathBase)) : ApiErrors.JobNotFound(id);

    private static IResult CancelJob(string id, HttpContext http, JobStore jobs)
    {
        if (!jobs.TryGet(id, out var job))
            return ApiErrors.JobNotFound(id);

        job.Cancel();
        return Results.Ok(job.ToDto(http.Request.PathBase));
    }

    /// <summary>
    /// Server-Sent Events: an "job" event with the full job snapshot whenever it changes
    /// (coalesced), comment keep-alives, and a final "done" event once every item has finished.
    /// </summary>
    private static async Task StreamEventsAsync(string id, HttpContext http, JobStore jobs, IOptions<JsonOptions> json)
    {
        if (!jobs.TryGet(id, out var job))
        {
            await ApiErrors.JobNotFound(id).ExecuteAsync(http);
            return;
        }

        var response = http.Response;
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no"; // nginx: do not buffer the stream
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var ct = http.RequestAborted;
        var serializer = json.Value.SerializerOptions;
        long sent = -1;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var dto = job.ToDto(http.Request.PathBase);
                if (dto.Version != sent)
                {
                    await WriteEventAsync(response, "job", JsonSerializer.Serialize(dto, serializer), ct);
                    sent = dto.Version;
                }

                if (dto.FinishedAt is not null)
                {
                    await WriteEventAsync(response, "done", JsonSerializer.Serialize(new { dto.Id, dto.Status }, serializer), ct);
                    return;
                }

                try
                {
                    await job.WaitForChangeAsync(sent, ct).WaitAsync(KeepAliveInterval, ct);
                    await Task.Delay(CoalesceDelay, ct);
                }
                catch (TimeoutException)
                {
                    await response.WriteAsync(": keep-alive\n\n", ct);
                    await response.Body.FlushAsync(ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client went away.
        }
    }

    private static async Task WriteEventAsync(HttpResponse response, string name, string data, CancellationToken ct)
    {
        await response.WriteAsync($"event: {name}\ndata: {data}\n\n", ct);
        await response.Body.FlushAsync(ct);
    }

    /// <summary>One finished file as-is, or a zip of all finished files for a batch.</summary>
    private static async Task<IResult> DownloadJobFileAsync(string id, JobStore jobs, ConversionCache cache, DataDirectories directories)
    {
        if (!jobs.TryGet(id, out var job))
            return ApiErrors.JobNotFound(id);

        if (!job.IsFinished)
            return ApiErrors.Problem(StatusCodes.Status409Conflict, "NotReady", "The job is still running.");

        var completed = job.CompletedItems();
        if (completed.Count == 0)
            return ApiErrors.Problem(StatusCodes.Status404NotFound, "NoFiles", "No video in this job was converted successfully.");

        if (completed.Count == 1)
            return FileResult(completed[0].Audio!, cache);

        foreach (var item in completed)
            cache.Touch(item.Audio!.Key);

        try
        {
            var zip = await job.GetOrCreateZipAsync(directories.JobDirectory(job.Id));
            return Results.File(zip, "application/zip", Path.GetFileName(zip), enableRangeProcessing: true);
        }
        catch (FileNotFoundException)
        {
            return ApiErrors.Problem(StatusCodes.Status410Gone, "Expired", "The converted files have expired. Please convert again.");
        }
    }

    private static IResult DownloadItemFile(string id, int index, JobStore jobs, ConversionCache cache)
    {
        if (!jobs.TryGet(id, out var job))
            return ApiErrors.JobNotFound(id);

        var item = job.CompletedItems().FirstOrDefault(i => i.Index == index);
        return item is null
            ? ApiErrors.Problem(StatusCodes.Status404NotFound, "NoFiles", "This item has no converted file.")
            : FileResult(item.Audio!, cache);
    }

    private static IResult FileResult(CachedAudio audio, ConversionCache cache)
    {
        cache.Touch(audio.Key);
        if (!File.Exists(audio.FilePath))
            return ApiErrors.Problem(StatusCodes.Status410Gone, "Expired", "The converted file has expired. Please convert again.");

        // FileDownloadName produces Content-Disposition with an RFC 5987 filename* for Vietnamese titles.
        return Results.File(audio.FilePath, audio.Format.MimeType(), audio.FileName, enableRangeProcessing: true);
    }
}
