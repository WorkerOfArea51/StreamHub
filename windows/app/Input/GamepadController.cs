using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Gaming.Input;

namespace StreamHub.Windows.Input;

public enum GamepadAction
{
    Primary,
    Back,
    SeekForward,
    SeekBackward,
    PreviousEpisode,
    NextEpisode,
    ToggleHud,
    VolumeUp,
    VolumeDown
}

/// <summary>
/// Native Xbox / PlayStation Controller input engine using Windows.Gaming.Input.
/// Safely polls on a lightweight background timer when a controller is connected.
/// </summary>
public sealed class GamepadController : IDisposable
{
    private readonly object _pollLock = new();
    private CancellationTokenSource? _pollCts;
    private GamepadButtons _previousButtons;
    private bool _prevLtHeld;
    private bool _prevRtHeld;
    private volatile bool _disposed;

    public bool IsControllerConnected => Gamepad.Gamepads.Count > 0;
    public event Action<bool>? ConnectionChanged;
    public event Action<GamepadAction>? ActionTriggered;

    public GamepadController()
    {
        Gamepad.GamepadAdded += OnGamepadChanged;
        Gamepad.GamepadRemoved += OnGamepadChanged;
        if (IsControllerConnected) StartPolling();
    }

    private void OnGamepadChanged(object? sender, Gamepad e)
    {
        if (_disposed) return;
        var connected = IsControllerConnected;
        ConnectionChanged?.Invoke(connected);
        if (connected && !_disposed) StartPolling();
        else StopPolling();
    }

    private void StartPolling()
    {
        CancellationTokenSource cts;
        CancellationToken token;
        lock (_pollLock)
        {
            if (_disposed || _pollCts is not null) return;
            cts = new CancellationTokenSource();
            _pollCts = cts;
            token = cts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested && !_disposed)
                {
                    try { PollOnce(); }
                    catch { }
                    try { await Task.Delay(33, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    catch (ObjectDisposedException) { break; }
                }
            }
            finally
            {
                try { cts?.Dispose(); } catch { }
            }
        });
    }

    private void StopPolling()
    {
        CancellationTokenSource? old;
        lock (_pollLock)
        {
            old = _pollCts;
            _pollCts = null;
            _previousButtons = GamepadButtons.None;
            _prevLtHeld = false;
            _prevRtHeld = false;
        }
        try { old?.Cancel(); } catch { }
    }

    private void PollOnce()
    {
        if (_disposed) return;
        var pads = Gamepad.Gamepads;
        var pad = pads.Count > 0 ? pads[0] : null;
        if (pad is null) return;

        var reading = pad.GetCurrentReading();
        GamepadButtons newlyPressed;
        bool ltEdge;
        bool rtEdge;
        lock (_pollLock)
        {
            if (_disposed) return;
            newlyPressed = reading.Buttons & ~_previousButtons;
            _previousButtons = reading.Buttons;

            bool ltHeld = reading.LeftTrigger > 0.6;
            bool rtHeld = reading.RightTrigger > 0.6;
            ltEdge = ltHeld && !_prevLtHeld;
            rtEdge = rtHeld && !_prevRtHeld;
            _prevLtHeld = ltHeld;
            _prevRtHeld = rtHeld;
        }

        if (newlyPressed.HasFlag(GamepadButtons.A)) ActionTriggered?.Invoke(GamepadAction.Primary);
        if (newlyPressed.HasFlag(GamepadButtons.B)) ActionTriggered?.Invoke(GamepadAction.Back);
        if (newlyPressed.HasFlag(GamepadButtons.DPadLeft)) ActionTriggered?.Invoke(GamepadAction.SeekBackward);
        if (newlyPressed.HasFlag(GamepadButtons.DPadRight)) ActionTriggered?.Invoke(GamepadAction.SeekForward);
        if (newlyPressed.HasFlag(GamepadButtons.DPadUp)) ActionTriggered?.Invoke(GamepadAction.VolumeUp);
        if (newlyPressed.HasFlag(GamepadButtons.DPadDown)) ActionTriggered?.Invoke(GamepadAction.VolumeDown);
        if (newlyPressed.HasFlag(GamepadButtons.LeftShoulder)) ActionTriggered?.Invoke(GamepadAction.PreviousEpisode);
        if (newlyPressed.HasFlag(GamepadButtons.RightShoulder)) ActionTriggered?.Invoke(GamepadAction.NextEpisode);
        if (newlyPressed.HasFlag(GamepadButtons.Menu)) ActionTriggered?.Invoke(GamepadAction.ToggleHud);
        if (ltEdge) ActionTriggered?.Invoke(GamepadAction.SeekBackward);
        if (rtEdge) ActionTriggered?.Invoke(GamepadAction.SeekForward);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Gamepad.GamepadAdded -= OnGamepadChanged;
        Gamepad.GamepadRemoved -= OnGamepadChanged;
        StopPolling();
    }
}
