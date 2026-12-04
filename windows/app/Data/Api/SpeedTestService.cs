using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Data.Api;

public sealed record SpeedTestResult(long PingMs, double SpeedMbps, string QualityRating);

/// <summary>
/// Stream CDN Speedometer matching Android SpeedTestManager:
/// measures Cloudflare edge trace ping (3 samples) + 2.5 MB download throughput benchmark.
/// </summary>
public sealed class SpeedTestService
{
    private const string PingEndpoint = "https://1.1.1.1/cdn-cgi/trace";
    private const string PrimaryTestEndpoint = "https://speed.cloudflare.com/__down?bytes=2500000";
    private const string FallbackTestEndpoint = "https://cachefly.cachefly.net/2mb.test";

    private readonly HighThroughputHttpClient _http;

    public SpeedTestService(HighThroughputHttpClient http)
    {
        _http = http;
    }

    public async Task<SpeedTestResult> RunBenchmarkAsync(CancellationToken ct = default)
    {
        long pingSum = 0;
        int pingCount = 0;
        for (int i = 0; i < 3; i++)
        {
            var ms = await MeasurePingOnceAsync(ct).ConfigureAwait(false);
            if (ms > 0)
            {
                pingSum += ms;
                pingCount++;
            }
        }
        long avgPing = pingCount > 0 ? Math.Max(1, pingSum / pingCount) : 0;

        var (bytesRead, durationMs) = await MeasureDownloadAsync(PrimaryTestEndpoint, ct).ConfigureAwait(false);
        if (bytesRead <= 0)
            (bytesRead, durationMs) = await MeasureDownloadAsync(FallbackTestEndpoint, ct).ConfigureAwait(false);

        double durationSec = Math.Max(0.1, durationMs / 1000.0);
        double megabits = (bytesRead * 8.0) / (1024.0 * 1024.0);
        double mbps = bytesRead > 0 ? Math.Round(megabits / durationSec, 1) : 0.0;

        string quality = (bytesRead <= 0 && avgPing == 0)
            ? "Offline / Unreachable"
            : mbps switch
            {
                >= 25.0 => "1080p Full HD (Blazing Fast)",
                >= 12.0 => "1080p Full HD (Smooth)",
                >= 5.0 => "720p HD (Good)",
                _ => "480p SD (Basic)"
            };

        return new SpeedTestResult(avgPing, mbps, quality);
    }

    private async Task<long> MeasurePingOnceAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, PingEndpoint);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) StreamHub/4.8");
            var sw = Stopwatch.StartNew();
            using var res = await _http.ApiClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            sw.Stop();
            return res.IsSuccessStatusCode ? sw.ElapsedMilliseconds : -1;
        }
        catch { return -1; }
    }

    private async Task<(long BytesRead, long DurationMs)> MeasureDownloadAsync(string url, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) StreamHub/4.8");
            var sw = Stopwatch.StartNew();
            using var res = await _http.ApiClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return (0, 0);

            await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[16384];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                total += read;
            sw.Stop();
            return (total, sw.ElapsedMilliseconds);
        }
        catch { return (0, 0); }
    }
}
