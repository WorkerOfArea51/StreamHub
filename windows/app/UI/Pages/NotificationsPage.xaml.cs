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
using StreamHub.Windows.Data.User;
using StreamHub.Windows.UI.Controls;

namespace StreamHub.Windows.UI.Pages;

public sealed record NotificationViewModel(
    string Id,
    string MediaId,
    string PosterUrl,
    Visibility PosterVisibility,
    Visibility IconVisibility,
    string Title,
    string Message,
    string CategoryLabel,
    string IconGlyph,
    Brush BadgeBg,
    Brush BadgeFg,
    Brush CardBgBrush,
    Brush CardBorderBrush,
    Visibility NewBadgeVisibility,
    string TimeAgoText,
    string PlayCtaText,
    Visibility PlayVisibility,
    Visibility ActionVisibility,
    Brush? HoverBorderBrush,
    Brush? HoverBgBrush);

public sealed partial class NotificationsPage : Page
{
    private static readonly Brush NavHoverBorder = new SolidColorBrush(ColorHelper.FromArgb(165, 255, 255, 255));
    private static readonly Brush NavHoverBg = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 29, 41));
    private static readonly Brush PassiveBorder = new SolidColorBrush(ColorHelper.FromArgb(40, 255, 255, 255));
    private static readonly Brush PassiveBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 22, 31));
    private static readonly Brush UnreadBorder = new SolidColorBrush(ColorHelper.FromArgb(115, 229, 9, 20));
    private static readonly Brush UnreadBg = new SolidColorBrush(ColorHelper.FromArgb(255, 27, 20, 29));
    private static readonly Brush ChipActiveBg = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20));
    private static readonly Brush ChipIdleBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 22, 31));
    private static readonly Brush ChipIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(38, 255, 255, 255));
    private static readonly Brush WhiteBrush = new SolidColorBrush(Colors.White);
    private static readonly Brush MutedChipBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 165, 174, 190));

    private string _activeCategory = "ALL";
    private string _searchQuery = string.Empty;
    private bool _suppressPrefSync;

    public NotificationsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        KeyDown += OnPageKeyDown;
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;

        bool stackHeader = width < 820;
        if (stackHeader)
        {
            NotifHeaderRightCol.Width = new GridLength(0);
            Grid.SetColumn(NotifHeaderActions, 0);
            Grid.SetColumnSpan(NotifHeaderActions, 3);
            Grid.SetRow(NotifHeaderActions, 1);
            NotifHeaderActions.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            NotifHeaderRightCol.Width = GridLength.Auto;
            Grid.SetColumn(NotifHeaderActions, 2);
            Grid.SetColumnSpan(NotifHeaderActions, 1);
            Grid.SetRow(NotifHeaderActions, 0);
            NotifHeaderActions.HorizontalAlignment = HorizontalAlignment.Right;
        }

        bool stackToolbar = width < 860;
        if (stackToolbar)
        {
            NotifToolbarRightCol.Width = new GridLength(0);
            Grid.SetColumn(NotifToolbarSearch, 0);
            Grid.SetColumnSpan(NotifToolbarSearch, 2);
            Grid.SetRow(NotifToolbarSearch, 1);
        }
        else
        {
            NotifToolbarRightCol.Width = GridLength.Auto;
            Grid.SetColumn(NotifToolbarSearch, 1);
            Grid.SetColumnSpan(NotifToolbarSearch, 1);
            Grid.SetRow(NotifToolbarSearch, 0);
        }

        bool stacked = width < 960;
        if (stacked)
        {
            DockColumnDef.Width = new GridLength(0);
            Grid.SetColumn(ControlDockColumn, 0);
            Grid.SetRow(ControlDockColumn, 1);
        }
        else
        {
            DockColumnDef.Width = new GridLength(330);
            Grid.SetColumn(ControlDockColumn, 1);
            Grid.SetRow(ControlDockColumn, 0);
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DispatcherQueue.TryEnqueue(() => ApplyResponsiveLayout(ActualWidth));
        SyncPrefsUi();
        RefreshList();
        AppServices.Current.Notifications.InboxUpdated += OnInboxUpdated;
        AppServices.Current.MyList.MyListUpdated += OnMyListUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        AppServices.Current.Notifications.InboxUpdated -= OnInboxUpdated;
        AppServices.Current.MyList.MyListUpdated -= OnMyListUpdated;
        // Clear unread badge once user has viewed the inbox
        AppServices.Current.Notifications.MarkAllAsSeen();
    }

    private string _lastChipsSig = string.Empty;
    private string _lastListSig = string.Empty;

    private void OnInboxUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshList(); });
    private void OnMyListUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshList(); });

    public void RefreshOnShellReturn()
    {
        if (!IsLoaded) return;
        SyncPrefsUi();
        RefreshList();
    }

    private void SyncPrefsUi()
    {
        _suppressPrefSync = true;
        var prefs = AppServices.Current.StorageAndPrefs;
        EpisodeAlertsToggle.IsOn = prefs.EpisodeAlertsEnabled;
        BroadcastAlertsToggle.IsOn = prefs.BroadcastAlertsEnabled;
        _suppressPrefSync = false;
    }

    private void RefreshList()
    {
        var allItems = AppServices.Current.Notifications.GetActiveItems();
        int unreadCount = allItems.Count(n => !n.IsSeen);
        int trackedCount = AppServices.Current.MyList.GetAllIds().Count;

        StatActiveCountText.Text = allItems.Count.ToString();
        StatTrackedCountText.Text = trackedCount.ToString();

        UnreadHeaderText.Text = unreadCount > 0 ? $"{unreadCount} new" : "All read";
        UnreadHeaderPill.Opacity = unreadCount > 0 ? 1.0 : 0.6;
        MarkAllReadBtn.Visibility = unreadCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        DismissAllBtn.Visibility = allItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RebuildFilterChips(allItems, unreadCount);

        var catalogById = AppServices.Current.Catalog.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.Id))
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var filtered = allItems.Where(n =>
        {
            if (_activeCategory == "UNREAD" && n.IsSeen) return false;
            if (_activeCategory is "RELEASE" or "BROADCAST" or "SYSTEM" &&
                !n.Category.Equals(_activeCategory, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!string.IsNullOrWhiteSpace(_searchQuery))
            {
                var q = _searchQuery.Trim();
                bool match = n.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                             n.Message.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                             n.Category.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (!match) return false;
            }
            return true;
        }).ToList();

        if (filtered.Count == 0)
        {
            _lastListSig = string.Empty;
            EmptyCard.Visibility = Visibility.Visible;
            bool isFiltered = allItems.Count > 0;
            EmptyTitleText.Text = isFiltered ? "No matching notifications" : "All caught up";
            EmptySubtitleText.Text = isFiltered
                ? "No alerts match your current filter or search query."
                : "New episode releases for My List titles and announcements appear here until dismissed.";
            EmptyResetBtn.Visibility = isFiltered ? Visibility.Visible : Visibility.Collapsed;
            NotificationsList.ItemsSource = Array.Empty<NotificationViewModel>();
            return;
        }

        EmptyCard.Visibility = Visibility.Collapsed;
        var listSig = string.Join(";", filtered.Select(n => $"{n.Id}:{n.IsSeen}:{n.CreatedAtUtcMs}"));
        if (!string.Equals(listSig, _lastListSig, StringComparison.Ordinal))
        {
            _lastListSig = listSig;
            NotificationsList.ItemsSource = filtered.Select(n =>
            {
                catalogById.TryGetValue(n.MediaId ?? string.Empty, out var media);
                return ToViewModel(n, media);
            }).ToList();
        }
    }

    private void RebuildFilterChips(IReadOnlyList<AppNotificationItem> allItems, int unreadCount)
    {
        var defs = new (string Key, string Label, int Count)[]
        {
            ("ALL", "All", allItems.Count),
            ("UNREAD", "Unread", unreadCount),
            ("RELEASE", "New Episodes", allItems.Count(n => n.Category.Equals("RELEASE", StringComparison.OrdinalIgnoreCase))),
            ("BROADCAST", "Announcements", allItems.Count(n => n.Category.Equals("BROADCAST", StringComparison.OrdinalIgnoreCase))),
            ("SYSTEM", "System", allItems.Count(n => n.Category.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase)))
        };
        var chipsSig = $"{_activeCategory}|" + string.Join(",", defs.Select(d => $"{d.Key}:{d.Count}"));
        if (string.Equals(chipsSig, _lastChipsSig, StringComparison.Ordinal))
            return;
        _lastChipsSig = chipsSig;

        FilterChipsHost.Children.Clear();

        foreach (var (key, label, count) in defs)
        {
            bool active = _activeCategory == key;
            var btn = new Button
            {
                Tag = key,
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(16),
                Background = active ? ChipActiveBg : ChipIdleBg,
                BorderBrush = active ? ChipActiveBg : ChipIdleBorder,
                BorderThickness = new Thickness(1)
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = active ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = active ? WhiteBrush : MutedChipBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new Border
            {
                Padding = new Thickness(6, 1, 6, 1),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(ColorHelper.FromArgb(40, 255, 255, 255)),
                Child = new TextBlock
                {
                    Text = count.ToString(),
                    FontSize = 10.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    Foreground = active ? WhiteBrush : MutedChipBrush
                }
            });

            btn.Content = row;
            btn.Click += OnCategoryChipClicked;
            FilterChipsHost.Children.Add(btn);
        }
    }

    private static NotificationViewModel ToViewModel(AppNotificationItem n, MediaItem? media)
    {
        var (cat, glyph, bgHex, fgHex) = n.Category switch
        {
            "RELEASE" => ("NEW EPISODE", "\uE768", "#2410B981", "#4ADE80"),
            "BROADCAST" => ("ANNOUNCEMENT", "\uE789", "#243B82F6", "#60A5FA"),
            _ => ("SYSTEM ALERT", "\uEA8F", "#24F59E0B", "#FBBF24")
        };

        var age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeMilliseconds(n.CreatedAtUtcMs);
        string timeText = age.TotalMinutes < 2 ? "Just now"
            : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m ago"
            : age.TotalDays < 1 ? $"{(int)age.TotalHours}h ago"
            : $"{(int)age.TotalDays}d ago";

        bool navigable = media is not null && !string.IsNullOrWhiteSpace(n.MediaId);
        bool hasPoster = media is not null && !string.IsNullOrWhiteSpace(media.PosterUrl);
        bool unread = !n.IsSeen;
        int epCount = media?.Episodes.Count ?? 0;
        bool isMovie = media is not null && (
            media.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
            media.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
            media.Category.Equals("MOVIES", StringComparison.OrdinalIgnoreCase));
        int latestEpNum = epCount > 0 && media is not null
            ? StreamHub.Windows.Data.Catalog.EpisodeOrderingService.NormalizeAndSort(media.Episodes)[^1].EpisodeNumber
            : epCount;

        return new NotificationViewModel(
            Id: n.Id,
            MediaId: n.MediaId,
            PosterUrl: media?.PosterUrl ?? string.Empty,
            PosterVisibility: hasPoster ? Visibility.Visible : Visibility.Collapsed,
            IconVisibility: hasPoster ? Visibility.Collapsed : Visibility.Visible,
            Title: n.Title,
            Message: n.Message,
            CategoryLabel: cat,
            IconGlyph: glyph,
            BadgeBg: new SolidColorBrush(ProfilePage.ParseHexColor(bgHex)),
            BadgeFg: new SolidColorBrush(ProfilePage.ParseHexColor(fgHex)),
            CardBgBrush: unread ? UnreadBg : PassiveBg,
            CardBorderBrush: unread ? UnreadBorder : PassiveBorder,
            NewBadgeVisibility: unread ? Visibility.Visible : Visibility.Collapsed,
            TimeAgoText: timeText,
            PlayCtaText: epCount > 0 ? (isMovie ? "Play Movie" : $"Play Ep {latestEpNum}") : "Stream",
            PlayVisibility: navigable && epCount > 0 ? Visibility.Visible : Visibility.Collapsed,
            ActionVisibility: navigable ? Visibility.Visible : Visibility.Collapsed,
            HoverBorderBrush: navigable ? NavHoverBorder : PassiveBorder,
            HoverBgBrush: navigable ? NavHoverBg : (unread ? UnreadBg : PassiveBg));
    }

    private void OnCategoryChipClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
        {
            _activeCategory = key;
            RefreshList();
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchQuery = InboxSearchBox.Text ?? string.Empty;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(_searchQuery) ? Visibility.Collapsed : Visibility.Visible;
        RefreshList();
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e)
    {
        InboxSearchBox.Text = string.Empty;
        InboxSearchBox.Focus(FocusState.Programmatic);
    }

    private void OnResetFiltersClicked(object sender, RoutedEventArgs e)
    {
        _activeCategory = "ALL";
        InboxSearchBox.Text = string.Empty;
        RefreshList();
    }

    private void OnNotificationSurfaceClicked(ClickableSurface surface)
    {
        if (surface.Tag is NotificationViewModel vm)
            OpenMediaDetails(vm);
    }

    private void OnOpenDetailsClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is NotificationViewModel vm)
            OpenMediaDetails(vm);
    }

    private void OpenMediaDetails(NotificationViewModel vm)
    {
        AppServices.Current.Notifications.MarkAsSeenById(vm.Id);
        if (!string.IsNullOrWhiteSpace(vm.MediaId))
        {
            var match = AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Id.Equals(vm.MediaId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) MainWindow.ActiveInstance?.OpenDetails(match);
        }
    }

    private void OnPlayLatestClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId && !string.IsNullOrWhiteSpace(mediaId))
        {
            var match = AppServices.Current.Catalog.Items.FirstOrDefault(i => i.Id.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
            if (match is not null && match.Episodes.Count > 0)
            {
                if (btn.DataContext is NotificationViewModel vm && !string.IsNullOrWhiteSpace(vm.Id))
                    AppServices.Current.Notifications.MarkAsSeenById(vm.Id);
                var ordered = StreamHub.Windows.Data.Catalog.EpisodeOrderingService.NormalizeAndSort(match.Episodes);
                MainWindow.ActiveInstance?.OpenPlayer(match, Math.Max(0, ordered.Count - 1));
            }
        }
    }

    private void OnDismissOneClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
            AppServices.Current.Notifications.DismissById(id);
    }

    private void OnMarkAllReadClicked(object sender, RoutedEventArgs e) =>
        AppServices.Current.Notifications.MarkAllAsSeen();

    private void OnSendTestClicked(object sender, RoutedEventArgs e) =>
        AppServices.Current.Notifications.SendTestNotification();

    private async void OnDismissAllClicked(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Clear all notifications?",
            Content = "All active alerts and release notices in your inbox will be dismissed.",
            PrimaryButtonText = "Clear All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            AppServices.Current.Notifications.DismissAll();
            RefreshList();
        }
    }

    private void OnAlertPrefToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressPrefSync) return;
        AppServices.Current.StorageAndPrefs.SetNotificationPrefs(
            EpisodeAlertsToggle.IsOn,
            BroadcastAlertsToggle.IsOn);
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
        if (focused is TextBox)
        {
            if (e.Key == global::Windows.System.VirtualKey.Escape)
            {
                if (!string.IsNullOrEmpty(InboxSearchBox.Text))
                    InboxSearchBox.Text = string.Empty;
                else
                    Focus(FocusState.Programmatic);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == (global::Windows.System.VirtualKey)191) // '/'
        {
            InboxSearchBox.Focus(FocusState.Programmatic);
            InboxSearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.T)
        {
            AppServices.Current.Notifications.SendTestNotification();
            e.Handled = true;
        }
        else if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            MainShellPage.ActiveInstance?.NavigateBack();
            e.Handled = true;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
