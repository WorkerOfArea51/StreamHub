using System;
using System.IO;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using StreamHub.Windows.Core;
using StreamHub.Windows.Data.User;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace StreamHub.Windows.UI.Pages;

public sealed record AvatarOptionModel(
    int Index,
    string Name,
    string Glyph,
    Brush FillBrush,
    Brush RingBrush,
    Thickness RingThickness,
    Brush LabelBrush,
    ImageSource? AvatarImageSource,
    Visibility ImageVisibility,
    Visibility GlyphVisibility);

public sealed partial class EditProfilePage : Page
{
    private int _selectedPresetIndex;
    private string _customAvatarUri = string.Empty;
    private string _initialName = string.Empty;
    private string _initialTagline = string.Empty;
    private int _initialPresetIndex;
    private string _initialAvatarUri = string.Empty;
    private string _initialBgUri = string.Empty;

    public EditProfilePage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        var profile = AppServices.Current.ProfileSync.CurrentProfile;
        NameBox.Text = profile.CustomName;
        TaglineBox.Text = profile.CustomTagline;
        _selectedPresetIndex = profile.AvatarPresetIndex;
        _customAvatarUri = profile.AvatarUri;
        BgUrlBox.Text = profile.BackgroundUri;

        _initialName = profile.CustomName;
        _initialTagline = profile.CustomTagline;
        _initialPresetIndex = profile.AvatarPresetIndex;
        _initialAvatarUri = profile.AvatarUri;
        _initialBgUri = profile.BackgroundUri;

        RefreshAvatarGrid();
        RefreshBgPreview();
        ClearCustomAvatarBtn.Visibility = string.IsNullOrWhiteSpace(_customAvatarUri) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshAvatarGrid()
    {
        var activeRing = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];
        var activeText = new SolidColorBrush(Colors.White);
        var inactiveText = (Brush)Application.Current.Resources["ShTextSecondaryBrush"];

        AvatarGridRepeater.ItemsSource = ProfileAndSyncService.PresetAvatars.Select(p =>
        {
            var selected = string.IsNullOrWhiteSpace(_customAvatarUri) && p.Index == _selectedPresetIndex;
            var assetUri = p.AssetUri;
            ImageSource? imgSrc = assetUri is not null ? new BitmapImage(assetUri) : null;
            return new AvatarOptionModel(
                p.Index,
                p.Name,
                p.Glyph,
                new SolidColorBrush(ProfilePage.ParseHexColor(p.FillHex)),
                selected ? activeRing : new SolidColorBrush(ProfilePage.ParseHexColor(p.RingHex)),
                selected ? new Thickness(3) : new Thickness(1.5),
                selected ? activeText : inactiveText,
                imgSrc,
                imgSrc is not null ? Visibility.Visible : Visibility.Collapsed,
                imgSrc is null ? Visibility.Visible : Visibility.Collapsed);
        }).ToList();
    }

    private void RefreshBgPreview()
    {
        var raw = BgUrlBox.Text?.Trim() ?? string.Empty;
        RemoveBgBtn.Visibility = string.IsNullOrWhiteSpace(raw) ? Visibility.Collapsed : Visibility.Visible;
        if (!string.IsNullOrWhiteSpace(raw) && Uri.TryCreate(raw, UriKind.RelativeOrAbsolute, out _))
        {
            ImageDiskCacheService.BindImage(BgPreviewImage, raw);
            BgPreviewHost.Visibility = Visibility.Visible;
        }
        else
        {
            BgPreviewImage.Source = null;
            BgPreviewHost.Visibility = Visibility.Collapsed;
        }
    }

    private void OnAvatarPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int idx)
        {
            _selectedPresetIndex = idx;
            _customAvatarUri = string.Empty;
            ClearCustomAvatarBtn.Visibility = Visibility.Collapsed;
            RefreshAvatarGrid();
        }
    }

    private void OnClearCustomAvatarClicked(object sender, RoutedEventArgs e)
    {
        _customAvatarUri = string.Empty;
        ClearCustomAvatarBtn.Visibility = Visibility.Collapsed;
        RefreshAvatarGrid();
    }

    private async void OnBrowseAvatarClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await PickImageFileAsync();
            if (string.IsNullOrWhiteSpace(path) || !IsLoaded) return;
            _customAvatarUri = await EncodeAvatarDataUriAsync(path) ?? path;
            ClearCustomAvatarBtn.Visibility = Visibility.Visible;
            RefreshAvatarGrid();
        }
        catch { }
    }

    private static async System.Threading.Tasks.Task<string?> EncodeAvatarDataUriAsync(string filePath)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(filePath);
            using var inStream = await file.OpenAsync(FileAccessMode.Read);
            var decoder = await BitmapDecoder.CreateAsync(inStream);
            uint targetSize = 160;
            var transform = new BitmapTransform
            {
                ScaledWidth = targetSize,
                ScaledHeight = targetSize,
                InterpolationMode = BitmapInterpolationMode.Fant
            };
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage);
            var pixels = pixelData.DetachPixelData();

            float quality = 0.82f;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                using var outStream = new InMemoryRandomAccessStream();
                var props = new BitmapPropertySet
                {
                    { "ImageQuality", new BitmapTypedValue(quality, global::Windows.Foundation.PropertyType.Single) }
                };
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream, props);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, targetSize, targetSize, 96, 96, pixels);
                await encoder.FlushAsync();

                if (outStream.Size <= 35_000 || attempt == 3)
                {
                    outStream.Seek(0);
                    var bytes = new byte[outStream.Size];
                    using var reader = new DataReader(outStream.GetInputStreamAt(0));
                    await reader.LoadAsync((uint)bytes.Length);
                    reader.ReadBytes(bytes);
                    var dataUri = "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
                    return dataUri.Length <= 49_152 ? dataUri : null;
                }
                quality = MathF.Max(0.28f, quality - 0.16f);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    private async void OnBrowseBgClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await PickImageFileAsync();
            if (!string.IsNullOrWhiteSpace(path) && IsLoaded) BgUrlBox.Text = path;
        }
        catch { }
    }

    private void OnRemoveBgClicked(object sender, RoutedEventArgs e) => BgUrlBox.Text = string.Empty;
    private void OnBgUrlChanged(object sender, TextChangedEventArgs e) => RefreshBgPreview();

    private static async System.Threading.Tasks.Task<string?> PickImageFileAsync()
    {
        if (MainWindow.ActiveInstance is null) return null;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".webp");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(MainWindow.ActiveInstance));
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private async void OnSaveChangesClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            if (XamlRoot is not null)
            {
                var dlg = new ContentDialog
                {
                    Title = "Display Name Required",
                    Content = "Please enter a display name before saving your profile.",
                    CloseButtonText = "OK",
                    RequestedTheme = ElementTheme.Dark
                };
                await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg);
            }
            NameBox.Focus(FocusState.Programmatic);
            return;
        }
        AppServices.Current.ProfileSync.UpdateLocalProfile(
            NameBox.Text.Trim(),
            TaglineBox.Text.Trim(),
            _selectedPresetIndex,
            _customAvatarUri,
            BgUrlBox.Text.Trim());
        MainShellPage.ActiveInstance?.NavigateBack();
    }

    private async void OnBackClicked(object sender, RoutedEventArgs e)
    {
        bool dirty = !string.Equals(NameBox.Text, _initialName, StringComparison.Ordinal) ||
                     !string.Equals(TaglineBox.Text, _initialTagline, StringComparison.Ordinal) ||
                     _selectedPresetIndex != _initialPresetIndex ||
                     !string.Equals(_customAvatarUri, _initialAvatarUri, StringComparison.Ordinal) ||
                     !string.Equals(BgUrlBox.Text, _initialBgUri, StringComparison.Ordinal);
        if (dirty && XamlRoot is not null)
        {
            var dlg = new ContentDialog
            {
                Title = "Discard profile changes?",
                Content = "You have unsaved edits to your profile. Leave without saving?",
                PrimaryButtonText = "Discard",
                CloseButtonText = "Keep Editing",
                DefaultButton = ContentDialogButton.Close,
                RequestedTheme = ElementTheme.Dark
            };
            if (await Dialogs.DialogHostHelper.TryShowAsync(XamlRoot, dlg) != ContentDialogResult.Primary) return;
        }
        MainShellPage.ActiveInstance?.NavigateBack();
    }
}
