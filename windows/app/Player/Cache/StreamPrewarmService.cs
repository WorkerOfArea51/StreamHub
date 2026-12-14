using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Player.Cache;

/// <summary>
/// Pre-warms HTTP Range edge caches (512 KB MKV header/Tracks + 512 KB EOF Cues tail)
/// on Details entry and strictly during closing >=65% + >=30s buffer binge stretches,
/// keeping 100% network exclusivity during early/mid active playback.
/// </summary>
public sealed class StreamPrewarmService : IDisposable
{
    private readonly HighThroughputHttpClient _http;
    private readonly LocalStreamCacheServer _cache;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _warmedUrls = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _ctsLock = new();
    private CancellationTokenSource? _activeCts;
    private volatile bool _disposed;

    public Func<bool>? SmartPrewarmEnabledProvider { get; set; }
    public Func<bool>? BingePrecacheEnabledProvider { get; set; }

    public StreamPrewarmService(HighThroughputHttpClient http, LocalStreamCacheServer cache)
    {
        _http = http;
        _cache = cache;
    }

    public void PrewarmOnDetailsOpen(string? streamUrl)
    {
        if (SmartPrewarmEnabledProvider is not null && !SmartPrewarmEnabledProvider()) return;
        if (!CanPrewarm(streamUrl)) return;
        CancelAllPrewarms();
        _ = PrewarmHeadAndTailAsync(streamUrl!);
    }

    public void PrewarmNextIfEligible(double progressRatio, double forwardCacheSec, string? nextStreamUrl)
    {
        if (BingePrecacheEnabledProvider is not null && !BingePrecacheEnabledProvider()) return;
        if (progressRatio < 0.65 || forwardCacheSec < 30.0) return;
        if (!CanPrewarm(nextStreamUrl)) return;
        _ = PrewarmHeadAndTailAsync(nextStreamUrl!);
    }

    public void CancelAllPrewarms()
    {
        lock (_ctsLock)
        {
            try { _activeCts?.Cancel(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_ctsLock)
        {
            try { _activeCts?.Cancel(); } catch { }
            try { _activeCts?.Dispose(); } catch { }
            _activeCts = null;
        }
        _warmedUrls.Clear();
    }

    private bool CanPrewarm(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return false;

        if (_warmedUrls.TryGetValue(url, out var last) && (DateTimeOffset.UtcNow - last).TotalMinutes < 15)
            return false;

        return true;
    }

    private async Task PrewarmHeadAndTailAsync(string url)
    {
        if (_disposed || !await _gate.WaitAsync(250).ConfigureAwait(false)) return;
        CancellationTokenSource cts;
        lock (_ctsLock)
        {
            if (_disposed)
            {
                _gate.Release();
                return;
            }
            _activeCts?.Dispose();
            _activeCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            cts = _activeCts;
        }
        try
        {
            if (_warmedUrls.Count > 256) _warmedUrls.Clear();
            _warmedUrls[url] = DateTimeOffset.UtcNow;
            var cleanUrl = Core.Config.BackendConfig.SanitizePlayableUrl(url, appendStreamFlag: true);
            var proxied = _cache.WrapUrl(cleanUrl);
            // Warm 512 KB head (EBML/Tracks) + 512 KB EOF tail (MKV Cues) so playback starts in <1s without stalling
            await FetchRangeAsync(proxied, "bytes=0-524287", cts.Token).ConfigureAwait(false);
            await FetchRangeAsync(proxied, "bytes=-524288", cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SecureLogger.Warn("StreamPrewarm", $"Range warm skipped: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task FetchRangeAsync(string url, string rangeHeader, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Range", rangeHeader);
        using var resp = await _http.PrewarmClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return;

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buf = new byte[65536];
        while (await stream.ReadAsync(buf, ct).ConfigureAwait(false) > 0) { }
    }
}
