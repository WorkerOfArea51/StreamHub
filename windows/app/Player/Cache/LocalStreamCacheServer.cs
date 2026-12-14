using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Player.Cache;

/// <summary>
/// In-process HTTP Range loopback proxy persisting aligned 512 KB stream blocks in
/// %LocalAppData%\StreamHub\VideoCache\. Supports client-disconnect cancellation,
/// strict Range/416/206 validation, reader-safe eviction, and zero-lag MKV seeking.
/// </summary>
public sealed class LocalStreamCacheServer : IDisposable
{
    private const int ChunkSize = 512 * 1024;
    private const int UpstreamReadTimeoutSec = 20;

    private readonly HighThroughputHttpClient _http;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<string, StreamMeta> _metaCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _safeHostCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim[] _metaStripes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly SemaphoreSlim[] _chunkStripes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly ConcurrentDictionary<string, int> _activeEntryRefs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _pruneGate = new(1, 1);
    private readonly SemaphoreSlim _diskWriteGate = new(4, 4);
    private readonly SemaphoreSlim _concurrencyGate = new(24, 24);
    private readonly string _loopbackToken;
    private readonly TcpListener _listener;
    private Task? _acceptLoopTask;
    private volatile bool _pendingClearRequested;
    private volatile bool _disposed;
    private int _pruneCounter;
    private long _lastPruneTicks;

    private SemaphoreSlim GetMetaStripe(string key) =>
        _metaStripes[(key.GetHashCode(StringComparison.OrdinalIgnoreCase) & 0x7FFFFFFF) % _metaStripes.Length];

    private SemaphoreSlim GetChunkStripe(string key) =>
        _chunkStripes[(key.GetHashCode(StringComparison.OrdinalIgnoreCase) & 0x7FFFFFFF) % _chunkStripes.Length];

    private sealed record StreamMeta(long TotalLength, string ContentType);

    private sealed class UpstreamHttpException : Exception
    {
        public HttpStatusCode StatusCode { get; }
        public UpstreamHttpException(HttpStatusCode statusCode, string message) : base(message) => StatusCode = statusCode;
    }

    public int Port { get; }
    public Func<int>? MaxCacheGbProvider { get; set; }
    public Func<int>? CacheTtlHoursProvider { get; set; }
    public bool HasActiveStreams => !_activeEntryRefs.IsEmpty;

    public bool IsEntryActive(string entryDir) => _activeEntryRefs.ContainsKey(entryDir);

    public static string ComputeHashForUrl(string url) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();

    public static string CacheRootDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "VideoCache");

    public LocalStreamCacheServer(HighThroughputHttpClient http)
    {
        _http = http;
        _loopbackToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        Directory.CreateDirectory(CacheRootDir);
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(64);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoopTask = AcceptLoopAsync(_cts.Token);
        EnforcePoliciesNow();
    }

    public string WrapUrl(string sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(sourceUrl) ||
            (!sourceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
             !sourceUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return sourceUrl;

        if (sourceUrl.StartsWith($"http://127.0.0.1:{Port}/", StringComparison.OrdinalIgnoreCase))
            return sourceUrl;

        return $"http://127.0.0.1:{Port}/stream?src={Uri.EscapeDataString(sourceUrl)}&sh_tok={_loopbackToken}";
    }

    public void InvalidateMemoryCache() => _metaCache.Clear();

    public void MarkPendingClear()
    {
        _pendingClearRequested = true;
        _metaCache.Clear();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch
                {
                    _concurrencyGate.Release();
                    throw;
                }
                _ = HandleClientWrapperAsync(client, ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task HandleClientWrapperAsync(TcpClient client, CancellationToken appCt)
    {
        try
        {
            await HandleClientAsync(client, appCt).ConfigureAwait(false);
        }
        finally
        {
            try { _concurrencyGate.Release(); } catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken appCt)
    {
        using (client)
        {
            client.NoDelay = true;
            using var net = client.GetStream();
            using var reader = new StreamReader(net, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

            while (!appCt.IsCancellationRequested)
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(appCt);
                using var monitorCts = CancellationTokenSource.CreateLinkedTokenSource(reqCts.Token);
                var monitorTask = MonitorClientDisconnectAsync(client.Client, reqCts, monitorCts.Token);
                string? trackedEntryDir = null;
                bool headersSent = false;
                bool keepAlive = false;

                try
                {
                    reqCts.CancelAfter(TimeSpan.FromSeconds(15));
                    var reqLine = await reader.ReadLineAsync(reqCts.Token).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reqLine)) return;

                    var parts = reqLine.Split(' ');
                    if (parts.Length < 2) return;
                    var method = parts[0].ToUpperInvariant();
                    var target = parts[1];
                    var httpVer = parts.Length >= 3 ? parts[2] : "HTTP/1.1";

                    string? rangeHeader = null;
                    string? hostHeader = null;
                    string? connHeader = null;
                    int hdrLines = 0;
                    while (true)
                    {
                        var hdr = await reader.ReadLineAsync(reqCts.Token).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(hdr)) break;
                        if (++hdrLines > 64) { await WriteStatusAsync(net, "431 Request Header Fields Too Large", "text/plain", reqCts.Token).ConfigureAwait(false); return; }
                        if (hdr.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                            rangeHeader = hdr[6..].Trim();
                        else if (hdr.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                            hostHeader = hdr[5..].Trim();
                        else if (hdr.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                            connHeader = hdr[11..].Trim();
                    }
                    reqCts.CancelAfter(Timeout.InfiniteTimeSpan);
                    keepAlive = httpVer.Equals("HTTP/1.1", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(connHeader, "close", StringComparison.OrdinalIgnoreCase);

                    if (string.IsNullOrWhiteSpace(hostHeader) ||
                        (!string.Equals(hostHeader, $"127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(hostHeader, $"localhost:{Port}", StringComparison.OrdinalIgnoreCase)))
                    {
                        await WriteStatusAsync(net, "403 Forbidden", "text/plain", reqCts.Token).ConfigureAwait(false);
                        return;
                    }

                    var tokenParam = ExtractQueryParam(target, "sh_tok");
                    if (string.IsNullOrWhiteSpace(tokenParam) || !FixedTimeEqualsUtf8(tokenParam, _loopbackToken))
                    {
                        await WriteStatusAsync(net, "403 Forbidden", "text/plain", reqCts.Token).ConfigureAwait(false);
                        return;
                    }

                    var srcUrl = ExtractQueryParam(target, "src");
                    if (string.IsNullOrWhiteSpace(srcUrl) || !await IsSafeExternalStreamUrlAsync(srcUrl, reqCts.Token).ConfigureAwait(false))
                    {
                        await WriteStatusAsync(net, "400 Bad Request", "text/plain", reqCts.Token).ConfigureAwait(false);
                        return;
                    }

                    trackedEntryDir = GetEntryDir(srcUrl);
                    _activeEntryRefs.AddOrUpdate(trackedEntryDir, 1, (_, c) => c + 1);

                    var meta = await TryGetCachedMetaAsync(srcUrl, reqCts.Token).ConfigureAwait(false);
                    if (meta is null && method == "GET" && TryParseColdZeroStart(rangeHeader, out long? coldEndOpt, out bool coldIsRange))
                    {
                        await ColdOpenFromZeroAsync(
                            srcUrl,
                            trackedEntryDir,
                            coldEndOpt,
                            coldIsRange,
                            keepAlive,
                            net,
                            () => headersSent = true,
                            reqCts.Token).ConfigureAwait(false);
                        if (!keepAlive) return;
                        continue;
                    }

                    meta ??= await ResolveMetaAsync(srcUrl, reqCts.Token).ConfigureAwait(false);
                    if (meta is null || meta.TotalLength <= 0)
                    {
                        await WriteStatusAsync(net, "502 Bad Gateway", "text/plain", reqCts.Token).ConfigureAwait(false);
                        return;
                    }

                    long total = meta.TotalLength;
                    if (!TryParseByteRange(rangeHeader, total, out long start, out long end, out bool isRange))
                    {
                        await WriteRangeNotSatisfiableAsync(net, total, reqCts.Token).ConfigureAwait(false);
                        return;
                    }

                    await WriteResponseHeadersAsync(net, isRange, meta.ContentType, start, end, total, keepAlive, reqCts.Token).ConfigureAwait(false);
                    headersSent = true;

                    if (method != "HEAD")
                        await StreamCachedRangeAsync(srcUrl, total, start, end, net, reqCts.Token).ConfigureAwait(false);

                    if (!keepAlive) return;
                }
                catch (UpstreamHttpException uex)
                {
                    if (!headersSent)
                    {
                        try
                        {
                            await WriteStatusAsync(net, $"{(int)uex.StatusCode} {uex.StatusCode}", "text/plain", CancellationToken.None).ConfigureAwait(false);
                        }
                        catch { }
                    }
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch (EndOfStreamException ex)
                {
                    if (headersSent) SecureLogger.Warn("StreamCache", ex.Message);
                    return;
                }
                catch (IOException) { return; }
                catch (SocketException) { return; }
                catch (Exception ex)
                {
                    SecureLogger.Warn("StreamCache", $"Client error: {ex.Message}");
                    return;
                }
                finally
                {
                    monitorCts.Cancel();
                    try { await monitorTask.ConfigureAwait(false); } catch { }

                    if (trackedEntryDir is not null)
                    {
                        _activeEntryRefs.AddOrUpdate(trackedEntryDir, 0, (_, c) => Math.Max(0, c - 1));
                        if (_activeEntryRefs.TryGetValue(trackedEntryDir, out var count) && count <= 0)
                            _activeEntryRefs.TryRemove(new KeyValuePair<string, int>(trackedEntryDir, 0));

                        if (_pendingClearRequested && !HasActiveStreams)
                            FlushPendingClear();
                    }
                }
            }
        }
    }

    private static async Task MonitorClientDisconnectAsync(Socket socket, CancellationTokenSource reqCts, CancellationToken monitorCt)
    {
        try
        {
            while (!monitorCt.IsCancellationRequested)
            {
                await Task.Delay(50, monitorCt).ConfigureAwait(false);
                if (socket.Poll(0, SelectMode.SelectError) ||
                    (socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0 && socket.Connected))
                {
                    reqCts.Cancel();
                    break;
                }
            }
        }
        catch { }
    }

    private static bool TryParseByteRange(string? rangeHeader, long total, out long start, out long end, out bool isRange)
    {
        start = 0;
        end = total - 1;
        isRange = false;

        if (string.IsNullOrWhiteSpace(rangeHeader)) return true;
        if (!rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

        isRange = true;
        var spec = rangeHeader[6..].Split(',')[0].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return false;

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();

        if (string.IsNullOrEmpty(left))
        {
            if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out var suffix) || suffix <= 0)
                return false;
            start = Math.Max(0, total - suffix);
            end = total - 1;
            return true;
        }

        if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStart) || parsedStart < 0 || parsedStart >= total)
            return false;

        start = parsedStart;
        if (string.IsNullOrEmpty(right))
        {
            end = total - 1;
            return true;
        }

        if (!long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedEnd) || parsedEnd < start)
            return false;

        end = Math.Min(total - 1, parsedEnd);
        return true;
    }

    private static async Task WriteStatusAsync(NetworkStream net, string status, string ct, CancellationToken token)
    {
        var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {ct}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await net.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private static async Task WriteRangeNotSatisfiableAsync(NetworkStream net, long total, CancellationToken token)
    {
        var bytes = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{total}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await net.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private static async Task WriteResponseHeadersAsync(
        NetworkStream net,
        bool isRange,
        string contentType,
        long start,
        long end,
        long total,
        bool keepAlive,
        CancellationToken ct)
    {
        long contentLen = (end - start) + 1;
        var hdrSb = new StringBuilder();
        hdrSb.Append(isRange ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
        hdrSb.Append("Accept-Ranges: bytes\r\n");
        hdrSb.Append($"Content-Type: {contentType}\r\n");
        if (isRange) hdrSb.Append($"Content-Range: bytes {start}-{end}/{total}\r\n");
        hdrSb.Append($"Content-Length: {contentLen}\r\n");
        hdrSb.Append(keepAlive ? "Connection: keep-alive\r\n\r\n" : "Connection: close\r\n\r\n");
        await net.WriteAsync(Encoding.ASCII.GetBytes(hdrSb.ToString()), ct).ConfigureAwait(false);
    }

    private static bool TryParseColdZeroStart(string? rangeHeader, out long? endOpt, out bool isExplicitRange)
    {
        endOpt = null;
        isExplicitRange = false;
        if (string.IsNullOrWhiteSpace(rangeHeader)) return true;
        if (!rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

        isExplicitRange = true;
        var spec = rangeHeader[6..].Split(',')[0].Trim();
        var dash = spec.IndexOf('-');
        if (dash < 0) return false;

        var left = spec[..dash].Trim();
        var right = spec[(dash + 1)..].Trim();
        if (!long.TryParse(left, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedStart) || parsedStart != 0)
            return false;

        if (string.IsNullOrEmpty(right))
        {
            endOpt = null;
            return true;
        }
        if (long.TryParse(right, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedEnd) && parsedEnd >= 0)
        {
            endOpt = parsedEnd;
            return true;
        }
        return false;
    }

    private async Task<StreamMeta?> TryGetCachedMetaAsync(string url, CancellationToken ct)
    {
        if (_metaCache.TryGetValue(url, out var cached)) return cached;
        var metaFile = Path.Combine(GetEntryDir(url), "meta.txt");
        if (!File.Exists(metaFile)) return null;
        try
        {
            var lines = await File.ReadAllLinesAsync(metaFile, ct).ConfigureAwait(false);
            if (lines.Length >= 2 && long.TryParse(lines[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) && len > 0)
            {
                var loaded = new StreamMeta(len, lines[1]);
                if (_metaCache.Count > 512) _metaCache.Clear();
                _metaCache[url] = loaded;
                return loaded;
            }
        }
        catch { }
        return null;
    }

    private async Task SaveResolvedMetaAsync(string url, string entryDir, StreamMeta meta, CancellationToken ct)
    {
        Directory.CreateDirectory(entryDir);
        var metaFile = Path.Combine(entryDir, "meta.txt");
        var tmpMeta = $"{metaFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllLinesAsync(tmpMeta, [meta.TotalLength.ToString(CultureInfo.InvariantCulture), meta.ContentType], ct).ConfigureAwait(false);
            File.Move(tmpMeta, metaFile, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpMeta)) File.Delete(tmpMeta); } catch { }
        }
        if (_metaCache.Count > 512) _metaCache.Clear();
        _metaCache[url] = meta;
    }

    private async Task ColdOpenFromZeroAsync(
        string url,
        string entryDir,
        long? reqEndOpt,
        bool isExplicitRange,
        bool keepAlive,
        NetworkStream outStream,
        Action markHeadersSent,
        CancellationToken ct)
    {
        using var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hdrCts.CancelAfter(TimeSpan.FromSeconds(UpstreamReadTimeoutSec));

        var upRange = reqEndOpt.HasValue
            ? new RangeHeaderValue(0, reqEndOpt.Value)
            : new RangeHeaderValue(0, null);
        var gate = GetMetaStripe(url);
        HttpResponseMessage? resp = null;
        string mime;
        long totalLen;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            resp = await SendUpstreamWithSafeRedirectsAsync(url, upRange, hdrCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new UpstreamHttpException(resp.StatusCode, $"Upstream cold-open status {(int)resp.StatusCode}");

            long? fullTotal = resp.Content.Headers.ContentRange?.Length
                ?? (resp.StatusCode == HttpStatusCode.OK ? resp.Content.Headers.ContentLength : null);
            if (fullTotal is not > 0)
                throw new UpstreamHttpException(HttpStatusCode.BadGateway, "Upstream omitted Content-Length/Content-Range");
            totalLen = fullTotal.Value;

            mime = resp.Content.Headers.ContentType?.MediaType ?? "video/x-matroska";
            if (IsInvalidMediaContentType(mime))
                throw new UpstreamHttpException(HttpStatusCode.BadGateway, $"Upstream returned non-media content-type ({mime})");

            var meta = new StreamMeta(totalLen, mime);
            await SaveResolvedMetaAsync(url, entryDir, meta, ct).ConfigureAwait(false);
        }
        catch
        {
            resp?.Dispose();
            throw;
        }
        finally
        {
            gate.Release();
        }

        using (resp)
        {
            long end = reqEndOpt.HasValue ? Math.Min(totalLen - 1, reqEndOpt.Value) : totalLen - 1;
            await WriteResponseHeadersAsync(outStream, isExplicitRange, mime, 0, end, totalLen, keepAlive, ct).ConfigureAwait(false);
            markHeadersSent();

            Directory.CreateDirectory(entryDir);
            await PumpAndTeeResponseAsync(resp, totalLen, 0, end, end, 0, outStream, entryDir, ct).ConfigureAwait(false);
        }
    }

    private async Task<StreamMeta?> ResolveMetaAsync(string url, CancellationToken ct)
    {
        var cached = await TryGetCachedMetaAsync(url, ct).ConfigureAwait(false);
        if (cached is not null) return cached;

        var entryDir = GetEntryDir(url);
        var gate = GetMetaStripe(url);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            cached = await TryGetCachedMetaAsync(url, ct).ConfigureAwait(false);
            if (cached is not null) return cached;

            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeCts.CancelAfter(TimeSpan.FromSeconds(UpstreamReadTimeoutSec));

            using var resp = await SendUpstreamWithSafeRedirectsAsync(url, new RangeHeaderValue(0, 0), probeCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new UpstreamHttpException(resp.StatusCode, $"Upstream status {(int)resp.StatusCode}");

            long totalLen = resp.Content.Headers.ContentRange?.Length
                ?? (resp.StatusCode == HttpStatusCode.OK ? resp.Content.Headers.ContentLength : null)
                ?? 0L;
            var mime = resp.Content.Headers.ContentType?.MediaType ?? "video/x-matroska";
            if (IsInvalidMediaContentType(mime))
                throw new UpstreamHttpException(HttpStatusCode.BadGateway, $"Upstream returned non-media content-type ({mime})");
            if (totalLen <= 0) return null;

            var resolved = new StreamMeta(totalLen, mime);
            await SaveResolvedMetaAsync(url, entryDir, resolved, ct).ConfigureAwait(false);
            return resolved;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task StreamCachedRangeAsync(string url, long totalLen, long reqStart, long reqEnd, NetworkStream outStream, CancellationToken ct)
    {
        var entryDir = GetEntryDir(url);
        Directory.CreateDirectory(entryDir);

        HashSet<long>? cachedChunkIndices = null;
        long cursor = reqStart;
        while (cursor <= reqEnd && !ct.IsCancellationRequested)
        {
            long chunkIdx = cursor / ChunkSize;
            long chunkStart = chunkIdx * ChunkSize;
            long chunkEnd = Math.Min(totalLen - 1, chunkStart + ChunkSize - 1);
            int expectedChunkLen = (int)(chunkEnd - chunkStart + 1);
            string blkPath = Path.Combine(entryDir, $"{chunkIdx:D8}.blk");

            if (File.Exists(blkPath) && new FileInfo(blkPath).Length == expectedChunkLen)
            {
                int inChunkOffset = (int)(cursor - chunkStart);
                int toCopy = (int)Math.Min(reqEnd - cursor + 1, expectedChunkLen - inChunkOffset);
                await CopyFileSliceAsync(blkPath, inChunkOffset, toCopy, outStream, ct).ConfigureAwait(false);
                cursor += toCopy;
                continue;
            }

            long maxTargetChunk = reqEnd / ChunkSize;
            long missEndChunk = chunkIdx;
            if (maxTargetChunk > chunkIdx)
            {
                cachedChunkIndices ??= BuildCachedChunkSet(entryDir);
                if (cachedChunkIndices.Count == 0)
                {
                    missEndChunk = maxTargetChunk;
                }
                else
                {
                    while (missEndChunk < maxTargetChunk)
                    {
                        long nextIdx = missEndChunk + 1;
                        if (cachedChunkIndices.Contains(nextIdx))
                        {
                            long nStart = nextIdx * ChunkSize;
                            long nEnd = Math.Min(totalLen - 1, nStart + ChunkSize - 1);
                            int nExpected = (int)(nEnd - nStart + 1);
                            var nPath = Path.Combine(entryDir, $"{nextIdx:D8}.blk");
                            if (File.Exists(nPath) && new FileInfo(nPath).Length == nExpected) break;
                        }
                        missEndChunk = nextIdx;
                    }
                }
            }

            long fetchStart = chunkIdx * ChunkSize;
            long fetchEnd = Math.Min(totalLen - 1, (missEndChunk * ChunkSize) + ChunkSize - 1);

            await FetchAndTeeAlignedChunksAsync(url, totalLen, fetchStart, fetchEnd, reqEnd, cursor, outStream, entryDir, ct)
                .ConfigureAwait(false);
            cursor = Math.Min(reqEnd + 1, fetchEnd + 1);
        }
    }

    private static HashSet<long> BuildCachedChunkSet(string entryDir)
    {
        var set = new HashSet<long>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(entryDir, "*.blk"))
            {
                var stem = Path.GetFileNameWithoutExtension(file);
                if (long.TryParse(stem, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                    set.Add(idx);
            }
        }
        catch { }
        return set;
    }

    private async Task FetchAndTeeAlignedChunksAsync(
        string url,
        long totalLen,
        long fetchStart,
        long fetchEnd,
        long reqEnd,
        long emitFrom,
        NetworkStream outStream,
        string entryDir,
        CancellationToken ct)
    {
        using var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        hdrCts.CancelAfter(TimeSpan.FromSeconds(UpstreamReadTimeoutSec));

        using var resp = await SendUpstreamWithSafeRedirectsAsync(url, new RangeHeaderValue(fetchStart, fetchEnd), hdrCts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new UpstreamHttpException(resp.StatusCode, $"Upstream chunk status {(int)resp.StatusCode}");

        if (fetchStart > 0 && resp.StatusCode != HttpStatusCode.PartialContent)
            throw new UpstreamHttpException(HttpStatusCode.BadGateway, "Upstream ignored HTTP Range header (returned 200 instead of 206)");

        await PumpAndTeeResponseAsync(resp, totalLen, fetchStart, fetchEnd, reqEnd, emitFrom, outStream, entryDir, ct).ConfigureAwait(false);
    }

    private async Task PumpAndTeeResponseAsync(
        HttpResponseMessage resp,
        long totalLen,
        long fetchStart,
        long fetchEnd,
        long reqEnd,
        long emitFrom,
        NetworkStream outStream,
        string entryDir,
        CancellationToken ct)
    {
        await using var netIn = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buf = new byte[65536];
        long pos = fetchStart;
        MemoryStream? currentBlkMem = null;
        long currentChunkIdx = -1;
        var pendingDiskWrites = new List<Task>(4);

        try
        {
            while (pos <= fetchEnd)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(UpstreamReadTimeoutSec));
                int read = await netIn.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, fetchEnd - pos + 1)), readCts.Token).ConfigureAwait(false);
                if (read <= 0) break;

                int bufOff = 0;
                while (bufOff < read)
                {
                    long idx = pos / ChunkSize;
                    long cStart = idx * ChunkSize;
                    long cEnd = Math.Min(totalLen - 1, cStart + ChunkSize - 1);
                    int cExpected = (int)(cEnd - cStart + 1);

                    if (idx != currentChunkIdx)
                    {
                        currentBlkMem?.Dispose();
                        currentBlkMem = new MemoryStream(cExpected);
                        currentChunkIdx = idx;
                    }

                    int take = (int)Math.Min(read - bufOff, cEnd - pos + 1);
                    currentBlkMem!.Write(buf, bufOff, take);

                    long sliceEnd = pos + take - 1;
                    long overlapStart = Math.Max(pos, emitFrom);
                    long overlapEnd = Math.Min(sliceEnd, reqEnd);
                    if (overlapEnd >= overlapStart)
                    {
                        int outOff = bufOff + (int)(overlapStart - pos);
                        int outLen = (int)(overlapEnd - overlapStart + 1);
                        await outStream.WriteAsync(buf.AsMemory(outOff, outLen), ct).ConfigureAwait(false);
                    }

                    pos += take;
                    bufOff += take;

                    if (currentBlkMem.Length == cExpected)
                    {
                        var blockBytes = currentBlkMem.ToArray();
                        currentBlkMem.Dispose();
                        currentBlkMem = null;
                        currentChunkIdx = -1;

                        pendingDiskWrites.RemoveAll(t => t.IsCompleted);
                        if (pendingDiskWrites.Count >= 4)
                            await Task.WhenAny(pendingDiskWrites).ConfigureAwait(false);
                        pendingDiskWrites.Add(QueuePersistBlockAsync(entryDir, idx, cExpected, blockBytes));
                    }
                }
            }

            if (pos <= fetchEnd)
                throw new EndOfStreamException($"Upstream ended prematurely at {pos}/{fetchEnd}");

            await outStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            currentBlkMem?.Dispose();
            if (pendingDiskWrites.Count > 0)
            {
                try { await Task.WhenAll(pendingDiskWrites).ConfigureAwait(false); } catch { }
            }
        }
    }

    private Task QueuePersistBlockAsync(string entryDir, long chunkIdx, int expectedLen, byte[] blockBytes) =>
        Task.Run(() => PersistBlockAtomicallyAsync(entryDir, chunkIdx, expectedLen, blockBytes));

    private async Task PersistBlockAtomicallyAsync(string entryDir, long chunkIdx, int expectedLen, byte[] blockBytes)
    {
        await _diskWriteGate.WaitAsync().ConfigureAwait(false);
        string blkPath = Path.Combine(entryDir, $"{chunkIdx:D8}.blk");
        var chunkLock = GetChunkStripe(blkPath);
        await chunkLock.WaitAsync().ConfigureAwait(false);
        var tmp = $"{blkPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (File.Exists(blkPath) && new FileInfo(blkPath).Length == expectedLen) return;

            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await fs.WriteAsync(blockBytes.AsMemory(0, blockBytes.Length)).ConfigureAwait(false);
            }
            File.Move(tmp, blkPath, overwrite: true);

            if (Interlocked.Increment(ref _pruneCounter) % 40 == 0 &&
                Environment.TickCount64 - Interlocked.Read(ref _lastPruneTicks) >= 300_000)
            {
                Interlocked.Exchange(ref _lastPruneTicks, Environment.TickCount64);
                EnforcePoliciesNow();
            }
        }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        finally
        {
            chunkLock.Release();
            _diskWriteGate.Release();
        }
    }

    private static bool IsInvalidMediaContentType(string? mime)
    {
        if (string.IsNullOrWhiteSpace(mime)) return false;
        return mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
               mime.Contains("html", StringComparison.OrdinalIgnoreCase) ||
               mime.Contains("json", StringComparison.OrdinalIgnoreCase) ||
               mime.Contains("xml", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task CopyFileSliceAsync(string filePath, int offset, int count, NetworkStream outStream, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, useAsync: true);
        fs.Seek(offset, SeekOrigin.Begin);
        var buf = new byte[Math.Min(65536, count)];
        int remaining = count;
        while (remaining > 0)
        {
            int n = await fs.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, remaining)), ct).ConfigureAwait(false);
            if (n <= 0)
                throw new EndOfStreamException($"Cached block ended early ({count - remaining}/{count}): {filePath}");
            await outStream.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            remaining -= n;
        }
        await outStream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void EnforcePoliciesNow()
    {
        int gb = MaxCacheGbProvider?.Invoke() ?? 10;
        long maxBytes = gb < 0 ? long.MaxValue : Math.Max(1, gb) * 1_073_741_824L;
        int ttlHours = Math.Max(1, CacheTtlHoursProvider?.Invoke() ?? 72);
        var cutoff = DateTime.UtcNow.AddHours(-ttlHours);

        _ = Task.Run(async () =>
        {
            if (!await _pruneGate.WaitAsync(0).ConfigureAwait(false)) return;
            try
            {
                if (!Directory.Exists(CacheRootDir)) return;
                var files = new DirectoryInfo(CacheRootDir)
                    .GetFiles("*.blk", SearchOption.AllDirectories)
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();

                long total = files.Sum(f => f.Length);
                foreach (var f in files)
                {
                    if (f.DirectoryName is { } dir && _activeEntryRefs.ContainsKey(dir)) continue;
                    if (f.LastWriteTimeUtc < cutoff || total > maxBytes)
                    {
                        var len = f.Length;
                        try { f.Delete(); total -= len; } catch { }
                    }
                }

                // Clean empty directories and orphan meta.txt
                foreach (var dir in Directory.GetDirectories(CacheRootDir))
                {
                    if (_activeEntryRefs.ContainsKey(dir)) continue;
                    try
                    {
                        if (!Directory.EnumerateFiles(dir, "*.blk").Any())
                        {
                            Directory.Delete(dir, true);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            finally
            {
                _pruneGate.Release();
            }
        });
    }

    private void FlushPendingClear()
    {
        _pendingClearRequested = false;
        _ = Task.Run(() =>
        {
            try
            {
                if (HasActiveStreams || !Directory.Exists(CacheRootDir)) return;
                foreach (var dir in Directory.GetDirectories(CacheRootDir))
                {
                    if (!_activeEntryRefs.ContainsKey(dir))
                        try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch { }
        });
    }

    private static string GetEntryDir(string url) =>
        Path.Combine(CacheRootDir, ComputeHashForUrl(url));

    private async Task<HttpResponseMessage> SendUpstreamWithSafeRedirectsAsync(
        string initialUrl,
        RangeHeaderValue range,
        CancellationToken ct)
    {
        var currentUrl = initialUrl;
        for (int hop = 0; hop < 4; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, currentUrl);
            req.Headers.Range = range;
            var resp = await _http.UpstreamProxyClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } loc)
            {
                var nextUri = loc.IsAbsoluteUri ? loc : new Uri(new Uri(currentUrl), loc);
                resp.Dispose();
                if (!await IsSafeExternalStreamUrlAsync(nextUri.ToString(), ct).ConfigureAwait(false))
                    throw new UpstreamHttpException(HttpStatusCode.BadGateway, "Blocked unsafe upstream redirect target");
                currentUrl = nextUri.ToString();
                continue;
            }
            return resp;
        }
        throw new UpstreamHttpException(HttpStatusCode.BadGateway, "Too many upstream redirects");
    }

    private async Task<bool> IsSafeExternalStreamUrlAsync(string rawUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            // Reject cleartext HTTP on backend hosts; allow non-backend public hosts only if not private/loopback
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                Core.Config.BackendConfig.IsBackendHost(uri.Host))
                return false;
        }
        var host = uri.DnsSafeHost;
        if (string.IsNullOrWhiteSpace(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return false;

        if (_safeHostCache.TryGetValue(host, out var expiry) && DateTimeOffset.UtcNow < expiry)
            return true;

        if (IPAddress.TryParse(host, out var directIp))
        {
            if (IsRestrictedIpAddress(directIp)) return false;
            CacheSafeHost(host);
            return true;
        }

        try
        {
            var resolved = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            if (resolved.Length == 0 || !resolved.All(ip => !IsRestrictedIpAddress(ip))) return false;
            CacheSafeHost(host);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void CacheSafeHost(string host)
    {
        if (_safeHostCache.Count > 256) _safeHostCache.Clear();
        _safeHostCache[host] = DateTimeOffset.UtcNow.AddMinutes(5);
    }

    private static bool IsRestrictedIpAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
            return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 10) return true;                                  // 10.0.0.0/8
            if (b[0] == 127) return true;                                 // 127.0.0.0/8
            if (b[0] == 169 && b[1] == 254) return true;                  // 169.254.0.0/16 (link-local / cloud metadata)
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;     // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return true;                  // 192.168.0.0/16
            if (b[0] == 0) return true;                                   // 0.0.0.0/8
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;                       // fc00::/7 Unique Local Address
        }
        return false;
    }

    private static bool FixedTimeEqualsUtf8(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string? ExtractQueryParam(string target, string paramName)
    {
        int qIdx = target.IndexOf('?');
        if (qIdx < 0) return null;
        var prefix = paramName + "=";
        var query = target[(qIdx + 1)..];
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                try { return Uri.UnescapeDataString(pair[prefix.Length..]); }
                catch { return null; }
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        var acceptTask = _acceptLoopTask;
        _ = Task.Run(async () =>
        {
            if (acceptTask is not null)
            {
                try { await Task.WhenAny(acceptTask, Task.Delay(1500)).ConfigureAwait(false); } catch { }
            }
            try { _cts.Dispose(); } catch { }
        });
    }
}
