using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.NativeOS;
using StreamHub.Windows.UI.Controls;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Android Centered/Seekbar Scrubbing Preview HUD capsule showing target timestamp, delta pill, and total duration.
/// </summary>
public sealed partial class PlayerScrubTooltipWindow : Window
{
    private static readonly SolidColorBrush PositiveBg = new(global::Windows.UI.Color.FromArgb(42, 74, 222, 128));
    private static readonly SolidColorBrush PositiveFg = new(global::Windows.UI.Color.FromArgb(255, 74, 222, 128));
    private static readonly SolidColorBrush NegativeBg = new(global::Windows.UI.Color.FromArgb(42, 248, 113, 113));
    private static readonly SolidColorBrush NegativeFg = new(global::Windows.UI.Color.FromArgb(255, 248, 113, 113));

    public PlayerScrubTooltipWindow(nint ownerHwnd)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureFloatingOverlayWindow(this, ownerHwnd, topMost: false, roundCorners: true, clickThrough: true);
    }

    public double DesiredWidthDip
    {
        get
        {
            PillContent.Measure(new global::Windows.Foundation.Size(420, 44));
            return Math.Clamp(PillContent.DesiredSize.Width + 32, 190, 340);
        }
    }

    public void UpdateScrub(double targetSec, double currentSec, double durationSec)
    {
        TargetTimeText.Text = MpvSeekbarControl.FormatTime(targetSec);
        DurationText.Text = $"/ {MpvSeekbarControl.FormatTime(durationSec)}";

        var delta = targetSec - currentSec;
        if (Math.Abs(delta) >= 1.0)
        {
            var sign = delta >= 0 ? "+" : "-";
            DeltaText.Text = $"{sign}{MpvSeekbarControl.FormatTime(Math.Abs(delta))}";
            DeltaBadge.Background = delta >= 0 ? PositiveBg : NegativeBg;
            DeltaText.Foreground = delta >= 0 ? PositiveFg : NegativeFg;
            DeltaBadge.Visibility = Visibility.Visible;
        }
        else
        {
            DeltaBadge.Visibility = Visibility.Collapsed;
        }

        WindowBackdropHelper.ShowWindowNoActivate(this, true);
    }

    public void HideTooltip() => WindowBackdropHelper.ShowWindowNoActivate(this, false);
}
