using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using YtMp3.Api.Jobs;
using YtMp3.Core;

namespace YtMp3.Api.Infrastructure;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddYtMp3(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<YtMp3Options>()
            .Bind(configuration.GetSection(YtMp3Options.Section))
            .Validate(o => !o.Validate().Any(), "Invalid YtMp3 configuration (see YtMp3Options.Validate).")
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddMemoryCache();
        services.AddProblemDetails();

        services.AddSingleton<YoutubeExplodeExtractor>();
        services.AddSingleton<IYoutubeExtractor>(sp => new CachedMetadataExtractor(
            sp.GetRequiredService<YoutubeExplodeExtractor>(),
            sp.GetRequiredService<IMemoryCache>()));

        services.AddSingleton(sp => new FfmpegConverter(sp.GetRequiredService<IOptions<YtMp3Options>>().Value.FfmpegPath));
        services.AddSingleton<DataDirectories>();
        services.AddSingleton(sp => new ConversionPipeline(
            sp.GetRequiredService<IYoutubeExtractor>(),
            sp.GetRequiredService<FfmpegConverter>(),
            sp.GetRequiredService<DataDirectories>().Work));

        services.AddSingleton<ConversionCache>();
        services.AddSingleton<JobStore>();
        services.AddSingleton<JobQueue>();
        services.AddSingleton<ConversionWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<ConversionWorker>());
        services.AddSingleton<CleanupService>();
        services.AddHostedService(sp => sp.GetRequiredService<CleanupService>());

        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        });

        return services;
    }
}
