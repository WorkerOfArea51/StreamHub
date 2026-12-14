using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class StorageManagementPage : Page
{
    private sealed record DownloadedShowGroup(
        string MediaId,
        string Title,
        string? PosterUrl,
        int CompletedCount,
        int TotalCount,
        long TotalBytes);

    private bool _initializing = true;
    private int _measureVersion;
    private int _lastLegendCols = -1;
    private bool? _lastWorkspaceStacked;
    private bool? _lastHeaderStacked;
    private int _lastShowsCols = -1;
    private List<DownloadedShowGroup> _showGroups = new();

    private static readonly (int Value, string MenuLabel, string ButtonLabel)[] CacheLimitOptions =
    [
        (-1, "Unlimited (Recommended)", "Unlimited"),
        (50, "50 GB", "50 GB"),
        (20, "20 GB", "20 GB"),
        (10, "10 GB", "10 GB"),
        (5, "5 GB", "5 GB"),
        (2, "2 GB", "2 GB")
    ];

    private static readonly (int Value, string MenuLabel, string ButtonLabel)[] CacheTtlOptions =
    [
        (1, "1 Hour", "1 Hour"),
        (6, "6 Hours", "6 Hours"),
        (12, "12 Hours", "12 Hours"),
        (24, "1 Day (24h)", "1 Day (24h)"),
        (72, "3 Days (Default)", "3 Days (Default)"),
        (168, "7 Days", "7 Days"),
        (336, "14 Days", "14 Days"),
        (720, "30 Days", "30 Days"),
        (1440, "60 Days", "60 Days")
    ];

    private static readonly (int Value, string MenuLabel, string ButtonLabel)[] DownloadTtlOptions =
    [
        (1, "1 Day (24h)", "1 Day"),
        (3, "3 Days", "3 Days"),
        (7, "7 Days", "7 Days"),
        (14, "14 Days", "14 Days"),
        (30, "30 Days (Recommended)", "30 Days"),
        (60, "60 Days", "60 Days"),
        (90, "90 Days", "90 Days"),
        (0, "Never (Keep all)", "Never")
    ];

    private static readonly Brush CardTileBg = new SolidColorBrush(ColorHelper.FromArgb(255, 25, 28, 39));
    private static readonly Brush CardTileBorder = new SolidColorBrush(ColorHelper.FromArgb(18, 255, 255, 255));
    private static readonly Brush PosterBgBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 36, 22, 30));
    private static readonly Brush MutedTextBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 148, 163, 184));
    private static readonly Brush WhiteTextBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 248, 250, 252));
    private static readonly Brush RedPillBg = new SolidColorBrush(ColorHelper.FromArgb(38, 229, 9, 20));
    private static readonly Brush RedPillBorder = new SolidColorBrush(ColorHelper.FromArgb(92, 229, 9, 20));
    private static readonly Brush RedSoftFg = new SolidColorBrush(ColorHelper.FromArgb(255, 252, 165, 165));
    private static readonly Brush BluePillBg = new SolidColorBrush(ColorHelper.FromArgb(36, 56, 189, 248));
    private static readonly Brush BlueFg = new SolidColorBrush(ColorHelper.FromArgb(255, 56, 189, 248));
    private static readonly Brush FlyoutSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(32, 229, 9, 20));
    private static readonly Brush TransparentBrush = new SolidColorBrush(Colors.Transparent);
    private static readonly FontFamily ConsolasFont = new("Consolas");

    public StorageManagementPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        KeyDown += OnPageKeyDown;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DispatcherQueue.TryEnqueue(() => ApplyResponsiveLayout(ActualWidth));
        RefreshAll();
        AppServices.Current.Downloads.DownloadsUpdated += OnDownloadsChanged;
        AppServices.Current.StorageAndPrefs.DownloadPolicyChanged += OnDataChanged;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _measureVersion++;
        _lastShowsSig = string.Empty;
        AppServices.Current.Downloads.DownloadsUpdated -= OnDownloadsChanged;
        AppServices.Current.StorageAndPrefs.DownloadPolicyChanged -= OnDataChanged;
    }

    private long _lastDownloadUiTick;
    private int _lastDownloadDoneCount = -1;
    private string _lastShowsSig = string.Empty;

    private void OnDownloadsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsLoaded) return;
        var all = AppServices.Current.Downloads.GetAll();
        int done = all.Count(i => i.IsCompleted);
        var now = Environment.TickCount64;
        if (done == _lastDownloadDoneCount && now - _lastDownloadUiTick < 1500)
            return;
        _lastDownloadDoneCount = done;
        _lastDownloadUiTick = now;
        RefreshAll();
    });

    public void RefreshOnShellReturn()
    {
        if (IsLoaded) RefreshAll();
    }

    private void OnDataChanged() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshAll(); });

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;

        bool stackHeader = width < 760;
        if (_lastHeaderStacked != stackHeader)
        {
            _lastHeaderStacked = stackHeader;
            if (stackHeader)
            {
                HeaderRightCol.Width = new GridLength(0);
                Grid.SetColumn(HeaderActionsPanel, 0);
                Grid.SetColumnSpan(HeaderActionsPanel, 3);
                Grid.SetRow(HeaderActionsPanel, 1);
                HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Left;
            }
            else
            {
                HeaderRightCol.Width = GridLength.Auto;
                Grid.SetColumn(HeaderActionsPanel, 2);
                Grid.SetColumnSpan(HeaderActionsPanel, 1);
                Grid.SetRow(HeaderActionsPanel, 0);
                HeaderActionsPanel.HorizontalAlignment = HorizontalAlignment.Right;
            }
        }

        int targetLegendCols = width >= 920 ? 5 : (width >= 600 ? 3 : 2);
        if (_lastLegendCols != targetLegendCols)
        {
            _lastLegendCols = targetLegendCols;
            LegendGrid.ColumnDefinitions.Clear();
            for (int c = 0; c < targetLegendCols; c++)
                LegendGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var tiles = new[] { LegTileVideo, LegTileImage, LegTileAppData, LegTileDownloads, LegTileFree };
            for (int i = 0; i < tiles.Length; i++)
            {
                Grid.SetColumn(tiles[i], i % targetLegendCols);
                Grid.SetRow(tiles[i], i / targetLegendCols);
            }
        }

        bool stackWorkspace = width < 960;
        if (_lastWorkspaceStacked != stackWorkspace)
        {
            _lastWorkspaceStacked = stackWorkspace;
            WorkspaceGrid.ColumnDefinitions.Clear();
            if (stackWorkspace)
            {
                WorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(CacheBreakdownCard, 0);
                Grid.SetRow(CacheBreakdownCard, 0);
                Grid.SetColumn(PoliciesCard, 0);
                Grid.SetRow(PoliciesCard, 1);
            }
            else
            {
                WorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.12, GridUnitType.Star) });
                WorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                Grid.SetColumn(CacheBreakdownCard, 0);
                Grid.SetRow(CacheBreakdownCard, 0);
                Grid.SetColumn(PoliciesCard, 1);
                Grid.SetRow(PoliciesCard, 0);
            }
        }

        int targetShowsCols = width >= 860 ? 2 : 1;
        if (_lastShowsCols != targetShowsCols)
        {
            _lastShowsCols = targetShowsCols;
            RebuildDownloadedShowsGrid();
        }
    }

    private async void RefreshAll()
    {
        var version = ++_measureVersion;
        _initializing = true;
        var prefs = AppServices.Current.StorageAndPrefs;
        SyncPolicyLabels(prefs);
        InstantResumeToggle.IsOn = prefs.KeepWatchedForInstantResume;
        _initializing = false;

        var dlDir = prefs.DownloadDirectory;
        var result = await Task.Run(() =>
        {
            var breakdown = prefs.MeasureDetailedBreakdown();
            var (driveLabel, _, _) = StorageAndPrefsService.GetDriveStats(dlDir);
            return (breakdown, driveLabel);
        });
        if (version != _measureVersion || !IsLoaded) return;
        var m = result.breakdown;
        var driveLabel = result.driveLabel;

        TotalAppValueText.Text = $"Total App: {StorageAndPrefsService.FormatBytes(m.TotalAppBytes)}";
        LegendVideoText.Text = StorageAndPrefsService.FormatBytes(m.VideoCacheBytes);
        LegendImageText.Text = StorageAndPrefsService.FormatBytes(m.ImageCacheBytes);
        LegendAppDataText.Text = StorageAndPrefsService.FormatBytes(m.AppDataBytes);
        LegendDownloadsText.Text = StorageAndPrefsService.FormatBytes(m.DownloadsBytes);

        DriveFreeSummaryText.Text = $"{driveLabel} · {StorageAndPrefsService.FormatBytes(m.FreeDriveBytes)} free";
        LegendDriveLabelText.Text = $"Free ({driveLabel})";
        LegendFreeText.Text = StorageAndPrefsService.FormatBytes(m.FreeDriveBytes);

        double denom = Math.Max(1.0, m.TotalDriveBytes > 0 ? m.TotalDriveBytes : m.TotalAppBytes + 1_000_000_000.0);
        GaugeVideoCol.Width = new GridLength(SegmentWeight(m.VideoCacheBytes, denom), GridUnitType.Star);
        GaugeImageCol.Width = new GridLength(SegmentWeight(m.ImageCacheBytes, denom), GridUnitType.Star);
        GaugeAppDataCol.Width = new GridLength(SegmentWeight(m.AppDataBytes, denom), GridUnitType.Star);
        GaugeDownloadsCol.Width = new GridLength(SegmentWeight(m.DownloadsBytes, denom), GridUnitType.Star);
        double usedSum = GaugeVideoCol.Width.Value + GaugeImageCol.Width.Value + GaugeAppDataCol.Width.Value + GaugeDownloadsCol.Width.Value;
        GaugeFreeCol.Width = new GridLength(Math.Max(1.0, 100.0 - usedSum), GridUnitType.Star);

        RowVideoSizeText.Text = StorageAndPrefsService.FormatBytes(m.VideoCacheBytes);
        RowImageSizeText.Text = StorageAndPrefsService.FormatBytes(m.ImageCacheBytes);
        RowAppDataSizeText.Text = StorageAndPrefsService.FormatBytes(m.AppDataBytes);
        RowDownloadsSizeText.Text = StorageAndPrefsService.FormatBytes(m.DownloadsBytes);

        var items = AppServices.Current.Downloads.GetAll();
        var doneCount = items.Count(i => i.IsCompleted);
        RowDownloadsSubText.Text = $"{doneCount} downloaded files ({items.Count} total)";
        ClearAllCtaText.Text = $"Clear All Cache ({StorageAndPrefsService.FormatBytes(m.ClearableBytes)})";

        RefreshDownloadedShows(items);
    }

    private void SyncPolicyLabels(StorageAndPrefsService prefs)
    {
        var capMatch = CacheLimitOptions.FirstOrDefault(o => o.Value == prefs.CacheLimitGb);
        CacheLimitBtnText.Text = string.IsNullOrEmpty(capMatch.ButtonLabel) ? $"{prefs.CacheLimitGb} GB" : capMatch.ButtonLabel;

        var cacheTtlMatch = CacheTtlOptions.FirstOrDefault(o => o.Value == prefs.CacheTtlHours);
        CacheTtlBtnText.Text = string.IsNullOrEmpty(cacheTtlMatch.ButtonLabel) ? $"{prefs.CacheTtlHours}h" : cacheTtlMatch.ButtonLabel;

        var dlTtlMatch = DownloadTtlOptions.FirstOrDefault(o => o.Value == prefs.DownloadTtlDays);
        DownloadTtlBtnText.Text = string.IsNullOrEmpty(dlTtlMatch.ButtonLabel) ? $"{prefs.DownloadTtlDays} Days" : dlTtlMatch.ButtonLabel;
    }

    private void RefreshDownloadedShows(IReadOnlyList<DownloadedItem> items)
    {
        var catalogById = AppServices.Current.Catalog.Items
            .Where(c => !string.IsNullOrWhiteSpace(c.Id))
            .GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        _showGroups = items
            .GroupBy(i => i.MediaId, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                catalogById.TryGetValue(g.Key, out var catalogShow);
                var title = !string.IsNullOrWhiteSpace(first.MediaTitle)
                    ? first.MediaTitle
                    : (catalogShow?.Title ?? "Unknown Title");
                var poster = !string.IsNullOrWhiteSpace(first.PosterUrl)
                    ? first.PosterUrl
                    : catalogShow?.PosterUrl;
                int completed = g.Count(i => i.IsCompleted);
                long bytes = g.Sum(i => Math.Max(0, i.IsCompleted && i.TotalBytes > 0 ? i.TotalBytes : i.BytesDownloaded));
                return new DownloadedShowGroup(g.Key, title, poster, completed, g.Count(), bytes);
            })
            .OrderByDescending(g => g.TotalBytes)
            .ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (_showGroups.Count == 0)
        {
            _lastShowsSig = string.Empty;
            DownloadedShowsCard.Visibility = Visibility.Collapsed;
            DownloadedShowsGrid.Children.Clear();
            return;
        }

        DownloadedShowsCard.Visibility = Visibility.Visible;
        long totalShowBytes = _showGroups.Sum(g => g.TotalBytes);
        DownloadedShowsSummaryText.Text = $"{_showGroups.Count} {(_showGroups.Count == 1 ? "title" : "titles")} · {StorageAndPrefsService.FormatBytes(totalShowBytes)} stored locally";

        var sig = $"{_lastShowsCols}|" + string.Join(";", _showGroups.Select(g => $"{g.MediaId}:{g.CompletedCount}/{g.TotalCount}:{g.TotalBytes}"));
        if (string.Equals(sig, _lastShowsSig, StringComparison.Ordinal))
            return;
        _lastShowsSig = sig;
        RebuildDownloadedShowsGrid();
    }

    private void RebuildDownloadedShowsGrid()
    {
        DownloadedShowsGrid.Children.Clear();
        DownloadedShowsGrid.ColumnDefinitions.Clear();
        DownloadedShowsGrid.RowDefinitions.Clear();
        if (_showGroups.Count == 0) return;

        int cols = Math.Max(1, _lastShowsCols);
        for (int c = 0; c < cols; c++)
            DownloadedShowsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int rows = (_showGroups.Count + cols - 1) / cols;
        for (int r = 0; r < rows; r++)
            DownloadedShowsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < _showGroups.Count; i++)
        {
            var card = BuildShowCard(_showGroups[i]);
            Grid.SetColumn(card, i % cols);
            Grid.SetRow(card, i / cols);
            DownloadedShowsGrid.Children.Add(card);
        }
    }

    private Border BuildShowCard(DownloadedShowGroup group)
    {
        var rowGrid = new Grid { ColumnSpacing = 12 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var posterBorder = new Border
        {
            Width = 44,
            Height = 62,
            CornerRadius = new CornerRadius(9),
            Background = PosterBgBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        var posterImg = new Image { Stretch = Stretch.UniformToFill };
        ImageDiskCacheService.BindImage(posterImg, group.PosterUrl);
        posterBorder.Child = posterImg;
        Grid.SetColumn(posterBorder, 0);
        rowGrid.Children.Add(posterBorder);

        var infoStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock
        {
            Text = group.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = WhiteTextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = group.TotalCount == 1
                ? (group.CompletedCount == 1 ? "1 file ready offline" : "Download in progress / paused")
                : $"{group.CompletedCount} of {group.TotalCount} episodes ready",
            FontSize = 12,
            Foreground = MutedTextBrush,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        Grid.SetColumn(infoStack, 1);
        rowGrid.Children.Add(infoStack);

        var rightStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        rightStack.Children.Add(new TextBlock
        {
            Text = StorageAndPrefsService.FormatBytes(group.TotalBytes),
            FontSize = 13,
            FontWeight = FontWeights.Bold,
            FontFamily = ConsolasFont,
            Foreground = WhiteTextBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var deleteBtn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(17),
            Background = RedPillBg,
            BorderBrush = RedPillBorder,
            BorderThickness = new Thickness(1),
            Foreground = RedSoftFg,
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 13 }
        };
        ToolTipService.SetToolTip(deleteBtn, $"Delete all downloads for {group.Title}");
        deleteBtn.Click += async (_, _) =>
        {
            await ConfirmAndDeleteShowAsync(group);
        };
        rightStack.Children.Add(deleteBtn);

        Grid.SetColumn(rightStack, 2);
        rowGrid.Children.Add(rightStack);

        var card = new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(15),
            Background = CardTileBg,
            BorderBrush = CardTileBorder,
            BorderThickness = new Thickness(1),
            Child = rowGrid
        };
        card.Tapped += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
            MainShellPage.ActiveInstance?.NavigateSection("downloads");
        };
        return card;
    }

    private static bool IsInsideButton(DependencyObject element)
    {
        var cur = element;
        while (cur is not null)
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private async Task ConfirmAndDeleteShowAsync(DownloadedShowGroup group)
    {
        var dlg = new ContentDialog
        {
            Title = $"Delete {group.Title}?",
            Content = $"This will permanently remove {group.TotalCount} offline {(group.TotalCount == 1 ? "file" : "files")} ({StorageAndPrefsService.FormatBytes(group.TotalBytes)}) from your PC drive.",
            PrimaryButtonText = "Delete Files",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            await Task.Run(() => AppServices.Current.Downloads.DeleteSeriesPermanently(group.MediaId));
            if (!IsLoaded) return;
            ShowFeedback($"\u2713 Deleted offline downloads for {group.Title}");
            RefreshAll();
        }
    }

    private async void OnDeleteAllShowsClicked(object sender, RoutedEventArgs e)
    {
        if (_showGroups.Count == 0) return;
        long totalBytes = _showGroups.Sum(g => g.TotalBytes);
        int fileCount = _showGroups.Sum(g => g.TotalCount);
        var dlg = new ContentDialog
        {
            Title = "Delete all offline media?",
            Content = $"Permanently delete {_showGroups.Count} {(_showGroups.Count == 1 ? "title" : "titles")} ({fileCount} files, {StorageAndPrefsService.FormatBytes(totalBytes)}) from disk?",
            PrimaryButtonText = "Delete All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            var ids = _showGroups.Select(g => g.MediaId).ToList();
            await Task.Run(() =>
            {
                foreach (var id in ids)
                    AppServices.Current.Downloads.DeleteSeriesPermanently(id);
            });
            if (!IsLoaded) return;
            ShowFeedback($"\u2713 Removed all offline media ({StorageAndPrefsService.FormatBytes(totalBytes)})");
            RefreshAll();
        }
    }

    private async void OnInspectStreamsClicked(object sender, RoutedEventArgs e)
    {
        var prefs = AppServices.Current.StorageAndPrefs;
        var catalogSnapshot = AppServices.Current.Catalog.Items.ToList();
        var entries = (await Task.Run(() => prefs.ListCachedVideoStreams(catalogSnapshot))).ToList();

        var listPanel = new StackPanel { Spacing = 10 };
        var summaryText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = MutedTextBrush,
            TextWrapping = TextWrapping.Wrap
        };

        void RenderEntries()
        {
            listPanel.Children.Clear();
            long totalBytes = entries.Sum(x => x.CachedBytes);
            summaryText.Text = entries.Count == 0
                ? "No cached video stream chunks are currently stored on disk."
                : $"{entries.Count} {(entries.Count == 1 ? "stream" : "streams")} · {StorageAndPrefsService.FormatBytes(totalBytes)} cached in VideoCache";

            if (entries.Count == 0)
            {
                listPanel.Children.Add(new Border
                {
                    Padding = new Thickness(16),
                    CornerRadius = new CornerRadius(14),
                    Background = CardTileBg,
                    BorderBrush = CardTileBorder,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = "Play any movie or episode to warm the local stream cache.",
                        FontSize = 13,
                        Foreground = MutedTextBrush,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
                return;
            }

            foreach (var item in entries.ToList())
            {
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var thumbBorder = new Border
                {
                    Width = 38,
                    Height = 52,
                    CornerRadius = new CornerRadius(8),
                    Background = BluePillBg,
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (!string.IsNullOrWhiteSpace(item.PosterUrl))
                {
                    var img = new Image { Stretch = Stretch.UniformToFill };
                    ImageDiskCacheService.BindImage(img, item.PosterUrl);
                    thumbBorder.Child = img;
                }
                else
                {
                    thumbBorder.Child = new FontIcon
                    {
                        Glyph = "\uE714",
                        FontSize = 15,
                        Foreground = BlueFg,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                Grid.SetColumn(thumbBorder, 0);
                row.Children.Add(thumbBorder);

                var center = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                center.Children.Add(new TextBlock
                {
                    Text = item.Title,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = WhiteTextBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                metaRow.Children.Add(new TextBlock
                {
                    Text = $"{item.Subtitle} · {item.ChunkCount} chunks",
                    FontSize = 11.5,
                    Foreground = MutedTextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var ttlBadge = new Border
                {
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = new CornerRadius(6),
                    Background = BluePillBg,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = FormatExpiry(item),
                        FontSize = 10,
                        FontWeight = FontWeights.Bold,
                        Foreground = BlueFg
                    }
                };
                metaRow.Children.Add(ttlBadge);
                center.Children.Add(metaRow);
                Grid.SetColumn(center, 1);
                row.Children.Add(center);

                var right = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center
                };
                right.Children.Add(new TextBlock
                {
                    Text = StorageAndPrefsService.FormatBytes(item.CachedBytes),
                    FontSize = 12.5,
                    FontWeight = FontWeights.Bold,
                    FontFamily = ConsolasFont,
                    Foreground = WhiteTextBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });

                var delBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
                    Width = 30,
                    Height = 30,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(15),
                    Background = RedPillBg,
                    BorderBrush = RedPillBorder,
                    BorderThickness = new Thickness(1),
                    Foreground = RedSoftFg,
                    IsEnabled = !item.IsActive,
                    Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 }
                };
                ToolTipService.SetToolTip(delBtn, item.IsActive ? "Stream currently playing" : "Delete cached chunks");
                delBtn.Click += async (_, _) =>
                {
                    var (blockedActive, freed) = await Task.Run(() => prefs.DeleteCachedStream(item.EntryDir));
                    if (!IsLoaded) return;
                    if (blockedActive)
                    {
                        summaryText.Text = "Active stream is currently in use and will clean up after playback stops.";
                        return;
                    }
                    entries.RemoveAll(x => x.HashKey == item.HashKey);
                    RenderEntries();
                    RefreshAll();
                    ShowFeedback(freed > 0
                        ? $"\u2713 Removed cached stream for {item.Title} ({StorageAndPrefsService.FormatBytes(freed)} freed)"
                        : $"\u2713 Removed cached entry for {item.Title}");
                };
                right.Children.Add(delBtn);
                Grid.SetColumn(right, 2);
                row.Children.Add(right);

                listPanel.Children.Add(new Border
                {
                    Padding = new Thickness(12, 10, 12, 10),
                    CornerRadius = new CornerRadius(14),
                    Background = CardTileBg,
                    BorderBrush = CardTileBorder,
                    BorderThickness = new Thickness(1),
                    Child = row
                });
            }
        }

        RenderEntries();

        var container = new StackPanel { Spacing = 12, MinWidth = 480 };
        container.Children.Add(summaryText);
        container.Children.Add(new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listPanel
        });

        var dlg = new ContentDialog
        {
            Title = "Cached Video Streams",
            Content = container,
            CloseButtonText = "Done",
            SecondaryButtonText = entries.Count > 0 ? "Clear All" : string.Empty,
            DefaultButton = ContentDialogButton.Close
        };

        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Secondary)
            ClearVideoCacheCore();
    }

    private static string FormatExpiry(StorageAndPrefsService.CachedVideoStreamEntry entry)
    {
        if (entry.IsActive) return "Active now";
        var remaining = entry.ExpiresAtUtc - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero) return "Expired · queued prune";
        if (remaining.TotalDays >= 1) return $"Expires in {(int)remaining.TotalDays}d {remaining.Hours}h";
        if (remaining.TotalHours >= 1) return $"Expires in {(int)remaining.TotalHours}h {remaining.Minutes}m";
        return $"Expires in {Math.Max(1, remaining.Minutes)}m";
    }

    private void OnCacheLimitFlyoutOpening(object sender, object e)
    {
        var current = AppServices.Current.StorageAndPrefs.CacheLimitGb;
        PopulateFlyoutOptions(CacheLimitFlyoutPanel, CacheLimitFlyout, CacheLimitOptions, current, val =>
        {
            AppServices.Current.StorageAndPrefs.SetCacheLimitGb(val);
            AppServices.Current.StreamCache.EnforcePoliciesNow();
            SyncPolicyLabels(AppServices.Current.StorageAndPrefs);
            ShowFeedback(val <= 0
                ? "\u2713 Maximum Cache Limit set to Unlimited"
                : $"\u2713 Maximum Cache Limit set to {val} GB");
        });
    }

    private void OnCacheTtlFlyoutOpening(object sender, object e)
    {
        var current = AppServices.Current.StorageAndPrefs.CacheTtlHours;
        PopulateFlyoutOptions(CacheTtlFlyoutPanel, CacheTtlFlyout, CacheTtlOptions, current, val =>
        {
            AppServices.Current.StorageAndPrefs.SetCacheTtlHours(val);
            AppServices.Current.StreamCache.EnforcePoliciesNow();
            SyncPolicyLabels(AppServices.Current.StorageAndPrefs);
            var label = CacheTtlOptions.FirstOrDefault(o => o.Value == val).ButtonLabel ?? $"{val}h";
            ShowFeedback($"\u2713 Cache Auto-Delete TTL updated to {label}");
        });
    }

    private void OnDownloadTtlFlyoutOpening(object sender, object e)
    {
        var current = AppServices.Current.StorageAndPrefs.DownloadTtlDays;
        PopulateFlyoutOptions(DownloadTtlFlyoutPanel, DownloadTtlFlyout, DownloadTtlOptions, current, val =>
        {
            AppServices.Current.StorageAndPrefs.SetDownloadTtlDays(val);
            AppServices.Current.Downloads.EnforceRetentionTtl();
            SyncPolicyLabels(AppServices.Current.StorageAndPrefs);
            var label = DownloadTtlOptions.FirstOrDefault(o => o.Value == val).MenuLabel ?? $"{val} Days";
            ShowFeedback($"\u2713 Downloads Auto-Delete TTL set to {label}");
        });
    }

    private static void PopulateFlyoutOptions(
        StackPanel panel,
        Flyout flyout,
        (int Value, string MenuLabel, string ButtonLabel)[] options,
        int selectedValue,
        Action<int> onPick)
    {
        panel.Children.Clear();
        var btnStyle = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"];
        foreach (var opt in options)
        {
            bool active = opt.Value == selectedValue;
            var btn = new Button
            {
                Style = btnStyle,
                Content = active ? $"\u2713 {opt.MenuLabel}" : opt.MenuLabel,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(0),
                Background = active ? FlyoutSelectedBg : TransparentBrush,
                Foreground = active ? RedSoftFg : WhiteTextBrush,
                FontSize = 12.5,
                FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold
            };
            btn.Click += (_, _) =>
            {
                flyout.Hide();
                onPick(opt.Value);
            };
            panel.Children.Add(btn);
        }
    }

    private void OnInstantResumeToggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool on = InstantResumeToggle.IsOn;
        AppServices.Current.StorageAndPrefs.SetKeepWatchedForInstantResume(on);
        ShowFeedback(on
            ? "\u2713 Instant Resume Cache enabled"
            : "\u2713 Instant Resume Cache disabled");
    }

    private static double SegmentWeight(long bytes, double denom) =>
        bytes <= 0 ? 0.0 : Math.Max(1.6, (bytes / denom) * 100.0);

    private async void OnEnforcePoliciesClicked(object sender, RoutedEventArgs e)
    {
        int expiredRemoved = await Task.Run(() =>
        {
            AppServices.Current.StreamCache.EnforcePoliciesNow();
            return AppServices.Current.Downloads.EnforceRetentionTtl();
        });
        if (!IsLoaded) return;
        RefreshAll();
        ShowFeedback(expiredRemoved > 0
            ? $"\u2713 Policies enforced — pruned {expiredRemoved} expired download(s) & updated cache limits"
            : "\u2713 Retention & cache eviction policies enforced");
    }

    private void ShowFeedback(string text)
    {
        StorageFeedbackText.Text = text;
        FeedbackBanner.Visibility = Visibility.Visible;
    }

    private void OnDismissFeedbackClicked(object sender, RoutedEventArgs e) =>
        FeedbackBanner.Visibility = Visibility.Collapsed;

    private void OnRefreshClicked(object sender, RoutedEventArgs e)
    {
        RefreshAll();
        ShowFeedback("\u2713 Disk metrics refreshed");
    }

    private void OnClearVideoCacheClicked(object sender, RoutedEventArgs e) => ClearVideoCacheCore();

    private async void ClearVideoCacheCore()
    {
        var pending = AppServices.Current.StreamCache.HasActiveStreams;
        var freed = await Task.Run(() => AppServices.Current.StorageAndPrefs.ClearVideoCache());
        if (!IsLoaded) return;
        RefreshAll();
        if (pending && freed == 0)
            ShowFeedback("\u2713 Active video stream scheduled for cleanup once playback stops");
        else
            ShowFeedback(freed > 0
                ? $"\u2713 Cleared Video Stream Buffer ({StorageAndPrefsService.FormatBytes(freed)} freed)"
                : "\u2713 Video Stream Buffer already clean");
    }

    private async void OnClearImageCacheClicked(object sender, RoutedEventArgs e)
    {
        var freed = await Task.Run(() => AppServices.Current.StorageAndPrefs.ClearImageCache());
        if (!IsLoaded) return;
        RefreshAll();
        ShowFeedback(freed > 0
            ? $"\u2713 Cleared Image Cache ({StorageAndPrefsService.FormatBytes(freed)} freed)"
            : "\u2713 Image Cache clean");
    }

    private async void OnClearAllCacheClicked(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null) return;
        var dlg = new ContentDialog
        {
            Title = "Clear all temporary caches?",
            Content = "Clears buffered video chunks, cached posters, and temporary subtitle files. Your downloaded shows and watch history remain safe.",
            PrimaryButtonText = "Clear All Cache",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) == ContentDialogResult.Primary)
        {
            var freed = await Task.Run(() => AppServices.Current.StorageAndPrefs.ClearTemporaryCaches());
            if (!IsLoaded) return;
            RefreshAll();
            ShowFeedback(freed > 0
                ? $"\u2713 Freed {StorageAndPrefsService.FormatBytes(freed)} of cache"
                : "\u2713 All temporary caches clean");
        }
    }

    private void OnManageDownloadsClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("downloads");

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            MainShellPage.ActiveInstance?.NavigateBack();
            e.Handled = true;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
