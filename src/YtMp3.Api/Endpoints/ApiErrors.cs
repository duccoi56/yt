using YtMp3.Core;

namespace YtMp3.Api.Endpoints;

/// <summary>RFC 7807 problem responses carrying a machine-readable "code" the UI translates.</summary>
public static class ApiErrors
{
    public static IResult Problem(int status, string code, string message, IDictionary<string, object?>? extra = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        if (extra is not null)
            foreach (var (k, v) in extra)
                extensions[k] = v;

        return Results.Problem(statusCode: status, title: message, extensions: extensions);
    }

    public static IResult From(YtMp3Exception ex) => Problem(StatusFor(ex.Code), ex.Code.ToString(), ex.Message);

    public static int StatusFor(ErrorCode code) => code switch
    {
        ErrorCode.InvalidUrl or ErrorCode.InvalidOptions => StatusCodes.Status400BadRequest,
        ErrorCode.VideoUnavailable or ErrorCode.NoAudioStream => StatusCodes.Status404NotFound,
        ErrorCode.VideoTooLong or ErrorCode.LiveStreamNotSupported => StatusCodes.Status422UnprocessableEntity,
        ErrorCode.DownloadFailed => StatusCodes.Status502BadGateway,
        ErrorCode.BlockedByYoutube => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status500InternalServerError,
    };

    public static IResult JobNotFound(string id) =>
        Problem(StatusCodes.Status404NotFound, "JobNotFound", $"Job '{id}' does not exist or has expired.");
}
