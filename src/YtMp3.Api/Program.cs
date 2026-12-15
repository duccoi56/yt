using YtMp3.Api.Endpoints;
using YtMp3.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddYtMp3(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapYtMp3Api();

app.Run();

public partial class Program;
