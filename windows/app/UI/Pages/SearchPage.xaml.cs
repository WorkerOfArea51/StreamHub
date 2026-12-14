using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.Input;
using StreamHub.Windows.UI.Controls;
using StreamHub.Windows.UI.Dialogs;
using StreamHub.Windows.UI.Menus;

namespace StreamHub.Windows.UI.Pages;

public sealed record GenreChipModel(string Key, string Label, Brush Bg, Brush Fg, Brush Border);

public sealed record AutocompleteChipModel(string Label, Brush Bg, Brush Fg, Brush Border);

public sealed record SearchResultCardModel(
    ShelfPosterModel Poster,
    double CardWidth,
    double ArtHeight,
    double ProgressFillWidth,
    string DisplaySubtitle,
    Brush DisplaySubtitleBrush)
{
    public MediaItem Item => Poster.Item;
    public string Title => Poster.Title;
    public string? ArtUrl => Poster.ArtUrl;
    public string Badge => Poster.Badge;
    public Brush BadgeBgBrush => Poster.BadgeBgBrush;
    public Visibility BadgeVisibility => Poster.BadgeVisibility;
    public string RatingLabel => Poster.RatingLabel;
    public Visibility RatingVisibility => Poster.RatingVisibility;
    public Visibility ProgressVisibility => Poster.ProgressVisibility;
    public Brush ProgressBrush => Poster.ProgressBrush;
}

public sealed partial class SearchPage : Page
{
    private enum WatchStatusFilter
    {
        All,
        Unwatched,
        InProgress
    }

    private static readonly string[] GenreList =
    {
        "Action", "Fantasy", "Sci-Fi", "Romance", "Comedy", "Drama",
        "Supernatural", "Horror", "Mystery", "Adventure", "Thriller", "Slice of Life"
    };

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "to", "be", "a", "an", "the", "in", "on", "of", "and", "is", "at", "by", "for", "with", "no"
    };

    private static readonly Regex NonAlphaNumRegex = new("[^a-z0-9]+", RegexOptions.Compiled);
    private static readonly Regex CompactAlphaNumRegex = new("[^a-z0-9]", RegexOptions.Compiled);
    private static readonly Regex TrendingSuffixRegex = new(@"\s*[:\-–]\s*(Season|Part|Cour)\s*\d*.*$|\s+Season\s+\d+.*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private string _category = "ALL";
    private readonly HashSet<string> _selectedGenres = new(StringComparer.OrdinalIgnoreCase);
    private double _minRating;
    private string _yearFilter = "ALL";
    private CatalogSortOrder _sortOrder = CatalogSortOrder.NewestFirst;
    private WatchStatusFilter _statusFilter = WatchStatusFilter.All;
    private bool _genresExpanded;
    private IReadOnlyList<string> _globalTrending = Array.Empty<string>();
    private List<string> _currentAutoSuggestions = new();
    private int _activeAutoIndex = -1;
    private List<string>? _undoRecentSearches;
    private SearchResultCardModel? _lastPressedCard;
    private readonly Func<bool> _consumeHold;
    private double _lastFittedCardWidth;
    private readonly DispatcherQueueTimer _filterDebounceTimer;
    private readonly DispatcherQueueTimer _undoTimer;
    private Storyboard? _indicatorStoryboard;
    private List<SearchResultCardModel> _displayedResults = new();
    private System.Threading.CancellationTokenSource? _trendingCts;
    private string _lastResultsSig = string.Empty;
    private string _lastRecentSig = string.Empty;

    private static Brush ActiveBg => (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
    private static Brush ActiveFg => (Brush)Application.Current.Resources["ShOnPrimaryBrush"];
    private static readonly Brush InactiveSegmentBg = new SolidColorBrush(ColorHelper.FromArgb(255, 21, 22, 32));
    private static readonly Brush InactiveSegmentBorder = new SolidColorBrush(ColorHelper.FromArgb(24, 255, 255, 255));
    private static readonly Brush TransparentBrush = new SolidColorBrush(Colors.Transparent);
    private static readonly Brush InactiveBg = new SolidColorBrush(ColorHelper.FromArgb(255, 22, 23, 35));
    private static readonly Brush InactiveFg = new SolidColorBrush(ColorHelper.FromArgb(255, 209, 213, 219));
    private static readonly Brush ChipBorder = new SolidColorBrush(ColorHelper.FromArgb(32, 255, 255, 255));
    private static readonly Brush DefaultBorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 42, 42, 56));
    private static readonly Brush HoverBorderBrush = new SolidColorBrush(ColorHelper.FromArgb(190, 255, 255, 255));
    private static readonly Brush SoftActiveBg = new SolidColorBrush(ColorHelper.FromArgb(38, 229, 9, 20));
    private static readonly Brush MutedToggleFg = new SolidColorBrush(ColorHelper.FromArgb(184, 255, 255, 255));

    public SearchPage()
    {
        InitializeComponent();
        ResultsRepeater.ItemsSource = _displayedResults;

        _filterDebounceTimer = DispatcherQueue.CreateTimer();
        _filterDebounceTimer.Interval = TimeSpan.FromMilliseconds(160);
        _filterDebounceTimer.IsRepeating = false;
        _filterDebounceTimer.Tick += (_, _) => RunFilter();

        _undoTimer = DispatcherQueue.CreateTimer();
        _undoTimer.Interval = TimeSpan.FromSeconds(5);
        _undoTimer.IsRepeating = false;
        _undoTimer.Tick += (_, _) => HideUndoBanner();

        // Unified 460ms Hold-to-Open Android MediaQuickActionsDialog on Search posters
        _consumeHold = MediaContextMenuHelper.AttachHoldDetector(
            ResultsRepeater,
            () => _lastPressedCard is null || XamlRoot is null,
            async _ =>
            {
                if (_lastPressedCard is { } vm && XamlRoot is not null)
                    await MediaQuickActionsDialog.ShowAsync(vm.Item, XamlRoot, RunFilter);
            });

        HorizontalShelfInputHelper.Attach(AutocompleteScroll, AutocompleteControl);

        SearchScrollViewer.ViewChanged += (_, _) => MarqueeTextControl.NotifyScrollingActivity(DispatcherQueue);
        CategoryRailGrid.SizeChanged += (_, _) => UpdateCategoryRailIndicator(animate: false);
        SearchBodyStack.SizeChanged += (_, _) =>
        {
            if (_displayedResults.Count == 0) return;
            var first = _displayedResults[0].Poster;
            var (fittedW, _) = ComputeFittedCardDimensions(first.CardWidth, first.ArtHeight);
            if (Math.Abs(fittedW - _lastFittedCardWidth) >= 2.0)
                RunFilter();
        };
        Loaded += (_, _) => UpdateCategoryRailIndicator(animate: false);
        SizeChanged += OnPageSizeChanged;
        KeyDown += OnPageKeyDown;

        PopulateDynamicYears();
        UpdateFilterStyles();
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        if (w <= 0) return;

        // Compact Filter Dock stacking on narrow windows
        bool compactDock = w < 1040;
        FilterDockGrid.RowDefinitions.Clear();
        if (compactDock)
        {
            FilterDockGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            FilterDockGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(FilterDropdownsPanel, 1);
            Grid.SetColumn(FilterDropdownsPanel, 0);
            Grid.SetColumnSpan(FilterDropdownsPanel, 3);
            FilterDropdownsPanel.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            Grid.SetRow(FilterDropdownsPanel, 0);
            Grid.SetColumn(FilterDropdownsPanel, 2);
            Grid.SetColumnSpan(FilterDropdownsPanel, 1);
            FilterDropdownsPanel.HorizontalAlignment = HorizontalAlignment.Right;
        }

        // Side-by-Side Discovery Row on >= 960px Desktop, Stacked on Compact
        UpdateDiscoveryLayout();
        HeaderSubtitleText.Visibility = w < 760 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateDiscoveryLayout()
    {
        bool hasRecents = RecentPanel.Visibility == Visibility.Visible;
        bool stackVert = ActualWidth > 0 && ActualWidth < 960;

        DiscoveryContainer.RowDefinitions.Clear();
        if (!hasRecents)
        {
            RecentSearchCol.Width = new GridLength(0);
            DynamicTrendCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(DynamicTrendingCard, 0);
            Grid.SetColumn(DynamicTrendingCard, 0);
            Grid.SetColumnSpan(DynamicTrendingCard, 2);
        }
        else if (stackVert)
        {
            DiscoveryContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            DiscoveryContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RecentSearchCol.Width = new GridLength(1, GridUnitType.Star);
            DynamicTrendCol.Width = new GridLength(0);
            Grid.SetRow(RecentPanel, 0);
            Grid.SetColumn(RecentPanel, 0);
            Grid.SetColumnSpan(RecentPanel, 2);
            Grid.SetRow(DynamicTrendingCard, 1);
            Grid.SetColumn(DynamicTrendingCard, 0);
            Grid.SetColumnSpan(DynamicTrendingCard, 2);
        }
        else
        {
            RecentSearchCol.Width = new GridLength(1, GridUnitType.Star);
            DynamicTrendCol.Width = new GridLength(1.25, GridUnitType.Star);
            Grid.SetRow(RecentPanel, 0);
            Grid.SetColumn(RecentPanel, 0);
            Grid.SetColumnSpan(RecentPanel, 1);
            Grid.SetRow(DynamicTrendingCard, 0);
            Grid.SetColumn(DynamicTrendingCard, 1);
            Grid.SetColumnSpan(DynamicTrendingCard, 1);
        }
    }

    private void PopulateDynamicYears()
    {
        YearMenuFlyout.Items.Clear();
        var all = new MenuFlyoutItem { Text = "All years", Tag = "ALL" };
        all.Click += OnYearPicked;
        YearMenuFlyout.Items.Add(all);

        int y = DateTime.Now.Year;
        for (int i = 0; i < 4; i++)
        {
            var yrStr = (y - i).ToString(CultureInfo.InvariantCulture);
            var item = new MenuFlyoutItem { Text = yrStr, Tag = yrStr };
            item.Click += OnYearPicked;
            YearMenuFlyout.Items.Add(item);
        }

        var older = new MenuFlyoutItem { Text = "Classic / Older", Tag = "Older" };
        older.Click += OnYearPicked;
        YearMenuFlyout.Items.Add(older);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AppServices.Current.Catalog.CatalogUpdated += OnCatalogUpdated;
        AppServices.Current.WatchHistory.HistoryUpdated += OnPrefsUpdated;
        AppServices.Current.ProfileSync.ProfileUpdated += OnSyncUpdated;
        AppServices.Current.StorageAndPrefs.RecentSearchesUpdated += OnSyncUpdated;
        AppServices.Current.Theme.ThemeChanged += OnThemeUpdated;
        AppServices.Current.StorageAndPrefs.AppearancePrefsChanged += OnPrefsUpdated;
        AppServices.Current.Notifications.InboxUpdated += OnNotificationsUpdated;

        if (e.Parameter is string prefill && !string.IsNullOrWhiteSpace(prefill))
            QueryBox.Text = prefill.Trim();

        UpdateNotificationBadge();
        RefreshRecent();
        RefreshDynamicTrending();
        UpdateCategoryRailIndicator(animate: false);
        RunFilter();
        _trendingCts?.Cancel();
        _trendingCts?.Dispose();
        _trendingCts = new System.Threading.CancellationTokenSource();
        _ = LoadGlobalTrendingAsync(_trendingCts.Token);
        _ = AppServices.Current.ProfileSync.PullAndMergeAsync();
        DispatcherQueue.TryEnqueue(() => { if (IsLoaded) QueryBox.Focus(FocusState.Programmatic); });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _trendingCts?.Cancel();
        _trendingCts?.Dispose();
        _trendingCts = null;
        _filterDebounceTimer.Stop();
        _undoTimer.Stop();
        AppServices.Current.Catalog.CatalogUpdated -= OnCatalogUpdated;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnPrefsUpdated;
        AppServices.Current.ProfileSync.ProfileUpdated -= OnSyncUpdated;
        AppServices.Current.StorageAndPrefs.RecentSearchesUpdated -= OnSyncUpdated;
        AppServices.Current.Theme.ThemeChanged -= OnThemeUpdated;
        AppServices.Current.StorageAndPrefs.AppearancePrefsChanged -= OnPrefsUpdated;
        AppServices.Current.Notifications.InboxUpdated -= OnNotificationsUpdated;
    }

    private void OnCatalogUpdated(IReadOnlyList<MediaItem> _) => OnPrefsUpdated();

    private void OnThemeUpdated() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        UpdateCategoryRailIndicator(animate: false);
        UpdateFilterStyles();
        RunFilter();
    });

    private void OnPrefsUpdated() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        RefreshDynamicTrending();
        RunFilter();
    });

    private void OnSyncUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshRecent(); });
    private void OnNotificationsUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) UpdateNotificationBadge(); });

    public void RefreshOnShellReturn()
    {
        if (!IsLoaded) return;
        RefreshRecent();
        RefreshDynamicTrending();
        UpdateNotificationBadge();
        RunFilter();
    }

    private void UpdateNotificationBadge()
    {
        int unread = AppServices.Current.Notifications.UnreadCount;
        NotificationBadgePill.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationBadgeText.Text = unread > 9 ? "9+" : unread.ToString();
    }

    private async System.Threading.Tasks.Task LoadGlobalTrendingAsync(System.Threading.CancellationToken ct)
    {
        var globalTerms = await AppServices.Current.PairingClient.FetchGlobalTrendingSearchesAsync(ct).ConfigureAwait(false);
        if (!ct.IsCancellationRequested && globalTerms.Count > 0)
        {
            _globalTrending = globalTerms;
            DispatcherQueue.TryEnqueue(() => { if (!ct.IsCancellationRequested && IsLoaded) RefreshDynamicTrending(); });
        }
    }

    private void RefreshRecent()
    {
        var recents = AppServices.Current.StorageAndPrefs.RecentSearches;
        var sig = string.Join("\u001F", recents);
        if (!string.Equals(sig, _lastRecentSig, StringComparison.Ordinal))
        {
            _lastRecentSig = sig;
            RecentItemsControl.ItemsSource = recents;
        }
        RecentPanel.Visibility = recents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateDiscoveryLayout();
    }

    private void RefreshDynamicTrending()
    {
        var currYear = DateTime.Now.Year;
        var scoped = AppServices.Current.Catalog.Items.Where(i => i.MatchesCategory(_category)).ToList();
        var historyIds = AppServices.Current.WatchHistory.GetAllRecent()
            .Select(h => h.MediaId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var combined = new List<string>(5);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var gTerm in _globalTrending)
        {
            var clean = FormatTrendingLabel(gTerm.Trim());
            if (clean.Length < 2 || clean.StartsWith('#')) continue;
            if (_category != "ALL")
            {
                var matchesCat = scoped.Any(i =>
                    i.Title.Contains(clean, StringComparison.OrdinalIgnoreCase) ||
                    i.Genres.Any(g => g.Contains(clean, StringComparison.OrdinalIgnoreCase)));
                if (!matchesCat) continue;
            }
            if (seen.Add(clean))
            {
                combined.Add(clean);
                if (combined.Count == 5) break;
            }
        }

        if (combined.Count < 5)
        {
            var fallback = scoped.Select(item =>
            {
                double score = HomeShelvesCalculator.ParseRating(item.Rating);
                if (score <= 0) score = 5.0;
                if (item.IsActivelyTrending()) score += 4.0;
                if (item.IsFeatured) score += 2.5;
                if (int.TryParse(item.ReleaseYear, out var y))
                {
                    if (y >= currYear) score += 3.5;
                    else if (y >= currYear - 1) score += 2.0;
                    else if (y >= currYear - 2) score += 1.0;
                }
                if (historyIds.Contains(item.Id)) score += 2.0;
                return (Label: FormatTrendingLabel(item.Title), score);
            })
            .OrderByDescending(x => x.score)
            .Select(x => x.Label);

            foreach (var label in fallback)
            {
                if (!string.IsNullOrWhiteSpace(label) && seen.Add(label))
                {
                    combined.Add(label);
                    if (combined.Count == 5) break;
                }
            }
        }

        var btns = new[] { (DynBtn1, DynTitle1), (DynBtn2, DynTitle2), (DynBtn3, DynTitle3), (DynBtn4, DynTitle4), (DynBtn5, DynTitle5) };
        for (int i = 0; i < btns.Length; i++)
        {
            if (i < combined.Count)
            {
                btns[i].Item1.Visibility = Visibility.Visible;
                btns[i].Item1.Tag = combined[i];
                btns[i].Item2.Text = combined[i];
            }
            else
            {
                btns[i].Item1.Visibility = Visibility.Collapsed;
            }
        }
        DynamicTrendingCard.Visibility = combined.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string FormatTrendingLabel(string title) =>
        TrendingSuffixRegex.Replace(title ?? string.Empty, string.Empty).Trim();

    private void RunFilter()
    {
        var query = QueryBox.Text?.Trim() ?? string.Empty;
        var currYear = DateTime.Now.Year;
        ClearQueryBtn.Visibility = string.IsNullOrEmpty(query) ? Visibility.Collapsed : Visibility.Visible;

        RefreshAutocomplete(query);

        bool showDiscovery = string.IsNullOrEmpty(query);
        DiscoveryContainer.Visibility = showDiscovery ? Visibility.Visible : Visibility.Collapsed;
        if (showDiscovery) UpdateDiscoveryLayout();

        var activeCount = (_category != "ALL" ? 1 : 0)
            + _selectedGenres.Count
            + (_minRating > 0 ? 1 : 0)
            + (_yearFilter != "ALL" ? 1 : 0)
            + (_statusFilter != WatchStatusFilter.All ? 1 : 0)
            + (!string.IsNullOrEmpty(query) ? 1 : 0);

        ActiveFilterPill.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResetFiltersBtn.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActiveFilterCountText.Text = $"{activeCount} active";

        var baseCatalog = HomeShelvesCalculator.SortCatalog(AppServices.Current.Catalog.Items, _sortOrder);
        var scored = baseCatalog
            .Where(i => i.MatchesCategory(_category))
            .Where(i => _selectedGenres.Count == 0 ||
                        _selectedGenres.All(sg => i.Genres.Any(g => g.Equals(sg, StringComparison.OrdinalIgnoreCase)) ||
                                                  i.Description.Contains(sg, StringComparison.OrdinalIgnoreCase)))
            .Where(i => _minRating <= 0 || HomeShelvesCalculator.ParseRating(i.Rating) >= _minRating)
            .Where(i => _yearFilter == "ALL" ||
                        (_yearFilter == "Older"
                            ? (int.TryParse(i.ReleaseYear, out var ry) && ry < currYear - 2)
                            : i.ReleaseYear == _yearFilter))
            .Where(MatchesStatusFilter)
            .Select(i => (Item: i, Score: string.IsNullOrEmpty(query) ? 1 : ComputeRelevanceScore(i, query)))
            .Where(x => x.Score > 0);

        if (!string.IsNullOrEmpty(query))
        {
            scored = scored.OrderByDescending(x => x.Score);
        }

        var accent = ActiveBg;
        var results = scored.Select(x =>
        {
            var poster = MediaShelfRow.ToPosterModel(x.Item);
            var (fittedW, fittedH) = ComputeFittedCardDimensions(poster.CardWidth, poster.ArtHeight);
            var scaledFill = poster.CardWidth > 0 ? poster.ProgressFillWidth * (fittedW / poster.CardWidth) : poster.ProgressFillWidth;
            var reason = string.IsNullOrEmpty(query) ? string.Empty : GetMatchReason(x.Item, query);
            var sub = string.IsNullOrEmpty(reason) ? poster.Subtitle : reason;
            var subBrush = string.IsNullOrEmpty(reason) ? poster.SubtitleBrush : accent;
            return new SearchResultCardModel(poster, fittedW, fittedH, scaledFill, sub, subBrush);
        }).ToList();

        var resSig = string.Join(",", results.Select(r => $"{r.Item.Id}:{(int)r.CardWidth}:{r.DisplaySubtitle}"));
        if (!string.Equals(resSig, _lastResultsSig, StringComparison.Ordinal))
        {
            _lastResultsSig = resSig;
            _displayedResults = results;
            ResultsRepeater.ItemsSource = results;
        }
        if (results.Count > 0 && ResultsRepeater.Layout is UniformGridLayout gridLayout)
        {
            _lastFittedCardWidth = results[0].CardWidth;
            gridLayout.MinItemWidth = results[0].CardWidth;
        }
        ResultCountText.Text = $"{results.Count} {(results.Count == 1 ? "title" : "titles")}";

        bool isEmpty = results.Count == 0;
        EmptyStatePanel.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        ResultsRepeater.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (isEmpty)
        {
            EmptyTitleText.Text = string.IsNullOrWhiteSpace(query)
                ? "No matching shows"
                : $"No results found for \"{query}\"";
            EmptySubtitleText.Text = "Try adjusting another keyword or resetting rating, status, year, and genre filters.";
        }
    }

    private bool MatchesStatusFilter(MediaItem item)
    {
        if (_statusFilter == WatchStatusFilter.All) return true;
        var prog = AppServices.Current.WatchHistory.GetProgress(item.Id);
        bool isComp = WatchHistoryService.IsMediaCompleted(prog, item.Episodes.Count);
        bool isWatching = prog is not null && prog.PositionMs > 5_000 && !isComp;

        return _statusFilter switch
        {
            WatchStatusFilter.Unwatched => !isComp && !isWatching,
            WatchStatusFilter.InProgress => isWatching,
            _ => true
        };
    }

    private (double Width, double Height) ComputeFittedCardDimensions(double baseWidth, double baseHeight)
    {
        double avail = SearchBodyStack.ActualWidth > 160
            ? SearchBodyStack.ActualWidth
            : (ActualWidth > 160 ? ActualWidth - 64.0 : 1116.0);
        return HomePage.ComputeResponsiveCardSize(avail, baseWidth, baseHeight);
    }

    private void RefreshAutocomplete(string query)
    {
        if (query.Length >= 2)
        {
            _currentAutoSuggestions = AppServices.Current.Catalog.Items
                .Where(i => i.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            i.Synonyms.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(i => i.Title)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(7)
                .ToList();
        }
        else
        {
            _currentAutoSuggestions = new List<string>();
        }

        if (_activeAutoIndex >= _currentAutoSuggestions.Count) _activeAutoIndex = -1;
        RenderAutocompleteChips();
    }

    private void RenderAutocompleteChips()
    {
        if (_currentAutoSuggestions.Count == 0)
        {
            AutocompleteScroll.Visibility = Visibility.Collapsed;
            AutocompleteControl.ItemsSource = null;
            return;
        }

        var activeBg = ActiveBg;
        AutocompleteControl.ItemsSource = _currentAutoSuggestions.Select((label, idx) =>
        {
            bool sel = idx == _activeAutoIndex;
            return new AutocompleteChipModel(
                label,
                sel ? SoftActiveBg : InactiveBg,
                sel ? activeBg : InactiveFg,
                sel ? activeBg : ChipBorder);
        }).ToList();
        AutocompleteScroll.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Full Android SearchRelevanceEvaluator multi-field weighted scoring across title, synonyms,
    /// multi-word token coverage, franchise universe, studio, cast, director, and genres.
    /// </summary>
    private static int ComputeRelevanceScore(MediaItem item, string rawQuery)
    {
        var trimmed = rawQuery.Trim().ToLowerInvariant();
        if (trimmed.Length == 0) return 0;

        var queryTokens = NonAlphaNumRegex.Split(trimmed).Where(t => t.Length > 0).ToArray();
        var normQuery = CompactAlphaNumRegex.Replace(trimmed, string.Empty);

        var title = item.Title.Trim().ToLowerInvariant();
        var synonyms = item.Synonyms.Trim().ToLowerInvariant();
        var franchise = item.FranchiseTitle.Trim().ToLowerInvariant();
        var studio = item.Studio.Trim().ToLowerInvariant();
        var director = item.Director.Trim().ToLowerInvariant();
        var normTitle = CompactAlphaNumRegex.Replace(title, string.Empty);

        int score = 0;

        if (title == trimmed || (normQuery.Length > 0 && normTitle == normQuery))
            score += 100_000;
        else if (title.StartsWith(trimmed, StringComparison.Ordinal) || (normQuery.Length > 0 && normTitle.StartsWith(normQuery, StringComparison.Ordinal)))
            score += 50_000;
        else if (title.Contains(trimmed, StringComparison.Ordinal))
            score += 30_000;

        if (synonyms == trimmed || (normQuery.Length > 0 && CompactAlphaNumRegex.Replace(synonyms, string.Empty) == normQuery))
            score += 25_000;
        else if (synonyms.Contains(trimmed, StringComparison.Ordinal))
            score += 15_000;

        if (queryTokens.Length > 0)
        {
            var titleTokens = NonAlphaNumRegex.Split(title).Where(t => t.Length > 0).ToArray();
            var titleSet = titleTokens.ToHashSet(StringComparer.Ordinal);
            int exactHits = queryTokens.Count(t => titleSet.Contains(t));
            int prefixHits = queryTokens.Count(t => t.Length >= 3 && titleTokens.Any(w => w.StartsWith(t, StringComparison.Ordinal)));
            int totalHits = Math.Min(queryTokens.Length, exactHits + prefixHits);

            if (totalHits == queryTokens.Length)
            {
                score += 20_000;
                if (titleTokens.Length > 0)
                {
                    var compactness = Math.Min(1.0, (double)queryTokens.Length / titleTokens.Length);
                    score += (int)(compactness * 5_000);
                }
            }
            else if (queryTokens.Length >= 2 && totalHits >= 2 && (double)totalHits / queryTokens.Length >= 0.5)
            {
                bool meaningful = queryTokens.Any(t => !StopWords.Contains(t) && t.Length >= 3 && (titleSet.Contains(t) || titleTokens.Any(w => w.StartsWith(t, StringComparison.Ordinal))));
                if (meaningful) score += totalHits * 2_500;
            }
        }

        if (franchise.Contains(trimmed, StringComparison.Ordinal)) score += 4_500;
        if (item.CastList.Any(c => c.Contains(trimmed, StringComparison.OrdinalIgnoreCase))) score += 4_000;
        if (director.Contains(trimmed, StringComparison.Ordinal)) score += 3_500;
        if (studio.Contains(trimmed, StringComparison.Ordinal)) score += 3_000;
        if (item.Genres.Any(g => g.Contains(trimmed, StringComparison.OrdinalIgnoreCase))) score += 2_000;

        if (score == 0 && queryTokens.Length >= 2)
        {
            var blob = $"{title} {franchise} {synonyms} {studio} {director} {string.Join(' ', item.CastList)} {string.Join(' ', item.Genres)}".ToLowerInvariant();
            if (queryTokens.All(t => blob.Contains(t, StringComparison.Ordinal)))
                score += 1_200;
        }

        return score;
    }

    private static string GetMatchReason(MediaItem item, string rawQuery)
    {
        var q = rawQuery.Trim();
        if (q.Length < 2 || item.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
            return string.Empty;

        if (!string.IsNullOrWhiteSpace(item.Synonyms) && item.Synonyms.Contains(q, StringComparison.OrdinalIgnoreCase))
            return $"Alt: {item.Synonyms}";
        if (!string.IsNullOrWhiteSpace(item.FranchiseTitle) && item.FranchiseTitle.Contains(q, StringComparison.OrdinalIgnoreCase))
            return $"Universe: {item.FranchiseTitle}";
        if (!string.IsNullOrWhiteSpace(item.Studio) && item.Studio.Contains(q, StringComparison.OrdinalIgnoreCase))
            return $"Studio: {item.Studio}";
        if (item.CastList.FirstOrDefault(c => c.Contains(q, StringComparison.OrdinalIgnoreCase)) is { } castHit)
            return $"Cast: {castHit}";
        if (!string.IsNullOrWhiteSpace(item.Director) && item.Director.Contains(q, StringComparison.OrdinalIgnoreCase))
            return $"Director: {item.Director}";
        if (item.Genres.FirstOrDefault(g => g.Contains(q, StringComparison.OrdinalIgnoreCase)) is { } genreHit)
            return $"Genre: {genreHit}";

        return string.Empty;
    }

    private void UpdateCategoryRailIndicator(bool animate = true)
    {
        var activeFg = ActiveFg;
        var activeBg = ActiveBg;
        CategoryFluidIndicator.Background = activeBg;

        var pills = new[] { CatAllBtn, CatAnimeBtn, CatMovieBtn, CatSeriesBtn };
        Button? selectedBtn = null;
        int selectedIdx = 0;

        for (int i = 0; i < pills.Length; i++)
        {
            var btn = pills[i];
            bool on = btn.Tag?.ToString() == _category;
            if (on)
            {
                selectedBtn = btn;
                selectedIdx = i;
            }
            btn.Background = on ? TransparentBrush : InactiveSegmentBg;
            btn.BorderBrush = on ? TransparentBrush : InactiveSegmentBorder;
            btn.Foreground = on ? activeFg : InactiveFg;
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

            var (duration, ease) = HomePage.GetTabIndicatorMotion();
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

    private void UpdateFilterStyles()
    {
        var activeBg = ActiveBg;
        var activeFg = ActiveFg;

        // Collapsible Genres button
        int gCnt = _selectedGenres.Count;
        GenresToggleLabel.Text = gCnt > 0 ? $"Genres ({gCnt})" : "Genres";
        GenresToggleArrow.Glyph = _genresExpanded ? "\uE70E" : "\uE70D";
        GenresToggleBtn.Background = gCnt > 0 ? SoftActiveBg : InactiveBg;
        GenresToggleBtn.BorderBrush = (gCnt > 0 || _genresExpanded) ? activeBg : ChipBorder;
        GenresToggleBtn.Foreground = gCnt > 0 ? activeBg : InactiveFg;
        GenresControl.Visibility = _genresExpanded ? Visibility.Visible : Visibility.Collapsed;

        GenresControl.ItemsSource = GenreList.Select(g =>
        {
            var on = _selectedGenres.Contains(g);
            return new GenreChipModel(g, on ? $"✓ {g}" : g, on ? activeBg : InactiveBg, on ? activeFg : InactiveFg, on ? activeBg : ChipBorder);
        }).ToList();

        // Rating Dropdown button
        bool ratingOn = _minRating > 0;
        RatingLabelText.Text = _minRating switch
        {
            >= 7.9 => "8.0+ Top rated",
            >= 6.9 => "7.0+ High quality",
            >= 5.9 => "6.0+ Good",
            _ => "All ratings"
        };
        RatingDropBtn.Background = ratingOn ? SoftActiveBg : InactiveBg;
        RatingDropBtn.BorderBrush = ratingOn ? activeBg : ChipBorder;
        RatingDropBtn.Foreground = ratingOn ? activeBg : InactiveFg;

        // Year Dropdown button
        bool yearOn = _yearFilter != "ALL";
        YearDropBtn.Background = yearOn ? SoftActiveBg : InactiveBg;
        YearDropBtn.BorderBrush = yearOn ? activeBg : ChipBorder;
        YearDropBtn.Foreground = yearOn ? activeBg : InactiveFg;

        // Sort Dropdown button
        bool sortOn = _sortOrder != CatalogSortOrder.NewestFirst;
        SortDropBtn.Background = sortOn ? SoftActiveBg : InactiveBg;
        SortDropBtn.BorderBrush = sortOn ? activeBg : ChipBorder;
        SortDropBtn.Foreground = sortOn ? activeBg : InactiveFg;

        // Quick Ratings Strip
        foreach (var (btn, val) in new[] { (QuickRating8Btn, 8.0), (QuickRating7Btn, 7.0) })
        {
            bool on = Math.Abs(_minRating - val) < 0.01;
            btn.Background = on ? SoftActiveBg : TransparentBrush;
            btn.Foreground = on ? activeBg : MutedToggleFg;
            btn.FontWeight = on ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium;
        }

        // Quick Status Strip
        foreach (var (btn, target) in new[] { (StatusUnwatchedBtn, WatchStatusFilter.Unwatched), (StatusProgressBtn, WatchStatusFilter.InProgress) })
        {
            bool on = _statusFilter == target;
            btn.Background = on ? SoftActiveBg : TransparentBrush;
            btn.Foreground = on ? activeBg : MutedToggleFg;
            btn.FontWeight = on ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium;
        }
    }

    private void SaveSearchTerm(string term)
    {
        var clean = term.Trim();
        if (clean.Length < 2) return;
        AppServices.Current.StorageAndPrefs.AddRecentSearch(clean);
        RefreshRecent();
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        _ = AppServices.Current.PairingClient.TrackSearchQueryAsync(clean);
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
        bool inTextBox = focused is TextBox or PasswordBox;
        if (!inTextBox && e.Key == (global::Windows.System.VirtualKey)191) // '/' key
        {
            QueryBox.Focus(FocusState.Programmatic);
            QueryBox.SelectAll();
            e.Handled = true;
        }
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        _activeAutoIndex = -1;
        _filterDebounceTimer.Stop();
        _filterDebounceTimer.Start();
    }

    private void OnQueryKeyDown(object sender, KeyRoutedEventArgs e)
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
                QueryBox.Text = picked;
                SaveSearchTerm(picked);
            }
            else
            {
                _filterDebounceTimer.Stop();
                RunFilter();
                SaveSearchTerm(QueryBox.Text ?? string.Empty);
            }
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.Escape && !string.IsNullOrEmpty(QueryBox.Text))
        {
            QueryBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void OnClearQueryClicked(object sender, RoutedEventArgs e)
    {
        QueryBox.Text = string.Empty;
        QueryBox.Focus(FocusState.Programmatic);
    }

    private void OnAutocompleteClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string title)
        {
            QueryBox.Text = title;
            SaveSearchTerm(title);
        }
    }

    private void OnDynamicTrendingClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string title)
        {
            QueryBox.Text = title;
            SaveSearchTerm(title);
        }
    }

    private void OnCategoryClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && tag != _category)
        {
            _category = tag;
            UpdateCategoryRailIndicator(animate: true);
            RefreshDynamicTrending();
            RunFilter();
        }
    }

    private void OnToggleGenresClicked(object sender, RoutedEventArgs e)
    {
        _genresExpanded = !_genresExpanded;
        UpdateFilterStyles();
    }

    private void OnRatingMenuPicked(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && double.TryParse(item.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var r))
        {
            _minRating = r;
            UpdateFilterStyles();
            RunFilter();
        }
    }

    private void OnQuickRatingClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && double.TryParse(btn.Tag?.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var r))
        {
            _minRating = Math.Abs(_minRating - r) < 0.01 ? 0.0 : r;
            UpdateFilterStyles();
            RunFilter();
        }
    }

    private void OnStatusFilterClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            var picked = tag == "UNWATCHED" ? WatchStatusFilter.Unwatched : WatchStatusFilter.InProgress;
            _statusFilter = _statusFilter == picked ? WatchStatusFilter.All : picked;
            UpdateFilterStyles();
            RunFilter();
        }
    }

    private void OnYearPicked(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string tag)
        {
            _yearFilter = tag;
            YearLabelText.Text = item.Text;
            UpdateFilterStyles();
            RunFilter();
        }
    }

    private void OnSortPicked(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is string tag)
        {
            (_sortOrder, SortLabelText.Text) = tag switch
            {
                "OLDEST" => (CatalogSortOrder.OldestFirst, "Oldest"),
                "RATING_DESC" => (CatalogSortOrder.HighestRated, "Rating ↓"),
                "RATING_ASC" => (CatalogSortOrder.LowestRated, "Rating ↑"),
                "YEAR_DESC" => (CatalogSortOrder.ReleaseYear, "Year ↓"),
                "YEAR_ASC" => (CatalogSortOrder.OldestRelease, "Year ↑"),
                "TITLE_ASC" => (CatalogSortOrder.Alphabetical, "A - Z"),
                "TITLE_DESC" => (CatalogSortOrder.ReverseAlphabetical, "Z - A"),
                _ => (CatalogSortOrder.NewestFirst, "Latest")
            };
            UpdateFilterStyles();
            RunFilter();
        }
    }

    private void OnGenreChipClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string genre)
        {
            if (!_selectedGenres.Add(genre))
                _selectedGenres.Remove(genre);
            UpdateFilterStyles();
            RunFilter();
        }
    }

    private void OnRecentTagClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string q)
            QueryBox.Text = q;
    }

    private void OnRemoveRecentClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string q)
        {
            AppServices.Current.StorageAndPrefs.RemoveRecentSearch(q);
            RefreshRecent();
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
    }

    private void OnClearRecentClicked(object sender, RoutedEventArgs e)
    {
        var current = AppServices.Current.StorageAndPrefs.RecentSearches.ToList();
        if (current.Count == 0) return;

        _undoRecentSearches = current;
        AppServices.Current.StorageAndPrefs.ClearRecentSearches();
        RefreshRecent();
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();

        UndoBannerText.Text = $"Cleared {current.Count} recent {(current.Count == 1 ? "search" : "searches")}.";
        UndoBanner.Visibility = Visibility.Visible;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    private void OnUndoActionClicked(object sender, RoutedEventArgs e)
    {
        if (_undoRecentSearches is { Count: > 0 } saved)
        {
            for (int i = saved.Count - 1; i >= 0; i--)
                AppServices.Current.StorageAndPrefs.AddRecentSearch(saved[i]);
            RefreshRecent();
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
        HideUndoBanner();
    }

    private void OnDismissUndoClicked(object sender, RoutedEventArgs e) => HideUndoBanner();

    private void HideUndoBanner()
    {
        _undoTimer.Stop();
        _undoRecentSearches = null;
        UndoBanner.Visibility = Visibility.Collapsed;
    }

    private void OnResetFiltersClicked(object sender, RoutedEventArgs e)
    {
        QueryBox.Text = string.Empty;
        _category = "ALL";
        _selectedGenres.Clear();
        _minRating = 0;
        _yearFilter = "ALL";
        _sortOrder = CatalogSortOrder.NewestFirst;
        _statusFilter = WatchStatusFilter.All;
        YearLabelText.Text = "All years";
        SortLabelText.Text = "Latest";
        UpdateCategoryRailIndicator(animate: true);
        UpdateFilterStyles();
        RefreshDynamicTrending();
        RunFilter();
    }

    private void OnResultPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ClickableSurface surface && surface.Tag is SearchResultCardModel model)
            _lastPressedCard = model;
    }

    private void OnResultClicked(ClickableSurface surface)
    {
        if (_consumeHold()) return;
        if (surface.Tag is SearchResultCardModel model)
        {
            if (!string.IsNullOrWhiteSpace(QueryBox.Text))
                SaveSearchTerm(QueryBox.Text);
            MainWindow.ActiveInstance?.OpenDetails(model.Item);
        }
    }

    private void OnResultPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ClickableSurface surface)
            SetCardHoverVisuals(surface, hovered: true);
    }

    private void OnResultPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ClickableSurface surface)
            SetCardHoverVisuals(surface, hovered: false);
    }

    private static void SetCardHoverVisuals(ClickableSurface surface, bool hovered)
    {
        if (FindDescendant<Border>(surface, "PosterBorder") is { } border)
            border.BorderBrush = hovered ? HoverBorderBrush : DefaultBorderBrush;
        if (FindDescendant<Border>(surface, "HoverScrim") is { } scrim)
            scrim.Opacity = hovered ? 1.0 : 0.0;
        if (FindDescendant<Border>(surface, "HoverPlayBadge") is { } playBadge)
            playBadge.Opacity = hovered ? 1.0 : 0.0;
    }

    private static T? FindDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name) return match;
            var deep = FindDescendant<T>(child, name);
            if (deep is not null) return deep;
        }
        return null;
    }

    private async void OnResultRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is SearchResultCardModel model && XamlRoot is not null)
        {
            e.Handled = true;
            await MediaQuickActionsDialog.ShowAsync(model.Item, XamlRoot, RunFilter);
        }
    }

    private void OnOpenHomeClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("home");

    private void OnOpenNotificationsClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("notifications");

    private void OnOpenDownloadsClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("downloads");

    private void OnOpenMyListClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("mylist");

    private async void OnSurpriseMeClicked(object sender, RoutedEventArgs e)
    {
        var catalog = AppServices.Current.Catalog.Items;
        if (catalog.Count == 0) return;

        var dialog = new SurpriseMeDialog(catalog, _category);
        dialog.PlayChosen += item => MainWindow.ActiveInstance?.OpenPlayer(item, 0);
        dialog.DetailsChosen += item => MainWindow.ActiveInstance?.OpenDetails(item);
        await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dialog);
    }
}
