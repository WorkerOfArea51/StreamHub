using System;
using System.Collections.Generic;
using System.Linq;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;

namespace StreamHub.Windows.UI.Player;

public sealed record AmbientMoodPreset(string Id, string Title, string Subtitle, string HexBg, string AccentHex);

/// <summary>
/// Centralized playback session state shared across full PlayerPage and floating MiniPlayerWindow.
/// Ensures seamless episode continuity, zero-stop handoffs, ambient presets, and sleep timer control.
/// </summary>
public sealed class PlayerSessionController
{
    public static readonly IReadOnlyList<AmbientMoodPreset> AmbientPresets =
    [
        new("COZY_CINEMA", "Cozy Cinema", "Soft diffused indigo & sapphire", "#0B0A18", "#7C4DFF"),
        new("WARM_AMBER", "Warm Amber", "Warm candlelight cinema glow", "#160F08", "#FFB74D"),
        new("OLED_SPACE", "OLED Deep Space", "Stealth midnight cobalt aura", "#060812", "#3F51B5"),
        new("VIBRANT", "Vibrant Aurora", "Dynamic colorful cinema bloom", "#0B0614", "#9C27B0")
    ];

    public double? ResolveTargetAspectRatio(double nativeVideoAspect)
    {
        var p = AspectPresetId.ToUpperInvariant();
        return p switch
        {
            "FILL" or "STRETCH" => null,
            "DEFAULT" or "FIT" => nativeVideoAspect > 0.2 ? nativeVideoAspect : 16.0 / 9.0,
            "4_3" => 4.0 / 3.0,
            "16_9" => 16.0 / 9.0,
            "16_10" => 16.0 / 10.0,
            "21_9" => 21.0 / 9.0,
            "32_9" => 32.0 / 9.0,
            "1_1" => 1.0,
            "2.35_1" => 2.35,
            "2.39_1" => 2.39,
            "CUSTOM" => ParseCustomAspect(CustomAspectRatio),
            _ => null
        };
    }

    private static double? ParseCustomAspect(string? custom)
    {
        if (string.IsNullOrWhiteSpace(custom)) return null;
        var parts = custom.Split(':');
        if (parts.Length == 2 &&
            double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w) &&
            double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var h) &&
            w > 0 && h > 0)
            return w / h;
        return null;
    }

    public MediaItem? CurrentItem { get; private set; }
    public List<Episode> NormalizedEpisodes { get; private set; } = new();
    public int CurrentEpisodeIndex { get; private set; }
    public string AspectPresetId { get; set; } = "FIT";
    public string? CustomAspectRatio { get; set; }
    public double ZoomScale { get; set; } = 1.0;
    public double ZoomPanX { get; set; }
    public double ZoomPanY { get; set; }
    public bool NightShieldEnabled { get; set; }
    public bool StatsForNerdsEnabled { get; set; }
    public int SleepTimerMinutes { get; set; }
    public DateTimeOffset? SleepEndsAtUtc { get; private set; }
    public bool IsMiniPlayerActive { get; set; }
    public string? OverrideStreamUrl { get; set; }
    public double PendingResumeSec { get; set; }
    public int FailoverAttempt { get; private set; }
    public string? LastErrorMessage { get; private set; }

    public event Action? EpisodeLoadedChanged;
    public event Action<string>? ToastRequested;
    public event Action<string>? StreamErrorOccurred;

    public Episode? CurrentEpisode =>
        CurrentEpisodeIndex >= 0 && CurrentEpisodeIndex < NormalizedEpisodes.Count
            ? NormalizedEpisodes[CurrentEpisodeIndex]
            : null;

    public bool IsMovie =>
        CurrentItem is not null &&
        (CurrentItem.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
         CurrentItem.Category.Equals("MOVIES", StringComparison.OrdinalIgnoreCase) ||
         CurrentItem.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase));

    public string? SessionAudioLang { get; set; }
    public string? SessionSubMode { get; set; }

    public void BindMedia(MediaItem item, int episodeIndex)
    {
        bool isNewShow = CurrentItem is null || !CurrentItem.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase);
        CurrentItem = item;
        NormalizedEpisodes = EpisodeOrderingService.NormalizeAndSort(item.Episodes);
        CurrentEpisodeIndex = NormalizedEpisodes.Count == 0
            ? 0
            : Math.Clamp(episodeIndex, 0, NormalizedEpisodes.Count - 1);
        OverrideStreamUrl = null;
        if (isNewShow)
        {
            SessionAudioLang = null;
            SessionSubMode = null;
        }
        EpisodeLoadedChanged?.Invoke();
    }

    public bool CanGoPrevious => CurrentEpisodeIndex > 0;
    public bool CanGoNext => CurrentEpisodeIndex < NormalizedEpisodes.Count - 1;

    public string ResolveCurrentPlayableSource()
    {
        if (!string.IsNullOrWhiteSpace(OverrideStreamUrl)) return OverrideStreamUrl;
        if (CurrentItem is null || CurrentEpisode is null) return string.Empty;

        var ep = CurrentEpisode;
        var dl = AppServices.Current.Downloads.GetItem(CurrentItem.Id, CurrentEpisodeIndex);
        if (dl is { IsCompleted: true } && !string.IsNullOrWhiteSpace(dl.LocalFilePath) && System.IO.File.Exists(dl.LocalFilePath))
            return dl.LocalFilePath;

        if (AppServices.Current.Downloads.TryGetCompletedFilePath(CurrentItem.Id, ep.EpisodeNumber, out var offlinePath) &&
            !string.IsNullOrWhiteSpace(offlinePath))
        {
            return offlinePath;
        }

        return string.IsNullOrWhiteSpace(ep.StreamUrl) ? ep.MirrorStreamUrl : ep.StreamUrl;
    }

    public double ResolveResumeSeconds()
    {
        if (CurrentItem is null || CurrentEpisode is null) return 0;
        var saved = AppServices.Current.WatchHistory.GetProgress(CurrentItem.Id);
        if (saved is null || saved.IsCompleted || saved.PositionMs <= 5_000) return 0;

        bool seasonMatches = IsMovie || CurrentEpisode.SeasonNumber <= 0 || saved.SeasonNumber <= 0 ||
            saved.SeasonNumber == CurrentEpisode.SeasonNumber;
        bool matchesEpisode = seasonMatches && (
            saved.EpisodeNumber == CurrentEpisode.EpisodeNumber ||
            (!string.IsNullOrWhiteSpace(saved.EpisodeTitle) &&
             saved.EpisodeTitle.Equals(CurrentEpisode.Title, StringComparison.OrdinalIgnoreCase)) ||
            (saved.EpisodeNumber >= 0 && saved.EpisodeNumber < NormalizedEpisodes.Count &&
             NormalizedEpisodes[saved.EpisodeNumber].EpisodeNumber == CurrentEpisode.EpisodeNumber &&
             saved.EpisodeNumber == CurrentEpisodeIndex));
        if (!matchesEpisode) return 0;

        if (saved.DurationMs > 30_000 && saved.PositionMs >= saved.DurationMs - 5_000)
            return 0;

        return saved.PositionMs / 1000.0;
    }

    public void LoadCurrentIntoEngine()
    {
        if (CurrentItem is null || CurrentEpisode is null) return;
        AppServices.Current.StreamPrewarm.CancelAllPrewarms();
        AppServices.Current.Http.EvictStreamingPool();
        FailoverAttempt = 0;
        LastErrorMessage = null;

        var rawUrl = ResolveCurrentPlayableSource();
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            NotifyToast("No playable stream URL available for this episode.");
            StreamErrorOccurred?.Invoke("No playable stream URL available for this episode.");
            return;
        }

        var url = Core.Config.BackendConfig.SanitizePlayableUrl(rawUrl, appendStreamFlag: true);
        var resumeSec = ResolveResumeSeconds();
        PendingResumeSec = resumeSec;
        var engine = AppServices.Current.PlayerEngine;
        ApplyStoredEngineSettings();
        var prefs = AppServices.Current.StorageAndPrefs;
        var audioPref = SessionAudioLang ?? prefs.PreferredAudioLang;
        var subPref = SessionSubMode ?? prefs.PreferredSubtitleLang;
        var playUrl = System.IO.File.Exists(url) ? url : AppServices.Current.StreamCache.WrapUrl(url);
        engine.LoadStream(playUrl, resumeSec, audioPref, subPref);
        RecordInitialPlaybackProgress(resumeSec);

        var epTitle = string.IsNullOrWhiteSpace(CurrentEpisode.Title)
            ? $"Episode {CurrentEpisode.EpisodeNumber}"
            : CurrentEpisode.Title;
        AppServices.Current.MediaTransport.UpdateNowPlaying(CurrentItem.Title, epTitle, true);
        EpisodeLoadedChanged?.Invoke();
    }

    public bool TryFailoverStream(double resumePositionSec, string? errorReason = null)
    {
        if (CurrentItem is null || CurrentEpisode is null) return false;
        var resolvedSource = ResolveCurrentPlayableSource();
        if (System.IO.File.Exists(resolvedSource))
        {
            LastErrorMessage = string.IsNullOrWhiteSpace(errorReason)
                ? "Offline file could not be decoded."
                : errorReason;
            StreamErrorOccurred?.Invoke(LastErrorMessage);
            return false;
        }
        FailoverAttempt++;
        var primary = Core.Config.BackendConfig.SanitizePlayableUrl(resolvedSource, appendStreamFlag: true);
        var origin = Core.Config.BackendConfig.FailoverToOriginUrl(primary);
        var mirror = Core.Config.BackendConfig.SanitizePlayableUrl(CurrentEpisode.MirrorStreamUrl, appendStreamFlag: true);

        var candidates = new List<(string Url, string Label)>();
        if (!string.IsNullOrWhiteSpace(origin) && !origin.Equals(primary, StringComparison.OrdinalIgnoreCase))
            candidates.Add((origin, "Origin Server"));
        if (!string.IsNullOrWhiteSpace(mirror) &&
            !mirror.Equals(primary, StringComparison.OrdinalIgnoreCase) &&
            !mirror.Equals(origin, StringComparison.OrdinalIgnoreCase))
            candidates.Add((mirror, "Mirror Stream"));
        if (!string.IsNullOrWhiteSpace(primary))
            candidates.Add((primary, "Retry Route"));

        int idx = FailoverAttempt - 1;
        if (idx < 0 || idx >= candidates.Count)
        {
            LastErrorMessage = string.IsNullOrWhiteSpace(errorReason) ? "Stream unavailable across all routes." : errorReason;
            StreamErrorOccurred?.Invoke(LastErrorMessage);
            return false;
        }

        var (nextUrl, label) = candidates[idx];
        AppServices.Current.Http.EvictStreamingPool();
        var prefs = AppServices.Current.StorageAndPrefs;
        var playUrl = System.IO.File.Exists(nextUrl) ? nextUrl : AppServices.Current.StreamCache.WrapUrl(nextUrl);
        AppServices.Current.PlayerEngine.LoadStream(
            playUrl,
            Math.Max(0, resumePositionSec),
            SessionAudioLang ?? prefs.PreferredAudioLang,
            SessionSubMode ?? prefs.PreferredSubtitleLang);
        NotifyToast($"Switched to {label}...");
        return true;
    }

    public void SwitchEpisode(int newIndex)
    {
        if (NormalizedEpisodes.Count == 0) return;
        SaveCurrentProgress();
        CurrentEpisodeIndex = Math.Clamp(newIndex, 0, NormalizedEpisodes.Count - 1);
        OverrideStreamUrl = null;
        LoadCurrentIntoEngine();
    }

    public void ApplyStoredEngineSettings()
    {
        var p = AppServices.Current.StorageAndPrefs;
        var engine = AppServices.Current.PlayerEngine;
        engine.SetHardwareDecode(p.HardwareDecodeEnabled);
        engine.SetSpeed(p.DefaultPlaybackSpeed);
        var targetVol = p.VolumeBoostEnabled ? p.PlayerVolume : Math.Min(100, p.PlayerVolume);
        engine.SetVolume(targetVol);
        engine.SetAudioProfile(p.AudioProfile, p.VolumeNormalizationEnabled);
        engine.SetAudioDelayMs(p.AudioDelayMs);
        engine.SetSubtitleDelayMs(p.SubtitleDelayMs);
        engine.ApplySubtitleStyle(
            p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic,
            p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleForceCleanStyle);
        engine.SetAspectRatio(AspectPresetId, CustomAspectRatio);
        engine.SetVideoZoom(ZoomScale);
        engine.SetAmbientBackgroundColor(GetAmbientBgHex());
    }

    public string GetAmbientBgHex()
    {
        var p = AppServices.Current.StorageAndPrefs;
        if (!p.AmbientLightingEnabled) return "#05060A";
        var mood = AmbientPresets.FirstOrDefault(m => m.Id.Equals(p.AmbientMoodId, StringComparison.OrdinalIgnoreCase))
            ?? AmbientPresets[0];
        return mood.HexBg;
    }

    private void RecordInitialPlaybackProgress(double resumeSec)
    {
        if (CurrentItem is null || CurrentEpisode is null) return;
        long posMs = Math.Max(1000L, (long)(Math.Max(0, resumeSec) * 1000));
        long durMs = CurrentEpisode.DurationMs;
        var cat = !string.IsNullOrWhiteSpace(CurrentItem.Category) ? CurrentItem.Category : CurrentItem.Type;
        AppServices.Current.WatchHistory.SaveProgress(
            new PlaybackProgress
            {
                MediaId = CurrentItem.Id,
                EpisodeNumber = CurrentEpisode.EpisodeNumber,
                PositionMs = posMs,
                DurationMs = durMs,
                LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Title = CurrentItem.Title,
                PosterUrl = CurrentItem.PosterUrl,
                BackdropUrl = CurrentItem.BannerUrl,
                MediaType = cat,
                EpisodeTitle = CurrentEpisode.Title,
                SeasonNumber = CurrentEpisode.SeasonNumber,
                IsCompleted = false
            },
            completedEpisodeIndex: CurrentEpisodeIndex,
            totalEpisodes: NormalizedEpisodes.Count,
            isMovie: IsMovie,
            explicitRestartToZero: false);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
    }

    public void SaveCurrentProgress(bool allowZeroExplicit = false, bool forceCompleted = false)
    {
        if (CurrentItem is null || CurrentEpisode is null) return;
        var engine = AppServices.Current.PlayerEngine;
        if (!allowZeroExplicit && !forceCompleted && engine.PositionSec <= 0.5) return;

        long posMs = allowZeroExplicit ? 0L : (long)(Math.Max(0, engine.PositionSec) * 1000);
        long durMs = engine.DurationSec > 1.0 ? (long)(engine.DurationSec * 1000) : CurrentEpisode.DurationMs;
        var cat = !string.IsNullOrWhiteSpace(CurrentItem.Category) ? CurrentItem.Category : CurrentItem.Type;

        AppServices.Current.WatchHistory.SaveProgress(
            new PlaybackProgress
            {
                MediaId = CurrentItem.Id,
                EpisodeNumber = CurrentEpisode.EpisodeNumber,
                PositionMs = forceCompleted && durMs > 0 ? durMs : posMs,
                DurationMs = durMs,
                LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Title = CurrentItem.Title,
                PosterUrl = CurrentItem.PosterUrl,
                BackdropUrl = CurrentItem.BannerUrl,
                MediaType = cat,
                EpisodeTitle = CurrentEpisode.Title,
                SeasonNumber = CurrentEpisode.SeasonNumber,
                IsCompleted = forceCompleted
            },
            completedEpisodeIndex: CurrentEpisodeIndex,
            totalEpisodes: NormalizedEpisodes.Count,
            isMovie: IsMovie,
            explicitRestartToZero: allowZeroExplicit);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
    }

    public void SetSleepTimer(int minutes)
    {
        SleepTimerMinutes = minutes;
        SleepEndsAtUtc = minutes > 0 ? DateTimeOffset.UtcNow.AddMinutes(minutes) : null;
        NotifyToast(minutes > 0 ? $"Sleep timer set for {minutes}m" : "Sleep timer off");
    }

    public string BuildTopTitleText(bool includeCounter = true)
    {
        if (CurrentItem is null) return "StreamHub Player";
        if (IsMovie) return CurrentItem.Title;
        var ep = CurrentEpisode;
        var epNum = CurrentEpisodeIndex + 1;
        var epTitle = !string.IsNullOrWhiteSpace(ep?.Title) ? ep.Title : $"Episode {ep?.EpisodeNumber ?? epNum}";
        return includeCounter
            ? $"{epNum}/{NormalizedEpisodes.Count} • {epTitle} • {CurrentItem.Title}"
            : $"{epTitle} • {CurrentItem.Title}";
    }

    public void NotifyToast(string message) => ToastRequested?.Invoke(message);
}
