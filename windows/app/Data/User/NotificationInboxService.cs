using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;

namespace StreamHub.Windows.Data.User;

public sealed class AppNotificationItem
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Category { get; set; } = "SYSTEM"; // RELEASE, BROADCAST, SYSTEM
    public string MediaId { get; set; } = string.Empty;
    public long CreatedAtUtcMs { get; set; }
    public long ExpiresAtUtcMs { get; set; }
    public bool IsSeen { get; set; }
}

/// <summary>
/// Manages StreamHub Desktop notifications (broadcasts, bookmarked release alerts, test alerts).
/// Automatically prunes expired items and auto-dismisses seen items once the Notifications screen closes.
/// </summary>
public sealed class NotificationInboxService
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "notifications_inbox.json");

    private readonly object _lock = new();
    private readonly CatalogRepository _catalog;
    private readonly MyListService _myList;
    private readonly StorageAndPrefsService _prefs;
    private InboxStateDto _state = new();
    private CancellationTokenSource? _expiryCts;

    public event Action? InboxUpdated;

    public NotificationInboxService(
        CatalogRepository catalog,
        MyListService myList,
        StorageAndPrefsService prefs)
    {
        _catalog = catalog;
        _myList = myList;
        _prefs = prefs;
        Load();
        lock (_lock)
        {
            if (PruneExpiredLocked()) Save();
            ScheduleNextExpiryLocked();
        }

        _catalog.BroadcastUpdated += OnBroadcastReceived;
        _catalog.CatalogUpdated += OnCatalogUpdated;
    }

    public int UnreadCount
    {
        get
        {
            lock (_lock)
            {
                if (PruneExpiredLocked()) Save();
                return _state.Items.Count(n => !n.IsSeen);
            }
        }
    }

    public IReadOnlyList<AppNotificationItem> GetActiveItems()
    {
        lock (_lock)
        {
            if (PruneExpiredLocked()) Save();
            return _state.Items.OrderByDescending(n => n.CreatedAtUtcMs).ToList();
        }
    }

    public void MarkAllAsSeen()
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var item in _state.Items)
            {
                if (!item.IsSeen)
                {
                    item.IsSeen = true;
                    changed = true;
                }
            }
            if (changed) Save();
        }
        if (changed) InboxUpdated?.Invoke();
    }

    /// <summary>
    /// Auto-dismisses notifications once the user has seen them and left the Notifications screen.
    /// </summary>
    public void DismissSeenOnClose()
    {
        bool changed = false;
        lock (_lock)
        {
            var seenIds = _state.Items.Where(n => n.IsSeen).Select(n => n.Id).ToList();
            if (seenIds.Count > 0)
            {
                foreach (var id in seenIds) _state.DismissedIds.Add(id);
                _state.Items.RemoveAll(n => n.IsSeen);
                changed = true;
            }
            if (PruneExpiredLocked()) changed = true;
            if (changed) Save();
        }
        if (changed) InboxUpdated?.Invoke();
    }

    public void MarkAsSeenById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        bool changed = false;
        lock (_lock)
        {
            var match = _state.Items.FirstOrDefault(n => n.Id.Equals(id, StringComparison.Ordinal));
            if (match is not null && !match.IsSeen)
            {
                match.IsSeen = true;
                changed = true;
                Save();
            }
        }
        if (changed) InboxUpdated?.Invoke();
    }

    public void DismissAll()
    {
        bool changed = false;
        lock (_lock)
        {
            if (_state.Items.Count > 0)
            {
                foreach (var n in _state.Items)
                    _state.DismissedIds.Add(n.Id);
                _state.Items.Clear();
                changed = true;
            }
            if (PruneExpiredLocked()) changed = true;
            if (changed) Save();
        }
        if (changed) InboxUpdated?.Invoke();
    }

    public void DismissById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        bool changed = false;
        lock (_lock)
        {
            if (_state.Items.RemoveAll(n => n.Id.Equals(id, StringComparison.Ordinal)) > 0)
            {
                _state.DismissedIds.Add(id);
                changed = true;
                Save();
            }
        }
        if (changed) InboxUpdated?.Invoke();
    }

    public void SendTestNotification()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        AddOrUpdate(new AppNotificationItem
        {
            Id = $"test_{now}",
            Title = "StreamHub Notification Active",
            Message = "New episode releases for My List titles and system alerts will appear here automatically.",
            Category = "SYSTEM",
            CreatedAtUtcMs = now,
            ExpiresAtUtcMs = now + 24L * 3600_000L,
            IsSeen = false
        });
    }

    private void OnBroadcastReceived(BroadcastPayload? bcast)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (bcast is null || (bcast.ExpiresAt > 0 && now >= bcast.ExpiresAt))
        {
            bool changed = false;
            lock (_lock)
            {
                if (_state.Items.RemoveAll(n => n.Category.Equals("BROADCAST", StringComparison.OrdinalIgnoreCase)) > 0)
                    changed = true;
                if (PruneExpiredLocked())
                    changed = true;
                if (changed) Save();
                ScheduleNextExpiryLocked();
            }
            if (changed) InboxUpdated?.Invoke();
            return;
        }
        if (!_prefs.BroadcastAlertsEnabled || string.IsNullOrWhiteSpace(bcast.Message))
            return;

        var id = $"bcast_{bcast.Id}";
        lock (_lock)
        {
            if (_state.Items.RemoveAll(n => n.Category.Equals("BROADCAST", StringComparison.OrdinalIgnoreCase) && !n.Id.Equals(id, StringComparison.Ordinal)) > 0)
                Save();
        }
        var resolvedMediaId = string.Empty;
        if (bcast.ActionType.Equals("WATCH", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(bcast.ActionTarget))
        {
            var q = bcast.ActionTarget.Trim();
            var match = _catalog.Items.FirstOrDefault(i => i.Id.Equals(q, StringComparison.OrdinalIgnoreCase))
                ?? _catalog.Items.FirstOrDefault(i => i.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
                ?? _catalog.Items.FirstOrDefault(i => i.Title.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (match is not null) resolvedMediaId = match.Id;
        }

        AddOrUpdate(new AppNotificationItem
        {
            Id = id,
            Title = string.IsNullOrWhiteSpace(bcast.Title) ? "StreamHub Announcement" : bcast.Title,
            Message = bcast.Message,
            Category = "BROADCAST",
            MediaId = resolvedMediaId,
            CreatedAtUtcMs = bcast.Timestamp > 0 ? bcast.Timestamp : now,
            ExpiresAtUtcMs = bcast.ExpiresAt > 0 ? bcast.ExpiresAt : now + 7L * 86_400_000L,
            IsSeen = false
        });
    }

    private void OnCatalogUpdated(IReadOnlyList<MediaItem> items)
    {
        if (items.Count == 0) return;

        var myListIds = _prefs.EpisodeAlertsEnabled
            ? _myList.GetAllIds().ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool changed = false;
        bool countsChanged = false;
        lock (_lock)
        {
            if (!_state.BaselineInitialized)
            {
                foreach (var item in items)
                    _state.KnownEpisodeCounts[item.Id] = item.Episodes.Count;
                _state.BaselineInitialized = true;
                Save();
                return;
            }

            foreach (var item in items)
            {
                int currentEps = item.Episodes.Count;
                bool hadPrev = _state.KnownEpisodeCounts.TryGetValue(item.Id, out int prevEps);
                if (_prefs.EpisodeAlertsEnabled && hadPrev && myListIds.Contains(item.Id) && currentEps > prevEps)
                {
                    var nid = $"ep_{item.Id}_{currentEps}";
                    if (!_state.DismissedIds.Contains(nid) && _state.Items.All(x => x.Id != nid))
                    {
                        _state.Items.Add(new AppNotificationItem
                        {
                            Id = nid,
                            Title = $"New Episode Released: {item.Title}",
                            Message = $"Episode {currentEps} is now ready to stream on StreamHub.",
                            Category = "RELEASE",
                            MediaId = item.Id,
                            CreatedAtUtcMs = now,
                            ExpiresAtUtcMs = now + 7L * 86_400_000L,
                            IsSeen = false
                        });
                        changed = true;
                    }
                }
                if (!hadPrev || prevEps != currentEps)
                {
                    _state.KnownEpisodeCounts[item.Id] = currentEps;
                    countsChanged = true;
                }
            }
            if (changed || countsChanged)
            {
                Save();
                ScheduleNextExpiryLocked();
            }
        }
        if (changed) InboxUpdated?.Invoke();
    }

    private void AddOrUpdate(AppNotificationItem entry)
    {
        lock (_lock)
        {
            if (_state.DismissedIds.Contains(entry.Id)) return;
            if (_state.Items.Any(x => x.Id == entry.Id)) return;
            PruneExpiredLocked();
            _state.Items.Add(entry);
            Save();
            ScheduleNextExpiryLocked();
        }
        InboxUpdated?.Invoke();
    }

    private void ScheduleNextExpiryLocked()
    {
        try { _expiryCts?.Cancel(); } catch { }
        try { _expiryCts?.Dispose(); } catch { }
        _expiryCts = null;

        long? nextExpiry = null;
        foreach (var item in _state.Items)
        {
            if (item.ExpiresAtUtcMs > 0 && (nextExpiry is null || item.ExpiresAtUtcMs < nextExpiry.Value))
                nextExpiry = item.ExpiresAtUtcMs;
        }
        if (nextExpiry is null) return;

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var waitMs = Math.Max(250L, nextExpiry.Value - now);
        var cts = new CancellationTokenSource();
        _expiryCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                var remaining = waitMs;
                while (remaining > 0 && !cts.IsCancellationRequested)
                {
                    var slice = (int)Math.Min(remaining, 3_600_000L);
                    await Task.Delay(slice, cts.Token).ConfigureAwait(false);
                    remaining -= slice;
                }
                if (cts.IsCancellationRequested) return;

                bool pruned = false;
                lock (_lock)
                {
                    if (!ReferenceEquals(_expiryCts, cts)) return;
                    if (PruneExpiredLocked())
                    {
                        Save();
                        pruned = true;
                    }
                    ScheduleNextExpiryLocked();
                }
                if (pruned) InboxUpdated?.Invoke();
            }
            catch (OperationCanceledException) { }
        });
    }

    private bool PruneExpiredLocked()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int removed = _state.Items.RemoveAll(n => n.ExpiresAtUtcMs > 0 && now >= n.ExpiresAtUtcMs);
        return removed > 0;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StoreFile)) return;
            var dto = JsonSerializer.Deserialize<InboxStateDto>(File.ReadAllText(StoreFile));
            if (dto is not null) _state = dto;
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("Inbox", $"Corrupted inbox skipped: {ex.Message}");
        }
    }

    private void Save()
    {
        var tmp = $"{StoreFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
            File.WriteAllText(tmp, JsonSerializer.Serialize(_state));
            File.Move(tmp, StoreFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("Inbox", $"Inbox save failed: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private sealed class InboxStateDto
    {
        public bool BaselineInitialized { get; set; }
        public List<AppNotificationItem> Items { get; set; } = new();
        public HashSet<string> DismissedIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> KnownEpisodeCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
