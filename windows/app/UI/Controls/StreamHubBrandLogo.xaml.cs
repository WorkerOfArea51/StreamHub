using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace StreamHub.Windows.UI.Controls;

/// <summary>
/// Official StreamHub animated brand logo matching Android's StreamHubBrandLogo.kt and SplashScreen.kt.
/// Renders the #1E2230 squircle, tri-color neon border/triangle (#FF3366 -> #FF6B00 -> #FFD700),
/// and 3 animated equalizer bars (#38BDF8, #FF3366, #FFD700).
/// </summary>
public sealed partial class StreamHubBrandLogo : UserControl
{
    public bool AnimateWaveforms { get; set; }
    public bool ShowGlow { get; set; }

    public StreamHubBrandLogo()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AmbientGlow.Visibility = ShowGlow ? Visibility.Visible : Visibility.Collapsed;
        if (AnimateWaveforms)
        {
            WaveStoryboard.Begin();
            if (ShowGlow) GlowStoryboard.Begin();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        WaveStoryboard.Stop();
        GlowStoryboard.Stop();
    }
}
