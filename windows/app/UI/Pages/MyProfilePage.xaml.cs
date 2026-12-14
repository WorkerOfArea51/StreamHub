using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;
using Windows.ApplicationModel.DataTransfer;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class MyProfilePage : Page
{
    private string _memberId = "SH-0001";

    public MyProfilePage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshAll();
        AppServices.Current.ProfileSync.ProfileUpdated += OnDataUpdated;
        AppServices.Current.WatchHistory.HistoryUpdated += OnDataUpdated;
        AppServices.Current.MyList.MyListUpdated += OnDataUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        AppServices.Current.ProfileSync.ProfileUpdated -= OnDataUpdated;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnDataUpdated;
        AppServices.Current.MyList.MyListUpdated -= OnDataUpdated;
    }

    public void RefreshOnShellReturn()
    {
        if (IsLoaded) RefreshAll();
    }

    private void OnDataUpdated() => DispatcherQueue.TryEnqueue(RefreshAll);

    private void RefreshAll()
    {
        var profile = AppServices.Current.ProfileSync.CurrentProfile;
        var gate = AppServices.Current.AccessGate;
        var preset = AppServices.Current.ProfileSync.GetCurrentPreset();

        DisplayNameText.Text = string.IsNullOrWhiteSpace(profile.CustomName) ? "StreamHub Member" : profile.CustomName;
        TaglineText.Text = string.IsNullOrWhiteSpace(profile.CustomTagline) ? "Your cinema universe on desktop" : profile.CustomTagline;
        _memberId = string.IsNullOrWhiteSpace(profile.MemberId) ? "SH-LOCAL" : profile.MemberId;
        MemberIdPillText.Text = $"ID: {_memberId}";
        TierBadgeText.Text = gate.IsOwner
            ? "\u2726 OWNER"
            : (gate.RemainingDays < 0 ? "\u2605 LIFETIME VIP" : $"\u2605 VIP · {gate.RemainingDays}D");

        AvatarBadge.BorderBrush = new SolidColorBrush(ProfilePage.ParseHexColor(preset.RingHex));
        AvatarBadge.Background = new SolidColorBrush(ProfilePage.ParseHexColor(preset.FillHex));
        AvatarGlyph.Glyph = preset.Glyph;
        ProfilePage.BindAvatarVisual(AvatarEllipse, AvatarImageBrush, AvatarGlyph, preset, profile.AvatarUri, DispatcherQueue);

        if (!string.IsNullOrWhiteSpace(profile.BackgroundUri) && Uri.TryCreate(profile.BackgroundUri, UriKind.RelativeOrAbsolute, out _))
        {
            Data.User.ImageDiskCacheService.BindImage(CustomBgImage, profile.BackgroundUri);
            CustomBgImage.Visibility = Visibility.Visible;
        }
        else
        {
            CustomBgImage.Source = null;
            CustomBgImage.Visibility = Visibility.Collapsed;
        }

        ComputeOverviewAndTaste();
    }

    private void ComputeOverviewAndTaste()
    {
        var history = AppServices.Current.WatchHistory.GetAllRecent();
        var savedIds = AppServices.Current.MyList.GetAllIds().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var catalogById = AppServices.Current.Catalog.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.Id))
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        int completed = 0;
        int inProgress = 0;
        foreach (var h in history)
        {
            catalogById.TryGetValue(h.MediaId, out var media);
            int totalEps = Math.Max(1, media?.Episodes?.Count ?? 1);
            bool isDone = WatchHistoryService.IsMediaCompleted(h, totalEps);
            if (isDone) completed++;
            else if (h.PositionMs > 0) inProgress++;
        }
        var sevenDaysAgo = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeMilliseconds();
        var thisWeek = history.Count(h => h.LastUpdated >= sevenDaysAgo);
        var stats = AppServices.Current.ProfileSync.CurrentStats;
        var trackedHours = stats.TotalWatchMs > 0
            ? stats.TotalWatchMs / 3_600_000.0
            : history.Sum(h => h.PositionMs) / 3_600_000.0;

        var todayStr = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var yesterdayStr = DateTime.Now.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        int streak;
        if (stats.StreakDays > 0 &&
            (string.Equals(stats.LastWatchDate, todayStr, StringComparison.Ordinal) ||
             string.Equals(stats.LastWatchDate, yesterdayStr, StringComparison.Ordinal)))
        {
            streak = stats.StreakDays;
        }
        else
        {
            var activeDates = history
                .Where(h => h.LastUpdated > 0)
                .Select(h => DateTimeOffset.FromUnixTimeMilliseconds(h.LastUpdated).LocalDateTime.Date)
                .Distinct()
                .OrderByDescending(d => d)
                .ToList();
            streak = ComputeStreak(activeDates);
        }

        InProgressCountText.Text = inProgress.ToString();
        CompletedCountText.Text = completed.ToString();
        LibraryCountText.Text = savedIds.Count.ToString();
        TrackedTimeText.Text = $"{trackedHours:F1}h";
        ThisWeekCountText.Text = thisWeek.ToString();
        StreakText.Text = $"{streak}d";
        StreakSubtitleText.Text = streak > 0 ? "Daily streak on fire!" : "Start watching today";

        long statsSum = stats.AnimeWatchMs + stats.MovieWatchMs + stats.SeriesWatchMs;
        int mPct, aPct, sPct, total;
        if (statsSum > 0)
        {
            aPct = (int)(stats.AnimeWatchMs * 100 / statsSum);
            mPct = (int)(stats.MovieWatchMs * 100 / statsSum);
            sPct = Math.Max(0, 100 - aPct - mPct);
            total = 1;
        }
        else
        {
            int movies = 0, anime = 0, series = 0;
            foreach (var h in history) TallyType(h.MediaType, ref movies, ref anime, ref series);
            foreach (var id in savedIds)
            {
                if (catalogById.TryGetValue(id, out var item))
                    TallyType(!string.IsNullOrWhiteSpace(item.Category) ? item.Category : item.Type, ref movies, ref anime, ref series);
            }
            total = movies + anime + series;
            mPct = total > 0 ? (int)Math.Round(movies * 100.0 / total) : 33;
            aPct = total > 0 ? (int)Math.Round(anime * 100.0 / total) : 34;
            sPct = total > 0 ? Math.Max(0, 100 - mPct - aPct) : 33;
        }

        MovieDistCol.Width = new GridLength(Math.Max(1, mPct), GridUnitType.Star);
        AnimeDistCol.Width = new GridLength(Math.Max(1, aPct), GridUnitType.Star);
        SeriesDistCol.Width = new GridLength(Math.Max(1, sPct), GridUnitType.Star);

        MoviesPctText.Text = $"Movies {mPct}%";
        AnimePctText.Text = $"Anime {aPct}%";
        SeriesPctText.Text = $"Series {sPct}%";

        (TasteDnaText.Text, LeaningLabelText.Text) = total == 0
            ? ("Genre Explorer", "Balanced mix")
            : (sPct >= aPct && sPct >= mPct) ? ("Series Binge-Watcher", "Series leaning")
            : (aPct >= mPct) ? ("Anime Connoisseur", "Anime leaning")
            : ("Cinema Devotee", "Movies leaning");
    }

    private static void TallyType(string? rawType, ref int movies, ref int anime, ref int series)
    {
        switch (rawType?.Trim().ToUpperInvariant())
        {
            case "ANIME": anime++; break;
            case "SERIES": case "WEB_SERIES": case "TV": series++; break;
            default: movies++; break;
        }
    }

    private static int ComputeStreak(List<DateTime> descendingDates)
    {
        if (descendingDates.Count == 0) return 0;
        var cursor = DateTime.Now.Date;
        if (descendingDates[0] < cursor.AddDays(-1)) return 0;
        cursor = descendingDates[0];
        int streak = 1;
        for (int i = 1; i < descendingDates.Count; i++)
        {
            if (descendingDates[i] == cursor.AddDays(-1))
            {
                streak++;
                cursor = descendingDates[i];
            }
            else break;
        }
        return streak;
    }

    private async void OnCopyIdClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(_memberId);
            Clipboard.SetContent(pkg);
            var original = $"ID: {_memberId}";
            MemberIdPillText.Text = "✓ Copied!";
            await System.Threading.Tasks.Task.Delay(1400);
            if (IsLoaded && MemberIdPillText.Text == "✓ Copied!")
                MemberIdPillText.Text = original;
        }
        catch { }
    }

    private void OnEditProfileClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("editprofile");

    private void OnHistoryMetricClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("history");

    private void OnLibraryMetricClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("mylist");

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
