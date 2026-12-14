using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Input;
using StreamHub.Windows.UI.Dialogs;
using StreamHub.Windows.UI.Menus;

namespace StreamHub.Windows.UI.Controls;

public sealed record ShelfPosterModel(
    MediaItem Item,
    string Title,
    string? ArtUrl,
    double CardWidth,
    double ArtHeight,
    string Badge,
    Brush BadgeBgBrush,
    Visibility BadgeVisibility,
    string RatingLabel,
    Visibility RatingVisibility,
    Visibility ProgressVisibility,
    double ProgressFillWidth,
    Brush ProgressBrush,
    string Subtitle,
    Brush SubtitleBrush);

public sealed partial class MediaShelfRow : UserControl
{
    private readonly HorizontalShelfInputHelper _inputHelper;
    private readonly Func<bool> _consumeHold;
    private ShelfPosterModel? _lastPressedCard;

    private static readonly Brush DefaultBorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 42, 42, 56));
    private static readonly Brush HoverBorderBrush = new SolidColorBrush(ColorHelper.FromArgb(190, 255, 255, 255));
    private static readonly Brush VioletBadgeBrush = new SolidColorBrush(ColorHelper.FromArgb(220, 124, 77, 255));
    private static readonly Brush OrangeBadgeBrush = new SolidColorBrush(ColorHelper.FromArgb(220, 255, 87, 34));
    private static readonly Brush AmberBadgeBrush = new SolidColorBrush(ColorHelper.FromArgb(220, 245, 158, 11));
    private static readonly Brush SkyBadgeBrush = new SolidColorBrush(ColorHelper.FromArgb(220, 2, 132, 199));
    private static readonly Brush CompletedBarBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80));
    private static readonly Brush WatchingSubtitleBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 152, 0));
    private static readonly Brush CompletedSubtitleBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80));
    private static readonly Brush DefaultSubtitleBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 160, 160, 171));

    public event Action<MediaItem>? ItemSelected;

    public MediaShelfRow()
    {
        InitializeComponent();
        _consumeHold = static () => false;
        _inputHelper = HorizontalShelfInputHelper.Attach(ShelfScroll, ShelfContentHost, payload =>
        {
            if (!_consumeHold() && payload is ShelfPosterModel model)
                ItemSelected?.Invoke(model.Item);
        });
        _inputHelper.BindArrows(PrevArrowBtn, NextArrowBtn);

        _consumeHold = MediaContextMenuHelper.AttachHoldDetector(
            ShelfContentHost,
            () => _inputHelper.IsDragging || _lastPressedCard is null || XamlRoot is null,
            async _ =>
            {
                if (_lastPressedCard is { } vm && XamlRoot is not null)
                    await MediaQuickActionsDialog.ShowAsync(vm.Item, XamlRoot);
            });
    }

    private string _lastShelfSig = string.Empty;

    public void BindShelf(string title, IReadOnlyList<MediaItem> items)
    {
        ShelfTitleText.Text = title;
        ShelfCountText.Text = items.Count.ToString();
        ShelfCountPill.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var prefs = AppServices.Current.StorageAndPrefs;
        var theme = AppServices.Current.Theme;
        var history = AppServices.Current.WatchHistory;
        int rows = prefs.HomeShelfRows;
        var sig = $"{title}|{rows}|{prefs.PosterLayoutMode}|{prefs.PosterSizeDensity}|{theme.CurrentAccent.Primary}|{theme.IsAmoledBlack}|" +
            string.Join(",", items.Select(i =>
            {
                var p = history.GetProgress(i.Id);
                var pSig = p is null ? "" : $"{p.EpisodeNumber}:{p.PositionMs}:{p.DurationMs}:{(p.IsCompleted ? 1 : 0)}";
                return $"{i.Id}:{i.Title}:{i.PosterUrl}:{i.BannerUrl}:{i.Rating}:{i.RelationType}:{i.SeasonNumber}:{i.PartNumber}:{i.Category}:{i.Episodes.Count}:{FranchiseService.GetPosterBadge(i)}:{pSig}";
            }));
        if (string.Equals(sig, _lastShelfSig, StringComparison.Ordinal))
            return;
        _lastShelfSig = sig;

        var models = items.Select(ToPosterModel).ToList();
        if (rows >= 2 && models.Count > 3)
        {
            PostersControl.ItemsSource = models.Where((_, idx) => idx % 2 == 0).ToList();
            PostersControlRow2.ItemsSource = models.Where((_, idx) => idx % 2 == 1).ToList();
            PostersControlRow2.Visibility = Visibility.Visible;
        }
        else
        {
            PostersControl.ItemsSource = models;
            PostersControlRow2.ItemsSource = null;
            PostersControlRow2.Visibility = Visibility.Collapsed;
        }

        DispatcherQueue.TryEnqueue(_inputHelper.UpdateArrowVisibility);
    }

    public static ShelfPosterModel ToPosterModel(MediaItem i)
    {
        var prefs = AppServices.Current.StorageAndPrefs;
        bool landscape = prefs.PosterLayoutMode.Equals("Landscape", StringComparison.OrdinalIgnoreCase);
        var (w, h) = (landscape, prefs.PosterSizeDensity) switch
        {
            (true, "Compact") => (204.0, 116.0),
            (true, "Large") => (264.0, 149.0),
            (true, _) => (232.0, 131.0),
            (false, "Compact") => (142.0, 204.0),
            (false, "Large") => (190.0, 274.0),
            _ => (164.0, 236.0)
        };

        var posterUrl = Uri.TryCreate(i.PosterUrl, UriKind.Absolute, out _) ? i.PosterUrl : null;
        var bannerUrl = Uri.TryCreate(i.BannerUrl, UriKind.Absolute, out _) ? i.BannerUrl : null;
        var validUrl = landscape ? (bannerUrl ?? posterUrl) : posterUrl;
        var badgeText = FranchiseService.GetPosterBadge(i);
        var isMovie = FranchiseService.IsMovieItem(i);
        var effectiveSeason = FranchiseService.GetEffectiveSeasonNumber(i);
        var movieSeq = isMovie && effectiveSeason > 0 ? effectiveSeason : 0;
        var rel = i.RelationType.Trim();

        (string Text, Brush Bg, bool Show) topBadge =
            !isMovie && (effectiveSeason >= 1 || i.PartNumber > 0) ? (badgeText, VioletBadgeBrush, true)
            : isMovie && (movieSeq > 1 || badgeText.StartsWith("M2", StringComparison.OrdinalIgnoreCase) || badgeText.StartsWith("M3", StringComparison.OrdinalIgnoreCase) || badgeText.StartsWith("Pt ", StringComparison.OrdinalIgnoreCase)) ? (badgeText, OrangeBadgeBrush, true)
            : rel.Contains("OVA", StringComparison.OrdinalIgnoreCase) ? ("OVA", AmberBadgeBrush, true)
            : rel.Contains("SPECIAL", StringComparison.OrdinalIgnoreCase) ? ("SPECIAL", AmberBadgeBrush, true)
            : rel.Contains("SIDE", StringComparison.OrdinalIgnoreCase) ? ("SIDE", SkyBadgeBrush, true)
            : (badgeText, AmberBadgeBrush, false);

        var hasRating = !string.IsNullOrWhiteSpace(i.Rating);
        var ratingLabel = hasRating ? $"★ {i.Rating}" : string.Empty;

        var progress = AppServices.Current.WatchHistory.GetProgress(i.Id);
        bool isCompleted = progress is not null &&
                           (progress.IsCompleted || (isMovie && progress.DurationMs >= 30_000 && progress.PositionMs >= progress.DurationMs * 0.92));
        bool isWatching = progress is not null && progress.PositionMs > 5_000 && progress.DurationMs > 0 && !isCompleted;

        double fillWidth = 0;
        var progressVis = Visibility.Collapsed;
        var progressBrush = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
        if (isCompleted)
        {
            progressVis = Visibility.Visible;
            fillWidth = w;
            progressBrush = CompletedBarBrush;
        }
        else if (isWatching && progress is not null)
        {
            progressVis = Visibility.Visible;
            fillWidth = Math.Clamp((double)progress.PositionMs / progress.DurationMs, 0.04, 1.0) * w;
        }

        string subtitle;
        Brush subBrush;
        if (isWatching && progress is not null)
        {
            long remMin = Math.Max(1, (long)Math.Ceiling(Math.Max(0, progress.DurationMs - progress.PositionMs) / 60_000.0));
            subtitle = !isMovie && progress.EpisodeNumber > 0
                ? $"Ep {progress.EpisodeNumber} • {remMin}m left"
                : $"{remMin}m left";
            subBrush = WatchingSubtitleBrush;
        }
        else if (isCompleted)
        {
            subtitle = "✓ Watched";
            subBrush = CompletedSubtitleBrush;
        }
        else
        {
            if (!isMovie && (effectiveSeason >= 1 || i.PartNumber > 0))
            {
                subtitle = FranchiseService.GetSeasonCardSubtitle(i, includeDuration: false);
                if (string.IsNullOrWhiteSpace(subtitle))
                    subtitle = string.IsNullOrWhiteSpace(i.Category) ? "Series" : i.Category;
            }
            else if (isMovie)
            {
                var parts = new List<string>
                {
                    movieSeq > 1 ? $"Movie {movieSeq}" : "Movie"
                };
                if (!string.IsNullOrWhiteSpace(i.ReleaseYear))
                    parts.Add(i.ReleaseYear.Trim());
                subtitle = string.Join(" • ", parts);
            }
            else
            {
                subtitle = FranchiseService.GetSeasonCardSubtitle(i, includeDuration: false);
                if (string.IsNullOrWhiteSpace(subtitle))
                {
                    var parts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(i.Category)) parts.Add(i.Category.Trim());
                    if (!string.IsNullOrWhiteSpace(i.ReleaseYear)) parts.Add(i.ReleaseYear.Trim());
                    subtitle = parts.Count > 0 ? string.Join(" • ", parts) : "Media";
                }
            }
            subBrush = DefaultSubtitleBrush;
        }

        return new ShelfPosterModel(
            i,
            i.Title,
            validUrl,
            w,
            h,
            topBadge.Text,
            topBadge.Bg,
            topBadge.Show ? Visibility.Visible : Visibility.Collapsed,
            ratingLabel,
            hasRating ? Visibility.Visible : Visibility.Collapsed,
            progressVis,
            fillWidth,
            progressBrush,
            subtitle,
            subBrush);
    }

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ClickableSurface surface && surface.Tag is ShelfPosterModel model)
            _lastPressedCard = model;
    }

    private void OnCardSurfaceClicked(ClickableSurface surface)
    {
        if (_consumeHold() || _inputHelper.ShouldSuppressSurfaceClick()) return;
        if (surface.Tag is ShelfPosterModel model)
        {
            _inputHelper.MarkActivated();
            ItemSelected?.Invoke(model.Item);
        }
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_inputHelper.IsDragging || sender is not ClickableSurface surface) return;
        SetCardHoverVisuals(surface, hovered: true);
    }

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ClickableSurface surface)
            SetCardHoverVisuals(surface, hovered: false);
    }

    private void OnCardUnloaded(object sender, RoutedEventArgs e)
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

    private async void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ShelfPosterModel model && XamlRoot is not null)
        {
            e.Handled = true;
            await MediaQuickActionsDialog.ShowAsync(model.Item, XamlRoot);
        }
    }

    private void OnScrollLeftClicked(object sender, RoutedEventArgs e) =>
        ShelfScroll.ChangeView(Math.Max(0, ShelfScroll.HorizontalOffset - 680), null, null);

    private void OnScrollRightClicked(object sender, RoutedEventArgs e) =>
        ShelfScroll.ChangeView(ShelfScroll.HorizontalOffset + 680, null, null);
}
