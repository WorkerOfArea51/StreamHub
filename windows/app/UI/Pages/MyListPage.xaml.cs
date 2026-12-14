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

public sealed record MyListAutocompleteChip(string Label, Brush Bg, Brush Fg, Brush Border);

public sealed record MyListCardModel(
    MediaItem Item,
    string Title,
    string? PosterUrl,
    string Badge,
    Visibility BadgeVisibility,
    string FolderName,
    string RatingLabel,
    Visibility RatingVisibility,
    string Subtitle,
    string FavGlyph,
    Brush FavBrush,
    double ProgressPct,
    Brush ProgressBrush,
    Visibility ProgressBarVisibility,
    Brush CardBorder,
    Brush CheckBg,
    Brush CheckBorder,
    Visibility CheckMarkVisibility,
    Visibility BatchCheckVisibility,
    Visibility NormalActionsVisibility,
    double CardWidth = 168.0,
    double PosterHeight = 242.0);

public sealed partial class MyListPage : Page
{
    private static string _savedStatusTab = "ALL";
    private static string _savedCollection = "All";
    private static string _savedTypeFilter = "ALL";
    private static string _savedGenre = "All";
    private static string _savedSortCriterion = "DATE";
    private static bool _savedSortAsc;
    private static bool _savedIsGridView = true;
    private static double _savedScrollOffset;

    private readonly HashSet<string> _selectedBatchIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _undoTimer;
    private List<string> _currentAutoSuggestions = new();
    private int _activeAutoIndex = -1;
    private bool _isBatchMode;
    private double _pendingRestoreOffset;
    private long _restoreExpiresAtTicks;
    private string _lastCardsSig = string.Empty;
    private string _lastGenresSig = string.Empty;
    private MyListEntry? _undoRemovedEntry;
    private string _undoRemovedTitle = string.Empty;
    private double _lastGridCardWidth = 168.0;

    private static Brush ActivePrimaryBg => (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
    private static Brush ActivePrimaryFg => (Brush)Application.Current.Resources["ShOnPrimaryBrush"];
    private static readonly Brush PeachActiveBg = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 208, 184));
    private static readonly Brush PeachActiveFg = new SolidColorBrush(ColorHelper.FromArgb(255, 51, 10, 2));
    private static readonly Brush DockIdleBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 21, 32));
    private static readonly Brush DockIdleFg = new SolidColorBrush(ColorHelper.FromArgb(235, 244, 245, 248));
    private static readonly Brush DockIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(26, 255, 255, 255));
    private static readonly Brush ChipIdleBg = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
    private static readonly Brush ChipIdleFg = new SolidColorBrush(ColorHelper.FromArgb(215, 212, 212, 220));
    private static readonly Brush ChipIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(34, 255, 255, 255));

    private static readonly Brush FavHeartBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 82, 82));
    private static readonly Brush SubtleFavBrush = new SolidColorBrush(ColorHelper.FromArgb(235, 255, 255, 255));
    private static readonly Brush CompletedBarBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80));
    private static readonly Brush CardIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(32, 255, 255, 255));
    private static readonly Brush CheckIdleBg = new SolidColorBrush(ColorHelper.FromArgb(180, 10, 10, 15));
    private static readonly Brush CheckIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(140, 255, 255, 255));

    private static readonly Brush FlyoutSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(38, 229, 9, 20));
    private static readonly Brush FlyoutHeaderFg = new SolidColorBrush(ColorHelper.FromArgb(140, 255, 255, 255));
    private static readonly Brush FlyoutSubFg = new SolidColorBrush(ColorHelper.FromArgb(150, 255, 255, 255));
    private static readonly Brush FlyoutDividerBrush = new SolidColorBrush(ColorHelper.FromArgb(24, 255, 255, 255));
    private static readonly Brush FlyoutCheckFg = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20));
    private static readonly Brush FlyoutDangerFg = new SolidColorBrush(ColorHelper.FromArgb(255, 248, 113, 113));
    private static readonly Brush FlyoutAccentFg = new SolidColorBrush(ColorHelper.FromArgb(255, 214, 195, 245));
    private static readonly Brush FlyoutOptionFg = new SolidColorBrush(ColorHelper.FromArgb(245, 242, 243, 248));

    private static readonly Brush AutoNormalBg = new SolidColorBrush(ColorHelper.FromArgb(255, 24, 26, 38));
    private static readonly Brush AutoSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(44, 229, 9, 20));
    private static readonly Brush AutoNormalBorder = new SolidColorBrush(ColorHelper.FromArgb(32, 255, 255, 255));
    private static readonly Brush AutoSelectedBorder = new SolidColorBrush(ColorHelper.FromArgb(160, 229, 9, 20));
    private static readonly Brush AutoSelectedFg = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 138, 145));

    public MyListPage()
    {
        InitializeComponent();
        KeyDown += OnPageKeyDown;
        SizeChanged += (_, e) =>
        {
            double avail = SavedGrid.ActualWidth > 160
                ? SavedGrid.ActualWidth
                : (e.NewSize.Width > 160 ? e.NewSize.Width - 64.0 : 1080.0);
            var (fittedW, _) = HomePage.ComputeResponsiveCardSize(avail, 168.0, 242.0);
            if (Math.Abs(fittedW - _lastGridCardWidth) >= 2.0)
                RefreshAll();
        };
        _undoTimer = DispatcherQueue.CreateTimer();
        _undoTimer.Interval = TimeSpan.FromSeconds(6);
        _undoTimer.Tick += (_, _) =>
        {
            _undoTimer.Stop();
            _undoRemovedEntry = null;
            UndoRemoveBanner.Visibility = Visibility.Collapsed;
        };
        MainScrollViewer.ViewChanged += (_, _) =>
        {
            if (_pendingRestoreOffset <= 1.0 && IsLoaded && MainScrollViewer.ScrollableHeight > 10)
                _savedScrollOffset = MainScrollViewer.VerticalOffset;
            else if (_pendingRestoreOffset > 1.0 && Environment.TickCount64 > _restoreExpiresAtTicks)
                _pendingRestoreOffset = 0;
        };
        SavedGrid.SizeChanged += (_, _) => TryRestorePendingScroll();
        SavedList.SizeChanged += (_, _) => TryRestorePendingScroll();
        Loaded += (_, _) => TryRestorePendingScroll();
    }

    private void TryRestorePendingScroll()
    {
        if (_pendingRestoreOffset <= 1.0 || !IsLoaded) return;
        if (Environment.TickCount64 > _restoreExpiresAtTicks)
        {
            _pendingRestoreOffset = 0;
            return;
        }
        double scrollable = MainScrollViewer.ScrollableHeight;
        if (scrollable <= 1.0) return;

        double target = Math.Min(_pendingRestoreOffset, scrollable);
        MainScrollViewer.ChangeView(null, target, null, disableAnimation: true);
        if (scrollable >= _pendingRestoreOffset - 4.0 && Math.Abs(MainScrollViewer.VerticalOffset - _pendingRestoreOffset) <= 8.0)
            _pendingRestoreOffset = 0;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AppServices.Current.MyList.MyListUpdated += OnDataChanged;
        AppServices.Current.WatchHistory.HistoryUpdated += OnDataChanged;
        AppServices.Current.Catalog.CatalogUpdated += OnCatalogChanged;
        AppServices.Current.ProfileSync.ProfileUpdated += OnDataChanged;
        AppServices.Current.Theme.ThemeChanged += OnDataChanged;
        AppServices.Current.StorageAndPrefs.AppearancePrefsChanged += OnDataChanged;
        AppServices.Current.Notifications.InboxUpdated += OnNotificationsUpdated;

        UpdateNotificationBadge();
        var restoreTarget = _savedScrollOffset;
        if (restoreTarget > 10)
        {
            _pendingRestoreOffset = restoreTarget;
            _restoreExpiresAtTicks = Environment.TickCount64 + 1500;
        }
        else
        {
            _pendingRestoreOffset = 0;
        }
        RefreshAll();

        if (_pendingRestoreOffset > 10)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, TryRestorePendingScroll);
    }

    public void RefreshOnShellReturn()
    {
        var restoreTarget = _savedScrollOffset;
        if (restoreTarget > 10)
        {
            _pendingRestoreOffset = restoreTarget;
            _restoreExpiresAtTicks = Environment.TickCount64 + 1500;
        }
        RefreshAll();
        if (_pendingRestoreOffset > 10)
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, TryRestorePendingScroll);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_pendingRestoreOffset <= 1.0 || MainScrollViewer.VerticalOffset > 10)
            _savedScrollOffset = MainScrollViewer.VerticalOffset;
        _pendingRestoreOffset = 0;
        _undoTimer.Stop();
        AppServices.Current.MyList.MyListUpdated -= OnDataChanged;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnDataChanged;
        AppServices.Current.Catalog.CatalogUpdated -= OnCatalogChanged;
        AppServices.Current.ProfileSync.ProfileUpdated -= OnDataChanged;
        AppServices.Current.Theme.ThemeChanged -= OnDataChanged;
        AppServices.Current.StorageAndPrefs.AppearancePrefsChanged -= OnDataChanged;
        AppServices.Current.Notifications.InboxUpdated -= OnNotificationsUpdated;
    }

    private int _refreshPending;

    private void ScheduleCoalescedRefresh()
    {
        if (System.Threading.Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            System.Threading.Interlocked.Exchange(ref _refreshPending, 0);
            if (IsLoaded) RefreshAll();
        }))
        {
            System.Threading.Interlocked.Exchange(ref _refreshPending, 0);
        }
    }

    private void OnDataChanged() => ScheduleCoalescedRefresh();
    private void OnCatalogChanged(IReadOnlyList<MediaItem> _) => ScheduleCoalescedRefresh();
    private void OnNotificationsUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) UpdateNotificationBadge(); });
    private void OnFoldersFlyoutOpening(object sender, object e) => PopulateFoldersFlyout();
    private void OnSortFlyoutOpening(object sender, object e) => PopulateSortFlyout();
    private void OnBatchMoveFlyoutOpening(object sender, object e) => PopulateBatchMoveFlyout();

    private void UpdateNotificationBadge()
    {
        int unread = AppServices.Current.Notifications.UnreadCount;
        NotificationBadgePill.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationBadgeText.Text = unread > 9 ? "9+" : unread.ToString();
    }

    private void RefreshAll()
    {
        var myEntries = AppServices.Current.MyList.GetAllEntries()
            .Where(e => !string.IsNullOrWhiteSpace(e.MediaId))
            .GroupBy(e => e.MediaId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var historyMap = AppServices.Current.WatchHistory.GetAllRecent()
            .Where(h => !string.IsNullOrWhiteSpace(h.MediaId))
            .GroupBy(h => h.MediaId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var allSaved = AppServices.Current.Catalog.Items
            .Where(i => myEntries.ContainsKey(i.Id))
            .ToList();

        var favorites = allSaved.Where(i => myEntries[i.Id].IsFavorite).ToList();
        var completed = allSaved.Where(i =>
        {
            historyMap.TryGetValue(i.Id, out var p);
            return WatchHistoryService.IsMediaCompleted(p, i.Episodes.Count);
        }).ToList();
        var inProgress = allSaved.Where(i =>
        {
            if (!historyMap.TryGetValue(i.Id, out var p)) return false;
            return !WatchHistoryService.IsMediaCompleted(p, i.Episodes.Count) && p.PositionMs > 5_000;
        }).ToList();
        var watchLater = allSaved.Where(i =>
        {
            if (!historyMap.TryGetValue(i.Id, out var p)) return true;
            return !WatchHistoryService.IsMediaCompleted(p, i.Episodes.Count) && p.PositionMs <= 5_000;
        }).ToList();

        CountAllText.Text = allSaved.Count.ToString();
        CountFavText.Text = favorites.Count.ToString();
        CountProgressText.Text = inProgress.Count.ToString();
        CountWatchLaterText.Text = watchLater.Count.ToString();
        CountCompletedText.Text = completed.Count.ToString();
        CountFoldersText.Text = AppServices.Current.MyList.GetAllCollections().Count.ToString();

        ClearCompletedBtn.Visibility = completed.Count > 0 && (_savedStatusTab == "ALL" || _savedStatusTab == "COMPLETED")
            ? Visibility.Visible
            : Visibility.Collapsed;
        ClearCompletedBtn.Content = $"Clear Completed ({completed.Count})";

        UpdateDockVisuals();
        UpdateSortLabel();

        List<MediaItem> statusSlice = _savedCollection != "All"
            ? allSaved.Where(i => myEntries[i.Id].Collection.Equals(_savedCollection, StringComparison.OrdinalIgnoreCase)).ToList()
            : _savedStatusTab switch
            {
                "FAVORITES" => favorites,
                "IN_PROGRESS" => inProgress,
                "WATCH_LATER" => watchLater,
                "COMPLETED" => completed,
                _ => allSaved
            };

        if (_savedCollection != "All")
        {
            StatusDockGrid.Visibility = Visibility.Collapsed;
            ActiveFolderBar.Visibility = Visibility.Visible;
            ActiveFolderTitleText.Text = $"{_savedCollection} ({statusSlice.Count})";
            var isCustom = !MyListService.IsSystemCollection(_savedCollection);
            RenameFolderBtn.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
            DeleteFolderBtn.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            StatusDockGrid.Visibility = Visibility.Visible;
            ActiveFolderBar.Visibility = Visibility.Collapsed;
        }

        var typeSlice = _savedTypeFilter switch
        {
            "MOVIE" => statusSlice.Where(IsMovie).ToList(),
            "SERIES" => statusSlice.Where(i => !IsMovie(i)).ToList(),
            _ => statusSlice
        };

        BuildGenreChips(allSaved);
        var genreSlice = _savedGenre == "All"
            ? typeSlice
            : typeSlice.Where(i => i.Genres.Any(g => g.Equals(_savedGenre, StringComparison.OrdinalIgnoreCase))).ToList();

        var q = SearchBox.Text?.Trim() ?? string.Empty;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;
        UpdateAutocompleteSuggestions(allSaved, q);

        var searchSlice = string.IsNullOrEmpty(q)
            ? genreSlice
            : genreSlice.Where(i =>
                i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Genres.Any(g => g.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                i.ReleaseYear.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var sorted = ApplySorting(searchSlice, myEntries);

        // Prune batch selection to visible/saved IDs
        _selectedBatchIds.RemoveWhere(id => !myEntries.ContainsKey(id));
        BatchToolbar.Visibility = _isBatchMode ? Visibility.Visible : Visibility.Collapsed;
        BatchCountLabel.Text = $"{_selectedBatchIds.Count} selected";
        SelectAllBatchBtn.Content = sorted.Count > 0 && sorted.All(i => _selectedBatchIds.Contains(i.Id))
            ? "Deselect All"
            : "Select All";

        double avail = SavedGrid.ActualWidth > 160
            ? SavedGrid.ActualWidth
            : (ActualWidth > 160 ? ActualWidth - 64.0 : 1080.0);
        var (cardW, cardH) = HomePage.ComputeResponsiveCardSize(avail, 168.0, 242.0);
        _lastGridCardWidth = cardW;
        SavedGridLayout.MinItemWidth = cardW;

        var models = sorted.Select(i => ToCardModel(
            i,
            myEntries[i.Id],
            historyMap.GetValueOrDefault(i.Id),
            _isBatchMode,
            _selectedBatchIds.Contains(i.Id),
            cardW,
            cardH)).ToList();

        var sig = $"{_savedIsGridView}|{(int)cardW}|{_isBatchMode}|" + string.Join(",", models.Select(m =>
            $"{m.Item.Id}:{m.FolderName}:{m.FavGlyph}:{m.ProgressPct:F0}:{m.CheckMarkVisibility}:{m.Subtitle}"));
        if (!string.Equals(sig, _lastCardsSig, StringComparison.Ordinal))
        {
            _lastCardsSig = sig;
            SavedGrid.ItemsSource = models;
            SavedList.ItemsSource = models;
        }
        SavedGrid.Visibility = _savedIsGridView && models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SavedList.Visibility = !_savedIsGridView && models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        UpdateEmptyState(allSaved.Count, models.Count);
    }

    private static bool IsMovie(MediaItem i) =>
        i.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
        i.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
        i.Category.Equals("MOVIES", StringComparison.OrdinalIgnoreCase);

    private static List<MediaItem> ApplySorting(List<MediaItem> items, Dictionary<string, MyListEntry> entries)
    {
        IEnumerable<MediaItem> seq = (_savedSortCriterion, _savedSortAsc) switch
        {
            ("DATE", true) => items.OrderBy(i => entries[i.Id].AddedAtUtcMs),
            ("DATE", false) => items.OrderByDescending(i => entries[i.Id].AddedAtUtcMs),
            ("RATING", true) => items.OrderBy(i => HomeShelvesCalculator.ParseRating(i.Rating) <= 0 ? 999 : HomeShelvesCalculator.ParseRating(i.Rating)),
            ("RATING", false) => items.OrderByDescending(i => HomeShelvesCalculator.ParseRating(i.Rating)),
            ("YEAR", true) => items.OrderBy(i => int.TryParse(i.ReleaseYear, out var y) && y > 0 ? y : 9999),
            ("YEAR", false) => items.OrderByDescending(i => int.TryParse(i.ReleaseYear, out var y) ? y : 0),
            ("TITLE", true) => items.OrderByDescending(i => i.Title, StringComparer.OrdinalIgnoreCase), // Low to High = Z-A
            ("TITLE", false) => items.OrderBy(i => i.Title, StringComparer.OrdinalIgnoreCase), // High to Low = A-Z
            _ => items.OrderByDescending(i => entries[i.Id].AddedAtUtcMs)
        };
        return seq.ToList();
    }

    private void UpdateSortLabel()
    {
        SortLabelText.Text = (_savedSortCriterion, _savedSortAsc) switch
        {
            ("DATE", true) => "Oldest",
            ("DATE", false) => "Recent",
            ("RATING", true) => "Rating ↑",
            ("RATING", false) => "Rating ↓",
            ("YEAR", true) => "Year ↑",
            ("YEAR", false) => "Year ↓",
            ("TITLE", true) => "Z - A",
            ("TITLE", false) => "A - Z",
            _ => "Recent"
        };
    }

    private void UpdateEmptyState(int allSavedCount, int visibleCount)
    {
        EmptyPanel.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (visibleCount > 0) return;

        if (allSavedCount == 0)
        {
            EmptyIcon.Glyph = "\uE8A4";
            EmptyTitleText.Text = "Your watchlist is empty";
            EmptySubtitleText.Text = "Click \"+ My List\" or right-click any poster card on Home or Search to bookmark titles here.";
            EmptyActionBtn.Content = "→  Explore your next watch";
            EmptyActionBtn.Tag = "EXPLORE";
        }
        else if (_savedCollection != "All")
        {
            EmptyIcon.Glyph = "\uE8B7";
            EmptyTitleText.Text = $"\"{_savedCollection}\" folder is empty";
            EmptySubtitleText.Text = "Click + Add Show above or move any saved title into this shelf.";
            EmptyActionBtn.Content = "Show All Saved";
            EmptyActionBtn.Tag = "RESET";
        }
        else
        {
            (EmptyIcon.Glyph, EmptyTitleText.Text, EmptySubtitleText.Text) = _savedStatusTab switch
            {
                "FAVORITES" => ("\uEB52", "No favorites marked yet", "Click the heart button on any saved card to pin your all-time favorites."),
                "IN_PROGRESS" => ("\uE768", "Nothing currently in progress", "Start watching any saved movie, anime, or series to resume here."),
                "WATCH_LATER" => ("\uE823", "Queue is clear", "Unstarted saved titles appear here waiting for movie night."),
                "COMPLETED" => ("\uE73E", "No completed titles yet", "Finished movies and seasons show up here automatically."),
                _ => ("\uE71C", "No matching titles", "Try clearing your search box, genre chip, or content-type filter.")
            };
            EmptyActionBtn.Content = "Reset Filters";
            EmptyActionBtn.Tag = "RESET";
        }
    }

    private static MyListCardModel ToCardModel(
        MediaItem i,
        MyListEntry entry,
        PlaybackProgress? progress,
        bool isBatchMode,
        bool isSelected,
        double cardWidth,
        double posterHeight)
    {
        var validUrl = Uri.TryCreate(i.PosterUrl, UriKind.Absolute, out _) ? i.PosterUrl : null;
        var rating = string.IsNullOrWhiteSpace(i.Rating) ? string.Empty : $"★ {i.Rating}";
        var badge = FranchiseService.GetPosterBadge(i);

        var isComp = WatchHistoryService.IsMediaCompleted(progress, i.Episodes.Count);
        var isProg = progress is not null && !isComp && progress.PositionMs > 5_000;
        var pct = isComp
            ? 100.0
            : (isProg && progress!.DurationMs > 0
                ? Math.Clamp((double)progress.PositionMs / progress.DurationMs * 100.0, 2.0, 100.0)
                : 0.0);

        string subtitle;
        if (isProg)
        {
            long remainingMs = Math.Max(0L, progress!.DurationMs - progress.PositionMs);
            int remainingMin = (int)(remainingMs / 60_000L);
            string remText = remainingMin > 0 ? $"{remainingMin}m left" : "<1m left";
            if (!IsMovie(i))
            {
                var ordered = StreamHub.Windows.Data.Catalog.EpisodeOrderingService.NormalizeAndSort(i.Episodes);
                var matchedEp = ordered.FirstOrDefault(e => e.EpisodeNumber == progress.EpisodeNumber)
                    ?? (progress.EpisodeNumber >= 1 && progress.EpisodeNumber <= ordered.Count ? ordered[progress.EpisodeNumber - 1] : null);
                int epNum = matchedEp?.EpisodeNumber ?? Math.Max(1, progress.EpisodeNumber);
                subtitle = $"Ep {epNum} · {remText}";
            }
            else
            {
                subtitle = remText;
            }
        }
        else if (!entry.Collection.Equals("Favorites", StringComparison.OrdinalIgnoreCase) &&
                 !entry.Collection.Equals("Watchlist", StringComparison.OrdinalIgnoreCase))
        {
            subtitle = $"📁 {entry.Collection} · {i.ReleaseYear}".Trim(' ', '·');
        }
        else
        {
            var typeLbl = IsMovie(i) ? "Movie" : (string.IsNullOrWhiteSpace(i.Category) ? "Series" : i.Category);
            subtitle = $"{typeLbl} · {i.ReleaseYear}".Trim(' ', '·');
        }

        return new MyListCardModel(
            i,
            i.Title,
            validUrl,
            badge,
            string.IsNullOrWhiteSpace(badge) ? Visibility.Collapsed : Visibility.Visible,
            entry.Collection,
            rating,
            string.IsNullOrEmpty(rating) ? Visibility.Collapsed : Visibility.Visible,
            subtitle,
            entry.IsFavorite ? "♥" : "♡",
            entry.IsFavorite ? FavHeartBrush : SubtleFavBrush,
            pct,
            isComp ? CompletedBarBrush : ActivePrimaryBg,
            (isProg || isComp) ? Visibility.Visible : Visibility.Collapsed,
            isBatchMode && isSelected ? ActivePrimaryBg : CardIdleBorder,
            isSelected ? ActivePrimaryBg : CheckIdleBg,
            isSelected ? ActivePrimaryBg : CheckIdleBorder,
            isSelected ? Visibility.Visible : Visibility.Collapsed,
            isBatchMode ? Visibility.Visible : Visibility.Collapsed,
            isBatchMode ? Visibility.Collapsed : Visibility.Visible,
            cardWidth,
            posterHeight);
    }

    private void PopulateFoldersFlyout()
    {
        FoldersFlyoutPanel.Children.Clear();
        AddFlyoutHeader(FoldersFlyoutPanel, "SELECT SHELF FOLDER");
        AddFlyoutDivider(FoldersFlyoutPanel);

        var entries = AppServices.Current.MyList.GetAllEntries()
            .GroupBy(e => e.MediaId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        AddFolderChoiceRow(FoldersFlyoutPanel, "All Folders", entries.Count, _savedCollection == "All", false, () =>
        {
            _savedCollection = "All";
            FoldersFlyout.Hide();
            RefreshAll();
        });

        foreach (var col in AppServices.Current.MyList.GetAllCollections())
        {
            int count = entries.Values.Count(e => e.Collection.Equals(col, StringComparison.OrdinalIgnoreCase));
            bool active = _savedCollection.Equals(col, StringComparison.OrdinalIgnoreCase);
            bool isCustom = !MyListService.IsSystemCollection(col);
            var captured = col;
            AddFolderChoiceRow(FoldersFlyoutPanel, col, count, active, isCustom, () =>
            {
                _savedCollection = captured;
                FoldersFlyout.Hide();
                RefreshAll();
            });
        }

        AddFlyoutDivider(FoldersFlyoutPanel);
        AddFlyoutOptionButton(FoldersFlyoutPanel, "+ Create New Folder...", null, false, accent: true, () =>
        {
            FoldersFlyout.Hide();
            OnCreateFolderClicked(this, new RoutedEventArgs());
        });
    }

    private void PopulateSortFlyout()
    {
        SortFlyoutPanel.Children.Clear();

        // Android High-to-Low / Low-to-High pill header
        var dirBorder = new Border
        {
            CornerRadius = new CornerRadius(999),
            Background = new SolidColorBrush(ColorHelper.FromArgb(14, 255, 255, 255)),
            Padding = new Thickness(4),
            Margin = new Thickness(4, 4, 4, 2)
        };
        var dirGrid = new Grid { ColumnSpacing = 4 };
        dirGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var descBtn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            Content = "High to Low",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 6, 8, 6),
            FontSize = 11.5,
            FontWeight = !_savedSortAsc ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
            Background = !_savedSortAsc ? ActivePrimaryBg : ChipIdleBg,
            Foreground = !_savedSortAsc ? ActivePrimaryFg : FlyoutSubFg,
            BorderThickness = new Thickness(0)
        };
        descBtn.Click += (_, _) =>
        {
            _savedSortAsc = false;
            PopulateSortFlyout();
            RefreshAll();
        };

        var ascBtn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            Content = "Low to High",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 6, 8, 6),
            FontSize = 11.5,
            FontWeight = _savedSortAsc ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
            Background = _savedSortAsc ? ActivePrimaryBg : ChipIdleBg,
            Foreground = _savedSortAsc ? ActivePrimaryFg : FlyoutSubFg,
            BorderThickness = new Thickness(0)
        };
        ascBtn.Click += (_, _) =>
        {
            _savedSortAsc = true;
            PopulateSortFlyout();
            RefreshAll();
        };

        Grid.SetColumn(descBtn, 0);
        Grid.SetColumn(ascBtn, 1);
        dirGrid.Children.Add(descBtn);
        dirGrid.Children.Add(ascBtn);
        dirBorder.Child = dirGrid;
        SortFlyoutPanel.Children.Add(dirBorder);

        AddFlyoutDivider(SortFlyoutPanel);

        var criteria = new (string Key, string Label)[]
        {
            ("DATE", "Recently Saved"),
            ("RATING", "Rating"),
            ("YEAR", "Release Year"),
            ("TITLE", "Alphabetical (A - Z)")
        };

        foreach (var (key, label) in criteria)
        {
            var captured = key;
            AddFlyoutOptionButton(SortFlyoutPanel, label, null, _savedSortCriterion == key, accent: false, () =>
            {
                _savedSortCriterion = captured;
                SortFlyout.Hide();
                RefreshAll();
            });
        }
    }

    private void PopulateBatchMoveFlyout()
    {
        BatchMovePanel.Children.Clear();
        AddFlyoutHeader(BatchMovePanel, "MOVE SELECTED TO FOLDER");
        AddFlyoutDivider(BatchMovePanel);

        foreach (var col in AppServices.Current.MyList.GetAllCollections())
        {
            var captured = col;
            AddFlyoutOptionButton(BatchMovePanel, $"📁  {col}", null, false, accent: false, () =>
            {
                AppServices.Current.MyList.SetCollectionBatch(_selectedBatchIds, captured);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                BatchMoveFlyout.Hide();
                ExitBatchMode();
            });
        }

        AddFlyoutDivider(BatchMovePanel);
        AddFlyoutOptionButton(BatchMovePanel, "+ Create & Move to New Folder...", null, false, accent: true, async () =>
        {
            BatchMoveFlyout.Hide();
            var name = await MediaContextMenuHelper.PromptNewFolderNameAsync(XamlRoot);
            if (string.IsNullOrWhiteSpace(name)) return;
            AppServices.Current.MyList.SetCollectionBatch(_selectedBatchIds, name);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            ExitBatchMode();
        });
    }

    private void AddFolderChoiceRow(
        StackPanel panel,
        string name,
        int count,
        bool isSelected,
        bool isCustom,
        Action onSelect)
    {
        var rowGrid = new Grid { ColumnSpacing = 6 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (isCustom)
        {
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        AddFlyoutOptionButtonToGrid(rowGrid, 0, name, count.ToString(), isSelected, onSelect);

        if (isCustom)
        {
            var renBtn = new Button
            {
                Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
                Content = "✎",
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = ChipIdleBg,
                Foreground = FlyoutSubFg,
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(renBtn, "Rename folder");
            renBtn.Click += (_, _) =>
            {
                _savedCollection = name;
                FoldersFlyout.Hide();
                OnRenameFolderClicked(this, new RoutedEventArgs());
            };
            Grid.SetColumn(renBtn, 1);
            rowGrid.Children.Add(renBtn);

            var delBtn = new Button
            {
                Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
                Content = "🗑",
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = ChipIdleBg,
                Foreground = FlyoutDangerFg,
                BorderThickness = new Thickness(0)
            };
            ToolTipService.SetToolTip(delBtn, "Delete folder");
            delBtn.Click += (_, _) =>
            {
                _savedCollection = name;
                FoldersFlyout.Hide();
                OnDeleteFolderClicked(this, new RoutedEventArgs());
            };
            Grid.SetColumn(delBtn, 2);
            rowGrid.Children.Add(delBtn);
        }

        panel.Children.Add(rowGrid);
    }

    private void AddFlyoutOptionButtonToGrid(Grid grid, int col, string title, string? countBadge, bool isSelected, Action onClick)
    {
        var inner = BuildOptionGrid(title, countBadge, isSelected, accent: false);
        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(10),
            Background = isSelected ? FlyoutSelectedBg : ChipIdleBg,
            BorderThickness = new Thickness(0),
            Content = inner
        };
        btn.Click += (_, _) => onClick();
        Grid.SetColumn(btn, col);
        grid.Children.Add(btn);
    }

    private static void AddFlyoutHeader(StackPanel panel, string text)
    {
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold,
            CharacterSpacing = 110,
            Foreground = FlyoutHeaderFg,
            Margin = new Thickness(10, 6, 10, 4)
        });
    }

    private static void AddFlyoutDivider(StackPanel panel)
    {
        panel.Children.Add(new Border
        {
            Height = 1,
            Background = FlyoutDividerBrush,
            Margin = new Thickness(6, 3, 6, 3)
        });
    }

    private static Grid BuildOptionGrid(string title, string? rightMeta, bool isSelected, bool accent)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = isSelected || accent ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = accent ? FlyoutAccentFg : FlyoutOptionFg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(text, 0);
        grid.Children.Add(text);

        if (!string.IsNullOrEmpty(rightMeta) || isSelected)
        {
            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            if (!string.IsNullOrEmpty(rightMeta))
            {
                rightStack.Children.Add(new TextBlock { Text = rightMeta, FontSize = 11.5, Foreground = FlyoutSubFg, VerticalAlignment = VerticalAlignment.Center });
            }
            if (isSelected)
            {
                rightStack.Children.Add(new TextBlock { Text = "✓", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = FlyoutCheckFg, VerticalAlignment = VerticalAlignment.Center });
            }
            Grid.SetColumn(rightStack, 1);
            grid.Children.Add(rightStack);
        }

        return grid;
    }

    private void AddFlyoutOptionButton(StackPanel panel, string title, string? rightMeta, bool isSelected, bool accent, Action onClick)
    {
        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(10),
            Background = isSelected ? FlyoutSelectedBg : ChipIdleBg,
            BorderThickness = new Thickness(0),
            Content = BuildOptionGrid(title, rightMeta, isSelected, accent)
        };
        btn.Click += (_, _) => onClick();
        panel.Children.Add(btn);
    }

    private void UpdateDockVisuals()
    {
        foreach (var btn in new[] { TabAllBtn, TabFavBtn, TabInProgressBtn, TabWatchLaterBtn, TabCompletedBtn })
        {
            var on = btn.Tag?.ToString() == _savedStatusTab && _savedCollection == "All";
            btn.Background = on ? PeachActiveBg : DockIdleBg;
            btn.Foreground = on ? PeachActiveFg : DockIdleFg;
            btn.BorderBrush = on ? PeachActiveBg : DockIdleBorder;
        }

        foreach (var btn in new[] { TypeAllBtn, TypeMovieBtn, TypeSeriesBtn })
        {
            var on = btn.Tag?.ToString() == _savedTypeFilter;
            btn.Background = on ? ActivePrimaryBg : ChipIdleBg;
            btn.Foreground = on ? ActivePrimaryFg : ChipIdleFg;
        }

        BatchModeBtn.Background = _isBatchMode ? ActivePrimaryBg : DockIdleBg;
        BatchModeBtn.Foreground = _isBatchMode ? ActivePrimaryFg : DockIdleFg;
        BatchModeBtn.BorderBrush = _isBatchMode ? ActivePrimaryBg : DockIdleBorder;

        FoldersTabLabelText.Text = _savedCollection == "All" ? "Folders" : _savedCollection;
        ViewToggleIcon.Glyph = _savedIsGridView ? "\uE8FD" : "\uE80A";
    }

    private void BuildGenreChips(List<MediaItem> allSaved)
    {
        if (allSaved.Count < 3)
        {
            _savedGenre = "All";
            GenreChipsControl.Visibility = Visibility.Collapsed;
            return;
        }

        var genres = new List<string> { "All" };
        foreach (var g in allSaved.SelectMany(i => i.Genres).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12))
            genres.Add(g.Trim());

        if (!genres.Any(g => g.Equals(_savedGenre, StringComparison.OrdinalIgnoreCase)))
            _savedGenre = "All";

        var gSig = $"{_savedGenre}|" + string.Join(",", genres);
        if (!string.Equals(gSig, _lastGenresSig, StringComparison.Ordinal))
        {
            _lastGenresSig = gSig;
            var active = ActivePrimaryBg;
            GenreChipsControl.ItemsSource = genres.Select(g =>
            {
                var on = g.Equals(_savedGenre, StringComparison.OrdinalIgnoreCase);
                return new GenreChipModel(g, g, on ? active : DockIdleBg, on ? ActivePrimaryFg : ChipIdleFg, on ? active : ChipIdleBorder);
            }).ToList();
        }
        GenreChipsControl.Visibility = Visibility.Visible;
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
        bool inTextBox = focused is TextBox or PasswordBox;
        if (!inTextBox && e.Key == (global::Windows.System.VirtualKey)191) // '/' key focuses search
        {
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _activeAutoIndex = -1;
        RefreshAll();
    }

    private void OnSearchBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Down && _currentAutoSuggestions.Count > 0)
        {
            _activeAutoIndex = (_activeAutoIndex + 1) % _currentAutoSuggestions.Count;
            RenderAutocompleteChips();
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.Up && _currentAutoSuggestions.Count > 0)
        {
            _activeAutoIndex = _activeAutoIndex <= 0 ? _currentAutoSuggestions.Count - 1 : _activeAutoIndex - 1;
            RenderAutocompleteChips();
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.Enter)
        {
            if (_activeAutoIndex >= 0 && _activeAutoIndex < _currentAutoSuggestions.Count)
            {
                var picked = _currentAutoSuggestions[_activeAutoIndex];
                _activeAutoIndex = -1;
                SearchBox.Text = picked;
                SearchBox.SelectionStart = picked.Length;
            }
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.Escape && !string.IsNullOrEmpty(SearchBox.Text))
        {
            _activeAutoIndex = -1;
            SearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e)
    {
        _activeAutoIndex = -1;
        SearchBox.Text = string.Empty;
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void OnAutocompleteClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string lbl)
        {
            _activeAutoIndex = -1;
            SearchBox.Text = lbl;
            SearchBox.SelectionStart = lbl.Length;
            SearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateAutocompleteSuggestions(List<MediaItem> allSaved, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || allSaved.Count == 0)
        {
            _currentAutoSuggestions.Clear();
            _activeAutoIndex = -1;
            AutocompleteScroll.Visibility = Visibility.Collapsed;
            return;
        }

        var candidates = allSaved
            .SelectMany(i => i.Genres.Prepend(i.Title))
            .Where(t => !string.IsNullOrWhiteSpace(t) &&
                        t.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(t.Trim(), query, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ThenBy(t => t.Length)
            .Take(8)
            .ToList();

        _currentAutoSuggestions = candidates;
        if (_activeAutoIndex >= candidates.Count) _activeAutoIndex = -1;
        RenderAutocompleteChips();
    }

    private void RenderAutocompleteChips()
    {
        if (_currentAutoSuggestions.Count == 0)
        {
            AutocompleteControl.ItemsSource = null;
            AutocompleteScroll.Visibility = Visibility.Collapsed;
            return;
        }

        AutocompleteControl.ItemsSource = _currentAutoSuggestions
            .Select((label, idx) =>
            {
                bool active = idx == _activeAutoIndex;
                return new MyListAutocompleteChip(
                    label,
                    active ? AutoSelectedBg : AutoNormalBg,
                    active ? AutoSelectedFg : ChipIdleFg,
                    active ? AutoSelectedBorder : AutoNormalBorder);
            })
            .ToList();
        AutocompleteScroll.Visibility = Visibility.Visible;
    }

    private void OnStatusTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tab)
        {
            _savedCollection = "All";
            _savedStatusTab = tab;
            RefreshAll();
        }
    }

    private void OnExitFolderClicked(object sender, RoutedEventArgs e)
    {
        _savedCollection = "All";
        _savedStatusTab = "ALL";
        RefreshAll();
    }

    private async void OnAddShowToFolderClicked(object sender, RoutedEventArgs e)
    {
        if (_savedCollection == "All" || XamlRoot is null) return;
        var myEntries = AppServices.Current.MyList.GetAllEntries()
            .GroupBy(x => x.MediaId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var allCandidates = AppServices.Current.Catalog.Items
            .Where(i => !myEntries.TryGetValue(i.Id, out var existing) || !existing.Collection.Equals(_savedCollection, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => myEntries.ContainsKey(i.Id))
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var container = new StackPanel { Spacing = 10, Width = 440 };
        var filterBox = new TextBox { PlaceholderText = "Search shows to add..." };
        var list = new StackPanel { Spacing = 6 };
        var emptyLbl = new TextBlock
        {
            Text = allCandidates.Count == 0
                ? $"Every catalog title is already saved in \"{_savedCollection}\"."
                : "No matching shows found.",
            FontSize = 12.5,
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(200, 148, 163, 184)),
            Visibility = allCandidates.Count == 0 ? Visibility.Visible : Visibility.Collapsed
        };
        var picks = new List<(string MediaId, string Title, CheckBox Box)>();
        foreach (var c in allCandidates)
        {
            var cb = new CheckBox
            {
                Content = myEntries.ContainsKey(c.Id) ? $"{c.Title} (in {myEntries[c.Id].Collection})" : c.Title,
                MinHeight = 30
            };
            picks.Add((c.Id, c.Title, cb));
            if (list.Children.Count < 80)
                list.Children.Add(cb);
        }
        filterBox.TextChanged += (_, _) =>
        {
            var q = filterBox.Text.Trim();
            list.Children.Clear();
            int shown = 0;
            foreach (var p in picks)
            {
                if (string.IsNullOrEmpty(q) || p.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    list.Children.Add(p.Box);
                    if (++shown >= 80) break;
                }
            }
            emptyLbl.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        container.Children.Add(filterBox);
        container.Children.Add(emptyLbl);
        container.Children.Add(new ScrollViewer { MaxHeight = 300, Content = list });

        var dlg = new ContentDialog
        {
            Title = $"Add Shows to \"{_savedCollection}\"",
            Content = container,
            PrimaryButtonText = "Add Selected",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark
        };

        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            foreach (var (id, _, cb) in picks)
            {
                if (cb.IsChecked == true)
                    AppServices.Current.MyList.SetCollection(id, _savedCollection);
            }
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            RefreshAll();
        }
    }

    private async void OnCreateFolderClicked(object sender, RoutedEventArgs e)
    {
        var name = await MediaContextMenuHelper.PromptNewFolderNameAsync(XamlRoot);
        if (string.IsNullOrWhiteSpace(name)) return;
        if (!AppServices.Current.MyList.AddCustomCollection(name))
        {
            await ShowFolderValidationAlertAsync($"Cannot create folder \"{name}\" (name is reserved, exceeds 40 characters, or already exists).");
            return;
        }
        _savedCollection = name.Trim();
        RefreshAll();
    }

    private async void OnRenameFolderClicked(object sender, RoutedEventArgs e)
    {
        if (_savedCollection == "All" || MyListService.IsSystemCollection(_savedCollection) || XamlRoot is null) return;
        var input = new TextBox { Text = _savedCollection, MaxLength = 40 };
        var dlg = new ContentDialog
        {
            Title = "Rename Folder",
            Content = input,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            var newName = input.Text.Trim();
            if (!AppServices.Current.MyList.RenameCustomCollection(_savedCollection, newName))
            {
                await ShowFolderValidationAlertAsync($"Cannot rename folder to \"{newName}\" (reserved name, invalid length, or duplicate).");
                return;
            }
            _savedCollection = newName;
            RefreshAll();
        }
    }

    private async System.Threading.Tasks.Task ShowFolderValidationAlertAsync(string message)
    {
        await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, new ContentDialog
        {
            Title = "Invalid Folder Name",
            Content = message,
            CloseButtonText = "OK",
            RequestedTheme = ElementTheme.Dark
        });
    }

    private async void OnDeleteFolderClicked(object sender, RoutedEventArgs e)
    {
        if (_savedCollection == "All" || MyListService.IsSystemCollection(_savedCollection) || XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = $"Delete \"{_savedCollection}\"?",
            Content = "Saved shows inside this folder will be moved back to Favorites (not deleted).",
            PrimaryButtonText = "Delete Folder",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            AppServices.Current.MyList.DeleteCustomCollection(_savedCollection);
            _savedCollection = "All";
            _savedStatusTab = "ALL";
            RefreshAll();
        }
    }

    private async void OnClearCompletedClicked(object sender, RoutedEventArgs e)
    {
        var historyMap = AppServices.Current.WatchHistory.GetAllRecent().ToDictionary(h => h.MediaId, StringComparer.OrdinalIgnoreCase);
        var compIds = AppServices.Current.Catalog.Items
            .Where(i => AppServices.Current.MyList.Contains(i.Id) &&
                        WatchHistoryService.IsMediaCompleted(historyMap.GetValueOrDefault(i.Id), i.Episodes.Count))
            .Select(i => i.Id)
            .ToList();
        if (compIds.Count == 0 || XamlRoot is null) return;

        var dlg = new ContentDialog
        {
            Title = $"Remove {compIds.Count} completed titles?",
            Content = "Completed titles will be removed from My List (watch history stays intact).",
            PrimaryButtonText = "Clear Completed",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            AppServices.Current.MyList.ClearCompletedItems(compIds);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            RefreshAll();
        }
    }

    private void OnTypeFilterClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string t)
        {
            _savedTypeFilter = t;
            RefreshAll();
        }
    }

    private void OnToggleViewModeClicked(object sender, RoutedEventArgs e)
    {
        _savedIsGridView = !_savedIsGridView;
        RefreshAll();
    }

    private void OnGenreChipClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string g)
        {
            _savedGenre = g;
            RefreshAll();
        }
    }

    private void OnToggleBatchModeClicked(object sender, RoutedEventArgs e)
    {
        if (_isBatchMode) ExitBatchMode();
        else
        {
            _isBatchMode = true;
            _selectedBatchIds.Clear();
            RefreshAll();
        }
    }

    private void OnExitBatchModeClicked(object sender, RoutedEventArgs e) => ExitBatchMode();

    private void ExitBatchMode()
    {
        _isBatchMode = false;
        _selectedBatchIds.Clear();
        RefreshAll();
    }

    private void OnSelectAllBatchClicked(object sender, RoutedEventArgs e)
    {
        var current = (SavedGrid.ItemsSource as IEnumerable<MyListCardModel>)?.Select(m => m.Item.Id).ToList() ?? new List<string>();
        bool allSelected = current.Count > 0 && current.All(id => _selectedBatchIds.Contains(id));
        if (allSelected) _selectedBatchIds.Clear();
        else
        {
            foreach (var id in current) _selectedBatchIds.Add(id);
        }
        RefreshAll();
    }

    private void OnBatchFavoriteClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedBatchIds.Count == 0) return;
        AppServices.Current.MyList.ToggleFavoriteBatch(_selectedBatchIds);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        ExitBatchMode();
    }

    private async void OnBatchRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (_selectedBatchIds.Count == 0 || XamlRoot is null) return;
        int count = _selectedBatchIds.Count;
        var dlg = new ContentDialog
        {
            Title = $"Remove {count} {(count == 1 ? "title" : "titles")}?",
            Content = "Selected titles will be removed from your My List and custom folders.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            AppServices.Current.MyList.RemoveBatch(_selectedBatchIds);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            ExitBatchMode();
        }
    }

    private void OnSavedCardClicked(ClickableSurface surface)
    {
        if (surface.Tag is not MyListCardModel model) return;
        if (_isBatchMode)
        {
            if (!_selectedBatchIds.Add(model.Item.Id))
                _selectedBatchIds.Remove(model.Item.Id);
            RefreshAll();
            return;
        }
        MainWindow.ActiveInstance?.OpenDetails(model.Item);
    }

    private void OnSavedCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_isBatchMode) return;
        if (IsInsideButton(e.OriginalSource as DependencyObject, sender as DependencyObject)) return;
        if (sender is FrameworkElement fe && fe.Tag is MyListCardModel model && XamlRoot is not null)
        {
            e.Handled = true;
            var flyout = MediaContextMenuHelper.CreateMediaQuickActionsFlyout(model.Item, XamlRoot, RefreshAll);
            flyout.ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(fe) });
        }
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

    private void OnQuickPlayRowClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not MediaItem item) return;
        var prog = AppServices.Current.WatchHistory.GetProgress(item.Id);
        if (prog is not null && prog.PositionMs > 5_000)
        {
            var ordered = Data.Catalog.EpisodeOrderingService.NormalizeAndSort(item.Episodes);
            int idx = ordered.Count > 0
                ? ordered.FindIndex(ep => ep.EpisodeNumber == prog.EpisodeNumber ||
                    (!string.IsNullOrWhiteSpace(prog.EpisodeTitle) && ep.Title.Equals(prog.EpisodeTitle, StringComparison.OrdinalIgnoreCase)))
                : 0;
            MainWindow.ActiveInstance?.OpenPlayerFromContinueWatching(item, Math.Max(0, idx));
        }
        else
        {
            MainWindow.ActiveInstance?.OpenPlayer(item, 0);
        }
    }

    private void OnMoveFolderCardClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not MediaItem item) return;

        var flyout = new Flyout
        {
            FlyoutPresenterStyle = (Style)Resources["ShM3eFlyoutPresenterStyle"]
        };
        var panel = new StackPanel { Spacing = 2, MinWidth = 220 };
        AddFlyoutHeader(panel, "MOVE TO FOLDER");
        AddFlyoutDivider(panel);

        var currentCol = AppServices.Current.MyList.GetCollection(item.Id);
        foreach (var col in AppServices.Current.MyList.GetAllCollections())
        {
            var captured = col;
            bool active = col.Equals(currentCol, StringComparison.OrdinalIgnoreCase);
            AddFlyoutOptionButton(panel, $"📁  {col}", null, active, accent: false, () =>
            {
                AppServices.Current.MyList.SetCollection(item.Id, captured);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                flyout.Hide();
            });
        }

        AddFlyoutDivider(panel);
        AddFlyoutOptionButton(panel, "+ Move to New Folder...", null, false, accent: true, async () =>
        {
            flyout.Hide();
            if (XamlRoot is null) return;
            var name = await MediaContextMenuHelper.PromptNewFolderNameAsync(XamlRoot);
            if (string.IsNullOrWhiteSpace(name)) return;
            AppServices.Current.MyList.SetCollection(item.Id, name);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        });

        flyout.Content = new ScrollViewer { MaxHeight = 290, Content = panel };
        flyout.ShowAt(btn);
    }

    private void OnToggleFavClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is MediaItem item)
        {
            AppServices.Current.MyList.ToggleFavorite(item.Id);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
    }

    private void OnRemoveItemClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is MediaItem item)
        {
            _undoRemovedEntry = AppServices.Current.MyList.GetEntry(item.Id);
            _undoRemovedTitle = item.Title;
            AppServices.Current.MyList.Remove(item.Id);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            if (_undoRemovedEntry is not null)
            {
                UndoRemoveText.Text = $"Removed \"{_undoRemovedTitle}\" from My List.";
                UndoRemoveBanner.Visibility = Visibility.Visible;
                _undoTimer.Stop();
                _undoTimer.Start();
            }
        }
    }

    private void OnUndoRemoveClicked(object sender, RoutedEventArgs e)
    {
        _undoTimer.Stop();
        if (_undoRemovedEntry is { } entry)
        {
            AppServices.Current.MyList.SetCollection(entry.MediaId, entry.Collection, entry.IsFavorite);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            _undoRemovedEntry = null;
        }
        UndoRemoveBanner.Visibility = Visibility.Collapsed;
        RefreshAll();
    }

    private void OnDismissUndoClicked(object sender, RoutedEventArgs e)
    {
        _undoTimer.Stop();
        _undoRemovedEntry = null;
        UndoRemoveBanner.Visibility = Visibility.Collapsed;
    }

    private void OnExploreClicked(object sender, RoutedEventArgs e)
    {
        if (EmptyActionBtn.Tag?.ToString() == "RESET")
        {
            _savedCollection = "All";
            _savedStatusTab = "ALL";
            _savedTypeFilter = "ALL";
            _savedGenre = "All";
            _savedScrollOffset = 0;
            _activeAutoIndex = -1;
            SearchBox.Text = string.Empty;
            RefreshAll();
        }
        else
        {
            MainWindow.ActiveInstance?.NavigateToShellSection("search");
        }
    }

    private void OnOpenNotificationsClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("notifications");

    private void OnOpenHomeClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("home");

    private void OnOpenSearchClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("search");

    private void OnOpenDownloadsClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("downloads");
}
