using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;

namespace StreamHub.Windows.UI.Dialogs;

/// <summary>
/// Android BatchDownloadDialog parity: multi-select episode picker for offline queuing
/// with Select All / Clear Unqueued toggles and already-saved awareness.
/// </summary>
public static class BatchDownloadDialog
{
    public static async Task<IReadOnlyList<int>> ShowAsync(
        XamlRoot xamlRoot,
        MediaItem item,
        IReadOnlyList<(int GlobalIndex, Episode Ep)> candidates)
    {
        var listPanel = new StackPanel { Spacing = 6 };
        var checkboxes = new List<(int Index, CheckBox Box, bool AlreadyDone)>();
        var countText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 160, 164, 178))
        };

        void UpdateCount()
        {
            int picked = checkboxes.Count(c => !c.AlreadyDone && c.Box.IsChecked == true);
            countText.Text = picked == 0 ? "Select episodes to download offline" : $"{picked} episode(s) queued for download";
        }

        foreach (var (globalIdx, ep) in candidates)
        {
            var existing = AppServices.Current.Downloads.GetItem(item.Id, globalIdx);
            bool done = existing?.IsCompleted == true;
            bool inFlight = existing is { Status: DownloadItemStatus.Downloading or DownloadItemStatus.Queued };

            var label = string.IsNullOrWhiteSpace(ep.Title) ? $"Episode {ep.EpisodeNumber}" : $"EP {ep.EpisodeNumber} · {ep.Title}";
            if (done) label += "  (✓ Offline)";
            else if (inFlight) label += "  (In Queue)";
            else if (!string.IsNullOrWhiteSpace(ep.FileSize)) label += $"  ·  {ep.FileSize}";

            var cb = new CheckBox
            {
                Content = label,
                IsChecked = !done && !inFlight,
                IsEnabled = !done && !inFlight,
                MinHeight = 32
            };
            cb.Checked += (_, _) => UpdateCount();
            cb.Unchecked += (_, _) => UpdateCount();
            checkboxes.Add((globalIdx, cb, done || inFlight));
            listPanel.Children.Add(cb);
        }

        UpdateCount();

        var selectAllBtn = new Button
        {
            Content = "Select Available",
            Padding = new Thickness(12, 5, 12, 5),
            CornerRadius = new CornerRadius(8)
        };
        selectAllBtn.Click += (_, _) =>
        {
            foreach (var c in checkboxes)
                if (!c.AlreadyDone) c.Box.IsChecked = true;
            UpdateCount();
        };

        var clearBtn = new Button
        {
            Content = "Clear Selection",
            Padding = new Thickness(12, 5, 12, 5),
            CornerRadius = new CornerRadius(8)
        };
        clearBtn.Click += (_, _) =>
        {
            foreach (var c in checkboxes)
                if (!c.AlreadyDone) c.Box.IsChecked = false;
            UpdateCount();
        };

        var headerBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { selectAllBtn, clearBtn }
        };

        var scroll = new ScrollViewer
        {
            MaxHeight = 340,
            Content = listPanel
        };

        var root = new StackPanel
        {
            Width = 460,
            Spacing = 12,
            Children = { countText, headerBar, scroll }
        };

        var dlg = new ContentDialog
        {
            Title = $"Download Episodes · {item.Title}",
            Content = root,
            PrimaryButtonText = "Download Selected",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark
        };

        if (await DialogHostHelper.TryShowAsync(xamlRoot, dlg) != ContentDialogResult.Primary)
            return Array.Empty<int>();

        return checkboxes
            .Where(c => !c.AlreadyDone && c.Box.IsChecked == true)
            .Select(c => c.Index)
            .ToList();
    }
}
