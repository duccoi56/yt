using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using YtMp3.Api.Infrastructure;
using YtMp3.Core;

namespace YtMp3.Api.Jobs;

public sealed record CachedAudio(
    string Key,
    string FilePath,
    string FileName,
    VideoMetadata Video,
    AudioFormat Format,
    long SizeBytes,
    bool StreamCopied)
{
    private long _lastAccessTicks;

    public DateTimeOffset LastAccess
    {
        get => new(Interlocked.Read(ref _lastAccessTicks), TimeSpan.Zero);
        set => Interlocked.Exchange(ref _lastAccessTicks, value.UtcTicks);
    }
}

/// <summary>
/// Converted files keyed by video + output settings, so the same video in the same format is converted once.
/// Concurrent requests for the same key share a single conversion (and its progress). That conversion
/// is cancelled only when every waiter has gone away.
/// </summary>
public sealed class ConversionCache(
    ConversionPipeline pipeline,
    DataDirectories directories,
    IOptions<YtMp3Options> options,
    TimeProvider time,
    ILogger<ConversionCache> logger)
{
    private readonly ConcurrentDictionary<string, CachedAudio> _entries = new();
    private readonly Dictionary<string, InFlight> _inFlight = new();
    private readonly object _lock = new();

    public int Count => _entries.Count;

    public long TotalBytes => _entries.Values.Sum(e => e.SizeBytes);

    public static string GetKey(string videoId, ConversionOptions options)
    {
        var raw = $"{videoId}|{options.Format}|{options.BitrateKbps}|{options.EmbedMetadata}|{options.EmbedCover}|{options.PreferStreamCopy}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..24].ToLowerInvariant();
    }

    /// <summary>Returns a cached file if it is still on disk (and marks it as used).</summary>
    public bool TryGet(string key, out CachedAudio audio)
    {
        if (_entries.TryGetValue(key, out audio!) && File.Exists(audio.FilePath))
        {
            audio.LastAccess = time.GetUtcNow();
            return true;
        }

        if (audio is not null)
            _entries.TryRemove(key, out _);
        audio = null!;
        return false;
    }

    public void Touch(string key)
    {
        if (_entries.TryGetValue(key, out var audio))
            audio.LastAccess = time.GetUtcNow();
    }

    public async Task<(CachedAudio Audio, bool CacheHit)> GetOrConvertAsync(
        string videoId,
        ConversionOptions options,
        IProgress<ConversionProgress>? progress,
        CancellationToken cancellationToken)
    {
        var key = GetKey(videoId, options);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryGet(key, out var cached))
                return (cached, true);

            InFlight flight;
            lock (_lock)
            {
                if (TryGet(key, out cached))
                    return (cached, true);

                if (!_inFlight.TryGetValue(key, out flight!) || flight.Cancellation.IsCancellationRequested)
                {
                    flight = new InFlight();
                    _inFlight[key] = flight;
                    var started = flight;
                    flight.Task = Task.Run(() => ConvertAsync(key, videoId, options, started));
                }

                flight.Waiters++;
            }

            using var subscription = flight.Subscribe(progress);
            try
            {
                return (await flight.Task.WaitAsync(cancellationToken), false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The shared conversion was cancelled by its other waiters just as we joined: start over.
            }
            finally
            {
                lock (_lock)
                {
                    flight.Waiters--;
                    if (flight.Waiters == 0 && !flight.Task.IsCompleted)
                        flight.Cancellation.Cancel();
                }
            }
        }
    }

    /// <summary>Deletes files that nobody has used since <paramref name="cutoff"/>.</summary>
    public int EvictOlderThan(DateTimeOffset cutoff)
    {
        var removed = 0;
        foreach (var (key, entry) in _entries)
        {
            if (entry.LastAccess >= cutoff || !_entries.TryRemove(key, out _))
                continue;

            TryDeleteDirectory(Path.GetDirectoryName(entry.FilePath)!);
            removed++;
        }

        return removed;
    }

    /// <summary>
    /// Deletes least recently used files until the cache fits in <see cref="YtMp3Options.MaxCacheSizeMB"/>.
    /// <paramref name="keepKey"/> (the file just produced) is never evicted.
    /// </summary>
    public int EnforceSizeLimit(string? keepKey = null)
    {
        var limit = (long)options.Value.MaxCacheSizeMB * 1024 * 1024;
        if (limit <= 0)
            return 0;

        var removed = 0;
        foreach (var entry in _entries.Values.OrderBy(e => e.LastAccess).ToList())
        {
            if (TotalBytes <= limit)
                break;
            if (entry.Key == keepKey || !_entries.TryRemove(entry.Key, out _))
                continue;

            TryDeleteDirectory(Path.GetDirectoryName(entry.FilePath)!);
            removed++;
        }

        if (removed > 0)
            logger.LogInformation("Cache over {Limit} MB: removed {Count} least recently used files", options.Value.MaxCacheSizeMB, removed);
        return removed;
    }

    private async Task<CachedAudio> ConvertAsync(string key, string videoId, ConversionOptions options, InFlight flight)
    {
        var directory = Path.Combine(directories.Cache, key);
        try
        {
            TryDeleteDirectory(directory);
            var result = await pipeline.ConvertAsync(videoId, directory, options, flight, flight.Cancellation.Token);

            var entry = new CachedAudio(key, result.FilePath, result.FileName, result.Video, result.Format, result.SizeBytes, result.StreamCopied)
            {
                LastAccess = time.GetUtcNow(),
            };
            _entries[key] = entry;
            EnforceSizeLimit(keepKey: key);
            logger.LogInformation("Converted {VideoId} to {Format} ({Bytes} bytes, copy={Copy})",
                videoId, options.Format, result.SizeBytes, result.StreamCopied);
            return entry;
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
        finally
        {
            lock (_lock)
            {
                if (_inFlight.TryGetValue(key, out var current) && current == flight)
                    _inFlight.Remove(key);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>One running conversion, shared by every request for the same key. Fans progress out to all waiters.</summary>
    private sealed class InFlight : IProgress<ConversionProgress>
    {
        private readonly object _gate = new();
        private readonly List<IProgress<ConversionProgress>> _subscribers = [];
        private ConversionProgress? _latest;

        public CancellationTokenSource Cancellation { get; } = new();
        public Task<CachedAudio> Task { get; set; } = null!;
        public int Waiters { get; set; }

        public IDisposable Subscribe(IProgress<ConversionProgress>? progress)
        {
            if (progress is null)
                return NoopDisposable.Instance;

            ConversionProgress? latest;
            lock (_gate)
            {
                _subscribers.Add(progress);
                latest = _latest;
            }

            if (latest is { } value)
                progress.Report(value);

            return new Unsubscriber(this, progress);
        }

        public void Report(ConversionProgress value)
        {
            IProgress<ConversionProgress>[] targets;
            lock (_gate)
            {
                _latest = value;
                targets = [.. _subscribers];
            }

            foreach (var target in targets)
                target.Report(value);
        }

        private sealed class Unsubscriber(InFlight owner, IProgress<ConversionProgress> progress) : IDisposable
        {
            public void Dispose()
            {
                lock (owner._gate)
                    owner._subscribers.Remove(progress);
            }
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public void Dispose() { }
    }
}
