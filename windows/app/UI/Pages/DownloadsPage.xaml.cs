using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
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
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace StreamHub.Windows.UI.Pages;

public sealed class DownloadEpisodeRowModel : INotifyPropertyChanged
{
    private string _statusDetail = string.Empty;
    private Brush _statusColor = new SolidColorBrush(Colors.White);
    private double _progressPercent;
    private Visibility _progressBarVisibility = Visibility.Collapsed;
    private Visibility _playVisibility = Visibility.Collapsed;
    private Visibility _pauseVisibility = Visibility.Collapsed;
    private Visibility _resumeVisibility = Visibility.Collapsed;
    private string _resumeLabel = "▶ Resume";
    private Visibility _watchedVisibility = Visibility.Collapsed;
    private string _watchToggleLabel = "Mark Watched";
    private string _ttlLabel = string.Empty;
    private Visibility _ttlVisibility = Visibility.Collapsed;
    private bool _isSelected;
    private Visibility _selectionCheckVisibility = Visibility.Collapsed;
    private Visibility _rowActionsVisibility = Visibility.Visible;

    public string KeyToken { get; init; } = string.Empty;
    public string MediaId { get; init; } = string.Empty;
    public int EpisodeIndex { get; init; }
    public string EpisodeBadge { get; init; } = string.Empty;
    public string EpisodeTitle { get; init; } = string.Empty;

    public string StatusDetail { get => _statusDetail; set => SetField(ref _statusDetail, value); }
    public Brush StatusColor { get => _statusColor; set => SetField(ref _statusColor, value); }
    public double ProgressPercent { get => _progressPercent; set => SetField(ref _progressPercent, value); }
    public Visibility ProgressBarVisibility { get => _progressBarVisibility; set => SetField(ref _progressBarVisibility, value); }
    public Visibility PlayVisibility { get => _playVisibility; set => SetField(ref _playVisibility, value); }
    public Visibility PauseVisibility { get => _pauseVisibility; set => SetField(ref _pauseVisibility, value); }
    public Visibility ResumeVisibility { get => _resumeVisibility; set => SetField(ref _resumeVisibility, value); }
    public string ResumeLabel { get => _resumeLabel; set => SetField(ref _resumeLabel, value); }
    public Visibility WatchedVisibility { get => _watchedVisibility; set => SetField(ref _watchedVisibility, value); }
    public string WatchToggleLabel { get => _watchToggleLabel; set => SetField(ref _watchToggleLabel, value); }
    public string TtlLabel { get => _ttlLabel; set => SetField(ref _ttlLabel, value); }
    public Visibility TtlVisibility { get => _ttlVisibility; set => SetField(ref _ttlVisibility, value); }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public Visibility SelectionCheckVisibility
    {
        get => _selectionCheckVisibility;
        set
        {
            if (SetField(ref _selectionCheckVisibility, value))
                RowActionsVisibility = value == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public Visibility RowActionsVisibility
    {
        get => _rowActionsVisibility;
        private set => SetField(ref _rowActionsVisibility, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        return true;
    }
}

public sealed class DownloadShowGroupModel : INotifyPropertyChanged
{
    private string _summaryLabel = string.Empty;
    private Brush _summaryBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 134, 239, 172));
    private Visibility _playVisibility = Visibility.Collapsed;
    private bool _isExpanded = true;
    private bool _isStandalone;
    private DownloadEpisodeRowModel? _standaloneRow;
    private bool _isSelectionMode;
    private string _selectAllLabel = "Select All";
    private string _selectionCountLabel = "0 of 0 selected";
    private string _deleteSelectedLabel = "🗑 Delete (0)";
    private Visibility _deleteSelectedVisibility = Visibility.Collapsed;

    public string MediaId { get; init; } = string.Empty;
    public string MediaTitle { get; init; } = string.Empty;
    public string? PosterUrl { get; init; }
    public ObservableCollection<DownloadEpisodeRowModel> Episodes { get; } = new();

    public bool IsStandalone
    {
        get => _isStandalone;
        set
        {
            if (!SetField(ref _isStandalone, value)) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StandaloneVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SeriesVisibility)));
        }
    }

    public Visibility StandaloneVisibility => IsStandalone ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SeriesVisibility => IsStandalone ? Visibility.Collapsed : Visibility.Visible;
    public DownloadEpisodeRowModel? StandaloneRow { get => _standaloneRow; set => SetField(ref _standaloneRow, value); }

    public string SummaryLabel { get => _summaryLabel; set => SetField(ref _summaryLabel, value); }
    public Brush SummaryBrush { get => _summaryBrush; set => SetField(ref _summaryBrush, value); }
    public Visibility PlayVisibility { get => _playVisibility; set => SetField(ref _playVisibility, value); }
    public string DrawerHeaderLabel => $"Episodes ({Episodes.Count})";

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetField(ref _isExpanded, value)) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExpandGlyph)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EpisodesVisibility)));
        }
    }

    public string ExpandGlyph => IsExpanded ? "▾" : "▸";
    public Visibility EpisodesVisibility => IsExpanded ? Visibility.Visible : Visibility.Collapsed;

    public bool IsSelectionMode
    {
        get => _isSelectionMode;
        set
        {
            if (!SetField(ref _isSelectionMode, value)) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectionOnVisibility)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectionOffVisibility)));
        }
    }

    public Visibility SelectionOnVisibility => IsSelectionMode ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SelectionOffVisibility => IsSelectionMode ? Visibility.Collapsed : Visibility.Visible;
    public string SelectAllLabel { get => _selectAllLabel; set => SetField(ref _selectAllLabel, value); }
    public string SelectionCountLabel { get => _selectionCountLabel; set => SetField(ref _selectionCountLabel, value); }
    public string DeleteSelectedLabel { get => _deleteSelectedLabel; set => SetField(ref _deleteSelectedLabel, value); }
    public Visibility DeleteSelectedVisibility { get => _deleteSelectedVisibility; set => SetField(ref _deleteSelectedVisibility, value); }

    public void RefreshSelectionState()
    {
        int total = Episodes.Count;
        int selected = Episodes.Count(e => e.IsSelected);
        bool allSel = total > 0 && selected == total;
        SelectAllLabel = allSel ? "Deselect All" : "Select All";
        SelectionCountLabel = $"{selected} of {total} selected";
        DeleteSelectedLabel = $"🗑 Delete ({selected})";
        DeleteSelectedVisibility = selected > 0 ? Visibility.Visible : Visibility.Collapsed;
        var checkVis = IsSelectionMode ? Visibility.Visible : Visibility.Collapsed;
        foreach (var ep in Episodes)
            ep.SelectionCheckVisibility = checkVis;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DrawerHeaderLabel)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        return true;
    }
}

public sealed record DownloadAutocompleteChip(string Label, Brush Bg, Brush Fg, Brush Border);

public sealed partial class DownloadsPage : Page
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _pulseTimer;
    private readonly ObservableCollection<DownloadShowGroupModel> _groups = new();
    private readonly Dictionary<string, bool> _expandedStates = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _currentAutoSuggestions = new();
    private int _activeAutoIndex = -1;
    private string _lastStructureSig = string.Empty;
    private string _activeFilter = "ALL";
    private string _sortMode = "ACTIVE";
    private double _pulsePhase;

    private static readonly Brush GreenBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 134, 239, 172));
    private static readonly Brush BlueBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 147, 197, 253));
    private static readonly Brush AmberBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 253, 224, 71));
    private static readonly Brush RedBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 252, 165, 165));
    private static readonly Brush ActiveFilterBg = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20));
    private static readonly Brush InactiveFilterBg = new SolidColorBrush(ColorHelper.FromArgb(0, 0, 0, 0));
    private static readonly Brush ActiveFilterFg = new SolidColorBrush(Colors.White);
    private static readonly Brush InactiveFilterFg = new SolidColorBrush(ColorHelper.FromArgb(200, 255, 255, 255));
    private static readonly Brush FlyoutSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(38, 229, 9, 20));
    private static readonly Brush FlyoutHeaderFg = new SolidColorBrush(ColorHelper.FromArgb(140, 255, 255, 255));
    private static readonly Brush FlyoutSubFg = new SolidColorBrush(ColorHelper.FromArgb(150, 255, 255, 255));
    private static readonly Brush FlyoutDividerBrush = new SolidColorBrush(ColorHelper.FromArgb(24, 255, 255, 255));
    private static readonly Brush FlyoutCheckFg = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20));
    private static readonly Brush AutoNormalBg = new SolidColorBrush(ColorHelper.FromArgb(255, 24, 26, 38));
    private static readonly Brush AutoSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(44, 229, 9, 20));
    private static readonly Brush AutoNormalBorder = new SolidColorBrush(ColorHelper.FromArgb(32, 255, 255, 255));
    private static readonly Brush AutoSelectedBorder = new SolidColorBrush(ColorHelper.FromArgb(160, 229, 9, 20));
    private static readonly Brush AutoSelectedFg = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 138, 145));

    public DownloadsPage()
    {
        InitializeComponent();
        GroupsControl.ItemsSource = _groups;
        Loaded += (_, _) =>
        {
            ApplyResponsiveLayout(ActualWidth);
            if (_pulseTimer is { IsRunning: false }) _pulseTimer.Start();
            if (IsLoaded) RefreshAll();
        };
        Unloaded += (_, _) => _pulseTimer?.Stop();
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        KeyDown += OnPageKeyDown;
        _pulseTimer = DispatcherQueue.CreateTimer();
        _pulseTimer.Interval = TimeSpan.FromMilliseconds(50);
        _pulseTimer.Tick += (_, _) =>
        {
            _pulsePhase = (_pulsePhase + 0.22) % (Math.PI * 2);
            ActivePulseDot.Opacity = 0.2 + 0.8 * (0.5 + 0.5 * Math.Sin(_pulsePhase));
        };
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;
        bool narrow = width < 720;
        StickyTopBar.Padding = narrow ? new Thickness(14, 10, 14, 10) : new Thickness(28, 14, 28, 14);
        MainScrollViewer.Padding = narrow ? new Thickness(14, 14, 14, 28) : new Thickness(28, 20, 28, 40);

        bool stackBento = width < 980;
        BentoDashboardGrid.RowDefinitions.Clear();
        if (stackBento)
        {
            BentoLeftCol.Width = new GridLength(1, GridUnitType.Star);
            BentoRightCol.Width = new GridLength(0);
            BentoDashboardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            BentoDashboardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(BentoRightPanel, 1);
            Grid.SetColumn(BentoRightPanel, 0);
            Grid.SetColumnSpan(BentoRightPanel, 2);
        }
        else
        {
            BentoLeftCol.Width = new GridLength(7, GridUnitType.Star);
            BentoRightCol.Width = new GridLength(5, GridUnitType.Star);
            Grid.SetRow(BentoRightPanel, 0);
            Grid.SetColumn(BentoRightPanel, 1);
            Grid.SetColumnSpan(BentoRightPanel, 1);
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AppServices.Current.Downloads.DownloadsUpdated += OnDownloadsChanged;
        AppServices.Current.StorageAndPrefs.DownloadPolicyChanged += OnDownloadsChanged;
        AppServices.Current.WatchHistory.HistoryUpdated += OnDownloadsChanged;
        AppServices.Current.Notifications.InboxUpdated += OnNotificationsUpdated;
        AppServices.Current.Downloads.VerifyLocalFiles();
        _pulseTimer.Start();
        PopulateDriveFlyout();
        PopulatePolicyFlyouts();
        UpdateNotificationBadge();
        UpdateFilterButtonStyles();
        RefreshAll();
    }

    public void RefreshOnShellReturn()
    {
        if (!IsLoaded) return;
        UpdateNotificationBadge();
        UpdateFilterButtonStyles();
        RefreshAll();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _pulseTimer.Stop();
        AppServices.Current.Downloads.DownloadsUpdated -= OnDownloadsChanged;
        AppServices.Current.StorageAndPrefs.DownloadPolicyChanged -= OnDownloadsChanged;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnDownloadsChanged;
        AppServices.Current.Notifications.InboxUpdated -= OnNotificationsUpdated;
    }

    private void OnDownloadsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (IsLoaded) RefreshAll();
    });
    private void OnNotificationsUpdated() => DispatcherQueue.TryEnqueue(UpdateNotificationBadge);
    private void OnDriveFlyoutOpening(object sender, object e) => PopulateDriveFlyout();
    private void OnPolicyFlyoutOpening(object sender, object e) => PopulatePolicyFlyouts();

    private void UpdateNotificationBadge()
    {
        int unread = AppServices.Current.Notifications.UnreadCount;
        NotificationBadgePill.Visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationBadgeText.Text = unread > 9 ? "9+" : unread.ToString();
    }

    private void PopulateDriveFlyout()
    {
        DrivePickerPanel.Children.Clear();
        AddFlyoutHeader(DrivePickerPanel, "SELECT DOWNLOAD LOCATION");
        AddFlyoutDivider(DrivePickerPanel);

        var currentDir = AppServices.Current.StorageAndPrefs.DownloadDirectory;
        var drives = StorageAndPrefsService.ListAvailableDrives();
        foreach (var d in drives)
        {
            bool isSelected = string.Equals(
                Path.GetFullPath(currentDir).TrimEnd('\\', '/'),
                Path.GetFullPath(d.SuggestedFolder).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);

            AddFlyoutOptionButton(
                DrivePickerPanel,
                title: d.DisplayLabel,
                subtitle: d.SpaceSummary,
                isSelected: isSelected,
                onClick: () =>
                {
                    AppServices.Current.StorageAndPrefs.SetDownloadDirectory(d.SuggestedFolder);
                    DrivePickerFlyout.Hide();
                    RefreshAll();
                });
        }

        AddFlyoutDivider(DrivePickerPanel);
        AddFlyoutOptionButton(
            DrivePickerPanel,
            title: "Browse Custom Folder...",
            subtitle: null,
            isSelected: false,
            accentTitle: true,
            onClick: () =>
            {
                DrivePickerFlyout.Hide();
                OnBrowseFolderClicked(this, new RoutedEventArgs());
            });
    }

    private void PopulatePolicyFlyouts()
    {
        var prefs = AppServices.Current.StorageAndPrefs;

        ResumeFlyoutPanel.Children.Clear();
        AddFlyoutHeader(ResumeFlyoutPanel, "RESUME MODE");
        AddFlyoutDivider(ResumeFlyoutPanel);
        AddFlyoutOptionButton(ResumeFlyoutPanel, "On (Network Auto)", null, prefs.AutoResumeOnNetwork, () =>
        {
            prefs.SetAutoResumeOnNetwork(true);
            ResumeFlyout.Hide();
            RefreshAll();
        });
        AddFlyoutOptionButton(ResumeFlyoutPanel, "Off (Manual Only)", null, !prefs.AutoResumeOnNetwork, () =>
        {
            prefs.SetAutoResumeOnNetwork(false);
            ResumeFlyout.Hide();
            RefreshAll();
        });

        WifiFlyoutPanel.Children.Clear();
        AddFlyoutHeader(WifiFlyoutPanel, "NETWORK POLICY");
        AddFlyoutDivider(WifiFlyoutPanel);
        AddFlyoutOptionButton(WifiFlyoutPanel, "On (LAN / Wi-Fi Only)", null, prefs.OverLanOrWifiOnly, () =>
        {
            prefs.SetOverLanOrWifiOnly(true);
            WifiFlyout.Hide();
            RefreshAll();
        });
        AddFlyoutOptionButton(WifiFlyoutPanel, "Off (Any Network)", null, !prefs.OverLanOrWifiOnly, () =>
        {
            prefs.SetOverLanOrWifiOnly(false);
            WifiFlyout.Hide();
            RefreshAll();
        });

        TtlFlyoutPanel.Children.Clear();
        AddFlyoutHeader(TtlFlyoutPanel, "RETENTION TTL");
        AddFlyoutDivider(TtlFlyoutPanel);
        var ttlOptions = new (int Days, string Label)[]
        {
            (1, "1 Day (24h · Permanent)"),
            (3, "3 Days"),
            (7, "7 Days (1 week)"),
            (14, "14 Days (2 weeks)"),
            (30, "30 Days (Recommended)"),
            (60, "60 Days"),
            (90, "90 Days"),
            (0, "Never (Keep all)")
        };
        foreach (var (days, label) in ttlOptions)
        {
            var capturedDays = days;
            AddFlyoutOptionButton(TtlFlyoutPanel, label, null, prefs.DownloadTtlDays == days, () =>
            {
                prefs.SetDownloadTtlDays(capturedDays);
                AppServices.Current.Downloads.EnforceRetentionTtl();
                TtlFlyout.Hide();
                RefreshAll();
            });
        }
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

    private void AddFlyoutOptionButton(
        StackPanel panel,
        string title,
        string? subtitle,
        bool isSelected,
        Action onClick,
        bool accentTitle = false)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        labelStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = accentTitle
                ? new SolidColorBrush(ColorHelper.FromArgb(255, 214, 195, 245))
                : ActiveFilterFg,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            labelStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = FlyoutSubFg,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        Grid.SetColumn(labelStack, 0);
        grid.Children.Add(labelStack);

        if (isSelected)
        {
            var check = new TextBlock
            {
                Text = "✓",
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = FlyoutCheckFg,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            Grid.SetColumn(check, 1);
            grid.Children.Add(check);
        }

        var btn = new Button
        {
            Style = (Style)Application.Current.Resources["ShPreserveColorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(10),
            Background = isSelected ? FlyoutSelectedBg : InactiveFilterBg,
            BorderThickness = new Thickness(0),
            Content = grid
        };
        btn.Click += (_, _) => onClick();
        panel.Children.Add(btn);
    }

    private async void OnBrowseFolderClicked(object sender, RoutedEventArgs e)
    {
        if (MainWindow.ActiveInstance is null) return;
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.ActiveInstance));

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || !IsLoaded) return;
            AppServices.Current.StorageAndPrefs.SetDownloadDirectory(folder.Path);
            _lastDriveDir = string.Empty;
            RefreshAll();
        }
        catch { }
    }

    private string _lastDriveDir = string.Empty;
    private string _cachedDriveLabel = "PC Drive";
    private long _cachedFreeBytes;
    private long _cachedTotalBytes;
    private DateTimeOffset _lastDriveQueryUtc = DateTimeOffset.MinValue;
    private int _driveQueryVersion;

    private void RefreshAll()
    {
        var prefs = AppServices.Current.StorageAndPrefs;
        var all = AppServices.Current.Downloads.GetAll();
        var completedCount = all.Count(i => i.IsCompleted);
        var downloadingList = all.Where(i => i.Status == DownloadItemStatus.Downloading).ToList();
        var queuedCount = all.Count(i => i.Status == DownloadItemStatus.Queued);
        var pausedCount = all.Count(i => i.Status is DownloadItemStatus.Paused or DownloadItemStatus.PausedWaitingNetwork);
        var failedCount = all.Count(i => i.Status == DownloadItemStatus.Failed);

        int activeCount = downloadingList.Count + queuedCount;
        ActiveStatusText.Text = activeCount > 0 ? $"Active ({activeCount})" : "Ready";
        if (activeCount > 0)
        {
            if (!_pulseTimer.IsRunning) _pulseTimer.Start();
        }
        else if (_pulseTimer.IsRunning)
        {
            _pulseTimer.Stop();
            ActivePulseDot.Opacity = 0.55;
        }

        ClearCompletedBtn.Visibility = completedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearCompletedBtn.Content = $"Clear Completed ({completedCount})";

        UpdateTransferQueueSummary(downloadingList, queuedCount, pausedCount, failedCount);

        var dir = prefs.DownloadDirectory;
        DrivePathText.Text = dir;
        var usedBytes = AppServices.Current.Downloads.GetTotalDownloadedBytes();
        UsedSizeText.Text = StorageAndPrefsService.FormatBytes(usedBytes);
        FilesCountText.Text = $"{all.Count} {(all.Count == 1 ? "file" : "files")} · {completedCount} ready";

        ApplyDriveMetrics(dir, usedBytes, _cachedDriveLabel, _cachedFreeBytes, _cachedTotalBytes);
        var nowUtc = DateTimeOffset.UtcNow;
        if (!string.Equals(dir, _lastDriveDir, StringComparison.OrdinalIgnoreCase) || (nowUtc - _lastDriveQueryUtc).TotalSeconds >= 5.0)
        {
            _lastDriveDir = dir;
            _lastDriveQueryUtc = nowUtc;
            var ver = ++_driveQueryVersion;
            _ = Task.Run(() => StorageAndPrefsService.GetDriveStats(dir)).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    var stats = t.Result;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (ver != _driveQueryVersion || !IsLoaded) return;
                        _cachedDriveLabel = stats.DriveLabel;
                        _cachedFreeBytes = stats.FreeBytes;
                        _cachedTotalBytes = stats.TotalBytes;
                        var currentUsed = AppServices.Current.Downloads.GetTotalDownloadedBytes();
                        ApplyDriveMetrics(dir, currentUsed, stats.DriveLabel, stats.FreeBytes, stats.TotalBytes);
                    });
                }
            }, TaskScheduler.Default);
        }

        AutoResumeValueText.Text = prefs.AutoResumeOnNetwork ? "On" : "Off";
        WifiOnlyValueText.Text = prefs.OverLanOrWifiOnly ? "On" : "Off";
        TtlValueText.Text = prefs.DownloadTtlDays <= 0 ? "Never" : $"{prefs.DownloadTtlDays}d";

        var q = SearchBox.Text?.Trim() ?? string.Empty;
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;
        UpdateAutocompleteSuggestions(all, q);

        var filtered = FilterItems(all, q);
        var groupedData = GroupAndSort(filtered);

        var structSig = string.Join(";", groupedData.Select(g =>
            $"{g.MediaId}:{string.Join(",", g.Items.Select(x => x.EpisodeIndex))}"));

        if (!string.Equals(_lastStructureSig, structSig, StringComparison.Ordinal))
        {
            _lastStructureSig = structSig;
            var existingByMedia = _groups.ToDictionary(g => g.MediaId, StringComparer.OrdinalIgnoreCase);
            var targetIds = groupedData.Select(g => g.MediaId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            for (int k = _groups.Count - 1; k >= 0; k--)
            {
                if (!targetIds.Contains(_groups[k].MediaId))
                    _groups.RemoveAt(k);
            }

            for (int gIdx = 0; gIdx < groupedData.Count; gIdx++)
            {
                var (mediaId, items) = groupedData[gIdx];
                var first = items[0];
                bool standalone = items.Count == 1;

                if (existingByMedia.TryGetValue(mediaId, out var grp))
                {
                    int curIdx = _groups.IndexOf(grp);
                    if (curIdx >= 0 && curIdx != gIdx)
                        _groups.Move(curIdx, gIdx);

                    grp.IsStandalone = standalone;
                    var existingRows = grp.Episodes.ToDictionary(e => e.EpisodeIndex);
                    var targetEpIds = items.Select(x => x.EpisodeIndex).ToHashSet();
                    for (int r = grp.Episodes.Count - 1; r >= 0; r--)
                    {
                        if (!targetEpIds.Contains(grp.Episodes[r].EpisodeIndex))
                            grp.Episodes.RemoveAt(r);
                    }
                    for (int rIdx = 0; rIdx < items.Count; rIdx++)
                    {
                        var item = items[rIdx];
                        if (existingRows.TryGetValue(item.EpisodeIndex, out var row))
                        {
                            int curRowIdx = grp.Episodes.IndexOf(row);
                            if (curRowIdx >= 0 && curRowIdx != rIdx)
                                grp.Episodes.Move(curRowIdx, rIdx);
                            UpdateEpisodeRowInPlace(row, item, prefs.DownloadTtlDays);
                        }
                        else
                        {
                            var newRow = new DownloadEpisodeRowModel
                            {
                                KeyToken = $"{item.MediaId}||{item.EpisodeIndex}",
                                MediaId = item.MediaId,
                                EpisodeIndex = item.EpisodeIndex,
                                EpisodeBadge = standalone ? "SINGLE" : $"EP {item.EpisodeNumber}",
                                EpisodeTitle = item.EpisodeTitle
                            };
                            UpdateEpisodeRowInPlace(newRow, item, prefs.DownloadTtlDays);
                            grp.Episodes.Insert(rIdx, newRow);
                        }
                    }
                    grp.StandaloneRow = standalone && grp.Episodes.Count > 0 ? grp.Episodes[0] : null;
                    UpdateGroupHeaderInPlace(grp, items);
                    grp.RefreshSelectionState();
                }
                else
                {
                    grp = new DownloadShowGroupModel
                    {
                        MediaId = first.MediaId,
                        MediaTitle = first.MediaTitle,
                        PosterUrl = Uri.TryCreate(first.PosterUrl, UriKind.Absolute, out _) ? first.PosterUrl : null,
                        IsExpanded = _expandedStates.GetValueOrDefault(first.MediaId, false),
                        IsStandalone = standalone
                    };
                    foreach (var item in items)
                    {
                        var row = new DownloadEpisodeRowModel
                        {
                            KeyToken = $"{item.MediaId}||{item.EpisodeIndex}",
                            MediaId = item.MediaId,
                            EpisodeIndex = item.EpisodeIndex,
                            EpisodeBadge = standalone ? "SINGLE" : $"EP {item.EpisodeNumber}",
                            EpisodeTitle = item.EpisodeTitle
                        };
                        UpdateEpisodeRowInPlace(row, item, prefs.DownloadTtlDays);
                        grp.Episodes.Add(row);
                    }
                    grp.StandaloneRow = standalone ? grp.Episodes[0] : null;
                    UpdateGroupHeaderInPlace(grp, items);
                    grp.RefreshSelectionState();
                    _groups.Insert(gIdx, grp);
                }
            }
        }
        else
        {
            for (int gIdx = 0; gIdx < groupedData.Count && gIdx < _groups.Count; gIdx++)
            {
                var items = groupedData[gIdx].Items;
                var grp = _groups[gIdx];
                grp.IsStandalone = items.Count == 1;
                grp.StandaloneRow = grp.IsStandalone && grp.Episodes.Count > 0 ? grp.Episodes[0] : null;
                UpdateGroupHeaderInPlace(grp, items);
                for (int rIdx = 0; rIdx < items.Count && rIdx < grp.Episodes.Count; rIdx++)
                    UpdateEpisodeRowInPlace(grp.Episodes[rIdx], items[rIdx], prefs.DownloadTtlDays);
            }
        }

        UpdateEmptyState(all.Count, q);
    }

    private void UpdateTransferQueueSummary(
        List<DownloadedItem> downloading,
        int queuedCount,
        int pausedCount,
        int failedCount)
    {
        var parts = new List<string>();
        if (downloading.Count > 0)
        {
            double totalSpeed = downloading.Sum(d => Math.Max(0.0, d.SpeedBytesPerSec));
            long remainingBytes = downloading.Sum(d => Math.Max(0L, d.TotalBytes - d.BytesDownloaded));
            string speedStr = $"{totalSpeed / (1024.0 * 1024.0):F1} MB/s";
            string etaStr = totalSpeed > 1024.0 && remainingBytes > 0
                ? $" · {FormatEta((long)(remainingBytes / totalSpeed))} left"
                : string.Empty;
            parts.Add($"{downloading.Count} downloading ({speedStr}{etaStr})");
        }
        if (queuedCount > 0) parts.Add($"{queuedCount} queued");
        if (pausedCount > 0) parts.Add($"{pausedCount} paused");
        if (failedCount > 0) parts.Add($"{failedCount} failed");

        QueueSummaryText.Text = parts.Count > 0
            ? string.Join(" · ", parts)
            : "Transfer queue idle · All downloads ready";

        PauseAllBtn.Visibility = (downloading.Count + queuedCount) > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResumeAllBtn.Visibility = (pausedCount + failedCount) > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResumeAllBtn.Content = failedCount > 0 && pausedCount == 0 ? "↻ Retry Failed" : "▶ Resume All";
    }

    private List<DownloadedItem> FilterItems(IReadOnlyList<DownloadedItem> all, string q)
    {
        IEnumerable<DownloadedItem> seq = all;
        if (!string.IsNullOrEmpty(q))
        {
            seq = seq.Where(i =>
                i.MediaTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.EpisodeTitle.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        seq = _activeFilter switch
        {
            "ACTIVE" => seq.Where(i => i.Status is DownloadItemStatus.Downloading or DownloadItemStatus.Queued
                or DownloadItemStatus.Paused or DownloadItemStatus.PausedWaitingNetwork or DownloadItemStatus.Failed),
            "READY" => seq.Where(i => i.IsCompleted),
            "UNWATCHED" => seq.Where(i => !AppServices.Current.WatchHistory.IsEpisodeWatched(i.MediaId, i.EpisodeIndex)),
            _ => seq
        };

        return seq.ToList();
    }

    private List<(string MediaId, List<DownloadedItem> Items)> GroupAndSort(List<DownloadedItem> filtered)
    {
        var grouped = filtered
            .GroupBy(i => i.MediaId, StringComparer.OrdinalIgnoreCase)
            .Select(g => (MediaId: g.Key, Items: g.OrderBy(i => i.EpisodeIndex).ToList()));

        grouped = _sortMode switch
        {
            "SIZE" => grouped.OrderByDescending(g => g.Items.Sum(x => Math.Max(x.TotalBytes, x.BytesDownloaded))),
            "TITLE" => grouped.OrderBy(g => g.Items[0].MediaTitle, StringComparer.OrdinalIgnoreCase),
            _ => grouped.OrderByDescending(g => g.Items.Any(x =>
                    x.Status is DownloadItemStatus.Downloading or DownloadItemStatus.Queued or DownloadItemStatus.Failed))
                .ThenByDescending(g => g.Items.Max(x => x.CreatedAtUtcMs))
        };

        return grouped.ToList();
    }

    private void UpdateEmptyState(int totalCount, string q)
    {
        bool isEmpty = _groups.Count == 0;
        EmptyStateCard.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        if (!isEmpty) return;

        bool filteredOut = totalCount > 0 && (!string.IsNullOrEmpty(q) || _activeFilter != "ALL");
        EmptyTitleText.Text = filteredOut ? "No matching downloads" : "No offline downloads yet";
        EmptySubtitleText.Text = filteredOut
            ? (!string.IsNullOrEmpty(q)
                ? $"No offline movies or episodes match \"{q}\"."
                : "No downloaded items match the selected filter.")
            : "Download any movie or series episode from its Details page to watch offline on any PC drive.";
        EmptyActionBtn.Content = filteredOut ? "Reset Search & Filters" : "→  Find something to download";
        EmptyActionBtn.Tag = filteredOut ? "CLEAR_FILTERS" : "EXPLORE";
    }

    private static void UpdateGroupHeaderInPlace(DownloadShowGroupModel grp, List<DownloadedItem> items)
    {
        var completed = items.Count(i => i.IsCompleted);
        var downloading = items.Count(i => i.Status == DownloadItemStatus.Downloading || i.Status == DownloadItemStatus.Queued);
        var failed = items.Count(i => i.Status == DownloadItemStatus.Failed);
        var watched = items.Count(i => AppServices.Current.WatchHistory.IsEpisodeWatched(i.MediaId, i.EpisodeIndex));
        var totalMb = items.Sum(i => i.FileSizeMb);

        if (downloading > 0)
        {
            grp.SummaryLabel = $"{items.Count} Episodes · {totalMb:F1} MB · {downloading} Downloading ({completed}/{items.Count} ready)";
            grp.SummaryBrush = AmberBrush;
        }
        else if (failed > 0)
        {
            grp.SummaryLabel = $"{items.Count} Episodes · {totalMb:F1} MB · {failed} interrupted ({completed}/{items.Count} ready)";
            grp.SummaryBrush = RedBrush;
        }
        else if (completed == items.Count)
        {
            string watchSuffix = watched == items.Count ? " · All Watched ✓" : (watched > 0 ? $" · {watched}/{items.Count} Watched" : string.Empty);
            grp.SummaryLabel = $"{items.Count} Episodes · {totalMb:F1} MB · All Offline Ready ✓{watchSuffix}";
            grp.SummaryBrush = GreenBrush;
        }
        else
        {
            string watchSuffix = watched > 0 ? $" · {watched}/{items.Count} Watched" : string.Empty;
            grp.SummaryLabel = $"{items.Count} Episodes · {totalMb:F1} MB · {completed}/{items.Count} Ready{watchSuffix}";
            grp.SummaryBrush = AmberBrush;
        }

        grp.PlayVisibility = completed > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void UpdateEpisodeRowInPlace(DownloadEpisodeRowModel row, DownloadedItem item, int ttlDays)
    {
        var pct = item.ProgressPercent;
        var dlMb = item.BytesDownloaded / (1024.0 * 1024.0);
        var totMb = item.TotalBytes / (1024.0 * 1024.0);
        var speedBytes = Math.Max(0.0, item.SpeedBytesPerSec);
        var speedMb = speedBytes / (1024.0 * 1024.0);

        string etaSuffix = string.Empty;
        if (item.Status == DownloadItemStatus.Downloading && speedBytes > 1024.0 && item.TotalBytes > item.BytesDownloaded)
        {
            var secs = (long)((item.TotalBytes - item.BytesDownloaded) / speedBytes);
            etaSuffix = $" · ~{FormatEta(secs)} left";
        }

        var (detail, color) = item.Status switch
        {
            DownloadItemStatus.Completed => ($"✓ Ready Offline · {totMb:F1} MB", GreenBrush),
            DownloadItemStatus.Downloading => ($"Downloading {pct:F0}% ({dlMb:F1} / {(totMb > 0 ? $"{totMb:F1} MB" : "...")}) · {speedMb:F1} MB/s{etaSuffix}", BlueBrush),
            DownloadItemStatus.Queued => ($"In Queue · {dlMb:F1} MB buffered", BlueBrush),
            DownloadItemStatus.Paused => ($"Paused at {pct:F0}% ({dlMb:F1} MB)", AmberBrush),
            DownloadItemStatus.PausedWaitingNetwork => (string.IsNullOrWhiteSpace(item.LastError) ? $"Waiting for LAN / Wi-Fi ({pct:F0}%)" : $"{item.LastError} ({pct:F0}%)", AmberBrush),
            DownloadItemStatus.Failed => ($"Interrupted: {item.LastError}", RedBrush),
            _ => ("Pending", BlueBrush)
        };

        var canPlay = item.IsCompleted;
        var canPause = item.Status == DownloadItemStatus.Downloading || item.Status == DownloadItemStatus.Queued;
        var canResume = !canPlay && !canPause;

        row.StatusDetail = detail;
        row.StatusColor = color;
        row.ProgressPercent = pct;
        row.ProgressBarVisibility = canPlay ? Visibility.Collapsed : Visibility.Visible;
        row.PlayVisibility = canPlay ? Visibility.Visible : Visibility.Collapsed;
        row.PauseVisibility = canPause ? Visibility.Visible : Visibility.Collapsed;
        row.ResumeVisibility = canResume ? Visibility.Visible : Visibility.Collapsed;
        row.ResumeLabel = item.Status == DownloadItemStatus.Failed ? "↻ Retry" : "▶ Resume";

        bool watched = AppServices.Current.WatchHistory.IsEpisodeWatched(item.MediaId, item.EpisodeIndex);
        row.WatchedVisibility = watched ? Visibility.Visible : Visibility.Collapsed;
        row.WatchToggleLabel = watched ? "Watched ✓" : "Mark Watched";

        if (canPlay && ttlDays > 0 && item.CompletedAtUtcMs > 0)
        {
            var expiresAt = DateTimeOffset.FromUnixTimeMilliseconds(item.CompletedAtUtcMs).AddDays(ttlDays);
            var daysLeft = Math.Max(0, (int)Math.Ceiling((expiresAt - DateTimeOffset.UtcNow).TotalDays));
            row.TtlLabel = daysLeft <= 1 ? "Expires < 1d" : $"Expires in {daysLeft}d";
            row.TtlVisibility = Visibility.Visible;
        }
        else
        {
            row.TtlLabel = string.Empty;
            row.TtlVisibility = Visibility.Collapsed;
        }
    }

    private static string FormatEta(long totalSeconds)
    {
        if (totalSeconds < 60) return $"{Math.Max(1, totalSeconds)}s";
        if (totalSeconds < 3600) return $"{totalSeconds / 60}m {totalSeconds % 60}s";
        return $"{totalSeconds / 3600}h {(totalSeconds % 3600) / 60}m";
    }

    private void UpdateFilterButtonStyles()
    {
        SetFilterBtnStyle(FltAllBtn, _activeFilter == "ALL");
        SetFilterBtnStyle(FltActiveBtn, _activeFilter == "ACTIVE");
        SetFilterBtnStyle(FltReadyBtn, _activeFilter == "READY");
        SetFilterBtnStyle(FltUnwatchedBtn, _activeFilter == "UNWATCHED");
    }

    private static void SetFilterBtnStyle(Button btn, bool active)
    {
        btn.Background = active ? ActiveFilterBg : InactiveFilterBg;
        btn.Foreground = active ? ActiveFilterFg : InactiveFilterFg;
        btn.FontWeight = active ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold;
    }

    private void OnFilterClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _activeFilter = tag;
            UpdateFilterButtonStyles();
            RefreshAll();
        }
    }

    private void OnSortCycleClicked(object sender, RoutedEventArgs e)
    {
        _sortMode = _sortMode switch
        {
            "ACTIVE" => "SIZE",
            "SIZE" => "TITLE",
            _ => "ACTIVE"
        };
        SortLabelText.Text = _sortMode switch
        {
            "SIZE" => "Sort: Largest First",
            "TITLE" => "Sort: Title A-Z",
            _ => "Sort: Active First"
        };
        RefreshAll();
    }

    private void OnToggleGroupExpandClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId)
        {
            var grp = _groups.FirstOrDefault(g => g.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
            if (grp is null) return;
            grp.IsExpanded = !grp.IsExpanded;
            _expandedStates[mediaId] = grp.IsExpanded;
            if (!grp.IsExpanded && grp.IsSelectionMode)
            {
                grp.IsSelectionMode = false;
                foreach (var ep in grp.Episodes) ep.IsSelected = false;
                grp.RefreshSelectionState();
            }
        }
    }

    private void OnEnterSelectionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId)
        {
            var grp = _groups.FirstOrDefault(g => g.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
            if (grp is null) return;
            grp.IsSelectionMode = true;
            foreach (var ep in grp.Episodes) ep.IsSelected = false;
            grp.RefreshSelectionState();
        }
    }

    private void OnExitSelectionClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId)
        {
            var grp = _groups.FirstOrDefault(g => g.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
            if (grp is null) return;
            grp.IsSelectionMode = false;
            foreach (var ep in grp.Episodes) ep.IsSelected = false;
            grp.RefreshSelectionState();
        }
    }

    private void OnToggleSelectAllClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId)
        {
            var grp = _groups.FirstOrDefault(g => g.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
            if (grp is null) return;
            bool selectAll = grp.Episodes.Any(ep => !ep.IsSelected);
            foreach (var ep in grp.Episodes) ep.IsSelected = selectAll;
            grp.RefreshSelectionState();
        }
    }

    private void OnEpisodeSelectChanged(object sender, RoutedEventArgs e)
    {
        if (!TryParseToken(sender, out var mediaId, out _)) return;
        var grp = _groups.FirstOrDefault(g => g.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
        grp?.RefreshSelectionState();
    }

    private async void OnDeleteSelectedClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string mediaId) return;
        var grp = _groups.FirstOrDefault(g => g.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
        if (grp is null) return;
        var selectedIndices = grp.Episodes.Where(ep => ep.IsSelected).Select(ep => ep.EpisodeIndex).ToList();
        if (selectedIndices.Count == 0) return;

        if (!await ConfirmPermanentDeleteAsync(
                $"Delete {selectedIndices.Count} selected downloads?",
                $"Are you sure you want to permanently delete {selectedIndices.Count} episodes from \"{grp.MediaTitle}\"? They will be erased directly from disk (never placed in the Recycle Bin)."))
            return;

        await Task.Run(() => AppServices.Current.Downloads.DeleteBatchPermanently(mediaId, selectedIndices));
    }

    private void ApplyDriveMetrics(string dir, long usedBytes, string driveLabel, long freeBytes, long totalBytes)
    {
        DriveLabelText.Text = driveLabel;
        var freeGb = freeBytes / (1024.0 * 1024.0 * 1024.0);
        var totalGb = totalBytes / (1024.0 * 1024.0 * 1024.0);
        DriveUsageBar.Value = (totalBytes > 0 && usedBytes > 0)
            ? Math.Clamp((double)usedBytes / totalBytes * 100.0, 1.5, 100.0)
            : 0.0;
        DriveFreeText.Text = totalBytes > 0
            ? $"{freeGb:F1} GB free of {totalGb:F1} GB on {driveLabel}"
            : "Custom storage path active";
    }

    private void OnToggleWatchedClicked(object sender, RoutedEventArgs e)
    {
        if (!TryParseToken(sender, out var mediaId, out var epIndex)) return;
        bool currentlyWatched = AppServices.Current.WatchHistory.IsEpisodeWatched(mediaId, epIndex);
        var catalogMatch = AppServices.Current.Catalog.Items
            .FirstOrDefault(i => i.Id.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
        AppServices.Current.WatchHistory.MarkEpisodeWatched(mediaId, epIndex, !currentlyWatched, catalogMatch);
        RefreshAll();
    }

    private void OnRevealFileClicked(object sender, RoutedEventArgs e)
    {
        if (!TryParseToken(sender, out var mediaId, out var epIndex)) return;
        var item = AppServices.Current.Downloads.GetItem(mediaId, epIndex);
        if (item is null || string.IsNullOrWhiteSpace(item.LocalFilePath)) return;

        if (File.Exists(item.LocalFilePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{item.LocalFilePath}\"",
                UseShellExecute = true
            });
        }
        else
        {
            var dir = Path.GetDirectoryName(item.LocalFilePath) ?? AppServices.Current.StorageAndPrefs.DownloadDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        }
    }

    private void OnPauseAllClicked(object sender, RoutedEventArgs e) => AppServices.Current.Downloads.PauseAll();
    private void OnResumeAllClicked(object sender, RoutedEventArgs e) => AppServices.Current.Downloads.ResumeAll();

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var focused = XamlRoot is not null ? FocusManager.GetFocusedElement(XamlRoot) : null;
        bool inTextBox = focused is TextBox or PasswordBox;
        if (!inTextBox && e.Key == (global::Windows.System.VirtualKey)191) // '/' key focuses search bar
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
        if (sender is Button btn && btn.Tag is string label)
        {
            _activeAutoIndex = -1;
            SearchBox.Text = label;
            SearchBox.SelectionStart = label.Length;
            SearchBox.Focus(FocusState.Programmatic);
        }
    }

    private void UpdateAutocompleteSuggestions(IReadOnlyList<DownloadedItem> all, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || all.Count == 0)
        {
            _currentAutoSuggestions.Clear();
            _activeAutoIndex = -1;
            AutocompleteScroll.Visibility = Visibility.Collapsed;
            return;
        }

        var candidates = all
            .SelectMany(i => new[] { i.MediaTitle, i.EpisodeTitle })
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
                return new DownloadAutocompleteChip(
                    label,
                    active ? AutoSelectedBg : AutoNormalBg,
                    active ? AutoSelectedFg : InactiveFilterFg,
                    active ? AutoSelectedBorder : AutoNormalBorder);
            })
            .ToList();
        AutocompleteScroll.Visibility = Visibility.Visible;
    }

    private void OnOpenNotificationsClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("notifications");

    private void OnOpenHomeClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("home");

    private void OnOpenSearchClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("search");

    private void OnOpenMyListClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("mylist");

    private void OnOpenStorageClicked(object sender, RoutedEventArgs e) =>
        MainWindow.ActiveInstance?.NavigateToShellSection("storage");

    private void OnOpenFolderClicked(object sender, RoutedEventArgs e)
    {
        var dir = AppServices.Current.StorageAndPrefs.DownloadDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private async void OnClearCompletedClicked(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmPermanentDeleteAsync("Clear all completed downloads permanently?", "All completed downloaded files will be permanently erased from disk without moving to the Recycle Bin."))
            return;
        await Task.Run(() => AppServices.Current.Downloads.ClearCompletedPermanently());
        if (IsLoaded) RefreshAll();
    }

    private void OnPlayGroupClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string mediaId)
            _ = LaunchOfflinePlaylistAsync(mediaId, null);
    }

    private void OnPlayEpisodeClicked(object sender, RoutedEventArgs e)
    {
        if (TryParseToken(sender, out var mediaId, out var epIndex))
            _ = LaunchOfflinePlaylistAsync(mediaId, epIndex);
    }

    private async Task LaunchOfflinePlaylistAsync(string mediaId, int? startEpIndex)
    {
        var completed = await Task.Run(() =>
        {
            AppServices.Current.Downloads.VerifyLocalFiles();
            return AppServices.Current.Downloads.GetAll()
                .Where(d => d.MediaId.Equals(mediaId, StringComparison.OrdinalIgnoreCase) &&
                            d.IsCompleted &&
                            !string.IsNullOrWhiteSpace(d.LocalFilePath) &&
                            File.Exists(d.LocalFilePath))
                .OrderBy(d => d.EpisodeIndex)
                .ToList();
        });
        if (!IsLoaded) return;
        if (completed.Count == 0)
        {
            RefreshAll();
            return;
        }

        var first = completed[0];
        var catalogMatch = AppServices.Current.Catalog.Items
            .FirstOrDefault(i => i.Id.Equals(mediaId, StringComparison.OrdinalIgnoreCase));
        var normSource = catalogMatch is not null
            ? EpisodeOrderingService.NormalizeAndSort(catalogMatch.Episodes)
            : null;

        var playlist = completed.Select(c =>
        {
            var origEp = (normSource is not null && c.EpisodeIndex >= 0 && c.EpisodeIndex < normSource.Count)
                ? normSource[c.EpisodeIndex]
                : null;
            return new Episode
            {
                EpisodeNumber = c.EpisodeNumber,
                SeasonNumber = origEp?.SeasonNumber ?? 1,
                ArcName = origEp?.ArcName ?? string.Empty,
                Title = c.EpisodeTitle,
                DurationMs = origEp?.DurationMs ?? 0,
                ThumbnailUrl = origEp?.ThumbnailUrl ?? string.Empty,
                StreamUrl = c.LocalFilePath
            };
        }).ToList();

        var offlineMedia = new MediaItem
        {
            Id = first.MediaId,
            Title = catalogMatch?.Title ?? first.MediaTitle,
            Category = catalogMatch?.Category ?? "SERIES",
            Type = catalogMatch?.Type ?? (playlist.Count <= 1 ? "MOVIE" : "SERIES"),
            PosterUrl = catalogMatch?.PosterUrl ?? first.PosterUrl,
            BannerUrl = catalogMatch?.BannerUrl ?? string.Empty,
            ReleaseYear = catalogMatch?.ReleaseYear ?? string.Empty,
            Rating = catalogMatch?.Rating ?? string.Empty,
            Episodes = playlist
        };

        int targetIdx = startEpIndex.HasValue
            ? Math.Max(0, completed.FindIndex(c => c.EpisodeIndex == startEpIndex.Value))
            : 0;

        MainWindow.ActiveInstance?.OpenPlayer(offlineMedia, targetIdx);
    }

    private void OnPauseEpisodeClicked(object sender, RoutedEventArgs e)
    {
        if (TryParseToken(sender, out var mediaId, out var epIndex))
            AppServices.Current.Downloads.PauseDownload(mediaId, epIndex);
    }

    private void OnResumeEpisodeClicked(object sender, RoutedEventArgs e)
    {
        if (TryParseToken(sender, out var mediaId, out var epIndex))
            AppServices.Current.Downloads.ResumeDownload(mediaId, epIndex);
    }

    private async void OnDeleteEpisodeClicked(object sender, RoutedEventArgs e)
    {
        if (!TryParseToken(sender, out var mediaId, out var epIndex)) return;
        if (!await ConfirmPermanentDeleteAsync("Delete download permanently?", "This file and any partial download data will be permanently erased from disk (never placed in the Recycle Bin)."))
            return;
        await Task.Run(() => AppServices.Current.Downloads.DeleteDownloadPermanently(mediaId, epIndex));
    }

    private async void OnDeleteGroupClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string mediaId) return;
        if (!await ConfirmPermanentDeleteAsync("Delete show downloads permanently?", "All downloaded episodes for this title will be permanently erased from disk without moving to the Recycle Bin."))
            return;
        await Task.Run(() => AppServices.Current.Downloads.DeleteSeriesPermanently(mediaId));
    }

    private async Task<bool> ConfirmPermanentDeleteAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = "Delete Permanently",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ElementTheme.Dark
        };
        return await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dialog) == ContentDialogResult.Primary;
    }

    private static bool TryParseToken(object sender, out string mediaId, out int episodeIndex)
    {
        mediaId = string.Empty;
        episodeIndex = 0;
        if (sender is not FrameworkElement fe || fe.Tag is not string token) return false;
        var sep = token.LastIndexOf("||", StringComparison.Ordinal);
        if (sep <= 0) return false;
        mediaId = token[..sep];
        return int.TryParse(token[(sep + 2)..], out episodeIndex);
    }

    private void OnEmptyActionClicked(object sender, RoutedEventArgs e)
    {
        if (EmptyActionBtn.Tag?.ToString() == "CLEAR_FILTERS")
        {
            _activeFilter = "ALL";
            UpdateFilterButtonStyles();
            SearchBox.Text = string.Empty;
            RefreshAll();
        }
        else
        {
            MainWindow.ActiveInstance?.NavigateToShellSection("search");
        }
    }
}
