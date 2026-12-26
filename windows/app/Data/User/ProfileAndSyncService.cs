using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Core.Security;
using StreamHub.Windows.Data.Api;

namespace StreamHub.Windows.Data.User;

/// <summary>
/// Manages synced User Profile, My List, and Watch History continuity between Phone &amp; PC.
/// </summary>
public sealed class ProfileAndSyncService : IDisposable
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "profile_sync.json");

    private static readonly string MetaFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "profile_sync_meta.json");

    private static readonly string StatsFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "user_stats_sync.json");

    public SyncedUserStats CurrentStats { get; private set; } = new();

    private sealed class ProfileSyncMeta
    {
        public long ProfileUpdatedAt { get; set; }
        public long MyListUpdatedAt { get; set; }
        public long WatchHistoryUpdatedAt { get; set; }
        public long RecentSearchesUpdatedAt { get; set; }
        public long MyListClearedAt { get; set; }
        public long WatchHistoryClearedAt { get; set; }
        public Dictionary<string, long> DeletedMyListIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, long> DeletedHistoryIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly object _lock = new();
    private readonly System.Threading.SemaphoreSlim _syncOpGate = new(1, 1);
    private readonly System.Threading.Timer _debouncedPushTimer;
    private readonly PairingAndSyncClient _client;
    private readonly AccessGateService _accessGate;
    private readonly MyListService _myList;
    private readonly WatchHistoryService _history;
    private readonly StorageAndPrefsService _storage;

    private ProfileSyncMeta _meta = new();
    private int _applyRemoteDepth;
    private int _lockEpoch;
    private volatile bool _syncDirty;
    private volatile bool _disposed;
    private long _mutationSeq;
    private long _lastSyncedPayloadUtcMs;
    private long _lastPullUtcMs;

    public SyncedUserProfile CurrentProfile { get; private set; } = new();
    public event Action? ProfileUpdated;

    public ProfileAndSyncService(
        PairingAndSyncClient client,
        AccessGateService accessGate,
        MyListService myList,
        WatchHistoryService history,
        StorageAndPrefsService storage)
    {
        _client = client;
        _accessGate = accessGate;
        _myList = myList;
        _history = history;
        _storage = storage;
        _debouncedPushTimer = new System.Threading.Timer(
            _ => _ = PushSnapshotAsync(),
            null,
            System.Threading.Timeout.Infinite,
            System.Threading.Timeout.Infinite);
        Load();
        LoadMeta();
        LoadStats();

        _myList.LocalMyListMutated += OnLocalMyListMutated;
        _history.LocalHistoryMutated += OnLocalHistoryMutated;
        _storage.LocalRecentSearchesMutated += OnLocalRecentSearchesMutated;
        _accessGate.UnlockStateChanged += OnUnlockStateChanged;
    }

    private void OnUnlockStateChanged(bool unlocked)
    {
        if (!unlocked) ResetSyncStateOnLock();
    }

    public void ResetSyncStateOnLock()
    {
        if (_disposed) return;
        try { _debouncedPushTimer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite); } catch { }
        _syncDirty = false;
        _lastSyncedPayloadUtcMs = 0;
        lock (_lock)
        {
            System.Threading.Interlocked.Increment(ref _lockEpoch);
            _meta = new ProfileSyncMeta();
            try
            {
                if (File.Exists(MetaFile)) File.Delete(MetaFile);
            }
            catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _myList.LocalMyListMutated -= OnLocalMyListMutated;
        _history.LocalHistoryMutated -= OnLocalHistoryMutated;
        _storage.LocalRecentSearchesMutated -= OnLocalRecentSearchesMutated;
        _accessGate.UnlockStateChanged -= OnUnlockStateChanged;
        try { _debouncedPushTimer.Dispose(); } catch { }
    }

    public static readonly IReadOnlyList<PresetAvatarInfo> PresetAvatars =
    [
        new(0, "Cyber Samurai", "Cyber", "#E50914", "#4A0D12", "\uE7C1", "avatar_cyber_samurai.png"),
        new(1, "Neon Phantom", "Cyber", "#A855F7", "#2B1147", "\uE77B", "avatar_neon_phantom.png"),
        new(2, "Cosmic Voyager", "Sci-Fi", "#38BDF8", "#0F2B47", "\uE709", "avatar_cosmic_voyager.png"),
        new(3, "Mecha Titan", "Cyber", "#F59E0B", "#3F290A", "\uE964", "avatar_mecha_titan.png"),
        new(4, "Noir Detective", "Cinema", "#2DD4BF", "#0D2F2C", "\uE721", "avatar_noir_detective.png"),
        new(5, "Film Director", "Cinema", "#EC4899", "#42112B", "\uE714", "avatar_film_director.png"),
        new(6, "Retro Cinephile", "Cinema", "#38BDF8", "#102D3E", "\uE8B2", "avatar_retro_cinephile.png"),
        new(7, "Golden Maestro", "Classic", "#EAB308", "#3B2E08", "\uE734", "avatar_golden_maestro.png"),
        new(8, "Shadow Shinobi", "Mythic", "#F43F5E", "#3F0D18", "\uE8D7", "avatar_shadow_shinobi.png"),
        new(9, "Solar Valkyrie", "Mythic", "#FB923C", "#42210C", "\uE706", "avatar_solar_valkyrie.png"),
        new(10, "Arcane Sorcerer", "Fantasy", "#8B5CF6", "#27184A", "\uE735", "avatar_arcane_sorcerer.png"),
        new(11, "Frost Viking", "Mythic", "#60A5FA", "#122645", "\uE7E3", "avatar_frost_viking.png"),
        new(12, "Urban Wolf", "Creatures", "#94A3B8", "#1E293B", "\uE946", "avatar_urban_wolf.png"),
        new(13, "Kitsune Fox", "Creatures", "#F97316", "#431D08", "\uE95E", "avatar_kitsune_fox.png"),
        new(14, "Midnight Owl", "Creatures", "#6366F1", "#1B1D4A", "\uE708", "avatar_midnight_owl.png"),
        new(15, "Mecha Panther", "Creatures", "#14B8A6", "#0D2E2B", "\uE7B5", "avatar_mecha_panther.png"),
        new(16, "Chill Panda", "Creatures", "#22C55E", "#0C331C", "\uE890", "avatar_chill_panda.png"),
        new(17, "Stellar Idol", "Anime", "#F472B6", "#451531", "\uEB51", "avatar_stellar_idol.png"),
        new(18, "Crimson Rebel", "Anime", "#EF4444", "#450D0D", "\uE945", "avatar_crimson_rebel.png"),
        new(19, "Lo-Fi Dreamer", "Chill", "#34D399", "#0D3528", "\uE8D6", "avatar_lofi_dreamer.png"),
    ];

    public PresetAvatarInfo GetCurrentPreset()
    {
        var idx = Math.Clamp(CurrentProfile.AvatarPresetIndex, 0, PresetAvatars.Count - 1);
        return PresetAvatars[idx];
    }

    public void UpdateLocalProfile(
        string customName,
        string customTagline,
        int presetIndex,
        string? avatarUri = null,
        string? backgroundUri = null)
    {
        lock (_lock)
        {
            var memberId = string.IsNullOrWhiteSpace(CurrentProfile.MemberId)
                ? $"SH-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"
                : CurrentProfile.MemberId;
            CurrentProfile = new SyncedUserProfile
            {
                CustomName = customName.Trim(),
                CustomTagline = customTagline.Trim(),
                AvatarPresetIndex = Math.Clamp(presetIndex, 0, PresetAvatars.Count - 1),
                MemberId = memberId,
                AvatarUri = avatarUri is null ? CurrentProfile.AvatarUri : avatarUri.Trim(),
                BackgroundUri = backgroundUri is null ? CurrentProfile.BackgroundUri : backgroundUri.Trim()
            };
            _meta.ProfileUpdatedAt = NextTimestamp(_meta.ProfileUpdatedAt);
            Save();
            SaveMeta();
            _syncDirty = true;
            System.Threading.Interlocked.Increment(ref _mutationSeq);
        }
        ProfileUpdated?.Invoke();
        _ = PushSnapshotAsync();
    }

    private static long NextTimestamp(long existing) =>
        Math.Max(existing + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    private void ScheduleDebouncedPush(int delayMs)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_accessGate.SyncId)) return;
        try { _debouncedPushTimer.Change(Math.Max(50, delayMs), System.Threading.Timeout.Infinite); } catch { }
    }

    private void OnLocalMyListMutated(IReadOnlyCollection<string> upsertedIds, IReadOnlyCollection<string> removedIds, bool clearedAll)
    {
        if (System.Threading.Volatile.Read(ref _applyRemoteDepth) > 0) return;
        lock (_lock)
        {
            var ts = NextTimestamp(_meta.MyListUpdatedAt);
            _meta.MyListUpdatedAt = ts;
            if (clearedAll)
            {
                _meta.MyListClearedAt = ts;
                _meta.DeletedMyListIds.Clear();
            }
            else
            {
                foreach (var id in upsertedIds) _meta.DeletedMyListIds.Remove(id);
                foreach (var id in removedIds) _meta.DeletedMyListIds[id] = ts;
                PruneTombstones(_meta.DeletedMyListIds, _meta.MyListClearedAt);
            }
            SaveMeta();
        }
        System.Threading.Interlocked.Increment(ref _mutationSeq);
        _syncDirty = true;
        ScheduleDebouncedPush(50);
    }

    private void OnLocalHistoryMutated(IReadOnlyCollection<string> upsertedIds, IReadOnlyCollection<string> removedIds, bool clearedAll)
    {
        if (System.Threading.Volatile.Read(ref _applyRemoteDepth) > 0) return;
        lock (_lock)
        {
            var ts = NextTimestamp(_meta.WatchHistoryUpdatedAt);
            _meta.WatchHistoryUpdatedAt = ts;
            if (clearedAll)
            {
                _meta.WatchHistoryClearedAt = ts;
                _meta.DeletedHistoryIds.Clear();
            }
            else
            {
                foreach (var id in upsertedIds) _meta.DeletedHistoryIds.Remove(id);
                foreach (var id in removedIds) _meta.DeletedHistoryIds[id] = ts;
                PruneTombstones(_meta.DeletedHistoryIds, _meta.WatchHistoryClearedAt);
            }
            SaveMeta();
        }
        System.Threading.Interlocked.Increment(ref _mutationSeq);
        _syncDirty = true;
        bool immediate = clearedAll || removedIds.Count > 0;
        ScheduleDebouncedPush(immediate ? 50 : 3500);
    }

    private void OnLocalRecentSearchesMutated()
    {
        if (System.Threading.Volatile.Read(ref _applyRemoteDepth) > 0) return;
        lock (_lock)
        {
            _meta.RecentSearchesUpdatedAt = NextTimestamp(_meta.RecentSearchesUpdatedAt);
            SaveMeta();
        }
        System.Threading.Interlocked.Increment(ref _mutationSeq);
        _syncDirty = true;
        ScheduleDebouncedPush(50);
    }

    public string ExportFullBackupJson()
    {
        var bundle = new Dictionary<string, object?>
        {
            ["formatVersion"] = 2,
            ["platform"] = "WINDOWS",
            ["exportedAtUtcMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["profile"] = CurrentProfile,
            ["myListIds"] = _myList.GetAllIds().ToList(),
            ["myListEntries"] = _myList.GetAllEntries().ToList(),
            ["customCollections"] = _myList.GetCustomCollections().ToList(),
            ["watchHistory"] = _history.GetAllRecent().ToList(),
            ["recentSearches"] = _storage.RecentSearches.ToList(),
            ["windowsPrefs"] = _storage.ExportPrefsElement()
        };
        return JsonSerializer.Serialize(bundle, new JsonSerializerOptions { WriteIndented = true });
    }

    public int RestoreFullBackupJson(string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json ?? string.Empty) > 5 * 1024 * 1024)
            throw new InvalidOperationException("Backup file is too large (max 5 MB).");
        using var doc = JsonDocument.Parse(json!);
        var root = doc.RootElement;
        int imported = 0;

        System.Threading.Interlocked.Increment(ref _applyRemoteDepth);
        try
        {
            // Support Android v2 AppBackupPayload OR Windows CloudSyncPayload v1/v2
            var profileEl = root.TryGetProperty("profile", out var p1) ? p1 :
                (root.TryGetProperty("userProfile", out var p2) ? p2 : default);
            if (profileEl.ValueKind == JsonValueKind.Object)
            {
                var prof = profileEl.Deserialize<SyncedUserProfile>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (prof is not null)
                {
                    MergeIncomingProfile(prof, allowLocalPath: false);
                    imported++;
                }
            }

            if (root.TryGetProperty("customCollections", out var colEl) && colEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in colEl.EnumerateArray())
                {
                    var name = c.GetString();
                    if (!string.IsNullOrWhiteSpace(name)) _myList.AddCustomCollection(name);
                }
            }

            if (root.TryGetProperty("myListEntries", out var entriesEl) && entriesEl.ValueKind == JsonValueKind.Array)
            {
                var entries = entriesEl.Deserialize<List<MyListEntry>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
                foreach (var e in entries)
                {
                    if (string.IsNullOrWhiteSpace(e.MediaId)) continue;
                    _myList.SetCollection(e.MediaId, e.Collection, e.IsFavorite);
                    imported++;
                }
            }
            else if (root.TryGetProperty("myListIds", out var idsEl) && idsEl.ValueKind == JsonValueKind.Array)
            {
                var ids = idsEl.Deserialize<List<string>>() ?? [];
                _myList.MergeFromCloud(ids);
                imported += ids.Count;
            }
            else if (root.TryGetProperty("watchlist", out var wlEl) && wlEl.ValueKind == JsonValueKind.Array)
            {
                var legacyIds = new List<string>();
                foreach (var x in wlEl.EnumerateArray())
                {
                    if (x.ValueKind == JsonValueKind.String)
                    {
                        var s = x.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) legacyIds.Add(s);
                    }
                    else if (x.ValueKind == JsonValueKind.Object)
                    {
                        var mediaId = x.TryGetProperty("mediaId", out var mId) ? mId.GetString() : null;
                        if (string.IsNullOrWhiteSpace(mediaId)) continue;
                        var col = x.TryGetProperty("collection", out var cProp) ? (cProp.GetString() ?? "Favorites") : "Favorites";
                        bool fav = !x.TryGetProperty("isFavorite", out var fProp) || fProp.ValueKind != JsonValueKind.False;
                        _myList.SetCollection(mediaId, col, fav);
                        imported++;
                    }
                }
                if (legacyIds.Count > 0)
                {
                    _myList.MergeFromCloud(legacyIds);
                    imported += legacyIds.Count;
                }
            }

            if (root.TryGetProperty("watchHistory", out var histEl) && histEl.ValueKind == JsonValueKind.Array)
            {
                var hist = histEl.Deserialize<List<PlaybackProgress>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
                bool isAndroidBackup = root.TryGetProperty("header", out _);
                string platformHint = root.TryGetProperty("sourcePlatform", out var spEl) && spEl.ValueKind == JsonValueKind.String
                    ? (spEl.GetString() ?? string.Empty)
                    : (isAndroidBackup ? "ANDROID" : "WINDOWS");
                var reconciled = hist.Select(h => ReconcileIncomingProgress(h, platformHint)).ToList();
                _history.MergeFromCloud(reconciled);
                imported += reconciled.Count;
            }

            var searchEl = root.TryGetProperty("recentSearches", out var s1) ? s1 :
                (root.TryGetProperty("searchHistory", out var s2) ? s2 : default);
            if (searchEl.ValueKind == JsonValueKind.Array)
            {
                var terms = searchEl.Deserialize<List<string>>() ?? [];
                _storage.MergeRecentSearches(terms);
                imported += terms.Count;
            }

            if (root.TryGetProperty("windowsPrefs", out var prefsEl) && prefsEl.ValueKind == JsonValueKind.Object)
            {
                if (_storage.ImportPrefsElement(prefsEl)) imported++;
            }
        }
        finally
        {
            System.Threading.Interlocked.Decrement(ref _applyRemoteDepth);
        }

        lock (_lock)
        {
            _meta.ProfileUpdatedAt = NextTimestamp(_meta.ProfileUpdatedAt);
            _meta.MyListUpdatedAt = NextTimestamp(_meta.MyListUpdatedAt);
            _meta.WatchHistoryUpdatedAt = NextTimestamp(_meta.WatchHistoryUpdatedAt);
            _meta.RecentSearchesUpdatedAt = NextTimestamp(_meta.RecentSearchesUpdatedAt);
            SaveMeta();
            System.Threading.Interlocked.Increment(ref _mutationSeq);
            _syncDirty = true;
        }
        ProfileUpdated?.Invoke();
        _ = PushSnapshotAsync();
        return imported;
    }

    public void ApplyIncomingSync(CloudSyncPayload? payload)
    {
        if (payload is null) return;

        int startEpoch = System.Threading.Volatile.Read(ref _lockEpoch);
        bool shouldPushBack = false;
        System.Threading.Interlocked.Increment(ref _applyRemoteDepth);
        try
        {
            long effListCleared;
            Dictionary<string, long> mergedListDeletes;
            long listUpdatedAt;
            long effHistCleared;
            Dictionary<string, long> mergedHistDeletes;
            bool allowProfileBlankOverwrite = false;
            bool applyProfile = false;
            bool replaceSearches = false;
            bool mergeLegacySearches = false;
            bool metaChanged = false;

            ProfileSyncMeta pendingMeta;
            lock (_lock)
            {
                pendingMeta = new ProfileSyncMeta
                {
                    ProfileUpdatedAt = _meta.ProfileUpdatedAt,
                    MyListUpdatedAt = _meta.MyListUpdatedAt,
                    WatchHistoryUpdatedAt = _meta.WatchHistoryUpdatedAt,
                    RecentSearchesUpdatedAt = _meta.RecentSearchesUpdatedAt,
                    MyListClearedAt = _meta.MyListClearedAt,
                    WatchHistoryClearedAt = _meta.WatchHistoryClearedAt,
                    DeletedMyListIds = new Dictionary<string, long>(_meta.DeletedMyListIds, StringComparer.OrdinalIgnoreCase),
                    DeletedHistoryIds = new Dictionary<string, long>(_meta.DeletedHistoryIds, StringComparer.OrdinalIgnoreCase)
                };

                // 1. Profile LWW
                if (payload.Profile is not null)
                {
                    if (payload.ProfileUpdatedAt > pendingMeta.ProfileUpdatedAt ||
                        (payload.ProfileUpdatedAt == 0 && pendingMeta.ProfileUpdatedAt == 0))
                    {
                        applyProfile = true;
                        allowProfileBlankOverwrite = payload.ProfileUpdatedAt > pendingMeta.ProfileUpdatedAt;
                        if (payload.ProfileUpdatedAt > pendingMeta.ProfileUpdatedAt)
                        {
                            pendingMeta.ProfileUpdatedAt = payload.ProfileUpdatedAt;
                            metaChanged = true;
                        }
                    }
                    else if (pendingMeta.ProfileUpdatedAt > payload.ProfileUpdatedAt)
                    {
                        shouldPushBack = true;
                    }
                }

                // 2. RecentSearches LWW (supports clearing all searches -> [])
                if (payload.RecentSearchesUpdatedAt > pendingMeta.RecentSearchesUpdatedAt)
                {
                    replaceSearches = true;
                    pendingMeta.RecentSearchesUpdatedAt = payload.RecentSearchesUpdatedAt;
                    metaChanged = true;
                }
                else if (pendingMeta.RecentSearchesUpdatedAt > payload.RecentSearchesUpdatedAt)
                {
                    shouldPushBack = true;
                }
                else if (payload.RecentSearchesUpdatedAt == 0 && pendingMeta.RecentSearchesUpdatedAt == 0 && payload.RecentSearches.Count > 0)
                {
                    mergeLegacySearches = true;
                }

                // 3. MyList CRDT LWW-Element-Set + Clear watermark
                long localListClearedBefore = pendingMeta.MyListClearedAt;
                effListCleared = Math.Max(pendingMeta.MyListClearedAt, payload.MyListClearedAt);
                mergedListDeletes = MergeTombstones(pendingMeta.DeletedMyListIds, payload.DeletedMyListIds, effListCleared);
                if (effListCleared != pendingMeta.MyListClearedAt ||
                    !TombstonesEqual(mergedListDeletes, pendingMeta.DeletedMyListIds))
                {
                    pendingMeta.MyListClearedAt = effListCleared;
                    pendingMeta.DeletedMyListIds = mergedListDeletes;
                    metaChanged = true;
                }
                if (payload.MyListUpdatedAt > pendingMeta.MyListUpdatedAt)
                {
                    pendingMeta.MyListUpdatedAt = payload.MyListUpdatedAt;
                    metaChanged = true;
                }
                else if (pendingMeta.MyListUpdatedAt > payload.MyListUpdatedAt)
                {
                    shouldPushBack = true;
                }
                if (localListClearedBefore > payload.MyListClearedAt ||
                    HasExtraTombstones(mergedListDeletes, payload.DeletedMyListIds))
                {
                    shouldPushBack = true;
                }
                listUpdatedAt = payload.MyListUpdatedAt;

                // 4. WatchHistory CRDT LWW-Element-Set + Clear watermark
                long localHistClearedBefore = pendingMeta.WatchHistoryClearedAt;
                effHistCleared = Math.Max(pendingMeta.WatchHistoryClearedAt, payload.WatchHistoryClearedAt);
                mergedHistDeletes = MergeTombstones(pendingMeta.DeletedHistoryIds, payload.DeletedHistoryIds, effHistCleared);
                if (effHistCleared != pendingMeta.WatchHistoryClearedAt ||
                    !TombstonesEqual(mergedHistDeletes, pendingMeta.DeletedHistoryIds))
                {
                    pendingMeta.WatchHistoryClearedAt = effHistCleared;
                    pendingMeta.DeletedHistoryIds = mergedHistDeletes;
                    metaChanged = true;
                }
                if (payload.WatchHistoryUpdatedAt > pendingMeta.WatchHistoryUpdatedAt)
                {
                    pendingMeta.WatchHistoryUpdatedAt = payload.WatchHistoryUpdatedAt;
                    metaChanged = true;
                }
                else if (pendingMeta.WatchHistoryUpdatedAt > payload.WatchHistoryUpdatedAt)
                {
                    shouldPushBack = true;
                }
                if (localHistClearedBefore > payload.WatchHistoryClearedAt ||
                    HasExtraTombstones(mergedHistDeletes, payload.DeletedHistoryIds))
                {
                    shouldPushBack = true;
                }
            }

            if (applyProfile && payload.Profile is not null)
                MergeIncomingProfile(payload.Profile, allowProfileBlankOverwrite, allowLocalPath: false);

            if (payload.UserStats is not null)
            {
                if (CurrentStats.TotalWatchMs > payload.UserStats.TotalWatchMs ||
                    CurrentStats.AnimeWatchMs > payload.UserStats.AnimeWatchMs ||
                    CurrentStats.MovieWatchMs > payload.UserStats.MovieWatchMs ||
                    CurrentStats.SeriesWatchMs > payload.UserStats.SeriesWatchMs ||
                    CurrentStats.StreakDays > payload.UserStats.StreakDays)
                {
                    shouldPushBack = true;
                }
                MergeIncomingStats(payload.UserStats);
            }

            _myList.ApplyCloudMyList(payload.MyListIds, listUpdatedAt, effListCleared, mergedListDeletes);

            _history.ApplyCloudHistory(
                payload.WatchHistory.Select(h => ReconcileIncomingProgress(h, payload.SourcePlatform)),
                effHistCleared,
                mergedHistDeletes);

            if (replaceSearches)
                _storage.ReplaceRecentSearches(payload.RecentSearches);
            else if (mergeLegacySearches)
                _storage.MergeRecentSearches(payload.RecentSearches);

            // Commit sync meta ONLY after all local applies succeed, unless locked meanwhile; merge monotonically so concurrent edits survive
            if (metaChanged && _accessGate.IsUnlocked && System.Threading.Volatile.Read(ref _lockEpoch) == startEpoch)
            {
                lock (_lock)
                {
                    if (_accessGate.IsUnlocked && System.Threading.Volatile.Read(ref _lockEpoch) == startEpoch)
                    {
                        _meta.ProfileUpdatedAt = Math.Max(_meta.ProfileUpdatedAt, pendingMeta.ProfileUpdatedAt);
                        _meta.MyListUpdatedAt = Math.Max(_meta.MyListUpdatedAt, pendingMeta.MyListUpdatedAt);
                        _meta.WatchHistoryUpdatedAt = Math.Max(_meta.WatchHistoryUpdatedAt, pendingMeta.WatchHistoryUpdatedAt);
                        _meta.RecentSearchesUpdatedAt = Math.Max(_meta.RecentSearchesUpdatedAt, pendingMeta.RecentSearchesUpdatedAt);
                        _meta.MyListClearedAt = Math.Max(_meta.MyListClearedAt, pendingMeta.MyListClearedAt);
                        _meta.WatchHistoryClearedAt = Math.Max(_meta.WatchHistoryClearedAt, pendingMeta.WatchHistoryClearedAt);
                        _meta.DeletedMyListIds = MergeTombstones(_meta.DeletedMyListIds, pendingMeta.DeletedMyListIds, _meta.MyListClearedAt);
                        _meta.DeletedHistoryIds = MergeTombstones(_meta.DeletedHistoryIds, pendingMeta.DeletedHistoryIds, _meta.WatchHistoryClearedAt);
                        SaveMeta();
                    }
                }
            }

            if (shouldPushBack)
            {
                System.Threading.Interlocked.Increment(ref _mutationSeq);
                _syncDirty = true;
            }

            ProfileUpdated?.Invoke();
        }
        finally
        {
            System.Threading.Interlocked.Decrement(ref _applyRemoteDepth);
        }
    }

    private void MergeIncomingProfile(SyncedUserProfile incoming, bool allowBlankOverwrite = false, bool allowLocalPath = false)
    {
        lock (_lock)
        {
            CurrentProfile = new SyncedUserProfile
            {
                CustomName = allowBlankOverwrite
                    ? incoming.CustomName
                    : (!string.IsNullOrWhiteSpace(incoming.CustomName) ? incoming.CustomName : CurrentProfile.CustomName),
                CustomTagline = allowBlankOverwrite
                    ? incoming.CustomTagline
                    : (!string.IsNullOrWhiteSpace(incoming.CustomTagline) ? incoming.CustomTagline : CurrentProfile.CustomTagline),
                AvatarPresetIndex = allowBlankOverwrite || incoming.AvatarPresetIndex >= 0 || string.IsNullOrWhiteSpace(CurrentProfile.CustomName)
                    ? Math.Clamp(incoming.AvatarPresetIndex, 0, PresetAvatars.Count - 1)
                    : CurrentProfile.AvatarPresetIndex,
                MemberId = !string.IsNullOrWhiteSpace(incoming.MemberId) ? incoming.MemberId : CurrentProfile.MemberId,
                // Clear local custom URI when remote explicitly overwrote profile with a preset (blank URI)
                AvatarUri = IsSafeAvatarOrBgUri(incoming.AvatarUri, allowLocalPath)
                    ? incoming.AvatarUri
                    : (allowBlankOverwrite && string.IsNullOrWhiteSpace(incoming.AvatarUri) ? string.Empty : CurrentProfile.AvatarUri),
                BackgroundUri = IsSafeAvatarOrBgUri(incoming.BackgroundUri, allowLocalPath)
                    ? incoming.BackgroundUri
                    : (allowBlankOverwrite && string.IsNullOrWhiteSpace(incoming.BackgroundUri) && !IsLocalFilePath(CurrentProfile.BackgroundUri)
                        ? string.Empty
                        : CurrentProfile.BackgroundUri)
            };
            Save();
        }
    }

    private static bool IsLocalFilePath(string? uri) =>
        !string.IsNullOrWhiteSpace(uri) &&
        !uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
        !uri.StartsWith("ms-appx://", StringComparison.OrdinalIgnoreCase) &&
        !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) &&
        Path.IsPathRooted(uri);

    private static bool IsSafeAvatarOrBgUri(string? uri, bool allowLocalPath = false)
    {
        if (string.IsNullOrWhiteSpace(uri)) return false;
        if (uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            uri.StartsWith("ms-appx://", StringComparison.OrdinalIgnoreCase))
            return true;
        if (uri.Length <= 49_152 &&
            (uri.StartsWith("data:image/jpeg;base64,", StringComparison.OrdinalIgnoreCase) ||
             uri.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase) ||
             uri.StartsWith("data:image/webp;base64,", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (!allowLocalPath) return false;
        if (uri.StartsWith(@"\\", StringComparison.Ordinal) ||
            (Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsUnc))
            return false;
        return Path.IsPathRooted(uri) && File.Exists(uri);
    }

    private static PlaybackProgress ReconcileIncomingProgress(PlaybackProgress p, string sourcePlatform = "")
    {
        bool fromAndroid = !sourcePlatform.Equals("WINDOWS", StringComparison.OrdinalIgnoreCase);
        var catalog = Core.AppServices.Current?.Catalog.Items;
        var media = catalog?.FirstOrDefault(i => i.Id.Equals(p.MediaId, StringComparison.OrdinalIgnoreCase));
        if (media is null)
        {
            if (!fromAndroid) return p;
            bool looksLikeMovie = p.MediaType.Contains("Movie", StringComparison.OrdinalIgnoreCase);
            if (looksLikeMovie) return p;
            return new PlaybackProgress
            {
                MediaId = p.MediaId,
                EpisodeNumber = Math.Max(1, p.EpisodeNumber + 1),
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
                CompletedEpisodeIndices = p.CompletedEpisodeIndices
            };
        }

        var ordered = Catalog.EpisodeOrderingService.NormalizeAndSort(media.Episodes);
        if (ordered.Count == 0) return p;

        // Reconcile Android 0-based episodeNumber index against Windows sorted EpisodeNumber
        int resolvedEpNum = p.EpisodeNumber;
        int titleIdx = !string.IsNullOrWhiteSpace(p.EpisodeTitle)
            ? ordered.FindIndex(e => e.Title.Equals(p.EpisodeTitle, StringComparison.OrdinalIgnoreCase))
            : -1;
        if (titleIdx >= 0)
        {
            resolvedEpNum = ordered[titleIdx].EpisodeNumber;
        }
        else if (fromAndroid && p.EpisodeNumber >= 0 && p.EpisodeNumber < ordered.Count)
        {
            resolvedEpNum = ordered[p.EpisodeNumber].EpisodeNumber;
        }
        else if (p.EpisodeNumber == 0 && ordered.Count >= 1)
        {
            resolvedEpNum = ordered[0].EpisodeNumber;
        }

        return new PlaybackProgress
        {
            MediaId = p.MediaId,
            EpisodeNumber = Math.Max(1, resolvedEpNum),
            PositionMs = p.PositionMs,
            DurationMs = p.DurationMs,
            LastUpdated = p.LastUpdated,
            Title = string.IsNullOrWhiteSpace(p.Title) ? media.Title : p.Title,
            PosterUrl = string.IsNullOrWhiteSpace(p.PosterUrl) ? media.PosterUrl : p.PosterUrl,
            BackdropUrl = string.IsNullOrWhiteSpace(p.BackdropUrl) ? media.BannerUrl : p.BackdropUrl,
            MediaType = !string.IsNullOrWhiteSpace(media.Category) ? media.Category : p.MediaType,
            EpisodeTitle = p.EpisodeTitle,
            SeasonNumber = p.SeasonNumber > 0 ? p.SeasonNumber : Math.Max(1, media.SeasonNumber),
            IsCompleted = p.IsCompleted,
            CompletedEpisodeIndices = p.CompletedEpisodeIndices
        };
    }

    public async Task PullAndMergeAsync(bool force = false)
    {
        var syncId = _accessGate.SyncId;
        if (string.IsNullOrWhiteSpace(syncId)) return;
        if (!force && (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _lastPullUtcMs) < 12_000)
            return;

        await _syncOpGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || !_accessGate.IsUnlocked) return;
            _lastPullUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var deviceId = WindowsDeviceIdentity.GetHashedDeviceId();
            var adminToken = Core.AppServices.Current?.AdminGate.GetValidAdminToken() ?? string.Empty;
            var (reachable, payload) = await _client.FetchCloudSyncStateAsync(syncId, deviceId, _accessGate.SyncToken, adminToken).ConfigureAwait(false);
            if (_disposed || !_accessGate.IsUnlocked) return;
            if (payload is null)
            {
                if (reachable && HasNonEmptyLocalSyncData())
                    _syncDirty = true;
            }
            else
            {
                ApplyIncomingSync(payload);
            }
            _lastSyncedPayloadUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (_syncDirty && _accessGate.IsUnlocked)
                await PushSnapshotCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _syncOpGate.Release();
        }
    }

    public async Task PushSnapshotAsync()
    {
        var syncId = _accessGate.SyncId;
        if (string.IsNullOrWhiteSpace(syncId)) return;

        await _syncOpGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await PushSnapshotCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _syncOpGate.Release();
        }
    }

    private async Task PushSnapshotCoreAsync()
    {
        if (_disposed) return;
        var syncId = _accessGate.SyncId;
        if (string.IsNullOrWhiteSpace(syncId)) return;
        try { _debouncedPushTimer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite); } catch { }

        SyncedUserProfile profileSnapshot;
        SyncedUserStats statsSnapshot;
        ProfileSyncMeta metaSnapshot;
        long pushedSeq;
        lock (_lock)
        {
            pushedSeq = System.Threading.Interlocked.Read(ref _mutationSeq);
            profileSnapshot = CurrentProfile;
            statsSnapshot = CurrentStats;
            metaSnapshot = new ProfileSyncMeta
            {
                ProfileUpdatedAt = _meta.ProfileUpdatedAt,
                MyListUpdatedAt = _meta.MyListUpdatedAt,
                WatchHistoryUpdatedAt = _meta.WatchHistoryUpdatedAt,
                RecentSearchesUpdatedAt = _meta.RecentSearchesUpdatedAt,
                MyListClearedAt = _meta.MyListClearedAt,
                WatchHistoryClearedAt = _meta.WatchHistoryClearedAt,
                DeletedMyListIds = new Dictionary<string, long>(_meta.DeletedMyListIds, StringComparer.OrdinalIgnoreCase),
                DeletedHistoryIds = new Dictionary<string, long>(_meta.DeletedHistoryIds, StringComparer.OrdinalIgnoreCase)
            };
        }

        var syncedProfile = await PrepareProfileForCloudAsync(profileSnapshot).ConfigureAwait(false);
        var historyItems = _history.GetAllRecent().Take(50).ToList();
        CloudSyncPayload BuildPayload(SyncedUserProfile prof, List<PlaybackProgress> hist) => new()
        {
            Profile = prof,
            UserStats = statsSnapshot,
            MyListIds = _myList.GetAllIds().ToList(),
            WatchHistory = hist,
            RecentSearches = _storage.RecentSearches.Take(12).ToList(),
            ProfileUpdatedAt = metaSnapshot.ProfileUpdatedAt,
            MyListUpdatedAt = metaSnapshot.MyListUpdatedAt,
            WatchHistoryUpdatedAt = metaSnapshot.WatchHistoryUpdatedAt,
            RecentSearchesUpdatedAt = metaSnapshot.RecentSearchesUpdatedAt,
            MyListClearedAt = metaSnapshot.MyListClearedAt,
            WatchHistoryClearedAt = metaSnapshot.WatchHistoryClearedAt,
            DeletedMyListIds = metaSnapshot.DeletedMyListIds,
            DeletedHistoryIds = metaSnapshot.DeletedHistoryIds
        };

        var payload = BuildPayload(syncedProfile, historyItems);

        int ByteCount(CloudSyncPayload p) =>
            System.Text.Encoding.UTF8.GetByteCount(System.Text.Json.JsonSerializer.Serialize(new { payload = p }));

        if (ByteCount(payload) > 124_000)
        {
            var trimmedHistory = historyItems.Count > 20 ? historyItems.Take(20).ToList() : historyItems;
            payload = BuildPayload(syncedProfile, trimmedHistory);
            if (ByteCount(payload) > 124_000)
            {
                var trimmedProfile = new SyncedUserProfile
                {
                    CustomName = syncedProfile.CustomName,
                    CustomTagline = syncedProfile.CustomTagline,
                    AvatarPresetIndex = syncedProfile.AvatarPresetIndex,
                    MemberId = syncedProfile.MemberId,
                    AvatarUri = syncedProfile.AvatarUri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ? string.Empty : syncedProfile.AvatarUri,
                    BackgroundUri = syncedProfile.BackgroundUri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase) ? string.Empty : syncedProfile.BackgroundUri
                };
                payload = BuildPayload(trimmedProfile, trimmedHistory);
            }
            if (ByteCount(payload) > 128_000)
            {
                Core.Diagnostics.SecureLogger.Warn("ProfileSync", "Cloud sync payload still exceeds 128 KB after trim; skipping push.");
                _syncDirty = false;
                return;
            }
        }
        var deviceId = WindowsDeviceIdentity.GetHashedDeviceId();
        var adminToken = Core.AppServices.Current?.AdminGate.GetValidAdminToken() ?? string.Empty;
        var (ok, permanentReject) = await _client.PushCloudSyncAsync(syncId, deviceId, payload, _accessGate.SyncToken, adminToken).ConfigureAwait(false);
        if (ok)
        {
            _lastSyncedPayloadUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            // Only clear dirty flag if no newer local mutation occurred while this push was in flight
            _syncDirty = _accessGate.IsUnlocked && System.Threading.Interlocked.Read(ref _mutationSeq) != pushedSeq;
        }
        else
        {
            _syncDirty = _accessGate.IsUnlocked && !permanentReject;
        }
    }

    private bool HasNonEmptyLocalSyncData()
    {
        return !string.IsNullOrWhiteSpace(CurrentProfile.CustomName) ||
               !string.IsNullOrWhiteSpace(CurrentProfile.CustomTagline) ||
               CurrentProfile.AvatarPresetIndex != 0 ||
               !string.IsNullOrWhiteSpace(CurrentProfile.AvatarUri) ||
               !string.IsNullOrWhiteSpace(CurrentProfile.BackgroundUri) ||
               _myList.GetAllIds().Count > 0 ||
               _history.GetAllRecent().Count > 0 ||
               _storage.RecentSearches.Count > 0 ||
               CurrentStats.TotalWatchMs > 0;
    }

    private static async Task<SyncedUserProfile> PrepareProfileForCloudAsync(SyncedUserProfile profile)
    {
        var avatar = await SanitizeUriForCloudAsync(profile.AvatarUri, encodeLocalFile: true).ConfigureAwait(false);
        var bg = await SanitizeUriForCloudAsync(profile.BackgroundUri, encodeLocalFile: false).ConfigureAwait(false);
        if (string.Equals(avatar, profile.AvatarUri, StringComparison.Ordinal) &&
            string.Equals(bg, profile.BackgroundUri, StringComparison.Ordinal))
        {
            return profile;
        }
        return new SyncedUserProfile
        {
            CustomName = profile.CustomName,
            CustomTagline = profile.CustomTagline,
            AvatarPresetIndex = profile.AvatarPresetIndex,
            MemberId = profile.MemberId,
            AvatarUri = avatar,
            BackgroundUri = bg
        };
    }

    private static async Task<string> SanitizeUriForCloudAsync(string uri, bool encodeLocalFile)
    {
        if (string.IsNullOrWhiteSpace(uri)) return string.Empty;
        if (uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return uri;
        if (uri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            return uri.Length <= 49_152 ? uri : string.Empty;
        if (encodeLocalFile && IsLocalFilePath(uri) && File.Exists(uri))
            return await TryEncodeThumbnailDataUriAsync(uri).ConfigureAwait(false);
        return string.Empty;
    }

    private static async Task<string> TryEncodeThumbnailDataUriAsync(string filePath)
    {
        try
        {
            await using var fileStream = File.OpenRead(filePath);
            using var randomStream = fileStream.AsRandomAccessStream();
            var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(randomStream).AsTask().ConfigureAwait(false);
            var transform = new global::Windows.Graphics.Imaging.BitmapTransform
            {
                ScaledWidth = 160,
                ScaledHeight = 160,
                InterpolationMode = global::Windows.Graphics.Imaging.BitmapInterpolationMode.Fant
            };
            var pixelData = await decoder.GetPixelDataAsync(
                global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                global::Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                transform,
                global::Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation,
                global::Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
            var pixels = pixelData.DetachPixelData();

            float quality = 0.78f;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                using var outMem = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
                var propSet = new global::Windows.Graphics.Imaging.BitmapPropertySet
                {
                    { "ImageQuality", new global::Windows.Graphics.Imaging.BitmapTypedValue(quality, global::Windows.Foundation.PropertyType.Single) }
                };
                var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                    global::Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, outMem, propSet).AsTask().ConfigureAwait(false);
                encoder.SetPixelData(
                    global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                    global::Windows.Graphics.Imaging.BitmapAlphaMode.Ignore,
                    160,
                    160,
                    96,
                    96,
                    pixels);
                await encoder.FlushAsync().AsTask().ConfigureAwait(false);
                if (outMem.Size <= 35_000 || attempt == 3)
                {
                    outMem.Seek(0);
                    using var netStream = outMem.AsStreamForRead();
                    using var ms = new MemoryStream();
                    await netStream.CopyToAsync(ms).ConfigureAwait(false);
                    var dataUri = "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
                    return dataUri.Length <= 49_152 ? dataUri : string.Empty;
                }
                quality = MathF.Max(0.28f, quality - 0.14f);
            }
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("ProfileSync", $"Avatar encode skipped: {ex.Message}");
        }
        return string.Empty;
    }

    private static Dictionary<string, long> MergeTombstones(
        IReadOnlyDictionary<string, long> local,
        IReadOnlyDictionary<string, long> remote,
        long clearedAtMs)
    {
        var merged = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in local)
        {
            if (kv.Value > clearedAtMs) merged[kv.Key] = kv.Value;
        }
        foreach (var kv in remote)
        {
            if (kv.Value > clearedAtMs && (!merged.TryGetValue(kv.Key, out var cur) || kv.Value > cur))
                merged[kv.Key] = kv.Value;
        }
        PruneTombstones(merged, clearedAtMs);
        return merged;
    }

    private static void PruneTombstones(Dictionary<string, long> dict, long clearedAtMs)
    {
        long cutoff = Math.Max(clearedAtMs, DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds());
        foreach (var k in dict.Where(kv => kv.Value <= cutoff).Select(kv => kv.Key).ToList())
            dict.Remove(k);

        if (dict.Count > 100)
        {
            foreach (var k in dict.OrderBy(kv => kv.Value).Take(dict.Count - 100).Select(kv => kv.Key).ToList())
                dict.Remove(k);
        }
    }

    private static bool TombstonesEqual(IReadOnlyDictionary<string, long> a, IReadOnlyDictionary<string, long> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

    private static bool HasExtraTombstones(IReadOnlyDictionary<string, long> local, IReadOnlyDictionary<string, long> remote) =>
        local.Any(kv => !remote.TryGetValue(kv.Key, out var v) || kv.Value > v);

    private void LoadMeta()
    {
        try
        {
            if (!File.Exists(MetaFile)) return;
            var meta = JsonSerializer.Deserialize<ProfileSyncMeta>(File.ReadAllText(MetaFile));
            if (meta is null) return;
            meta.DeletedMyListIds = new Dictionary<string, long>(meta.DeletedMyListIds ?? new(), StringComparer.OrdinalIgnoreCase);
            meta.DeletedHistoryIds = new Dictionary<string, long>(meta.DeletedHistoryIds ?? new(), StringComparer.OrdinalIgnoreCase);
            _meta = meta;
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("ProfileSync", $"Corrupted sync meta reset: {ex.Message}");
        }
    }

    private void SaveMeta()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(MetaFile)!);
        var tmp = $"{MetaFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(_meta));
            File.Move(tmp, MetaFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("ProfileSync", $"Failed saving sync meta: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    public void RecordWatchTime(long deltaMs, string? category)
    {
        if (deltaMs <= 0) return;
        var safeMs = Math.Min(deltaMs, 60_000L);
        var today = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var yesterday = DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var cat = (category ?? string.Empty).Trim().ToUpperInvariant();

        lock (_lock)
        {
            int streak = CurrentStats.StreakDays;
            if (!string.Equals(CurrentStats.LastWatchDate, today, StringComparison.Ordinal))
            {
                streak = string.IsNullOrWhiteSpace(CurrentStats.LastWatchDate)
                    ? 1
                    : (string.Equals(CurrentStats.LastWatchDate, yesterday, StringComparison.Ordinal) ? Math.Max(1, streak + 1) : 1);
            }
            CurrentStats = new SyncedUserStats
            {
                TotalWatchMs = CurrentStats.TotalWatchMs + safeMs,
                AnimeWatchMs = CurrentStats.AnimeWatchMs + (cat == "ANIME" ? safeMs : 0L),
                MovieWatchMs = CurrentStats.MovieWatchMs + (cat is "MOVIE" or "MOVIES" ? safeMs : 0L),
                SeriesWatchMs = CurrentStats.SeriesWatchMs + (cat is "SERIES" or "WEB_SERIES" or "TV" ? safeMs : 0L),
                StreakDays = Math.Max(1, streak),
                LastWatchDate = today
            };
            SaveStats();
        }
        System.Threading.Interlocked.Increment(ref _mutationSeq);
        _syncDirty = true;
        ScheduleDebouncedPush(2500);
    }

    private void MergeIncomingStats(SyncedUserStats incoming)
    {
        lock (_lock)
        {
            var nextTotal = Math.Max(CurrentStats.TotalWatchMs, incoming.TotalWatchMs);
            var nextAnime = Math.Max(CurrentStats.AnimeWatchMs, incoming.AnimeWatchMs);
            var nextMovie = Math.Max(CurrentStats.MovieWatchMs, incoming.MovieWatchMs);
            var nextSeries = Math.Max(CurrentStats.SeriesWatchMs, incoming.SeriesWatchMs);
            var nextDate = string.CompareOrdinal(incoming.LastWatchDate, CurrentStats.LastWatchDate) >= 0 && !string.IsNullOrWhiteSpace(incoming.LastWatchDate)
                ? incoming.LastWatchDate
                : CurrentStats.LastWatchDate;
            var nextStreak = string.Equals(nextDate, incoming.LastWatchDate, StringComparison.Ordinal)
                ? Math.Max(CurrentStats.StreakDays, incoming.StreakDays)
                : CurrentStats.StreakDays;

            if (nextTotal == CurrentStats.TotalWatchMs &&
                nextAnime == CurrentStats.AnimeWatchMs &&
                nextMovie == CurrentStats.MovieWatchMs &&
                nextSeries == CurrentStats.SeriesWatchMs &&
                nextStreak == CurrentStats.StreakDays &&
                string.Equals(nextDate, CurrentStats.LastWatchDate, StringComparison.Ordinal))
                return;

            CurrentStats = new SyncedUserStats
            {
                TotalWatchMs = nextTotal,
                AnimeWatchMs = nextAnime,
                MovieWatchMs = nextMovie,
                SeriesWatchMs = nextSeries,
                StreakDays = nextStreak,
                LastWatchDate = nextDate
            };
            SaveStats();
        }
    }

    private void LoadStats()
    {
        try
        {
            if (!File.Exists(StatsFile)) return;
            var s = JsonSerializer.Deserialize<SyncedUserStats>(File.ReadAllText(StatsFile));
            if (s is not null) CurrentStats = s;
        }
        catch { }
    }

    private void SaveStats()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatsFile)!);
        var tmp = $"{StatsFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(CurrentStats));
            File.Move(tmp, StatsFile, overwrite: true);
        }
        catch { }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StoreFile)) return;
            var profile = JsonSerializer.Deserialize<SyncedUserProfile>(File.ReadAllText(StoreFile));
            if (profile is not null) CurrentProfile = profile;
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("ProfileSync", $"Corrupted profile store reset: {ex.Message}");
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
        var tmp = $"{StoreFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(CurrentProfile));
            File.Move(tmp, StoreFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("ProfileSync", $"Failed saving profile: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
