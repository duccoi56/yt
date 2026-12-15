# Build: docker build -t ytmp3 .
# Run:   docker run -p 8080:8080 ytmp3   → http://localhost:8080
FROM mcr.microsoft.com/dotnet/sdk:8.0-noble AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /src
COPY Directory.Build.props YtMp3.sln ./
COPY src/YtMp3.Core/YtMp3.Core.csproj src/YtMp3.Core/
COPY src/YtMp3.Api/YtMp3.Api.csproj src/YtMp3.Api/
RUN dotnet restore src/YtMp3.Api/YtMp3.Api.csproj
COPY src/YtMp3.Core/ src/YtMp3.Core/
COPY src/YtMp3.Api/ src/YtMp3.Api/
RUN dotnet publish src/YtMp3.Api/YtMp3.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0-noble
RUN apt-get update \
 && apt-get install -y --no-install-recommends ffmpeg \
 && rm -rf /var/lib/apt/lists/* \
 && mkdir -p /data && chown app:app /data
WORKDIR /app
COPY --from=build /app .
ENV YtMp3__DataDirectory=/data
USER app
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s CMD ["sh", "-c", "exec 3<>/dev/tcp/127.0.0.1/${PORT:-8080}"]
# Hosting services (Render, Railway, Koyeb...) tell the app which port to use via $PORT.
ENTRYPOINT ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet YtMp3.Api.dll"]
