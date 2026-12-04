using System;
using Windows.Media;
using Windows.Media.Playback;

namespace StreamHub.Windows.NativeOS;

/// <summary>
/// Integrates StreamHub Windows playback with Windows SystemMediaTransportControls (SMTC),
/// enabling hardware keyboard media keys and rich Windows lockscreen/volume flyout metadata.
/// </summary>
public sealed class MediaTransportService : IDisposable
{
    private readonly MediaPlayer _backingMediaPlayer;
    private readonly SystemMediaTransportControls _smtc;
    private volatile bool _disposed;

    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;

    public MediaTransportService()
    {
        _backingMediaPlayer = new MediaPlayer();
        _backingMediaPlayer.CommandManager.IsEnabled = false;

        _smtc = _backingMediaPlayer.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.IsNextEnabled = true;
        _smtc.IsPreviousEnabled = true;
        _smtc.ButtonPressed += OnSmtcButtonPressed;
    }

    public void UpdateNowPlaying(string title, string subtitle, bool isPlaying)
    {
        if (_disposed) return;
        try
        {
            _smtc.PlaybackStatus = isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;

            var updater = _smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Video;
            updater.VideoProperties.Title = title;
            updater.VideoProperties.Subtitle = subtitle;
            updater.Update();
        }
        catch { }
    }

    public void Clear()
    {
        if (_disposed) return;
        try
        {
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
        }
        catch { }
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        if (_disposed) return;
        switch (args.Button)
        {
            case SystemMediaTransportControlsButton.Play:
                PlayRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Pause:
                PauseRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Next:
                NextRequested?.Invoke();
                break;
            case SystemMediaTransportControlsButton.Previous:
                PreviousRequested?.Invoke();
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _smtc.ButtonPressed -= OnSmtcButtonPressed; } catch { }
        try { _backingMediaPlayer.Dispose(); } catch { }
    }
}
