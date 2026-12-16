using YtMp3.Api.Endpoints;
using YtMp3.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddYtMp3(builder.Configuration);

var app = builder.Build();

// Look up ffmpeg / yt-dlp versions in the background so the first health check answers at once.
_ = app.Services.GetRequiredService<ToolVersions>().GetAsync();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapYtMp3Api();

app.Run();

public partial class Program;
