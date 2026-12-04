using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace StreamHub.Windows.UI.Dialogs;

/// <summary>
/// Serializes ContentDialog presentations per XamlRoot to prevent WinUI COMException (0x80000019)
/// when two dialogs race or a dialog is triggered on a detached XamlRoot.
/// </summary>
internal static class DialogHostHelper
{
    private static readonly SemaphoreSlim ShowGate = new(1, 1);

    public static async Task<ContentDialogResult> TryShowAsync(XamlRoot? xamlRoot, ContentDialog dialog)
    {
        if (xamlRoot is null) return ContentDialogResult.None;
        if (!await ShowGate.WaitAsync(0)) return ContentDialogResult.None;
        try
        {
            if (VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(p => p.Child is ContentDialog))
                return ContentDialogResult.None;

            dialog.XamlRoot = xamlRoot;
            return await dialog.ShowAsync();
        }
        catch
        {
            return ContentDialogResult.None;
        }
        finally
        {
            ShowGate.Release();
        }
    }
}
