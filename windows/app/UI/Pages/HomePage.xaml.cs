using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.UI.Controls;
using StreamHub.Windows.UI.Dialogs;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class HomePage : Page
{
    private static string _persistedCategory = "ALL";
    private static CatalogSortOrder _persistedSortOrder = CatalogSortOrder.NewestFirst;
    private static double _savedScrollOffset;
    private double _pendingRestoreOffset;
    private long _restoreExpiresAtTicks;
    private int _lastCompletedDownloadsCount = -1;
    private bool _needsRenderOnLoad;

    private string _selectedCategory = _persistedCategory;
    private CatalogSortOrder _sortOrder = _persistedSortOrder;
    private PlaybackProgress? _undoRemovedProgress;
    private List<PlaybackProgress>? _undoClearedAllProgress;
    private readonly DispatcherQueueTimer _undoTimer;
    private Storyboard? _indicatorStoryboard;

    private static readonly Brush InactiveSegmentBg = new SolidColorBrush(ColorHelper.FromArgb(255, 21, 22, 32));
    private static readonly Brush InactiveSegmentBorder = new SolidColorBrush(ColorHelper.FromArgb(24, 255, 255, 255));
    private static readonly Brush TransparentBrush = new SolidColorBrush(Colors.Transparent);
    private static readonly Brush InactivePillFg = new SolidColorBrush(ColorHelper.FromArgb(255, 178, 180, 196));

    public HomePage()
    {
        InitializeComponent();
        _undoTimer = DispatcherQueue.CreateTimer();
        _undoTimer.Interval = TimeSpan.FromSeconds(5);
        _undoTimer.IsRepeating = false;
        _undoTimer.Tick += (_, _) => HideUndoBanner();

        UpdateGreeting();
        SizeChanged += OnPageSizeChanged;
        CategoryRailGrid.SizeChanged += (_, _) => UpdateCategoryPillStyles(animate: false);
        HomeScrollViewer.ViewChanged += (_, e) =>
        {
            MarqueeTextControl.NotifyScrollingActivity(DispatcherQueue);
            if (_pendingRestoreOffset <= 1.0 && IsLoaded && HomeScrollViewer.ScrollableHeight > 10)
                _savedScrollOffset = HomeScrollViewer.VerticalOffset;
            else if (_pendingRestoreOffset > 1.0 && Environment.TickCount64 > _restoreExpiresAtTicks)
                _pendingRestoreOffset = 0;
        };
        ShelvesStack.SizeChanged += (_, _) => TryRestorePendingScroll();
        Loaded += (_, _) =>
        {
            if (_needsRenderOnLoad)
            {
                _needsRenderOnLoad = false;
                RenderAll();
            }
            UpdateCategoryPillStyles(animate: false);
            TryRestorePendingScroll();
        };
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        bool compact = w > 0 && w < 1080;
        bool narrow = w > 0 && w < 720;
        StickyTopBar.Padding = narrow ? new Thickness(14, 10, 14, 10) : new Thickness(28, 14, 28, 12);
        HomeScrollViewer.Padding = narrow ? new Thickness(14, 12, 14, 28) : new Thickness(28, 16, 28, 36);
        TopCommandGrid.RowDefinitions.Clear();
        if (compact)
        {
            RightActionsCol.Width = GridLength.Auto;
            TopCommandGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TopCommandGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(CategoryRailCluster, 1);
            Grid.SetColumn(CategoryRailCluster, 0);
            Grid.SetColumnSpan(CategoryRailCluster, 3);
            CategoryRailCluster.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            RightActionsCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(CategoryRailCluster, 0);
            Grid.SetColumn(CategoryRailCluster, 1);
            Grid.SetColumnSpan(CategoryRailCluster, 1);
            CategoryRailCluster.HorizontalAlignment = HorizontalAlignment.Center;
        }
    }

    internal static (Duration Duration, EasingFunctionBase Easing) GetTabIndicatorMotion()
    {
        return AppServices.Current.StorageAndPrefs.TabViscosityMode switch
        {
            "HoneyViscous" => (new Duration(TimeSpan.FromMilliseconds(500)), new CubicEase { EasingMode = EasingMode.EaseInOut }),
            "SnappyM3E" => (new Duration(TimeSpan.FromMilliseconds(160)), new QuadraticEase { EasingMode = EasingMode.EaseOut }),
            _ => (new Duration(TimeSpan.FromMilliseconds(320)), new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 })
        };
    }

    internal static (double Width, double Height) ComputeResponsiveCardSize(double availWidth, double baseWidth, double baseHeight)
    {
        const double colGap = 14.0;
        double avail = availWidth > 160 ? availWidth : 1080.0;
        int configuredCols = AppServices.Current.StorageAndPrefs.CatalogGridColumns;
        int cols = configuredCols >= 3
            ? (avail < 560 ? Math.Min(configuredCols, 2) : (avail < 760 ? Math.Min(configuredCols, 3) : configuredCols))
            : Math.Max(2, (int)Math.Floor((avail + colGap) / (Math.Max(120.0, baseWidth) + colGap)));
        double fittedW = Math.Max(110.0, Math.Floor((avail - (cols - 1) * colGap) / cols));
        double ratio = baseWidth > 0 ? baseHeight / baseWidth : 1.44;
        return (fittedW, Math.Round(fittedW * ratio));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _selectedCategory = _persistedCategory;
        _sortOrder = _persistedSortOrder;
        AppServices.Current.Catalog.CatalogUpdated += OnCatalogUpdated;
        AppServices.Current.Catalog.BroadcastUpdated += OnBroadcastUpdated;
        AppServices.Current.Catalog.SyncStateChanged += OnSyncStateChanged;
        AppServices.Current.WatchHistory.HistoryUpdated += OnUserStateUpdated;
        AppServices.Current.MyList.MyListUpdated += OnUserStateUpdated;
        AppServices.Current.Downloads.DownloadsUpdated += OnDownloadsChanged;
        AppServices.Current.StorageAndPrefs.AppearancePrefsChanged += OnUserStateUpdated;
        AppServices.Current.Notifications.InboxUpdated += OnNotificationsUpdated;
        AppServices.Current.Theme.ThemeChanged += OnThemeUpdated;
        UpdateNotificationBadge();
        UpdateCategoryPillStyles(animate: false);
        UpdateSortButtonVisual();
        _lastCompletedDownloadsCount = CountCompletedDownloads();
        var restoreOffset = _savedScrollOffset;
        if (restoreOffset > 10)
        {
            _pendingRestoreOffset = restoreOffset;
            _restoreExpiresAtTicks = Environment.TickCount64 + 1500;
        }
        else
        {
            _pendingRestoreOffset = 0;
        }
        _needsRenderOnLoad = false;
        RenderAll();
        _ = AppServices.Current.ProfileSync.PullAndMergeAsync();

        if (_pendingRestoreOffset > 10)
        {
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, TryRestorePendingScroll);
        }
    }

    public void RefreshOnShellReturn()
    {
        _ = AppServices.Current.ProfileSync.PullAndMergeAsync();
        _ = AppServices.Current.Catalog.RefreshBroadcastAsync();
        var restoreOffset = _savedScrollOffset;
        if (restoreOffset > 10)
        {
            _pendingRestoreOffset = restoreOffset;
            _restoreExpiresAtTicks = Environment.TickCount64 + 1500;
        }
        if (!IsLoaded)
        {
            _needsRenderOnLoad = true;
            return;
        }
        _needsRenderOnLoad = false;
        RenderAll();
        if (_pendingRestoreOffset > 10)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, TryRestorePendingScroll);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_pendingRestoreOffset <= 1.0 || HomeScrollViewer.VerticalOffset > 10)
            _savedScrollOffset = HomeScrollViewer.VerticalOffset;
        _pendingRestoreOffset = 0;
        _undoTimer.Stop();
        AppServices.Current.Catalog.CatalogUpdated -= OnCatalogUpdated;
        AppServices.Current.Catalog.BroadcastUpdated -= OnBroadcastUpdated;
        AppServices.Current.Catalog.SyncStateChanged -= OnSyncStateChanged;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnUserStateUpdated;
        AppServices.Current.MyList.MyListUpdated -= OnUserStateUpdated;
        AppServices.Current.Downloads.DownloadsUpdated -= OnDownloadsChanged;
        AppServices.Current.StorageAndPrefs.AppearancePrefsChanged -= OnUserStateUpdated;
        AppServices.Current.Notifications.InboxUpdated -= OnNotificationsUpdated;
        AppServices.Current.Theme.ThemeChanged -= OnThemeUpdated;
    }

    private void TryRestorePendingScroll()
    {
        if (_pendingRestoreOffset <= 1.0 || !IsLoaded) return;
        if (Environment.TickCount64 > _restoreExpiresAtTicks)
        {
            _pendingRestoreOffset = 0;
            return;
        }
        double scrollable = HomeScrollViewer.ScrollableHeight;
        if (scrollable <= 1.0) return;

        double target = Math.Min(_pendingRestoreOffset, scrollable);
        HomeScrollViewer.ChangeView(null, target, null, disableAnimation: true);
        if (scrollable >= _pendingRestoreOffset - 4.0 && Math.Abs(HomeScrollViewer.VerticalOffset - _pendingRestoreOffset) <= 8.0)
            _pendingRestoreOffset = 0;
    }

    private static int CountCompletedDownloads() =>
        AppServices.Current.Downloads.GetAll().Count(d => d.Status == DownloadItemStatus.Completed);

    private void OnDownloadsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        var completedCount = CountCompletedDownloads();
        if (completedCount == _lastCompletedDownloadsCount) return;
        _lastCompletedDownloadsCount = completedCount;
        RenderAll();
    });

    private void OnUserStateUpdated() => DispatcherQueue.TryEnqueue(() =>
    {
        if (IsLoaded) RenderAll();
        else _needsRenderOnLoad = true;
    });
    private void OnSyncStateChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        var hasCatalog = AppServices.Current.Catalog.Items.Count > 0;
        var isSyncing = AppServices.Current.Catalog.IsSyncing;
        var err = AppServices.Current.Catalog.LastSyncError;
        CatalogLoadingPanel.Visibility = (!hasCatalog && isSyncing) ? Visibility.Visible : Visibility.Collapsed;
        bool showError = !hasCatalog && !isSyncing && !string.IsNullOrWhiteSpace(err);
        CatalogErrorPanel.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
        if (showError) CatalogErrorDetailText.Text = err;
    });
    private void OnNotificationsUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) UpdateNotificationBadge(); });
    private void OnThemeUpdated() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        UpdateCategoryPillStyles(animate: false);
        UpdateSortButtonVisual();
    });

    private void UpdateNotificationBadge()
    {
        int unread = AppServices.Current.Notifications.UnreadCount;
        NotificationBadgePill.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationBadgeText.Text = unread > 9 ? "9+" : unread.ToString();
    }

    private void UpdateGreeting()
    {
        var hour = DateTime.Now.Hour;
        GreetingKickerText.Text = hour switch
        {
            >= 5 and < 12 => "GOOD MORNING",
            >= 12 and < 17 => "GOOD AFTERNOON",
            >= 17 and < 21 => "GOOD EVENING",
            _ => "GOOD NIGHT"
        };
    }

    private void OnCatalogUpdated(IReadOnlyList<MediaItem> _) =>
        DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RenderAll(); });

    private void OnBroadcastUpdated(BroadcastPayload? _) =>
        DispatcherQueue.TryEnqueue(() => { if (IsLoaded) UpdateBroadcastBanner(); });

    private void UpdateBroadcastBanner()
    {
        var bcast = AppServices.Current.Catalog.ActiveBroadcast;
        var dismissedId = AppServices.Current.StorageAndPrefs.DismissedBroadcastId;
        if (bcast is null || string.IsNullOrWhiteSpace(bcast.Message) || bcast.Id == dismissedId)
        {
            BroadcastBanner.Visibility = Visibility.Collapsed;
            return;
        }

        var badgeLabel = bcast.Category?.Trim().ToUpperInvariant() switch
        {
            "CONTENT" => "NEW RELEASE",
            "ALERT" => "URGENT NOTICE",
            "INFO" => "ANNOUNCEMENT",
            var c when !string.IsNullOrWhiteSpace(c) => c,
            _ => "ANNOUNCEMENT"
        };
        BroadcastTypeText.Text = badgeLabel.Length > 18 ? badgeLabel[..18] : badgeLabel;
        BroadcastTitleText.Text = string.IsNullOrWhiteSpace(bcast.Title) ? "StreamHub Announcement" : bcast.Title;
        BroadcastMessageText.Text = bcast.Message;
        bool isNoneAction = bcast.ActionType.Equals("NONE", StringComparison.OrdinalIgnoreCase);
        bool hasAction = !isNoneAction && (!string.IsNullOrWhiteSpace(bcast.ActionTarget) || !string.IsNullOrWhiteSpace(bcast.ActionLabel));
        BroadcastActionBtn.Content = string.IsNullOrWhiteSpace(bcast.ActionLabel)
            ? (bcast.ActionType.Equals("WATCH", StringComparison.OrdinalIgnoreCase) ? "Watch Now" : "Open")
            : bcast.ActionLabel;
        BroadcastActionBtn.Visibility = hasAction ? Visibility.Visible : Visibility.Collapsed;
        BroadcastBanner.Visibility = Visibility.Visible;
    }

    private async void OnBroadcastActionClicked(object sender, RoutedEventArgs e)
    {
        var bcast = AppServices.Current.Catalog.ActiveBroadcast;
        if (bcast is null) return;
        var target = bcast.ActionTarget.Trim();
        var item = string.IsNullOrWhiteSpace(target)
            ? null
            : AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Id.Equals(target, StringComparison.OrdinalIgnoreCase))
              ?? AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Title.Equals(target, StringComparison.OrdinalIgnoreCase))
              ?? AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Title.Contains(target, StringComparison.OrdinalIgnoreCase));
        if (item is not null)
        {
            MainWindow.ActiveInstance?.OpenDetails(item);
            return;
        }
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            try { await global::Windows.System.Launcher.LaunchUriAsync(uri); } catch { }
        }
        else if (!string.IsNullOrWhiteSpace(bcast.ActionType))
        {
            var route = bcast.ActionType.ToLowerInvariant() switch
            {
                var r when r.Contains("search") => "search",
                var r when r.Contains("download") => "downloads",
                var r when r.Contains("list") => "mylist",
                var r when r.Contains("notif") => "notifications",
                _ => "home"
            };
            MainWindow.ActiveInstance?.NavigateToShellSection(route);
        }
    }

    private void RenderAll()
    {
        UpdateBroadcastBanner();
        var catalogRepo = AppServices.Current.Catalog;
        var catalog = catalogRepo.Items;
        bool hasCatalog = catalog.Count > 0;

        CatalogLoadingPanel.Visibility = (!hasCatalog && catalogRepo.IsSyncing) ? Visibility.Visible : Visibility.Collapsed;
        bool showError = !hasCatalog && !catalogRepo.IsSyncing && !string.IsNullOrWhiteSpace(catalogRepo.LastSyncError);
        CatalogErrorPanel.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
        if (showError) CatalogErrorDetailText.Text = catalogRepo.LastSyncError;

        var history = AppServices.Current.WatchHistory.GetAllRecent();
        var snapshot = HomeShelvesCalculator.Compute(catalog, history, _selectedCategory, _sortOrder);

        bool filterEmpty = hasCatalog && snapshot.FilteredCatalog.Count == 0;
        EmptyFilterPanel.Visibility = filterEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (filterEmpty)
            EmptyFilterText.Text = $"No titles available under \"{_selectedCategory}\" yet.";

        var prefs = AppServices.Current.StorageAndPrefs;
        HeroCarousel.SetFeaturedItems(prefs.ShowHeroCarousel ? snapshot.FeaturedItems : Array.Empty<MediaItem>());
        ContinueRail.SetEntries(prefs.ShowContinueWatching ? snapshot.ContinueWatching : Array.Empty<ContinueWatchingEntry>());

        if (snapshot.ContinueWatching.Count > 0)
        {
            var top = snapshot.ContinueWatching[0];
            var eps = EpisodeOrderingService.NormalizeAndSort(top.Item.Episodes);
            var ep = eps.FirstOrDefault(e => e.EpisodeNumber == top.Progress.EpisodeNumber) ?? eps.FirstOrDefault();
            if (ep is not null)
                AppServices.Current.StreamPrewarm.PrewarmOnDetailsOpen(string.IsNullOrWhiteSpace(ep.StreamUrl) ? ep.MirrorStreamUrl : ep.StreamUrl);
        }

        var desiredShelves = new List<(string Title, IReadOnlyList<MediaItem> Items)>();

        var completedIds = AppServices.Current.Downloads.GetAll()
            .Where(d => d.Status == DownloadItemStatus.Completed && System.IO.File.Exists(d.LocalFilePath))
            .Select(d => d.MediaId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (completedIds.Count > 0)
        {
            var offlineItems = snapshot.FilteredCatalog.Where(i => completedIds.Contains(i.Id)).Take(20).ToList();
            if (offlineItems.Count > 0)
                desiredShelves.Add(("📥 Ready Offline", offlineItems));
        }

        if (prefs.ShowTrendingShelf && snapshot.TrendingItems.Count > 0)
        {
            var trendingTitle = _selectedCategory switch
            {
                "MOVIE" => "🔥 Trending Movies",
                "ANIME" => "🔥 Trending Anime",
                "SERIES" => "🔥 Trending Series",
                _ => "🔥 Trending & Popular"
            };
            desiredShelves.Add((trendingTitle, snapshot.TrendingItems));
        }

        if (prefs.ShowRecentlyAdded && snapshot.RecentlyAdded.Count > 0)
            desiredShelves.Add(("✨ Recently Added", snapshot.RecentlyAdded));

        if (snapshot.BecauseYouWatched is { } byw)
            desiredShelves.Add((byw.Title, byw.Items));

        if (prefs.ShowCategoryShelves)
        {
            foreach (var catShelf in snapshot.CategoryShelves)
                desiredShelves.Add((catShelf.Title, catShelf.Items));
        }

        if (prefs.ShowMicroGenreShelves)
        {
            foreach (var (genreTitle, genreItems) in snapshot.MicroGenres)
                desiredShelves.Add((genreTitle, genreItems));
        }

        bool canReuseInPlace = ShelvesStack.Children.Count == desiredShelves.Count;
        if (canReuseInPlace)
        {
            for (int i = 0; i < desiredShelves.Count; i++)
            {
                if (ShelvesStack.Children[i] is not MediaShelfRow existingRow ||
                    !string.Equals(existingRow.Tag as string, desiredShelves[i].Title, StringComparison.Ordinal))
                {
                    canReuseInPlace = false;
                    break;
                }
            }
        }

        if (canReuseInPlace)
        {
            for (int i = 0; i < desiredShelves.Count; i++)
            {
                if (ShelvesStack.Children[i] is MediaShelfRow existingRow)
                    existingRow.BindShelf(desiredShelves[i].Title, desiredShelves[i].Items);
            }
        }
        else
        {
            ShelvesStack.Children.Clear();
            foreach (var (shelfTitle, shelfItems) in desiredShelves)
                AddShelf(shelfTitle, shelfItems);
        }
    }

    private void AddShelf(string title, IReadOnlyList<MediaItem> items)
    {
        var row = new MediaShelfRow { Tag = title };
        row.BindShelf(title, items);
        row.ItemSelected += OnMediaDetailsRequested;
        ShelvesStack.Children.Add(row);
    }

    private void UpdateCategoryPillStyles(bool animate = true)
    {
        var activeFg = (Brush)Application.Current.Resources["ShOnPrimaryBrush"];
        var activeBg = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
        CategoryFluidIndicator.Background = activeBg;

        var pills = new[] { BtnAll, BtnAnime, BtnMovies, BtnSeries };
        Button? selectedBtn = null;
        int selectedIdx = 0;

        for (int i = 0; i < pills.Length; i++)
        {
            var btn = pills[i];
            bool on = btn.Tag?.ToString() == _selectedCategory;
            if (on)
            {
                selectedBtn = btn;
                selectedIdx = i;
            }
            btn.Background = on ? TransparentBrush : InactiveSegmentBg;
            btn.BorderBrush = on ? TransparentBrush : InactiveSegmentBorder;
            btn.Foreground = on ? activeFg : InactivePillFg;
            btn.FontWeight = on ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium;
        }

        if (selectedBtn is null) return;

        CategoryFluidIndicator.CornerRadius = selectedIdx switch
        {
            0 => new CornerRadius(20, 6, 6, 20),
            3 => new CornerRadius(6, 20, 20, 6),
            _ => new CornerRadius(6)
        };

        void PositionIndicator()
        {
            if (selectedBtn.ActualWidth <= 0 || CategoryRailGrid.ActualWidth <= 0) return;
            var pt = selectedBtn.TransformToVisual(CategoryRailGrid).TransformPoint(new global::Windows.Foundation.Point(0, 0));

            _indicatorStoryboard?.Stop();
            if (!animate || CategoryFluidIndicator.Width <= 0 || double.IsNaN(CategoryFluidIndicator.Width))
            {
                CategoryIndicatorTranslate.X = pt.X;
                CategoryFluidIndicator.Width = selectedBtn.ActualWidth;
                return;
            }

            var (duration, ease) = GetTabIndicatorMotion();
            var xAnim = new DoubleAnimation { To = pt.X, Duration = duration, EasingFunction = ease };
            var wAnim = new DoubleAnimation { To = selectedBtn.ActualWidth, Duration = duration, EasingFunction = ease, EnableDependentAnimation = true };

            Storyboard.SetTarget(xAnim, CategoryIndicatorTranslate);
            Storyboard.SetTargetProperty(xAnim, nameof(TranslateTransform.X));
            Storyboard.SetTarget(wAnim, CategoryFluidIndicator);
            Storyboard.SetTargetProperty(wAnim, nameof(FrameworkElement.Width));

            _indicatorStoryboard = new Storyboard();
            _indicatorStoryboard.Children.Add(xAnim);
            _indicatorStoryboard.Children.Add(wAnim);
            _indicatorStoryboard.Begin();
        }

        if (selectedBtn.ActualWidth > 0) PositionIndicator();
        else DispatcherQueue.TryEnqueue(PositionIndicator);
    }

    private void UpdateSortButtonVisual()
    {
        SortButtonIcon.Foreground = _sortOrder != CatalogSortOrder.NewestFirst
            ? (Brush)Application.Current.Resources["ShPrimaryRedBrush"]
            : (Brush)Application.Current.Resources["ShTextSecondaryBrush"];
    }

    private void OnCategoryClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string cat)
        {
            _pendingRestoreOffset = 0;
            if (cat == _selectedCategory)
            {
                _savedScrollOffset = 0;
                HomeScrollViewer.ChangeView(null, 0, null);
                return;
            }
            _selectedCategory = cat;
            _persistedCategory = cat;
            _savedScrollOffset = 0;
            UpdateCategoryPillStyles(animate: true);
            RenderAll();
            HomeScrollViewer.ChangeView(null, 0, null);
        }
    }

    private void OnSortFlyoutOpening(object sender, object e)
    {
        SortNewestItem.Text = (_sortOrder == CatalogSortOrder.NewestFirst ? "✓ " : string.Empty) + "Newest Uploaded";
        SortOldestItem.Text = (_sortOrder == CatalogSortOrder.OldestFirst ? "✓ " : string.Empty) + "Oldest Uploaded";
        SortRatingHighItem.Text = (_sortOrder == CatalogSortOrder.HighestRated ? "✓ " : string.Empty) + "Highest Rated (IMDb)";
        SortRatingLowItem.Text = (_sortOrder == CatalogSortOrder.LowestRated ? "✓ " : string.Empty) + "Lowest Rated";
        SortYearNewItem.Text = (_sortOrder == CatalogSortOrder.ReleaseYear ? "✓ " : string.Empty) + "Newest Release Year";
        SortYearOldItem.Text = (_sortOrder == CatalogSortOrder.OldestRelease ? "✓ " : string.Empty) + "Oldest Release Year";
        SortAlphaAscItem.Text = (_sortOrder == CatalogSortOrder.Alphabetical ? "✓ " : string.Empty) + "Title (A–Z)";
        SortAlphaDescItem.Text = (_sortOrder == CatalogSortOrder.ReverseAlphabetical ? "✓ " : string.Empty) + "Title (Z–A)";
    }

    private void OnSortPicked(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string tag)
        {
            _sortOrder = tag switch
            {
                "OLDEST" => CatalogSortOrder.OldestFirst,
                "RATING_DESC" => CatalogSortOrder.HighestRated,
                "RATING_ASC" => CatalogSortOrder.LowestRated,
                "YEAR_DESC" => CatalogSortOrder.ReleaseYear,
                "YEAR_ASC" => CatalogSortOrder.OldestRelease,
                "ALPHA_ASC" => CatalogSortOrder.Alphabetical,
                "ALPHA_DESC" => CatalogSortOrder.ReverseAlphabetical,
                _ => CatalogSortOrder.NewestFirst
            };
            _persistedSortOrder = _sortOrder;
            UpdateSortButtonVisual();
            RenderAll();
        }
    }

    private async void OnRetryCatalogClicked(object sender, RoutedEventArgs e) =>
        await AppServices.Current.Catalog.SyncFromCloudAsync();

    private void OnResetCategoryClicked(object sender, RoutedEventArgs e)
    {
        _selectedCategory = "ALL";
        _persistedCategory = "ALL";
        UpdateCategoryPillStyles(animate: true);
        RenderAll();
    }

    private void OnOpenNotificationsClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("notifications");

    private void OnOpenSearchClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("search");

    private void OnOpenMyListClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("mylist");

    private void OnOpenDownloadsClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("downloads");

    private async void OnSurpriseMeClicked(object sender, RoutedEventArgs e)
    {
        var catalog = AppServices.Current.Catalog.Items;
        if (catalog.Count == 0) return;

        var dialog = new SurpriseMeDialog(catalog, _selectedCategory);
        dialog.PlayChosen += item => MainWindow.ActiveInstance?.OpenPlayer(item, 0);
        dialog.DetailsChosen += item => MainWindow.ActiveInstance?.OpenDetails(item);
        await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dialog);
        if (IsLoaded) HeroCarousel.RefreshBookmarkState();
    }

    private void OnDismissBroadcastClicked(object sender, RoutedEventArgs e)
    {
        var id = AppServices.Current.Catalog.ActiveBroadcast?.Id ?? string.Empty;
        if (!string.IsNullOrEmpty(id))
            AppServices.Current.StorageAndPrefs.SetDismissedBroadcastId(id);
        BroadcastBanner.Visibility = Visibility.Collapsed;
    }

    private void OnHeroWatchRequested(MediaItem item) =>
        MainWindow.ActiveInstance?.OpenPlayer(item, 0);

    private void OnMediaDetailsRequested(MediaItem item) =>
        MainWindow.ActiveInstance?.OpenDetails(item);

    private void OnHeroBookmarkToggled(MediaItem item)
    {
        AppServices.Current.MyList.Toggle(item.Id);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
    }

    private void OnContinueResumeRequested(MediaItem item, PlaybackProgress progress)
    {
        var ordered = EpisodeOrderingService.NormalizeAndSort(item.Episodes);
        var epIdx = ordered.FindIndex(ep =>
            (!string.IsNullOrWhiteSpace(progress.EpisodeTitle) && ep.Title.Equals(progress.EpisodeTitle, StringComparison.OrdinalIgnoreCase)) ||
            ep.EpisodeNumber == progress.EpisodeNumber);
        MainWindow.ActiveInstance?.OpenPlayerFromContinueWatching(item, Math.Max(0, epIdx));
    }

    private void OnContinueRemoveRequested(MediaItem item)
    {
        _undoClearedAllProgress = null;
        _undoRemovedProgress = AppServices.Current.WatchHistory.GetProgress(item.Id);
        AppServices.Current.WatchHistory.RemoveProgress(item.Id);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();

        if (_undoRemovedProgress is not null)
        {
            UndoContinueText.Text = $"Removed \"{item.Title}\" from Continue Watching.";
            UndoContinueBanner.Visibility = Visibility.Visible;
            _undoTimer.Stop();
            _undoTimer.Start();
        }
        RenderAll();
    }

    private void OnUndoContinueRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (_undoClearedAllProgress is { Count: > 0 } batch)
        {
            foreach (var entry in batch)
                AppServices.Current.WatchHistory.RestoreProgress(entry);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
        else if (_undoRemovedProgress is { } saved)
        {
            AppServices.Current.WatchHistory.RestoreProgress(saved);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
        HideUndoBanner();
    }

    private void OnDismissUndoClicked(object sender, RoutedEventArgs e) => HideUndoBanner();

    private void HideUndoBanner()
    {
        _undoTimer.Stop();
        _undoRemovedProgress = null;
        _undoClearedAllProgress = null;
        UndoContinueBanner.Visibility = Visibility.Collapsed;
    }

    private async void OnContinueClearAllRequested()
    {
        if (XamlRoot is null) return;
        var dialog = new ContentDialog
        {
            Title = "Clear Watch History?",
            Content = "Are you sure you want to clear your continue watching history?",
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dialog) == ContentDialogResult.Primary)
        {
            _undoRemovedProgress = null;
            _undoClearedAllProgress = AppServices.Current.WatchHistory.GetAllRecent().ToList();
            AppServices.Current.WatchHistory.ClearAll();
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            RenderAll();

            if (_undoClearedAllProgress.Count > 0)
            {
                UndoContinueText.Text = $"Cleared {_undoClearedAllProgress.Count} Continue Watching items.";
                UndoContinueBanner.Visibility = Visibility.Visible;
                _undoTimer.Stop();
                _undoTimer.Start();
            }
        }
    }

    private void OnViewHistoryRequested() =>
        MainWindow.ActiveInstance?.NavigateToShellSection("history");
}
