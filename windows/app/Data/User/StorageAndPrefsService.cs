using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StreamHub.Windows.Data.User;

/// <summary>
/// Manages Windows storage/cache limits, custom download directory, playback track defaults, and recent searches.
/// </summary>
public sealed class StorageAndPrefsService : IDisposable
{
    private static readonly string StoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "windows_prefs.json");

    private static readonly string DefaultDownloadsDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "StreamHub");

    private readonly object _lock = new();
    private readonly System.Threading.Timer _debounceSaveTimer;
    private PrefsDto _prefs = new();

    public string DownloadDirectory { get { lock (_lock) return string.IsNullOrWhiteSpace(_prefs.DownloadDirectory) ? DefaultDownloadsDir : _prefs.DownloadDirectory; } }
    public int CacheLimitGb { get { lock (_lock) return _prefs.CacheLimitGb; } }
    public int CacheTtlHours { get { lock (_lock) return _prefs.CacheTtlHours; } }
    public string PreferredAudioLang { get { lock (_lock) return _prefs.PreferredAudioLang; } }
    public string PreferredSubtitleLang { get { lock (_lock) return _prefs.PreferredSubtitleLang; } }
    public bool HardwareDecodeEnabled { get { lock (_lock) return _prefs.HardwareDecodeEnabled; } }
    public bool AutoPlayNextEpisode { get { lock (_lock) return _prefs.AutoPlayNextEpisode; } }
    public int SkipIntroSeconds { get { lock (_lock) return _prefs.SkipIntroSeconds; } }
    public double DefaultPlaybackSpeed { get { lock (_lock) return _prefs.DefaultPlaybackSpeed; } }
    public int SubtitleFontSize { get { lock (_lock) return _prefs.SubtitleFontSize; } }
    public bool VolumeBoostEnabled { get { lock (_lock) return _prefs.VolumeBoostEnabled; } }
    public bool HoldTo2xEnabled { get { lock (_lock) return _prefs.HoldTo2xEnabled; } }
    public double HoldTo2xSpeed { get { lock (_lock) return _prefs.HoldTo2xSpeed; } }
    public bool PlayerHudOverlayEnabled { get { lock (_lock) return _prefs.PlayerHudOverlayEnabled; } }
    public bool NightShieldEnabled { get { lock (_lock) return _prefs.NightShieldEnabled; } }
    public string DismissedBroadcastId { get { lock (_lock) return _prefs.DismissedBroadcastId; } }
    public string AudioProfile { get { lock (_lock) return _prefs.AudioProfile; } }
    public int AudioDelayMs { get { lock (_lock) return _prefs.AudioDelayMs; } }
    public int PlayerVolume { get { lock (_lock) return _prefs.PlayerVolume; } }
    public bool SubtitleBold { get { lock (_lock) return _prefs.SubtitleBold; } }
    public bool SubtitleItalic { get { lock (_lock) return _prefs.SubtitleItalic; } }
    public string SubtitleAlign { get { lock (_lock) return _prefs.SubtitleAlign; } }
    public string SubtitleColor { get { lock (_lock) return _prefs.SubtitleColor; } }
    public int SubtitleBgOpacity { get { lock (_lock) return _prefs.SubtitleBgOpacity; } }
    public int SubtitleBottomPos { get { lock (_lock) return _prefs.SubtitleBottomPos; } }
    public int SubtitleDelayMs { get { lock (_lock) return _prefs.SubtitleDelayMs; } }
    public bool SubtitleForceCleanStyle { get { lock (_lock) return _prefs.SubtitleForceCleanStyle; } }
    public bool ShowHeroCarousel { get { lock (_lock) return _prefs.ShowHeroCarousel; } }
    public bool ShowContinueWatching { get { lock (_lock) return _prefs.ShowContinueWatching; } }
    public bool ShowTrendingShelf { get { lock (_lock) return _prefs.ShowTrendingShelf; } }
    public bool ShowRecentlyAdded { get { lock (_lock) return _prefs.ShowRecentlyAdded; } }
    public bool ShowCategoryShelves { get { lock (_lock) return _prefs.ShowCategoryShelves; } }
    public bool ShowMicroGenreShelves { get { lock (_lock) return _prefs.ShowMicroGenreShelves; } }
    public string SeekbarStyle { get { lock (_lock) return _prefs.SeekbarStyle; } }
    public string PosterLayoutMode { get { lock (_lock) return _prefs.PosterLayoutMode; } }
    public int CatalogGridColumns { get { lock (_lock) return _prefs.CatalogGridColumns; } }
    public string PosterSizeDensity { get { lock (_lock) return _prefs.PosterSizeDensity; } }
    public int HomeShelfRows { get { lock (_lock) return _prefs.HomeShelfRows; } }
    public string TabViscosityMode { get { lock (_lock) return _prefs.TabViscosityMode; } }
    public bool AutoPipEnabled { get { lock (_lock) return _prefs.AutoPipEnabled; } }
    public bool KeepAwakeWhenPaused { get { lock (_lock) return _prefs.KeepAwakeWhenPaused; } }
    public bool ContentWarningsEnabled { get { lock (_lock) return _prefs.ContentWarningsEnabled; } }
    public bool SmartPrewarmEnabled { get { lock (_lock) return _prefs.SmartPrewarmEnabled; } }
    public bool BingePrecacheEnabled { get { lock (_lock) return _prefs.BingePrecacheEnabled; } }
    public bool AmbientLightingEnabled { get { lock (_lock) return _prefs.AmbientLightingEnabled; } }
    public double AmbientIntensity { get { lock (_lock) return _prefs.AmbientIntensity; } }
    public string AmbientMoodId { get { lock (_lock) return _prefs.AmbientMoodId; } }
    public bool VolumeNormalizationEnabled { get { lock (_lock) return _prefs.VolumeNormalizationEnabled; } }
    public int PcArrowSeekSeconds { get { lock (_lock) return _prefs.PcArrowSeekSeconds; } }
    public string PcMouseWheelAction { get { lock (_lock) return _prefs.PcMouseWheelAction; } }
    public bool PcDoubleClickFullscreen { get { lock (_lock) return _prefs.PcDoubleClickFullscreen; } }
    public bool EpisodeAlertsEnabled { get { lock (_lock) return _prefs.EpisodeAlertsEnabled; } }
    public bool BroadcastAlertsEnabled { get { lock (_lock) return _prefs.BroadcastAlertsEnabled; } }
    public bool AutoResumeOnNetwork { get { lock (_lock) return _prefs.AutoResumeOnNetwork; } }
    public bool OverLanOrWifiOnly { get { lock (_lock) return _prefs.OverLanOrWifiOnly; } }
    public int DownloadTtlDays { get { lock (_lock) return _prefs.DownloadTtlDays; } }
    public bool KeepWatchedForInstantResume { get { lock (_lock) return _prefs.KeepWatchedForInstantResume; } }
    public IReadOnlyList<string> RecentSearches { get { lock (_lock) return _prefs.RecentSearches.ToList(); } }

    public Func<long>? AppDownloadsBytesProvider { get; set; }

    public static readonly int[] ValidCacheLimitGbs = [-1, 50, 20, 10, 5, 2];
    public static readonly int[] ValidCacheTtlHours = [1, 6, 12, 24, 72, 168, 336, 720, 1440];
    public static readonly int[] ValidTtlDays = [0, 1, 3, 7, 14, 30, 60, 90];

    public event Action? DownloadPolicyChanged;
    public event Action? AppearancePrefsChanged;
    public event Action? RecentSearchesUpdated;
    internal event Action? LocalRecentSearchesMutated;

    public StorageAndPrefsService()
    {
        _debounceSaveTimer = new System.Threading.Timer(_ => FlushPendingSave(), null, System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        Load();
    }

    public void SetDownloadDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        Directory.CreateDirectory(path);
        lock (_lock)
        {
            _prefs.DownloadDirectory = path;
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public void SetAutoResumeOnNetwork(bool enabled)
    {
        lock (_lock)
        {
            _prefs.AutoResumeOnNetwork = enabled;
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public void SetOverLanOrWifiOnly(bool enabled)
    {
        lock (_lock)
        {
            _prefs.OverLanOrWifiOnly = enabled;
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public void SetDownloadTtlDays(int days)
    {
        var safeDays = Array.IndexOf(ValidTtlDays, days) >= 0 ? days : 30;
        lock (_lock)
        {
            _prefs.DownloadTtlDays = safeDays;
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public static (string DriveLabel, long FreeBytes, long TotalBytes) GetDriveStats(string folderPath)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folderPath));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady)
                {
                    var vol = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel;
                    var letter = drive.Name.TrimEnd('\\');
                    return ($"{vol} ({letter})", drive.AvailableFreeSpace, drive.TotalSize);
                }
            }
        }
        catch { }
        return ("PC Drive", 0, 0);
    }

    public static List<Core.Models.DriveStorageOption> ListAvailableDrives()
    {
        var list = new List<Core.Models.DriveStorageOption>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (!d.IsReady) continue;
                if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                var vol = string.IsNullOrWhiteSpace(d.VolumeLabel)
                    ? (d.DriveType == DriveType.Removable ? "Removable Drive" : "Local Disk")
                    : d.VolumeLabel;
                var letter = d.Name.TrimEnd('\\');
                var suggested = Path.Combine(d.RootDirectory.FullName, "StreamHubDownloads");
                list.Add(new Core.Models.DriveStorageOption(
                    d.RootDirectory.FullName,
                    $"{vol} ({letter})",
                    suggested,
                    d.AvailableFreeSpace,
                    d.TotalSize));
            }
        }
        catch { }
        return list;
    }

    public void SetCacheLimitGb(int gb)
    {
        var safeGb = gb <= 0 ? -1 : (Array.IndexOf(ValidCacheLimitGbs, gb) >= 0 ? gb : Math.Clamp(gb, 2, 50));
        lock (_lock)
        {
            _prefs.CacheLimitGb = safeGb;
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public void SetKeepWatchedForInstantResume(bool enabled)
    {
        lock (_lock)
        {
            _prefs.KeepWatchedForInstantResume = enabled;
            Save();
        }
    }

    public void SetPlaybackDefaults(string audioLang, string subLang, bool hwDecode)
    {
        lock (_lock)
        {
            _prefs.PreferredAudioLang = audioLang;
            _prefs.PreferredSubtitleLang = subLang;
            _prefs.HardwareDecodeEnabled = hwDecode;
            Save();
        }
    }

    public void SetExtendedPlayerPrefs(bool autoNext, int skipSec, double defaultSpeed, int subFontSize, bool volBoost)
    {
        lock (_lock)
        {
            _prefs.AutoPlayNextEpisode = autoNext;
            _prefs.SkipIntroSeconds = Math.Clamp(skipSec, 15, 180);
            _prefs.DefaultPlaybackSpeed = Math.Clamp(defaultSpeed, 0.5, 2.5);
            _prefs.SubtitleFontSize = Math.Clamp(subFontSize, 24, 80);
            _prefs.VolumeBoostEnabled = volBoost;
            Save();
        }
    }

    public void SetHomeLayoutPrefs(bool showHero, bool showContinue, bool showTrending)
    {
        lock (_lock)
        {
            _prefs.ShowHeroCarousel = showHero;
            _prefs.ShowContinueWatching = showContinue;
            _prefs.ShowTrendingShelf = showTrending;
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public void SetCacheTtlHours(int hours)
    {
        lock (_lock)
        {
            _prefs.CacheTtlHours = Math.Clamp(hours, 1, 1440);
            Save();
        }
        DownloadPolicyChanged?.Invoke();
    }

    public void AddRecentSearch(string query)
    {
        var clean = query.Trim();
        if (clean.Length < 2) return;
        lock (_lock)
        {
            _prefs.RecentSearches.RemoveAll(s => s.Equals(clean, StringComparison.OrdinalIgnoreCase));
            _prefs.RecentSearches.Insert(0, clean);
            if (_prefs.RecentSearches.Count > 12) _prefs.RecentSearches.RemoveRange(12, _prefs.RecentSearches.Count - 12);
            Save();
        }
        RecentSearchesUpdated?.Invoke();
        LocalRecentSearchesMutated?.Invoke();
    }

    public void RemoveRecentSearch(string query)
    {
        bool changed;
        lock (_lock)
        {
            changed = _prefs.RecentSearches.RemoveAll(s => s.Equals(query, StringComparison.OrdinalIgnoreCase)) > 0;
            if (changed) Save();
        }
        if (changed)
        {
            RecentSearchesUpdated?.Invoke();
            LocalRecentSearchesMutated?.Invoke();
        }
    }

    public void MergeRecentSearches(IEnumerable<string> cloudQueries)
    {
        bool changed;
        lock (_lock)
        {
            var merged = cloudQueries
                .Where(q => !string.IsNullOrWhiteSpace(q))
                .Select(q => q.Trim())
                .Concat(_prefs.RecentSearches)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
            changed = !merged.SequenceEqual(_prefs.RecentSearches, StringComparer.OrdinalIgnoreCase);
            if (changed)
            {
                _prefs.RecentSearches = merged;
                Save();
            }
        }
        if (changed) RecentSearchesUpdated?.Invoke();
    }

    public void ReplaceRecentSearches(IEnumerable<string> cloudQueries)
    {
        var clean = cloudQueries
            .Where(q => !string.IsNullOrWhiteSpace(q))
            .Select(q => q.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
        bool changed;
        lock (_lock)
        {
            changed = !clean.SequenceEqual(_prefs.RecentSearches, StringComparer.OrdinalIgnoreCase);
            if (changed)
            {
                _prefs.RecentSearches = clean;
                Save();
            }
        }
        if (changed) RecentSearchesUpdated?.Invoke();
    }

    public void ClearRecentSearches()
    {
        bool hadItems;
        lock (_lock)
        {
            hadItems = _prefs.RecentSearches.Count > 0;
            _prefs.RecentSearches.Clear();
            Save();
        }
        if (hadItems)
        {
            RecentSearchesUpdated?.Invoke();
            LocalRecentSearchesMutated?.Invoke();
        }
    }

    public sealed record CachedVideoStreamEntry(
        string EntryDir,
        string HashKey,
        string Title,
        string Subtitle,
        string? PosterUrl,
        int ChunkCount,
        long CachedBytes,
        long TotalStreamBytes,
        DateTime LastWriteUtc,
        DateTime ExpiresAtUtc,
        bool IsActive);

    public IReadOnlyList<CachedVideoStreamEntry> ListCachedVideoStreams(IEnumerable<Core.Models.MediaItem> catalogItems)
    {
        var result = new List<CachedVideoStreamEntry>();
        try
        {
            if (!Directory.Exists(LocalVideoCacheDir)) return result;

            var urlMap = new Dictionary<string, (Core.Models.MediaItem Show, Core.Models.Episode Ep)>(StringComparer.OrdinalIgnoreCase);
            foreach (var show in catalogItems)
            {
                if (show.Episodes is null) continue;
                foreach (var ep in show.Episodes)
                {
                    if (!string.IsNullOrWhiteSpace(ep.StreamUrl))
                    {
                        urlMap.TryAdd(Player.Cache.LocalStreamCacheServer.ComputeHashForUrl(ep.StreamUrl), (show, ep));
                        var sanStream = Core.Config.BackendConfig.SanitizePlayableUrl(ep.StreamUrl, appendStreamFlag: true);
                        var sanNoFlag = Core.Config.BackendConfig.SanitizePlayableUrl(ep.StreamUrl, appendStreamFlag: false);
                        urlMap.TryAdd(Player.Cache.LocalStreamCacheServer.ComputeHashForUrl(sanStream), (show, ep));
                        urlMap.TryAdd(Player.Cache.LocalStreamCacheServer.ComputeHashForUrl(sanNoFlag), (show, ep));
                    }
                    if (!string.IsNullOrWhiteSpace(ep.MirrorStreamUrl))
                    {
                        urlMap.TryAdd(Player.Cache.LocalStreamCacheServer.ComputeHashForUrl(ep.MirrorStreamUrl), (show, ep));
                        var sanMirror = Core.Config.BackendConfig.SanitizePlayableUrl(ep.MirrorStreamUrl, appendStreamFlag: true);
                        urlMap.TryAdd(Player.Cache.LocalStreamCacheServer.ComputeHashForUrl(sanMirror), (show, ep));
                    }
                }
            }

            int ttlHours = CacheTtlHours;
            var sc = Core.AppServices.Current?.StreamCache;

            foreach (var dir in Directory.GetDirectories(LocalVideoCacheDir))
            {
                var hash = Path.GetFileName(dir);
                var blkFiles = new DirectoryInfo(dir).GetFiles("*.blk");
                long cachedBytes = blkFiles.Sum(f => f.Length);
                if (blkFiles.Length == 0 && !File.Exists(Path.Combine(dir, "meta.txt"))) continue;

                long totalStreamBytes = 0;
                string mime = "video/x-matroska";
                var metaPath = Path.Combine(dir, "meta.txt");
                if (File.Exists(metaPath))
                {
                    try
                    {
                        var lines = File.ReadAllLines(metaPath);
                        if (lines.Length >= 1) long.TryParse(lines[0], out totalStreamBytes);
                        if (lines.Length >= 2 && !string.IsNullOrWhiteSpace(lines[1])) mime = lines[1].Trim();
                    }
                    catch { }
                }

                var lastWrite = blkFiles.Length > 0
                    ? blkFiles.Max(f => f.LastWriteTimeUtc)
                    : Directory.GetLastWriteTimeUtc(dir);
                var expiresAt = lastWrite.AddHours(Math.Max(1, ttlHours));
                bool isActive = sc?.IsEntryActive(dir) == true;

                string title;
                string subtitle;
                string? posterUrl = null;
                if (urlMap.TryGetValue(hash, out var match))
                {
                    title = string.IsNullOrWhiteSpace(match.Show.Title) ? "Cached Video Stream" : match.Show.Title;
                    posterUrl = string.IsNullOrWhiteSpace(match.Show.PosterUrl) ? null : match.Show.PosterUrl;
                    bool isMovie = match.Show.Category.Contains("MOVIE", StringComparison.OrdinalIgnoreCase) &&
                                   match.Show.Episodes.Count <= 1;
                    subtitle = isMovie
                        ? "Movie Stream Cache"
                        : (string.IsNullOrWhiteSpace(match.Ep.Title) || match.Ep.Title.Equals($"Episode {match.Ep.EpisodeNumber}", StringComparison.OrdinalIgnoreCase)
                            ? $"Episode {match.Ep.EpisodeNumber}"
                            : $"Ep {match.Ep.EpisodeNumber} · {match.Ep.Title}");
                }
                else
                {
                    var shortHash = hash.Length > 8 ? hash[..8] : hash;
                    title = $"Cached Stream ({shortHash})";
                    subtitle = totalStreamBytes > 0 ? $"{mime} · {FormatBytes(totalStreamBytes)} total" : mime;
                }

                result.Add(new CachedVideoStreamEntry(
                    EntryDir: dir,
                    HashKey: hash,
                    Title: title,
                    Subtitle: subtitle,
                    PosterUrl: posterUrl,
                    ChunkCount: blkFiles.Length,
                    CachedBytes: cachedBytes,
                    TotalStreamBytes: totalStreamBytes,
                    LastWriteUtc: lastWrite,
                    ExpiresAtUtc: expiresAt,
                    IsActive: isActive));
            }
        }
        catch { }

        return result.OrderByDescending(e => e.CachedBytes).ThenByDescending(e => e.LastWriteUtc).ToList();
    }

    public (bool BlockedActive, long FreedBytes) DeleteCachedStream(string entryDir)
    {
        if (string.IsNullOrWhiteSpace(entryDir) || !Directory.Exists(entryDir))
            return (false, 0);

        if (Core.AppServices.Current?.StreamCache?.IsEntryActive(entryDir) == true)
            return (true, 0);

        var before = ComputeDirectorySize(entryDir);
        TryDeleteDirectoryPerFile(entryDir);
        Core.AppServices.Current?.StreamCache?.InvalidateMemoryCache();
        return (false, Math.Max(0, before - ComputeDirectorySize(entryDir)));
    }

    public sealed record WindowsStorageBreakdown(
        long VideoCacheBytes,
        long ImageCacheBytes,
        long AppDataBytes,
        long DownloadsBytes,
        long FreeDriveBytes,
        long TotalDriveBytes)
    {
        public long TotalAppBytes => VideoCacheBytes + ImageCacheBytes + AppDataBytes + DownloadsBytes;
        public long ClearableBytes => VideoCacheBytes + ImageCacheBytes + AppDataBytes;
    }

    private static string StreamHubDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub");

    private static string CatalogCacheDir => Path.Combine(StreamHubDataDir, "CatalogCache");
    private static string VideoCacheDir => Path.Combine(Path.GetTempPath(), "mpv-cache");
    private static string LocalVideoCacheDir => Path.Combine(StreamHubDataDir, "VideoCache");
    private static string ImageCacheDir => Path.Combine(StreamHubDataDir, "ImageCache");

    public void SetSeekbarStyle(string style)
    {
        lock (_lock)
        {
            _prefs.SeekbarStyle = style;
            Save();
        }
        AppearancePrefsChanged?.Invoke();
    }

    public void SetExtendedHomeLayout(bool showHero, bool showTrending, bool showContinue, bool showRecent, bool showCats, bool showMicro = true)
    {
        lock (_lock)
        {
            _prefs.ShowHeroCarousel = showHero;
            _prefs.ShowTrendingShelf = showTrending;
            _prefs.ShowContinueWatching = showContinue;
            _prefs.ShowRecentlyAdded = showRecent;
            _prefs.ShowCategoryShelves = showCats;
            _prefs.ShowMicroGenreShelves = showMicro;
            Save();
        }
        AppearancePrefsChanged?.Invoke();
        DownloadPolicyChanged?.Invoke();
    }

    public void SetPosterCatalogDisplay(string layoutMode, int gridCols, string sizeDensity, int shelfRows, string viscosity)
    {
        lock (_lock)
        {
            _prefs.PosterLayoutMode = layoutMode;
            _prefs.CatalogGridColumns = gridCols;
            _prefs.PosterSizeDensity = sizeDensity;
            _prefs.HomeShelfRows = Math.Clamp(shelfRows, 1, 2);
            _prefs.TabViscosityMode = viscosity;
            Save();
        }
        AppearancePrefsChanged?.Invoke();
    }

    public void SetPlaybackEnginePrefs(
        bool hwDecode,
        bool autoPip,
        bool keepAwake,
        bool autoNext,
        bool contentWarnings,
        int skipIntroSec,
        bool smartPrewarm,
        bool bingePrecache)
    {
        lock (_lock)
        {
            _prefs.HardwareDecodeEnabled = hwDecode;
            _prefs.AutoPipEnabled = autoPip;
            _prefs.KeepAwakeWhenPaused = keepAwake;
            _prefs.AutoPlayNextEpisode = autoNext;
            _prefs.ContentWarningsEnabled = contentWarnings;
            _prefs.SkipIntroSeconds = Math.Clamp(skipIntroSec, 15, 180);
            _prefs.SmartPrewarmEnabled = smartPrewarm;
            _prefs.BingePrecacheEnabled = bingePrecache;
            Save();
        }
    }

    public void SetAmbientPrefs(bool enabled, double intensity, string moodId)
    {
        lock (_lock)
        {
            _prefs.AmbientLightingEnabled = enabled;
            _prefs.AmbientIntensity = Math.Clamp(intensity, 0.05, 0.50);
            _prefs.AmbientMoodId = NormalizeMoodId(moodId);
            SaveDebounced();
        }
    }

    public void SetAudioPrefs(bool normalization, bool volBoost)
    {
        lock (_lock)
        {
            _prefs.VolumeNormalizationEnabled = normalization;
            _prefs.VolumeBoostEnabled = volBoost;
            Save();
        }
    }

    public void SetAudioPlayerPrefs(string profile, int delayMs, int volume)
    {
        lock (_lock)
        {
            _prefs.AudioProfile = string.IsNullOrWhiteSpace(profile) ? "STANDARD" : profile;
            _prefs.AudioDelayMs = Math.Clamp(delayMs, -5000, 5000);
            _prefs.PlayerVolume = Math.Clamp(volume, 0, 200);
            SaveDebounced();
        }
    }

    public void SetHoldTo2xSpeed(double speed)
    {
        lock (_lock)
        {
            _prefs.HoldTo2xSpeed = Math.Clamp(speed, 1.25, 4.0);
            Save();
        }
    }

    public void SetHoldTo2xEnabled(bool enabled)
    {
        lock (_lock)
        {
            _prefs.HoldTo2xEnabled = enabled;
            Save();
        }
    }

    public void SetNightShieldEnabled(bool enabled)
    {
        lock (_lock)
        {
            _prefs.NightShieldEnabled = enabled;
            Save();
        }
    }

    public void SetDismissedBroadcastId(string id)
    {
        lock (_lock)
        {
            _prefs.DismissedBroadcastId = id;
            Save();
        }
    }

    public void SetPlayerHudOverlayEnabled(bool enabled)
    {
        lock (_lock)
        {
            _prefs.PlayerHudOverlayEnabled = enabled;
            Save();
        }
    }

    public void SetSubtitleStylePrefs(
        int fontSize,
        bool bold,
        bool italic,
        string align,
        string colorHex,
        int bgOpacity,
        int bottomPos,
        int delayMs,
        bool? forceCleanStyle = null)
    {
        lock (_lock)
        {
            _prefs.SubtitleFontSize = Math.Clamp(fontSize, 18, 96);
            _prefs.SubtitleBold = bold;
            _prefs.SubtitleItalic = italic;
            _prefs.SubtitleAlign = string.IsNullOrWhiteSpace(align) ? "center" : align;
            _prefs.SubtitleColor = string.IsNullOrWhiteSpace(colorHex) ? "#FFFFFF" : colorHex;
            _prefs.SubtitleBgOpacity = Math.Clamp(bgOpacity, 0, 85);
            _prefs.SubtitleBottomPos = Math.Clamp(bottomPos, 40, 100);
            _prefs.SubtitleDelayMs = Math.Clamp(delayMs, -5000, 5000);
            if (forceCleanStyle.HasValue) _prefs.SubtitleForceCleanStyle = forceCleanStyle.Value;
            SaveDebounced();
        }
    }

    public void SetPcInputPrefs(int arrowSeekSec, string wheelAction, bool doubleClickFullscreen)
    {
        lock (_lock)
        {
            _prefs.PcArrowSeekSeconds = arrowSeekSec;
            _prefs.PcMouseWheelAction = wheelAction;
            _prefs.PcDoubleClickFullscreen = doubleClickFullscreen;
            Save();
        }
    }

    public void SetNotificationPrefs(bool episodeAlerts, bool broadcastAlerts)
    {
        lock (_lock)
        {
            _prefs.EpisodeAlertsEnabled = episodeAlerts;
            _prefs.BroadcastAlertsEnabled = broadcastAlerts;
            Save();
        }
    }

    private static string OnlineSubtitlesCacheDir => Path.Combine(StreamHubDataDir, "OnlineSubtitles");

    public WindowsStorageBreakdown MeasureDetailedBreakdown()
    {
        var videoBytes = ComputeDirectorySize(VideoCacheDir) + ComputeDirectorySize(LocalVideoCacheDir);
        var imageBytes = ComputeDirectorySize(ImageCacheDir);
        var appDataBytes = ComputeDirectorySize(CatalogCacheDir) + ComputeDirectorySize(OnlineSubtitlesCacheDir);
        try
        {
            foreach (var f in Directory.EnumerateFiles(StreamHubDataDir, "*.json"))
                appDataBytes += new FileInfo(f).Length;
        }
        catch { }

        // Only count files tracked/downloaded by StreamHub (not unrelated files inside the chosen folder)
        var downloadsBytes = AppDownloadsBytesProvider?.Invoke() ?? 0L;
        var (_, freeBytes, totalBytes) = GetDriveStats(DownloadDirectory);
        return new WindowsStorageBreakdown(videoBytes, imageBytes, appDataBytes, downloadsBytes, freeBytes, totalBytes);
    }

    public (long CatalogCacheBytes, long DownloadsBytes) MeasureDiskUsage()
    {
        var b = MeasureDetailedBreakdown();
        return (b.VideoCacheBytes + b.ImageCacheBytes + b.AppDataBytes, b.DownloadsBytes);
    }

    public long ClearVideoCache()
    {
        var sc = Core.AppServices.Current?.StreamCache;
        var before = ComputeDirectorySize(VideoCacheDir) + ComputeDirectorySize(LocalVideoCacheDir);
        TryDeleteDirectoryPerFile(VideoCacheDir);
        if (sc is { HasActiveStreams: true })
        {
            sc.MarkPendingClear();
        }
        else
        {
            sc?.InvalidateMemoryCache();
            TryDeleteDirectoryPerFile(LocalVideoCacheDir);
        }
        return Math.Max(0, before - (ComputeDirectorySize(VideoCacheDir) + ComputeDirectorySize(LocalVideoCacheDir)));
    }

    public long ClearImageCache()
    {
        var before = ComputeDirectorySize(ImageCacheDir);
        ImageDiskCacheService.ClearInMemoryCache();
        TryDeleteDirectoryPerFile(ImageCacheDir);
        return Math.Max(0, before - ComputeDirectorySize(ImageCacheDir));
    }

    public long ClearTemporaryCaches()
    {
        var before = MeasureDetailedBreakdown().ClearableBytes;
        ClearVideoCache();
        ClearImageCache();
        TryDeleteDirectoryPerFile(OnlineSubtitlesCacheDir);
        try
        {
            if (Directory.Exists(CatalogCacheDir))
            {
                foreach (var file in Directory.GetFiles(CatalogCacheDir))
                {
                    if (!file.EndsWith("catalog.json", StringComparison.OrdinalIgnoreCase) &&
                        !file.EndsWith("catalog.etag", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
        }
        catch { }
        return Math.Max(0, before - MeasureDetailedBreakdown().ClearableBytes);
    }

    private static void TryDeleteDirectoryPerFile(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            foreach (var f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.Delete(f); } catch { }
            }
            foreach (var d in Directory.GetDirectories(path, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
            {
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d, false); } catch { }
            }
            try { if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path, false); } catch { }
        }
        catch { }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes >= 1_073_741_824L) return $"{bytes / 1_073_741_824.0:F2} GB";
        if (bytes >= 1_048_576L) return $"{bytes / 1_048_576.0:F1} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    private static long ComputeDirectorySize(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return 0;
            return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    private sealed class PrefsDto
    {
        public string DownloadDirectory { get; set; } = string.Empty;
        public int CacheLimitGb { get; set; } = 10;
        public int CacheTtlHours { get; set; } = 72;
        public string PreferredAudioLang { get; set; } = "Japanese";
        public string PreferredSubtitleLang { get; set; } = "English";
        public bool HardwareDecodeEnabled { get; set; } = true;
        public bool AutoPlayNextEpisode { get; set; } = true;
        public int SkipIntroSeconds { get; set; } = 85;
        public double DefaultPlaybackSpeed { get; set; } = 1.0;
        public int SubtitleFontSize { get; set; } = 48;
        public bool VolumeBoostEnabled { get; set; }
        public double HoldTo2xSpeed { get; set; } = 2.0;
        public bool PlayerHudOverlayEnabled { get; set; } = true;
        public string AudioProfile { get; set; } = "STANDARD";
        public int AudioDelayMs { get; set; }
        public int PlayerVolume { get; set; } = 100;
        public bool SubtitleBold { get; set; } = true;
        public bool SubtitleItalic { get; set; }
        public string SubtitleAlign { get; set; } = "center";
        public string SubtitleColor { get; set; } = "#FFFFFF";
        public int SubtitleBgOpacity { get; set; }
        public int SubtitleBottomPos { get; set; } = 95;
        public int SubtitleDelayMs { get; set; }
        public bool SubtitleForceCleanStyle { get; set; }
        public bool ShowHeroCarousel { get; set; } = true;
        public bool ShowContinueWatching { get; set; } = true;
        public bool ShowTrendingShelf { get; set; } = true;
        public bool ShowRecentlyAdded { get; set; } = true;
        public bool ShowCategoryShelves { get; set; } = true;
        public bool ShowMicroGenreShelves { get; set; } = true;
        public string SeekbarStyle { get; set; } = "Wavy";
        public string PosterLayoutMode { get; set; } = "Portrait";
        public int CatalogGridColumns { get; set; }
        public string PosterSizeDensity { get; set; } = "Regular";
        public int HomeShelfRows { get; set; } = 1;
        public string TabViscosityMode { get; set; } = "WaterFlow";
        public bool AutoPipEnabled { get; set; } = true;
        public bool KeepAwakeWhenPaused { get; set; } = true;
        public bool ContentWarningsEnabled { get; set; } = true;
        public bool SmartPrewarmEnabled { get; set; } = true;
        public bool BingePrecacheEnabled { get; set; } = true;
        public bool AmbientLightingEnabled { get; set; } = true;
        public double AmbientIntensity { get; set; } = 0.25;
        public string AmbientMoodId { get; set; } = "COZY_CINEMA";
        public bool VolumeNormalizationEnabled { get; set; } = true;
        public int PcArrowSeekSeconds { get; set; } = 10;
        public string PcMouseWheelAction { get; set; } = "Volume";
        public bool PcDoubleClickFullscreen { get; set; } = true;
        public bool EpisodeAlertsEnabled { get; set; } = true;
        public bool BroadcastAlertsEnabled { get; set; } = true;
        public bool AutoResumeOnNetwork { get; set; } = true;
        public bool HoldTo2xEnabled { get; set; } = true;
        public bool NightShieldEnabled { get; set; }
        public string DismissedBroadcastId { get; set; } = string.Empty;
        public bool OverLanOrWifiOnly { get; set; }
        public int DownloadTtlDays { get; set; } = 30;
        public bool KeepWatchedForInstantResume { get; set; } = true;
        public List<string> RecentSearches { get; set; } = new();
    }

    public JsonElement ExportPrefsElement()
    {
        lock (_lock) return JsonSerializer.SerializeToElement(_prefs);
    }

    public bool ImportPrefsElement(JsonElement el)
    {
        try
        {
            var parsed = el.Deserialize<PrefsDto>();
            if (parsed is null) return false;
            // Sanitize & clamp imported preferences so a crafted backup cannot wipe downloads or inject unsafe paths
            parsed.DownloadTtlDays = Array.IndexOf(ValidTtlDays, parsed.DownloadTtlDays) >= 0 && parsed.DownloadTtlDays != 1
                ? parsed.DownloadTtlDays
                : 30;
            parsed.CacheLimitGb = parsed.CacheLimitGb <= 0
                ? -1
                : (Array.IndexOf(ValidCacheLimitGbs, parsed.CacheLimitGb) >= 0 ? parsed.CacheLimitGb : Math.Clamp(parsed.CacheLimitGb, 2, 50));
            parsed.CacheTtlHours = Math.Clamp(parsed.CacheTtlHours, 1, 1440);
            parsed.SkipIntroSeconds = Math.Clamp(parsed.SkipIntroSeconds, 15, 180);
            parsed.DefaultPlaybackSpeed = Math.Clamp(parsed.DefaultPlaybackSpeed, 0.5, 2.5);
            parsed.SubtitleFontSize = Math.Clamp(parsed.SubtitleFontSize, 18, 96);
            parsed.HoldTo2xSpeed = Math.Clamp(parsed.HoldTo2xSpeed, 1.25, 4.0);
            parsed.AudioDelayMs = Math.Clamp(parsed.AudioDelayMs, -5000, 5000);
            parsed.PlayerVolume = Math.Clamp(parsed.PlayerVolume, 0, 200);
            parsed.SubtitleBgOpacity = Math.Clamp(parsed.SubtitleBgOpacity, 0, 85);
            parsed.SubtitleBottomPos = Math.Clamp(parsed.SubtitleBottomPos, 40, 100);
            parsed.SubtitleDelayMs = Math.Clamp(parsed.SubtitleDelayMs, -5000, 5000);
            parsed.HomeShelfRows = Math.Clamp(parsed.HomeShelfRows, 1, 2);
            parsed.AmbientIntensity = Math.Clamp(parsed.AmbientIntensity, 0.05, 0.50);
            parsed.PcArrowSeekSeconds = Math.Clamp(parsed.PcArrowSeekSeconds, 1, 60);
            parsed.RecentSearches = (parsed.RecentSearches ?? new())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(12)
                .ToList();
            if (!string.IsNullOrWhiteSpace(parsed.DownloadDirectory) &&
                (parsed.DownloadDirectory.StartsWith(@"\\", StringComparison.Ordinal) ||
                 (Uri.TryCreate(parsed.DownloadDirectory, UriKind.Absolute, out var u) && u.IsUnc) ||
                 !Path.IsPathRooted(parsed.DownloadDirectory)))
            {
                parsed.DownloadDirectory = string.Empty;
            }
            lock (_lock)
            {
                _prefs = parsed;
                NormalizeLegacyMood();
                Save();
            }
            AppearancePrefsChanged?.Invoke();
            DownloadPolicyChanged?.Invoke();
            return true;
        }
        catch { return false; }
    }

    public static string NormalizeMoodId(string? id) => (id ?? string.Empty).Trim() switch
    {
        "cinema_glow" => "COZY_CINEMA",
        "warm_sunset" => "WARM_AMBER",
        "cyberpunk_neon" => "VIBRANT",
        "midnight_ocean" => "OLED_SPACE",
        "COZY_CINEMA" or "WARM_AMBER" or "OLED_SPACE" or "VIBRANT" => id!.Trim(),
        _ => "COZY_CINEMA"
    };

    private void NormalizeLegacyMood()
    {
        _prefs.AmbientMoodId = NormalizeMoodId(_prefs.AmbientMoodId);
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StoreFile)) return;
            var dto = JsonSerializer.Deserialize<PrefsDto>(File.ReadAllText(StoreFile));
            if (dto is not null)
            {
                _prefs = dto;
                NormalizeLegacyMood();
            }
        }
        catch (Exception ex)
        {
            try
            {
                if (File.Exists(StoreFile))
                    File.Copy(StoreFile, $"{StoreFile}.corrupt.bak", overwrite: true);
            }
            catch { }
            Core.Diagnostics.SecureLogger.Warn("Prefs", $"Corrupted prefs backed up and skipped: {ex.Message}");
        }
    }

    private volatile bool _disposed;

    private void SaveDebounced()
    {
        if (_disposed) return;
        try { _debounceSaveTimer.Change(350, System.Threading.Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    public void FlushPendingSave()
    {
        if (_disposed) return;
        lock (_lock) Save();
    }

    private void Save()
    {
        if (_disposed) return;
        try { _debounceSaveTimer.Change(System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite); } catch (ObjectDisposedException) { }
        var tmp = $"{StoreFile}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StoreFile)!);
            File.WriteAllText(tmp, JsonSerializer.Serialize(_prefs));
            File.Move(tmp, StoreFile, overwrite: true);
        }
        catch (Exception ex)
        {
            Core.Diagnostics.SecureLogger.Warn("Prefs", $"Prefs save failed: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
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
