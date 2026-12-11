using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.UI.Dialogs;
using StreamHub.Windows.UI.Menus;

namespace StreamHub.Windows.UI.Controls;

public sealed partial class HeroCarouselControl : UserControl
{
    private readonly DispatcherQueueTimer _autoTimer;
    private readonly DispatcherQueueTimer _pulseTimer;
    private readonly DispatcherQueueTimer _toastTimer;
    private readonly Func<bool> _consumeBookmarkHold;
    private List<MediaItem> _slides = new();
    private int _activeIndex;
    private bool _pulseBright = true;
    private bool _isHovered;
    private bool _isDragging;
    private bool _suppressTap;
    private bool _isNarrowWidth;
    private Storyboard? _snapStoryboard;

    private static readonly Brush InactiveBookmarkBg = new SolidColorBrush(ColorHelper.FromArgb(255, 21, 22, 32));
    private static readonly Brush InactiveBookmarkBorder = new SolidColorBrush(ColorHelper.FromArgb(42, 255, 255, 255));
    private static readonly Brush InactiveBookmarkFg = new SolidColorBrush(ColorHelper.FromArgb(255, 244, 244, 249));
    private static readonly Brush SavedBookmarkBg = new SolidColorBrush(ColorHelper.FromArgb(38, 229, 9, 20));
    private static readonly Brush PillDefaultBorder = new SolidColorBrush(ColorHelper.FromArgb(255, 42, 42, 58));
    private static readonly Brush PillHoverBorder = new SolidColorBrush(ColorHelper.FromArgb(140, 255, 255, 255));

    public event Action<MediaItem>? WatchRequested;
    public event Action<MediaItem>? DetailsRequested;
    public event Action<MediaItem>? BookmarkToggled;

    public HeroCarouselControl()
    {
        InitializeComponent();

        _autoTimer = DispatcherQueue.CreateTimer();
        _autoTimer.Interval = TimeSpan.FromMilliseconds(5500);
        _autoTimer.Tick += (_, _) =>
        {
            if (MainWindow.ActiveInstance is { } win && NativeOS.WindowBackdropHelper.IsWindowMinimized(win)) return;
            if (_slides.Count <= 1 || _isHovered || _isDragging) return;
            _activeIndex = (_activeIndex + 1) % _slides.Count;
            RenderActiveSlide();
        };

        _pulseTimer = DispatcherQueue.CreateTimer();
        _pulseTimer.Interval = TimeSpan.FromMilliseconds(900);
        _pulseTimer.Tick += (_, _) =>
        {
            if (MainWindow.ActiveInstance is { } win && NativeOS.WindowBackdropHelper.IsWindowMinimized(win)) return;
            _pulseBright = !_pulseBright;
            SpotlightPulseDot.Opacity = _pulseBright ? 1.0 : 0.35;
        };

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromMilliseconds(2000);
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => HeroToastPill.Visibility = Visibility.Collapsed;

        // Unified 460ms press-and-hold on My list button for Touchscreen & Mouse Hold (opens Android FolderSelectionDialog)
        _consumeBookmarkHold = MediaContextMenuHelper.AttachHoldDetector(
            BookmarkButton,
            () => _slides.Count == 0 || XamlRoot is null,
            async _ =>
            {
                if (_slides.Count == 0 || XamlRoot is null) return;
                await FolderSelectionDialog.ShowAsync(_slides[_activeIndex], XamlRoot, RefreshBookmarkState);
            });

        Loaded += (_, _) =>
        {
            AppServices.Current.MyList.MyListUpdated += OnMyListChanged;
            _pulseTimer.Start();
            if (_slides.Count > 1) _autoTimer.Start();
        };
        Unloaded += (_, _) =>
        {
            AppServices.Current.MyList.MyListUpdated -= OnMyListChanged;
            _pulseTimer.Stop();
            _autoTimer.Stop();
            _toastTimer.Stop();
        };
        SizeChanged += (_, e) =>
        {
            _isNarrowWidth = e.NewSize.Width > 0 && e.NewSize.Width < 940;
            UpdateUpcomingPillsVisibility();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Left) { StepSlide(-1); e.Handled = true; }
            else if (e.Key == global::Windows.System.VirtualKey.Right) { StepSlide(1); e.Handled = true; }
        };
    }

    private void OnMyListChanged() => DispatcherQueue.TryEnqueue(RefreshBookmarkState);

    public void SetFeaturedItems(IReadOnlyList<MediaItem> items)
    {
        _slides = items.Take(5).ToList();
        if (_activeIndex >= _slides.Count) _activeIndex = 0;

        Visibility = _slides.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_slides.Count == 0)
        {
            _autoTimer.Stop();
            return;
        }

        RenderActiveSlide();
        if (IsLoaded && _slides.Count > 1) _autoTimer.Start();
    }

    public void RefreshBookmarkState()
    {
        if (_slides.Count == 0) return;
        var current = _slides[_activeIndex];
        bool saved = AppServices.Current.MyList.Contains(current.Id);
        BookmarkButton.Content = saved ? "✓  In My list" : "+  My list";

        var primaryBrush = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
        BookmarkButton.Background = saved ? SavedBookmarkBg : InactiveBookmarkBg;
        BookmarkButton.BorderBrush = saved ? primaryBrush : InactiveBookmarkBorder;
        BookmarkButton.Foreground = saved ? primaryBrush : InactiveBookmarkFg;
    }

    private void UpdateUpcomingPillsVisibility()
    {
        Next1PillBtn.Visibility = _slides.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        Next2PillBtn.Visibility = (_slides.Count >= 3 && !_isNarrowWidth) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderActiveSlide()
    {
        if (_slides.Count == 0) return;
        var item = _slides[_activeIndex];

        TitleText.Text = item.Title;
        SynopsisText.Text = item.Description;
        SynopsisText.Visibility = string.IsNullOrWhiteSpace(item.Description) ? Visibility.Collapsed : Visibility.Visible;
        BadgeText.Text = FranchiseService.GetPosterBadge(item);

        var specParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.ReleaseYear)) specParts.Add(item.ReleaseYear);
        if (!string.IsNullOrWhiteSpace(item.Rating)) specParts.Add($"★ {item.Rating}");
        if (item.Genres.Count > 0) specParts.Add(string.Join(", ", item.Genres.Take(2)));
        if (!string.IsNullOrWhiteSpace(item.MediaInfo.Resolution)) specParts.Add(item.MediaInfo.Resolution);
        SpecsText.Text = string.Join("  •  ", specParts);

        var bgUrl = !string.IsNullOrWhiteSpace(item.BannerUrl) ? item.BannerUrl : item.PosterUrl;
        ImageDiskCacheService.BindImage(HeroBackdropImage, bgUrl);

        if (_slides.Count >= 2)
        {
            var next1 = _slides[(_activeIndex + 1) % _slides.Count];
            var n1Url = !string.IsNullOrWhiteSpace(next1.PosterUrl) ? next1.PosterUrl : next1.BannerUrl;
            ImageDiskCacheService.BindImage(Next1BackdropImage, n1Url);
            ToolTipService.SetToolTip(Next1PillBtn, $"Up Next: {next1.Title}");
        }

        if (_slides.Count >= 3)
        {
            var next2 = _slides[(_activeIndex + 2) % _slides.Count];
            var n2Url = !string.IsNullOrWhiteSpace(next2.PosterUrl) ? next2.PosterUrl : next2.BannerUrl;
            ImageDiskCacheService.BindImage(Next2BackdropImage, n2Url);
            ToolTipService.SetToolTip(Next2PillBtn, $"Up Next: {next2.Title}");
        }

        RefreshBookmarkState();
        UpdateUpcomingPillsVisibility();
    }

    private void ShowHeroToast(string message)
    {
        HeroToastText.Text = message;
        HeroToastPill.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnStageEntered(object sender, PointerRoutedEventArgs e) => _isHovered = true;
    private void OnStageExited(object sender, PointerRoutedEventArgs e) => _isHovered = false;

    private void OnHeroSuppressRightClick(object sender, RightTappedRoutedEventArgs e) => e.Handled = true;

    private void OnHeroManipulationStarted(object sender, ManipulationStartedRoutedEventArgs e)
    {
        if (_slides.Count <= 1) return;
        _snapStoryboard?.Stop();
        _isDragging = true;
        _suppressTap = false;
    }

    private void OnHeroManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (_slides.Count <= 1 || !_isDragging) return;
        double dx = e.Cumulative.Translation.X;
        if (Math.Abs(dx) > 8.0) _suppressTap = true;
        MainCardTranslate.X = Math.Clamp(dx * 0.45, -110.0, 110.0);
    }

    private void OnHeroManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e)
    {
        _isDragging = false;
        double dx = e.Cumulative.Translation.X;
        double vx = e.Velocities.Linear.X;

        if (_slides.Count > 1 && (Math.Abs(dx) >= 55.0 || (Math.Abs(dx) >= 24.0 && Math.Abs(vx) >= 0.45)))
        {
            MainCardTranslate.X = 0;
            StepSlide(dx < 0 ? 1 : -1);
            DispatcherQueue.TryEnqueue(() => _suppressTap = false);
            return;
        }

        // Elastic spring snap-back if below drag threshold
        _snapStoryboard?.Stop();
        var anim = new DoubleAnimation
        {
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(260)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, MainCardTranslate);
        Storyboard.SetTargetProperty(anim, nameof(TranslateTransform.X));
        _snapStoryboard = new Storyboard();
        _snapStoryboard.Children.Add(anim);
        _snapStoryboard.Begin();
        if (Math.Abs(dx) < 8.0) _suppressTap = false;
        else DispatcherQueue.TryEnqueue(() => _suppressTap = false);
    }

    private void OnHeroMainTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_suppressTap)
        {
            _suppressTap = false;
            return;
        }
        if (IsInsideInteractiveButton(e.OriginalSource as DependencyObject)) return;
        if (_slides.Count > 0) DetailsRequested?.Invoke(_slides[_activeIndex]);
    }

    private static bool IsInsideInteractiveButton(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is Button) return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void OnWatchNowClicked(object sender, RoutedEventArgs e)
    {
        if (_slides.Count > 0) WatchRequested?.Invoke(_slides[_activeIndex]);
    }

    private void OnBookmarkClicked(object sender, RoutedEventArgs e)
    {
        if (_consumeBookmarkHold() || _slides.Count == 0) return;
        var item = _slides[_activeIndex];
        BookmarkToggled?.Invoke(item);
        RefreshBookmarkState();
        bool saved = AppServices.Current.MyList.Contains(item.Id);
        ShowHeroToast(saved ? "✓ Saved • Hold or right-click for folder" : "Removed from My List");
    }

    private async void OnBookmarkRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_slides.Count == 0 || XamlRoot is null) return;
        await FolderSelectionDialog.ShowAsync(_slides[_activeIndex], XamlRoot, RefreshBookmarkState);
    }

    private void OnNext1PillClicked(object sender, RoutedEventArgs e) => StepSlide(1);
    private void OnNext2PillClicked(object sender, RoutedEventArgs e) => StepSlide(2);

    private void OnPill1Entered(object sender, PointerRoutedEventArgs e)
    {
        Next1PillBtn.BorderBrush = PillHoverBorder;
        Next1SquircleBtn.BorderBrush = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
    }

    private void OnPill1Exited(object sender, PointerRoutedEventArgs e)
    {
        Next1PillBtn.BorderBrush = PillDefaultBorder;
        Next1SquircleBtn.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(60, 255, 255, 255));
    }

    private void StepSlide(int delta)
    {
        if (_slides.Count <= 1) return;
        _activeIndex = ((_activeIndex + delta) % _slides.Count + _slides.Count) % _slides.Count;
        RenderActiveSlide();
        RestartAutoAdvanceTimer();
    }

    private void RestartAutoAdvanceTimer()
    {
        if (_slides.Count <= 1) return;
        _autoTimer.Stop();
        _autoTimer.Start();
    }
}
