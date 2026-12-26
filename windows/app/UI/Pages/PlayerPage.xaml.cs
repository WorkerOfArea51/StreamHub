using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.Input;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.Player.Engine;
using StreamHub.Windows.UI.Controls;
using StreamHub.Windows.UI.Player;

namespace StreamHub.Windows.UI.Pages;

public sealed record PlayerLaunchArgs(
    MediaItem Item,
    int EpisodeIndex,
    PlayerSessionController? ExistingSession = null);

/// <summary>
/// Hybrid Windows desktop cinema player orchestrating native Direct3D11 libmpv playback,
/// zero-airspace floating HUD overlays, Fullscreen auto-hide, Ctrl+Wheel zoom,
/// Space/K hold-to-2x speed, modular settings drawers, and draggable Mini Player handoff.
/// </summary>
public sealed partial class PlayerPage : Page
{
    private readonly DispatcherQueue _uiQueue;
    private readonly DispatcherQueueTimer _autoHideTimer;
    private readonly DispatcherQueueTimer _hudRefreshTimer;
    private readonly DispatcherQueueTimer _clickDebounceTimer;
    private readonly PlayerSessionController _session = new();

    private nint _videoHostHwnd;
    private PlayerSessionController _activeSession;
    private PlayerFullscreenBarWindow? _fullscreenBarWindow;
    private StatsForNerdsWindow? _statsWindow;
    private PlayerFloatingPillWindow? _topPillWindow;
    private ContentAdvisoryWindow? _advisoryWindow;
    private SmartResumePillWindow? _smartResumeWindow;
    private NightShieldWindow? _nightShieldWindow;
    private PlayerScrubTooltipWindow? _scrubTooltipWindow;
    private MenuFlyout? _activeContextMenu;

    private bool _controlsVisible = true;
    private bool _hoverBottomBar;
    private bool _isPopupOpen;
    private bool _contextMenuOpen;
    private bool _isMuted;
    private bool _subtitlesActive;
    private bool _toastActive;
    private bool _isHoldingSpeed;
    private bool _scrubHoverActive;
    private bool _xamlRootSubscribed;
    private string? _lastSubTrackId;
    private string? _pendingStartupToast;
    private DateTimeOffset _advisoryUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _smartResumeUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastProgressSaveUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _stallStartedUtc = DateTimeOffset.MinValue;
    private double _ambientPhase;
    private double _preHoldSpeed = 1.0;
    private double _zoomPanX;
    private double _zoomPanY;
    private DateTimeOffset _toastUntilUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _suppressMoveWakeUntilUtc = DateTimeOffset.MinValue;
    private bool _handingOffToMini;
    private bool _firstFrameReady;
    private volatile bool _isUnloaded;
    private volatile bool _fetchingStats;
    private bool _overlaysPositionedOnce;
    private bool _surfaceDragActive;
    private bool _surfaceDragged;
    private global::Windows.Foundation.Point _surfaceDragStart;
    private global::Windows.Foundation.Point _surfaceDragLast;
    private XamlRoot? _subscribedXamlRoot;

    private bool IsAnyHudHovered => _hoverBottomBar || _isPopupOpen || _contextMenuOpen;

    public PlayerPage()
    {
        _uiQueue = DispatcherQueue.GetForCurrentThread();
        _activeSession = _session;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_isUnloaded) return;
            if (!_xamlRootSubscribed && VideoHostSurface.XamlRoot is { } xamlRoot)
            {
                _xamlRootSubscribed = true;
                _subscribedXamlRoot = xamlRoot;
                xamlRoot.Changed += OnXamlRootChanged;
            }
            UpdateHostBounds();
            RepositionOwnedOverlays();
            RestorePlayerKeyboardFocus();
            _uiQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (_isUnloaded) return;
                UpdateHostBounds();
                RepositionOwnedOverlays();
                RestorePlayerKeyboardFocus();
            });
        };

        _clickDebounceTimer = _uiQueue.CreateTimer();
        _clickDebounceTimer.Interval = TimeSpan.FromMilliseconds(220);
        _clickDebounceTimer.IsRepeating = false;
        _clickDebounceTimer.Tick += (_, _) =>
        {
            if (_isUnloaded) return;
            if (SideDrawer.Visibility == Visibility.Visible) CloseSideDrawer();
            else TogglePlayPause();
        };

        _autoHideTimer = _uiQueue.CreateTimer();
        _autoHideTimer.IsRepeating = false;
        _autoHideTimer.Tick += (_, _) =>
        {
            if (!_isUnloaded && CanAutoHideHud())
            {
                _controlsVisible = false;
                SyncOverlayVisibility();
            }
        };

        _hudRefreshTimer = _uiQueue.CreateTimer();
        _hudRefreshTimer.Interval = TimeSpan.FromMilliseconds(500);
        _hudRefreshTimer.Tick += (_, _) => { if (!_isUnloaded) RefreshPeriodicHud(); };

        WireControlBar(DockedBottomBar);
        SideDrawer.CloseRequested += CloseSideDrawer;
    }

    private void OnFlyoutStateMutated()
    {
        RefreshSubtitleActiveFlag();
        UpdateAmbientAura();
        UpdateHostBounds();
        DockedBottomBar.SyncSeekbarStyle();
        _fullscreenBarWindow?.ControlBar.SyncSeekbarStyle();
        SyncAllControlBars();
        SyncStatsWindow();
        SyncOverlayVisibility();
        RepositionOwnedOverlays();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not PlayerLaunchArgs args) return;

        _isUnloaded = false;
        _overlaysPositionedOnce = false;
        _statsWindowWasMovedOnce = false;
        _handingOffToMini = false;
        _controlsVisible = true;

        bool resumingFromMini = args.ExistingSession is not null;
        _activeSession = args.ExistingSession ?? _session;
        if (!resumingFromMini)
            _activeSession.BindMedia(args.Item, args.EpisodeIndex);

        _firstFrameReady = resumingFromMini;
        if (resumingFromMini)
            LoadingBackdropOverlay.Visibility = Visibility.Collapsed;
        else
            ShowLoadingBackdrop();

        _activeSession.EpisodeLoadedChanged += OnEpisodeChanged;
        _activeSession.ToastRequested += ShowFloatingToast;
        _activeSession.StreamErrorOccurred += OnStreamErrorOccurred;

        DockedBottomBar.BindSession(_activeSession, OnFlyoutStateMutated);
        BindInputHandlers();
        StartEngineAndOverlays(resumingFromMini);
        _hudRefreshTimer.Start();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _isUnloaded = true;
        _hudRefreshTimer.Stop();
        _autoHideTimer.Stop();
        _clickDebounceTimer.Stop();
        WindowBackdropHelper.SetHwndVisibilityNoActivate(_videoHostHwnd, false);

        try
        {
            if (_xamlRootSubscribed)
            {
                var xr = _subscribedXamlRoot ?? VideoHostSurface.XamlRoot;
                if (xr is not null) xr.Changed -= OnXamlRootChanged;
                _subscribedXamlRoot = null;
                _xamlRootSubscribed = false;
            }
        }
        catch { }

        try { UnbindInputHandlers(); } catch { }
        _activeSession.EpisodeLoadedChanged -= OnEpisodeChanged;
        _activeSession.ToastRequested -= ShowFloatingToast;
        _activeSession.StreamErrorOccurred -= OnStreamErrorOccurred;

        try { _activeContextMenu?.Hide(); } catch { }
        try { DockedBottomBar.CloseOpenPopup(); } catch { }
        try { _fullscreenBarWindow?.ControlBar.CloseOpenPopup(); } catch { }
        try { MainWindow.ActiveInstance?.SetPlayerHeaderTitle(null); } catch { }

        try
        {
            if (!_handingOffToMini)
            {
                _activeSession.SaveCurrentProgress();
                AppServices.Current.PlayerEngine.StopAndDetach();
                AppServices.Current.MediaTransport.Clear();
                DevicePowerHelper.SetDisplayKeepAwake(false);
            }
        }
        catch { }

        DestroyOwnedOverlays();

        try
        {
            WindowBackdropHelper.SetVideoHostCursorHidden(_videoHostHwnd, false);
            WindowBackdropHelper.DestroyChildVideoHost(_videoHostHwnd);
            _videoHostHwnd = IntPtr.Zero;
        }
        catch { }
        base.OnNavigatedFrom(e);
    }

    public bool TryHandleEscape()
    {
        if (_contextMenuOpen && _activeContextMenu is not null)
        {
            _activeContextMenu.Hide();
            return true;
        }
        if (DockedBottomBar.IsAnyPopupOpen)
        {
            DockedBottomBar.CloseOpenPopup();
            return true;
        }
        if (_fullscreenBarWindow?.ControlBar.IsAnyPopupOpen == true)
        {
            _fullscreenBarWindow.ControlBar.CloseOpenPopup();
            return true;
        }
        if (SideDrawer.Visibility == Visibility.Visible)
        {
            CloseSideDrawer();
            return true;
        }
        if (_activeSession.StatsForNerdsEnabled)
        {
            _activeSession.StatsForNerdsEnabled = false;
            SyncStatsWindow();
            return true;
        }
        return false;
    }

    public void NotifyPinStateChanged(bool pinned) =>
        ShowFloatingToast(pinned ? "Pinned: Always on Top" : "Always on Top: Off");

    public void InvokeQuickMenuCommand(string command)
    {
        switch (command)
        {
            case "playlist": ToggleDrawer("playlist"); break;
            case "screenshot": TakeScreenshot(); break;
            case "stats":
                _activeSession.StatsForNerdsEnabled = !_activeSession.StatsForNerdsEnabled;
                SyncStatsWindow();
                ShowFloatingToast(_activeSession.StatsForNerdsEnabled ? "Stats for Nerds: On" : "Stats for Nerds: Off");
                break;
        }
    }

    public void CommitProgressOnAppExit()
    {
        _isUnloaded = true;
        _hudRefreshTimer.Stop();
        _autoHideTimer.Stop();
        _clickDebounceTimer.Stop();
        _activeSession.SaveCurrentProgress();
    }

    public void ShutdownOverlaysForExit()
    {
        _isUnloaded = true;
        try { AppServices.Current.PlayerEngine.StopAndDetach(); } catch { }
        DestroyOwnedOverlays();
        if (_videoHostHwnd != IntPtr.Zero)
        {
            WindowBackdropHelper.DestroyChildVideoHost(_videoHostHwnd);
            _videoHostHwnd = IntPtr.Zero;
        }
    }

    private void StartEngineAndOverlays(bool resumingFromMini)
    {
        if (MainWindow.ActiveInstance is not { } win) return;

        var (initX, initY, initW, initH) = ComputeInitialHostRect(win);
        _videoHostHwnd = WindowBackdropHelper.CreateChildVideoHost(win, initX, initY, initW, initH, OnVideoHostMouseInput);
        UpdateHostBounds();

        var engine = AppServices.Current.PlayerEngine;
        var hw = AppServices.Current.StorageAndPrefs.HardwareDecodeEnabled;
        if (!engine.Initialize(_videoHostHwnd, hw))
        {
            WindowBackdropHelper.DestroyChildVideoHost(_videoHostHwnd);
            _videoHostHwnd = IntPtr.Zero;
            MissingMpvOverlay.Visibility = Visibility.Visible;
            MissingMpvDetails.Text = engine.InitializationError;
            return;
        }

        engine.TelemetryUpdated -= OnTelemetryUpdated;
        engine.FileLoaded -= OnFileLoaded;
        engine.EndReached -= OnEndReached;
        engine.PlaybackError -= OnEnginePlaybackError;
        engine.TrackListChanged -= OnTrackListChanged;
        engine.TelemetryUpdated += OnTelemetryUpdated;
        engine.FileLoaded += OnFileLoaded;
        engine.EndReached += OnEndReached;
        engine.PlaybackError += OnEnginePlaybackError;
        engine.TrackListChanged += OnTrackListChanged;

        if (resumingFromMini)
        {
            engine.AttachWindow(_videoHostHwnd);
            _isMuted = engine.IsMuted;
            _zoomPanX = _activeSession.ZoomPanX;
            _zoomPanY = _activeSession.ZoomPanY;
            if (_activeSession.ZoomScale > 1.01)
            {
                engine.SetVideoZoom(_activeSession.ZoomScale);
                engine.SetVideoPan(_zoomPanX, _zoomPanY);
            }
            RefreshSubtitleActiveFlag();
            SyncAllControlBars();
            SyncTopOverlayMeta();
            UpdateSmtcMetadata();
            _activeSession.NotifyToast("Restored to Full Player");
        }
        else
        {
            // Issue loadfile immediately BEFORE building the 7 XAML overlay windows so Cloudflare/libmpv start in parallel
            _activeSession.LoadCurrentIntoEngine();
            UpdateSmtcMetadata();
        }

        OnFullscreenChanged(win.IsFullscreen);
        ScheduleAutoHide();

        _uiQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_isUnloaded || MainWindow.ActiveInstance is not { } currentWin) return;
            CreateOwnedOverlays(currentWin);
            RefreshSubtitleActiveFlag();
            SyncAllControlBars();
            if (!resumingFromMini && engine.DurationSec > 1.0 && _activeSession.PendingResumeSec > 5.0 &&
                _smartResumeUntilUtc == DateTimeOffset.MinValue)
            {
                _smartResumeUntilUtc = DateTimeOffset.UtcNow.AddSeconds(7.5);
                _smartResumeWindow?.ShowResume(_activeSession.PendingResumeSec);
            }
            else if (resumingFromMini && DateTimeOffset.UtcNow < _smartResumeUntilUtc && _activeSession.PendingResumeSec > 5.0)
            {
                _smartResumeWindow?.ShowResume(_activeSession.PendingResumeSec);
            }
        });
    }

    private void CreateOwnedOverlays(MainWindow owner)
    {
        bool CanForwardKeys() => !_isUnloaded && MainWindow.ActiveInstance?.IsPlayerActive == true;

        _nightShieldWindow = new NightShieldWindow(_videoHostHwnd);

        _fullscreenBarWindow = new PlayerFullscreenBarWindow(owner);
        WindowBackdropHelper.SetOverlayOwner(_fullscreenBarWindow, _videoHostHwnd);
        _fullscreenBarWindow.ControlBar.BindSession(_activeSession, OnFlyoutStateMutated);
        _fullscreenBarWindow.ControlBar.SetHostVisible(owner.IsFullscreen);
        WireControlBar(_fullscreenBarWindow.ControlBar);
        _fullscreenBarWindow.LayoutHeightChanged += () => _uiQueue.TryEnqueue(RepositionOwnedOverlays);
        WindowBackdropHelper.AttachKeyboardForwarder(_fullscreenBarWindow, owner.Keyboard, CanForwardKeys);

        _statsWindow = new StatsForNerdsWindow(owner);
        WindowBackdropHelper.SetOverlayOwner(_statsWindow, _videoHostHwnd);
        _statsWindow.CloseRequested += () =>
        {
            _activeSession.StatsForNerdsEnabled = false;
            SyncStatsWindow();
        };
        WindowBackdropHelper.AttachKeyboardForwarder(_statsWindow, owner.Keyboard, CanForwardKeys);

        _topPillWindow = new PlayerFloatingPillWindow(owner);
        WindowBackdropHelper.SetOverlayOwner(_topPillWindow, _videoHostHwnd);

        _scrubTooltipWindow = new PlayerScrubTooltipWindow(_videoHostHwnd);

        _advisoryWindow = new ContentAdvisoryWindow(_videoHostHwnd);
        _advisoryWindow.BindItem(_activeSession.CurrentItem);
        if (AppServices.Current.StorageAndPrefs.ContentWarningsEnabled && _advisoryWindow.HasAdvisoryRows)
            _advisoryUntilUtc = DateTimeOffset.UtcNow.AddSeconds(7.0);
        else
            _advisoryUntilUtc = DateTimeOffset.MinValue;

        _smartResumeWindow = new SmartResumePillWindow(_videoHostHwnd);
        _smartResumeWindow.StartOverRequested += () =>
        {
            _smartResumeUntilUtc = DateTimeOffset.MinValue;
            _smartResumeWindow?.HidePill();
            _activeSession.PendingResumeSec = 0;
            AppServices.Current.PlayerEngine.SeekAbsolute(0.0);
            AppServices.Current.PlayerEngine.SetPaused(false);
            _activeSession.SaveCurrentProgress(allowZeroExplicit: true);
            ShowFloatingToast("Restarted from 00:00");
        };
        _smartResumeWindow.DismissRequested += () =>
        {
            _smartResumeUntilUtc = DateTimeOffset.MinValue;
            _smartResumeWindow?.HidePill();
        };
        WindowBackdropHelper.AttachKeyboardForwarder(_smartResumeWindow, owner.Keyboard, CanForwardKeys);

        UpdateAmbientAura();
        UpdateHostBounds();
        RepositionOwnedOverlays();
        SyncTopOverlayMeta();
        SyncStatsWindow();
    }

    private static void SafeCloseOverlay(Window? w)
    {
        if (w is null) return;
        try { WindowBackdropHelper.ShowWindowNoActivate(w, false); } catch { }
        try { w.Close(); } catch { }
    }

    private void DestroyOwnedOverlays()
    {
        SafeCloseOverlay(_nightShieldWindow); _nightShieldWindow = null;
        SafeCloseOverlay(_fullscreenBarWindow); _fullscreenBarWindow = null;
        SafeCloseOverlay(_statsWindow); _statsWindow = null;
        SafeCloseOverlay(_topPillWindow); _topPillWindow = null;
        SafeCloseOverlay(_scrubTooltipWindow); _scrubTooltipWindow = null;
        SafeCloseOverlay(_advisoryWindow); _advisoryWindow = null;
        SafeCloseOverlay(_smartResumeWindow); _smartResumeWindow = null;
    }

    private void WireControlBar(PlayerTransportBarControl bar)
    {
        bar.ActionTriggered += OnTransportBarAction;
        bar.SeekCommitted += pos =>
        {
            AppServices.Current.PlayerEngine.SeekAbsolute(pos);
            _activeSession.SaveCurrentProgress();
            WakeControls();
        };
        bar.ScrubHoverChanged += (active, hoverSec, durSec) =>
        {
            _scrubHoverActive = active && durSec > 1.5;
            if (_scrubHoverActive)
            {
                _smartResumeWindow?.HidePill();
                _scrubTooltipWindow?.UpdateScrub(hoverSec, AppServices.Current.PlayerEngine.PositionSec, durSec);
                PositionScrubTooltip(hoverSec, durSec);
                WakeControls();
            }
            else
            {
                _scrubTooltipWindow?.HideTooltip();
                ScheduleAutoHide();
            }
        };
        bar.VolumeChanged += pct =>
        {
            var maxCap = AppServices.Current.StorageAndPrefs.VolumeBoostEnabled ? 200 : 100;
            var clamped = Math.Clamp(pct, 0, maxCap);
            var eng = AppServices.Current.PlayerEngine;
            eng.SetVolume(clamped);
            var p = AppServices.Current.StorageAndPrefs;
            p.SetAudioPlayerPrefs(p.AudioProfile, p.AudioDelayMs, clamped);
            SyncAllControlBars();
            ShowFloatingToast(clamped > 100 ? $"Volume Boost: {clamped}%" : $"Volume: {clamped}%");
        };
        bar.HoverChanged += h => { _hoverBottomBar = h; if (h) WakeControls(); else ScheduleAutoHide(); };
        bar.PopupOpenChanged += open =>
        {
            _isPopupOpen = open;
            if (open) WakeControls();
            else
            {
                ScheduleAutoHide();
                RestorePlayerKeyboardFocus();
            }
        };
    }

    private void RestorePlayerKeyboardFocus()
    {
        if (_isUnloaded || XamlRoot is null) return;
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox) return;
        IsTabStop = true;
        Focus(FocusState.Programmatic);
    }

    private void OnTransportBarAction(PlayerBarAction action)
    {
        WakeControls();
        var eng = AppServices.Current.PlayerEngine;
        var prefs = AppServices.Current.StorageAndPrefs;
        switch (action)
        {
            case PlayerBarAction.PlayPause: TogglePlayPause(); break;
            case PlayerBarAction.PrevEp: StepEpisode(-1); break;
            case PlayerBarAction.NextEp: StepEpisode(1); break;
            case PlayerBarAction.SeekBack: eng.SeekRelative(-prefs.PcArrowSeekSeconds); ShowFloatingToast($"-{prefs.PcArrowSeekSeconds}s"); break;
            case PlayerBarAction.SeekFwd: eng.SeekRelative(prefs.PcArrowSeekSeconds); ShowFloatingToast($"+{prefs.PcArrowSeekSeconds}s"); break;
            case PlayerBarAction.SkipIntro: SkipIntro(); break;
            case PlayerBarAction.MuteToggle: OnMuteToggle(); break;
            case PlayerBarAction.CycleSpeed: CycleSpeedQuick(); break;
            case PlayerBarAction.CycleAspect: CycleAspectQuick(); break;
            case PlayerBarAction.CycleAudio: CycleAudioTrackQuick(); break;
            case PlayerBarAction.ToggleSubtitles: ToggleSubtitlesQuick(); break;
            case PlayerBarAction.ToggleAmbient: ToggleAmbientQuick(); break;
            case PlayerBarAction.TogglePlaylist: ToggleDrawer("playlist"); break;
            case PlayerBarAction.MiniPlayer: EnterMiniPlayer(); break;
        }
    }

    private void StepEpisode(int delta)
    {
        if (delta < 0)
        {
            if (_activeSession.CanGoPrevious) _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex - 1);
            else ShowFloatingToast("Already on first episode");
        }
        else
        {
            if (_activeSession.CanGoNext) _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex + 1);
            else ShowFloatingToast("Already on last episode");
        }
    }

    private void SetSpeedExact(double speed)
    {
        AppServices.Current.PlayerEngine.SetSpeed(speed);
        SyncAllControlBars();
        ShowFloatingToast($"Speed: {speed:0.##}x");
    }

    private void CycleSpeedQuick()
    {
        double[] presets = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
        var cur = AppServices.Current.PlayerEngine.CurrentSpeed;
        int idx = 0;
        double best = double.MaxValue;
        for (int i = 0; i < presets.Length; i++)
        {
            var d = Math.Abs(presets[i] - cur);
            if (d < best) { best = d; idx = i; }
        }
        SetSpeedExact(presets[(idx + 1) % presets.Length]);
    }

    private void SetAspectPresetExact(string presetId)
    {
        _activeSession.AspectPresetId = presetId;
        AppServices.Current.PlayerEngine.SetAspectRatio(presetId, _activeSession.CustomAspectRatio);
        UpdateHostBounds();
        SyncAllControlBars();
        ShowFloatingToast($"Aspect: {presetId.Replace("_", ":")}");
    }

    private void CycleAspectQuick()
    {
        string[] presets = ["FIT", "FILL", "STRETCH", "16_9", "21_9", "4_3"];
        int idx = Array.FindIndex(presets, p => p.Equals(_activeSession.AspectPresetId, StringComparison.OrdinalIgnoreCase));
        var next = presets[(idx + 1) % presets.Length];
        SetAspectPresetExact(next);
    }

    private void CycleAudioTrackQuick()
    {
        var eng = AppServices.Current.PlayerEngine;
        var tracks = eng.GetParsedTracks().FindAll(t => t.Type == "audio");
        if (tracks.Count <= 1)
        {
            ShowFloatingToast(tracks.Count == 1 ? $"Audio: {tracks[0].Label}" : "No alternate audio track");
            return;
        }
        int curIdx = tracks.FindIndex(t => t.IsSelected);
        var next = tracks[(curIdx + 1) % tracks.Count];
        eng.SetAudioTrack(next.Id);
        if (!string.IsNullOrWhiteSpace(next.Language))
            _activeSession.SessionAudioLang = next.Language;
        ShowFloatingToast($"Audio: {next.Label}");
    }

    private void ToggleAmbientQuick()
    {
        var p = AppServices.Current.StorageAndPrefs;
        bool next = !p.AmbientLightingEnabled;
        p.SetAmbientPrefs(next, p.AmbientIntensity, p.AmbientMoodId);
        AppServices.Current.PlayerEngine.SetAmbientBackgroundColor(_activeSession.GetAmbientBgHex());
        UpdateAmbientAura();
        UpdateHostBounds();
        SyncAllControlBars();
        ShowFloatingToast(next ? "Ambient Aura: On" : "Ambient Aura: Off");
    }

    private void ResetZoomAndPan()
    {
        _activeSession.ZoomScale = 1.0;
        _activeSession.ZoomPanX = 0;
        _activeSession.ZoomPanY = 0;
        _zoomPanX = 0;
        _zoomPanY = 0;
        AppServices.Current.PlayerEngine.SetVideoZoom(1.0);
        AppServices.Current.PlayerEngine.SetVideoPan(0, 0);
        ShowFloatingToast("Zoom: 100%");
    }

    private void TakeScreenshot()
    {
        var path = AppServices.Current.PlayerEngine.CaptureScreenshot();
        ShowFloatingToast(path is not null ? "Saved Screenshot -> Pictures\\StreamHub" : "Screenshot failed");
    }

    private void RefreshSubtitleActiveFlag()
    {
        _subtitlesActive = AppServices.Current.PlayerEngine.GetParsedTracks().Exists(t => t.Type == "sub" && t.IsSelected);
    }

    private void EnterMiniPlayer() => TryEnterMiniPlayer();

    internal bool TryEnterMiniPlayer()
    {
        if (MainWindow.ActiveInstance is not { } win || _handingOffToMini) return false;
        DockedBottomBar.CloseOpenPopup();
        _fullscreenBarWindow?.ControlBar.CloseOpenPopup();
        _activeContextMenu?.Hide();
        if (SideDrawer.Visibility == Visibility.Visible) CloseSideDrawer();
        _handingOffToMini = true;
        win.StartMiniPlayer(_activeSession);
        return true;
    }

    private void ToggleDrawer(string section)
    {
        if (SideDrawer.Visibility == Visibility.Visible)
        {
            CloseSideDrawer();
            return;
        }
        SideDrawer.ShowSection(string.IsNullOrWhiteSpace(section) ? "playlist" : section, _activeSession);
        SideDrawer.Visibility = Visibility.Visible;
        SyncAllControlBars();
        WakeControls();
    }

    private void CloseSideDrawer()
    {
        SideDrawer.ClearSection();
        SideDrawer.Visibility = Visibility.Collapsed;
        SyncAllControlBars();
        ScheduleAutoHide();
        RestorePlayerKeyboardFocus();
    }

    private void SkipIntro()
    {
        var sec = AppServices.Current.StorageAndPrefs.SkipIntroSeconds;
        AppServices.Current.PlayerEngine.SeekRelative(sec);
        ShowFloatingToast($"Skipped Intro (+{sec}s)");
    }

    private void OnVideoHostMouseInput(WindowBackdropHelper.VideoHostInputEvent input) => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        switch (input.Kind)
        {
            case WindowBackdropHelper.VideoHostInputKind.Move:
                if (DateTimeOffset.UtcNow < _suppressMoveWakeUntilUtc) break;
                WindowBackdropHelper.SetVideoHostCursorHidden(_videoHostHwnd, false);
                var scale = Math.Max(1.0, VideoHostSurface.XamlRoot?.RasterizationScale ?? 1.0);
                MainWindow.ActiveInstance?.RevealFullscreenTitleBarFromVideoHost((input.Y / scale) <= 18);
                WakeControls();
                break;
            case WindowBackdropHelper.VideoHostInputKind.LeftClick:
                if (_contextMenuOpen)
                {
                    _activeContextMenu?.Hide();
                    break;
                }
                _clickDebounceTimer.Stop();
                _clickDebounceTimer.Start();
                break;
            case WindowBackdropHelper.VideoHostInputKind.LeftDoubleClick:
                _clickDebounceTimer.Stop();
                if (AppServices.Current.StorageAndPrefs.PcDoubleClickFullscreen)
                    MainWindow.ActiveInstance?.ToggleFullscreen();
                break;
            case WindowBackdropHelper.VideoHostInputKind.RightClick:
                ShowVideoContextMenu(input.X, input.Y);
                break;
            case WindowBackdropHelper.VideoHostInputKind.MiddleClick:
                if (_activeSession.ZoomScale > 1.02) ResetZoomAndPan();
                else OnMuteToggle();
                break;
            case WindowBackdropHelper.VideoHostInputKind.DragDelta:
                if (_activeSession.ZoomScale > 1.02)
                {
                    double w = Math.Max(200, VideoHostSurface.ActualWidth);
                    double h = Math.Max(150, VideoHostSurface.ActualHeight);
                    _zoomPanX = Math.Clamp(_zoomPanX + (input.X / w) * 0.65, -0.45, 0.45);
                    _zoomPanY = Math.Clamp(_zoomPanY + (input.Y / h) * 0.65, -0.45, 0.45);
                    _activeSession.ZoomPanX = _zoomPanX;
                    _activeSession.ZoomPanY = _zoomPanY;
                    AppServices.Current.PlayerEngine.SetVideoPan(_zoomPanX, _zoomPanY);
                }
                break;
            case WindowBackdropHelper.VideoHostInputKind.MouseBack:
                MainWindow.ActiveInstance?.HandleMouseBack();
                break;
            case WindowBackdropHelper.VideoHostInputKind.Wheel:
                HandleVideoWheel(input.WheelDelta, input.CtrlDown);
                break;
        }
    });

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is Microsoft.UI.Xaml.Controls.Button) return true;
            source = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnVideoSurfacePointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_isUnloaded || !IsLoaded) return;
        var pt = e.GetCurrentPoint(VideoHostSurface);
        if (_surfaceDragActive && pt.Properties.IsLeftButtonPressed && _activeSession.ZoomScale > 1.02)
        {
            var dx = pt.Position.X - _surfaceDragLast.X;
            var dy = pt.Position.Y - _surfaceDragLast.Y;
            _surfaceDragLast = pt.Position;
            if (_surfaceDragged || Math.Abs(pt.Position.X - _surfaceDragStart.X) > 5 || Math.Abs(pt.Position.Y - _surfaceDragStart.Y) > 5)
            {
                _surfaceDragged = true;
                double w = Math.Max(200, VideoHostSurface.ActualWidth);
                double h = Math.Max(150, VideoHostSurface.ActualHeight);
                _zoomPanX = Math.Clamp(_zoomPanX + (dx / w) * 0.65, -0.45, 0.45);
                _zoomPanY = Math.Clamp(_zoomPanY + (dy / h) * 0.65, -0.45, 0.45);
                _activeSession.ZoomPanX = _zoomPanX;
                _activeSession.ZoomPanY = _zoomPanY;
                AppServices.Current.PlayerEngine.SetVideoPan(_zoomPanX, _zoomPanY);
                return;
            }
        }
        if (DateTimeOffset.UtcNow < _suppressMoveWakeUntilUtc) return;
        MainWindow.ActiveInstance?.RevealFullscreenTitleBarFromVideoHost(pt.Position.Y <= 18);
        WakeControls();
    }

    private void OnVideoSurfacePointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_isUnloaded || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        var props = e.GetCurrentPoint(VideoHostSurface).Properties;
        if (props.IsMiddleButtonPressed)
        {
            if (_activeSession.ZoomScale > 1.02) ResetZoomAndPan();
            else OnMuteToggle();
            e.Handled = true;
            return;
        }
        if (props.IsXButton1Pressed)
        {
            MainWindow.ActiveInstance?.HandleMouseBack();
            e.Handled = true;
            return;
        }
        if (props.IsLeftButtonPressed)
        {
            _surfaceDragActive = true;
            _surfaceDragged = false;
            _surfaceDragStart = _surfaceDragLast = e.GetCurrentPoint(VideoHostSurface).Position;
        }
    }

    private void OnVideoSurfacePointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_isUnloaded || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        bool wasDragged = _surfaceDragged;
        _surfaceDragActive = false;
        _surfaceDragged = false;
        if (!wasDragged && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
            e.GetCurrentPoint(VideoHostSurface).Properties.PointerUpdateKind == Microsoft.UI.Input.PointerUpdateKind.LeftButtonReleased)
        {
            if (_contextMenuOpen)
            {
                _activeContextMenu?.Hide();
                return;
            }
            _clickDebounceTimer.Stop();
            _clickDebounceTimer.Start();
        }
    }

    private void OnVideoSurfaceDoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
    {
        if (_isUnloaded || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        _clickDebounceTimer.Stop();
        if (AppServices.Current.StorageAndPrefs.PcDoubleClickFullscreen)
            MainWindow.ActiveInstance?.ToggleFullscreen();
    }

    private void OnVideoSurfaceRightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (_isUnloaded || IsInsideButton(e.OriginalSource as DependencyObject) || VideoHostSurface.XamlRoot is null) return;
        e.Handled = true;
        var scale = Math.Max(1.0, VideoHostSurface.XamlRoot.RasterizationScale);
        var pos = e.GetPosition(VideoHostSurface);
        double cw = Math.Max(1, VideoHostSurface.ActualWidth * scale);
        double ch = Math.Max(1, VideoHostSurface.ActualHeight * scale);
        double? tr = _activeSession.ResolveTargetAspectRatio(AppServices.Current.PlayerEngine.GetNativeVideoAspect());
        double sw = cw, sh = ch;
        if (tr is { } ratio && ratio > 0.1)
        {
            if (cw / ch > ratio) { sh = ch; sw = ch * ratio; }
            else { sw = cw; sh = cw / ratio; }
        }
        int hostPxX = (int)Math.Round(pos.X * scale - (cw - sw) / 2.0);
        int hostPxY = (int)Math.Round(pos.Y * scale - (ch - sh) / 2.0);
        ShowVideoContextMenu(hostPxX, hostPxY);
    }

    private void OnVideoSurfacePointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (_isUnloaded) return;
        var pt = e.GetCurrentPoint(VideoHostSurface);
        bool ctrlDown = (e.KeyModifiers & global::Windows.System.VirtualKeyModifiers.Control) != 0;
        HandleVideoWheel(pt.Properties.MouseWheelDelta, ctrlDown);
        e.Handled = true;
    }

    private void ShowVideoContextMenu(int hostPxX, int hostPxY)
    {
        if (VideoHostSurface.XamlRoot is null) return;
        _activeContextMenu?.Hide();

        var eng = AppServices.Current.PlayerEngine;
        var win = MainWindow.ActiveInstance;
        var menu = Player.Sheets.VideoContextMenuBuilder.Build(
            _activeSession,
            eng.IsPaused,
            SideDrawer.Visibility == Visibility.Visible,
            win?.IsPinnedAlwaysOnTop == true,
            OnTransportBarAction,
            SetSpeedExact,
            SetAspectPresetExact,
            ResetZoomAndPan,
            () => { win?.TogglePinAlwaysOnTop(); NotifyPinStateChanged(win?.IsPinnedAlwaysOnTop == true); },
            TakeScreenshot,
            () => InvokeQuickMenuCommand("stats"));

        menu.Opening += (_, _) => { _contextMenuOpen = true; WakeControls(); };
        menu.Closed += (_, _) => { _contextMenuOpen = false; ScheduleAutoHide(); RestorePlayerKeyboardFocus(); };
        _activeContextMenu = menu;

        var scale = Math.Max(1.0, VideoHostSurface.XamlRoot.RasterizationScale);
        var hostOrigin = VideoHostSurface.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        double cw = Math.Max(1, VideoHostSurface.ActualWidth * scale);
        double ch = Math.Max(1, VideoHostSurface.ActualHeight * scale);
        double? tr = _activeSession.ResolveTargetAspectRatio(eng.GetNativeVideoAspect());
        double sw = cw, sh = ch;
        if (tr is { } ratio && ratio > 0.1)
        {
            if (cw / ch > ratio) { sh = ch; sw = ch * ratio; }
            else { sw = cw; sh = cw / ratio; }
        }
        double dipX = ((cw - sw) / 2.0 + hostPxX) / scale;
        double dipY = ((ch - sh) / 2.0 + hostPxY) / scale;
        _ = hostOrigin;
        menu.ShowAt(VideoHostSurface, new global::Windows.Foundation.Point(
            Math.Clamp(dipX, 8, Math.Max(8, VideoHostSurface.ActualWidth - 8)),
            Math.Clamp(dipY, 8, Math.Max(8, VideoHostSurface.ActualHeight - 8))));
    }

    private void HandleVideoWheel(int wheelDelta, bool ctrlDown)
    {
        int steps = wheelDelta >= 0 ? 1 : -1;
        if (ctrlDown)
        {
            _activeSession.ZoomScale = Math.Clamp(Math.Round(_activeSession.ZoomScale + (steps * 0.1), 2), 1.0, 3.0);
            AppServices.Current.PlayerEngine.SetVideoZoom(_activeSession.ZoomScale);
            if (_activeSession.ZoomScale <= 1.01)
            {
                _zoomPanX = 0;
                _zoomPanY = 0;
                _activeSession.ZoomPanX = 0;
                _activeSession.ZoomPanY = 0;
                AppServices.Current.PlayerEngine.SetVideoPan(0, 0);
            }
            SyncTopOverlayMeta();
            ShowFloatingToast($"Zoom {(int)Math.Round(_activeSession.ZoomScale * 100)}%");
            return;
        }

        if (AppServices.Current.StorageAndPrefs.PcMouseWheelAction.Equals("Seek", StringComparison.OrdinalIgnoreCase))
        {
            var s = steps * 5;
            AppServices.Current.PlayerEngine.SeekRelative(s);
            ShowFloatingToast($"{(s > 0 ? "+" : "")}{s}s");
        }
        else
        {
            OnVolumeDelta(steps * 5);
        }
    }

    private void BindInputHandlers()
    {
        if (MainWindow.ActiveInstance is { } win)
        {
            win.Keyboard.CanHold2xProvider = () =>
                !_isUnloaded && !AppServices.Current.PlayerEngine.IsPaused && AppServices.Current.StorageAndPrefs.HoldTo2xEnabled;
            win.Keyboard.PlayPauseRequested += TogglePlayPause;
            win.Keyboard.HoldSpeedChanged += OnHoldSpeedChanged;
            win.Keyboard.SeekRequested += OnKeyboardSeekRequested;
            win.Keyboard.VolumeDeltaRequested += OnVolumeDelta;
            win.Keyboard.MuteToggleRequested += OnMuteToggle;
            win.Keyboard.SpeedDeltaRequested += OnKeyboardSpeedDeltaRequested;
            win.Keyboard.FrameStepRequested += OnKeyboardFrameStepRequested;
            win.Keyboard.SubtitlesToggleRequested += ToggleSubtitlesQuick;
            win.Keyboard.MiniPlayerToggleRequested += EnterMiniPlayer;
            win.Keyboard.PlaylistToggleRequested += OnKeyboardPlaylistToggle;
            win.Keyboard.SpeedResetRequested += OnKeyboardSpeedReset;
            win.Keyboard.ScreenshotRequested += TakeScreenshot;
            win.Keyboard.PrevEpisodeRequested += OnKeyboardPrevEpisode;
            win.Keyboard.NextEpisodeRequested += OnKeyboardNextEpisode;
            win.FullscreenChanged += OnFullscreenChanged;
            win.BoundsChanged += OnOwnerBoundsChanged;
            win.Gamepad.ActionTriggered += OnGamepadAction;
        }
        var smtc = AppServices.Current.MediaTransport;
        smtc.PlayRequested += OnSmtcPlay;
        smtc.PauseRequested += OnSmtcPause;
        smtc.NextRequested += OnSmtcNext;
        smtc.PreviousRequested += OnSmtcPrevious;
    }

    private void OnSmtcPlay() => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        AppServices.Current.PlayerEngine.SetPaused(false);
        UpdateSmtcMetadata();
        SyncAllControlBars();
        ScheduleAutoHide();
    });

    private void OnSmtcPause() => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        AppServices.Current.PlayerEngine.SetPaused(true);
        _activeSession.SaveCurrentProgress();
        UpdateSmtcMetadata();
        SyncAllControlBars();
        WakeControls();
    });

    private void OnSmtcNext() => _uiQueue.TryEnqueue(() =>
    {
        if (!_isUnloaded && _activeSession.CanGoNext) _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex + 1);
    });

    private void OnSmtcPrevious() => _uiQueue.TryEnqueue(() =>
    {
        if (!_isUnloaded && _activeSession.CanGoPrevious) _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex - 1);
    });

    private void ToggleSubtitlesQuick()
    {
        if (_isUnloaded) return;
        var eng = AppServices.Current.PlayerEngine;
        var subs = eng.GetParsedTracks().FindAll(t => t.Type == "sub");
        var active = subs.Find(t => t.IsSelected);
        if (active is not null)
        {
            _lastSubTrackId = active.Id;
            eng.SetSubtitleTrack("no");
            _activeSession.SessionSubMode = "no";
            _subtitlesActive = false;
            ShowFloatingToast("Subtitles: Off");
        }
        else if (subs.Count > 0)
        {
            var target = subs.Find(t => t.Id == _lastSubTrackId) ?? subs[0];
            eng.SetSubtitleTrack(target.Id);
            _activeSession.SessionSubMode = !string.IsNullOrWhiteSpace(target.Language) ? target.Language : "auto";
            _subtitlesActive = true;
            ShowFloatingToast($"Subtitles: {target.Label}");
        }
        else
        {
            ShowFloatingToast("No subtitles loaded");
        }
        SyncAllControlBars();
    }

    private void OnKeyboardPlaylistToggle() => ToggleDrawer("playlist");
    private void OnKeyboardSpeedReset() => SetSpeedExact(1.0);
    private void OnKeyboardPrevEpisode() => StepEpisode(-1);
    private void OnKeyboardNextEpisode() => StepEpisode(1);

    private void OnKeyboardSeekRequested(double delta)
    {
        if (_isUnloaded) return;
        var actual = Math.Abs(delta - 10) < 0.1 ? AppServices.Current.StorageAndPrefs.PcArrowSeekSeconds
            : (Math.Abs(delta + 10) < 0.1 ? -AppServices.Current.StorageAndPrefs.PcArrowSeekSeconds : delta);
        AppServices.Current.PlayerEngine.SeekRelative(actual);
        ShowFloatingToast($"{(actual > 0 ? "+" : "")}{actual:F0}s");
        WakeControls();
    }

    private void OnKeyboardSpeedDeltaRequested(double delta)
    {
        if (_isUnloaded) return;
        var eng = AppServices.Current.PlayerEngine;
        eng.SetSpeed(eng.CurrentSpeed + delta);
        SyncAllControlBars();
        ShowFloatingToast($"Speed: {eng.CurrentSpeed:0.##}x");
    }

    private void OnKeyboardFrameStepRequested(bool fwd)
    {
        if (!_isUnloaded) AppServices.Current.PlayerEngine.StepFrame(fwd);
    }

    private void OnOwnerBoundsChanged() => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        UpdateHostBounds();
        RepositionOwnedOverlays();
        SyncOverlayVisibility();
    });

    private void UnbindInputHandlers()
    {
        if (MainWindow.ActiveInstance is { } win)
        {
            win.Keyboard.ResetHoldState();
            win.Keyboard.CanHold2xProvider = null;
            win.Keyboard.PlayPauseRequested -= TogglePlayPause;
            win.Keyboard.HoldSpeedChanged -= OnHoldSpeedChanged;
            win.Keyboard.SeekRequested -= OnKeyboardSeekRequested;
            win.Keyboard.VolumeDeltaRequested -= OnVolumeDelta;
            win.Keyboard.MuteToggleRequested -= OnMuteToggle;
            win.Keyboard.SpeedDeltaRequested -= OnKeyboardSpeedDeltaRequested;
            win.Keyboard.FrameStepRequested -= OnKeyboardFrameStepRequested;
            win.Keyboard.SubtitlesToggleRequested -= ToggleSubtitlesQuick;
            win.Keyboard.MiniPlayerToggleRequested -= EnterMiniPlayer;
            win.Keyboard.PlaylistToggleRequested -= OnKeyboardPlaylistToggle;
            win.Keyboard.SpeedResetRequested -= OnKeyboardSpeedReset;
            win.Keyboard.ScreenshotRequested -= TakeScreenshot;
            win.Keyboard.PrevEpisodeRequested -= OnKeyboardPrevEpisode;
            win.Keyboard.NextEpisodeRequested -= OnKeyboardNextEpisode;
            win.FullscreenChanged -= OnFullscreenChanged;
            win.BoundsChanged -= OnOwnerBoundsChanged;
            win.Gamepad.ActionTriggered -= OnGamepadAction;
        }
        var smtc = AppServices.Current.MediaTransport;
        smtc.PlayRequested -= OnSmtcPlay;
        smtc.PauseRequested -= OnSmtcPause;
        smtc.NextRequested -= OnSmtcNext;
        smtc.PreviousRequested -= OnSmtcPrevious;

        var eng = AppServices.Current.PlayerEngine;
        eng.TelemetryUpdated -= OnTelemetryUpdated;
        eng.FileLoaded -= OnFileLoaded;
        eng.EndReached -= OnEndReached;
        eng.PlaybackError -= OnEnginePlaybackError;
        eng.TrackListChanged -= OnTrackListChanged;
    }

    private void OnHoldSpeedChanged(bool active)
    {
        var eng = AppServices.Current.PlayerEngine;
        if (active)
        {
            if (_isHoldingSpeed) return;
            _isHoldingSpeed = true;
            _preHoldSpeed = eng.CurrentSpeed;
            var holdSpd = AppServices.Current.StorageAndPrefs.HoldTo2xSpeed;
            eng.SetSpeed(holdSpd);
            _toastActive = false;
            _topPillWindow?.ShowMessage($"{holdSpd:0.#}x Hold Speed", "HOLD", borderHex: "#AAD0BCFF");
        }
        else
        {
            if (!_isHoldingSpeed) return;
            _isHoldingSpeed = false;
            eng.SetSpeed(_preHoldSpeed);
            _topPillWindow?.HidePill();
            ShowFloatingToast($"Restored {_preHoldSpeed:0.##}x");
        }
        SyncAllControlBars();
    }

    private void TogglePlayPause()
    {
        var eng = AppServices.Current.PlayerEngine;
        eng.TogglePause();
        if (eng.IsPaused)
        {
            _activeSession.SaveCurrentProgress();
            WakeControls();
        }
        else ScheduleAutoHide();
        UpdateSmtcMetadata();
        SyncAllControlBars();
    }

    private void OnMuteToggle()
    {
        _isMuted = !_isMuted;
        AppServices.Current.PlayerEngine.SetMute(_isMuted);
        SyncAllControlBars();
        ShowFloatingToast(_isMuted ? "Muted" : "Unmuted");
    }

    private void OnVolumeDelta(int delta)
    {
        var maxCap = AppServices.Current.StorageAndPrefs.VolumeBoostEnabled ? 200 : 100;
        var next = Math.Clamp(AppServices.Current.PlayerEngine.CurrentVolume + delta, 0, maxCap);
        AppServices.Current.PlayerEngine.SetVolume(next);
        var p = AppServices.Current.StorageAndPrefs;
        p.SetAudioPlayerPrefs(p.AudioProfile, p.AudioDelayMs, next);
        SyncAllControlBars();
        ShowFloatingToast(next > 100 ? $"Volume Boost: {next}%" : $"Volume: {next}%");
    }

    private void OnGamepadAction(GamepadAction action) => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        switch (action)
        {
            case GamepadAction.Primary: TogglePlayPause(); break;
            case GamepadAction.SeekForward: AppServices.Current.PlayerEngine.SeekRelative(15); break;
            case GamepadAction.SeekBackward: AppServices.Current.PlayerEngine.SeekRelative(-15); break;
            case GamepadAction.VolumeUp: OnVolumeDelta(10); break;
            case GamepadAction.VolumeDown: OnVolumeDelta(-10); break;
            case GamepadAction.NextEpisode: if (_activeSession.CanGoNext) _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex + 1); break;
            case GamepadAction.PreviousEpisode: if (_activeSession.CanGoPrevious) _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex - 1); break;
            case GamepadAction.ToggleHud:
                if (_controlsVisible) { _controlsVisible = false; SyncOverlayVisibility(); }
                else WakeControls();
                break;
            case GamepadAction.Back:
                if (!TryHandleEscape()) MainWindow.ActiveInstance?.HandleMouseBack();
                break;
        }
    });

    private void OnFullscreenChanged(bool isFs)
    {
        try { DockedBottomBar.CloseOpenPopup(); } catch { }
        try { _fullscreenBarWindow?.ControlBar.CloseOpenPopup(); } catch { }
        _hoverBottomBar = false;
        _lastFsBarPx = default;
        DockedBottomBar.Visibility = isFs ? Visibility.Collapsed : Visibility.Visible;
        DockedBottomBar.SetHostVisible(!isFs);
        _fullscreenBarWindow?.ControlBar.SetHostVisible(isFs);
        _controlsVisible = true;
        RepositionOwnedOverlays();
        SyncOverlayVisibility();
        ScheduleAutoHide();
    }

    private void OnEpisodeChanged() => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        _firstFrameReady = false;
        ShowLoadingBackdrop();
        _advisoryWindow?.BindItem(_activeSession.CurrentItem);
        if (AppServices.Current.StorageAndPrefs.ContentWarningsEnabled && _advisoryWindow?.HasAdvisoryRows == true)
            _advisoryUntilUtc = DateTimeOffset.UtcNow.AddSeconds(7.0);
        else
            _advisoryUntilUtc = DateTimeOffset.MinValue;
        SyncTopOverlayMeta();
        UpdateSmtcMetadata();
        SyncAllControlBars();
        SideDrawer.RefreshIfOpen();
    });

    private void OnFileLoaded() => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        _firstFrameReady = true;
        LoadingBackdropOverlay.Visibility = Visibility.Collapsed;
        PlaybackErrorOverlay.Visibility = Visibility.Collapsed;
        _stallStartedUtc = DateTimeOffset.MinValue;
        UpdateAmbientAura();
        UpdateHostBounds();
        if (_activeSession.PendingResumeSec > 5.0)
        {
            _smartResumeUntilUtc = DateTimeOffset.UtcNow.AddSeconds(7.5);
            _smartResumeWindow?.ShowResume(_activeSession.PendingResumeSec);
        }
        UpdateSmtcMetadata();
        SyncAllControlBars();
        SideDrawer.RefreshIfOpen();
    });

    private void OnTrackListChanged() => _uiQueue.TryEnqueue(() =>
    {
        if (!_isUnloaded)
        {
            RefreshSubtitleActiveFlag();
            SyncAllControlBars();
            SideDrawer.RefreshIfOpen();
        }
    });

    private void OnEndReached() => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        _activeSession.SaveCurrentProgress(forceCompleted: true);
        if (AppServices.Current.StorageAndPrefs.AutoPlayNextEpisode && _activeSession.CanGoNext)
            _activeSession.SwitchEpisode(_activeSession.CurrentEpisodeIndex + 1);
    });

    private void OnEnginePlaybackError(int errCode, string message) => _uiQueue.TryEnqueue(() =>
    {
        if (_isUnloaded) return;
        var resumePos = Math.Max(0, AppServices.Current.PlayerEngine.PositionSec);
        if (!_activeSession.TryFailoverStream(resumePos, message))
            ShowPlaybackError($"Playback failed (code {errCode}): {message}");
    });

    private void OnStreamErrorOccurred(string message) => _uiQueue.TryEnqueue(() =>
    {
        if (!_isUnloaded) ShowPlaybackError(message);
    });

    private void ShowPlaybackError(string message)
    {
        _firstFrameReady = true;
        LoadingBackdropOverlay.Visibility = Visibility.Collapsed;
        _stallStartedUtc = DateTimeOffset.MinValue;
        AppServices.Current.PlayerEngine.SetPaused(true);
        _topPillWindow?.HidePill();
        WindowBackdropHelper.SetHwndVisibilityNoActivate(_videoHostHwnd, false);
        PlaybackErrorText.Text = message;
        PlaybackErrorOverlay.Visibility = Visibility.Visible;
        SyncAllControlBars();
        WakeControls();
    }

    private void OnRetryStreamClicked(object sender, RoutedEventArgs e)
    {
        PlaybackErrorOverlay.Visibility = Visibility.Collapsed;
        _firstFrameReady = false;
        ShowLoadingBackdrop();
        _activeSession.LoadCurrentIntoEngine();
    }

    private void ShowLoadingBackdrop()
    {
        var item = _activeSession.CurrentItem;
        var bgUrl = !string.IsNullOrWhiteSpace(item?.BannerUrl)
            ? item!.BannerUrl
            : item?.PosterUrl;
        if (!string.IsNullOrWhiteSpace(bgUrl))
            ImageDiskCacheService.BindImage(LoadingBackdropImage, bgUrl);
        else
            LoadingBackdropImage.Source = null;

        LoadingBackdropOverlay.Visibility = Visibility.Visible;
        WindowBackdropHelper.SetHwndVisibilityNoActivate(_videoHostHwnd, false);
    }

    private void OnErrorBackClicked(object sender, RoutedEventArgs e) => ExitPlayer();

    private string _lastPillKey = string.Empty;
    private (int x, int y, int w, int h) _lastTopPillPx;
    private (int x, int y, int w, int h) _lastFsBarPx;
    private (int x, int y, int w, int h) _lastNightShieldPx;

    private PlayerTelemetry? _pendingTelemetry;
    private int _telemetryQueued;

    private void OnTelemetryUpdated(PlayerTelemetry t)
    {
        System.Threading.Volatile.Write(ref _pendingTelemetry, t);
        if (System.Threading.Interlocked.Exchange(ref _telemetryQueued, 1) != 0) return;
        if (!_uiQueue.TryEnqueue(() =>
        {
            System.Threading.Interlocked.Exchange(ref _telemetryQueued, 0);
            if (_isUnloaded) return;
            var latest = System.Threading.Volatile.Read(ref _pendingTelemetry);
            if (latest is not null) ApplyTelemetryUpdate(latest);
        }))
        {
            System.Threading.Interlocked.Exchange(ref _telemetryQueued, 0);
        }
    }

    private void ApplyTelemetryUpdate(PlayerTelemetry t)
    {
        if (_isUnloaded) return;
        SyncAllControlBars();

        // Background Binge Pre-warming strictly gated at >= 65% progress AND >= 30s runway (100% bandwidth exclusivity)
        if (_activeSession.CanGoNext && t.DurationSec > 10)
        {
            var ratio = t.PositionSec / t.DurationSec;
            var nextEp = _activeSession.NormalizedEpisodes[_activeSession.CurrentEpisodeIndex + 1];
            var nextUrl = string.IsNullOrWhiteSpace(nextEp.StreamUrl) ? nextEp.MirrorStreamUrl : nextEp.StreamUrl;
            AppServices.Current.StreamPrewarm.PrewarmNextIfEligible(ratio, t.CacheDurationSec, nextUrl);
        }

        if (!_overlaysPositionedOnce) return;

        bool errorShown = PlaybackErrorOverlay.Visibility == Visibility.Visible;
        bool scrubActive = _scrubHoverActive || DockedBottomBar.IsScrubbing || (_fullscreenBarWindow?.ControlBar.IsScrubbing == true);
        bool toastBlocking = _toastActive && DateTimeOffset.UtcNow <= _toastUntilUtc;
        bool connectingOrBuffering = _firstFrameReady && !errorShown && !scrubActive && !t.IsPaused && !toastBlocking &&
            (AppServices.Current.PlayerEngine.DurationSec <= 1.5 || (t.IsBuffering && t.CacheDurationSec < 10.0));
        // Center-Top Cyber Radar Buffering HUD (Inviolable TopCenter anchor; suppressed >=10s healthy buffer)
        if (connectingOrBuffering)
        {
            var kbps = t.DownloadSpeedBytesPerSec / 1024.0;
            var spd = kbps >= 1024 ? $"{kbps / 1024.0:F1} MB/s" : (kbps > 0 ? $"{kbps:F0} KB/s" : "Connecting...");
            var key = $"BUF|{spd}|{t.CacheDurationSec:F0}";
            if (key != _lastPillKey)
            {
                _lastPillKey = key;
                _topPillWindow?.ShowMessage($"BUFFERING · {spd}", $"{t.CacheDurationSec:F0}s", showSpinner: true);
                PositionTopPillWindow();
            }
        }
        else if (_toastActive && DateTimeOffset.UtcNow > _toastUntilUtc)
        {
            _toastActive = false;
            if (_isHoldingSpeed)
            {
                var key = $"HOLD|{AppServices.Current.StorageAndPrefs.HoldTo2xSpeed:0.#}";
                if (key != _lastPillKey)
                {
                    _lastPillKey = key;
                    _topPillWindow?.ShowMessage($"{AppServices.Current.StorageAndPrefs.HoldTo2xSpeed:0.#}x Hold Speed", "HOLD", borderHex: "#55D0BCFF");
                    PositionTopPillWindow();
                }
            }
            else if (_lastPillKey.Length > 0)
            {
                _lastPillKey = string.Empty;
                _topPillWindow?.HidePill();
            }
        }
        else if (!_toastActive && _topPillWindow is not null)
        {
            if (_isHoldingSpeed)
            {
                var key = $"HOLD|{AppServices.Current.StorageAndPrefs.HoldTo2xSpeed:0.#}";
                if (key != _lastPillKey)
                {
                    _lastPillKey = key;
                    _topPillWindow.ShowMessage($"{AppServices.Current.StorageAndPrefs.HoldTo2xSpeed:0.#}x Hold Speed", "HOLD", borderHex: "#55D0BCFF");
                    PositionTopPillWindow();
                }
            }
            else if (_lastPillKey.Length > 0)
            {
                _lastPillKey = string.Empty;
                _topPillWindow.HidePill();
            }
        }
    }

    private void RefreshPeriodicHud()
    {
        if (_isUnloaded || !IsLoaded) return;
        SyncStatsWindow();
        RepositionOwnedOverlays();

        var p = AppServices.Current.StorageAndPrefs;
        var eng = AppServices.Current.PlayerEngine;
        DevicePowerHelper.SetDisplayKeepAwake(!eng.IsPaused || p.KeepAwakeWhenPaused);

        if (p.AmbientLightingEnabled)
        {
            _ambientPhase = (_ambientPhase + 0.12) % (Math.PI * 2.0);
            UpdateAmbientAura();
        }

        // Periodic 10s watch-progress persistence + 0s buffer stall watchdog
        var nowUtc = DateTimeOffset.UtcNow;
        if (!eng.IsPaused && eng.PositionSec > 3.0 && (nowUtc - _lastProgressSaveUtc).TotalSeconds >= 10.0)
        {
            _lastProgressSaveUtc = nowUtc;
            _activeSession.SaveCurrentProgress();
            var cat = !string.IsNullOrWhiteSpace(_activeSession.CurrentItem?.Category)
                ? _activeSession.CurrentItem!.Category
                : _activeSession.CurrentItem?.Type;
            AppServices.Current.ProfileSync.RecordWatchTime(10_000L, cat);
        }

        bool errorShown = PlaybackErrorOverlay.Visibility == Visibility.Visible;
        double stallThresholdSec = eng.DurationSec > 1.0 ? 6.0 : 15.0;
        if (!errorShown && !eng.IsPaused && eng.IsBuffering && eng.CacheDurationSec < 1.0 && eng.DownloadSpeedBytesPerSec < 20_000)
        {
            if (_stallStartedUtc == DateTimeOffset.MinValue) _stallStartedUtc = nowUtc;
            else if ((nowUtc - _stallStartedUtc).TotalSeconds >= stallThresholdSec)
            {
                _stallStartedUtc = DateTimeOffset.MinValue;
                _activeSession.TryFailoverStream(eng.PositionSec, eng.DurationSec > 1.0 ? "Stream stalled at 0s buffer" : "Stream timed out opening media");
            }
        }
        else
        {
            _stallStartedUtc = DateTimeOffset.MinValue;
        }

        if (_toastActive && nowUtc > _toastUntilUtc)
        {
            _toastActive = false;
            if (!_isHoldingSpeed && _lastPillKey.StartsWith("TOAST|", StringComparison.Ordinal))
            {
                _lastPillKey = string.Empty;
                _topPillWindow?.HidePill();
            }
        }

        bool minimized = MainWindow.ActiveInstance is not { } win || WindowBackdropHelper.IsWindowMinimized(win);
        if (_nightShieldWindow is not null)
            WindowBackdropHelper.ShowWindowNoActivate(_nightShieldWindow, !minimized && p.NightShieldEnabled);

        bool showAdvisory = !minimized
            && p.ContentWarningsEnabled
            && _advisoryWindow?.HasAdvisoryRows == true
            && DateTimeOffset.UtcNow < _advisoryUntilUtc;
        if (_advisoryWindow is not null)
            WindowBackdropHelper.ShowWindowNoActivate(_advisoryWindow, showAdvisory);

        bool showResume = !minimized && !_scrubHoverActive && DateTimeOffset.UtcNow < _smartResumeUntilUtc;
        if (_smartResumeWindow is not null && !showResume)
            _smartResumeWindow.HidePill();

        if (_activeSession.SleepEndsAtUtc is { } end && DateTimeOffset.UtcNow >= end)
        {
            _activeSession.SetSleepTimer(0);
            eng.SetPaused(true);
            UpdateSmtcMetadata();
            ShowFloatingToast("Sleep Timer Paused Playback");
        }
    }

    private void SyncAllControlBars()
    {
        var eng = AppServices.Current.PlayerEngine;
        var p = AppServices.Current.StorageAndPrefs;
        void Apply(PlayerTransportBarControl bar) => bar.SyncState(
            eng.PositionSec, eng.DurationSec, eng.CacheDurationSec, eng.IsPaused,
            _activeSession.CanGoPrevious, _activeSession.CanGoNext,
            p.PcArrowSeekSeconds, p.SkipIntroSeconds,
            eng.CurrentVolume, _isMuted, eng.CurrentSpeed,
            _activeSession.AspectPresetId.Replace("_", ":"), p.AmbientLightingEnabled,
            _subtitlesActive, SideDrawer.Visibility == Visibility.Visible,
            p.VolumeBoostEnabled);

        Apply(DockedBottomBar);
        if (_fullscreenBarWindow is not null) Apply(_fullscreenBarWindow.ControlBar);
    }

    private void SyncTopOverlayMeta()
    {
        MainWindow.ActiveInstance?.SetPlayerHeaderTitle(_activeSession.BuildTopTitleText(includeCounter: true));
    }

    private void UpdateSmtcMetadata()
    {
        var item = _activeSession.CurrentItem;
        if (item is null) return;
        var ep = _activeSession.CurrentEpisode;
        var sub = _activeSession.IsMovie
            ? item.Category
            : $"S{Math.Max(1, ep?.SeasonNumber ?? 1)} E{ep?.EpisodeNumber ?? (_activeSession.CurrentEpisodeIndex + 1)} · {ep?.Title ?? ""}";
        AppServices.Current.MediaTransport.UpdateNowPlaying(item.Title, sub, !AppServices.Current.PlayerEngine.IsPaused);
    }

    private void SyncStatsWindow()
    {
        if (_statsWindow is null || !_overlaysPositionedOnce) return;
        bool minimized = MainWindow.ActiveInstance is not { } win || WindowBackdropHelper.IsWindowMinimized(win);
        if (_activeSession.StatsForNerdsEnabled && !minimized)
        {
            WindowBackdropHelper.ShowWindowNoActivate(_statsWindow, true);
            if (_fetchingStats) return;
            _fetchingStats = true;
            var audioProfile = AppServices.Current.StorageAndPrefs.AudioProfile;
            var audioDelayMs = AppServices.Current.StorageAndPrefs.AudioDelayMs;
            var speed = AppServices.Current.PlayerEngine.CurrentSpeed;
            var aspect = _activeSession.AspectPresetId.Replace("_", ":");
            var zoom = _activeSession.ZoomScale;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var snap = AppServices.Current.PlayerEngine.GetStatsSnapshot();
                    _uiQueue.TryEnqueue(() =>
                    {
                        if (!_isUnloaded && _statsWindow is not null && _activeSession.StatsForNerdsEnabled)
                            _statsWindow.UpdateStats(snap, audioProfile, audioDelayMs, speed, aspect, zoom, "256 MB Disk Proxy");
                    });
                }
                catch { }
                finally { _fetchingStats = false; }
            });
        }
        else
        {
            WindowBackdropHelper.ShowWindowNoActivate(_statsWindow, false);
        }
    }

    private void ShowFloatingToast(string msg)
    {
        if (!_overlaysPositionedOnce)
        {
            _pendingStartupToast = msg;
            return;
        }
        _toastActive = true;
        _toastUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(1500);
        _lastPillKey = $"TOAST|{msg}";
        _topPillWindow?.ShowMessage(msg);
        PositionTopPillWindow();
    }

    private bool CanAutoHideHud() =>
        !AppServices.Current.PlayerEngine.IsPaused &&
        !IsAnyHudHovered &&
        !DockedBottomBar.IsScrubbing &&
        (_fullscreenBarWindow?.ControlBar.IsScrubbing != true) &&
        MainWindow.ActiveInstance?.IsPotMenuOpen != true &&
        SideDrawer.Visibility != Visibility.Visible;

    private void WakeControls()
    {
        _controlsVisible = true;
        WindowBackdropHelper.SetVideoHostCursorHidden(_videoHostHwnd, false);
        SyncOverlayVisibility();
        ScheduleAutoHide();
    }

    private void ScheduleAutoHide()
    {
        _autoHideTimer.Stop();
        if (!CanAutoHideHud()) return;
        bool isFs = MainWindow.ActiveInstance?.IsFullscreen == true;
        _autoHideTimer.Interval = TimeSpan.FromMilliseconds(isFs ? 1800 : 2400);
        _autoHideTimer.Start();
    }

    private void SyncOverlayVisibility()
    {
        if (!_overlaysPositionedOnce || MainWindow.ActiveInstance is not { } owner) return;
        bool minimized = WindowBackdropHelper.IsWindowMinimized(owner);
        bool showVideoStage = !minimized && _firstFrameReady && PlaybackErrorOverlay.Visibility != Visibility.Visible;
        WindowBackdropHelper.SetHwndVisibilityNoActivate(_videoHostHwnd, showVideoStage);

        bool isFs = owner.IsFullscreen;
        DockedBottomBar.SetHostVisible(!isFs && !minimized);
        bool showFsBar = !minimized && isFs && (_controlsVisible || SideDrawer.Visibility == Visibility.Visible);
        if (!showFsBar)
            _hoverBottomBar = false;
        if (_fullscreenBarWindow is not null)
        {
            _fullscreenBarWindow.ControlBar.SetHostVisible(showFsBar);
            if (!showFsBar)
                _suppressMoveWakeUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(300);
            WindowBackdropHelper.ShowWindowNoActivate(_fullscreenBarWindow, showFsBar);
        }
        if (_nightShieldWindow is not null)
            WindowBackdropHelper.ShowWindowNoActivate(_nightShieldWindow, !minimized && AppServices.Current.StorageAndPrefs.NightShieldEnabled);

        if (minimized)
        {
            if (_topPillWindow is not null) WindowBackdropHelper.ShowWindowNoActivate(_topPillWindow, false);
            if (_statsWindow is not null) WindowBackdropHelper.ShowWindowNoActivate(_statsWindow, false);
            if (_advisoryWindow is not null) WindowBackdropHelper.ShowWindowNoActivate(_advisoryWindow, false);
            if (_smartResumeWindow is not null) _smartResumeWindow.HidePill();
            if (_scrubTooltipWindow is not null) _scrubTooltipWindow.HideTooltip();
        }

        bool hideCursor = !minimized && isFs && !_controlsVisible && SideDrawer.Visibility != Visibility.Visible && !IsAnyHudHovered && !_scrubHoverActive;
        if (hideCursor)
            _suppressMoveWakeUntilUtc = DateTimeOffset.UtcNow.AddMilliseconds(300);
        WindowBackdropHelper.SetVideoHostCursorHidden(_videoHostHwnd, hideCursor);
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_isUnloaded) return;
        UpdateHostBounds();
        RepositionOwnedOverlays();
    }

    private void OnVideoSurfaceResized(object sender, SizeChangedEventArgs e)
    {
        if (_isUnloaded || !IsLoaded) return;
        UpdateHostBounds();
        RepositionOwnedOverlays();
    }

    private (double ScaleX, double ScaleY) GetClientScale(MainWindow owner)
    {
        double fallback = 1.0;
        if (_isUnloaded || !IsLoaded) return (fallback, fallback);
        try
        {
            fallback = VideoHostSurface.XamlRoot?.RasterizationScale ?? 1.0;
            if (owner.Content is FrameworkElement root && root.ActualWidth > 10 && root.ActualHeight > 10)
            {
                var (cpxW, cpxH) = WindowBackdropHelper.GetClientSizePx(owner);
                if (cpxW > 10 && cpxH > 10)
                    return (cpxW / root.ActualWidth, cpxH / root.ActualHeight);
            }
        }
        catch { }
        return (fallback, fallback);
    }

    private (int X, int Y, int Width, int Height) ComputeInitialHostRect(MainWindow owner)
    {
        var scale = Math.Max(1.0, WindowBackdropHelper.GetRasterizationScale(owner));
        var (clientW, clientH) = WindowBackdropHelper.GetClientSizePx(owner);
        if (clientW < 100 || clientH < 100)
            return (0, 36, 960, 540);

        bool isFs = owner.IsFullscreen;
        int titleH = isFs ? 0 : (int)Math.Round(36.0 * scale);
        int barH = 0;
        if (!isFs)
        {
            double barDip = DockedBottomBar.ActualHeight > 10 ? DockedBottomBar.ActualHeight : 0;
            if (barDip <= 10)
            {
                DockedBottomBar.Measure(new global::Windows.Foundation.Size(Math.Max(320.0, clientW / scale), 240.0));
                barDip = DockedBottomBar.DesiredSize.Height;
            }
            if (barDip <= 10) barDip = 74.0;
            barH = (int)Math.Round(barDip * scale);
        }

        double cw = Math.Max(1, clientW);
        double ch = Math.Max(1, clientH - titleH - barH);
        return FitVideoStageRect(0, titleH, cw, ch);
    }

    private (int X, int Y, int Width, int Height) FitVideoStageRect(double cx, double cy, double cw, double ch)
    {
        double? targetRatio = _activeSession.ResolveTargetAspectRatio(AppServices.Current.PlayerEngine.GetNativeVideoAspect());
        double stageW = cw, stageH = ch;
        if (targetRatio is { } tr && tr > 0.1)
        {
            if (cw / ch > tr)
            {
                stageH = ch;
                stageW = ch * tr;
            }
            else
            {
                stageW = cw;
                stageH = cw / tr;
            }
        }

        int fx = (int)Math.Round(cx + (cw - stageW) / 2.0);
        int fy = (int)Math.Round(cy + (ch - stageH) / 2.0);
        return (fx, fy, (int)Math.Max(1, Math.Round(stageW)), (int)Math.Max(1, Math.Round(stageH)));
    }

    private void UpdateHostBounds()
    {
        if (_isUnloaded || !IsLoaded || _videoHostHwnd == IntPtr.Zero || VideoHostSurface.XamlRoot is null || MainWindow.ActiveInstance is not { } owner) return;
        if (VideoHostSurface.ActualWidth < 10 || VideoHostSurface.ActualHeight < 10) return;
        var (scaleX, scaleY) = GetClientScale(owner);
        var pt = VideoHostSurface.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));

        double cx = pt.X * scaleX;
        double cy = pt.Y * scaleY;
        double cw = Math.Max(1, VideoHostSurface.ActualWidth * scaleX);
        double ch = Math.Max(1, VideoHostSurface.ActualHeight * scaleY);

        var (fx, fy, fw, fh) = FitVideoStageRect(cx, cy, cw, ch);
        WindowBackdropHelper.MoveVideoStageToClientRect(_videoHostHwnd, owner, fx, fy, fw, fh);
        if (!WindowBackdropHelper.IsWindowMinimized(owner))
        {
            bool showStage = _firstFrameReady && !_isUnloaded && PlaybackErrorOverlay.Visibility != Visibility.Visible;
            WindowBackdropHelper.SetHwndVisibilityNoActivate(_videoHostHwnd, showStage);
        }
    }

    private Microsoft.UI.Xaml.Media.RadialGradientBrush? _ambientRadialBrush;
    private Microsoft.UI.Xaml.Media.LinearGradientBrush? _ambientVertBrush;

    private void UpdateAmbientAura()
    {
        var p = AppServices.Current.StorageAndPrefs;
        if (!p.AmbientLightingEnabled)
        {
            AmbientAuraLayer.Visibility = Visibility.Collapsed;
            return;
        }
        AmbientAuraLayer.Visibility = Visibility.Visible;

        var (c1, c2) = p.AmbientMoodId.ToUpperInvariant() switch
        {
            "WARM_AMBER" => (global::Windows.UI.Color.FromArgb(255, 255, 183, 77), global::Windows.UI.Color.FromArgb(255, 255, 112, 67)),
            "OLED_SPACE" => (global::Windows.UI.Color.FromArgb(255, 63, 81, 181), global::Windows.UI.Color.FromArgb(255, 26, 35, 126)),
            "VIBRANT" => (global::Windows.UI.Color.FromArgb(255, 156, 39, 176), global::Windows.UI.Color.FromArgb(255, 0, 230, 118)),
            _ => (global::Windows.UI.Color.FromArgb(255, 124, 77, 255), global::Windows.UI.Color.FromArgb(255, 0, 229, 255))
        };

        double pulse = 0.72 + 0.40 * (0.5 + 0.5 * Math.Sin(_ambientPhase));
        double intensity = Math.Clamp(p.AmbientIntensity, 0.05, 0.50) * pulse;
        byte a1 = (byte)Math.Clamp((int)Math.Round(intensity * 255), 10, 210);
        byte a2 = (byte)Math.Clamp((int)Math.Round(intensity * 0.62 * 255), 5, 160);
        var edge = global::Windows.UI.Color.FromArgb((byte)Math.Clamp((int)Math.Round(intensity * 0.55 * 255), 8, 150), c1.R, c1.G, c1.B);

        if (_ambientRadialBrush is null)
        {
            _ambientRadialBrush = new Microsoft.UI.Xaml.Media.RadialGradientBrush
            {
                Center = new global::Windows.Foundation.Point(0.5, 0.5),
                RadiusX = 0.75,
                RadiusY = 0.75
            };
            _ambientRadialBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Offset = 0.0 });
            _ambientRadialBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Offset = 0.55 });
            _ambientRadialBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Color = global::Windows.UI.Color.FromArgb(0, 5, 6, 10), Offset = 1.0 });
            AmbientRadialOverlay.Background = _ambientRadialBrush;
        }
        _ambientRadialBrush.GradientStops[0].Color = global::Windows.UI.Color.FromArgb(a1, c1.R, c1.G, c1.B);
        _ambientRadialBrush.GradientStops[1].Color = global::Windows.UI.Color.FromArgb(a2, c2.R, c2.G, c2.B);

        if (_ambientVertBrush is null)
        {
            _ambientVertBrush = new Microsoft.UI.Xaml.Media.LinearGradientBrush
            {
                StartPoint = new global::Windows.Foundation.Point(0, 0),
                EndPoint = new global::Windows.Foundation.Point(0, 1)
            };
            _ambientVertBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Offset = 0.0 });
            _ambientVertBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Color = global::Windows.UI.Color.FromArgb(0, 5, 6, 10), Offset = 0.35 });
            _ambientVertBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Color = global::Windows.UI.Color.FromArgb(0, 5, 6, 10), Offset = 0.65 });
            _ambientVertBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop { Offset = 1.0 });
            AmbientVerticalOverlay.Background = _ambientVertBrush;
        }
        _ambientVertBrush.GradientStops[0].Color = edge;
        _ambientVertBrush.GradientStops[3].Color = edge;
    }

    private void PositionScrubTooltip(double hoverSec, double durSec)
    {
        if (_scrubTooltipWindow is null || MainWindow.ActiveInstance is not { } owner || VideoHostSurface.XamlRoot is null) return;
        var scale = VideoHostSurface.XamlRoot.RasterizationScale;
        var clientPt = VideoHostSurface.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        var (sx, sy) = WindowBackdropHelper.ClientToScreenPx(owner, (int)(clientPt.X * scale), (int)(clientPt.Y * scale));
        int vw = Math.Max(320, (int)(VideoHostSurface.ActualWidth * scale));
        int vh = Math.Max(200, (int)(VideoHostSurface.ActualHeight * scale));
        int tw = (int)(_scrubTooltipWindow.DesiredWidthDip * scale);
        int th = (int)Math.Round(34 * scale);

        double ratio = durSec > 0.5 ? Math.Clamp(hoverSec / durSec, 0.0, 1.0) : 0.5;
        int rawX = sx + (int)Math.Round(ratio * vw) - tw / 2;
        int tx = Math.Clamp(rawX, sx + (int)(16 * scale), Math.Max(sx + (int)(16 * scale), sx + vw - tw - (int)(16 * scale)));
        int bottomOffset = owner.IsFullscreen ? (int)(122 * scale) : (int)(48 * scale);
        WindowBackdropHelper.PositionWindowPx(_scrubTooltipWindow, tx, sy + vh - bottomOffset, tw, th);
    }

    private void PositionTopPillWindow()
    {
        if (_topPillWindow is null || _isUnloaded || MainWindow.ActiveInstance is not { } owner || VideoHostSurface.XamlRoot is null) return;
        var (scaleX, scaleY) = GetClientScale(owner);
        var clientPt = VideoHostSurface.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        var (sx, sy) = WindowBackdropHelper.ClientToScreenPx(owner, (int)(clientPt.X * scaleX), (int)(clientPt.Y * scaleY));
        int vw = Math.Max(320, (int)(VideoHostSurface.ActualWidth * scaleX));
        int pw = (int)Math.Round(_topPillWindow.DesiredWidthDip * scaleX);
        int ph = (int)Math.Round(_topPillWindow.DesiredHeightDip * scaleY);
        var next = (sx + (vw - pw) / 2, sy + (int)Math.Round(16 * scaleY), pw, ph);
        if (next == _lastTopPillPx) return;
        _lastTopPillPx = next;
        WindowBackdropHelper.PositionWindowPx(_topPillWindow, next.Item1, next.Item2, next.Item3, next.Item4);
    }

    private void RepositionOwnedOverlays()
    {
        if (_isUnloaded || MainWindow.ActiveInstance is not { } owner || VideoHostSurface.XamlRoot is null) return;
        if (WindowBackdropHelper.IsWindowMinimized(owner)) return;
        var (scaleX, scaleY) = GetClientScale(owner);
        var clientPt = VideoHostSurface.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        var (sx, sy) = WindowBackdropHelper.ClientToScreenPx(owner, (int)(clientPt.X * scaleX), (int)(clientPt.Y * scaleY));
        if (sx < -10000 || sy < -10000) return;
        int vw = Math.Max(320, (int)(VideoHostSurface.ActualWidth * scaleX));
        int vh = Math.Max(200, (int)(VideoHostSurface.ActualHeight * scaleY));
        bool isFs = owner.IsFullscreen;

        if (_fullscreenBarWindow is not null && isFs)
        {
            int barH = (int)Math.Round(_fullscreenBarWindow.DesiredHeightDip * scaleY);
            var nextFsBar = (sx, sy + vh - barH, vw, barH);
            if (nextFsBar != _lastFsBarPx)
            {
                _lastFsBarPx = nextFsBar;
                WindowBackdropHelper.PositionWindowPx(_fullscreenBarWindow, nextFsBar.Item1, nextFsBar.Item2, nextFsBar.Item3, nextFsBar.Item4);
            }
        }

        if (_nightShieldWindow is not null)
        {
            var nextShield = (sx, sy, vw, vh);
            if (nextShield != _lastNightShieldPx)
            {
                _lastNightShieldPx = nextShield;
                WindowBackdropHelper.PositionWindowPx(_nightShieldWindow, nextShield.Item1, nextShield.Item2, nextShield.Item3, nextShield.Item4);
            }
        }

        PositionTopPillWindow();

        if (_statsWindow is not null && !_statsWindowWasMovedOnce)
        {
            _statsWindowWasMovedOnce = true;
            int sw = (int)(336 * scaleX);
            WindowBackdropHelper.PositionWindowPx(_statsWindow, sx + vw - sw - (int)(16 * scaleX), sy + (int)(16 * scaleY), sw, (int)(246 * scaleY));
        }
        if (_advisoryWindow is not null)
        {
            int aw = (int)Math.Round(_advisoryWindow.DesiredWidthDip * scaleX);
            int ah = (int)Math.Round(_advisoryWindow.DesiredHeightDip * scaleY);
            WindowBackdropHelper.PositionWindowPx(_advisoryWindow, sx + (int)(14 * scaleX), sy + (int)(16 * scaleY), aw, ah);
        }
        if (_smartResumeWindow is not null)
        {
            int rw = (int)Math.Round(_smartResumeWindow.DesiredWidthDip * scaleX);
            int rh = (int)Math.Round(_smartResumeWindow.DesiredHeightDip * scaleY);
            int bottomPad = isFs ? (int)(122 * scaleY) : (int)(48 * scaleY);
            WindowBackdropHelper.PositionWindowPx(_smartResumeWindow, sx + (vw - rw) / 2, sy + vh - bottomPad, rw, rh);
        }

        if (!_overlaysPositionedOnce)
        {
            _overlaysPositionedOnce = true;
            SyncOverlayVisibility();
            SyncStatsWindow();
            if (!string.IsNullOrWhiteSpace(_pendingStartupToast))
            {
                var queued = _pendingStartupToast;
                _pendingStartupToast = null;
                if (AppServices.Current.PlayerEngine.DurationSec > 1.5)
                    ShowFloatingToast(queued);
            }
        }
    }
    private bool _statsWindowWasMovedOnce;

    private void ExitPlayer()
    {
        if (MainWindow.ActiveInstance is { IsFullscreen: true } mw)
            mw.ToggleFullscreen();
        if (Frame.CanGoBack) Frame.GoBack();
        else MainWindow.ActiveInstance?.NavigateToShellSection("home");
    }
}
