using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;

namespace StreamHub.Windows.UI.Dialogs;

/// <summary>
/// WinUI 3 adaptation of Android's MediaQuickActionsSheet modal,
/// triggered via Right-Click or Press-and-Hold on Continue Watching and Catalog Shelf cards.
/// </summary>
public sealed class MediaQuickActionsDialog : ContentDialog
{
    private static readonly Brush SheetBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 19, 28));
    private static readonly Brush HeaderCardBg = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 25, 38));
    private static readonly Brush HeaderCardBorder = new SolidColorBrush(ColorHelper.FromArgb(255, 42, 42, 59));
    private static readonly Brush ActionRowBg = new SolidColorBrush(ColorHelper.FromArgb(255, 30, 30, 44));
    private static readonly Brush GreenStatusBg = new SolidColorBrush(ColorHelper.FromArgb(51, 76, 175, 80));
    private static readonly Brush GreenBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 76, 175, 80));
    private static readonly Brush OrangeStatusBg = new SolidColorBrush(ColorHelper.FromArgb(51, 255, 152, 0));
    private static readonly Brush OrangeBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 152, 0));
    private static readonly Brush BlueBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 100, 181, 246));
    private static readonly Brush VioletBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 179, 136, 255));
    private static readonly Brush GoldBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 245, 158, 11));
    private static readonly Brush RedBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 239, 83, 80));
    private static readonly Brush MutedBrush = new SolidColorBrush(ColorHelper.FromArgb(165, 255, 255, 255));

    private readonly MediaItem _media;
    private readonly Action? _onMutated;
    private readonly Action<MediaItem>? _onRemoveContinueWatching;
    private bool _openFolderPickerAfterClose;

    public MediaQuickActionsDialog(
        MediaItem media,
        Action? onMutated = null,
        Action<MediaItem>? onRemoveContinueWatching = null)
    {
        _media = media;
        _onMutated = onMutated;
        _onRemoveContinueWatching = onRemoveContinueWatching;

        RequestedTheme = ElementTheme.Dark;
        Background = SheetBg;
        BorderBrush = HeaderCardBorder;
        CornerRadius = new CornerRadius(24);

        var progress = AppServices.Current.WatchHistory.GetProgress(media.Id);
        var ordered = Data.Catalog.EpisodeOrderingService.NormalizeAndSort(media.Episodes);
        bool isCompleted = WatchHistoryService.IsMediaCompleted(progress, ordered.Count);
        bool isWatchingInProgress = progress is not null && progress.PositionMs > 5_000 && !isCompleted;
        bool isMovie = media.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
                       media.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase);

        int resumeIdx = 0;
        if (progress is not null && ordered.Count > 0)
        {
            var found = ordered.FindIndex(ep =>
                (!string.IsNullOrWhiteSpace(progress.EpisodeTitle) && ep.Title.Equals(progress.EpisodeTitle, StringComparison.OrdinalIgnoreCase)) ||
                ep.EpisodeNumber == progress.EpisodeNumber);
            if (found >= 0) resumeIdx = found;
        }

        long remMinutes = (isWatchingInProgress && progress!.DurationMs > progress.PositionMs)
            ? Math.Max(1, (progress.DurationMs - progress.PositionMs) / 60_000L)
            : 0;

        double fraction = (isWatchingInProgress && progress!.DurationMs > 0)
            ? Math.Clamp((double)progress.PositionMs / progress.DurationMs, 0.04, 1.0)
            : 0.0;

        var primaryBrush = (Brush)Application.Current.Resources["ShPrimaryRedBrush"];

        // Title bar with Quick Actions label & top-right close button (no horizontal drag line)
        var titleGrid = new Grid { Width = 388, ColumnSpacing = 10 };
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Quick Actions",
            FontSize = 16,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Colors.White)
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Choose an action",
            FontSize = 12,
            Foreground = MutedBrush
        });

        var closeBtn = new Button
        {
            Content = "✕",
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(15),
            Background = new SolidColorBrush(ColorHelper.FromArgb(35, 255, 255, 255)),
            Foreground = new SolidColorBrush(Colors.White),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        closeBtn.Click += (_, _) => Hide();
        Grid.SetColumn(titleStack, 0);
        Grid.SetColumn(closeBtn, 1);
        titleGrid.Children.Add(titleStack);
        titleGrid.Children.Add(closeBtn);
        Title = titleGrid;

        // Root container
        var root = new StackPanel { Width = 388, Spacing = 14 };

        // Top Header Media Preview Card (Android MediaQuickActionsSheet 86x54 layout)
        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = HeaderCardBg,
            BorderBrush = HeaderCardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12)
        };
        var previewGrid = new Grid { ColumnSpacing = 12 };
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var thumbBox = new Grid
        {
            Width = 86,
            Height = 54
        };
        var thumbClip = new Border
        {
            Width = 86,
            Height = 54,
            CornerRadius = new CornerRadius(8),
            Background = ActionRowBg
        };
        var thumbGrid = new Grid();
        var img = new Image { Stretch = Stretch.UniformToFill };
        var artUrl = !string.IsNullOrWhiteSpace(media.BannerUrl) ? media.BannerUrl : media.PosterUrl;
        ImageDiskCacheService.BindImage(img, artUrl);
        thumbGrid.Children.Add(img);

        if (isCompleted)
        {
            thumbGrid.Children.Add(new Border
            {
                Height = 3,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = GreenBrush
            });
        }
        else if (isWatchingInProgress && fraction > 0)
        {
            var barBg = new Border { Height = 3, VerticalAlignment = VerticalAlignment.Bottom, Background = new SolidColorBrush(ColorHelper.FromArgb(140, 0, 0, 0)) };
            barBg.Child = new Border { Width = fraction * 86, HorizontalAlignment = HorizontalAlignment.Left, Background = primaryBrush };
            thumbGrid.Children.Add(barBg);
        }

        thumbClip.Child = thumbGrid;
        thumbBox.Children.Add(thumbClip);
        Grid.SetColumn(thumbBox, 0);

        var metaPanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        metaPanel.Children.Add(new TextBlock
        {
            Text = media.Title,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Colors.White)
        });

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (isCompleted)
        {
            statusRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = GreenStatusBg,
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock { Text = "Completed ✓", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = GreenBrush }
            });
        }
        else if (isWatchingInProgress)
        {
            statusRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = OrangeStatusBg,
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock { Text = remMinutes > 0 ? $"{remMinutes}m left" : "In Progress", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = OrangeBrush }
            });
        }

        string subMeta = isMovie
            ? (!string.IsNullOrWhiteSpace(media.ReleaseYear) ? $"Movie • {media.ReleaseYear}" : "Movie")
            : $"S{Math.Max(1, progress?.SeasonNumber ?? media.SeasonNumber)}:E{Math.Max(1, progress?.EpisodeNumber ?? 1)}";
        statusRow.Children.Add(new TextBlock
        {
            Text = subMeta,
            FontSize = 12,
            Foreground = MutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        metaPanel.Children.Add(statusRow);

        Grid.SetColumn(metaPanel, 1);
        previewGrid.Children.Add(thumbBox);
        previewGrid.Children.Add(metaPanel);
        previewCard.Child = previewGrid;
        root.Children.Add(previewCard);

        // Action List
        var actionsPanel = new StackPanel { Spacing = 8 };

        // 1. Primary Play / Resume / Replay
        actionsPanel.Children.Add(BuildActionRow(
            "\uE768",
            primaryBrush,
            isWatchingInProgress ? "Resume Playback" : (isCompleted ? "Replay Media" : "Play Now"),
            isWatchingInProgress
                ? (remMinutes > 0 ? $"Continue from {remMinutes}m remaining" : "Resume where you left off")
                : (isMovie ? "Play movie from start" : "Start watching from Episode 1"),
            () =>
            {
                Hide();
                MainWindow.ActiveInstance?.OpenPlayer(media, isWatchingInProgress ? resumeIdx : 0);
            }));

        // 2. Mark Completed / Remove Completed Mark
        actionsPanel.Children.Add(BuildActionRow(
            isCompleted ? "\uE711" : "\uE73E",
            isCompleted ? RedBrush : GreenBrush,
            isCompleted ? "Remove Completed Mark" : "Mark as Completed / Watched",
            isCompleted ? "Clear the green mark and reset watch progress" : "Mark this title as completed with green mark",
            () =>
            {
                AppServices.Current.WatchHistory.MarkCompleted(media, !isCompleted);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                _onMutated?.Invoke();
                Hide();
            }));

        // 3. Play from Beginning
        if (isWatchingInProgress || isCompleted)
        {
            actionsPanel.Children.Add(BuildActionRow(
                "\uE893",
                BlueBrush,
                "Play from Beginning",
                $"Restart this {(isMovie ? "movie" : "episode")} from 0:00",
                () =>
                {
                    var firstEp = ordered.Count > 0 ? ordered[0] : null;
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
                    Hide();
                    MainWindow.ActiveInstance?.OpenPlayer(media, 0);
                }));
        }

        // 4. Favorites toggle + Organize in Folder
        bool isFav = AppServices.Current.MyList.IsFavorite(media.Id);
        actionsPanel.Children.Add(BuildActionRow(
            isFav ? "\uEB52" : "\uEB51",
            isFav ? GoldBrush : MutedBrush,
            isFav ? "Remove from Favorites" : "Add to Favorites",
            isFav ? "Saved in your favorites library" : "Save to your favorites for instant access",
            () =>
            {
                AppServices.Current.MyList.ToggleFavorite(media.Id);
                _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                _onMutated?.Invoke();
                Hide();
            }));

        // 5. Folder organizer
        string currentCol = AppServices.Current.MyList.GetCollection(media.Id);
        bool inList = AppServices.Current.MyList.Contains(media.Id);
        actionsPanel.Children.Add(BuildActionRow(
            "\uE8B7",
            new SolidColorBrush(ColorHelper.FromArgb(255, 56, 189, 248)),
            inList ? $"Move Folder ({currentCol})" : "Save to Folder...",
            "Choose a collection folder in My List",
            () =>
            {
                _openFolderPickerAfterClose = true;
                Hide();
            }));

        // 6. View Details & Episodes
        actionsPanel.Children.Add(BuildActionRow(
            "\uE946",
            VioletBrush,
            "View Details & Episodes",
            "Open full synopsis, season arcs, and episode guide",
            () =>
            {
                Hide();
                MainWindow.ActiveInstance?.OpenDetails(media);
            }));

        // 7. Remove from Continue Watching (when in progress)
        if (isWatchingInProgress)
        {
            actionsPanel.Children.Add(BuildActionRow(
                "\uE74D",
                RedBrush,
                "Remove from Continue Watching",
                "Remove this title from your active watch rail",
                () =>
                {
                    Hide();
                    if (_onRemoveContinueWatching is not null)
                    {
                        _onRemoveContinueWatching(media);
                    }
                    else
                    {
                        AppServices.Current.WatchHistory.RemoveProgress(media.Id);
                        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
                        _onMutated?.Invoke();
                    }
                }));
        }

        root.Children.Add(new ScrollViewer
        {
            MaxHeight = 400,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = actionsPanel
        });

        Content = root;
    }

    private static Button BuildActionRow(string glyph, Brush iconTint, string title, string subtitle, Action onClick)
    {
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(14),
            Background = ActionRowBg,
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(25, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 14, 10)
        };

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var badge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = new SolidColorBrush(ColorHelper.FromArgb(34, 255, 255, 255)),
            Child = new FontIcon
            {
                Glyph = glyph,
                FontSize = 17,
                Foreground = iconTint,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(badge, 0);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White)
        });
        textStack.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 12,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = MutedBrush
        });
        Grid.SetColumn(textStack, 1);

        row.Children.Add(badge);
        row.Children.Add(textStack);
        btn.Content = row;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public static async Task ShowAsync(
        MediaItem media,
        XamlRoot xamlRoot,
        Action? onMutated = null,
        Action<MediaItem>? onRemoveContinueWatching = null)
    {
        var dialog = new MediaQuickActionsDialog(media, onMutated, onRemoveContinueWatching);
        await DialogHostHelper.TryShowAsync(xamlRoot, dialog);
        if (dialog._openFolderPickerAfterClose)
            await FolderSelectionDialog.ShowAsync(media, xamlRoot, onMutated);
    }
}
