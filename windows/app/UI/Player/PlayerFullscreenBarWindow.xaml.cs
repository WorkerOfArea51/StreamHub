using System;
using Microsoft.UI.Xaml;
using StreamHub.Windows.NativeOS;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Borderless owned Fullscreen bottom transport + seekbar window so fullscreen auto-hide
/// keeps the underlying Direct3D11 video surface pixel-locked without resize jitter.
/// </summary>
public sealed partial class PlayerFullscreenBarWindow : Window
{
    public PlayerTransportBarControl ControlBar => Bar;
    public event Action? LayoutHeightChanged;
    public double DesiredHeightDip => Math.Clamp(Bar.ActualHeight > 1 ? Bar.ActualHeight : 82, 68, 156);

    public PlayerFullscreenBarWindow(Window owner)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureFloatingOverlayWindow(this, owner, topMost: false, roundCorners: false);
        Bar.SizeChanged += (_, _) => LayoutHeightChanged?.Invoke();
    }
}
