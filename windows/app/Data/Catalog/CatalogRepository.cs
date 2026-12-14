using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Api;

namespace StreamHub.Windows.Data.Catalog;

/// <summary>
/// Single source of truth for the Windows media catalog.
/// Supports instant disk warm-start, HTTP 304 ETag Cloudflare sync, and deleted-show tombstone protection.
/// </summary>
public sealed class CatalogRepository
{
    private static readonly string CacheDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "CatalogCache");

    private readonly CloudflareCatalogClient _cloudClient;
    private readonly string _catalogCacheFile;
    private readonly string _etagFile;
    private readonly object _syncLock = new();
    private readonly HashSet<string> _tombstoneDeletedIds = new(StringComparer.OrdinalIgnoreCase);

    private List<MediaItem> _items = new();
    private string? _currentETag;

    public IReadOnlyList<MediaItem> Items { get { lock (_syncLock) return _items; } }
    public BroadcastPayload? ActiveBroadcast { get; private set; }
    public bool IsSyncing { get; private set; }
    public string? LastSyncError { get; private set; }
    public event Action<IReadOnlyList<MediaItem>>? CatalogUpdated;
    public event Action<BroadcastPayload?>? BroadcastUpdated;
    public event Action? SyncStateChanged;

    public CatalogRepository(CloudflareCatalogClient cloudClient)
    {
        _cloudClient = cloudClient;
        Directory.CreateDirectory(CacheDirectory);
        _catalogCacheFile = Path.Combine(CacheDirectory, "catalog.json");
        _etagFile = Path.Combine(CacheDirectory, "catalog.etag");
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await WarmStartFromDiskAsync().ConfigureAwait(false);
        await SyncFromCloudAsync(ct).ConfigureAwait(false);
    }

    public async Task WarmStartFromDiskAsync()
    {
        try
        {
            if (File.Exists(_etagFile))
            {
                var etag = (await File.ReadAllTextAsync(_etagFile).ConfigureAwait(false)).Trim();
                lock (_syncLock) _currentETag = etag;
            }

            if (!File.Exists(_catalogCacheFile)) return;
            await using var stream = File.OpenRead(_catalogCacheFile);
            var cached = await JsonSerializer.DeserializeAsync<List<MediaItem>>(stream).ConfigureAwait(false);
            if (cached is { Count: > 0 })
            {
                ApplyItems(cached);
                SecureLogger.Debug("CatalogRepo", $"Warm-loaded {cached.Count} shows from disk cache.");
            }
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("CatalogRepo", $"Disk cache warm-start skipped: {ex.Message}");
        }
    }

    private readonly SemaphoreSlim _syncGate = new(1, 1);

    public async Task<bool> SyncFromCloudAsync(CancellationToken ct = default)
    {
        if (!await _syncGate.WaitAsync(0, ct).ConfigureAwait(false))
            return false;

        IsSyncing = true;
        LastSyncError = null;
        bool wasEmpty = _items.Count == 0;
        if (wasEmpty) SyncStateChanged?.Invoke();
        try
        {
            string? etag;
            int currentCount;
            lock (_syncLock)
            {
                etag = _currentETag;
                currentCount = _items.Count;
            }

            var result = await _cloudClient.FetchCatalogAsync(etag, ct).ConfigureAwait(false);
            if (result.NotModified) return false;
            if (result.Items.Count == 0 && currentCount > 0)
            {
                SecureLogger.Warn("CatalogRepo", "Edge returned empty catalog while local cache has shows — preserving local cache.");
                return false;
            }

            ApplyItems(result.Items);
            lock (_syncLock) _currentETag = result.ETag;
            await PersistCacheToDiskAsync(result.Items, result.ETag).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            LastSyncError = ex.Message;
            SecureLogger.Error("CatalogRepo", "Cloudflare Edge sync failed", ex);
            return false;
        }
        finally
        {
            IsSyncing = false;
            if (wasEmpty || !string.IsNullOrWhiteSpace(LastSyncError))
                SyncStateChanged?.Invoke();
            _syncGate.Release();
        }
    }

    public async Task RefreshBroadcastAsync(CancellationToken ct = default)
    {
        try
        {
            var latest = await _cloudClient.FetchActiveBroadcastAsync(ct).ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ActiveBroadcast = latest is not null && (latest.ExpiresAt <= 0 || latest.ExpiresAt > now)
                ? latest
                : null;
            BroadcastUpdated?.Invoke(ActiveBroadcast);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("CatalogRepo", $"Broadcast refresh skipped: {ex.Message}");
        }
    }

    public async Task DeleteItemAsync(string itemId, CancellationToken ct = default)
    {
        List<MediaItem> updated;
        string? etag;
        lock (_syncLock)
        {
            _tombstoneDeletedIds.Add(itemId);
            updated = _items.Where(i => !i.Id.Equals(itemId, StringComparison.OrdinalIgnoreCase)).ToList();
            _items = updated;
            etag = _currentETag;
        }
        CatalogUpdated?.Invoke(updated);

        try
        {
            await _cloudClient.DeleteMediaItemAsync(itemId, ct).ConfigureAwait(false);
            await PersistCacheToDiskAsync(updated, etag).ConfigureAwait(false);
        }
        catch
        {
            lock (_syncLock) _tombstoneDeletedIds.Remove(itemId);
            await SyncFromCloudAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    private void ApplyItems(List<MediaItem> source)
    {
        List<MediaItem> filtered;
        lock (_syncLock)
        {
            filtered = source
                .Where(i => !_tombstoneDeletedIds.Contains(i.Id))
                .ToList();
            _items = filtered;
        }
        CatalogUpdated?.Invoke(filtered);
    }

    private async Task PersistCacheToDiskAsync(List<MediaItem> items, string? etag)
    {
        var tmp = $"{_catalogCacheFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var fs = File.Create(tmp))
            {
                await JsonSerializer.SerializeAsync(fs, items).ConfigureAwait(false);
            }
            File.Move(tmp, _catalogCacheFile, overwrite: true);

            if (!string.IsNullOrWhiteSpace(etag))
            {
                var tmpEtag = $"{_etagFile}.{Guid.NewGuid():N}.tmp";
                try
                {
                    await File.WriteAllTextAsync(tmpEtag, etag).ConfigureAwait(false);
                    File.Move(tmpEtag, _etagFile, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmpEtag)) File.Delete(tmpEtag); } catch { }
                }
            }
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
