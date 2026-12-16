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
# yt-dlp (downloads from YouTube) + Deno (the JavaScript runtime yt-dlp needs for YouTube),
# both straight from their GitHub releases (x86-64). Rebuild the image to pick up a new
# yt-dlp release when YouTube changes something.
# yt-dlp_linux.zip is the unpacked build: the single-file "yt-dlp_linux" unpacks ~70 MB into
# /tmp on every run and leaves it behind when killed, which filled Render's 2 GB /tmp.
ADD https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_linux.zip /tmp/yt-dlp.zip
ADD https://github.com/denoland/deno/releases/latest/download/deno-x86_64-unknown-linux-gnu.zip /tmp/deno.zip
RUN apt-get update \
 && apt-get install -y --no-install-recommends ffmpeg unzip \
 && unzip -q /tmp/yt-dlp.zip -d /opt/yt-dlp \
 && unzip -q /tmp/deno.zip -d /usr/local/bin \
 && apt-get purge -y unzip && apt-get autoremove -y \
 && rm -rf /var/lib/apt/lists/* /tmp/yt-dlp.zip /tmp/deno.zip \
 && chmod -R a+rX /opt/yt-dlp \
 && chmod 755 /opt/yt-dlp/yt-dlp_linux /usr/local/bin/deno \
 && ln -s /opt/yt-dlp/yt-dlp_linux /usr/local/bin/yt-dlp \
 && mkdir -p /data && chown app:app /data
WORKDIR /app
COPY --from=build /app .
# Keep caches on /data and bounded: small hosts (Render free) only have 2 GB of disk.
ENV YtMp3__DataDirectory=/data \
    YtMp3__Extractor=YtDlp \
    YtMp3__MaxCacheSizeMB=800 \
    DENO_DIR=/data/deno-cache
USER app
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/${PORT:-8080}"]
# Hosting services (Render, Railway, Koyeb...) tell the app which port to use via $PORT.
ENTRYPOINT ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet YtMp3.Api.dll"]
