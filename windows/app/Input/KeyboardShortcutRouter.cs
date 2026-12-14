using System;
using Windows.System;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Input;

namespace StreamHub.Windows.Input;

/// <summary>
/// Centralized PC Keyboard shortcut router.
/// Supports Space/K dual gesture (Single tap = Play/Pause; Hold >220ms = temporary HoldSpeed boost),
/// F/F11 (Fullscreen), Arrows (configurable Seek/Volume), M (Mute), [/] (Speed), ,/. (Frame Step), Esc.
/// </summary>
public sealed class KeyboardShortcutRouter
{
    public event Action? PlayPauseRequested;
    public event Action<bool>? HoldSpeedChanged;
    public event Action<double>? SeekRequested;
    public event Action<int>? VolumeDeltaRequested;
    public event Action? MuteToggleRequested;
    public event Action? FullscreenToggleRequested;
    public event Action? EscapeRequested;
    public event Action<double>? SpeedDeltaRequested;
    public event Action<bool>? FrameStepRequested;
    public event Action? SubtitlesToggleRequested;
    public event Action? MiniPlayerToggleRequested;
    public event Action? PlaylistToggleRequested;
    public event Action? SpeedResetRequested;
    public event Action? ScreenshotRequested;
    public event Action? PrevEpisodeRequested;
    public event Action? NextEpisodeRequested;

    public Func<bool>? CanHold2xProvider { get; set; }

    private VirtualKey? _heldPlayKey;
    private bool _holdTriggered;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _holdTimer;

    public void ResetHoldState()
    {
        _holdTimer?.Stop();
        var wasHold = _holdTriggered;
        _heldPlayKey = null;
        _holdTriggered = false;
        if (wasHold) HoldSpeedChanged?.Invoke(false);
    }

    public bool HandleKeyDown(KeyRoutedEventArgs e, bool isTypingInTextBox)
    {
        if (isTypingInTextBox)
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                EscapeRequested?.Invoke();
                return true;
            }
            return false;
        }

        var ctrlDown = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
        var altDown = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);

        if (ctrlDown && !altDown && e.Key is VirtualKey.E or VirtualKey.S)
        {
            ScreenshotRequested?.Invoke();
            e.Handled = true;
            return true;
        }

        if (ctrlDown || altDown)
            return false;

        switch (e.Key)
        {
            case VirtualKey.Space:
            case VirtualKey.K:
                // Ignore OS key repeat once hold tracking has started
                if (e.KeyStatus.WasKeyDown || _heldPlayKey == e.Key)
                {
                    e.Handled = true;
                    return true;
                }
                StartHoldTracking(e.Key);
                e.Handled = true;
                return true;

            case VirtualKey.Right:
                SeekRequested?.Invoke(10);
                e.Handled = true;
                return true;

            case VirtualKey.Left:
                SeekRequested?.Invoke(-10);
                e.Handled = true;
                return true;

            case VirtualKey.L:
                SeekRequested?.Invoke(30);
                e.Handled = true;
                return true;

            case VirtualKey.J:
                SeekRequested?.Invoke(-30);
                e.Handled = true;
                return true;

            case VirtualKey.Up:
                VolumeDeltaRequested?.Invoke(5);
                e.Handled = true;
                return true;

            case VirtualKey.Down:
                VolumeDeltaRequested?.Invoke(-5);
                e.Handled = true;
                return true;

            case VirtualKey.M:
                MuteToggleRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.C:
                SubtitlesToggleRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.I:
                MiniPlayerToggleRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.F:
            case VirtualKey.F11:
                FullscreenToggleRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.F6:
                PlaylistToggleRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.Z:
                SpeedResetRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.PageUp:
                PrevEpisodeRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.PageDown:
                NextEpisodeRequested?.Invoke();
                e.Handled = true;
                return true;

            case VirtualKey.Escape:
                EscapeRequested?.Invoke();
                e.Handled = true;
                return true;

            case (VirtualKey)188: // ',' frame back
                FrameStepRequested?.Invoke(false);
                e.Handled = true;
                return true;

            case (VirtualKey)190: // '.' frame forward
                FrameStepRequested?.Invoke(true);
                e.Handled = true;
                return true;

            case (VirtualKey)219: // '[' slower
                SpeedDeltaRequested?.Invoke(-0.25);
                e.Handled = true;
                return true;

            case (VirtualKey)221: // ']' faster
                SpeedDeltaRequested?.Invoke(0.25);
                e.Handled = true;
                return true;
        }

        return false;
    }

    public bool HandleKeyUp(KeyRoutedEventArgs e, bool isTypingInTextBox)
    {
        if (_heldPlayKey is null) return false;
        if (e.Key != _heldPlayKey) return false;

        _holdTimer?.Stop();
        var triggeredHold = _holdTriggered;
        _heldPlayKey = null;
        _holdTriggered = false;

        if (triggeredHold)
        {
            HoldSpeedChanged?.Invoke(false);
        }
        else if (!isTypingInTextBox)
        {
            PlayPauseRequested?.Invoke();
        }

        e.Handled = true;
        return true;
    }

    private void StartHoldTracking(VirtualKey key)
    {
        _heldPlayKey = key;
        _holdTriggered = false;
        var queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        if (queue is null) return;

        if (_holdTimer is null)
        {
            _holdTimer = queue.CreateTimer();
            _holdTimer.Interval = TimeSpan.FromMilliseconds(220);
            _holdTimer.IsRepeating = false;
            _holdTimer.Tick += (_, _) =>
            {
                if (_heldPlayKey is null) return;
                var heldStillDown = Microsoft.UI.Input.InputKeyboardSource
                    .GetKeyStateForCurrentThread(_heldPlayKey.Value)
                    .HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (!heldStillDown)
                {
                    _heldPlayKey = null;
                    _holdTriggered = false;
                    return;
                }
                if (CanHold2xProvider is not null && !CanHold2xProvider()) return;
                _holdTriggered = true;
                HoldSpeedChanged?.Invoke(true);
            };
        }

        _holdTimer.Stop();
        _holdTimer.Start();
    }
}
