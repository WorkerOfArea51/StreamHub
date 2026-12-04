using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Input;
using StreamHub.Windows.UI.Dialogs;
using StreamHub.Windows.UI.Menus;

namespace StreamHub.Windows.UI.Controls;

public sealed record ContinueCardViewModel(
    MediaItem Item,
    PlaybackProgress Progress,
    string Title,
    string ImageUrl,
    string EpisodeBadge,
    string EpisodeTitle,
    Visibility EpisodeTitleVisibility,
    string RemainingLabel,
    double Fraction);

public sealed partial class ContinueWatchingRail : UserControl
{
    private readonly HorizontalShelfInputHelper _inputHelper;
    private readonly Func<bool> _consumeHold;
    private ContinueCardViewModel? _lastPressedCard;

    public event Action<MediaItem, PlaybackProgress>? ResumeRequested;
    public event Action<MediaItem>? RemoveRequested;
    public event Action? ClearAllRequested;
    public event Action? ViewHistoryRequested;

    public ContinueWatchingRail()
    {
        InitializeComponent();
        _consumeHold = static () => false;
        _inputHelper = HorizontalShelfInputHelper.Attach(RailScroll, RailContentHost, payload =>
        {
            if (!_consumeHold() && payload is ContinueCardViewModel vm)
                ResumeRequested?.Invoke(vm.Item, vm.Progress);
        });
        _inputHelper.BindArrows(PrevArrowBtn, NextArrowBtn);

        // Unified 460ms Hold-to-Open Android MediaQuickActionsDialog (cancels if horizontally dragged)
        _consumeHold = MediaContextMenuHelper.AttachHoldDetector(
            RailContentHost,
            () => _inputHelper.IsDragging || _lastPressedCard is null || XamlRoot is null,
            async _ =>
            {
                if (_lastPressedCard is { } vm && XamlRoot is not null)
                    await MediaQuickActionsDialog.ShowAsync(vm.Item, XamlRoot, null, m => RemoveRequested?.Invoke(m));
            });
    }

    private string _lastCardsSig = string.Empty;

    public void SetEntries(IReadOnlyList<ContinueWatchingEntry> entries)
    {
        Visibility = entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (entries.Count == 0)
        {
            _lastCardsSig = string.Empty;
            CardsControl.ItemsSource = null;
            return;
        }

        ContinueCountText.Text = entries.Count.ToString();
        var sig = string.Join("|", entries.Select(e => $"{e.Item.Id}:{e.Progress.EpisodeNumber}:{e.Progress.PositionMs}:{e.RemainingLabel}"));
        if (string.Equals(sig, _lastCardsSig, StringComparison.Ordinal))
            return;
        _lastCardsSig = sig;

        CardsControl.ItemsSource = entries.Select(e =>
        {
            var img = !string.IsNullOrWhiteSpace(e.Item.PosterUrl) ? e.Item.PosterUrl : e.Item.BannerUrl;
            var epTitle = e.Item.Episodes.Count > 1 && !string.IsNullOrWhiteSpace(e.EpisodeTitle)
                ? e.EpisodeTitle
                : string.Empty;
            return new ContinueCardViewModel(
                e.Item,
                e.Progress,
                e.Item.Title,
                img,
                e.Subtitle,
                epTitle,
                string.IsNullOrEmpty(epTitle) ? Visibility.Collapsed : Visibility.Visible,
                e.RemainingLabel,
                e.Fraction);
        }).ToList();

        DispatcherQueue.TryEnqueue(_inputHelper.UpdateArrowVisibility);
    }

    private void OnCardPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is ClickableSurface surface && surface.Tag is ContinueCardViewModel vm)
            _lastPressedCard = vm;
    }

    private void OnCardSurfaceClicked(ClickableSurface surface)
    {
        if (_consumeHold() || _inputHelper.ShouldSuppressSurfaceClick()) return;
        if (surface.Tag is ContinueCardViewModel vm)
        {
            _inputHelper.MarkActivated();
            ResumeRequested?.Invoke(vm.Item, vm.Progress);
        }
    }

    private async void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject, sender as DependencyObject)) return;
        if (sender is FrameworkElement fe && fe.Tag is ContinueCardViewModel vm && XamlRoot is not null)
        {
            e.Handled = true;
            await MediaQuickActionsDialog.ShowAsync(vm.Item, XamlRoot, null, m => RemoveRequested?.Invoke(m));
        }
    }

    private static bool IsInsideButton(DependencyObject? node, DependencyObject? stopAt)
    {
        while (node is not null && node != stopAt)
        {
            if (node is Button) return true;
            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void OnRemoveClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is ContinueCardViewModel vm)
            RemoveRequested?.Invoke(vm.Item);
    }

    private void OnClearAllClicked(object sender, RoutedEventArgs e) => ClearAllRequested?.Invoke();

    private void OnViewHistoryClicked(object sender, RoutedEventArgs e) => ViewHistoryRequested?.Invoke();

    private void OnScrollLeftClicked(object sender, RoutedEventArgs e) =>
        RailScroll.ChangeView(Math.Max(0, RailScroll.HorizontalOffset - 640), null, null);

    private void OnScrollRightClicked(object sender, RoutedEventArgs e) =>
        RailScroll.ChangeView(RailScroll.HorizontalOffset + 640, null, null);
}
