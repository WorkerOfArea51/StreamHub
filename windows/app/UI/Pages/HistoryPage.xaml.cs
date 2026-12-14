using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.UI.Controls;
using StreamHub.Windows.UI.Menus;

namespace StreamHub.Windows.UI.Pages;

public sealed record HistoryRowModel(
    string MediaId,
    int EpisodeNumber,
    int SeasonNumber,
    string RawEpisodeTitle,
    string Title,
    string? PosterUrl,
    string EpisodeBadge,
    string EpisodeName,
    string TimeLabel,
    string UpdatedLabel,
    double Fraction,
    Brush ProgressBrush,
    string StatusText,
    Brush StatusBg,
    Brush StatusFg,
    Visibility OfflineBadgeVisibility,
    string GroupHeader,
    string GroupCountText,
    Visibility GroupHeaderVisibility,
    Visibility SelectCheckVisibility,
    Visibility CheckMarkVisibility,
    Brush CheckBoxBg,
    Brush CheckBoxBorder,
    Brush CardBgBrush,
    Brush CardBorderBrush,
    string ResumeCtaText,
    Brush ResumeCtaBg,
    Brush ResumeCtaBorder,
    Brush ResumeCtaFg);

public sealed partial class HistoryPage : Page
{
    private string _statusFilter = "ALL"; // ALL, IN_PROGRESS, COMPLETED, OFFLINE
    private string _category = "ALL";
    private string _sortMode = "RECENT"; // RECENT, PROGRESS, TITLE
    private bool _batchMode;
    private readonly HashSet<string> _selectedIds = new(StringComparer.OrdinalIgnoreCase);
    private List<HistoryRowModel> _visibleRows = new();
    private PlaybackProgress? _lastRemovedProgress;

    private static Brush ActiveBg => (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
    private static Brush ActiveFg => (Brush)Application.Current.Resources["ShOnPrimaryBrush"];
    private static readonly Brush InactiveBg = new SolidColorBrush(ColorHelper.FromArgb(20, 255, 255, 255));
    private static readonly Brush InactiveFg = new SolidColorBrush(ColorHelper.FromArgb(255, 212, 212, 220));
    private static readonly Brush InactiveBorder = new SolidColorBrush(ColorHelper.FromArgb(36, 255, 255, 255));

    private static readonly Brush CardBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 22, 31));
    private static readonly Brush CardBorder = new SolidColorBrush(ColorHelper.FromArgb(28, 255, 255, 255));
    private static readonly Brush StatActiveBg = new SolidColorBrush(ColorHelper.FromArgb(255, 34, 21, 30));
    private static readonly Brush StatActiveBorder = new SolidColorBrush(ColorHelper.FromArgb(200, 229, 9, 20));
    private static readonly Brush SelectedCardBg = new SolidColorBrush(ColorHelper.FromArgb(255, 30, 20, 27));

    private static readonly Brush CompBg = new SolidColorBrush(ColorHelper.FromArgb(55, 34, 197, 94));
    private static readonly Brush CompFg = new SolidColorBrush(ColorHelper.FromArgb(255, 134, 239, 172));
    private static readonly Brush ProgBg = new SolidColorBrush(ColorHelper.FromArgb(65, 245, 158, 11));
    private static readonly Brush ProgFg = new SolidColorBrush(ColorHelper.FromArgb(255, 253, 224, 71));
    private static readonly Brush CompletedBarBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 74, 222, 128));
    private static readonly Brush ProgressBarBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20));
    private static readonly Brush BatchSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(56, 229, 9, 20));
    private static readonly Brush SecondaryCtaBg = new SolidColorBrush(ColorHelper.FromArgb(22, 255, 255, 255));
    private static readonly Brush WhiteBrush = new SolidColorBrush(Colors.White);
    private static readonly Brush TransparentBrush = new SolidColorBrush(Colors.Transparent);
    private static readonly Brush CheckIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(140, 148, 163, 184));

    public HistoryPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        KeyDown += OnPageKeyDown;
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;

        bool stackHeader = width < 960;
        if (stackHeader)
        {
            HistoryHeaderRightCol.Width = new GridLength(0);
            Grid.SetColumn(HistoryHeaderActions, 0);
            Grid.SetColumnSpan(HistoryHeaderActions, 3);
            Grid.SetRow(HistoryHeaderActions, 1);
            HistoryHeaderActions.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            HistoryHeaderRightCol.Width = GridLength.Auto;
            Grid.SetColumn(HistoryHeaderActions, 2);
            Grid.SetColumnSpan(HistoryHeaderActions, 1);
            Grid.SetRow(HistoryHeaderActions, 0);
            HistoryHeaderActions.HorizontalAlignment = HorizontalAlignment.Right;
        }

        bool compact = width < 780;
        var cards = new[] { StatAllCard, StatInProgressCard, StatCompletedCard, StatOfflineCard };
        if (compact)
        {
            ActivityFilterGrid.ColumnDefinitions[2].Width = new GridLength(0);
            ActivityFilterGrid.ColumnDefinitions[3].Width = new GridLength(0);
            Grid.SetColumn(cards[0], 0); Grid.SetRow(cards[0], 0);
            Grid.SetColumn(cards[1], 1); Grid.SetRow(cards[1], 0);
            Grid.SetColumn(cards[2], 0); Grid.SetRow(cards[2], 1);
            Grid.SetColumn(cards[3], 1); Grid.SetRow(cards[3], 1);
        }
        else
        {
            ActivityFilterGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
            ActivityFilterGrid.ColumnDefinitions[3].Width = new GridLength(1, GridUnitType.Star);
            for (int idx = 0; idx < 4; idx++)
            {
                Grid.SetColumn(cards[idx], idx);
                Grid.SetRow(cards[idx], 0);
            }
        }
    }

    private int _lastCompletedDownloadCount = -1;
    private string _lastHistorySig = string.Empty;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DispatcherQueue.TryEnqueue(() => ApplyResponsiveLayout(ActualWidth));
        AppServices.Current.WatchHistory.HistoryUpdated += OnHistoryChanged;
        AppServices.Current.ProfileSync.ProfileUpdated += OnHistoryChanged;
        AppServices.Current.Catalog.CatalogUpdated += OnCatalogChanged;
        AppServices.Current.Downloads.DownloadsUpdated += OnDownloadsChanged;
        AppServices.Current.Theme.ThemeChanged += OnHistoryChanged;
        _lastCompletedDownloadCount = AppServices.Current.Downloads.GetAll().Count(d => d.IsCompleted);
        RefreshList();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        AppServices.Current.WatchHistory.HistoryUpdated -= OnHistoryChanged;
        AppServices.Current.ProfileSync.ProfileUpdated -= OnHistoryChanged;
        AppServices.Current.Catalog.CatalogUpdated -= OnCatalogChanged;
        AppServices.Current.Downloads.DownloadsUpdated -= OnDownloadsChanged;
        AppServices.Current.Theme.ThemeChanged -= OnHistoryChanged;
    }

    private void OnDownloadsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        var completedCount = AppServices.Current.Downloads.GetAll().Count(d => d.IsCompleted);
        if (completedCount == _lastCompletedDownloadCount) return;
        _lastCompletedDownloadCount = completedCount;
        RefreshList();
    });

    private void OnHistoryChanged() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshList(); });
    private void OnCatalogChanged(IReadOnlyList<MediaItem> _) => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshList(); });

    public void RefreshOnShellReturn()
    {
        if (IsLoaded) RefreshList();
    }

    private void RefreshList()
    {
        UpdateFilterButtons();
        UpdateStatusCardsUi();
        UpdateSortLabel();

        var allHistory = AppServices.Current.WatchHistory.GetAllRecent();
        var catalogById = AppServices.Current.Catalog.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.Id))
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        bool IsCompleted(PlaybackProgress h)
        {
            var total = catalogById.TryGetValue(h.MediaId, out var med) ? med.Episodes.Count : 0;
            return WatchHistoryService.IsMediaCompleted(h, total);
        }

        bool IsOffline(PlaybackProgress h) =>
            AppServices.Current.Downloads.TryGetCompletedFilePath(h.MediaId, Math.Max(0, h.EpisodeNumber - 1), out _) ||
            AppServices.Current.Downloads.TryGetCompletedFilePath(h.MediaId, h.EpisodeNumber, out _);

        StatAllValue.Text = allHistory.Count.ToString();
        StatInProgressValue.Text = allHistory.Count(h => !IsCompleted(h)).ToString();
        StatCompletedValue.Text = allHistory.Count(IsCompleted).ToString();
        StatOfflineValue.Text = allHistory.Count(IsOffline).ToString();

        var q = SearchBox.Text?.Trim() ?? string.Empty;
        var filtered = allHistory
            .Where(h =>
            {
                if (_statusFilter == "IN_PROGRESS" && IsCompleted(h)) return false;
                if (_statusFilter == "COMPLETED" && !IsCompleted(h)) return false;
                if (_statusFilter == "OFFLINE" && !IsOffline(h)) return false;

                if (_category != "ALL")
                {
                    var cat = catalogById.TryGetValue(h.MediaId, out var media) ? media.Category : h.MediaType;
                    var isMovie = cat.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) || cat.Equals("MOVIES", StringComparison.OrdinalIgnoreCase);
                    var isAnime = cat.Equals("ANIME", StringComparison.OrdinalIgnoreCase);
                    if (_category == "MOVIE" && !isMovie) return false;
                    if (_category == "ANIME" && !isAnime) return false;
                    if (_category == "SERIES" && (isMovie || isAnime)) return false;
                }
                if (!string.IsNullOrEmpty(q))
                {
                    return h.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           h.EpisodeTitle.Contains(q, StringComparison.OrdinalIgnoreCase);
                }
                return true;
            })
            .ToList();

        filtered = _sortMode switch
        {
            "PROGRESS" => filtered.OrderByDescending(h =>
                IsCompleted(h) ? 1.0 : (h.DurationMs > 0 ? Math.Clamp((double)h.PositionMs / h.DurationMs, 0.0, 1.0) : 0.0)).ToList(),
            "TITLE" => filtered.OrderBy(h => h.Title, StringComparer.OrdinalIgnoreCase).ToList(),
            _ => filtered
        };

        var todayStart = DateTimeOffset.Now.Date;
        var yesterdayStart = todayStart.AddDays(-1);
        var weekStart = todayStart.AddDays(-7);

        string ResolveBucket(long lastUpdated)
        {
            var localDt = DateTimeOffset.FromUnixTimeMilliseconds(lastUpdated > 0 ? lastUpdated : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).ToLocalTime();
            return localDt.Date >= todayStart
                ? "TODAY"
                : localDt.Date >= yesterdayStart
                    ? "YESTERDAY"
                    : localDt.Date >= weekStart ? "THIS WEEK" : "EARLIER";
        }

        var bucketCounts = filtered.GroupBy(h => ResolveBucket(h.LastUpdated))
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        string lastBucket = string.Empty;
        var rows = new List<HistoryRowModel>(filtered.Count);

        foreach (var h in filtered)
        {
            var localDt = DateTimeOffset.FromUnixTimeMilliseconds(h.LastUpdated > 0 ? h.LastUpdated : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).ToLocalTime();
            var bucket = ResolveBucket(h.LastUpdated);

            var showHeader = _sortMode == "RECENT" && !string.Equals(bucket, lastBucket, StringComparison.Ordinal);
            lastBucket = bucket;
            var groupCount = bucketCounts.GetValueOrDefault(bucket);
            var groupCountText = groupCount == 1 ? "1 item" : $"{groupCount} items";

            var pos = FormatPlaybackTime(h.PositionMs);
            var dur = h.DurationMs > 0 ? $" / {FormatPlaybackTime(h.DurationMs)}" : "";
            var frac = h.DurationMs > 0 ? Math.Clamp((double)h.PositionMs / h.DurationMs, 0.04, 1.0) : 0.1;

            catalogById.TryGetValue(h.MediaId, out var m);
            var totalEps = m?.Episodes.Count ?? 0;
            var isComp = WatchHistoryService.IsMediaCompleted(h, totalEps);
            var remainMin = h.DurationMs > h.PositionMs ? (h.DurationMs - h.PositionMs) / 60_000L : 0;

            string statusText;
            if (isComp)
                statusText = totalEps > 1 ? $"All {totalEps} Watched ✓" : "Completed ✓";
            else if (totalEps > 1 && h.CompletedEpisodeIndices.Count > 0)
                statusText = $"{h.CompletedEpisodeIndices.Count}/{totalEps} Watched";
            else
                statusText = remainMin > 0 ? $"{remainMin}m left" : "In Progress";

            var isOffline = IsOffline(h);
            var img = !string.IsNullOrWhiteSpace(h.BackdropUrl) ? h.BackdropUrl : h.PosterUrl;
            var validUrl = Uri.TryCreate(img, UriKind.Absolute, out _) ? img : null;
            bool isMovieEntry = (m is not null && (m.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) || m.Category.Contains("MOVIE", StringComparison.OrdinalIgnoreCase) || m.Episodes.Count <= 1))
                || (m is null && h.MediaType.Contains("MOVIE", StringComparison.OrdinalIgnoreCase));

            int seasonNum = Math.Max(1, h.SeasonNumber);
            int epNum = Math.Max(1, h.EpisodeNumber);
            string epBadge = isMovieEntry ? "MOVIE" : $"S{seasonNum}:E{epNum}";
            string epName = isMovieEntry
                ? (string.IsNullOrWhiteSpace(h.EpisodeTitle) || h.EpisodeTitle.Equals(h.Title, StringComparison.OrdinalIgnoreCase) ? "Feature Film" : h.EpisodeTitle)
                : (!string.IsNullOrWhiteSpace(h.EpisodeTitle) ? h.EpisodeTitle : $"Episode {epNum}");

            bool isSelected = _batchMode && _selectedIds.Contains(h.MediaId);

            rows.Add(new HistoryRowModel(
                MediaId: h.MediaId,
                EpisodeNumber: h.EpisodeNumber,
                SeasonNumber: seasonNum,
                RawEpisodeTitle: h.EpisodeTitle ?? string.Empty,
                Title: h.Title,
                PosterUrl: validUrl,
                EpisodeBadge: epBadge,
                EpisodeName: epName,
                TimeLabel: isComp ? "Finished" : $"{pos}{dur}",
                UpdatedLabel: localDt.ToString("MMM d, HH:mm"),
                Fraction: isComp ? 1.0 : frac,
                ProgressBrush: isComp ? CompletedBarBrush : ProgressBarBrush,
                StatusText: statusText,
                StatusBg: isComp ? CompBg : ProgBg,
                StatusFg: isComp ? CompFg : ProgFg,
                OfflineBadgeVisibility: isOffline ? Visibility.Visible : Visibility.Collapsed,
                GroupHeader: bucket,
                GroupCountText: groupCountText,
                GroupHeaderVisibility: showHeader ? Visibility.Visible : Visibility.Collapsed,
                SelectCheckVisibility: _batchMode ? Visibility.Visible : Visibility.Collapsed,
                CheckMarkVisibility: isSelected ? Visibility.Visible : Visibility.Collapsed,
                CheckBoxBg: isSelected ? ActiveBg : TransparentBrush,
                CheckBoxBorder: isSelected ? ActiveBg : CheckIdleBorder,
                CardBgBrush: isSelected ? SelectedCardBg : CardBg,
                CardBorderBrush: isSelected ? StatActiveBorder : CardBorder,
                ResumeCtaText: isComp ? "Watch Again" : "▶ Resume",
                ResumeCtaBg: isComp ? SecondaryCtaBg : ActiveBg,
                ResumeCtaBorder: isComp ? CardBorder : ActiveBg,
                ResumeCtaFg: WhiteBrush));
        }

        var sig = string.Join(";", rows.Select(r =>
            $"{r.MediaId}|{r.EpisodeNumber}|{r.TimeLabel}|{r.UpdatedLabel}|{r.Fraction:F3}|{r.StatusText}|{r.OfflineBadgeVisibility}|{r.SelectCheckVisibility}|{r.CheckMarkVisibility}|{r.GroupHeaderVisibility}"));
        if (!string.Equals(sig, _lastHistorySig, StringComparison.Ordinal))
        {
            _lastHistorySig = sig;
            _visibleRows = rows;
            HistoryList.ItemsSource = rows;
        }
        HistoryCountText.Text = $"{rows.Count} {(rows.Count == 1 ? "item" : "items")} · Pick up right where you left off";

        bool hasAnyHistory = allHistory.Count > 0;
        BatchSelectBtn.Visibility = hasAnyHistory ? Visibility.Visible : Visibility.Collapsed;
        ClearOptionsBtn.Visibility = hasAnyHistory ? Visibility.Visible : Visibility.Collapsed;
        BatchBar.Visibility = _batchMode && hasAnyHistory ? Visibility.Visible : Visibility.Collapsed;
        BatchCountText.Text = $"{_selectedIds.Count} selected";
        BatchSelectBtn.Background = _batchMode ? BatchSelectedBg : InactiveBg;
        BatchSelectBtn.BorderBrush = _batchMode ? StatActiveBorder : InactiveBorder;
        BatchSelectBtn.Content = _batchMode ? "Done" : "Select";

        if (rows.Count == 0)
        {
            EmptyStatePanel.Visibility = Visibility.Visible;
            bool isFiltered = hasAnyHistory;
            EmptyTitleText.Text = isFiltered ? "No matching watch history" : "No recent playback history yet";
            EmptySubtitleText.Text = isFiltered
                ? "Try clearing your search, category, or activity filter."
                : "Watch any movie, anime or series on Android or Windows to see your timeline here.";
            EmptyResetBtn.Visibility = isFiltered ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateStatusCardsUi()
    {
        var cards = new (ClickableSurface Card, TextBlock Tag, string Key)[]
        {
            (StatAllCard, StatAllTag, "ALL"),
            (StatInProgressCard, StatInProgressTag, "IN_PROGRESS"),
            (StatCompletedCard, StatCompletedTag, "COMPLETED"),
            (StatOfflineCard, StatOfflineTag, "OFFLINE")
        };

        foreach (var (card, tag, key) in cards)
        {
            bool active = _statusFilter == key;
            card.Background = active ? StatActiveBg : CardBg;
            card.BorderBrush = active ? StatActiveBorder : CardBorder;
            card.HoverBackground = active ? StatActiveBg : NavHoverBg;
            card.HoverBorderBrush = active ? StatActiveBorder : InactiveBorder;
            tag.Text = active ? "Active" : "Filter";
            tag.Foreground = active ? ActiveBg : InactiveFg;
        }
    }

    private static readonly Brush NavHoverBg = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 29, 41));

    private void UpdateFilterButtons()
    {
        var active = ActiveBg;
        foreach (var btn in new[] { FilterAllBtn, FilterMovieBtn, FilterAnimeBtn, FilterSeriesBtn })
        {
            var on = btn.Tag?.ToString() == _category;
            btn.Background = on ? active : InactiveBg;
            btn.Foreground = on ? ActiveFg : InactiveFg;
            btn.BorderBrush = on ? active : InactiveBorder;
        }
    }

    private void UpdateSortLabel()
    {
        SortBtnLabel.Text = _sortMode switch
        {
            "PROGRESS" => "Sort: Progress High → Low",
            "TITLE" => "Sort: Title A–Z",
            _ => "Sort: Recent First"
        };
    }

    private void OnSortFlyoutOpening(object? sender, object e)
    {
        SortRecentItem.Content = (_sortMode == "RECENT" ? "✓ " : "   ") + "Recent First";
        SortProgressItem.Content = (_sortMode == "PROGRESS" ? "✓ " : "   ") + "Progress High → Low";
        SortTitleItem.Content = (_sortMode == "TITLE" ? "✓ " : "   ") + "Title A–Z";
    }

    private void OnSortOptionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mode)
        {
            _sortMode = mode;
            SortFlyout.Hide();
            RefreshList();
        }
    }

    private void OnClearFlyoutOpening(object? sender, object e)
    {
        var all = AppServices.Current.WatchHistory.GetAllRecent();
        var catalogById = AppServices.Current.Catalog.Items
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        int compCount = all.Count(h => WatchHistoryService.IsMediaCompleted(h, catalogById.TryGetValue(h.MediaId, out var m) ? m.Episodes.Count : 0));
        int progCount = all.Count - compCount;

        ClearInProgressBtn.IsEnabled = progCount > 0;
        ClearCompletedBtn.IsEnabled = compCount > 0;
        ClearAllBtn.IsEnabled = all.Count > 0;
    }

    private void OnStatusCardClicked(ClickableSurface surface)
    {
        if (surface.Tag is string key)
        {
            _statusFilter = key;
            RefreshList();
        }
    }

    private void OnFilterClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string cat)
        {
            _category = cat;
            RefreshList();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void OnResetFiltersClicked(object sender, RoutedEventArgs e)
    {
        _statusFilter = "ALL";
        _category = "ALL";
        SearchBox.Text = string.Empty;
        RefreshList();
    }

    private void OnToggleBatchClicked(object sender, RoutedEventArgs e)
    {
        _batchMode = !_batchMode;
        _selectedIds.Clear();
        RefreshList();
    }

    private void OnBatchSelectAllClicked(object sender, RoutedEventArgs e)
    {
        foreach (var r in _visibleRows)
            _selectedIds.Add(r.MediaId);
        RefreshList();
    }

    private void OnBatchMarkWatchedClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedIds.Count == 0) return;
        var catalogById = AppServices.Current.Catalog.Items
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var id in _selectedIds.ToList())
        {
            if (catalogById.TryGetValue(id, out var media))
                AppServices.Current.WatchHistory.MarkCompleted(media, true);
        }
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        _selectedIds.Clear();
        _batchMode = false;
        RefreshList();
    }

    private async void OnBatchRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedIds.Count == 0 || XamlRoot is null) return;
        int count = _selectedIds.Count;
        var dlg = new ContentDialog
        {
            Title = $"Remove {count} {(count == 1 ? "item" : "items")} from History?",
            Content = "Saved playback resume points for the selected titles will be cleared.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            AppServices.Current.WatchHistory.RemoveBatch(_selectedIds);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            _selectedIds.Clear();
            _batchMode = false;
            RefreshList();
        }
    }

    private static string FormatPlaybackTime(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    private int ResolveNormalizedEpisodeIndex(MediaItem item, HistoryRowModel row)
    {
        var ordered = EpisodeOrderingService.NormalizeAndSort(item.Episodes);
        if (!string.IsNullOrWhiteSpace(row.RawEpisodeTitle))
        {
            int byTitle = ordered.FindIndex(ep => ep.Title.Equals(row.RawEpisodeTitle, StringComparison.OrdinalIgnoreCase));
            if (byTitle >= 0) return byTitle;
        }
        int byNum = ordered.FindIndex(ep => ep.EpisodeNumber == row.EpisodeNumber);
        return Math.Max(0, byNum);
    }

    private void OnHistoryCardClicked(ClickableSurface surface)
    {
        if (surface.Tag is not HistoryRowModel row) return;
        if (_batchMode)
        {
            if (!_selectedIds.Remove(row.MediaId))
                _selectedIds.Add(row.MediaId);
            RefreshList();
            return;
        }

        var item = AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Id.Equals(row.MediaId, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            MainWindow.ActiveInstance?.OpenDetails(item);
            return;
        }
        ResumePlaybackDirectly(row);
    }

    private void OnResumePlayClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is HistoryRowModel row)
            ResumePlaybackDirectly(row);
    }

    private void ResumePlaybackDirectly(HistoryRowModel row)
    {
        var item = AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Id.Equals(row.MediaId, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            int epIdx = ResolveNormalizedEpisodeIndex(item, row);
            MainWindow.ActiveInstance?.OpenPlayerFromContinueWatching(item, epIdx);
            return;
        }
        if (AppServices.Current.Downloads.TryGetCompletedFilePath(row.MediaId, Math.Max(0, row.EpisodeNumber - 1), out var localPath) ||
            AppServices.Current.Downloads.TryGetCompletedFilePath(row.MediaId, row.EpisodeNumber, out localPath))
        {
            var offlineItem = new MediaItem
            {
                Id = row.MediaId,
                Title = row.Title,
                PosterUrl = row.PosterUrl ?? string.Empty,
                Episodes = new List<Episode>
                {
                    new() { EpisodeNumber = row.EpisodeNumber, Title = row.EpisodeName, StreamUrl = localPath }
                }
            };
            MainWindow.ActiveInstance?.OpenPlayer(offlineItem, 0);
        }
    }

    private void OnHistoryRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject, sender as DependencyObject)) return;
        if (sender is not FrameworkElement fe || fe.Tag is not HistoryRowModel row || XamlRoot is null) return;
        var item = AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Id.Equals(row.MediaId, StringComparison.OrdinalIgnoreCase));
        e.Handled = true;
        if (item is not null)
        {
            var flyout = MediaContextMenuHelper.CreateMediaQuickActionsFlyout(item, XamlRoot, RefreshList);
            flyout.ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(fe) });
            return;
        }

        var fallback = new MenuFlyout();
        var playMi = new MenuFlyoutItem { Text = "▶ Play Offline Copy" };
        playMi.Click += (_, _) => ResumePlaybackDirectly(row);
        fallback.Items.Add(playMi);
        var rmMi = new MenuFlyoutItem { Text = "✕ Remove from History" };
        rmMi.Click += (_, _) => RemoveHistoryWithUndo(row.MediaId);
        fallback.Items.Add(rmMi);
        fallback.ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(fe) });
    }

    private static bool IsInsideButton(DependencyObject? node, DependencyObject? stopAt)
    {
        while (node is not null && node != stopAt)
        {
            if (node is Button) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void RemoveHistoryWithUndo(string mediaId)
    {
        _lastRemovedProgress = AppServices.Current.WatchHistory.GetProgress(mediaId);
        AppServices.Current.WatchHistory.RemoveProgress(mediaId);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        if (_lastRemovedProgress is not null)
        {
            UndoBannerText.Text = $"Removed \"{_lastRemovedProgress.Title}\" from Watch History.";
            UndoBanner.Visibility = Visibility.Visible;
        }
        RefreshList();
    }

    private void OnRemoveRowClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId)
            RemoveHistoryWithUndo(mediaId);
    }

    private void OnUndoRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (_lastRemovedProgress is { } entry)
        {
            AppServices.Current.WatchHistory.RestoreProgress(entry);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            _lastRemovedProgress = null;
        }
        UndoBanner.Visibility = Visibility.Collapsed;
        RefreshList();
    }

    private void OnDismissUndoClicked(object sender, RoutedEventArgs e)
    {
        _lastRemovedProgress = null;
        UndoBanner.Visibility = Visibility.Collapsed;
    }

    private async void OnClearInProgressClicked(object sender, RoutedEventArgs e)
    {
        ClearOptionsFlyout.Hide();
        if (XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Clear In-Progress History?",
            Content = "All active Continue Watching resume timestamps will be removed.",
            PrimaryButtonText = "Clear In-Progress",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            int cleared = AppServices.Current.WatchHistory.ClearActiveContinueWatching(AppServices.Current.Catalog.Items);
            if (cleared > 0) _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            RefreshList();
        }
    }

    private async void OnClearCompletedClicked(object sender, RoutedEventArgs e)
    {
        ClearOptionsFlyout.Hide();
        if (XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Clear Completed History?",
            Content = "All finished titles and watched badges will be cleared from History.",
            PrimaryButtonText = "Clear Completed",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            int cleared = AppServices.Current.WatchHistory.ClearCompleted(AppServices.Current.Catalog.Items);
            if (cleared > 0) _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            RefreshList();
        }
    }

    private async void OnClearClicked(object sender, RoutedEventArgs e)
    {
        ClearOptionsFlyout.Hide();
        if (XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Clear all Watch History?",
            Content = "This clears resume points across your Windows timeline.",
            PrimaryButtonText = "Clear History",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            AppServices.Current.WatchHistory.ClearAll();
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            RefreshList();
        }
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
        if (focused is TextBox)
        {
            if (e.Key == global::Windows.System.VirtualKey.Escape)
            {
                if (!string.IsNullOrEmpty(SearchBox.Text))
                    SearchBox.Text = string.Empty;
                else
                    Focus(FocusState.Programmatic);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == (global::Windows.System.VirtualKey)191) // '/'
        {
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            if (_batchMode)
            {
                _batchMode = false;
                _selectedIds.Clear();
                RefreshList();
            }
            else
            {
                MainShellPage.ActiveInstance?.NavigateBack();
            }
            e.Handled = true;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
