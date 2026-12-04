using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;

namespace StreamHub.Windows.UI.Menus;

/// <summary>
/// Shared right-click quick-actions &amp; folder picker builder matching Android's
/// MediaQuickActionsSheet and Hero Carousel FolderSelectionDialog across Home, Search, and My List.
/// </summary>
public static class MediaContextMenuHelper
{
    public static MenuFlyout CreateMediaQuickActionsFlyout(
        MediaItem media,
        XamlRoot xamlRoot,
        Action? onMutated = null)
    {
        var flyout = new MenuFlyout();
        var progress = AppServices.Current.WatchHistory.GetProgress(media.Id);
        var ordered = Data.Catalog.EpisodeOrderingService.NormalizeAndSort(media.Episodes);
        var isCompleted = WatchHistoryService.IsMediaCompleted(progress, ordered.Count);
        var isInProgress = progress is not null && progress.PositionMs > 5_000 && !isCompleted;
        var inMyList = AppServices.Current.MyList.Contains(media.Id);
        var isFav = AppServices.Current.MyList.IsFavorite(media.Id);
        var currentCollection = AppServices.Current.MyList.GetCollection(media.Id);

        // Determine episode index to resume
        int resumeIdx = 0;
        if (progress is not null && ordered.Count > 0)
        {
            var found = ordered.FindIndex(ep =>
                (!string.IsNullOrWhiteSpace(progress.EpisodeTitle) && ep.Title.Equals(progress.EpisodeTitle, StringComparison.OrdinalIgnoreCase)) ||
                ep.EpisodeNumber == progress.EpisodeNumber);
            if (found >= 0) resumeIdx = found;
        }

        // Disabled header row with Title & status
        var statusTag = isCompleted
            ? " · ✓ Completed"
            : (isInProgress && progress!.DurationMs > progress.PositionMs
                ? $" · {Math.Max(1, (progress.DurationMs - progress.PositionMs) / 60_000L)}m left"
                : string.Empty);

        flyout.Items.Add(new MenuFlyoutItem
        {
            Text = $"{media.Title}{statusTag}",
            IsEnabled = false
        });
        flyout.Items.Add(new MenuFlyoutSeparator());

        // 1. Primary Play / Resume / Replay
        var playItem = new MenuFlyoutItem
        {
            Text = isInProgress ? $"Resume Playback (EP {progress!.EpisodeNumber})" : (isCompleted ? "Replay Media" : "Play Now"),
            Icon = new FontIcon { Glyph = "\uE768" }
        };
        playItem.Click += (_, _) => MainWindow.ActiveInstance?.OpenPlayer(media, isInProgress ? resumeIdx : 0);
        flyout.Items.Add(playItem);

        // 2. Restart from 0:00 if watched/watching
        if (isInProgress || isCompleted)
        {
            var restartItem = new MenuFlyoutItem
            {
                Text = "Play from Beginning",
                Icon = new FontIcon { Glyph = "\uE893" }
            };
            restartItem.Click += (_, _) =>
            {
                var firstEp = ordered.Count > 0 ? ordered[0] : null;
                bool isMovie = media.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
                               media.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase);
                AppServices.Current.WatchHistory.SaveProgress(new PlaybackProgress
                {
                    MediaId = media.Id,
                    EpisodeNumber = firstEp?.EpisodeNumber ?? 1,
                    PositionMs = 0,
                    DurationMs = progress?.DurationMs ?? 0,
                    LastUpdated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Title = media.Title,
                    PosterUrl = media.PosterUrl,
                    BackdropUrl = media.BannerUrl,
                    MediaType = media.Type,
                    EpisodeTitle = firstEp?.Title ?? string.Empty,
                    SeasonNumber = firstEp?.SeasonNumber ?? (media.SeasonNumber > 0 ? media.SeasonNumber : 1),
                    CompletedEpisodeIndices = progress?.CompletedEpisodeIndices ?? new HashSet<int>()
                },
                totalEpisodes: ordered.Count,
                isMovie: isMovie,
                explicitRestartToZero: true);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                MainWindow.ActiveInstance?.OpenPlayer(media, 0);
            };
            flyout.Items.Add(restartItem);
        }

        // 3. Mark Completed / Remove Completed Mark
        var watchedItem = new MenuFlyoutItem
        {
            Text = isCompleted ? "Remove Completed Mark" : "Mark as Completed / Watched",
            Icon = new FontIcon { Glyph = isCompleted ? "\uE711" : "\uE73E" }
        };
        watchedItem.Click += (_, _) =>
        {
            AppServices.Current.WatchHistory.MarkCompleted(media, !isCompleted);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            onMutated?.Invoke();
        };
        flyout.Items.Add(watchedItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 4. Add / Remove Favorites
        var favItem = new MenuFlyoutItem
        {
            Text = isFav ? "Remove from Favorites" : "Add to Favorites",
            Icon = new FontIcon
            {
                Glyph = isFav ? "\uEB52" : "\uEB51",
                Foreground = isFav ? new SolidColorBrush(Colors.Gold) : null
            }
        };
        favItem.Click += (_, _) =>
        {
            AppServices.Current.MyList.ToggleFavorite(media.Id);
            _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
            onMutated?.Invoke();
        };
        flyout.Items.Add(favItem);

        // 5. Save / Move to Folder submenu
        var folderSub = new MenuFlyoutSubItem
        {
            Text = inMyList ? $"Folder: {currentCollection}" : "Save to Folder",
            Icon = new FontIcon { Glyph = "\uE8B7" }
        };
        foreach (var col in AppServices.Current.MyList.GetAllCollections())
        {
            var isCurrent = inMyList && col.Equals(currentCollection, StringComparison.OrdinalIgnoreCase);
            var colItem = new ToggleMenuFlyoutItem
            {
                Text = col,
                IsChecked = isCurrent
            };
            colItem.Click += (_, _) =>
            {
                AppServices.Current.MyList.SetCollection(media.Id, col);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            };
            folderSub.Items.Add(colItem);
        }
        folderSub.Items.Add(new MenuFlyoutSeparator());
        var newFolderItem = new MenuFlyoutItem
        {
            Text = "+ New Folder...",
            Icon = new FontIcon { Glyph = "\uE8F4" }
        };
        newFolderItem.Click += async (_, _) =>
        {
            var name = await PromptNewFolderNameAsync(xamlRoot);
            if (!string.IsNullOrWhiteSpace(name))
            {
                AppServices.Current.MyList.SetCollection(media.Id, name);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            }
        };
        folderSub.Items.Add(newFolderItem);
        flyout.Items.Add(folderSub);

        if (inMyList)
        {
            var removeListItem = new MenuFlyoutItem
            {
                Text = "Remove from My List",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            removeListItem.Click += (_, _) =>
            {
                AppServices.Current.MyList.Remove(media.Id);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            };
            flyout.Items.Add(removeListItem);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        // 6. Download Offline / Open Downloads
        if (media.Episodes.Count > 0)
        {
            var allDone = Enumerable.Range(0, media.Episodes.Count)
                .All(i => AppServices.Current.Downloads.GetItem(media.Id, i)?.IsCompleted == true);
            var dlItem = new MenuFlyoutItem
            {
                Text = allDone ? "✓ View in Offline Downloads" : "Download Offline",
                Icon = new FontIcon { Glyph = "\uE896" }
            };
            dlItem.Click += (_, _) =>
            {
                if (allDone) MainWindow.ActiveInstance?.NavigateToShellSection("downloads");
                else AppServices.Current.Downloads.EnqueueSeriesAll(media, media.Episodes);
                onMutated?.Invoke();
            };
            flyout.Items.Add(dlItem);
        }

        // 7. View Details & Episodes
        var detailsItem = new MenuFlyoutItem
        {
            Text = "View Details & Episodes",
            Icon = new FontIcon { Glyph = "\uE946" }
        };
        detailsItem.Click += (_, _) => MainWindow.ActiveInstance?.OpenDetails(media);
        flyout.Items.Add(detailsItem);

        // 8. Remove from Continue Watching (if currently in progress)
        if (isInProgress)
        {
            var remHistoryItem = new MenuFlyoutItem
            {
                Text = "Remove from Continue Watching",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            remHistoryItem.Click += (_, _) =>
            {
                AppServices.Current.WatchHistory.RemoveProgress(media.Id);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            };
            flyout.Items.Add(remHistoryItem);
        }

        return flyout;
    }

    /// <summary>
    /// Hero Carousel My List right-click flyout (mirrors Android's FolderSelectionDialog on long-press).
    /// </summary>
    public static MenuFlyout CreateHeroFolderFlyout(
        MediaItem media,
        XamlRoot xamlRoot,
        Action? onMutated = null)
    {
        var flyout = new MenuFlyout();
        var inMyList = AppServices.Current.MyList.Contains(media.Id);
        var currentCol = AppServices.Current.MyList.GetCollection(media.Id);

        flyout.Items.Add(new MenuFlyoutItem
        {
            Text = $"Save \"{media.Title}\" to Folder",
            IsEnabled = false
        });
        flyout.Items.Add(new MenuFlyoutSeparator());

        foreach (var col in AppServices.Current.MyList.GetAllCollections())
        {
            var isSelected = inMyList && col.Equals(currentCol, StringComparison.OrdinalIgnoreCase);
            var item = new ToggleMenuFlyoutItem
            {
                Text = col,
                IsChecked = isSelected
            };
            item.Click += (_, _) =>
            {
                AppServices.Current.MyList.SetCollection(media.Id, col);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            };
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        var createItem = new MenuFlyoutItem
        {
            Text = "+ New Folder...",
            Icon = new FontIcon { Glyph = "\uE8F4" }
        };
        createItem.Click += async (_, _) =>
        {
            var name = await PromptNewFolderNameAsync(xamlRoot);
            if (!string.IsNullOrWhiteSpace(name))
            {
                AppServices.Current.MyList.SetCollection(media.Id, name);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            }
        };
        flyout.Items.Add(createItem);

        if (inMyList)
        {
            var removeItem = new MenuFlyoutItem
            {
                Text = "Remove from My List",
                Icon = new FontIcon { Glyph = "\uE74D" }
            };
            removeItem.Click += (_, _) =>
            {
                AppServices.Current.MyList.Remove(media.Id);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                onMutated?.Invoke();
            };
            flyout.Items.Add(removeItem);
        }

        return flyout;
    }

    public static async Task<string?> PromptNewFolderNameAsync(XamlRoot xamlRoot)
    {
        var input = new TextBox { PlaceholderText = "e.g. Weekend Binge, Top Shonen...", MaxLength = 40 };
        var dialog = new ContentDialog
        {
            Title = "Create New Collection Folder",
            Content = input,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = ElementTheme.Dark
        };
        var res = await Dialogs.DialogHostHelper.TryShowAsync(xamlRoot, dialog);
        if (res != ContentDialogResult.Primary) return null;
        var text = input.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text) || StreamHub.Windows.Data.User.MyListService.IsReservedCollectionName(text))
            return null;
        return text;
    }

    /// <summary>
    /// Attaches a unified ~460ms press-and-hold detector (touchscreen, pen, or mouse primary press)
    /// that cancels automatically on movement &gt; 8px or release, returning a suppression check.
    /// </summary>
    public static Func<bool> AttachHoldDetector(
        UIElement target,
        Func<bool>? shouldCancel,
        Action<global::Windows.Foundation.Point> onHoldTriggered)
    {
        bool holdFired = false;
        long holdTick = 0;
        global::Windows.Foundation.Point downPt = default;
        var timer = target.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(460);
        timer.IsRepeating = false;

        timer.Tick += (_, _) =>
        {
            if (shouldCancel?.Invoke() == true) return;
            holdFired = true;
            holdTick = Environment.TickCount64;
            onHoldTriggered(downPt);
        };

        target.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (IsInsideButton(e.OriginalSource as DependencyObject, target)) return;
            var pt = e.GetCurrentPoint(target);
            if (pt.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !pt.Properties.IsLeftButtonPressed)
                return;
            if (shouldCancel?.Invoke() == true) return;

            holdFired = false;
            downPt = pt.Position;
            timer.Stop();
            timer.Start();
        }), true);

        target.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (!timer.IsRunning) return;
            var pos = e.GetCurrentPoint(target).Position;
            if (Math.Abs(pos.X - downPt.X) > 8.0 || Math.Abs(pos.Y - downPt.Y) > 8.0 || shouldCancel?.Invoke() == true)
                timer.Stop();
        }), true);

        void StopTimer(object _, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs __) => timer.Stop();
        target.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(StopTimer), true);
        target.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(StopTimer), true);
        target.AddHandler(UIElement.PointerExitedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(StopTimer), true);
        if (target is FrameworkElement fe)
            fe.Unloaded += (_, _) => timer.Stop();

        return () =>
        {
            if (!holdFired) return false;
            // Suppress both PointerReleased and Tapped from the same hold gesture, then expire after 600ms
            if ((Environment.TickCount64 - holdTick) < 600)
                return true;
            holdFired = false;
            return false;
        };
    }

    private static bool IsInsideButton(DependencyObject? node, DependencyObject stopAt)
    {
        while (node is not null && node != stopAt)
        {
            if (node is Button) return true;
            node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
        }
        return false;
    }
}
