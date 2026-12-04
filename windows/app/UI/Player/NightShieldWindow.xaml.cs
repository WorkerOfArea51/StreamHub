using Microsoft.UI.Xaml;
using StreamHub.Windows.NativeOS;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Click-through Win32 layered amber eye-comfort shield positioned directly above native D3D11 video.
/// </summary>
public sealed partial class NightShieldWindow : Window
{
    public NightShieldWindow(nint ownerHwnd)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureLayeredTintWindow(this, ownerHwnd, alpha: 48);
    }
}
