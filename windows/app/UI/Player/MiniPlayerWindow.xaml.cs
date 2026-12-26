using System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Input;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.Player.Engine;
using StreamHub.Windows.UI.Controls;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Independent resizable Browse-App-While-Playing Mini Player window.
/// Remains visible when MainWindow minimizes, clamps inside monitor WorkArea,
/// supports anywhere drag, volume wheel, hover auto-dim, and seamless Expand restoration.
/// </summary>
public sealed partial class MiniPlayerWindow : Window
{
    private readonly DispatcherQueue _uiQueue;
    private readonly PlayerSessionController _session;
    private readonly DispatcherQueueTimer _clickDebounceTimer;
    private nint _videoHwnd;
    private bool _pinnedTopMost = true;
    private volatile bool _isClosed;
    private volatile bool _expandingToFull;
    private bool _exitCommitted;
    private bool _isPointerHovering;

    public event Action<PlayerSessionController>? ExpandRequested;
    public event Action? ClosedRequested;

    public void PauseIfPlaying()
    {
        if (_isClosed) return;
        AppServices.Current.PlayerEngine.SetPaused(true);
        _session.SaveCurrentProgress();
        UpdatePowerAndTransport();
    }

    public MiniPlayerWindow(Window owner, PlayerSessionController session)
    {
        _uiQueue = DispatcherQueue.GetForCurrentThread();
        _session = session;
        InitializeComponent();

        WindowBackdropHelper.ConfigureIndependentMiniPlayerWindow(this, topMost: _pinnedTopMost);
        SyncPinBrush();

        var scale = WindowBackdropHelper.GetRasterizationScale(owner);
        int wPx = (int)Math.Round(420 * scale);
        int hPx = (int)Math.Round(302 * scale);
        var ownerBounds = WindowBackdropHelper.GetWindowBounds(owner);
        var work = WindowBackdropHelper.GetWorkAreaForWindow(owner);
        if (WindowBackdropHelper.IsWindowMinimized(owner) || ownerBounds.X < -10000 || ownerBounds.Width < 100)
        {
            var main = owner as MainWindow ?? MainWindow.ActiveInstance;
            if (main?.LastNonMinimizedBounds is { Width: >= 100 } cachedBounds)
                ownerBounds = cachedBounds;
            if (main?.LastWorkArea is { Width: >= 100 } cachedWork)
                work = cachedWork;
        }
        int x = Math.Clamp(ownerBounds.X + Math.Max(16, ownerBounds.Width - wPx - (int)(20 * scale)), work.X + 8, Math.Max(work.X + 8, work.X + work.Width - wPx - 8));
        int y = Math.Clamp(ownerBounds.Y + Math.Max(56, ownerBounds.Height - hPx - (int)(24 * scale)), work.Y + 8, Math.Max(work.Y + 8, work.Y + work.Height - hPx - 8));
        WindowBackdropHelper.PositionWindowPx(this, x, y, wPx, hPx);

        _clickDebounceTimer = _uiQueue.CreateTimer();
        _clickDebounceTimer.Interval = TimeSpan.FromMilliseconds(220);
        _clickDebounceTimer.IsRepeating = false;
        _clickDebounceTimer.Tick += (_, _) =>
        {
            if (!_isClosed) TogglePlayPause();
        };

        AppWindow.Changed += (_, args) =>
        {
            if (!_isClosed && (args.DidPositionChange || args.DidSizeChange))
                UpdateHostBounds();
        };

        int topPx = (int)Math.Round(30 * scale);
        int chromePx = (int)Math.Round(70 * scale);
        _videoHwnd = WindowBackdropHelper.CreateChildVideoHost(this, 0, topPx, wPx, Math.Max(1, hPx - chromePx), input =>
        {
            switch (input.Kind)
            {
                case WindowBackdropHelper.VideoHostInputKind.LeftClick:
                    _uiQueue.TryEnqueue(() =>
                    {
                        _clickDebounceTimer.Stop();
                        _clickDebounceTimer.Start();
                    });
                    break;
                case WindowBackdropHelper.VideoHostInputKind.LeftDoubleClick:
                    _uiQueue.TryEnqueue(() =>
                    {
                        _clickDebounceTimer.Stop();
                        OnExpandClick(this, new RoutedEventArgs());
                    });
                    break;
                case WindowBackdropHelper.VideoHostInputKind.DragDelta:
                    _uiQueue.TryEnqueue(() =>
                    {
                        _clickDebounceTimer.Stop();
                        WindowBackdropHelper.BeginDragMove(this);
                    });
                    break;
                case WindowBackdropHelper.VideoHostInputKind.RightClick:
                    // Do not trigger drag move on right-click release; left-drag already moves the mini-window.
                    break;
                case WindowBackdropHelper.VideoHostInputKind.MiddleClick:
                    _uiQueue.TryEnqueue(() => OnMuteClick(this, new RoutedEventArgs()));
                    break;
                case WindowBackdropHelper.VideoHostInputKind.Wheel:
                    int step = input.WheelDelta > 0 ? 5 : -5;
                    _uiQueue.TryEnqueue(() => AdjustVolume(step));
                    break;
                case WindowBackdropHelper.VideoHostInputKind.Move:
                    _uiQueue.TryEnqueue(() => { _isPointerHovering = true; SyncChromeOpacity(); });
                    break;
            }
        });

        MiniRootGrid.SizeChanged += (_, e) => ApplyResponsiveWidth(e.NewSize.Width);
        MiniRootGrid.Loaded += (_, _) =>
        {
            ApplyResponsiveWidth(MiniRootGrid.ActualWidth);
            UpdateHostBounds();
            _uiQueue.TryEnqueue(DispatcherQueuePriority.Low, UpdateHostBounds);
        };

        var eng = AppServices.Current.PlayerEngine;
        eng.SetAspectRatio("FIT"); // Never squash letterboxed aspect presets inside MiniPlayer
        eng.AttachWindow(_videoHwnd);
        eng.TelemetryUpdated += OnTelemetry;
        eng.EndReached += OnEndReached;
        eng.PlaybackError += OnPlaybackError;
        _session.EpisodeLoadedChanged += SyncMeta;
        _session.StreamErrorOccurred += OnSessionStreamError;
        AppServices.Current.MediaTransport.PlayRequested += OnSmtcPlay;
        AppServices.Current.MediaTransport.PauseRequested += OnSmtcPause;
        AppServices.Current.MediaTransport.NextRequested += OnSmtcNext;
        AppServices.Current.MediaTransport.PreviousRequested += OnSmtcPrev;

        if (MainWindow.ActiveInstance is { } mainWin)
        {
            WindowBackdropHelper.AttachKeyboardForwarder(this, mainWin.Keyboard, () => !_isClosed && !_expandingToFull);
            mainWin.Keyboard.PlayPauseRequested += OnMiniKeyPlayPause;
            mainWin.Keyboard.SeekRequested += OnMiniKeySeek;
            mainWin.Keyboard.VolumeDeltaRequested += OnMiniKeyVolume;
            mainWin.Keyboard.MuteToggleRequested += OnMiniKeyMute;
            mainWin.Keyboard.PrevEpisodeRequested += OnMiniKeyPrevEp;
            mainWin.Keyboard.NextEpisodeRequested += OnMiniKeyNextEp;
            mainWin.Keyboard.MiniPlayerToggleRequested += OnMiniKeyExpand;
            mainWin.Gamepad.ActionTriggered += OnMiniGamepadAction;
        }

        SyncMeta();
        SyncMuteButton();
        MiniPauseIcon.Visibility = eng.IsPaused ? Visibility.Collapsed : Visibility.Visible;
        MiniPlayIcon.Visibility = eng.IsPaused ? Visibility.Visible : Visibility.Collapsed;
        MiniTimeText.Text = eng.DurationSec > 1.5
            ? $"{MpvSeekbarControl.FormatTime(eng.PositionSec)} / {MpvSeekbarControl.FormatTime(eng.DurationSec)}"
            : "--:--";
        if (eng.DurationSec > 1)
            MiniProgressBar.Value = Math.Clamp(eng.PositionSec / eng.DurationSec * 100.0, 0, 100);
        SyncChromeOpacity();
        UpdateHostBounds();

        Closed += (_, _) => Cleanup();
    }

    private void OnSmtcPlay() => _uiQueue.TryEnqueue(() => { if (!_isClosed) { AppServices.Current.PlayerEngine.SetPaused(false); UpdatePowerAndTransport(); } });
    private void OnSmtcPause() => _uiQueue.TryEnqueue(() => { if (!_isClosed) { AppServices.Current.PlayerEngine.SetPaused(true); _session.SaveCurrentProgress(); UpdatePowerAndTransport(); } });
    private void OnSmtcNext() => _uiQueue.TryEnqueue(() => { if (!_isClosed && _session.CanGoNext) _session.SwitchEpisode(_session.CurrentEpisodeIndex + 1); });
    private void OnSmtcPrev() => _uiQueue.TryEnqueue(() => { if (!_isClosed && _session.CanGoPrevious) _session.SwitchEpisode(_session.CurrentEpisodeIndex - 1); });

    private void ApplyResponsiveWidth(double widthDip)
    {
        if (widthDip <= 0) return;
        bool ultraCompact = widthDip < 310;
        bool compact = widthDip < 375;
        ExpandLabel.Visibility = ultraCompact ? Visibility.Collapsed : Visibility.Visible;
        MiniTimeText.Visibility = widthDip < 265 ? Visibility.Collapsed : Visibility.Visible;
        MiniTimeText.Margin = compact ? new Thickness(2, 0, 0, 0) : new Thickness(4, 0, 0, 0);
    }

    private void SyncMeta() => _uiQueue.TryEnqueue(() =>
    {
        if (_isClosed) return;
        MiniTitleText.Text = _session.BuildTopTitleText();
        ToolTipService.SetToolTip(PrevBtn, _session.CanGoPrevious ? "L: -10s · R: Previous episode" : "Seek backward (-10s)");
        ToolTipService.SetToolTip(NextBtn, _session.CanGoNext ? "L: +10s · R: Next episode" : "Seek forward (+10s)");
    });

    private PlayerTelemetry? _pendingMiniTelemetry;
    private int _miniTelemetryQueued;
    private DateTimeOffset _lastMiniProgressSaveUtc = DateTimeOffset.MinValue;

    private void OnTelemetry(PlayerTelemetry t)
    {
        System.Threading.Volatile.Write(ref _pendingMiniTelemetry, t);
        if (System.Threading.Interlocked.Exchange(ref _miniTelemetryQueued, 1) != 0) return;
        if (!_uiQueue.TryEnqueue(() =>
        {
            System.Threading.Interlocked.Exchange(ref _miniTelemetryQueued, 0);
            if (_isClosed) return;
            var latest = System.Threading.Volatile.Read(ref _pendingMiniTelemetry);
            if (latest is not null) ApplyMiniTelemetry(latest);
        }))
        {
            System.Threading.Interlocked.Exchange(ref _miniTelemetryQueued, 0);
        }
    }

    private void ApplyMiniTelemetry(PlayerTelemetry t)
    {
        if (_isClosed) return;
        MiniPauseIcon.Visibility = t.IsPaused ? Visibility.Collapsed : Visibility.Visible;
        MiniPlayIcon.Visibility = t.IsPaused ? Visibility.Visible : Visibility.Collapsed;
        MiniTimeText.Text = t.DurationSec > 1.5
            ? (MiniRootGrid.ActualWidth < 360
                ? MpvSeekbarControl.FormatTime(t.PositionSec)
                : $"{MpvSeekbarControl.FormatTime(t.PositionSec)} / {MpvSeekbarControl.FormatTime(t.DurationSec)}")
            : "--:--";
        if (t.DurationSec > 1)
            MiniProgressBar.Value = Math.Clamp(t.PositionSec / t.DurationSec * 100.0, 0, 100);
        var nowUtc = DateTimeOffset.UtcNow;
        if (_session.SleepEndsAtUtc is { } sleepEnd && nowUtc >= sleepEnd)
        {
            _session.SetSleepTimer(0);
            AppServices.Current.PlayerEngine.SetPaused(true);
            _session.SaveCurrentProgress();
            UpdatePowerAndTransport();
            return;
        }
        if (!t.IsPaused && t.PositionSec > 3.0 && (nowUtc - _lastMiniProgressSaveUtc).TotalSeconds >= 10.0)
        {
            _lastMiniProgressSaveUtc = nowUtc;
            _session.SaveCurrentProgress();
        }
        SyncChromeOpacity();
    }

    private void OnEndReached() => _uiQueue.TryEnqueue(() =>
    {
        if (_isClosed) return;
        _session.SaveCurrentProgress(forceCompleted: true);
        if (AppServices.Current.StorageAndPrefs.AutoPlayNextEpisode && _session.CanGoNext)
            _session.SwitchEpisode(_session.CurrentEpisodeIndex + 1);
    });

    private void OnPlaybackError(int code, string msg) => _uiQueue.TryEnqueue(() =>
    {
        if (_isClosed) return;
        _session.TryFailoverStream(AppServices.Current.PlayerEngine.PositionSec, msg);
    });

    private void OnSessionStreamError(string message) => _uiQueue.TryEnqueue(() =>
    {
        if (_isClosed) return;
        AppServices.Current.PlayerEngine.SetPaused(true);
        MiniTitleText.Text = "Stream interrupted — Click Expand";
        SyncChromeOpacity();
    });

    private void TogglePlayPause()
    {
        AppServices.Current.PlayerEngine.TogglePause();
        if (AppServices.Current.PlayerEngine.IsPaused) _session.SaveCurrentProgress();
        UpdatePowerAndTransport();
    }

    private void UpdatePowerAndTransport()
    {
        var eng = AppServices.Current.PlayerEngine;
        var ep = _session.CurrentEpisode;
        var epTitle = !string.IsNullOrWhiteSpace(ep?.Title) ? ep!.Title : $"Episode {ep?.EpisodeNumber ?? (_session.CurrentEpisodeIndex + 1)}";
        if (_session.CurrentItem is not null)
            AppServices.Current.MediaTransport.UpdateNowPlaying(_session.CurrentItem.Title, epTitle, !eng.IsPaused);
        DevicePowerHelper.SetDisplayKeepAwake(!eng.IsPaused || AppServices.Current.StorageAndPrefs.KeepAwakeWhenPaused);
        SyncChromeOpacity();
    }

    private void AdjustVolume(int delta)
    {
        var maxCap = AppServices.Current.StorageAndPrefs.VolumeBoostEnabled ? 200 : 100;
        var eng = AppServices.Current.PlayerEngine;
        if (delta > 0 && eng.IsMuted) eng.SetMute(false);
        var next = Math.Clamp(eng.CurrentVolume + delta, 0, maxCap);
        eng.SetVolume(next);
        var p = AppServices.Current.StorageAndPrefs;
        p.SetAudioPlayerPrefs(p.AudioProfile, p.AudioDelayMs, next);
        SyncMuteButton();
    }

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        var eng = AppServices.Current.PlayerEngine;
        eng.SetMute(!eng.IsMuted);
        SyncMuteButton();
    }

    private void SyncMuteButton()
    {
        MiniMuteIcon.Glyph = AppServices.Current.PlayerEngine.IsMuted ? "\uE74F" : "\uE767";
    }

    private void SyncChromeOpacity()
    {
        bool bright = _isPointerHovering || AppServices.Current.PlayerEngine.IsPaused;
        HeaderBar.Opacity = bright ? 1.0 : 0.72;
        FooterBar.Opacity = bright ? 1.0 : 0.78;
    }

    private void OnMiniPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerHovering = true;
        SyncChromeOpacity();
    }

    private void OnMiniPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerHovering = false;
        SyncChromeOpacity();
    }

    private void OnVideoSizeChanged(object sender, SizeChangedEventArgs e) => UpdateHostBounds();

    private void UpdateHostBounds()
    {
        if (_isClosed || _videoHwnd == IntPtr.Zero || MiniVideoHostSurface.XamlRoot is null) return;
        if (MiniVideoHostSurface.ActualWidth < 10 || MiniVideoHostSurface.ActualHeight < 10) return;

        double scaleX = MiniVideoHostSurface.XamlRoot.RasterizationScale;
        double scaleY = scaleX;
        if (MiniRootGrid.ActualWidth > 10 && MiniRootGrid.ActualHeight > 10)
        {
            var (cpxW, cpxH) = WindowBackdropHelper.GetClientSizePx(this);
            if (cpxW > 10 && cpxH > 10)
            {
                scaleX = cpxW / MiniRootGrid.ActualWidth;
                scaleY = cpxH / MiniRootGrid.ActualHeight;
            }
        }

        var pt = MiniVideoHostSurface.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        WindowBackdropHelper.MoveVideoStageToClientRect(
            _videoHwnd,
            this,
            (int)Math.Round(pt.X * scaleX),
            (int)Math.Round(pt.Y * scaleY),
            (int)Math.Round(MiniVideoHostSurface.ActualWidth * scaleX),
            (int)Math.Round(MiniVideoHostSurface.ActualHeight * scaleY));
    }

    private void OnDragPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsButtonAncestor(e.OriginalSource as DependencyObject)) return;
        WindowBackdropHelper.BeginDragMove(this);
    }

    private static bool IsButtonAncestor(DependencyObject? obj)
    {
        while (obj is not null)
        {
            if (obj is Microsoft.UI.Xaml.Controls.Button) return true;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return false;
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        _pinnedTopMost = !_pinnedTopMost;
        WindowBackdropHelper.SetWindowTopMost(this, _pinnedTopMost);
        SyncPinBrush();
    }

    private void SyncPinBrush()
    {
        PinIcon.Foreground = new SolidColorBrush(_pinnedTopMost
            ? global::Windows.UI.Color.FromArgb(255, 250, 204, 21)
            : global::Windows.UI.Color.FromArgb(200, 203, 213, 225));
    }

    private void OnPrevLeftClick(object s, RoutedEventArgs e)
    {
        var sec = AppServices.Current.StorageAndPrefs.PcArrowSeekSeconds;
        AppServices.Current.PlayerEngine.SeekRelative(-sec);
    }

    private void OnPrevRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_session.CanGoPrevious) _session.SwitchEpisode(_session.CurrentEpisodeIndex - 1);
    }

    private void OnNextLeftClick(object s, RoutedEventArgs e)
    {
        var sec = AppServices.Current.StorageAndPrefs.PcArrowSeekSeconds;
        AppServices.Current.PlayerEngine.SeekRelative(sec);
    }

    private void OnNextRightClick(object s, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_session.CanGoNext) _session.SwitchEpisode(_session.CurrentEpisodeIndex + 1);
    }

    private void OnPlayPauseClick(object s, RoutedEventArgs e) => TogglePlayPause();

    private void OnExpandClick(object sender, RoutedEventArgs e)
    {
        if (_expandingToFull || _isClosed) return;
        _expandingToFull = true;
        _session.IsMiniPlayerActive = false;
        AppServices.Current.PlayerEngine.SetAspectRatio(_session.AspectPresetId, _session.CustomAspectRatio);
        ExpandRequested?.Invoke(_session);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        CommitExitAndStop();
        Close();
    }

    public void CommitExitAndStop()
    {
        if (_exitCommitted || _expandingToFull) return;
        _exitCommitted = true;
        _session.SaveCurrentProgress();
        AppServices.Current.PlayerEngine.StopAndDetach();
        AppServices.Current.MediaTransport.Clear();
        DevicePowerHelper.SetDisplayKeepAwake(false);
        _session.IsMiniPlayerActive = false;
        ClosedRequested?.Invoke();
    }

    private void OnMiniKeyPlayPause() { if (!_isClosed) TogglePlayPause(); }
    private void OnMiniKeyExpand() { if (!_isClosed) OnExpandClick(this, new RoutedEventArgs()); }
    private void OnMiniKeySeek(double delta)
    {
        if (_isClosed) return;
        var actual = Math.Abs(delta - 10) < 0.1 ? AppServices.Current.StorageAndPrefs.PcArrowSeekSeconds
            : (Math.Abs(delta + 10) < 0.1 ? -AppServices.Current.StorageAndPrefs.PcArrowSeekSeconds : delta);
        AppServices.Current.PlayerEngine.SeekRelative(actual);
    }
    private void OnMiniKeyVolume(int delta) { if (!_isClosed) AdjustVolume(delta); }
    private void OnMiniKeyMute() { if (!_isClosed) OnMuteClick(this, new RoutedEventArgs()); }
    private void OnMiniKeyPrevEp() { if (!_isClosed && _session.CanGoPrevious) _session.SwitchEpisode(_session.CurrentEpisodeIndex - 1); }
    private void OnMiniKeyNextEp() { if (!_isClosed && _session.CanGoNext) _session.SwitchEpisode(_session.CurrentEpisodeIndex + 1); }

    private void OnMiniGamepadAction(GamepadAction action) => _uiQueue.TryEnqueue(() =>
    {
        if (_isClosed) return;
        switch (action)
        {
            case GamepadAction.Primary: TogglePlayPause(); break;
            case GamepadAction.SeekForward: AppServices.Current.PlayerEngine.SeekRelative(15); break;
            case GamepadAction.SeekBackward: AppServices.Current.PlayerEngine.SeekRelative(-15); break;
            case GamepadAction.VolumeUp: AdjustVolume(10); break;
            case GamepadAction.VolumeDown: AdjustVolume(-10); break;
            case GamepadAction.NextEpisode: if (_session.CanGoNext) _session.SwitchEpisode(_session.CurrentEpisodeIndex + 1); break;
            case GamepadAction.PreviousEpisode: if (_session.CanGoPrevious) _session.SwitchEpisode(_session.CurrentEpisodeIndex - 1); break;
            case GamepadAction.Back: OnExpandClick(this, new RoutedEventArgs()); break;
        }
    });

    public void Cleanup()
    {
        if (_isClosed) return;
        _isClosed = true;
        if (MainWindow.ActiveInstance is { } mainWin)
        {
            mainWin.Keyboard.PlayPauseRequested -= OnMiniKeyPlayPause;
            mainWin.Keyboard.SeekRequested -= OnMiniKeySeek;
            mainWin.Keyboard.VolumeDeltaRequested -= OnMiniKeyVolume;
            mainWin.Keyboard.MuteToggleRequested -= OnMiniKeyMute;
            mainWin.Keyboard.PrevEpisodeRequested -= OnMiniKeyPrevEp;
            mainWin.Keyboard.NextEpisodeRequested -= OnMiniKeyNextEp;
            mainWin.Keyboard.MiniPlayerToggleRequested -= OnMiniKeyExpand;
            mainWin.Gamepad.ActionTriggered -= OnMiniGamepadAction;
        }
        _clickDebounceTimer.Stop();
        if (!_expandingToFull) CommitExitAndStop();
        else AppServices.Current.PlayerEngine.DetachWindow();
        var eng = AppServices.Current.PlayerEngine;
        eng.TelemetryUpdated -= OnTelemetry;
        eng.EndReached -= OnEndReached;
        eng.PlaybackError -= OnPlaybackError;
        _session.EpisodeLoadedChanged -= SyncMeta;
        _session.StreamErrorOccurred -= OnSessionStreamError;
        AppServices.Current.MediaTransport.PlayRequested -= OnSmtcPlay;
        AppServices.Current.MediaTransport.PauseRequested -= OnSmtcPause;
        AppServices.Current.MediaTransport.NextRequested -= OnSmtcNext;
        AppServices.Current.MediaTransport.PreviousRequested -= OnSmtcPrev;
        WindowBackdropHelper.DestroyChildVideoHost(_videoHwnd);
        _videoHwnd = IntPtr.Zero;
    }
}
