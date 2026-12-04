using System;
using Microsoft.UI.Xaml;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.UI.Controls;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Clean DWM-rounded desktop resume bar displaying "Resumed MM:SS" with an instant "Restart" action.
/// </summary>
public sealed partial class SmartResumePillWindow : Window
{
    public event Action? StartOverRequested;
    public event Action? DismissRequested;

    public SmartResumePillWindow(nint ownerHwnd)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureFloatingOverlayWindow(this, ownerHwnd, topMost: false, roundCorners: true);
    }

    public double DesiredWidthDip
    {
        get
        {
            PillContent.Measure(new global::Windows.Foundation.Size(480, 36));
            return Math.Clamp(PillContent.DesiredSize.Width + 28, 220, 360);
        }
    }

    public double DesiredHeightDip => 34;

    public void ShowResume(double seconds)
    {
        ResumeLabel.Text = $"Resumed {MpvSeekbarControl.FormatTime(seconds)}";
        WindowBackdropHelper.ShowWindowNoActivate(this, true);
    }

    public void HidePill() => WindowBackdropHelper.ShowWindowNoActivate(this, false);

    private void OnStartOverClick(object sender, RoutedEventArgs e) => StartOverRequested?.Invoke();
    private void OnDismissClick(object sender, RoutedEventArgs e) => DismissRequested?.Invoke();
}
