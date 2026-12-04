using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.Player.Engine;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Draggable obsidian Stats for Nerds card floating over native video playback.
/// </summary>
public sealed partial class StatsForNerdsWindow : Window
{
    public event Action? CloseRequested;

    public StatsForNerdsWindow(Window owner)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureFloatingOverlayWindow(this, owner, topMost: false, roundCorners: true);
    }

    public void UpdateStats(
        MpvStatsSnapshot s,
        string audioProfile,
        int audioDelayMs,
        double speed = 1.0,
        string aspectLabel = "FIT",
        double zoomScale = 1.0,
        string cacheSummary = "Local Stream Proxy")
    {
        HwDecText.Text = $"D3D11 · {s.HwDecMode}";
        var parenIdx = s.VideoCodec.IndexOf('(');
        var cleanCodec = (parenIdx > 0 ? s.VideoCodec[..parenIdx] : s.VideoCodec).Trim();
        CodecResText.Text = $"{cleanCodec} · {s.Resolution}";
        FpsDropText.Text = $"{s.Fps:F2} fps · {s.DroppedFrames} drop";
        CacheText.Text = $"{s.CacheSeconds:F1}s / 256 MB";
        var kbps = s.SpeedBytesPerSec / 1024.0;
        SpeedText.Text = kbps >= 1024 ? $"{kbps / 1024.0:F1} MB/s" : $"{kbps:F0} KB/s";
        AudioText.Text = $"{s.AudioCodec} · {audioDelayMs}ms ({audioProfile})";
        RateAspectText.Text = $"{speed:F2}x · {aspectLabel} · {(int)Math.Round(zoomScale * 100)}%";
        PrecacheText.Text = cacheSummary;
    }

    private void OnDragPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsButtonAncestor(dep)) return;
        WindowBackdropHelper.BeginDragMove(this);
    }

    private static bool IsButtonAncestor(DependencyObject obj)
    {
        while (obj is not null)
        {
            if (obj is Microsoft.UI.Xaml.Controls.Button) return true;
            obj = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(obj);
        }
        return false;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
