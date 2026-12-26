using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Config;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Http;
using Windows.Networking.Connectivity;

namespace StreamHub.Windows.Data.User;

/// <summary>
/// Native Windows resumable offline download manager with multi-drive support, LAN/Wi-Fi policy,
/// auto-resume on network recovery, and permanent (non-Recycle-Bin) TTL or manual file deletion.
/// </summary>
public sealed partial class DownloadManagerService : IDisposable
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "downloads_registry.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly HighThroughputHttpClient _http;
    private readonly StorageAndPrefsService _prefs;
    private readonly object _lock = new();
    private readonly Dictionary<string, DownloadedItem> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _activeTokens = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> _activeTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _workerGate = new(2, 2); // Up to 2 concurrent native downloads
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly object _savePayloadLock = new();
    private string? _pendingRegistryJson;
    private bool _saveScheduled;
    private long _lastUiNotifyTicks;
    private bool _disposed;

    public event Action? DownloadsUpdated;

    public DownloadManagerService(HighThroughputHttpClient http, StorageAndPrefsService prefs)
    {
        _http = http;
        _prefs = prefs;
        LoadRegistry();
        _prefs.DownloadPolicyChanged += OnPolicyChanged;

        try
        {
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("Downloads", $"NetworkStatusChanged subscription skipped: {ex.Message}");
        }
    }

    public void Initialize()
    {
        EnforceRetentionTtl();
        ReconcilePartialFiles();

        if (_prefs.AutoResumeOnNetwork)
        {
            ResumeNetworkPausedOrQueued();
        }
    }

    public IReadOnlyList<DownloadedItem> GetAll()
    {
        lock (_lock)
        {
            return _items.Values
                .OrderByDescending(i => i.CreatedAtUtcMs)
                .ThenBy(i => i.EpisodeIndex)
                .ToList();
        }
    }

    public DownloadedItem? GetItem(string mediaId, int episodeIndex)
    {
        var key = BuildKey(mediaId, episodeIndex);
        lock (_lock) return _items.TryGetValue(key, out var item) ? item : null;
    }

    public bool TryGetCompletedFilePath(string mediaId, int episodeNumber, out string filePath)
    {
        lock (_lock)
        {
            var match = _items.Values.FirstOrDefault(i =>
                i.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase) &&
                i.EpisodeNumber == episodeNumber &&
                i.Status == DownloadItemStatus.Completed &&
                !string.IsNullOrWhiteSpace(i.LocalFilePath) &&
                File.Exists(i.LocalFilePath));

            if (match is not null)
            {
                filePath = match.LocalFilePath;
                return true;
            }
        }
        filePath = string.Empty;
        return false;
    }

    public long GetTotalDownloadedBytes()
    {
        lock (_lock)
        {
            return _items.Values.Sum(i =>
            {
                if (i.Status == DownloadItemStatus.Completed && File.Exists(i.LocalFilePath))
                    return new FileInfo(i.LocalFilePath).Length;
                var part = i.LocalFilePath + ".part";
                if (File.Exists(part)) return new FileInfo(part).Length;
                return i.BytesDownloaded;
            });
        }
    }

    public bool IsDownloadNetworkAllowed(out string blockReason)
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null || profile.GetNetworkConnectivityLevel() < NetworkConnectivityLevel.InternetAccess)
            {
                blockReason = "No internet connection";
                return false;
            }

            if (_prefs.OverLanOrWifiOnly)
            {
                var cost = profile.GetConnectionCost().NetworkCostType;
                var iface = profile.NetworkAdapter?.IanaInterfaceType ?? 0;
                // 243/244 = 3GPP/3GPP2 WWAN Cellular
                if (iface == 243 || iface == 244 || cost == NetworkCostType.Fixed || cost == NetworkCostType.Variable)
                {
                    blockReason = "Metered connection — waiting for LAN/Wi-Fi";
                    return false;
                }
            }

            blockReason = string.Empty;
            return true;
        }
        catch
        {
            // Assume LAN/Desktop Ethernet if WinRT network profile query fails
            blockReason = string.Empty;
            return true;
        }
    }

    public void EnqueueEpisode(MediaItem media, int episodeIndex, Episode ep)
    {
        var rawUrl = string.IsNullOrWhiteSpace(ep.StreamUrl) ? ep.MirrorStreamUrl : ep.StreamUrl;
        var streamUrl = BackendConfig.MigrateUrl(rawUrl);
        if (string.IsNullOrWhiteSpace(streamUrl)) return;

        var key = BuildKey(media.Id, episodeIndex);
        DownloadedItem item;

        lock (_lock)
        {
            if (_items.TryGetValue(key, out var existing))
            {
                if (existing.IsCompleted || existing.Status is DownloadItemStatus.Downloading or DownloadItemStatus.Queued)
                    return;
                existing.StreamUrl = streamUrl;
                existing.Status = DownloadItemStatus.Queued;
                existing.LastError = string.Empty;
                item = existing;
            }
            else
            {
                var targetPath = BuildTargetFilePath(media.Title, episodeIndex, ep, streamUrl);
                item = new DownloadedItem
                {
                    MediaId = media.Id,
                    MediaTitle = media.Title,
                    PosterUrl = media.PosterUrl,
                    EpisodeIndex = episodeIndex,
                    EpisodeNumber = ep.EpisodeNumber,
                    EpisodeTitle = string.IsNullOrWhiteSpace(ep.Title) ? $"Episode {ep.EpisodeNumber}" : ep.Title,
                    LocalFilePath = targetPath,
                    StreamUrl = streamUrl,
                    Status = DownloadItemStatus.Queued
                };
                _items[key] = item;
            }
            SaveRegistry();
        }

        NotifyDownloadsUpdated(force: true);
        StartOrQueueItem(key, item);
    }

    public int EnqueueSeriesAll(MediaItem media, IReadOnlyList<Episode> episodes)
    {
        int queued = 0;
        for (int i = 0; i < episodes.Count; i++)
        {
            var existing = GetItem(media.Id, i);
            if (existing?.IsCompleted == true || existing?.Status is DownloadItemStatus.Downloading or DownloadItemStatus.Queued)
                continue;
            EnqueueEpisode(media, i, episodes[i]);
            queued++;
        }
        return queued;
    }

    public void PauseDownload(string mediaId, int episodeIndex)
    {
        var key = BuildKey(mediaId, episodeIndex);
        CancellationTokenSource? cts = null;
        lock (_lock)
        {
            if (_activeTokens.Remove(key, out cts)) { }
            if (_items.TryGetValue(key, out var item) &&
                (item.Status == DownloadItemStatus.Downloading || item.Status == DownloadItemStatus.Queued))
            {
                item.Status = DownloadItemStatus.Paused;
                item.SpeedBytesPerSec = 0;
                SaveRegistry();
            }
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        NotifyDownloadsUpdated(force: true);
    }

    public void ResumeDownload(string mediaId, int episodeIndex)
    {
        var key = BuildKey(mediaId, episodeIndex);
        DownloadedItem? item;
        lock (_lock)
        {
            if (!_items.TryGetValue(key, out item) || item.IsCompleted) return;
            item.Status = DownloadItemStatus.Queued;
            item.LastError = string.Empty;
            SaveRegistry();
        }
        NotifyDownloadsUpdated(force: true);
        StartOrQueueItem(key, item);
    }

    public int PauseAll()
    {
        List<CancellationTokenSource> toCancel = new();
        int count = 0;
        lock (_lock)
        {
            foreach (var kv in _items)
            {
                var st = kv.Value.Status;
                if (st is DownloadItemStatus.Downloading or DownloadItemStatus.Queued or DownloadItemStatus.PausedWaitingNetwork)
                {
                    if (_activeTokens.Remove(kv.Key, out var cts)) toCancel.Add(cts);
                    kv.Value.Status = DownloadItemStatus.Paused;
                    kv.Value.SpeedBytesPerSec = 0;
                    count++;
                }
            }
            if (count > 0) SaveRegistry();
        }
        foreach (var cts in toCancel) { try { cts.Cancel(); } catch { } }
        if (count > 0) NotifyDownloadsUpdated(force: true);
        return count;
    }

    public int ResumeAll(bool includeFailed = true)
    {
        List<(string Key, DownloadedItem Item)> toStart = new();
        lock (_lock)
        {
            foreach (var kv in _items)
            {
                var st = kv.Value.Status;
                if (st == DownloadItemStatus.Paused ||
                    st == DownloadItemStatus.PausedWaitingNetwork ||
                    (includeFailed && st == DownloadItemStatus.Failed))
                {
                    kv.Value.Status = DownloadItemStatus.Queued;
                    kv.Value.LastError = string.Empty;
                    toStart.Add((kv.Key, kv.Value));
                }
            }
            if (toStart.Count > 0) SaveRegistry();
        }
        if (toStart.Count > 0)
        {
            NotifyDownloadsUpdated(force: true);
            foreach (var (k, item) in toStart) StartOrQueueItem(k, item);
        }
        return toStart.Count;
    }

    public int DeleteBatchPermanently(string mediaId, IEnumerable<int> episodeIndices)
    {
        var idxSet = episodeIndices.ToHashSet();
        if (idxSet.Count == 0) return 0;

        List<string> paths = new();
        List<CancellationTokenSource> ctsList = new();
        List<Task> tasks = new();

        lock (_lock)
        {
            var keys = _items
                .Where(kv => kv.Value.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase) &&
                             idxSet.Contains(kv.Value.EpisodeIndex))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in keys)
            {
                if (_activeTokens.Remove(key, out var cts)) ctsList.Add(cts);
                if (_activeTasks.TryGetValue(key, out var t)) tasks.Add(t);
                if (_items.Remove(key, out var item) && !string.IsNullOrWhiteSpace(item.LocalFilePath))
                {
                    paths.Add(item.LocalFilePath);
                    paths.Add(item.LocalFilePath + ".part");
                }
            }
            if (keys.Count > 0) SaveRegistry();
        }

        foreach (var cts in ctsList)
        {
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        if (paths.Count > 0 || ctsList.Count > 0)
        {
            _ = Task.Run(async () =>
            {
                if (tasks.Count > 0)
                {
                    try { await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(3000)).ConfigureAwait(false); } catch { }
                }
                foreach (var cts in ctsList) { try { cts.Dispose(); } catch { } }
                foreach (var p in paths) DeleteFileBypassingRecycleBin(p);
            });
            NotifyDownloadsUpdated(force: true);
        }
        return paths.Count;
    }

    public int VerifyLocalFiles()
    {
        int missingCount = 0;
        lock (_lock)
        {
            foreach (var item in _items.Values)
            {
                if (item.Status == DownloadItemStatus.Completed &&
                    (string.IsNullOrWhiteSpace(item.LocalFilePath) || !File.Exists(item.LocalFilePath)))
                {
                    item.Status = DownloadItemStatus.Failed;
                    item.BytesDownloaded = !string.IsNullOrWhiteSpace(item.LocalFilePath) && File.Exists(item.LocalFilePath + ".part")
                        ? new FileInfo(item.LocalFilePath + ".part").Length
                        : 0;
                    item.LastError = "File missing on disk — click Retry to re-download";
                    missingCount++;
                }
            }
            if (missingCount > 0) SaveRegistry();
        }
        if (missingCount > 0) NotifyDownloadsUpdated(force: true);
        return missingCount;
    }

    /// <summary>
    /// Permanently deletes the downloaded media and any partial cache file directly from NTFS/exFAT
    /// without moving them to the Windows Recycle Bin.
    /// </summary>
    public void DeleteDownloadPermanently(string mediaId, int episodeIndex)
    {
        var key = BuildKey(mediaId, episodeIndex);
        CancellationTokenSource? cts = null;
        Task? runningTask = null;
        string? fileToDelete = null;

        lock (_lock)
        {
            _activeTokens.Remove(key, out cts);
            _activeTasks.TryGetValue(key, out runningTask);
            if (_items.Remove(key, out var item))
            {
                fileToDelete = item.LocalFilePath;
                SaveRegistry();
            }
        }

        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        if (!string.IsNullOrWhiteSpace(fileToDelete))
        {
            _ = Task.Run(async () =>
            {
                if (runningTask is not null)
                {
                    try { await Task.WhenAny(runningTask, Task.Delay(3000)).ConfigureAwait(false); } catch { }
                }
                else
                {
                    await Task.Delay(120).ConfigureAwait(false);
                    try { cts?.Dispose(); } catch { }
                }
                lock (_lock)
                {
                    if (_items.ContainsKey(key)) return;
                }
                DeleteFileBypassingRecycleBin(fileToDelete);
            });
        }
        else if (runningTask is null)
        {
            try { cts?.Dispose(); } catch { }
        }
        NotifyDownloadsUpdated(force: true);
    }

    public void DeleteSeriesPermanently(string mediaId)
    {
        List<(string Key, string Path)> targets = new();
        List<CancellationTokenSource> ctsList = new();
        List<Task> tasks = new();

        lock (_lock)
        {
            var keys = _items.Where(kv => kv.Value.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in keys)
            {
                if (_activeTokens.Remove(key, out var cts)) ctsList.Add(cts);
                if (_activeTasks.TryGetValue(key, out var t)) tasks.Add(t);
                if (_items.Remove(key, out var item) && !string.IsNullOrWhiteSpace(item.LocalFilePath))
                    targets.Add((key, item.LocalFilePath));
            }
            if (keys.Count > 0) SaveRegistry();
        }

        foreach (var cts in ctsList) { try { cts.Cancel(); } catch (ObjectDisposedException) { } }

        _ = Task.Run(async () =>
        {
            if (tasks.Count > 0)
            {
                try { await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(3000)).ConfigureAwait(false); } catch { }
            }
            if (tasks.All(t => t.IsCompleted))
            {
                foreach (var cts in ctsList) { try { cts.Dispose(); } catch { } }
            }
            foreach (var (k, p) in targets)
            {
                lock (_lock) { if (_items.ContainsKey(k)) continue; }
                DeleteFileBypassingRecycleBin(p);
            }
        });
        NotifyDownloadsUpdated(force: true);
    }

    public int ClearCompletedPermanently()
    {
        List<string> paths = new();
        lock (_lock)
        {
            var completedKeys = _items.Where(kv => kv.Value.Status == DownloadItemStatus.Completed)
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in completedKeys)
            {
                if (_items.Remove(key, out var item) && !string.IsNullOrWhiteSpace(item.LocalFilePath))
                    paths.Add(item.LocalFilePath);
            }
            if (completedKeys.Count > 0) SaveRegistry();
        }

        foreach (var p in paths) DeleteFileBypassingRecycleBin(p);
        if (paths.Count > 0) NotifyDownloadsUpdated(force: true);
        return paths.Count;
    }

    public int EnforceRetentionTtl()
    {
        var ttlDays = _prefs.DownloadTtlDays;
        if (ttlDays <= 0) return 0;

        var cutoffMs = DateTimeOffset.UtcNow.AddDays(-ttlDays).ToUnixTimeMilliseconds();
        List<string> expiredPaths = new();

        lock (_lock)
        {
            var expiredKeys = _items.Where(kv =>
                    kv.Value.Status == DownloadItemStatus.Completed &&
                    kv.Value.CompletedAtUtcMs > 0 &&
                    kv.Value.CompletedAtUtcMs <= cutoffMs)
                .Select(kv => kv.Key)
                .ToList();

            foreach (var key in expiredKeys)
            {
                if (_items.Remove(key, out var item) && !string.IsNullOrWhiteSpace(item.LocalFilePath))
                    expiredPaths.Add(item.LocalFilePath);
            }
            if (expiredKeys.Count > 0) SaveRegistry();
        }

        foreach (var p in expiredPaths) DeleteFileBypassingRecycleBin(p);
        if (expiredPaths.Count > 0) NotifyDownloadsUpdated(force: true);
        return expiredPaths.Count;
    }

    private void StartOrQueueItem(string key, DownloadedItem item)
    {
        if (!IsDownloadNetworkAllowed(out var reason))
        {
            lock (_lock)
            {
                item.Status = DownloadItemStatus.PausedWaitingNetwork;
                item.LastError = reason;
                item.SpeedBytesPerSec = 0;
                SaveRegistry();
            }
            NotifyDownloadsUpdated(force: true);
            return;
        }

        var cts = new CancellationTokenSource();
        Task? previousTask = null;
        Task runTask = null!;
        lock (_lock)
        {
            if (_activeTokens.TryGetValue(key, out var old))
            {
                try { old.Cancel(); } catch { }
            }
            _activeTasks.TryGetValue(key, out previousTask);
            _activeTokens[key] = cts;
            runTask = Task.Run(() => ExecuteDownloadAsync(key, item, cts, previousTask, () => runTask));
            _activeTasks[key] = runTask;
        }
    }

    private async Task ExecuteDownloadAsync(
        string key,
        DownloadedItem item,
        CancellationTokenSource cts,
        Task? previousTask,
        Func<Task> selfTaskProvider)
    {
        bool acquired = false;
        try
        {
            if (previousTask is not null)
            {
                try { await previousTask.ConfigureAwait(false); } catch { }
            }
            if (cts.IsCancellationRequested) return;

            await _workerGate.WaitAsync(cts.Token).ConfigureAwait(false);
            acquired = true;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!IsDownloadNetworkAllowed(out var netReason))
                {
                    lock (_lock)
                    {
                        item.Status = DownloadItemStatus.PausedWaitingNetwork;
                        item.LastError = netReason;
                        SaveRegistry();
                    }
                    NotifyDownloadsUpdated(force: true);
                    return;
                }

                var partPath = item.LocalFilePath + ".part";
                var parentDir = Path.GetDirectoryName(item.LocalFilePath);
                if (!string.IsNullOrWhiteSpace(parentDir)) Directory.CreateDirectory(parentDir);

                long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

                lock (_lock)
                {
                    if (_disposed || cts.IsCancellationRequested ||
                        !_activeTokens.TryGetValue(key, out var activeCts) ||
                        !ReferenceEquals(activeCts, cts))
                    {
                        return;
                    }
                    item.Status = DownloadItemStatus.Downloading;
                    item.BytesDownloaded = existingBytes;
                    item.LastError = string.Empty;
                    SaveRegistry();
                }
                NotifyDownloadsUpdated(force: true);

                try
                {
                    var validatorPath = partPath + ".validator";
                    using var req = new HttpRequestMessage(HttpMethod.Get, item.StreamUrl);
                    if (existingBytes > 0)
                    {
                        req.Headers.Range = new RangeHeaderValue(existingBytes, null);
                        try
                        {
                            if (File.Exists(validatorPath))
                            {
                                var v = File.ReadAllText(validatorPath).Trim();
                                if (!string.IsNullOrWhiteSpace(v))
                                    req.Headers.TryAddWithoutValidation("If-Range", v);
                            }
                        }
                        catch { }
                    }

                    using var res = await _http.DownloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                        .ConfigureAwait(false);

                    if (res.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable && existingBytes > 0)
                    {
                        var serverTotal = res.Content.Headers.ContentRange?.Length ?? 0;
                        if (serverTotal > 0 && existingBytes == serverTotal ||
                            (serverTotal <= 0 && item.TotalBytes > 0 && existingBytes == item.TotalBytes))
                        {
                            FinalizeDownload(key, item, partPath, existingBytes);
                            return;
                        }
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        try { if (File.Exists(validatorPath)) File.Delete(validatorPath); } catch { }
                        if (attempt >= 2)
                        {
                            SetDownloadFailure(item, "Server rejected byte range (HTTP 416)", allowNetRetry: true);
                            return;
                        }
                        continue;
                    }

                    res.EnsureSuccessStatusCode();

                    var supportsResume = res.StatusCode == System.Net.HttpStatusCode.PartialContent;
                    if (supportsResume && existingBytes > 0)
                    {
                        var cr = res.Content.Headers.ContentRange;
                        var rangeValid = cr is not null &&
                            cr.From == existingBytes &&
                            (!cr.Length.HasValue || item.TotalBytes <= 0 || cr.Length.Value == item.TotalBytes);
                        if (!rangeValid)
                        {
                            // Server ignored offset or file changed — restart cleanly to avoid corrupting the file.
                            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                            try { if (File.Exists(validatorPath)) File.Delete(validatorPath); } catch { }
                            existingBytes = 0;
                            if (attempt >= 2)
                            {
                                SetDownloadFailure(item, "Server returned mismatched byte range on resume", allowNetRetry: true);
                                return;
                            }
                            continue;
                        }
                    }
                    if (!supportsResume && existingBytes > 0)
                    {
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        try { if (File.Exists(validatorPath)) File.Delete(validatorPath); } catch { }
                        existingBytes = 0;
                    }
                    if (!supportsResume)
                    {
                        try
                        {
                            var etag = res.Headers.ETag is { IsWeak: false } e ? e.ToString() : string.Empty;
                            var lastMod = res.Content.Headers.LastModified?.ToString("R") ?? string.Empty;
                            var newVal = !string.IsNullOrWhiteSpace(etag) ? etag : lastMod;
                            if (!string.IsNullOrWhiteSpace(newVal)) File.WriteAllText(validatorPath, newVal);
                            else if (File.Exists(validatorPath)) File.Delete(validatorPath);
                        }
                        catch { }
                    }

                    var contentLen = res.Content.Headers.ContentLength ?? 0;
                    var totalBytes = supportsResume
                        ? (res.Content.Headers.ContentRange?.Length ?? (existingBytes + contentLen))
                        : contentLen;

                    if (totalBytes > 0)
                    {
                        var needed = Math.Max(0, totalBytes - existingBytes);
                        if (!HasSufficientFreeSpace(item.LocalFilePath, needed))
                        {
                            SetDownloadFailure(item, "Insufficient disk space on destination drive", allowNetRetry: false);
                            return;
                        }
                    }

                    lock (_lock)
                    {
                        if (totalBytes > 0) item.TotalBytes = totalBytes;
                        item.BytesDownloaded = existingBytes;
                    }

                    var fileMode = supportsResume && existingBytes > 0 ? FileMode.Append : FileMode.Create;
                    await using var netStream = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                    await using (var fs = new FileStream(partPath, fileMode, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                    {
                        var buffer = new byte[81920];
                        long bytesSinceTick = 0;
                        var tickStart = Environment.TickCount64;
                        int read;

                        while (true)
                        {
                            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                            readCts.CancelAfter(TimeSpan.FromSeconds(45));
                            try
                            {
                                read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (!cts.IsCancellationRequested)
                            {
                                throw new IOException("Stream read timed out waiting for data");
                            }
                            if (read <= 0) break;

                            await fs.WriteAsync(buffer.AsMemory(0, read), cts.Token).ConfigureAwait(false);
                            existingBytes += read;
                            bytesSinceTick += read;

                            var elapsedMs = Environment.TickCount64 - tickStart;
                            if (elapsedMs >= 400)
                            {
                                var speed = bytesSinceTick * 1000.0 / Math.Max(1, elapsedMs);
                                lock (_lock)
                                {
                                    item.BytesDownloaded = existingBytes;
                                    item.SpeedBytesPerSec = speed;
                                }
                                bytesSinceTick = 0;
                                tickStart = Environment.TickCount64;
                                NotifyDownloadsUpdated(force: false);
                            }
                        }
                        await fs.FlushAsync(cts.Token).ConfigureAwait(false);
                    }

                    if (totalBytes > 0 && existingBytes < totalBytes)
                        throw new IOException($"Download truncated ({existingBytes}/{totalBytes} bytes)");

                    FinalizeDownload(key, item, partPath, existingBytes);
                    return;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (HttpRequestException httpEx) when (attempt < 2 && httpEx.StatusCode is not (System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone))
                {
                    await Task.Delay(attempt == 0 ? 1500 : 3000, cts.Token).ConfigureAwait(false);
                }
                catch (IOException ioEx) when (attempt < 2 && (ioEx.HResult & 0xFFFF) != 39 && (ioEx.HResult & 0xFFFF) != 112)
                {
                    await Task.Delay(attempt == 0 ? 1500 : 3000, cts.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Explicit pause or deletion already updated item state
        }
        catch (ObjectDisposedException)
        {
            // Explicit pause or shutdown cancelled the token
        }
        catch (HttpRequestException httpEx) when (httpEx.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
        {
            SetDownloadFailure(item, "Link expired or unavailable — sync catalog to refresh", allowNetRetry: false);
        }
        catch (IOException ioEx) when ((ioEx.HResult & 0xFFFF) is 39 or 112)
        {
            SetDownloadFailure(item, "Insufficient disk space on destination drive", allowNetRetry: false);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("Downloads", $"Download interrupted ({item.MediaTitle} EP {item.EpisodeNumber}): {ex.Message}");
            SetDownloadFailure(item, ex.Message, allowNetRetry: _prefs.AutoResumeOnNetwork);
        }
        finally
        {
            if (acquired)
            {
                try { _workerGate.Release(); } catch { }
            }
            Task? selfTask = null;
            lock (_lock)
            {
                try { selfTask = selfTaskProvider(); } catch { }
                if (_activeTokens.TryGetValue(key, out var active) && ReferenceEquals(active, cts))
                    _activeTokens.Remove(key);
                if (selfTask is not null && _activeTasks.TryGetValue(key, out var activeTask) && ReferenceEquals(activeTask, selfTask))
                    _activeTasks.Remove(key);
            }
            try { cts.Dispose(); } catch { }
        }
    }

    private void SetDownloadFailure(DownloadedItem item, string message, bool allowNetRetry)
    {
        lock (_lock)
        {
            item.Status = allowNetRetry ? DownloadItemStatus.PausedWaitingNetwork : DownloadItemStatus.Failed;
            item.SpeedBytesPerSec = 0;
            item.LastError = message;
            SaveRegistry();
        }
        NotifyDownloadsUpdated(force: true);
    }

    private static bool HasSufficientFreeSpace(string targetFilePath, long neededBytes)
    {
        if (neededBytes <= 0) return true;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(targetFilePath));
            if (string.IsNullOrWhiteSpace(root)) return true;
            var di = new DriveInfo(root);
            if (!di.IsReady) return true;
            return di.AvailableFreeSpace >= neededBytes + (16L * 1024L * 1024L);
        }
        catch
        {
            return true;
        }
    }

    private void FinalizeDownload(string key, DownloadedItem item, string partPath, long finalBytes)
    {
        lock (_lock)
        {
            if (!_items.TryGetValue(key, out var current) || !ReferenceEquals(current, item))
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                return;
            }
        }

        if (File.Exists(partPath))
        {
            File.Move(partPath, item.LocalFilePath, overwrite: true);
        }
        try { var vp = partPath + ".validator"; if (File.Exists(vp)) File.Delete(vp); } catch { }

        if (!File.Exists(item.LocalFilePath))
        {
            SetDownloadFailure(item, "Finalizing downloaded file failed", allowNetRetry: true);
            return;
        }
        var actualLen = new FileInfo(item.LocalFilePath).Length;
        lock (_lock)
        {
            if (!_items.TryGetValue(key, out var current) || !ReferenceEquals(current, item))
            {
                try { if (File.Exists(item.LocalFilePath)) File.Delete(item.LocalFilePath); } catch { }
                return;
            }
            item.BytesDownloaded = actualLen;
            item.TotalBytes = Math.Max(item.TotalBytes, actualLen);
            item.Status = DownloadItemStatus.Completed;
            item.SpeedBytesPerSec = 0;
            item.CompletedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            item.LastError = string.Empty;
            SaveRegistry();
        }
        NotifyDownloadsUpdated(force: true);
    }

    private void OnPolicyChanged()
    {
        EnforceRetentionTtl();
        if (_prefs.OverLanOrWifiOnly && !IsDownloadNetworkAllowed(out var reason))
        {
            PauseActiveForPolicy(reason);
        }
        else if (_prefs.AutoResumeOnNetwork)
        {
            ResumeNetworkPausedOrQueued();
        }
    }

    private void OnNetworkStatusChanged(object? sender)
    {
        if (!IsDownloadNetworkAllowed(out var reason))
        {
            if (_prefs.OverLanOrWifiOnly)
                PauseActiveForPolicy(reason);
            return;
        }

        if (_prefs.AutoResumeOnNetwork)
        {
            ResumeNetworkPausedOrQueued();
        }
    }

    private void PauseActiveForPolicy(string reason)
    {
        List<CancellationTokenSource> toCancel = new();
        lock (_lock)
        {
            foreach (var kv in _items)
            {
                if (kv.Value.Status == DownloadItemStatus.Downloading || kv.Value.Status == DownloadItemStatus.Queued)
                {
                    kv.Value.Status = DownloadItemStatus.PausedWaitingNetwork;
                    kv.Value.LastError = reason;
                    kv.Value.SpeedBytesPerSec = 0;
                    if (_activeTokens.Remove(kv.Key, out var cts)) toCancel.Add(cts);
                }
            }
            SaveRegistry();
        }
        foreach (var c in toCancel) { try { c.Cancel(); } catch { } }
        NotifyDownloadsUpdated(force: true);
    }

    private void ResumeNetworkPausedOrQueued()
    {
        if (!IsDownloadNetworkAllowed(out _)) return;

        List<(string Key, DownloadedItem Item)> toResume;
        lock (_lock)
        {
            toResume = _items
                .Where(kv => kv.Value.Status == DownloadItemStatus.PausedWaitingNetwork ||
                             kv.Value.Status == DownloadItemStatus.Queued)
                .Select(kv => (kv.Key, kv.Value))
                .ToList();
        }

        foreach (var (key, item) in toResume)
        {
            StartOrQueueItem(key, item);
        }
    }

    private string BuildTargetFilePath(string mediaTitle, int episodeIndex, Episode ep, string url)
    {
        var baseDir = _prefs.DownloadDirectory;
        var showFolder = SanitizePathSegment(mediaTitle, "StreamHub_Media");
        var showDir = Path.Combine(baseDir, showFolder);
        Directory.CreateDirectory(showDir);

        var ext = ".mkv";
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var urlExt = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
            if (urlExt is not (".mp4" or ".mkv" or ".webm" or ".m4v") && !string.IsNullOrEmpty(uri.Query))
            {
                var m = Regex.Match(uri.Query, @"(?i)\.(mp4|mkv|webm|m4v)(?:&|$)");
                if (m.Success) urlExt = "." + m.Groups[1].Value.ToLowerInvariant();
            }
            if (urlExt is ".mp4" or ".mkv" or ".webm" or ".m4v") ext = urlExt;
        }

        var safeEp = SanitizePathSegment(ep.Title, $"Episode_{ep.EpisodeNumber}");
        var seasonTag = ep.SeasonNumber > 0 ? $"S{ep.SeasonNumber:D2}" : "S01";
        var prefix = $"{seasonTag}E{ep.EpisodeNumber:D2}_i{episodeIndex}_";
        int maxEpLen = Math.Max(12, Math.Min(64, 240 - showDir.Length - prefix.Length - ext.Length - 6));
        if (safeEp.Length > maxEpLen) safeEp = safeEp[..maxEpLen].TrimEnd('.', '_', ' ');
        if (string.IsNullOrWhiteSpace(safeEp)) safeEp = $"Ep{ep.EpisodeNumber}";
        return Path.Combine(showDir, $"{prefix}{safeEp}{ext}");
    }

    private static readonly HashSet<string> ReservedDosNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static string SanitizePathSegment(string? input, string fallback)
    {
        var clean = InvalidCharsRegex().Replace((input ?? string.Empty).Trim(), "_").Trim('_', '.', ' ');
        if (clean.Length > 64) clean = clean[..64].TrimEnd('_', '.', ' ');
        if (string.IsNullOrWhiteSpace(clean) || ReservedDosNames.Contains(clean)) clean = fallback;
        return clean;
    }

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]+")]
    private static partial Regex InvalidCharsRegex();

    private static void DeleteFileBypassingRecycleBin(string filePath)
    {
        try
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            var partPath = filePath + ".part";
            if (File.Exists(partPath)) File.Delete(partPath);

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, false);
            }
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("Downloads", $"Permanent delete failed for {filePath}: {ex.Message}");
        }
    }

    private void ReconcilePartialFiles()
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var item in _items.Values)
            {
                if (item.Status == DownloadItemStatus.Downloading)
                {
                    item.Status = _prefs.AutoResumeOnNetwork
                        ? DownloadItemStatus.PausedWaitingNetwork
                        : DownloadItemStatus.Paused;
                    item.SpeedBytesPerSec = 0;
                    changed = true;
                }
                else if (item.Status == DownloadItemStatus.Completed && !File.Exists(item.LocalFilePath))
                {
                    item.Status = DownloadItemStatus.Paused;
                    item.BytesDownloaded = !string.IsNullOrWhiteSpace(item.LocalFilePath) && File.Exists(item.LocalFilePath + ".part")
                        ? new FileInfo(item.LocalFilePath + ".part").Length
                        : 0;
                    changed = true;
                }
            }
            if (changed) SaveRegistry();
        }
    }

    private void NotifyDownloadsUpdated(bool force)
    {
        var now = Environment.TickCount64;
        if (!force && now - Interlocked.Read(ref _lastUiNotifyTicks) < 300) return;
        Interlocked.Exchange(ref _lastUiNotifyTicks, now);
        DownloadsUpdated?.Invoke();
    }

    private static string BuildKey(string mediaId, int episodeIndex) => $"{mediaId}::{episodeIndex}";

    private void LoadRegistry()
    {
        try
        {
            if (!File.Exists(StoreFile)) return;
            var list = JsonSerializer.Deserialize<List<DownloadedItem>>(File.ReadAllText(StoreFile));
            if (list is null) return;
            lock (_lock)
            {
                foreach (var item in list)
                {
                    _items[BuildKey(item.MediaId, item.EpisodeIndex)] = item;
                }
            }
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("Downloads", $"Corrupted registry load skipped: {ex.Message}");
        }
    }

    private void SaveRegistry()
    {
        var json = JsonSerializer.Serialize(_items.Values.ToList(), JsonOpts);
        lock (_savePayloadLock)
        {
            _pendingRegistryJson = json;
            if (_saveScheduled || _disposed) return;
            _saveScheduled = true;
        }
        _ = Task.Run(FlushRegistryAsync);
    }

    private async Task FlushRegistryAsync()
    {
        try
        {
            await Task.Delay(120).ConfigureAwait(false);
            while (true)
            {
                string? json;
                lock (_savePayloadLock)
                {
                    json = _pendingRegistryJson;
                    _pendingRegistryJson = null;
                    if (json is null)
                    {
                        _saveScheduled = false;
                        return;
                    }
                }
                await _saveGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    WriteRegistryPayload(json);
                }
                finally
                {
                    _saveGate.Release();
                }
            }
        }
        catch
        {
            lock (_savePayloadLock) { _saveScheduled = false; }
        }
    }

    private void WriteRegistryPayload(string json)
    {
        var tmp = $"{StoreFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
            File.WriteAllText(tmp, json);
            File.Move(tmp, StoreFile, overwrite: true);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("Downloads", $"Failed saving registry: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _prefs.DownloadPolicyChanged -= OnPolicyChanged;
        try { NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged; } catch { }

        List<CancellationTokenSource> toCancel;
        List<Task> activeTasks;
        string finalJson;
        lock (_lock)
        {
            toCancel = _activeTokens.Values.ToList();
            activeTasks = _activeTasks.Values.ToList();
            _activeTokens.Clear();
            finalJson = JsonSerializer.Serialize(_items.Values.ToList(), JsonOpts);
        }
        foreach (var c in toCancel) { try { c.Cancel(); } catch (ObjectDisposedException) { } catch { } }
        if (_saveGate.Wait(0))
        {
            try { WriteRegistryPayload(finalJson); }
            finally { _saveGate.Release(); }
        }
        else if (activeTasks.Count > 0)
        {
            _ = Task.Run(async () =>
            {
                try { await Task.WhenAny(Task.WhenAll(activeTasks), Task.Delay(1500)).ConfigureAwait(false); } catch { }
                try
                {
                    if (await _saveGate.WaitAsync(800).ConfigureAwait(false))
                    {
                        try { WriteRegistryPayload(finalJson); }
                        finally { _saveGate.Release(); }
                    }
                }
                catch { }
            });
        }
        try { _saveGate.Dispose(); } catch { }
        try { _workerGate.Dispose(); } catch { }
    }
}
