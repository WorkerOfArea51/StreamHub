using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StreamHub.Windows.Data.User;

namespace StreamHub.Windows.UI.Controls;

/// <summary>
/// Attached dependency property enabling one-line persistent disk caching on XAML DataTemplate Images.
/// </summary>
public static class ImgCache
{
    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached(
        "Url",
        typeof(string),
        typeof(ImgCache),
        new PropertyMetadata(null, OnUrlChanged));

    public static string? GetUrl(DependencyObject obj) => (string?)obj.GetValue(UrlProperty);
    public static void SetUrl(DependencyObject obj, string? value) => obj.SetValue(UrlProperty, value);

    private static void OnUrlChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is Image img)
            ImageDiskCacheService.BindImage(img, e.NewValue as string);
    }
}
