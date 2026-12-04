using System;
using Microsoft.UI.Xaml;
using StreamHub.Windows.NativeOS;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Clean DWM-rounded desktop OSD capsule for Center-Top Buffer status, Hold-to-2x, and quick toasts.
/// </summary>
public sealed partial class PlayerFloatingPillWindow : Window
{
    public event Action? PillClicked;
    public double DesiredWidthDip { get; private set; } = 160;
    public double DesiredHeightDip => 30;

    public PlayerFloatingPillWindow(Window owner)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureFloatingOverlayWindow(this, owner, topMost: false, roundCorners: true);
    }

    public void ShowMessage(string text, string? badge = null, bool showSpinner = false, bool clickable = false, string borderHex = "#2CFFFFFF")
    {
        _ = borderHex;
        PrimaryText.Text = text;
        RadarSpinner.Visibility = showSpinner ? Visibility.Visible : Visibility.Collapsed;
        BadgePill.Visibility = !string.IsNullOrWhiteSpace(badge) ? Visibility.Visible : Visibility.Collapsed;
        BadgeText.Text = badge ?? string.Empty;
        PillBtn.IsHitTestVisible = clickable;
        PillBtn.Measure(new global::Windows.Foundation.Size(380, 30));
        DesiredWidthDip = Math.Clamp(PillBtn.DesiredSize.Width + 8, 88, 340);
        WindowBackdropHelper.SetOverlayClickThrough(this, !clickable);
        WindowBackdropHelper.ShowWindowNoActivate(this, true);
    }

    public void HidePill() => WindowBackdropHelper.ShowWindowNoActivate(this, false);

    private void OnPillClick(object sender, RoutedEventArgs e) => PillClicked?.Invoke();
}
