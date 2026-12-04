using System;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using StreamHub.Windows.UI.Controls;
using StreamHub.Windows.UI.Player.Sheets;

namespace StreamHub.Windows.UI.Player;

public enum PlayerBarAction
{
    PlayPause,
    PrevEp,
    NextEp,
    SeekBack,
    SeekFwd,
    SkipIntro,
    MuteToggle,
    CycleSpeed,
    CycleAspect,
    CycleAudio,
    ToggleSubtitles,
    ToggleAmbient,
    TogglePlaylist,
    MiniPlayer
}

/// <summary>
/// Shared PotPlayer x Android hybrid bottom transport &amp; seekbar strip used both docked in Windowed mode
/// and floating inside PlayerFullscreenBarWindow during Fullscreen auto-hide.
/// </summary>
public sealed partial class PlayerTransportBarControl : UserControl
{
    private static readonly SolidColorBrush VolNormalBrush = new(global::Windows.UI.Color.FromArgb(190, 203, 213, 225));
    private static readonly SolidColorBrush VolBoostBrush = new(global::Windows.UI.Color.FromArgb(255, 250, 204, 21));
    private static readonly SolidColorBrush TextNormalBrush = new(global::Windows.UI.Color.FromArgb(230, 214, 220, 232));
    private static readonly SolidColorBrush TextActiveBrush = new(global::Windows.UI.Color.FromArgb(255, 252, 165, 165));
    private static readonly SolidColorBrush AmbientOnDotBrush = new(global::Windows.UI.Color.FromArgb(255, 208, 188, 255));
    private static readonly SolidColorBrush AmbientOffDotBrush = new(global::Windows.UI.Color.FromArgb(165, 203, 213, 225));

    private readonly TransportFlyoutHost _flyoutHost = new();
    private bool _suppressVolumeEvent;
    private bool _compactLayout;
    private bool _showRemaining;
    private double _lastPosSec;
    private double _lastDurSec;

    public bool IsScrubbing => Seekbar.IsScrubbing;
    public bool IsAnyPopupOpen => _flyoutHost.IsAnyOpen;
    public void SetHostVisible(bool visible) => Seekbar.SetHostVisible(visible);

    public event Action<PlayerBarAction>? ActionTriggered;
    public event Action<double>? SeekCommitted;
    public event Action<bool, double, double>? ScrubHoverChanged;
    public event Action<int>? VolumeChanged;
    public event Action<bool>? HoverChanged;
    public event Action<bool>? PopupOpenChanged;

    public PlayerTransportBarControl()
    {
        InitializeComponent();
        Seekbar.ShowTimers = false;
        Seekbar.SeekCommitted += pos => SeekCommitted?.Invoke(pos);
        Seekbar.ScrubHoverChanged += (a, h, d) => ScrubHoverChanged?.Invoke(a, h, d);
        SizeChanged += (_, e) => ApplyResponsiveWidth(e.NewSize.Width);

        _flyoutHost.OpenChanged += open => PopupOpenChanged?.Invoke(open);
        SpeedBtn.Flyout = _flyoutHost.CreatePopupFlyout("speed");
        AspectBtn.Flyout = _flyoutHost.CreatePopupFlyout("aspect");
        AudioBtn.Flyout = _flyoutHost.CreatePopupFlyout("audio");
        SubBtn.Flyout = _flyoutHost.CreatePopupFlyout("subtitles");
        AmbientBtn.Flyout = _flyoutHost.CreatePopupFlyout("ambient");
    }

    public void BindSession(PlayerSessionController session, Action stateMutated) =>
        _flyoutHost.Bind(session, stateMutated);

    public void CloseOpenPopup() => _flyoutHost.CloseActive();

    private void ApplyResponsiveWidth(double width)
    {
        bool compact = width > 0 && width < 820;
        if (compact == _compactLayout) return;
        _compactLayout = compact;

        RootBarBorder.Padding = compact ? new Thickness(8, 4, 8, 6) : new Thickness(12, 5, 12, 7);
        LeftDivider1.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        LeftDivider2.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        VolumeSlider.Width = compact ? 58 : 84;
    }

    public void SyncState(
        double positionSec,
        double durationSec,
        double bufferSec,
        bool isPaused,
        bool canPrev,
        bool canNext,
        int arrowSeekSec,
        int skipIntroSec,
        int volumePct,
        bool isMuted,
        double speed,
        string aspectLabel,
        bool ambientOn,
        bool subtitlesActive,
        bool playlistOpen,
        bool volumeBoostEnabled = true)
    {
        _lastPosSec = positionSec;
        _lastDurSec = durationSec;

        Seekbar.UpdateTelemetry(positionSec, durationSec, bufferSec, isPaused);
        PauseIcon.Visibility = isPaused ? Visibility.Collapsed : Visibility.Visible;
        PlayIcon.Visibility = isPaused ? Visibility.Visible : Visibility.Collapsed;

        ToolTipService.SetToolTip(PrevActionBtn,
            canPrev ? $"L: Seek backward (-{arrowSeekSec}s) · R: Previous episode" : $"Seek backward (-{arrowSeekSec}s)");
        ToolTipService.SetToolTip(NextActionBtn,
            canNext ? $"L: Seek forward (+{arrowSeekSec}s) · R: Next episode" : $"Seek forward (+{arrowSeekSec}s)");
        ToolTipService.SetToolTip(SkipIntroBtn, $"Skip Intro (+{skipIntroSec}s)");

        UpdateTimeLabel();

        int maxCap = volumeBoostEnabled ? 200 : 100;
        if (Math.Abs(VolumeSlider.Maximum - maxCap) > 0.5)
            VolumeSlider.Maximum = maxCap;

        _suppressVolumeEvent = true;
        VolumeSlider.Value = Math.Clamp(volumePct, 0, maxCap);
        _suppressVolumeEvent = false;
        VolumeLabel.Text = isMuted ? "MUTE" : $"{volumePct}%";
        VolumeLabel.Foreground = !isMuted && volumePct > 100 ? VolBoostBrush : VolNormalBrush;
        MuteIcon.Glyph = isMuted ? "\uE74F" : "\uE767";

        SpeedBtn.Content = $"{speed:0.0#}x";
        SpeedBtn.Foreground = Math.Abs(speed - 1.0) > 0.05 ? TextActiveBrush : TextNormalBrush;

        var cleanAspect = aspectLabel.Equals("DEFAULT", StringComparison.OrdinalIgnoreCase) ? "FIT" : aspectLabel;
        AspectBtn.Content = cleanAspect;
        AspectBtn.Foreground = cleanAspect.Equals("FIT", StringComparison.OrdinalIgnoreCase)
            ? TextNormalBrush : TextActiveBrush;

        SubBtn.Foreground = subtitlesActive ? TextActiveBrush : TextNormalBrush;
        var dockBrush = playlistOpen ? TextActiveBrush : TextNormalBrush;
        PlaylistOuter.BorderBrush = dockBrush;
        PlaylistDock.Background = dockBrush;

        var dotBrush = ambientOn ? AmbientOnDotBrush : AmbientOffDotBrush;
        foreach (var child in AmbientDotsGrid.Children)
        {
            if (child is Ellipse dot) dot.Fill = dotBrush;
        }
        AmbientBtn.Opacity = ambientOn ? 1.0 : 0.65;
    }

    private void UpdateTimeLabel()
    {
        var dur = Math.Max(0, _lastDurSec);
        var pos = Math.Clamp(_lastPosSec, 0, dur > 0 ? dur : _lastPosSec);
        var left = _showRemaining && dur > 0
            ? $"-{MpvSeekbarControl.FormatTime(Math.Max(0, dur - pos))}"
            : MpvSeekbarControl.FormatTime(pos);
        TimeBtn.Content = $"{left} / {MpvSeekbarControl.FormatTime(dur)}";
    }

    public void SyncSeekbarStyle() => Seekbar.SyncThemeAndStyle();

    private void OnToggleTimeDisplay(object s, RoutedEventArgs e)
    {
        _showRemaining = !_showRemaining;
        UpdateTimeLabel();
    }

    private void OnPlayPause(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.PlayPause);
    private void OnPrevLeftClick(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.SeekBack);
    private void OnPrevRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.PrevEp);
    }
    private void OnNextLeftClick(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.SeekFwd);
    private void OnNextRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.NextEp);
    }
    private void OnSkipIntro(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.SkipIntro);
    private void OnMuteToggle(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.MuteToggle);

    private void OnSpeedRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.CycleSpeed);
    }
    private void OnAspectRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.CycleAspect);
    }
    private void OnAudioRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.CycleAudio);
    }
    private void OnSubtitlesRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.ToggleSubtitles);
    }
    private void OnAmbientRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        ActionTriggered?.Invoke(PlayerBarAction.ToggleAmbient);
    }

    private void OnMiniPlayerClick(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.MiniPlayer);
    private void OnPlaylistClick(object s, RoutedEventArgs e) => ActionTriggered?.Invoke(PlayerBarAction.TogglePlaylist);

    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_suppressVolumeEvent) VolumeChanged?.Invoke((int)e.NewValue);
    }

    private void OnBarPointerEntered(object sender, PointerRoutedEventArgs e) => HoverChanged?.Invoke(true);
    private void OnBarPointerExited(object sender, PointerRoutedEventArgs e) => HoverChanged?.Invoke(false);
}
