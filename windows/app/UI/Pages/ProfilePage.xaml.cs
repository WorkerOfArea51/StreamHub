using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class ProfilePage : Page
{
    private string _memberId = "SH-0001";
    private int _measureVersion;

    public ProfilePage()
    {
        InitializeComponent();
        KeyDown += OnPageKeyDown;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        RefreshAll();
        AppServices.Current.ProfileSync.ProfileUpdated += OnDataUpdated;
        AppServices.Current.WatchHistory.HistoryUpdated += OnDataUpdated;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _measureVersion++;
        AppServices.Current.ProfileSync.ProfileUpdated -= OnDataUpdated;
        AppServices.Current.WatchHistory.HistoryUpdated -= OnDataUpdated;
    }

    public void RefreshOnShellReturn()
    {
        if (IsLoaded) RefreshAll();
    }

    private void OnDataUpdated() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) RefreshAll(); });

    private async void RefreshAll()
    {
        var version = ++_measureVersion;
        var profile = AppServices.Current.ProfileSync.CurrentProfile;
        var gate = AppServices.Current.AccessGate;
        var preset = AppServices.Current.ProfileSync.GetCurrentPreset();

        RoleEyebrowText.Text = gate.IsOwner
            ? "\u2726 OWNER"
            : (gate.RemainingDays < 0 ? "\u2726 VIP MEMBER" : $"\u2726 VIP \u00B7 {gate.RemainingDays}D");

        HeroNameText.Text = string.IsNullOrWhiteSpace(profile.CustomName)
            ? "My Profile"
            : profile.CustomName;
        HeroBioText.Text = string.IsNullOrWhiteSpace(profile.CustomTagline)
            ? "Your viewing pulse, library signals, and profile actions."
            : profile.CustomTagline;

        _memberId = string.IsNullOrWhiteSpace(profile.MemberId) ? "SH-LOCAL" : profile.MemberId;
        MemberIdText.Text = _memberId;

        AvatarBadge.BorderBrush = new SolidColorBrush(ParseHexColor(preset.RingHex));
        AvatarBadge.Background = new SolidColorBrush(ParseHexColor(preset.FillHex));
        AvatarGlyph.Glyph = preset.Glyph;
        BindAvatarVisual(AvatarEllipse, AvatarImageBrush, AvatarGlyph, preset, profile.AvatarUri, DispatcherQueue);

        var historyCount = AppServices.Current.WatchHistory.GetAllRecent().Count;
        HistoryValueText.Text = historyCount == 0
            ? "Empty"
            : $"{historyCount} Item{(historyCount == 1 ? string.Empty : "s")}";

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        VersionPillText.Text = ver is not null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v4.8.458";

        var prefs = AppServices.Current.StorageAndPrefs;
        var disk = await Task.Run(prefs.MeasureDetailedBreakdown);
        if (version == _measureVersion)
            StorageValueText.Text = StorageAndPrefsService.FormatBytes(disk.TotalAppBytes);
    }

    private static readonly DependencyProperty BoundAvatarKeyProperty = DependencyProperty.RegisterAttached(
        "BoundAvatarKey",
        typeof(string),
        typeof(ProfilePage),
        new PropertyMetadata(null));

    internal static void BindAvatarVisual(
        Microsoft.UI.Xaml.Shapes.Ellipse avatarEllipse,
        ImageBrush imageBrush,
        FrameworkElement fallbackGlyph,
        PresetAvatarInfo preset,
        string? customAvatarUri,
        DispatcherQueue? queue)
    {
        var avatarKey = !string.IsNullOrWhiteSpace(customAvatarUri)
            ? $"CUSTOM|{customAvatarUri}"
            : (preset.AssetUri is not null ? $"PRESET|{preset.AssetUri}" : "GLYPH");
        if (Equals(imageBrush.GetValue(BoundAvatarKeyProperty), avatarKey))
            return;
        imageBrush.SetValue(BoundAvatarKeyProperty, avatarKey);

        if (!string.IsNullOrWhiteSpace(customAvatarUri) &&
            customAvatarUri.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            var cachedPath = TryMaterializeDataUriAvatar(customAvatarUri);
            if (!string.IsNullOrWhiteSpace(cachedPath))
            {
                imageBrush.ImageSource = new BitmapImage(new Uri(cachedPath));
                avatarEllipse.Visibility = Visibility.Visible;
                fallbackGlyph.Visibility = Visibility.Collapsed;
                return;
            }
        }

        if (!string.IsNullOrWhiteSpace(customAvatarUri) && Uri.TryCreate(customAvatarUri, UriKind.RelativeOrAbsolute, out var customUri))
        {
            if (customAvatarUri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                if (ImageDiskCacheService.TryGetCachedFileUri(customAvatarUri, out var cachedUri) && cachedUri is not null)
                    imageBrush.ImageSource = new BitmapImage(cachedUri);
                else
                {
                    imageBrush.ImageSource = new BitmapImage(customUri);
                    _ = Task.Run(async () =>
                    {
                        var local = await ImageDiskCacheService.GetOrDownloadPathAsync(customAvatarUri).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(local) && queue is not null)
                            queue.TryEnqueue(() => imageBrush.ImageSource = new BitmapImage(new Uri(local)));
                    });
                }
            }
            else
            {
                imageBrush.ImageSource = new BitmapImage(customUri);
            }
            avatarEllipse.Visibility = Visibility.Visible;
            fallbackGlyph.Visibility = Visibility.Collapsed;
            return;
        }

        if (preset.AssetUri is { } assetUri)
        {
            imageBrush.ImageSource = new BitmapImage(assetUri);
            avatarEllipse.Visibility = Visibility.Visible;
            fallbackGlyph.Visibility = Visibility.Collapsed;
            return;
        }

        imageBrush.ImageSource = null;
        avatarEllipse.Visibility = Visibility.Collapsed;
        fallbackGlyph.Visibility = Visibility.Visible;
    }

    private static string? TryMaterializeDataUriAvatar(string dataUri)
    {
        try
        {
            var markerIdx = dataUri.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
            if (markerIdx < 0) return null;
            var b64 = dataUri[(markerIdx + 7)..];
            var ext = dataUri.StartsWith("data:image/png", StringComparison.OrdinalIgnoreCase) ? ".png"
                : dataUri.StartsWith("data:image/webp", StringComparison.OrdinalIgnoreCase) ? ".webp"
                : ".jpg";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataUri))).AsSpan(0, 16).ToString();
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StreamHub", "avatar_cache");
            Directory.CreateDirectory(dir);
            var filePath = Path.Combine(dir, $"avatar_{hash}{ext}");
            if (!File.Exists(filePath))
                File.WriteAllBytes(filePath, Convert.FromBase64String(b64));
            return filePath;
        }
        catch
        {
            return null;
        }
    }

    internal static Color ParseHexColor(string hex)
    {
        var clean = hex.TrimStart('#');
        if (clean.Length == 8 && uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out var argb))
        {
            return ColorHelper.FromArgb((byte)((argb >> 24) & 0xFF), (byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
        }
        if (clean.Length == 6 && uint.TryParse(clean, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
        {
            return ColorHelper.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
        }
        return ColorHelper.FromArgb(255, 229, 9, 20);
    }

    private void OnOpenMyProfileSurfaceClicked(UI.Controls.ClickableSurface _) =>
        MainShellPage.ActiveInstance?.NavigateSection("myprofile");

    private void OnCopyIdClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(_memberId);
            Clipboard.SetContent(pkg);
            CopyStatusText.Text = "Copied!";
            CopyStatusText.Visibility = Visibility.Visible;
        }
        catch { }
    }

    private void OnOpenHistoryClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("history");

    private void OnOpenStorageClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("storage");

    private void OnOpenSettingsClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("settings");

    private void OnOpenDevicesClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("devices");

    private void OnOpenAboutClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateSection("about");

    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == global::Windows.System.VirtualKey.Escape)
        {
            MainShellPage.ActiveInstance?.NavigateBack();
            e.Handled = true;
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) =>
        MainShellPage.ActiveInstance?.NavigateBack();
}
