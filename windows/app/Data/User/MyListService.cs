using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StreamHub.Windows.Data.User;

public sealed class MyListEntry
{
    public string MediaId { get; set; } = string.Empty;
    public long AddedAtUtcMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public bool IsFavorite { get; set; } = true;
    public string Collection { get; set; } = "Favorites";
}

public sealed class MyListService
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "mylist.json");

    private static readonly string MetaFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "mylist_meta.json");

    public static readonly string[] SystemCollections = ["Watchlist", "Favorites", "Must Watch", "Rewatch"];

    private readonly object _lock = new();
    private Dictionary<string, MyListEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _customCollections = new();

    public event Action? MyListUpdated;
    internal event Action<IReadOnlyCollection<string>, IReadOnlyCollection<string>, bool>? LocalMyListMutated;

    public MyListService()
    {
        Load();
    }

    public static bool IsSystemCollection(string name) =>
        SystemCollections.Any(c => c.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public bool Contains(string mediaId)
    {
        lock (_lock) return _entries.ContainsKey(mediaId);
    }

    public bool IsFavorite(string mediaId)
    {
        lock (_lock) return _entries.TryGetValue(mediaId, out var e) && e.IsFavorite;
    }

    public string GetCollection(string mediaId)
    {
        lock (_lock) return _entries.TryGetValue(mediaId, out var e) ? e.Collection : "Favorites";
    }

    public MyListEntry? GetEntry(string mediaId)
    {
        lock (_lock) return _entries.TryGetValue(mediaId, out var e) ? e : null;
    }

    public IReadOnlyList<string> GetAllIds()
    {
        lock (_lock) return _entries.Keys.ToList();
    }

    public IReadOnlyList<MyListEntry> GetAllEntries()
    {
        lock (_lock) return _entries.Values.OrderByDescending(e => e.AddedAtUtcMs).Select(e => new MyListEntry
        {
            MediaId = e.MediaId,
            AddedAtUtcMs = e.AddedAtUtcMs,
            IsFavorite = e.IsFavorite,
            Collection = e.Collection
        }).ToList();
    }

    public IReadOnlyList<string> GetAllCollections()
    {
        lock (_lock) return SystemCollections.Concat(_customCollections).ToList();
    }

    public IReadOnlyList<string> GetCustomCollections()
    {
        lock (_lock) return _customCollections.ToList();
    }

    public bool Toggle(string mediaId)
    {
        bool added;
        lock (_lock)
        {
            if (_entries.ContainsKey(mediaId))
            {
                _entries.Remove(mediaId);
                added = false;
            }
            else
            {
                _entries[mediaId] = new MyListEntry
                {
                    MediaId = mediaId,
                    AddedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    IsFavorite = true,
                    Collection = "Favorites"
                };
                added = true;
            }
            Save();
        }
        MyListUpdated?.Invoke();
        LocalMyListMutated?.Invoke(
            added ? [mediaId] : Array.Empty<string>(),
            added ? Array.Empty<string>() : [mediaId],
            false);
        return added;
    }

    public bool ToggleFavorite(string mediaId)
    {
        bool fav;
        lock (_lock)
        {
            if (_entries.TryGetValue(mediaId, out var entry))
            {
                entry.IsFavorite = !entry.IsFavorite;
                if (entry.IsFavorite &&
                    (entry.Collection.Equals("Watchlist", StringComparison.OrdinalIgnoreCase) ||
                     entry.Collection.Equals("Watch Later", StringComparison.OrdinalIgnoreCase)))
                {
                    entry.Collection = "Favorites";
                }
                else if (!entry.IsFavorite && entry.Collection.Equals("Favorites", StringComparison.OrdinalIgnoreCase))
                {
                    entry.Collection = "Watchlist";
                }
                fav = entry.IsFavorite;
            }
            else
            {
                _entries[mediaId] = new MyListEntry
                {
                    MediaId = mediaId,
                    AddedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    IsFavorite = true,
                    Collection = "Favorites"
                };
                fav = true;
            }
            Save();
        }
        MyListUpdated?.Invoke();
        LocalMyListMutated?.Invoke([mediaId], Array.Empty<string>(), false);
        return fav;
    }

    public static bool IsReservedCollectionName(string name) =>
        IsSystemCollection(name) ||
        name.Equals("All", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("All saved", StringComparison.OrdinalIgnoreCase);

    public void SetCollection(string mediaId, string collectionName, bool? isFavorite = null)
    {
        var clean = (collectionName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean) ||
            clean.Equals("All", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("All saved", StringComparison.OrdinalIgnoreCase))
            return;
        if (clean.Length > 40) clean = clean[..40];

        lock (_lock)
        {
            if (!IsReservedCollectionName(clean) &&
                !_customCollections.Any(c => c.Equals(clean, StringComparison.OrdinalIgnoreCase)))
            {
                _customCollections.Add(clean);
            }

            if (_entries.TryGetValue(mediaId, out var entry))
            {
                entry.Collection = clean;
                if (isFavorite.HasValue) entry.IsFavorite = isFavorite.Value;
                else if (clean.Equals("Favorites", StringComparison.OrdinalIgnoreCase))
                    entry.IsFavorite = true;
                else if (clean.Equals("Watchlist", StringComparison.OrdinalIgnoreCase) ||
                         clean.Equals("Watch Later", StringComparison.OrdinalIgnoreCase))
                    entry.IsFavorite = false;
            }
            else
            {
                _entries[mediaId] = new MyListEntry
                {
                    MediaId = mediaId,
                    AddedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    IsFavorite = isFavorite ?? clean.Equals("Favorites", StringComparison.OrdinalIgnoreCase),
                    Collection = clean
                };
            }
            Save();
        }
        MyListUpdated?.Invoke();
        LocalMyListMutated?.Invoke([mediaId], Array.Empty<string>(), false);
    }

    public void Remove(string mediaId)
    {
        bool removed;
        lock (_lock)
        {
            removed = _entries.Remove(mediaId);
            if (removed) Save();
        }
        if (removed)
        {
            MyListUpdated?.Invoke();
            LocalMyListMutated?.Invoke(Array.Empty<string>(), [mediaId], false);
        }
    }

    public bool AddCustomCollection(string name)
    {
        var clean = name.Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > 40 || IsReservedCollectionName(clean)) return false;

        lock (_lock)
        {
            if (_customCollections.Any(c => c.Equals(clean, StringComparison.OrdinalIgnoreCase)))
                return false;
            _customCollections.Add(clean);
            Save();
        }
        MyListUpdated?.Invoke();
        return true;
    }

    public bool RenameCustomCollection(string oldName, string newName)
    {
        var oldClean = oldName.Trim();
        var newClean = newName.Trim();
        if (string.IsNullOrWhiteSpace(oldClean) || string.IsNullOrWhiteSpace(newClean) || newClean.Length > 40) return false;
        if (IsReservedCollectionName(oldClean) || IsReservedCollectionName(newClean)) return false;

        lock (_lock)
        {
            var idx = _customCollections.FindIndex(c => c.Equals(oldClean, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 || _customCollections.Any(c => c.Equals(newClean, StringComparison.OrdinalIgnoreCase)))
                return false;

            var matchedName = _customCollections[idx];
            _customCollections[idx] = newClean;
            foreach (var e in _entries.Values)
            {
                if (e.Collection.Equals(matchedName, StringComparison.OrdinalIgnoreCase))
                    e.Collection = newClean;
            }
            Save();
        }
        MyListUpdated?.Invoke();
        return true;
    }

    public bool DeleteCustomCollection(string name)
    {
        var clean = name.Trim();
        if (string.IsNullOrWhiteSpace(clean) || IsSystemCollection(clean)) return false;

        lock (_lock)
        {
            var removed = _customCollections.RemoveAll(c => c.Equals(clean, StringComparison.OrdinalIgnoreCase)) > 0;
            if (!removed) return false;
            foreach (var e in _entries.Values)
            {
                if (e.Collection.Equals(clean, StringComparison.OrdinalIgnoreCase))
                {
                    e.Collection = "Favorites";
                    e.IsFavorite = true;
                }
            }
            Save();
        }
        MyListUpdated?.Invoke();
        return true;
    }

    public int ClearCompletedItems(IEnumerable<string> completedMediaIds)
    {
        var removedList = new List<string>();
        lock (_lock)
        {
            foreach (var id in completedMediaIds)
            {
                if (_entries.Remove(id)) removedList.Add(id);
            }
            if (removedList.Count > 0) Save();
        }
        if (removedList.Count > 0)
        {
            MyListUpdated?.Invoke();
            LocalMyListMutated?.Invoke(Array.Empty<string>(), removedList, false);
        }
        return removedList.Count;
    }

    public int SetCollectionBatch(IEnumerable<string> mediaIds, string collectionName)
    {
        var clean = collectionName.Trim();
        var ids = mediaIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0 || string.IsNullOrWhiteSpace(clean) || clean.Equals("All", StringComparison.OrdinalIgnoreCase)) return 0;

        var updatedIds = new List<string>();
        lock (_lock)
        {
            if (!IsReservedCollectionName(clean) &&
                !_customCollections.Any(c => c.Equals(clean, StringComparison.OrdinalIgnoreCase)))
            {
                _customCollections.Add(clean);
            }

            foreach (var id in ids)
            {
                if (_entries.TryGetValue(id, out var entry))
                {
                    entry.Collection = clean;
                    if (clean.Equals("Favorites", StringComparison.OrdinalIgnoreCase))
                        entry.IsFavorite = true;
                    else if (clean.Equals("Watchlist", StringComparison.OrdinalIgnoreCase) ||
                             clean.Equals("Watch Later", StringComparison.OrdinalIgnoreCase))
                        entry.IsFavorite = false;
                    updatedIds.Add(id);
                }
            }
            if (updatedIds.Count > 0) Save();
        }
        if (updatedIds.Count > 0)
        {
            MyListUpdated?.Invoke();
            LocalMyListMutated?.Invoke(updatedIds, Array.Empty<string>(), false);
        }
        return updatedIds.Count;
    }

    public bool ToggleFavoriteBatch(IEnumerable<string> mediaIds)
    {
        var ids = mediaIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return false;

        bool targetFav;
        var changedIds = new List<string>();
        lock (_lock)
        {
            bool anyUnfav = ids.Any(id => _entries.TryGetValue(id, out var e) && !e.IsFavorite);
            targetFav = anyUnfav;
            foreach (var id in ids)
            {
                if (!_entries.TryGetValue(id, out var entry)) continue;
                entry.IsFavorite = targetFav;
                if (targetFav && (entry.Collection.Equals("Watchlist", StringComparison.OrdinalIgnoreCase) ||
                                  entry.Collection.Equals("Watch Later", StringComparison.OrdinalIgnoreCase)))
                {
                    entry.Collection = "Favorites";
                }
                else if (!targetFav && entry.Collection.Equals("Favorites", StringComparison.OrdinalIgnoreCase))
                {
                    entry.Collection = "Watchlist";
                }
                changedIds.Add(id);
            }
            if (changedIds.Count > 0) Save();
        }
        if (changedIds.Count > 0)
        {
            MyListUpdated?.Invoke();
            LocalMyListMutated?.Invoke(changedIds, Array.Empty<string>(), false);
        }
        return targetFav;
    }

    public int RemoveBatch(IEnumerable<string> mediaIds) => ClearCompletedItems(mediaIds);

    public void MergeFromCloud(IEnumerable<string> cloudIds)
    {
        ApplyCloudMyList(cloudIds, 0L, 0L, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));
    }

    public bool ApplyCloudMyList(
        IEnumerable<string> cloudIds,
        long cloudUpdatedAtMs,
        long effectiveClearedAtMs,
        IReadOnlyDictionary<string, long> deletedIds)
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var existingKey in _entries.Keys.ToList())
            {
                var entry = _entries[existingKey];
                bool cleared = effectiveClearedAtMs > 0 && entry.AddedAtUtcMs <= effectiveClearedAtMs;
                bool tombstoned = deletedIds.TryGetValue(existingKey, out var delTs) && delTs > entry.AddedAtUtcMs;
                if (cleared || tombstoned)
                {
                    _entries.Remove(existingKey);
                    changed = true;
                }
            }

            foreach (var id in cloudIds)
            {
                var clean = id.Trim();
                if (string.IsNullOrWhiteSpace(clean) || _entries.ContainsKey(clean)) continue;
                bool tombstoned = deletedIds.TryGetValue(clean, out var delTs) &&
                    (cloudUpdatedAtMs <= 0 || delTs >= cloudUpdatedAtMs);
                bool clearedAfterRemote = cloudUpdatedAtMs > 0 && effectiveClearedAtMs >= cloudUpdatedAtMs;
                if (tombstoned || clearedAfterRemote) continue;

                _entries[clean] = new MyListEntry
                {
                    MediaId = clean,
                    AddedAtUtcMs = cloudUpdatedAtMs > 0 ? cloudUpdatedAtMs : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    IsFavorite = true,
                    Collection = "Favorites"
                };
                changed = true;
            }
            if (changed) Save();
        }
        if (changed) MyListUpdated?.Invoke();
        return changed;
    }

    private sealed class MetaDto
    {
        public List<MyListEntry> Entries { get; set; } = new();
        public List<string> CustomCollections { get; set; } = new();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(MetaFile))
            {
                var dto = JsonSerializer.Deserialize<MetaDto>(File.ReadAllText(MetaFile));
                if (dto is not null)
                {
                    foreach (var e in dto.Entries.Where(x => !string.IsNullOrWhiteSpace(x.MediaId)))
                        _entries[e.MediaId] = e;
                    _customCollections = dto.CustomCollections
                        .Where(c => !string.IsNullOrWhiteSpace(c) && !IsSystemCollection(c))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
            }

            if (File.Exists(StoreFile))
            {
                var legacyIds = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StoreFile));
                if (legacyIds is not null)
                {
                    foreach (var id in legacyIds.Where(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        if (!_entries.ContainsKey(id))
                        {
                            _entries[id] = new MyListEntry { MediaId = id };
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("MyList", $"Corrupted watchlist store skipped: {ex.Message}");
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);

        var tmpLegacy = $"{StoreFile}.{Guid.NewGuid():N}.tmp";
        var tmpMeta = $"{MetaFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmpLegacy, JsonSerializer.Serialize(_entries.Keys.ToList()));
            File.Move(tmpLegacy, StoreFile, overwrite: true);

            var dto = new MetaDto
            {
                Entries = _entries.Values.ToList(),
                CustomCollections = _customCollections.ToList()
            };
            File.WriteAllText(tmpMeta, JsonSerializer.Serialize(dto));
            File.Move(tmpMeta, MetaFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("MyList", $"Watchlist save failed: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmpLegacy)) File.Delete(tmpLegacy); } catch { }
            try { if (File.Exists(tmpMeta)) File.Delete(tmpMeta); } catch { }
        }
    }
}
