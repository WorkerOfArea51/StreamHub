using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Api;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.Input;
using StreamHub.Windows.UI.Controls;
using StreamHub.Windows.UI.Dialogs;
using StreamHub.Windows.UI.Menus;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class DetailsPage : Page
{
    private MediaItem _currentItem = new();
    private List<Episode> _normalizedEpisodes = new();
    private List<SeasonArcOption> _seasonOptions = new();
    private List<SeasonArcOption> _arcOptions = new();
    private string _selectedArcName = string.Empty;
    private string _episodeFilterQuery = string.Empty;
    private int _selectedTabIndex;
    private int _resumeGlobalIndex;
    private string _heroTrailerId = string.Empty;
    private ExtendedMediaDetails _extendedDetails = new("", "", Array.Empty<CastMember>(), Array.Empty<MediaTrailer>());
    private CancellationTokenSource? _metaCts;
    private int? _glowingGlobalIndex;
    private int _glowPulseStep;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _glowTimer;
    private readonly ObservableCollection<EpisodeRowViewModel> _episodeRows = new();
    private int _liveUpdatePending;
    private DateTimeOffset _suppressEpisodeClickUntilUtc = DateTimeOffset.MinValue;
    private readonly HorizontalShelfInputHelper _castInput;
    private readonly HorizontalShelfInputHelper _trailersInput;
    private readonly HorizontalShelfInputHelper _franchiseInput;
    private static readonly Dictionary<string, (double Offset, int TabIndex, string ArcName)> _savedScrollStates = new();

    public static void ClearSavedScroll(string mediaId) => _savedScrollStates.Remove(mediaId);

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;
        bool narrow = width < 700;
        DetailsBodyStack.Padding = narrow ? new Thickness(16, 0, 16, 0) : new Thickness(32, 0, 32, 0);
        HeroContentGrid.RowDefinitions.Clear();
        if (narrow)
        {
            PosterCardBorder.Width = 136;
            PosterCardBorder.Height = 198;
            TitleText.FontSize = 23;
            HeroContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            HeroContentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(HeroMetaPanel, 1);
            Grid.SetColumn(HeroMetaPanel, 0);
            Grid.SetColumnSpan(HeroMetaPanel, 2);
            HeroMetaPanel.VerticalAlignment = VerticalAlignment.Top;
        }
        else
        {
            PosterCardBorder.Width = 188;
            PosterCardBorder.Height = 274;
            TitleText.FontSize = 30;
            Grid.SetRow(HeroMetaPanel, 0);
            Grid.SetColumn(HeroMetaPanel, 1);
            Grid.SetColumnSpan(HeroMetaPanel, 1);
            HeroMetaPanel.VerticalAlignment = VerticalAlignment.Bottom;
        }
    }

    private static readonly Brush DefaultBorderBrush = DetailsPalette.BrushFromArgb(255, 42, 42, 56);
    private static readonly Brush ActiveBorderBrush = DetailsPalette.BrushFromArgb(255, 0, 255, 157);
    private static readonly Brush GlowAmberBrush = DetailsPalette.BrushFromArgb(255, 245, 158, 11);
    private static readonly Brush WatchedOnBg = DetailsPalette.BrushFromArgb(40, 16, 185, 129);
    private static readonly Brush WatchedOnFg = DetailsPalette.BrushFromArgb(255, 52, 211, 153);
    private static readonly Brush WatchedOffBg = DetailsPalette.BrushFromArgb(28, 255, 255, 255);
    private static readonly Brush WatchedOffFg = DetailsPalette.BrushFromArgb(255, 200, 204, 214);
    private static readonly Brush DlReadyColor = DetailsPalette.BrushFromArgb(255, 134, 239, 172);
    private static readonly Brush DlDoneBg = DetailsPalette.BrushFromArgb(38, 16, 185, 129);
    private static readonly Brush DlProgressColor = DetailsPalette.BrushFromArgb(255, 96, 165, 250);
    private static readonly Brush DlActiveBg = DetailsPalette.BrushFromArgb(38, 59, 130, 246);
    private static readonly Brush DlPausedColor = DetailsPalette.BrushFromArgb(255, 251, 191, 36);
    private static readonly Brush DlPausedBg = DetailsPalette.BrushFromArgb(38, 245, 158, 11);
    private static readonly Brush DlDefaultColor = DetailsPalette.BrushFromArgb(255, 224, 224, 232);
    private static readonly Brush DlIdleBg = DetailsPalette.BrushFromArgb(24, 255, 255, 255);
    private static readonly Brush ProgressCrimsonColor = DetailsPalette.BrushFromArgb(255, 229, 9, 20);
    private static readonly Brush ProgressGreenColor = DetailsPalette.BrushFromArgb(255, 76, 175, 80);
    private static readonly Brush ActiveTitleBrush = new SolidColorBrush(Colors.White);
    private static readonly Brush WatchedTitleBrush = DetailsPalette.BrushFromArgb(145, 255, 255, 255);
    private static readonly Brush FranchiseCurrentCardBg = DetailsPalette.BrushFromArgb(255, 22, 21, 30);
    private static readonly Brush FranchiseOtherCardBg = DetailsPalette.BrushFromArgb(255, 19, 18, 26);
    private static readonly Brush FranchiseGoldBrush = DetailsPalette.BrushFromArgb(255, 255, 215, 0);
    private static readonly Brush FranchiseOtherBorder = DetailsPalette.BrushFromArgb(255, 38, 36, 54);
    private static readonly Brush FranchiseDarkBadgeBg = DetailsPalette.BrushFromArgb(217, 0, 0, 0);
    private static readonly Brush FranchiseDarkBadgeBorder = DetailsPalette.BrushFromArgb(102, 255, 255, 255);
    private static readonly Brush BlackTextBrush = new SolidColorBrush(Colors.Black);
    private static readonly Brush TransparentBrush = new SolidColorBrush(Colors.Transparent);

    public DetailsPage()
    {
        InitializeComponent();
        EpisodesListView.ItemsSource = _episodeRows;
        Loaded += (_, _) => ApplyResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsXButton1Pressed)
            {
                e.Handled = true;
                OnBackClicked(this, new RoutedEventArgs());
            }
        };
        KeyDown += (_, e) =>
        {
            var focused = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
            bool inInput = focused is TextBox or PasswordBox;
            bool altDown = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Menu)
                .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

            if (e.Key == global::Windows.System.VirtualKey.Left && altDown)
            {
                e.Handled = true;
                OnBackClicked(this, new RoutedEventArgs());
                return;
            }

            if (inInput) return;

            if (e.Key == (global::Windows.System.VirtualKey)191 && EpisodeFilterBorder.Visibility == Visibility.Visible)
            {
                EpisodeFilterBox.Focus(FocusState.Programmatic);
                EpisodeFilterBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == global::Windows.System.VirtualKey.Space && focused is not Button)
            {
                OnWatchPrimaryClicked(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == global::Windows.System.VirtualKey.M)
            {
                OnBookmarkClicked(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key is global::Windows.System.VirtualKey.Number1 or global::Windows.System.VirtualKey.NumberPad1)
            {
                SelectTab(0);
                e.Handled = true;
            }
            else if (e.Key is global::Windows.System.VirtualKey.Number2 or global::Windows.System.VirtualKey.NumberPad2)
            {
                SelectTab(1);
                e.Handled = true;
            }
            else if (e.Key is global::Windows.System.VirtualKey.Number3 or global::Windows.System.VirtualKey.NumberPad3)
            {
                SelectTab(2);
                e.Handled = true;
            }
        };
        _castInput = HorizontalShelfInputHelper.Attach(CastScroll, CastHost, payload =>
        {
            if (payload is string actorName && !string.IsNullOrWhiteSpace(actorName))
                OpenCastSearch(actorName);
        });
        _castInput.BindArrows(CastPrevBtn, CastNextBtn);

        _trailersInput = HorizontalShelfInputHelper.Attach(TrailersScroll, TrailersHost, async payload =>
        {
            if (payload is string vid && !string.IsNullOrWhiteSpace(vid))
                await OpenTrailerAsync(vid);
        });
        _trailersInput.BindArrows(TrailersPrevBtn, TrailersNextBtn);

        _franchiseInput = HorizontalShelfInputHelper.Attach(FranchiseScroll, FranchiseContentHost, payload =>
        {
            if (payload is MediaItem target) OpenFranchiseItem(target);
        });
        _franchiseInput.BindArrows(FranchisePrevBtn, FranchiseNextBtn);
    }

    private async void OpenCastSearch(string actorName)
    {
        var url = $"https://www.google.com/search?q={Uri.EscapeDataString(actorName.Trim())}";
        try
        {
            var launched = await global::Windows.System.Launcher.LaunchUriAsync(new Uri(url));
            if (!launched)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
        }
        catch
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true }); } catch { }
        }
    }

    private async System.Threading.Tasks.Task OpenTrailerAsync(string vid)
    {
        if (XamlRoot is null) return;
        MainWindow.ActiveInstance?.PauseMiniPlayer();
        await TrailerPlayerDialog.ShowAsync(XamlRoot, vid, _currentItem.Title);
    }

    private void OpenFranchiseItem(MediaItem target)
    {
        if (!target.Id.Equals(_currentItem.Id, StringComparison.OrdinalIgnoreCase))
            MainWindow.ActiveInstance?.OpenDetails(target);
    }

    private void OnCastCardClicked(ClickableSurface surface)
    {
        if (_castInput.ShouldSuppressSurfaceClick() || surface.Tag is not string actorName || string.IsNullOrWhiteSpace(actorName)) return;
        _castInput.MarkActivated();
        OpenCastSearch(actorName);
    }

    private async void OnTrailerCardClicked(ClickableSurface surface)
    {
        if (_trailersInput.ShouldSuppressSurfaceClick() || surface.Tag is not string vid || string.IsNullOrWhiteSpace(vid)) return;
        _trailersInput.MarkActivated();
        await OpenTrailerAsync(vid);
    }

    private void OnFranchiseCardClicked(ClickableSurface surface)
    {
        if (_franchiseInput.ShouldSuppressSurfaceClick() || surface.Tag is not MediaItem target) return;
        _franchiseInput.MarkActivated();
        OpenFranchiseItem(target);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AppServices.Current.Downloads.DownloadsUpdated += OnLiveChanged;
        AppServices.Current.WatchHistory.HistoryUpdated += OnLiveChanged;
        AppServices.Current.MyList.MyListUpdated += OnLiveChanged;

        if (e.Parameter is MediaItem item)
        {
            bool returningToSameShow = e.NavigationMode == NavigationMode.Back
                && item.Id.Equals(_currentItem.Id, StringComparison.OrdinalIgnoreCase);

            if (returningToSameShow)
            {
                BindEpisodesAndProgress();
                UpdateBookmarkAndWatchedLabels();
                if (!StartResumeGlowIfActive(scrollIntoView: true) && _savedScrollStates.TryGetValue(item.Id, out var saved))
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        RootScroll.ChangeView(null, saved.Offset, null, disableAnimation: true));
                }
                return;
            }

            _currentItem = item;
            BindShow(item);

            if (StartResumeGlowIfActive(scrollIntoView: true))
            {
                // Keep auto-scroll & 5s glow focused on the watched episode
            }
            else if (e.NavigationMode == NavigationMode.Back && _savedScrollStates.TryGetValue(item.Id, out var prevSaved))
            {
                _selectedArcName = prevSaved.ArcName;
                BuildSeasonAndArcFlyouts();
                SelectTab(prevSaved.TabIndex);
                BindEpisodesAndProgress();
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    RootScroll.ChangeView(null, prevSaved.Offset, null, disableAnimation: true));
            }
            else
            {
                DispatcherQueue.TryEnqueue(() => RootScroll.ChangeView(null, 0, null, disableAnimation: true));
            }
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (!string.IsNullOrEmpty(_currentItem.Id))
        {
            if (e.NavigationMode == NavigationMode.Back)
                _savedScrollStates.Remove(_currentItem.Id);
            else
                _savedScrollStates[_currentItem.Id] = (RootScroll.VerticalOffset, _selectedTabIndex, _selectedArcName);
        }

        _glowTimer?.Stop();
        var prevMetaCts = _metaCts;
        _metaCts = null;
        prevMetaCts?.Cancel();
        prevMetaCts?.Dispose();
        AppServices.Current.Downloads.DownloadsUpdated -= OnLiveChanged;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnLiveChanged;
        AppServices.Current.MyList.MyListUpdated -= OnLiveChanged;
    }

    private void OnLiveChanged()
    {
        if (Interlocked.Exchange(ref _liveUpdatePending, 1) == 1) return;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _liveUpdatePending, 0);
            if (!IsLoaded || string.IsNullOrEmpty(_currentItem.Id)) return;
            BindEpisodesAndProgress();
            UpdateBookmarkAndWatchedLabels();
        }))
        {
            Interlocked.Exchange(ref _liveUpdatePending, 0);
        }
    }

    private void BindShow(MediaItem item)
    {
        _glowTimer?.Stop();
        var prevMetaCts = _metaCts;
        _metaCts = null;
        prevMetaCts?.Cancel();
        prevMetaCts?.Dispose();
        _metaCts = new CancellationTokenSource();
        var ct = _metaCts.Token;

        bool isAnime = item.Category.Contains("Anime", StringComparison.OrdinalIgnoreCase);
        bool isMovie = IsMovie(item);

        var yearSuffix = !string.IsNullOrWhiteSpace(item.ReleaseYear) && !item.Title.Contains(item.ReleaseYear)
            ? $" ({item.ReleaseYear})" : string.Empty;
        TitleText.Text = item.Title + yearSuffix;
        BadgeText.Text = FranchiseService.GetPosterBadge(item);

        if (!string.IsNullOrWhiteSpace(item.Rating))
        {
            SourceRatingChip.Visibility = Visibility.Visible;
            SourceRatingChip.Background = isAnime ? DetailsPalette.BrushFromArgb(255, 2, 169, 255) : DetailsPalette.BrushFromArgb(255, 245, 197, 24);
            SourceRatingLabel.Text = isAnime ? "AniList" : "IMDb";
            SourceRatingLabel.Foreground = new SolidColorBrush(isAnime ? Colors.White : Colors.Black);
            RatingScoreText.Text = item.Rating;
            RatingScoreText.Foreground = isAnime ? DetailsPalette.BrushFromArgb(255, 2, 169, 255) : DetailsPalette.BrushFromArgb(255, 245, 197, 24);
        }
        else
        {
            SourceRatingChip.Visibility = Visibility.Collapsed;
            RatingScoreText.Text = string.Empty;
        }

        MaturityChip.Visibility = !string.IsNullOrWhiteSpace(item.MaturityRating) ? Visibility.Visible : Visibility.Collapsed;
        MaturityText.Text = item.MaturityRating;

        MetaLineText.Text = string.Join(" · ", new[] { item.Studio, item.Duration, item.Status }.Where(s => !string.IsNullOrWhiteSpace(s)));
        GenresControl.ItemsSource = item.Genres
            .Where(g => !string.IsNullOrWhiteSpace(g) &&
                        !g.Equals("Anime", StringComparison.OrdinalIgnoreCase) &&
                        !g.Equals("Movie", StringComparison.OrdinalIgnoreCase) &&
                        !g.Equals("Movies", StringComparison.OrdinalIgnoreCase) &&
                        !g.Equals("Series", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        SynopsisText.Text = string.IsNullOrWhiteSpace(item.Description) ? "No synopsis available." : item.Description;

        ImageDiskCacheService.BindImage(PosterImage, item.PosterUrl);
        _heroTrailerId = TrailerPlayerDialog.CleanYouTubeId(item.TrailerId.Length > 0 ? item.TrailerId : item.Trailers.FirstOrDefault()?.Id ?? "");
        HeroTrailerPill.Visibility = !string.IsNullOrWhiteSpace(_heroTrailerId) ? Visibility.Visible : Visibility.Collapsed;
        HeroBackdropTapSurface.IsHitTestVisible = !string.IsNullOrWhiteSpace(_heroTrailerId);
        HeroBackdropTapSurface.IsTabStop = HeroBackdropTapSurface.IsHitTestVisible;

        var backdrop = !string.IsNullOrWhiteSpace(item.BannerUrl)
            ? item.BannerUrl
            : (!string.IsNullOrWhiteSpace(_heroTrailerId) ? $"https://img.youtube.com/vi/{_heroTrailerId}/maxresdefault.jpg" : item.PosterUrl);
        ImageDiskCacheService.BindImage(BannerImage, backdrop);

        BindTechSpecs(item);

        _normalizedEpisodes = EpisodeOrderingService.NormalizeAndSort(item.Episodes);
        _seasonOptions = FranchiseService.BuildSeasonOptions(item, AppServices.Current.Catalog.Items);
        _arcOptions = FranchiseService.BuildArcOptions(item);
        _selectedArcName = _arcOptions.FirstOrDefault()?.InternalArcName ?? string.Empty;
        _episodeFilterQuery = string.Empty;
        EpisodeFilterBox.Text = string.Empty;
        ClearEpisodeFilterBtn.Visibility = Visibility.Collapsed;
        EpisodeFilterBorder.Visibility = !isMovie && _normalizedEpisodes.Count > 12 ? Visibility.Visible : Visibility.Collapsed;
        TabMoreLikeBtn.Content = "MORE LIKE THIS";

        BuildSeasonAndArcFlyouts();
        BindFranchise(item);

        _extendedDetails = new ExtendedMediaDetails(item.Director, item.Writers, item.CastMembers, item.Trailers);
        BindExtendedUI(item);
        BindEpisodesAndProgress();
        UpdateBookmarkAndWatchedLabels();
        SelectTab(0, isMovie);

        var warmEp = _normalizedEpisodes.ElementAtOrDefault(_resumeGlobalIndex) ?? _normalizedEpisodes.FirstOrDefault();
        if (warmEp is not null)
        {
            var warmUrl = string.IsNullOrWhiteSpace(warmEp.StreamUrl) ? warmEp.MirrorStreamUrl : warmEp.StreamUrl;
            AppServices.Current.StreamPrewarm.PrewarmOnDetailsOpen(warmUrl);
        }

        _ = LoadRemoteMetadataAndRecsAsync(item, isMovie, isAnime, ct);
    }

    private async System.Threading.Tasks.Task LoadRemoteMetadataAndRecsAsync(MediaItem item, bool isMovie, bool isAnime, CancellationToken ct)
    {
        var ext = await AppServices.Current.DetailsMetadata.FetchExtendedDetailsAsync(item, ct);
        if (!ct.IsCancellationRequested)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _extendedDetails = ext;
                BindExtendedUI(item);
                if (_glowingGlobalIndex is int gIdx && _glowTimer?.IsRunning == true)
                    _ = ScrollToEpisodeRowAsync(gIdx, ct);
            });
        }

        var recs = await AppServices.Current.DetailsMetadata.FetchRecommendationsAsync(item, ct);
        if (!ct.IsCancellationRequested)
            DispatcherQueue.TryEnqueue(() => BindRecommendations(recs, isMovie, isAnime));
    }

    private void BindTechSpecs(MediaItem item)
    {
        var specs = new List<SpecBadgeModel>();
        if (!string.IsNullOrWhiteSpace(item.MediaInfo.Resolution))
            specs.Add(MakeSpec(item.MediaInfo.Resolution, 42, 56, 189, 248));
        if (!string.IsNullOrWhiteSpace(item.MediaInfo.VideoCodec))
            specs.Add(MakeSpec(item.MediaInfo.VideoCodec, 42, 168, 85, 247));
        foreach (var audio in item.MediaInfo.AudioTracks.Where(a => !string.IsNullOrWhiteSpace(a)).Take(4))
            specs.Add(MakeSpec($"\U0001F3A7 {audio}", 42, 34, 211, 238));
        foreach (var sub in item.MediaInfo.SubtitleTracks.Where(s => !string.IsNullOrWhiteSpace(s)).Take(4))
            specs.Add(MakeSpec($"\U0001F4AC {sub}", 42, 16, 185, 129));
        if (!string.IsNullOrWhiteSpace(item.MediaInfo.Bitrate))
            specs.Add(MakeSpec(item.MediaInfo.Bitrate, 42, 245, 158, 11));
        if (!string.IsNullOrWhiteSpace(item.MediaInfo.FileSize))
            specs.Add(MakeSpec(item.MediaInfo.FileSize, 42, 244, 63, 94));
        if (specs.Count == 0)
            specs.Add(MakeSpec("HD Stream", 42, 56, 189, 248));

        TechSpecsControl.ItemsSource = specs;
    }

    private static SpecBadgeModel MakeSpec(string label, byte a, byte r, byte g, byte b) => new(
        label,
        DetailsPalette.BrushFromArgb(a, r, g, b),
        DetailsPalette.BrushFromArgb(95, r, g, b),
        DetailsPalette.BrushFromArgb(255, r, g, b));

    private void BindExtendedUI(MediaItem item)
    {
        bool isAnime = item.Category.Contains("Anime", StringComparison.OrdinalIgnoreCase);
        bool isMovie = IsMovie(item);

        var dir = !string.IsNullOrWhiteSpace(_extendedDetails.Director) ? _extendedDetails.Director : item.Director;
        var wri = !string.IsNullOrWhiteSpace(_extendedDetails.Writers) ? _extendedDetails.Writers : item.Writers;
        DirectorBox.Visibility = !string.IsNullOrWhiteSpace(dir) ? Visibility.Visible : Visibility.Collapsed;
        DirectorText.Text = dir;
        WritersBox.Visibility = !string.IsNullOrWhiteSpace(wri) ? Visibility.Visible : Visibility.Collapsed;
        WritersHeaderLabel.Text = isAnime ? "ORIGINAL CREATOR / WRITER" : "WRITERS";
        WritersText.Text = wri;
        CreditsGrid.Visibility = (DirectorBox.Visibility == Visibility.Visible || WritersBox.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;

        var castSource = _extendedDetails.CastMembers.Count > 0 ? _extendedDetails.CastMembers : item.CastMembers;
        if (castSource.Count > 0)
        {
            CastSection.Visibility = Visibility.Visible;
            CastHeaderText.Text = isAnime ? $"\U0001F38C VOICE CAST & CHARACTERS ({castSource.Count})" : $"\U0001F465 TOP CAST & CHARACTERS ({castSource.Count})";
            CastControl.ItemsSource = castSource.Select(c =>
            {
                bool hasPhoto = Uri.TryCreate(c.ProfileUrl, UriKind.Absolute, out _);
                var words = c.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var ini = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}".ToUpperInvariant() : (c.Name.Length >= 2 ? c.Name[..2].ToUpperInvariant() : "?");
                return new CastCardModel(
                    c.Name,
                    string.IsNullOrWhiteSpace(c.Character) ? "Cast" : c.Character,
                    hasPhoto ? c.ProfileUrl : null,
                    ini,
                    hasPhoto ? Visibility.Visible : Visibility.Collapsed,
                    hasPhoto ? Visibility.Collapsed : Visibility.Visible);
            }).ToList();
            DispatcherQueue.TryEnqueue(_castInput.UpdateArrowVisibility);
        }
        else CastSection.Visibility = Visibility.Collapsed;

        var trailers = new List<MediaTrailer>();
        if (!string.IsNullOrWhiteSpace(_heroTrailerId))
            trailers.Add(new MediaTrailer { Id = _heroTrailerId, Title = "Official Main Trailer", Type = "Trailer", IsOfficial = true });
        foreach (var t in _extendedDetails.Trailers)
        {
            var cid = TrailerPlayerDialog.CleanYouTubeId(t.Id);
            if (!string.IsNullOrWhiteSpace(cid) && trailers.All(x => !x.Id.Equals(cid, StringComparison.OrdinalIgnoreCase)))
                trailers.Add(new MediaTrailer { Id = cid, Title = t.Title, Type = t.Type, IsOfficial = t.IsOfficial });
        }
        if (string.IsNullOrWhiteSpace(_heroTrailerId) && trailers.Count > 0)
        {
            _heroTrailerId = trailers[0].Id;
            HeroTrailerPill.Visibility = Visibility.Visible;
            HeroBackdropTapSurface.IsHitTestVisible = true;
            HeroBackdropTapSurface.IsTabStop = true;
        }
        TrailersSection.Visibility = trailers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TrailersHeaderText.Text = $"\U0001F3AC TRAILERS & CLIPS ({trailers.Count})";
        TrailersControl.ItemsSource = trailers.Select(t => new TrailerCardModel(
            t.Id, t.Title, t.Type, $"https://img.youtube.com/vi/{t.Id}/hqdefault.jpg",
            t.IsOfficial ? Visibility.Visible : Visibility.Collapsed)).ToList();
        DispatcherQueue.TryEnqueue(_trailersInput.UpdateArrowVisibility);

        var infoRows = new List<ExtendedInfoRowModel>();
        if (item.Genres.Count > 0) infoRows.Add(new("Genres", string.Join(", ", item.Genres)));
        if (!string.IsNullOrWhiteSpace(item.FranchiseTitle)) infoRows.Add(new("Franchise Universe", item.FranchiseTitle));
        if (!isMovie && item.SeasonNumber > 0) infoRows.Add(new("Season Number", $"Season {item.SeasonNumber}"));
        if (!string.IsNullOrWhiteSpace(item.RelationType)) infoRows.Add(new("Franchise Relation", item.RelationType));
        if (!string.IsNullOrWhiteSpace(item.Synonyms)) infoRows.Add(new("Synonyms", item.Synonyms));
        if (!isMovie && !string.IsNullOrWhiteSpace(item.TotalEpisodes)) infoRows.Add(new("Total Episodes", item.TotalEpisodes));
        if (!string.IsNullOrWhiteSpace(item.Status)) infoRows.Add(new("Status", item.Status));
        if (!string.IsNullOrWhiteSpace(item.MaturityRating)) infoRows.Add(new("Maturity Rating", item.MaturityRating));
        if (!string.IsNullOrWhiteSpace(item.Aired)) infoRows.Add(new(isMovie ? "Release Date" : "Aired Dates", item.Aired));
        if (!string.IsNullOrWhiteSpace(item.Premiered)) infoRows.Add(new("Premiered", item.Premiered));
        if (!string.IsNullOrWhiteSpace(item.Producers)) infoRows.Add(new("Producers", item.Producers));
        if (!string.IsNullOrWhiteSpace(item.Studio)) infoRows.Add(new("Studio", item.Studio));
        if (!string.IsNullOrWhiteSpace(item.Source)) infoRows.Add(new("Source", item.Source));
        if (!string.IsNullOrWhiteSpace(dir)) infoRows.Add(new("Director", dir));
        if (!string.IsNullOrWhiteSpace(wri)) infoRows.Add(new(isAnime ? "Original Creator / Writer" : "Writers", wri));
        if (castSource.Count > 0) infoRows.Add(new("Cast Members", $"{castSource.Count} credited"));
        if (trailers.Count > 0) infoRows.Add(new("Trailers & Clips", $"{trailers.Count} available"));
        if (!string.IsNullOrWhiteSpace(_heroTrailerId)) infoRows.Add(new("YouTube Trailer ID", _heroTrailerId));
        if (!isAnime && !string.IsNullOrWhiteSpace(item.TmdbId)) infoRows.Add(new("TMDB ID", item.TmdbId));
        if (!string.IsNullOrWhiteSpace(item.AnilistId)) infoRows.Add(new("AniList ID", item.AnilistId));
        ExtendedInfoControl.ItemsSource = infoRows;
    }

    private void BuildSeasonAndArcFlyouts()
    {
        bool showSeasons = _seasonOptions.Count > 1;
        bool showArcs = _arcOptions.Count >= 1;

        SeasonPickerBtn.Visibility = showSeasons ? Visibility.Visible : Visibility.Collapsed;
        ArcPickerBtn.Visibility = showArcs ? Visibility.Visible : Visibility.Collapsed;
        SeasonPickerBtn.CornerRadius = showSeasons && showArcs ? new CornerRadius(12, 4, 4, 12) : new CornerRadius(12);
        ArcPickerBtn.CornerRadius = showSeasons && showArcs ? new CornerRadius(4, 12, 12, 4) : new CornerRadius(12);

        SeasonFlyoutPanel.Children.Clear();
        if (showSeasons)
        {
            SeasonPickerLabel.Text = _seasonOptions.FirstOrDefault(s => s.IsCurrent)?.ShortLabel ?? $"Season {_currentItem.SeasonNumber}";
            AddFlyoutHeader(SeasonFlyoutPanel, "SELECT SEASON");
            AddFlyoutDivider(SeasonFlyoutPanel);
            foreach (var opt in _seasonOptions)
            {
                var captured = opt;
                AddFlyoutOptionButton(
                    SeasonFlyoutPanel,
                    title: $"{opt.Title} ({opt.Badge})",
                    subtitle: opt.Subtitle,
                    isSelected: opt.IsCurrent,
                    accent: false,
                    onClick: () =>
                    {
                        SeasonFlyout.Hide();
                        if (captured.IsExternalMedia && captured.TargetMediaItem is not null)
                            MainWindow.ActiveInstance?.OpenDetails(captured.TargetMediaItem);
                    });
            }
        }

        ArcFlyoutPanel.Children.Clear();
        if (showArcs)
        {
            AddFlyoutHeader(ArcFlyoutPanel, "SELECT STORY ARC");
            AddFlyoutDivider(ArcFlyoutPanel);
            AddFlyoutOptionButton(
                ArcFlyoutPanel,
                title: "All Arcs",
                subtitle: $"{_normalizedEpisodes.Count} Episodes",
                isSelected: string.IsNullOrEmpty(_selectedArcName),
                accent: false,
                onClick: () =>
                {
                    _selectedArcName = string.Empty;
                    ArcFlyout.Hide();
                    BindEpisodesAndProgress();
                    BuildSeasonAndArcFlyouts();
                });
            foreach (var arc in _arcOptions)
            {
                var captured = arc;
                bool on = string.Equals(_selectedArcName, arc.InternalArcName, StringComparison.OrdinalIgnoreCase);
                AddFlyoutOptionButton(
                    ArcFlyoutPanel,
                    title: arc.Title,
                    subtitle: arc.Subtitle,
                    isSelected: on,
                    accent: false,
                    onClick: () =>
                    {
                        _selectedArcName = captured.InternalArcName;
                        ArcFlyout.Hide();
                        BindEpisodesAndProgress();
                        BuildSeasonAndArcFlyouts();
                    });
            }
            ArcPickerLabel.Text = string.IsNullOrEmpty(_selectedArcName) ? "All Arcs" : _selectedArcName;
        }
    }

    private void BindEpisodesAndProgress()
    {
        bool isMovie = IsMovie(_currentItem);
        bool hasPlayable = _normalizedEpisodes.Count > 0;
        var progress = AppServices.Current.WatchHistory.GetProgress(_currentItem.Id);
        _resumeGlobalIndex = 0;

        WatchPrimaryButton.IsEnabled = hasPlayable;
        if (!hasPlayable)
        {
            WatchPrimaryButton.Content = "No Streams Available";
        }
        else if (progress is not null && progress.PositionMs > 5_000 && !progress.IsCompleted)
        {
            int idx = _normalizedEpisodes.FindIndex(ep =>
                !string.IsNullOrWhiteSpace(progress.EpisodeTitle) &&
                ep.Title.Equals(progress.EpisodeTitle, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                idx = _normalizedEpisodes.FindIndex(ep => ep.EpisodeNumber == progress.EpisodeNumber);
            if (idx >= 0) _resumeGlobalIndex = idx;
            var posStr = FormatPlaybackTime(progress.PositionMs);
            WatchPrimaryButton.Content = _normalizedEpisodes.Count > 1 ? $"\u25B6 Resume EP {progress.EpisodeNumber} ({posStr})" : $"\u25B6 Resume Movie ({posStr})";
        }
        else
        {
            WatchPrimaryButton.Content = isMovie ? "\u25B6 Play Movie" : (_normalizedEpisodes.Count > 1 ? "\u25B6 Play Ep 1" : "\u25B6 Play");
        }

        var targetDl = hasPlayable ? AppServices.Current.Downloads.GetItem(_currentItem.Id, _resumeGlobalIndex) : null;
        bool heroOfflineReady = targetDl is { IsCompleted: true } && System.IO.File.Exists(targetDl.LocalFilePath);
        OfflineReadyHeroPill.Visibility = heroOfflineReady ? Visibility.Visible : Visibility.Collapsed;

        var epQuery = _episodeFilterQuery.Trim();
        var rows = new List<EpisodeRowViewModel>();
        int watchedCount = 0;
        for (int i = 0; i < _normalizedEpisodes.Count; i++)
        {
            var ep = _normalizedEpisodes[i];
            if (!isMovie && !string.IsNullOrWhiteSpace(_selectedArcName) && !ep.ArcName.Trim().Equals(_selectedArcName.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            var cleanedTitle = CleanEpisodeTitle(ep.Title, ep.EpisodeNumber, isMovie);
            if (!string.IsNullOrEmpty(epQuery))
            {
                bool matchesQuery = ep.EpisodeNumber.ToString().Contains(epQuery, StringComparison.OrdinalIgnoreCase) ||
                                    cleanedTitle.Contains(epQuery, StringComparison.OrdinalIgnoreCase) ||
                                    ep.ArcName.Contains(epQuery, StringComparison.OrdinalIgnoreCase);
                if (!matchesQuery) continue;
            }

            bool watched = progress?.IsCompleted == true || progress?.CompletedEpisodeIndices.Contains(i) == true;
            if (watched) watchedCount++;

            bool isResumable = progress is not null && !watched && progress.PositionMs > 5_000 &&
                ((!string.IsNullOrWhiteSpace(progress.EpisodeTitle) && ep.Title.Equals(progress.EpisodeTitle, StringComparison.OrdinalIgnoreCase)) ||
                 (string.IsNullOrWhiteSpace(progress.EpisodeTitle) && ep.EpisodeNumber == progress.EpisodeNumber) ||
                 (_resumeGlobalIndex == i && !progress.IsCompleted));
            double ratio = watched ? 1.0 : (isResumable && progress!.DurationMs > 0 ? Math.Clamp((double)progress.PositionMs / progress.DurationMs, 0.04, 0.99) : 0.0);

            var durationTag = FormatDurationTag(ep);
            var dl = AppServices.Current.Downloads.GetItem(_currentItem.Id, i);
            bool offlineReady = dl is { IsCompleted: true } && System.IO.File.Exists(dl.LocalFilePath);

            var subParts = new List<string>();
            if (isMovie && _normalizedEpisodes.Count > 1) subParts.Add($"Stream {i + 1}");
            if (!string.IsNullOrWhiteSpace(ep.ArcName)) subParts.Add(ep.ArcName);
            if (!string.IsNullOrWhiteSpace(ep.FileSize)) subParts.Add(ep.FileSize);
            if (offlineReady) subParts.Add("Saved Offline");
            if (watched) subParts.Add("\u2713 Watched");
            else if (isResumable) subParts.Add($"Resume {FormatPlaybackTime(progress!.PositionMs)}");

            var (dlGlyph, dlBg, dlColor, dlTip, dlPct, dlRing) = dl switch
            {
                { IsCompleted: true } => ("\uE73E", DlDoneBg, DlReadyColor, "Saved offline — Open Downloads", 100.0, Visibility.Collapsed),
                { Status: DownloadItemStatus.Downloading } => ("\uE711", DlActiveBg, DlProgressColor, $"Downloading {dl.ProgressPercent:F0}% — Click to cancel", Math.Max(3, dl.ProgressPercent), Visibility.Visible),
                { Status: DownloadItemStatus.Queued } => ("\uE823", DlActiveBg, DlProgressColor, "Queued — Click to cancel", 5.0, Visibility.Visible),
                { Status: DownloadItemStatus.Failed } => ("\uE72C", DlPausedBg, DlPausedColor, string.IsNullOrWhiteSpace(dl.LastError) ? "Download failed — Click to retry" : $"Failed: {dl.LastError} — Click to retry", Math.Max(2, dl.ProgressPercent), Visibility.Collapsed),
                { Status: DownloadItemStatus.Paused or DownloadItemStatus.PausedWaitingNetwork } => ("\uE768", DlPausedBg, DlPausedColor, $"Paused ({dl.ProgressPercent:F0}%) — Click to resume", Math.Max(2, dl.ProgressPercent), Visibility.Visible),
                _ => ("\uE896", DlIdleBg, DlDefaultColor, "Download offline", 0.0, Visibility.Collapsed)
            };

            var thumb = !string.IsNullOrWhiteSpace(ep.ThumbnailUrl) ? ep.ThumbnailUrl
                : (!string.IsNullOrWhiteSpace(_currentItem.BannerUrl) ? _currentItem.BannerUrl : _currentItem.PosterUrl);

            var rowBorder = _glowingGlobalIndex == i
                ? new SolidColorBrush(AppServices.Current.Theme.CurrentAccent.Primary)
                : (isResumable ? ActiveBorderBrush : DefaultBorderBrush);

            rows.Add(new EpisodeRowViewModel(
                i,
                ep.EpisodeNumber,
                cleanedTitle,
                watched ? WatchedTitleBrush : ActiveTitleBrush,
                string.Join(" \u00B7 ", subParts),
                durationTag,
                string.IsNullOrEmpty(durationTag) ? Visibility.Collapsed : Visibility.Visible,
                Uri.TryCreate(thumb, UriKind.Absolute, out _) ? thumb : null,
                ratio,
                watched ? ProgressGreenColor : ProgressCrimsonColor,
                ratio > 0 ? Visibility.Visible : Visibility.Collapsed,
                watched,
                "\uE73E",
                watched ? WatchedOnBg : WatchedOffBg,
                watched ? WatchedOnFg : WatchedOffFg,
                rowBorder,
                dlGlyph,
                dlBg,
                dlColor,
                dlTip,
                dlPct,
                dlRing));
        }

        TabEpisodesBtn.Content = isMovie ? $"STREAMS ({_normalizedEpisodes.Count})" : $"EPISODES ({_normalizedEpisodes.Count})";
        EpisodesHeaderText.Text = !string.IsNullOrWhiteSpace(_selectedArcName) ? _selectedArcName : (isMovie ? $"Stream Sources ({rows.Count})" : $"Episodes ({rows.Count})");
        WatchedCounterText.Text = rows.Count > 0 ? $"{watchedCount}/{rows.Count} watched" : "";
        bool allSeasonWatched = rows.Count > 0 && watchedCount == rows.Count;
        MarkSeasonWatchedBtn.Content = allSeasonWatched ? "\u2713 Season Watched" : "\u2713 Mark Watched";
        MarkSeasonWatchedBtn.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NoStreamsEmptyState.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var targetSet = rows.Select(r => r.GlobalIndex).ToHashSet();
        for (int k = _episodeRows.Count - 1; k >= 0; k--)
        {
            if (!targetSet.Contains(_episodeRows[k].GlobalIndex))
                _episodeRows.RemoveAt(k);
        }

        for (int k = 0; k < rows.Count; k++)
        {
            var src = rows[k];
            int existingIdx = -1;
            for (int j = k; j < _episodeRows.Count; j++)
            {
                if (_episodeRows[j].GlobalIndex == src.GlobalIndex)
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx == k)
            {
                _episodeRows[k].UpdateFrom(src);
            }
            else if (existingIdx > k)
            {
                _episodeRows.Move(existingIdx, k);
                _episodeRows[k].UpdateFrom(src);
            }
            else
            {
                _episodeRows.Insert(k, src);
            }
        }
        UpdateDownloadButtons(rows.Count);
    }

    private static string FormatPlaybackTime(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"mm\:ss");
    }

    private bool StartResumeGlowIfActive(bool scrollIntoView)
    {
        var prog = AppServices.Current.WatchHistory.GetProgress(_currentItem.Id);
        if (prog is null || prog.IsCompleted || prog.PositionMs <= 5_000 || _normalizedEpisodes.Count == 0)
            return false;

        int targetIdx = _normalizedEpisodes.FindIndex(ep =>
            (!string.IsNullOrWhiteSpace(prog.EpisodeTitle) && ep.Title.Equals(prog.EpisodeTitle, StringComparison.OrdinalIgnoreCase)) ||
            ep.EpisodeNumber == prog.EpisodeNumber);
        if (targetIdx < 0) return false;

        var targetEp = _normalizedEpisodes[targetIdx];
        if (!string.IsNullOrWhiteSpace(targetEp.ArcName) && !targetEp.ArcName.Equals(_selectedArcName, StringComparison.OrdinalIgnoreCase))
        {
            _selectedArcName = targetEp.ArcName;
            BuildSeasonAndArcFlyouts();
        }
        SelectTab(0);
        _glowingGlobalIndex = targetIdx;
        _glowPulseStep = 0;
        BindEpisodesAndProgress();

        if (_glowTimer is null)
        {
            _glowTimer = DispatcherQueue.CreateTimer();
            _glowTimer.Interval = TimeSpan.FromMilliseconds(500);
            _glowTimer.Tick += (_, _) =>
            {
                if (!IsLoaded)
                {
                    _glowTimer?.Stop();
                    return;
                }
                if (MainWindow.ActiveInstance is { } win && NativeOS.WindowBackdropHelper.IsWindowMinimized(win)) return;
                _glowPulseStep++;
                if (_glowPulseStep >= 10)
                {
                    _glowTimer?.Stop();
                    _glowingGlobalIndex = null;
                }
                UpdateGlowingRowBrushOnly();
            };
        }
        _glowTimer.Stop();
        _glowTimer.Start();

        if (scrollIntoView)
        {
            if (_metaCts is null || _metaCts.IsCancellationRequested)
                _metaCts = new CancellationTokenSource();
            _ = ScrollToEpisodeRowAsync(targetIdx, _metaCts.Token);
        }
        return true;
    }

    private void UpdateGlowingRowBrushOnly()
    {
        if (EpisodesListView.ItemsSource is not IEnumerable<EpisodeRowViewModel> rows) return;
        var accentBrush = new SolidColorBrush(AppServices.Current.Theme.CurrentAccent.Primary);
        foreach (var row in rows)
        {
            if (_glowingGlobalIndex == row.GlobalIndex)
                row.BorderBrush = _glowPulseStep % 2 == 0 ? accentBrush : GlowAmberBrush;
            else if (row.GlobalIndex == _resumeGlobalIndex && row.ProgressRatio > 0 && !row.IsWatched)
                row.BorderBrush = ActiveBorderBrush;
            else
                row.BorderBrush = DefaultBorderBrush;
        }
    }

    private async System.Threading.Tasks.Task ScrollToEpisodeRowAsync(int targetGlobalIndex, CancellationToken ct)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(180, ct);
            if (ct.IsCancellationRequested || !IsLoaded) return;

            UpdateLayout();
            if (EpisodesListView.ItemsSource is not IList<EpisodeRowViewModel> rows) return;
            int rowIdx = -1;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].GlobalIndex == targetGlobalIndex)
                {
                    rowIdx = i;
                    break;
                }
            }
            if (rowIdx < 0) return;

            UIElement? container = EpisodesListView.ContainerFromIndex(rowIdx) as UIElement;
            if (container is null)
            {
                if (RootScroll.Content is UIElement rootContent)
                {
                    var listTop = EpisodesListView.TransformToVisual(rootContent).TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y;
                    double targetY = Math.Max(0, listTop + (rowIdx * 96.0) - 180.0);
                    RootScroll.ChangeView(null, targetY, null, disableAnimation: false);
                    await System.Threading.Tasks.Task.Delay(140, ct);
                    UpdateLayout();
                }
                container = EpisodesListView.ContainerFromIndex(rowIdx) as UIElement;
            }

            container?.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = true,
                VerticalAlignmentRatio = 0.4
            });
        }
        catch { }
    }

    private string CleanEpisodeTitle(string? raw, int epNum, bool isMovie)
    {
        var text = (raw ?? string.Empty).Trim();
        text = Regex.Replace(text, @"\.(mkv|mp4|avi|webm|mov)$", "", RegexOptions.IgnoreCase).Trim();
        if (string.IsNullOrWhiteSpace(text))
            return isMovie ? _currentItem.Title : $"Episode {epNum}";
        if (isMovie) return text;

        var epPrefix = Regex.Match(text, @"^(?:EP|Episode|E)\s*[-:.]?\s*0*(\d+)\s*(?:[-:.\u00B7|]\s*(.*))?$", RegexOptions.IgnoreCase);
        if (epPrefix.Success)
        {
            var rest = epPrefix.Groups[2].Value.Trim(' ', '-', '.', ':');
            return string.IsNullOrWhiteSpace(rest) ? $"Episode {epNum}" : $"EP {epNum} \u00B7 {rest}";
        }
        return $"EP {epNum} \u00B7 {text}";
    }

    private string FormatDurationTag(Episode ep)
    {
        if (ep.DurationMs > 0)
        {
            var ts = TimeSpan.FromMilliseconds(ep.DurationMs);
            return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : $"{Math.Max(1, (int)Math.Round(ts.TotalMinutes))}m";
        }
        if (string.IsNullOrWhiteSpace(_currentItem.Duration)) return string.Empty;
        var m = Regex.Match(_currentItem.Duration, @"\d+");
        if (!m.Success) return string.Empty;
        return _currentItem.Duration.Contains("hr", StringComparison.OrdinalIgnoreCase) ? $"{m.Value}h" : $"{m.Value}m";
    }

    private void UpdateDownloadButtons(int filteredCount)
    {
        if (_normalizedEpisodes.Count == 0 || filteredCount == 0 || _episodeRows.Count == 0)
        {
            DownloadSeasonBtn.Visibility = Visibility.Collapsed;
            return;
        }
        DownloadSeasonBtn.Visibility = Visibility.Visible;
        int done = _episodeRows.Count(r => AppServices.Current.Downloads.GetItem(_currentItem.Id, r.GlobalIndex)?.IsCompleted == true);
        DownloadSeasonBtn.Content = done == _episodeRows.Count ? "\u2713 Offline"
            : (filteredCount == 1 ? "\u2B07 Download" : $"\u2B07 Download ({filteredCount})");
    }

    private void BindFranchise(MediaItem item)
    {
        var related = FranchiseService.GetFranchiseItems(item, AppServices.Current.Catalog.Items);
        if (related.Count < 2)
        {
            FranchiseSection.Visibility = Visibility.Collapsed;
            return;
        }
        FranchiseSection.Visibility = Visibility.Visible;
        int curIndex = 0;
        var cards = new List<FranchiseCardModel>();
        for (int idx = 0; idx < related.Count; idx++)
        {
            var r = related[idx];
            bool cur = r.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase);
            if (cur) curIndex = idx;

            var prog = AppServices.Current.WatchHistory.GetProgress(r.Id);
            bool done = prog is not null && (prog.IsCompleted || (IsMovie(r) && prog.DurationMs >= 30_000 && prog.PositionMs >= prog.DurationMs * 0.92));
            bool watching = prog is not null && !done && prog.PositionMs > 5_000 && prog.DurationMs > 0;
            double ratio = done ? 1.0 : (watching ? Math.Clamp((double)prog!.PositionMs / prog.DurationMs, 0.05, 1.0) : 0.0);

            var relationChips = BuildFranchiseRelationChips(cur, r.RelationType);
            var posterBadge = FranchiseService.GetPosterBadge(r);
            var subtitle = FranchiseService.GetSeasonCardSubtitle(r, includeDuration: false);
            var metaLine = string.IsNullOrWhiteSpace(subtitle) ? r.ReleaseYear : subtitle;
            if (cur) metaLine = string.IsNullOrWhiteSpace(metaLine) ? "Viewing" : $"{metaLine} · Viewing";

            cards.Add(new FranchiseCardModel(
                Item: r,
                Title: r.Title,
                PosterUrl: Uri.TryCreate(r.PosterUrl, UriKind.Absolute, out _) ? r.PosterUrl : null,
                Badge: posterBadge,
                BadgeVisibility: string.IsNullOrWhiteSpace(posterBadge) ? Visibility.Collapsed : Visibility.Visible,
                BadgeBg: cur ? FranchiseGoldBrush : FranchiseDarkBadgeBg,
                BadgeFg: cur ? BlackTextBrush : ActiveTitleBrush,
                BadgeBorder: cur ? TransparentBrush : FranchiseDarkBadgeBorder,
                RelationChips: relationChips,
                RelationVisibility: relationChips.Count == 0 ? Visibility.Collapsed : Visibility.Visible,
                YearLabel: metaLine,
                IsCurrent: cur,
                CurrentVisibility: cur ? Visibility.Visible : Visibility.Collapsed,
                CompletedVisibility: done ? Visibility.Visible : Visibility.Collapsed,
                CardBg: cur ? FranchiseCurrentCardBg : FranchiseOtherCardBg,
                BorderBrush: cur ? FranchiseGoldBrush : FranchiseOtherBorder,
                CardBorderThickness: new Thickness(cur ? 1.5 : 1.0),
                ProgressRatio: ratio,
                ProgressVisibility: ratio > 0 ? Visibility.Visible : Visibility.Collapsed,
                ProgressBrush: done ? ProgressGreenColor : ProgressCrimsonColor));
        }
        FranchiseControl.ItemsSource = cards;

        int scrollIdx = curIndex;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _franchiseInput.UpdateArrowVisibility();
            if (scrollIdx > 0)
                FranchiseScroll.ChangeView(Math.Max(0, scrollIdx * 300.0 - 120.0), null, null, disableAnimation: true);
        });
    }

    private static List<FranchiseRelationChipModel> BuildFranchiseRelationChips(bool isCurrent, string? relationType)
    {
        var chips = new List<FranchiseRelationChipModel>();
        if (isCurrent)
        {
            var (fg, bg, border) = ResolveFranchiseRelationColors(true, "CURRENT");
            chips.Add(new FranchiseRelationChipModel("CURRENT", bg, border, fg));
            return chips;
        }
        if (string.IsNullOrWhiteSpace(relationType)) return chips;
        var tokens = relationType.Split(new[] { '·', ',', '/', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var raw in tokens)
        {
            var upper = raw.ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(upper)) continue;
            var (fg, bg, border) = ResolveFranchiseRelationColors(false, upper);
            chips.Add(new FranchiseRelationChipModel(upper, bg, border, fg));
        }
        return chips;
    }

    private static (Brush fg, Brush bg, Brush border) ResolveFranchiseRelationColors(bool isCurrent, string relUpper)
    {
        if (isCurrent)
            return (FranchiseGoldBrush, DetailsPalette.BrushFromArgb(41, 255, 215, 0), FranchiseGoldBrush);

        var (r, g, b) = relUpper switch
        {
            var s when s.Contains("SEQUEL") => ((byte)0, (byte)230, (byte)118),
            var s when s.Contains("PREQUEL") => ((byte)168, (byte)85, (byte)247),
            var s when s.Contains("ENCORE") => ((byte)0, (byte)229, (byte)255),
            var s when s.Contains("EXTENDED") || s.Contains("DIRECTOR") || s.Contains("ALTERNATE") => ((byte)255, (byte)64, (byte)129),
            var s when s.Contains("REMASTER") => ((byte)255, (byte)215, (byte)0),
            var s when s.Contains("EXTRA") => ((byte)255, (byte)179, (byte)0),
            var s when s.Contains("MAIN") => ((byte)59, (byte)130, (byte)246),
            var s when s.Contains("SIDE") || s.Contains("SPIN") => ((byte)56, (byte)189, (byte)248),
            var s when s.Contains("MOVIE") => ((byte)255, (byte)112, (byte)67),
            var s when s.Contains("SPECIAL") || s.Contains("OVA") || s.Contains("ONA") => ((byte)245, (byte)158, (byte)11),
            _ => ((byte)148, (byte)163, (byte)184)
        };
        return (
            DetailsPalette.BrushFromArgb(255, r, g, b),
            DetailsPalette.BrushFromArgb(36, r, g, b),
            DetailsPalette.BrushFromArgb(166, r, g, b)
        );
    }

    private void BindRecommendations(IReadOnlyList<MediaItem> recs, bool isMovie, bool isAnime)
    {
        RecommendationsHeaderText.Text = isMovie ? "\U0001F3AC SIMILAR MOVIES & RECOMMENDATIONS"
            : (isAnime ? "\U0001F38C SIMILAR ANIME & RECOMMENDATIONS" : "\U0001F4FA SIMILAR SHOWS & RECOMMENDATIONS");

        var catalog = AppServices.Current.Catalog.Items;
        var sourceRecs = recs;
        if (sourceRecs.Count == 0)
        {
            var curGenres = _currentItem.Genres.ToHashSet(StringComparer.OrdinalIgnoreCase);
            sourceRecs = catalog
                .Where(c => !c.Id.Equals(_currentItem.Id, StringComparison.OrdinalIgnoreCase)
                    && c.Category.Equals(_currentItem.Category, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Genres.Count(g => curGenres.Contains(g)))
                .ThenByDescending(c => double.TryParse(c.Rating, out var r) ? r : 0.0)
                .Take(12)
                .ToList();
        }

        var list = sourceRecs.Select(r =>
        {
            var tmdbClean = r.Id.StartsWith("tmdb_rec_", StringComparison.OrdinalIgnoreCase) ? r.Id[9..] : string.Empty;
            var aniClean = r.Id.StartsWith("anilist_rec_", StringComparison.OrdinalIgnoreCase) ? r.Id[12..]
                : (r.Id.StartsWith("mal_rec_", StringComparison.OrdinalIgnoreCase) ? r.Id[8..] : string.Empty);
            var titleNoColon = r.Title.Replace(":", string.Empty);

            var match = catalog.FirstOrDefault(c =>
                c.Id.Equals(r.Id, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(c.TmdbId) && (c.TmdbId == r.TmdbId || c.TmdbId == tmdbClean)) ||
                (!string.IsNullOrWhiteSpace(c.AnilistId) && (c.AnilistId == r.AnilistId || c.AnilistId == aniClean)) ||
                (!string.IsNullOrWhiteSpace(c.Title) && (c.Title.Equals(r.Title, StringComparison.OrdinalIgnoreCase) || c.Title.Replace(":", string.Empty).Equals(titleNoColon, StringComparison.OrdinalIgnoreCase))));
            var eff = match ?? r;
            bool inCat = match is not null;
            var posterBadge = inCat ? FranchiseService.GetPosterBadge(eff) : string.Empty;
            var badgeText = !string.IsNullOrWhiteSpace(posterBadge) ? posterBadge : (inCat ? "IN LIBRARY" : string.Empty);
            var typeLabel = isMovie ? "Movie" : (isAnime ? "Anime" : "Series");
            var subText = inCat
                ? $"{eff.ReleaseYear} · {typeLabel}".Trim(' ', '·')
                : eff.ReleaseYear;

            return new RecommendationCardModel(
                r, match, eff.Title, Uri.TryCreate(eff.PosterUrl, UriKind.Absolute, out _) ? eff.PosterUrl : null,
                !string.IsNullOrWhiteSpace(eff.Rating) ? $"\u2605 {eff.Rating}" : "",
                !string.IsNullOrWhiteSpace(eff.Rating) ? Visibility.Visible : Visibility.Collapsed,
                subText,
                badgeText,
                string.IsNullOrWhiteSpace(badgeText) ? Visibility.Collapsed : Visibility.Visible,
                !string.IsNullOrWhiteSpace(posterBadge) ? DetailsPalette.BrushFromArgb(217, 0, 0, 0) : DetailsPalette.BrushFromArgb(220, 16, 185, 129),
                new SolidColorBrush(Colors.White));
        }).ToList();

        RecommendationsRepeater.ItemsSource = list;
        TabMoreLikeBtn.Content = list.Count > 0 ? $"MORE LIKE THIS ({list.Count})" : "MORE LIKE THIS";
        RecommendationsEmptyText.Text = list.Count == 0 ? "No recommendations available yet." : string.Empty;
        RecommendationsEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateBookmarkAndWatchedLabels()
    {
        bool saved = AppServices.Current.MyList.Contains(_currentItem.Id);
        BookmarkButton.Content = saved ? $"\u2713 {AppServices.Current.MyList.GetCollection(_currentItem.Id)}" : "+ My List";
    }

    private void SelectTab(int idx, bool? isMovieOverride = null)
    {
        _selectedTabIndex = idx;
        bool isMovie = isMovieOverride ?? IsMovie(_currentItem);
        TabEpisodesBtn.Content = isMovie ? $"STREAMS ({_normalizedEpisodes.Count})" : $"EPISODES ({_normalizedEpisodes.Count})";

        var accent = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);
        TabEpisodesBtn.BorderBrush = idx == 0 ? accent : transparent;
        TabMoreInfoBtn.BorderBrush = idx == 1 ? accent : transparent;
        TabMoreLikeBtn.BorderBrush = idx == 2 ? accent : transparent;

        Tab0Content.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tab1Content.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        Tab2Content.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsMovie(MediaItem item) =>
        item.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) || item.Category.Equals("MOVIES", StringComparison.OrdinalIgnoreCase) || item.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase);

    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int idx)) SelectTab(idx);
    }

    private async void OnHeroTrailerClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_heroTrailerId) && XamlRoot is not null)
        {
            MainWindow.ActiveInstance?.PauseMiniPlayer();
            await TrailerPlayerDialog.ShowAsync(XamlRoot, _heroTrailerId, _currentItem.Title);
        }
    }

    private async void OnHeroBackdropSurfaceClicked(ClickableSurface _)
    {
        if (!string.IsNullOrWhiteSpace(_heroTrailerId) && XamlRoot is not null)
        {
            MainWindow.ActiveInstance?.PauseMiniPlayer();
            await TrailerPlayerDialog.ShowAsync(XamlRoot, _heroTrailerId, _currentItem.Title);
        }
    }

    private void OnBookmarkClicked(object sender, RoutedEventArgs e)
    {
        AppServices.Current.MyList.Toggle(_currentItem.Id);
        UpdateBookmarkAndWatchedLabels();
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
    }

    private void OnHeroFolderFlyoutOpening(object sender, object e)
    {
        HeroFolderFlyoutPanel.Children.Clear();
        AddFlyoutHeader(HeroFolderFlyoutPanel, "SAVE TO FOLDER");
        AddFlyoutDivider(HeroFolderFlyoutPanel);

        bool saved = AppServices.Current.MyList.Contains(_currentItem.Id);
        var currentCol = saved ? AppServices.Current.MyList.GetCollection(_currentItem.Id) : string.Empty;
        foreach (var col in AppServices.Current.MyList.GetAllCollections())
        {
            var captured = col;
            bool active = saved && col.Equals(currentCol, StringComparison.OrdinalIgnoreCase);
            AddFlyoutOptionButton(HeroFolderFlyoutPanel, $"📁  {col}", null, active, accent: false, () =>
            {
                AppServices.Current.MyList.SetCollection(_currentItem.Id, captured);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                HeroFolderFlyout.Hide();
                UpdateBookmarkAndWatchedLabels();
            });
        }

        AddFlyoutDivider(HeroFolderFlyoutPanel);
        AddFlyoutOptionButton(HeroFolderFlyoutPanel, "+ Save to New Folder...", null, false, accent: true, async () =>
        {
            HeroFolderFlyout.Hide();
            var name = await MediaContextMenuHelper.PromptNewFolderNameAsync(XamlRoot);
            if (string.IsNullOrWhiteSpace(name)) return;
            AppServices.Current.MyList.SetCollection(_currentItem.Id, name);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            UpdateBookmarkAndWatchedLabels();
        });
    }

    private void OnEpisodeFilterChanged(object sender, TextChangedEventArgs e)
    {
        _episodeFilterQuery = EpisodeFilterBox.Text ?? string.Empty;
        ClearEpisodeFilterBtn.Visibility = string.IsNullOrWhiteSpace(_episodeFilterQuery) ? Visibility.Collapsed : Visibility.Visible;
        BindEpisodesAndProgress();
    }

    private void OnEpisodeFilterKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Escape && !string.IsNullOrEmpty(EpisodeFilterBox.Text))
        {
            EpisodeFilterBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void OnClearEpisodeFilterClicked(object sender, RoutedEventArgs e)
    {
        EpisodeFilterBox.Text = string.Empty;
        EpisodeFilterBox.Focus(FocusState.Programmatic);
    }

    private static void AddFlyoutHeader(StackPanel panel, string text)
    {
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = Microsoft.UI.Text.FontWeights.ExtraBold,
            CharacterSpacing = 110,
            Foreground = DetailsPalette.BrushFromArgb(140, 255, 255, 255),
            Margin = new Thickness(10, 6, 10, 4)
        });
    }

    private static void AddFlyoutDivider(StackPanel panel)
    {
        panel.Children.Add(new Border
        {
            Height = 1,
            Background = DetailsPalette.BrushFromArgb(24, 255, 255, 255),
            Margin = new Thickness(6, 3, 6, 3)
        });
    }

    private static void AddFlyoutOptionButton(
        StackPanel panel,
        string title,
        string? subtitle,
        bool isSelected,
        bool accent,
        Action onClick)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        labelStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = isSelected || accent ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = accent
                ? DetailsPalette.BrushFromArgb(255, 214, 195, 245)
                : ActiveTitleBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            labelStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = DetailsPalette.BrushFromArgb(150, 255, 255, 255),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(labelStack, 0);
        grid.Children.Add(labelStack);

        if (isSelected)
        {
            var chk = new TextBlock
            {
                Text = "✓",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = DetailsPalette.BrushFromArgb(255, 229, 9, 20),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            Grid.SetColumn(chk, 1);
            grid.Children.Add(chk);
        }

        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(10),
            Background = isSelected ? DetailsPalette.BrushFromArgb(38, 229, 9, 20) : new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = grid
        };
        btn.Click += (_, _) => onClick();
        panel.Children.Add(btn);
    }

    private void OnBookmarkRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && XamlRoot is not null)
        {
            e.Handled = true;
            MediaContextMenuHelper.CreateHeroFolderFlyout(_currentItem, XamlRoot, UpdateBookmarkAndWatchedLabels)
                .ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(fe) });
        }
    }

    private void OnFranchiseRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is MediaItem item && XamlRoot is not null)
        {
            e.Handled = true;
            MediaContextMenuHelper.CreateMediaQuickActionsFlyout(item, XamlRoot)
                .ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(fe) });
        }
    }

    private void OnEpisodeRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not EpisodeRowViewModel row) return;
        bool isMovie = IsMovie(_currentItem);
        var flyout = new MenuFlyout();

        var playItem = new MenuFlyoutItem { Text = isMovie ? "\u25B6 Play Stream" : $"\u25B6 Play EP {row.EpisodeNumber}" };
        playItem.Click += (_, _) => MainWindow.ActiveInstance?.OpenPlayer(_currentItem, row.GlobalIndex);
        flyout.Items.Add(playItem);

        var watchItem = new MenuFlyoutItem { Text = row.IsWatched ? "Mark as Unwatched" : "\u2713 Mark as Watched" };
        watchItem.Click += (_, _) =>
        {
            AppServices.Current.WatchHistory.MarkEpisodeWatched(_currentItem.Id, row.GlobalIndex, !row.IsWatched, _currentItem);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        };
        flyout.Items.Add(watchItem);

        var dl = AppServices.Current.Downloads.GetItem(_currentItem.Id, row.GlobalIndex);
        if (dl is { Status: DownloadItemStatus.Downloading or DownloadItemStatus.Queued })
        {
            var pauseItem = new MenuFlyoutItem { Text = "\u23F8 Pause Download" };
            pauseItem.Click += (_, _) => AppServices.Current.Downloads.PauseDownload(_currentItem.Id, row.GlobalIndex);
            flyout.Items.Add(pauseItem);

            var cancelItem = new MenuFlyoutItem { Text = "\u2715 Cancel Download" };
            cancelItem.Click += (_, _) => AppServices.Current.Downloads.DeleteDownloadPermanently(_currentItem.Id, row.GlobalIndex);
            flyout.Items.Add(cancelItem);
        }
        else
        {
            var dlText = dl switch
            {
                { IsCompleted: true } => "\u2713 Open Offline Downloads",
                { Status: DownloadItemStatus.Paused or DownloadItemStatus.PausedWaitingNetwork } => "\u25B6 Resume Download",
                _ => "\u2B07 Download Offline"
            };
            var dlItem = new MenuFlyoutItem { Text = dlText };
            dlItem.Click += (_, _) => ToggleDownloadEpisode(row.GlobalIndex);
            flyout.Items.Add(dlItem);
        }

        flyout.ShowAt(fe, e.GetPosition(fe));
        e.Handled = true;
    }

    private void OnToggleEpisodeWatchedClicked(object sender, RoutedEventArgs e)
    {
        _suppressEpisodeClickUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(450);
        if (sender is Button btn && btn.Tag is int idx)
        {
            bool cur = AppServices.Current.WatchHistory.IsEpisodeWatched(_currentItem.Id, idx);
            AppServices.Current.WatchHistory.MarkEpisodeWatched(_currentItem.Id, idx, !cur, _currentItem);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
    }

    private void OnToggleSeasonWatchedClicked(object sender, RoutedEventArgs e)
    {
        if (EpisodesListView.ItemsSource is IEnumerable<EpisodeRowViewModel> rows)
        {
            var indices = rows.Select(r => r.GlobalIndex).ToList();
            if (indices.Count == 0) return;
            bool allWatched = rows.All(r => r.IsWatched);
            AppServices.Current.WatchHistory.MarkSeasonWatched(_currentItem.Id, indices, !allWatched, _currentItem);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        }
    }

    private async void OnDownloadAllClicked(object sender, RoutedEventArgs e)
    {
        if (_episodeRows.Count == 0) return;
        bool allDone = _episodeRows.All(r => AppServices.Current.Downloads.GetItem(_currentItem.Id, r.GlobalIndex)?.IsCompleted == true);
        if (allDone)
        {
            MainWindow.ActiveInstance?.NavigateToShellSection("downloads");
            return;
        }

        if (_episodeRows.Count == 1)
        {
            ToggleDownloadEpisode(_episodeRows[0].GlobalIndex);
            return;
        }

        if (XamlRoot is null) return;
        var candidates = _episodeRows
            .Where(r => r.GlobalIndex >= 0 && r.GlobalIndex < _normalizedEpisodes.Count)
            .Select(r => (r.GlobalIndex, _normalizedEpisodes[r.GlobalIndex]))
            .ToList();

        var selected = await BatchDownloadDialog.ShowAsync(XamlRoot, _currentItem, candidates);
        foreach (var idx in selected)
            AppServices.Current.Downloads.EnqueueEpisode(_currentItem, idx, _normalizedEpisodes[idx]);
    }

    private void OnDownloadEpisodeClicked(object sender, RoutedEventArgs e)
    {
        _suppressEpisodeClickUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(450);
        if (sender is Button btn && btn.Tag is int idx) ToggleDownloadEpisode(idx);
    }

    private void ToggleDownloadEpisode(int idx)
    {
        if (idx < 0 || idx >= _normalizedEpisodes.Count) return;
        var existing = AppServices.Current.Downloads.GetItem(_currentItem.Id, idx);
        if (existing is not null)
        {
            if (existing.IsCompleted) { MainWindow.ActiveInstance?.NavigateToShellSection("downloads"); return; }
            if (existing.Status is DownloadItemStatus.Downloading or DownloadItemStatus.Queued) { AppServices.Current.Downloads.DeleteDownloadPermanently(_currentItem.Id, idx); return; }
            AppServices.Current.Downloads.ResumeDownload(_currentItem.Id, idx);
            return;
        }
        AppServices.Current.Downloads.EnqueueEpisode(_currentItem, idx, _normalizedEpisodes[idx]);
    }

    private void OnWatchPrimaryClicked(object sender, RoutedEventArgs e)
    {
        if (_normalizedEpisodes.Count > 0) MainWindow.ActiveInstance?.OpenPlayer(_currentItem, _resumeGlobalIndex);
    }

    private void OnEpisodeClicked(object sender, ItemClickEventArgs e)
    {
        if (DateTimeOffset.UtcNow < _suppressEpisodeClickUntilUtc) return;
        if (e.ClickedItem is EpisodeRowViewModel row) MainWindow.ActiveInstance?.OpenPlayer(_currentItem, row.GlobalIndex);
    }

    private void OnRecommendationClicked(ClickableSurface surface)
    {
        if (surface.Tag is RecommendationCardModel rec)
        {
            if (rec.CatalogMatch is not null) MainWindow.ActiveInstance?.OpenDetails(rec.CatalogMatch);
            else MainWindow.ActiveInstance?.NavigateToShellSection("search", rec.Title);
        }
    }

    private void OnRecommendationRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is RecommendationCardModel rec && rec.CatalogMatch is not null && XamlRoot is not null)
        {
            e.Handled = true;
            MediaContextMenuHelper.CreateMediaQuickActionsFlyout(rec.CatalogMatch, XamlRoot)
                .ShowAt(fe, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(fe) });
        }
    }

    private void OnCastLeftClicked(object sender, RoutedEventArgs e) => CastScroll.ChangeView(Math.Max(0, CastScroll.HorizontalOffset - 500), null, null);
    private void OnCastRightClicked(object sender, RoutedEventArgs e) => CastScroll.ChangeView(CastScroll.HorizontalOffset + 500, null, null);
    private void OnTrailersLeftClicked(object sender, RoutedEventArgs e) => TrailersScroll.ChangeView(Math.Max(0, TrailersScroll.HorizontalOffset - 520), null, null);
    private void OnTrailersRightClicked(object sender, RoutedEventArgs e) => TrailersScroll.ChangeView(TrailersScroll.HorizontalOffset + 520, null, null);
    private void OnFranchiseLeftClicked(object sender, RoutedEventArgs e) => FranchiseScroll.ChangeView(Math.Max(0, FranchiseScroll.HorizontalOffset - 520), null, null);
    private void OnFranchiseRightClicked(object sender, RoutedEventArgs e) => FranchiseScroll.ChangeView(FranchiseScroll.HorizontalOffset + 520, null, null);

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }
}
