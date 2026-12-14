using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using StreamHub.Windows.Core.Models;

namespace StreamHub.Windows.Data.User;

public sealed class WatchHistoryService : IDisposable
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "watch_history.json");

    private readonly object _lock = new();
    private readonly object _fileWriteLock = new();
    private readonly Timer _debounceSaveTimer;
    private Dictionary<string, PlaybackProgress> _history = new(StringComparer.OrdinalIgnoreCase);

    public event Action? HistoryUpdated;
    internal event Action<IReadOnlyCollection<string>, IReadOnlyCollection<string>, bool>? LocalHistoryMutated;

    public WatchHistoryService()
    {
        _debounceSaveTimer = new Timer(_ => WriteSnapshotToDisk(), null, Timeout.Infinite, Timeout.Infinite);
        Load();
    }

    public PlaybackProgress? GetProgress(string mediaId)
    {
        lock (_lock) return _history.TryGetValue(mediaId, out var p) ? CloneProgress(p) : null;
    }

    public IReadOnlyList<PlaybackProgress> GetAllRecent()
    {
        lock (_lock) return _history.Values.OrderByDescending(p => p.LastUpdated).Select(CloneProgress).ToList();
    }

    public void SaveProgress(
        PlaybackProgress progress,
        int? completedEpisodeIndex = null,
        int totalEpisodes = 0,
        bool isMovie = false,
        bool explicitRestartToZero = false)
    {
        lock (_lock)
        {
            _history.TryGetValue(progress.MediaId, out var existing);
            var mergedCompleted = existing?.CompletedEpisodeIndices is { Count: > 0 }
                ? new HashSet<int>(existing.CompletedEpisodeIndices)
                : new HashSet<int>();
            if (progress.CompletedEpisodeIndices is { Count: > 0 })
                mergedCompleted.UnionWith(progress.CompletedEpisodeIndices);

            long dur = progress.DurationMs > 0 ? progress.DurationMs : (existing?.DurationMs ?? 0);
            long pos = Math.Max(0, progress.PositionMs);

            bool completedThisItem = dur >= 30_000 && pos >= (long)(dur * 0.92);
            if (!explicitRestartToZero && completedThisItem && completedEpisodeIndex is >= 0)
                mergedCompleted.Add(completedEpisodeIndex.Value);
            else if (isMovie && !completedThisItem && !progress.IsCompleted && pos > 0)
                mergedCompleted.Clear();

            bool allEpsDone = totalEpisodes > 0 && Enumerable.Range(0, totalEpisodes).All(mergedCompleted.Contains);
            bool finalEpDone = !isMovie && totalEpisodes > 0 && completedThisItem && completedEpisodeIndex == (totalEpisodes - 1);
            bool rewatchingMovie = isMovie && !completedThisItem && !progress.IsCompleted && pos > 0;
            bool overallCompleted = !explicitRestartToZero && !rewatchingMovie &&
                (progress.IsCompleted || (isMovie && completedThisItem) || allEpsDone || finalEpDone ||
                 (!isMovie && (existing?.IsCompleted ?? false) && !completedThisItem && totalEpisodes <= 0));

            _history[progress.MediaId] = new PlaybackProgress
            {
                MediaId = progress.MediaId,
                EpisodeNumber = progress.EpisodeNumber,
                PositionMs = pos,
                DurationMs = dur,
                LastUpdated = progress.LastUpdated > 0 ? progress.LastUpdated : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Title = !string.IsNullOrWhiteSpace(progress.Title) ? progress.Title : (existing?.Title ?? string.Empty),
                PosterUrl = !string.IsNullOrWhiteSpace(progress.PosterUrl) ? progress.PosterUrl : (existing?.PosterUrl ?? string.Empty),
                BackdropUrl = !string.IsNullOrWhiteSpace(progress.BackdropUrl) ? progress.BackdropUrl : (existing?.BackdropUrl ?? string.Empty),
                MediaType = !string.IsNullOrWhiteSpace(progress.MediaType) ? progress.MediaType : (existing?.MediaType ?? string.Empty),
                EpisodeTitle = progress.EpisodeTitle ?? string.Empty,
                SeasonNumber = progress.SeasonNumber > 0 ? progress.SeasonNumber : (existing?.SeasonNumber ?? 1),
                IsCompleted = overallCompleted,
                CompletedEpisodeIndices = mergedCompleted
            };
            Save();
        }
        HistoryUpdated?.Invoke();
        LocalHistoryMutated?.Invoke([progress.MediaId], Array.Empty<string>(), false);
    }

    public void RestoreProgress(PlaybackProgress progress)
    {
        if (string.IsNullOrWhiteSpace(progress.MediaId)) return;
        lock (_lock)
        {
            _history[progress.MediaId] = CloneProgress(progress);
            Save();
        }
        HistoryUpdated?.Invoke();
        LocalHistoryMutated?.Invoke([progress.MediaId], Array.Empty<string>(), false);
    }

    public bool IsEpisodeWatched(string mediaId, int episodeIndex)
    {
        lock (_lock)
        {
            if (!_history.TryGetValue(mediaId, out var p)) return false;
            return p.IsCompleted || p.CompletedEpisodeIndices.Contains(episodeIndex);
        }
    }

    public void MarkEpisodeWatched(string mediaId, int episodeIndex, bool isWatched, MediaItem? media = null) =>
        MarkSeasonWatched(mediaId, [episodeIndex], isWatched, media);

    public void MarkSeasonWatched(string mediaId, IEnumerable<int> episodeIndices, bool isWatched, MediaItem? media = null)
    {
        var indices = episodeIndices.Distinct().ToList();
        if (string.IsNullOrWhiteSpace(mediaId) || indices.Count == 0) return;

        lock (_lock)
        {
            _history.TryGetValue(mediaId, out var existing);
            var set = existing?.CompletedEpisodeIndices.ToHashSet() ?? new HashSet<int>();
            foreach (var idx in indices)
            {
                if (isWatched) set.Add(idx);
                else set.Remove(idx);
            }

            int totalEps = media?.Episodes.Count ?? 0;
            bool allDone = totalEps > 0 && Enumerable.Range(0, totalEps).All(set.Contains);
            bool isCompleted = isWatched && (totalEps > 0 ? allDone : (existing?.IsCompleted ?? false));

            _history[mediaId] = new PlaybackProgress
            {
                MediaId = mediaId,
                EpisodeNumber = existing?.EpisodeNumber ?? 1,
                PositionMs = existing?.PositionMs ?? 0,
                DurationMs = existing?.DurationMs ?? 0,
                LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Title = !string.IsNullOrWhiteSpace(media?.Title) ? media!.Title : (existing?.Title ?? string.Empty),
                PosterUrl = !string.IsNullOrWhiteSpace(media?.PosterUrl) ? media!.PosterUrl : (existing?.PosterUrl ?? string.Empty),
                BackdropUrl = !string.IsNullOrWhiteSpace(media?.BannerUrl) ? media!.BannerUrl : (existing?.BackdropUrl ?? string.Empty),
                MediaType = !string.IsNullOrWhiteSpace(media?.Category) ? media!.Category : (existing?.MediaType ?? string.Empty),
                EpisodeTitle = existing?.EpisodeTitle ?? string.Empty,
                SeasonNumber = existing?.SeasonNumber ?? (media?.SeasonNumber > 0 ? media.SeasonNumber : 1),
                IsCompleted = isCompleted,
                CompletedEpisodeIndices = set
            };
            Save();
        }
        HistoryUpdated?.Invoke();
        LocalHistoryMutated?.Invoke([mediaId], Array.Empty<string>(), false);
    }

    public void MarkCompleted(MediaItem media, bool completed)
    {
        lock (_lock)
        {
            if (completed)
            {
                var epIndices = Enumerable.Range(0, Math.Max(1, media.Episodes.Count)).ToHashSet();
                var lastEpNum = media.Episodes.Count > 0 ? media.Episodes[^1].EpisodeNumber : 1;
                var lastEpTitle = media.Episodes.Count > 0 ? media.Episodes[^1].Title : string.Empty;
                _history.TryGetValue(media.Id, out var existing);
                _history[media.Id] = new PlaybackProgress
                {
                    MediaId = media.Id,
                    EpisodeNumber = existing?.EpisodeNumber ?? lastEpNum,
                    PositionMs = existing?.DurationMs > 0 ? existing.DurationMs : (existing?.PositionMs ?? 60_000),
                    DurationMs = existing?.DurationMs > 0 ? existing.DurationMs : 60_000,
                    LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Title = media.Title,
                    PosterUrl = media.PosterUrl,
                    BackdropUrl = media.BannerUrl,
                    MediaType = !string.IsNullOrWhiteSpace(media.Category) ? media.Category : media.Type,
                    EpisodeTitle = string.IsNullOrWhiteSpace(existing?.EpisodeTitle) ? lastEpTitle : existing.EpisodeTitle,
                    SeasonNumber = media.SeasonNumber > 0 ? media.SeasonNumber : 1,
                    IsCompleted = true,
                    CompletedEpisodeIndices = epIndices
                };
                Save();
            }
            else
            {
                _history.Remove(media.Id);
                Save();
            }
        }
        HistoryUpdated?.Invoke();
        LocalHistoryMutated?.Invoke(
            completed ? [media.Id] : Array.Empty<string>(),
            completed ? Array.Empty<string>() : [media.Id],
            false);
    }

    public static bool IsMediaCompleted(PlaybackProgress? progress, int totalEpisodes)
    {
        if (progress is null) return false;
        if (progress.IsCompleted) return true;
        if (totalEpisodes <= 1 && progress.DurationMs > 0 && progress.PositionMs >= progress.DurationMs * 0.92)
            return true;
        if (totalEpisodes > 0)
            return Enumerable.Range(0, totalEpisodes).All(i => progress.CompletedEpisodeIndices.Contains(i));
        return false;
    }

    public void RemoveProgress(string mediaId)
    {
        bool removed;
        lock (_lock)
        {
            removed = _history.Remove(mediaId);
            if (removed) Save();
        }
        if (removed)
        {
            HistoryUpdated?.Invoke();
            LocalHistoryMutated?.Invoke(Array.Empty<string>(), [mediaId], false);
        }
    }

    public int ClearActiveContinueWatching(IReadOnlyList<MediaItem> catalog)
    {
        var byId = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in catalog) byId.TryAdd(m.Id, m);

        var removedIds = new List<string>();
        lock (_lock)
        {
            var keys = _history.Keys.ToList();
            foreach (var key in keys)
            {
                var p = _history[key];
                var totalEps = byId.TryGetValue(key, out var media) ? media.Episodes.Count : 0;
                if (!IsMediaCompleted(p, totalEps))
                {
                    _history.Remove(key);
                    removedIds.Add(key);
                }
            }
            if (removedIds.Count > 0) Save();
        }
        if (removedIds.Count > 0)
        {
            HistoryUpdated?.Invoke();
            LocalHistoryMutated?.Invoke(Array.Empty<string>(), removedIds, false);
        }
        return removedIds.Count;
    }

    public int ClearCompleted(IReadOnlyList<MediaItem> catalog)
    {
        var byId = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in catalog) byId.TryAdd(m.Id, m);

        var removedIds = new List<string>();
        lock (_lock)
        {
            var keys = _history.Keys.ToList();
            foreach (var key in keys)
            {
                var p = _history[key];
                var totalEps = byId.TryGetValue(key, out var media) ? media.Episodes.Count : 0;
                if (IsMediaCompleted(p, totalEps))
                {
                    _history.Remove(key);
                    removedIds.Add(key);
                }
            }
            if (removedIds.Count > 0) Save();
        }
        if (removedIds.Count > 0)
        {
            HistoryUpdated?.Invoke();
            LocalHistoryMutated?.Invoke(Array.Empty<string>(), removedIds, false);
        }
        return removedIds.Count;
    }

    public int RemoveBatch(IEnumerable<string> mediaIds)
    {
        var removedIds = new List<string>();
        lock (_lock)
        {
            foreach (var id in mediaIds)
            {
                if (!string.IsNullOrWhiteSpace(id) && _history.Remove(id))
                    removedIds.Add(id);
            }
            if (removedIds.Count > 0) Save();
        }
        if (removedIds.Count > 0)
        {
            HistoryUpdated?.Invoke();
            LocalHistoryMutated?.Invoke(Array.Empty<string>(), removedIds, false);
        }
        return removedIds.Count;
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            _history.Clear();
            Save();
        }
        HistoryUpdated?.Invoke();
        LocalHistoryMutated?.Invoke(Array.Empty<string>(), Array.Empty<string>(), true);
    }

    public void MergeFromCloud(IEnumerable<PlaybackProgress> cloudEntries)
    {
        ApplyCloudHistory(cloudEntries, 0L, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));
    }

    public bool ApplyCloudHistory(
        IEnumerable<PlaybackProgress> cloudEntries,
        long effectiveClearedAtMs,
        IReadOnlyDictionary<string, long> deletedIds)
    {
        bool changed = false;
        lock (_lock)
        {
            foreach (var key in _history.Keys.ToList())
            {
                var existing = _history[key];
                bool cleared = effectiveClearedAtMs > 0 && existing.LastUpdated <= effectiveClearedAtMs;
                bool tombstoned = deletedIds.TryGetValue(key, out var delTs) && delTs > existing.LastUpdated;
                if (cleared || tombstoned)
                {
                    _history.Remove(key);
                    changed = true;
                }
            }

            foreach (var entry in cloudEntries)
            {
                if (string.IsNullOrWhiteSpace(entry.MediaId)) continue;
                bool cleared = effectiveClearedAtMs > 0 && entry.LastUpdated <= effectiveClearedAtMs;
                bool tombstoned = deletedIds.TryGetValue(entry.MediaId, out var delTs) && delTs > entry.LastUpdated;
                if (cleared || tombstoned) continue;

                if (!_history.TryGetValue(entry.MediaId, out var existing))
                {
                    _history[entry.MediaId] = CloneProgress(entry);
                    changed = true;
                    continue;
                }

                var unionCompleted = new HashSet<int>(existing.CompletedEpisodeIndices);
                bool completedExpanded = false;
                if (entry.CompletedEpisodeIndices.Count > 0)
                {
                    unionCompleted.UnionWith(entry.CompletedEpisodeIndices);
                    if (!unionCompleted.SetEquals(existing.CompletedEpisodeIndices))
                        completedExpanded = true;
                }

                var winner = entry.LastUpdated > existing.LastUpdated ? entry : existing;
                var updated = new PlaybackProgress
                {
                    MediaId = winner.MediaId,
                    EpisodeNumber = winner.EpisodeNumber,
                    PositionMs = winner.PositionMs,
                    DurationMs = winner.DurationMs > 0 ? winner.DurationMs : existing.DurationMs,
                    LastUpdated = Math.Max(entry.LastUpdated, existing.LastUpdated),
                    Title = !string.IsNullOrWhiteSpace(winner.Title) ? winner.Title : existing.Title,
                    PosterUrl = !string.IsNullOrWhiteSpace(winner.PosterUrl) ? winner.PosterUrl : existing.PosterUrl,
                    BackdropUrl = !string.IsNullOrWhiteSpace(winner.BackdropUrl) ? winner.BackdropUrl : existing.BackdropUrl,
                    MediaType = !string.IsNullOrWhiteSpace(winner.MediaType) ? winner.MediaType : existing.MediaType,
                    EpisodeTitle = !string.IsNullOrWhiteSpace(winner.EpisodeTitle) ? winner.EpisodeTitle : existing.EpisodeTitle,
                    SeasonNumber = winner.SeasonNumber > 0 ? winner.SeasonNumber : existing.SeasonNumber,
                    IsCompleted = existing.IsCompleted || entry.IsCompleted,
                    CompletedEpisodeIndices = unionCompleted
                };
                if (entry.LastUpdated > existing.LastUpdated || completedExpanded)
                {
                    _history[entry.MediaId] = updated;
                    changed = true;
                }
            }
            if (changed) Save();
        }
        if (changed) HistoryUpdated?.Invoke();
        return changed;
    }

    private static PlaybackProgress CloneProgress(PlaybackProgress p) => new()
    {
        MediaId = p.MediaId,
        EpisodeNumber = p.EpisodeNumber,
        PositionMs = p.PositionMs,
        DurationMs = p.DurationMs,
        LastUpdated = p.LastUpdated,
        Title = p.Title,
        PosterUrl = p.PosterUrl,
        BackdropUrl = p.BackdropUrl,
        MediaType = p.MediaType,
        EpisodeTitle = p.EpisodeTitle,
        SeasonNumber = p.SeasonNumber,
        IsCompleted = p.IsCompleted,
        CompletedEpisodeIndices = new HashSet<int>(p.CompletedEpisodeIndices)
    };

    private void Load()
    {
        try
        {
            if (!File.Exists(StoreFile)) return;
            var list = JsonSerializer.Deserialize<List<PlaybackProgress>>(File.ReadAllText(StoreFile));
            if (list is not null)
            {
                _history = list
                    .Where(p => !string.IsNullOrWhiteSpace(p.MediaId))
                    .GroupBy(p => p.MediaId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LastUpdated).First(), StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("WatchHistory", $"Corrupted store skipped: {ex.Message}");
        }
    }

    private volatile bool _disposed;

    private void Save()
    {
        if (_disposed) return;
        try { _debounceSaveTimer.Change(300, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    public void FlushPendingSave()
    {
        if (_disposed) return;
        try { _debounceSaveTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch (ObjectDisposedException) { }
        WriteSnapshotToDisk();
    }

    private void WriteSnapshotToDisk()
    {
        List<PlaybackProgress> snapshot;
        lock (_lock)
            snapshot = _history.Values.Select(CloneProgress).ToList();

        lock (_fileWriteLock)
        {
            var tmp = $"{StoreFile}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
                File.Move(tmp, StoreFile, overwrite: true);
            }
            catch (Exception ex)
            {
                Core.Diagnostics.SecureLogger.Warn("WatchHistory", $"Save failed: {ex.Message}");
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        FlushPendingSave();
        _disposed = true;
        try { _debounceSaveTimer.Dispose(); } catch { }
    }
}
