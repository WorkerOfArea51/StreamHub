using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.UI.Theme;
using Windows.Storage.Pickers;
using Windows.UI.Text;
using WinRT.Interop;

namespace StreamHub.Windows.UI.Pages;

public sealed record ThemeSwatchModel(
    string Key,
    string Label,
    Brush SwatchBrush,
    Brush RingBrush,
    Thickness RingThickness,
    Brush CheckBrush,
    Visibility CheckVisibility,
    Brush LabelBrush,
    FontWeight LabelWeight,
    Brush UnderlineBrush);

public sealed partial class SettingsPage : Page
{
    private bool _initializing = true;
    private string _activeCategory = "appearance";
    private double _previewPositionSec = 432.0; // 07:12 of 24:00
    private bool? _lastHeaderStacked;
    private bool? _lastWorkspaceStacked;
    private bool? _lastSpeedStacked;

    private static Brush ActiveAccentBrush => (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
    private static Brush OnAccentFg => (Brush)Application.Current.Resources["ShOnPrimaryBrush"];

    private static readonly Brush PillIdleBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 20, 30));
    private static readonly Brush PillIdleBorder = new SolidColorBrush(ColorHelper.FromArgb(255, 42, 42, 58));
    private static readonly Brush PillIdleFg = new SolidColorBrush(ColorHelper.FromArgb(255, 160, 166, 182));
    private static readonly Brush RailActiveBg = new SolidColorBrush(ColorHelper.FromArgb(40, 229, 9, 20));
    private static readonly Brush RailActiveBorder = new SolidColorBrush(ColorHelper.FromArgb(108, 229, 9, 20));
    private static readonly Brush RailActiveFg = new SolidColorBrush(ColorHelper.FromArgb(255, 252, 165, 165));
    private static readonly Brush RailIdleFg = new SolidColorBrush(ColorHelper.FromArgb(255, 148, 163, 184));
    private static readonly Brush MoodSelectedBg = new SolidColorBrush(ColorHelper.FromArgb(44, 229, 9, 20));
    private static readonly Brush RadioIdleStroke = new SolidColorBrush(ColorHelper.FromArgb(90, 255, 255, 255));
    private static readonly Brush TransparentBrush = new SolidColorBrush(Colors.Transparent);

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyResponsiveLayout(ActualWidth);
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        KeyDown += OnPageKeyDown;

        LivePreviewSeekbar.SeekCommitted += pos =>
        {
            _previewPositionSec = pos;
            LivePreviewSeekbar.UpdateTelemetry(_previewPositionSec, 1440.0, 540.0, isPaused: false);
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DispatcherQueue.TryEnqueue(() => ApplyResponsiveLayout(ActualWidth));
        _initializing = true;

        var prefs = AppServices.Current.StorageAndPrefs;
        RefreshThemeSwatches();

        AmoledToggle.IsOn = AppServices.Current.Theme.IsAmoledBlack;
        ShowHeroToggle.IsOn = prefs.ShowHeroCarousel;
        ShowTrendingToggle.IsOn = prefs.ShowTrendingShelf;
        ShowContinueToggle.IsOn = prefs.ShowContinueWatching;
        ShowRecentToggle.IsOn = prefs.ShowRecentlyAdded;
        ShowCategoriesToggle.IsOn = prefs.ShowCategoryShelves;
        ShowMicroGenreToggle.IsOn = prefs.ShowMicroGenreShelves;

        HwDecodeToggle.IsOn = prefs.HardwareDecodeEnabled;
        AutoPipToggle.IsOn = prefs.AutoPipEnabled;
        KeepAwakeToggle.IsOn = prefs.KeepAwakeWhenPaused;
        AutoNextToggle.IsOn = prefs.AutoPlayNextEpisode;
        ContentWarningsToggle.IsOn = prefs.ContentWarningsEnabled;
        SmartPrewarmToggle.IsOn = prefs.SmartPrewarmEnabled;
        BingePrecacheToggle.IsOn = prefs.BingePrecacheEnabled;

        AmbientToggle.IsOn = prefs.AmbientLightingEnabled;
        double pct = Math.Round(prefs.AmbientIntensity * 100.0);
        AmbientIntensitySlider.Value = pct;
        AmbientGlowPctText.Text = $"{(int)pct}%";
        AmbientDetailsPanel.Visibility = prefs.AmbientLightingEnabled ? Visibility.Visible : Visibility.Collapsed;

        DoubleClickFsToggle.IsOn = prefs.PcDoubleClickFullscreen;
        NormAudioToggle.IsOn = prefs.VolumeNormalizationEnabled;
        VolBoostToggle.IsOn = prefs.VolumeBoostEnabled;

        var hasMpv = File.Exists(Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll"));
        MpvStatusText.Text = hasMpv ? "\u25CF libmpv-2.dll D3D11 Active" : "\u25CB libmpv-2.dll missing";

        UpdateAllVisualSelectors();
        LivePreviewSeekbar.UpdateTelemetry(_previewPositionSec, 1440.0, 540.0, isPaused: false);
        LivePreviewSeekbar.SyncThemeAndStyle();

        ApplyCategoryAndSearchVisibility();
        _initializing = false;
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0) return;

        bool stackHeader = width < 820;
        if (_lastHeaderStacked != stackHeader)
        {
            _lastHeaderStacked = stackHeader;
            if (stackHeader)
            {
                HeaderRightCol.Width = new GridLength(0);
                Grid.SetColumn(SearchBoxHost, 0);
                Grid.SetColumnSpan(SearchBoxHost, 3);
                Grid.SetRow(SearchBoxHost, 1);
                SearchBoxHost.HorizontalAlignment = HorizontalAlignment.Stretch;
                SearchBoxHost.MaxWidth = double.PositiveInfinity;
            }
            else
            {
                HeaderRightCol.Width = GridLength.Auto;
                Grid.SetColumn(SearchBoxHost, 2);
                Grid.SetColumnSpan(SearchBoxHost, 1);
                Grid.SetRow(SearchBoxHost, 0);
                SearchBoxHost.HorizontalAlignment = HorizontalAlignment.Right;
                SearchBoxHost.MaxWidth = 360;
            }
        }

        bool stackWorkspace = width < 880;
        if (_lastWorkspaceStacked != stackWorkspace)
        {
            _lastWorkspaceStacked = stackWorkspace;
            WorkspaceGrid.ColumnDefinitions.Clear();
            if (stackWorkspace)
            {
                WorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(CategoryRailCard, 0);
                Grid.SetRow(CategoryRailCard, 0);
                Grid.SetColumn(SettingsContentColumn, 0);
                Grid.SetRow(SettingsContentColumn, 1);
                CategoryRailPanel.Orientation = Orientation.Horizontal;
                CategoryRailPanel.Spacing = 6;
                CategoryRailScroll.HorizontalScrollMode = ScrollMode.Auto;
                CategoryRailScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                RailDivider.Visibility = Visibility.Collapsed;
            }
            else
            {
                WorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(236) });
                WorkspaceGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(CategoryRailCard, 0);
                Grid.SetRow(CategoryRailCard, 0);
                Grid.SetColumn(SettingsContentColumn, 1);
                Grid.SetRow(SettingsContentColumn, 0);
                CategoryRailPanel.Orientation = Orientation.Vertical;
                CategoryRailPanel.Spacing = 4;
                CategoryRailScroll.HorizontalScrollMode = ScrollMode.Disabled;
                CategoryRailScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                RailDivider.Visibility = Visibility.Visible;
            }
        }

        bool stackSpeed = width < 660;
        if (_lastSpeedStacked != stackSpeed)
        {
            _lastSpeedStacked = stackSpeed;
            SpeedResultCard.ColumnDefinitions.Clear();
            SpeedResultCard.RowDefinitions.Clear();
            if (stackSpeed)
            {
                SpeedResultCard.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int r = 0; r < 3; r++)
                    SpeedResultCard.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int i = 0; i < SpeedResultCard.Children.Count; i++)
                {
                    Grid.SetColumn((FrameworkElement)SpeedResultCard.Children[i], 0);
                    Grid.SetRow((FrameworkElement)SpeedResultCard.Children[i], i);
                }
            }
            else
            {
                for (int c = 0; c < 3; c++)
                    SpeedResultCard.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                SpeedResultCard.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int i = 0; i < SpeedResultCard.Children.Count; i++)
                {
                    Grid.SetColumn((FrameworkElement)SpeedResultCard.Children[i], i);
                    Grid.SetRow((FrameworkElement)SpeedResultCard.Children[i], 0);
                }
            }
        }
    }

    private void RefreshThemeSwatches()
    {
        var activeKey = AppServices.Current.Theme.CurrentAccent.Key;
        ClassicThemesRepeater.ItemsSource = AppThemeAccent.ClassicThemes.Select(a => BuildSwatch(a, activeKey)).ToList();
        EnhancedThemesRepeater.ItemsSource = AppThemeAccent.EnhancedThemes.Select(a => BuildSwatch(a, activeKey)).ToList();
    }

    private static ThemeSwatchModel BuildSwatch(AppThemeAccent a, string activeKey)
    {
        bool selected = string.Equals(a.Key, activeKey, StringComparison.OrdinalIgnoreCase);
        Brush swatchBrush = a.IsEnhanced
            ? new LinearGradientBrush
            {
                StartPoint = new global::Windows.Foundation.Point(0, 0),
                EndPoint = new global::Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = a.Primary, Offset = 0.0 },
                    new GradientStop { Color = a.GradientEnd, Offset = 1.0 }
                }
            }
            : new SolidColorBrush(a.Primary);

        return new ThemeSwatchModel(
            a.Key,
            a.Label,
            swatchBrush,
            new SolidColorBrush(selected ? ColorHelper.FromArgb(242, 255, 255, 255) : ColorHelper.FromArgb(46, 255, 255, 255)),
            selected ? new Thickness(2.5) : new Thickness(1),
            new SolidColorBrush(a == AppThemeAccent.White ? Colors.Black : Colors.White),
            selected ? Visibility.Visible : Visibility.Collapsed,
            new SolidColorBrush(selected ? Colors.White : ColorHelper.FromArgb(255, 148, 163, 184)),
            selected ? FontWeights.SemiBold : FontWeights.Normal,
            selected ? swatchBrush : TransparentBrush);
    }

    private void UpdateAllVisualSelectors()
    {
        var prefs = AppServices.Current.StorageAndPrefs;
        UpdateCategoryRailVisuals();
        UpdateSeekbarRadios(prefs.SeekbarStyle);

        StyleSegmentedPills([LayoutPortraitBtn, LayoutLandscapeBtn], prefs.PosterLayoutMode);
        StyleSegmentedPills([ColsAutoBtn, Cols3Btn, Cols4Btn, Cols5Btn], prefs.CatalogGridColumns.ToString(CultureInfo.InvariantCulture));
        StyleSegmentedPills([DensityCompactBtn, DensityRegularBtn, DensityLargeBtn], prefs.PosterSizeDensity);
        StyleSegmentedPills([ShelfRows1Btn, ShelfRows2Btn], prefs.HomeShelfRows.ToString(CultureInfo.InvariantCulture));
        StyleSegmentedPills([ViscWaterBtn, ViscHoneyBtn, ViscSnappyBtn], prefs.TabViscosityMode);

        StyleSegmentedPills([Skip60Btn, Skip85Btn, Skip90Btn], prefs.SkipIntroSeconds.ToString(CultureInfo.InvariantCulture));
        StyleSegmentedPills([Arrow5Btn, Arrow10Btn, Arrow15Btn], prefs.PcArrowSeekSeconds.ToString(CultureInfo.InvariantCulture));
        StyleSegmentedPills([WheelVolBtn, WheelSeekBtn], prefs.PcMouseWheelAction);

        UpdateMoodPresetCards(prefs.AmbientMoodId);
    }

    private void UpdateCategoryRailVisuals()
    {
        foreach (var btn in new[] { RailBtnAppearance, RailBtnPlayback, RailBtnPcInput, RailBtnAudio, RailBtnAdvanced, RailBtnAll })
        {
            bool active = string.Equals(btn.Tag?.ToString(), _activeCategory, StringComparison.OrdinalIgnoreCase);
            btn.Background = active ? RailActiveBg : TransparentBrush;
            btn.BorderBrush = active ? RailActiveBorder : TransparentBrush;
            btn.Foreground = active ? RailActiveFg : RailIdleFg;
        }
    }

    private void UpdateSeekbarRadios(string style)
    {
        var accent = ActiveAccentBrush;
        void ApplyRadio(Border outer, Microsoft.UI.Xaml.Shapes.Ellipse inner, string target)
        {
            bool on = string.Equals(style, target, StringComparison.OrdinalIgnoreCase);
            outer.BorderBrush = on ? accent : RadioIdleStroke;
            inner.Fill = on ? accent : TransparentBrush;
        }

        ApplyRadio(RadioOuterStandard, RadioInnerStandard, "Standard");
        ApplyRadio(RadioOuterWavy, RadioInnerWavy, "Wavy");
        ApplyRadio(RadioOuterThick, RadioInnerThick, "Thick");
    }

    private static void StyleSegmentedPills(IEnumerable<Button> buttons, string activeTag)
    {
        var accent = ActiveAccentBrush;
        var contrastFg = OnAccentFg;
        foreach (var btn in buttons)
        {
            bool on = string.Equals(btn.Tag?.ToString(), activeTag, StringComparison.OrdinalIgnoreCase);
            btn.Background = on ? accent : PillIdleBg;
            btn.BorderBrush = on ? TransparentBrush : PillIdleBorder;
            btn.BorderThickness = on ? new Thickness(0) : new Thickness(1);
            btn.Foreground = on ? contrastFg : PillIdleFg;
            btn.FontWeight = on ? FontWeights.Bold : FontWeights.SemiBold;
        }
    }

    private void UpdateMoodPresetCards(string moodId)
    {
        var accent = ActiveAccentBrush;
        foreach (var btn in new[] { MoodCozyBtn, MoodWarmBtn, MoodOledBtn, MoodVibrantBtn })
        {
            bool on = string.Equals(btn.Tag?.ToString(), moodId, StringComparison.OrdinalIgnoreCase);
            btn.Background = on ? MoodSelectedBg : PillIdleBg;
            btn.BorderBrush = on ? accent : PillIdleBorder;
            btn.BorderThickness = new Thickness(1);
        }
    }

    private void OnCategoryRailClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string cat)
        {
            _activeCategory = cat;
            SettingsSearchBox.Text = string.Empty;
            UpdateCategoryRailVisuals();
            ApplyCategoryAndSearchVisibility();
        }
    }

    private void OnSettingsSearchChanged(object sender, TextChangedEventArgs e)
    {
        ClearSearchBtn.Visibility = string.IsNullOrEmpty(SettingsSearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        ApplyCategoryAndSearchVisibility();
    }

    private void OnClearSearchClicked(object sender, RoutedEventArgs e) =>
        SettingsSearchBox.Text = string.Empty;

    private void ApplyCategoryAndSearchVisibility()
    {
        var q = SettingsSearchBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(q))
        {
            EmptySearchCard.Visibility = Visibility.Collapsed;
            bool all = _activeCategory == "all";
            AppearanceSection.Visibility = all || _activeCategory == "appearance" ? Visibility.Visible : Visibility.Collapsed;
            PlaybackSection.Visibility = all || _activeCategory == "playback" ? Visibility.Visible : Visibility.Collapsed;
            PcInputSection.Visibility = all || _activeCategory == "pcinput" ? Visibility.Visible : Visibility.Collapsed;
            AudioSection.Visibility = all || _activeCategory == "audio" ? Visibility.Visible : Visibility.Collapsed;
            AdvancedSection.Visibility = all || _activeCategory == "advanced" ? Visibility.Visible : Visibility.Collapsed;
            LivePreviewSeekbar.SetHostVisible(AppearanceSection.Visibility == Visibility.Visible);
            return;
        }

        AppearanceSection.Visibility = ContainsAny("ui appearance theme accent classic enhanced white crimson ocean violet emerald amber rose messenger amethyst blossom lagoon sunset custom amoled black seekbar wavy thick standard preview home carousel hero continue trending recent categories micro genre poster portrait landscape density columns grid rows viscosity", q);
        LivePreviewSeekbar.SetHostVisible(AppearanceSection.Visibility == Visibility.Visible);
        PlaybackSection.Visibility = ContainsAny("playback video engine libmpv d3d11 hwdec gpu cpu pip mini player keep screen awake auto play next episode content advisory warnings skip intro 60 85 90 ambient backlight glow intensity mood cozy warm oled vibrant prewarm binge precache", q);
        PcInputSection.Visibility = ContainsAny("pc mouse wheel scroll volume scrub arrow key seek 5 10 15 double click fullscreen shortcuts space mute frame step gamepad xinput", q);
        AudioSection.Visibility = ContainsAny("media audio sound volume normalization boost 200 amplifier dialogue", q);
        AdvancedSection.Visibility = ContainsAny("advanced backup export restore json cloudflare cdn speedometer ping bandwidth mbps", q);

        bool anyVisible = AppearanceSection.Visibility == Visibility.Visible
            || PlaybackSection.Visibility == Visibility.Visible
            || PcInputSection.Visibility == Visibility.Visible
            || AudioSection.Visibility == Visibility.Visible
            || AdvancedSection.Visibility == Visibility.Visible;
        EmptySearchCard.Visibility = anyVisible ? Visibility.Collapsed : Visibility.Visible;
        if (!anyVisible) EmptySearchText.Text = $"No settings matching \"{q}\"";
    }

    private static Visibility ContainsAny(string haystack, string q) =>
        haystack.Contains(q, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;

    private void OnAccentClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string key) return;
        AppServices.Current.Theme.SetAccent(AppThemeAccent.FromKey(key));
        RefreshThemeSwatches();
        UpdateAllVisualSelectors();
        LivePreviewSeekbar.SyncThemeAndStyle();
    }

    private void OnAmoledToggled(object sender, RoutedEventArgs e)
    {
        if (!_initializing) AppServices.Current.Theme.SetAmoledBlack(AmoledToggle.IsOn);
    }

    private void OnSeekbarStyleClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string style)
        {
            AppServices.Current.StorageAndPrefs.SetSeekbarStyle(style);
            UpdateSeekbarRadios(style);
            LivePreviewSeekbar.SyncThemeAndStyle();
        }
    }

    private void OnHomeLayoutToggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        AppServices.Current.StorageAndPrefs.SetExtendedHomeLayout(
            ShowHeroToggle.IsOn,
            ShowTrendingToggle.IsOn,
            ShowContinueToggle.IsOn,
            ShowRecentToggle.IsOn,
            ShowCategoriesToggle.IsOn,
            ShowMicroGenreToggle.IsOn);
    }

    private void OnPosterLayoutPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || btn.Tag is not string layout) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPosterCatalogDisplay(layout, p.CatalogGridColumns, p.PosterSizeDensity, p.HomeShelfRows, p.TabViscosityMode);
        StyleSegmentedPills([LayoutPortraitBtn, LayoutLandscapeBtn], layout);
    }

    private void OnGridColsPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out var cols)) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPosterCatalogDisplay(p.PosterLayoutMode, cols, p.PosterSizeDensity, p.HomeShelfRows, p.TabViscosityMode);
        StyleSegmentedPills([ColsAutoBtn, Cols3Btn, Cols4Btn, Cols5Btn], cols.ToString(CultureInfo.InvariantCulture));
    }

    private void OnPosterDensityPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || btn.Tag is not string density) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPosterCatalogDisplay(p.PosterLayoutMode, p.CatalogGridColumns, density, p.HomeShelfRows, p.TabViscosityMode);
        StyleSegmentedPills([DensityCompactBtn, DensityRegularBtn, DensityLargeBtn], density);
    }

    private void OnShelfRowsPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out var rows)) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPosterCatalogDisplay(p.PosterLayoutMode, p.CatalogGridColumns, p.PosterSizeDensity, rows, p.TabViscosityMode);
        StyleSegmentedPills([ShelfRows1Btn, ShelfRows2Btn], rows.ToString(CultureInfo.InvariantCulture));
    }

    private void OnViscosityClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || btn.Tag is not string v) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPosterCatalogDisplay(p.PosterLayoutMode, p.CatalogGridColumns, p.PosterSizeDensity, p.HomeShelfRows, v);
        StyleSegmentedPills([ViscWaterBtn, ViscHoneyBtn, ViscSnappyBtn], v);
    }

    private void OnVideoEngineChanged(object sender, RoutedEventArgs e) => SaveVideoEnginePrefs();

    private void OnSkipIntroPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out var skip)) return;
        SaveVideoEnginePrefs(skipOverride: skip);
        StyleSegmentedPills([Skip60Btn, Skip85Btn, Skip90Btn], skip.ToString(CultureInfo.InvariantCulture));
    }

    private void SaveVideoEnginePrefs(int? skipOverride = null)
    {
        if (_initializing) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPlaybackEnginePrefs(
            HwDecodeToggle.IsOn,
            AutoPipToggle.IsOn,
            KeepAwakeToggle.IsOn,
            AutoNextToggle.IsOn,
            ContentWarningsToggle.IsOn,
            skipOverride ?? p.SkipIntroSeconds,
            SmartPrewarmToggle.IsOn,
            BingePrecacheToggle.IsOn);
    }

    private void OnAmbientChanged(object sender, RoutedEventArgs e)
    {
        AmbientDetailsPanel.Visibility = AmbientToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
        SaveAmbient();
    }

    private void OnAmbientSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        AmbientGlowPctText.Text = $"{(int)Math.Round(e.NewValue)}%";
        SaveAmbient();
    }

    private void OnMoodPresetClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || btn.Tag is not string mood) return;
        double defaultPct = mood switch
        {
            "COZY_CINEMA" => 15.0,
            "WARM_AMBER" => 18.0,
            "OLED_SPACE" => 10.0,
            "VIBRANT" => 35.0,
            _ => AmbientIntensitySlider.Value
        };
        _initializing = true;
        AmbientIntensitySlider.Value = defaultPct;
        AmbientGlowPctText.Text = $"{(int)defaultPct}%";
        _initializing = false;

        AppServices.Current.StorageAndPrefs.SetAmbientPrefs(AmbientToggle.IsOn, defaultPct / 100.0, mood);
        UpdateMoodPresetCards(mood);
    }

    private void SaveAmbient()
    {
        if (_initializing) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetAmbientPrefs(AmbientToggle.IsOn, AmbientIntensitySlider.Value / 100.0, p.AmbientMoodId);
    }

    private void OnArrowSeekPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || !int.TryParse(btn.Tag?.ToString(), out var step)) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPcInputPrefs(step, p.PcMouseWheelAction, DoubleClickFsToggle.IsOn);
        StyleSegmentedPills([Arrow5Btn, Arrow10Btn, Arrow15Btn], step.ToString(CultureInfo.InvariantCulture));
    }

    private void OnMouseWheelPillClicked(object sender, RoutedEventArgs e)
    {
        if (_initializing || sender is not Button btn || btn.Tag is not string wheel) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPcInputPrefs(p.PcArrowSeekSeconds, wheel, DoubleClickFsToggle.IsOn);
        StyleSegmentedPills([WheelVolBtn, WheelSeekBtn], wheel);
    }

    private void OnPcInputToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        var p = AppServices.Current.StorageAndPrefs;
        p.SetPcInputPrefs(p.PcArrowSeekSeconds, p.PcMouseWheelAction, DoubleClickFsToggle.IsOn);
    }

    private void OnAudioChanged(object sender, RoutedEventArgs e)
    {
        if (!_initializing)
            AppServices.Current.StorageAndPrefs.SetAudioPrefs(NormAudioToggle.IsOn, VolBoostToggle.IsOn);
    }

    private async void OnExportBackupClicked(object sender, RoutedEventArgs e)
    {
        if (MainWindow.ActiveInstance is null) return;
        try
        {
            var picker = new FileSavePicker { SuggestedFileName = $"streamhub_backup_{DateTime.Now:yyyyMMdd}" };
            picker.FileTypeChoices.Add("StreamHub JSON Backup", [".json"]);
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.ActiveInstance));
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            await File.WriteAllTextAsync(file.Path, AppServices.Current.ProfileSync.ExportFullBackupJson());
            if (!IsLoaded) return;
            AdvancedStatusText.Text = $"\u2713 Backup saved cleanly to {file.Name}";
            AdvancedStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                AdvancedStatusText.Text = $"Backup export failed: {ex.Message}";
                AdvancedStatusText.Visibility = Visibility.Visible;
            }
        }
    }

    private async void OnRestoreBackupClicked(object sender, RoutedEventArgs e)
    {
        if (MainWindow.ActiveInstance is null) return;
        try
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".json");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.ActiveInstance));
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;

            var json = await File.ReadAllTextAsync(file.Path);
            var count = AppServices.Current.ProfileSync.RestoreFullBackupJson(json);
            if (!IsLoaded) return;
            AdvancedStatusText.Text = $"\u2713 Restored & synced {count} library records from backup";
            AdvancedStatusText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                AdvancedStatusText.Text = $"Backup restore failed: {ex.Message}";
                AdvancedStatusText.Visibility = Visibility.Visible;
            }
        }
    }

    private async void OnSpeedTestClicked(object sender, RoutedEventArgs e)
    {
        SpeedometerBtn.IsEnabled = false;
        SpeedResultCard.Visibility = Visibility.Visible;
        SpeedPingText.Text = "...";
        SpeedMbpsText.Text = "...";
        SpeedQualityText.Text = "Running 2.5 MB CDN benchmark...";

        try
        {
            var res = await AppServices.Current.SpeedTest.RunBenchmarkAsync();
            SpeedPingText.Text = res.PingMs > 0 ? $"{res.PingMs} ms" : "N/A";
            SpeedMbpsText.Text = $"{res.SpeedMbps:F1} Mbps";
            SpeedQualityText.Text = res.QualityRating;
        }
        catch (Exception ex)
        {
            SpeedQualityText.Text = $"Test failed: {ex.Message}";
        }
        finally
        {
            SpeedometerBtn.IsEnabled = true;
        }
    }

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            if (XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox && !string.IsNullOrEmpty(SettingsSearchBox.Text))
                SettingsSearchBox.Text = string.Empty;
            else
                MainShellPage.ActiveInstance?.NavigateBack();
            e.Handled = true;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
