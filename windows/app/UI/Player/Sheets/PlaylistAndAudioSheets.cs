using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;

namespace StreamHub.Windows.UI.Player.Sheets;

internal static class PlaylistAndAudioSheets
{
    public static void BuildPlaylistView(
        StackPanel host,
        TextBlock titleText,
        TextBlock subtitleText,
        ScrollViewer scroller,
        PlayerSessionController session,
        string filterQuery = "",
        bool reverseSort = false)
    {
        if (session.CurrentItem is null) return;
        var eps = session.NormalizedEpisodes;
        titleText.Text = "Playlist";
        subtitleText.Text = $"Episode {session.CurrentEpisodeIndex + 1} of {eps.Count}";

        FrameworkElement? activeTarget = null;
        var jumpBtn = DrawerUiFactory.MakePillButton($"Current Ep {session.CurrentEpisodeIndex + 1}", false, () =>
        {
            activeTarget?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.25 });
            session.NotifyToast($"Playing EP {session.CurrentEpisodeIndex + 1}");
        });
        jumpBtn.HorizontalAlignment = HorizontalAlignment.Left;
        host.Children.Add(jumpBtn);

        var indexed = eps.Select((ep, idx) => (Ep: ep, Index: idx));
        if (!string.IsNullOrWhiteSpace(filterQuery))
        {
            indexed = indexed.Where(x =>
                (!string.IsNullOrWhiteSpace(x.Ep.Title) && x.Ep.Title.Contains(filterQuery, StringComparison.OrdinalIgnoreCase)) ||
                $"ep {x.Ep.EpisodeNumber}".Contains(filterQuery, StringComparison.OrdinalIgnoreCase) ||
                $"episode {x.Index + 1}".Contains(filterQuery, StringComparison.OrdinalIgnoreCase) ||
                (x.Index + 1).ToString().Contains(filterQuery, StringComparison.OrdinalIgnoreCase));
        }
        var items = reverseSort ? indexed.Reverse().ToList() : indexed.ToList();

        var prog = AppServices.Current.WatchHistory.GetProgress(session.CurrentItem.Id);
        foreach (var item in items)
        {
            bool current = item.Index == session.CurrentEpisodeIndex;
            bool watched = prog?.IsCompleted == true || prog?.CompletedEpisodeIndices.Contains(item.Index) == true;
            var card = MakeEpisodeRowCard(session, item.Ep, item.Index, current, watched);
            if (current) activeTarget = card;
            host.Children.Add(card);
        }

        if (activeTarget is not null)
        {
            scroller.DispatcherQueue.TryEnqueue(() =>
                activeTarget.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.25 }));
        }
    }

    private static Button MakeEpisodeRowCard(PlayerSessionController session, Episode ep, int idx, bool current, bool watched)
    {
        var thumb = !string.IsNullOrWhiteSpace(ep.ThumbnailUrl) ? ep.ThumbnailUrl : session.CurrentItem?.PosterUrl;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var imgBox = new Border { Width = 88, Height = 50, CornerRadius = new CornerRadius(8), Background = DrawerUiFactory.BrushHex("#151722") };
        var rowImg = new Image { Stretch = Stretch.UniformToFill };
        ImageDiskCacheService.BindImage(rowImg, thumb);
        imgBox.Child = rowImg;
        row.Children.Add(imgBox);

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var title = string.IsNullOrWhiteSpace(ep.Title) ? $"Episode {ep.EpisodeNumber}" : ep.Title;
        meta.Children.Add(new TextBlock
        {
            Text = $"EP {ep.EpisodeNumber} · {title}",
            FontSize = 12.5,
            FontWeight = current ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = current ? DrawerUiFactory.BrushHex("#FCA5A5") : new SolidColorBrush(Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var sub = string.Join(" · ", new[] { ep.FileSize, watched ? "✓ Watched" : null, current ? "Playing" : null }.Where(s => !string.IsNullOrWhiteSpace(s)));
        meta.Children.Add(new TextBlock { Text = sub, FontSize = 11, Foreground = DrawerUiFactory.BrushHex("#99FFFFFF") });
        Grid.SetColumn(meta, 1);
        row.Children.Add(meta);

        var btn = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(12),
            Background = DrawerUiFactory.BrushHex(current ? "#33E50914" : "#12FFFFFF"),
            BorderBrush = DrawerUiFactory.BrushHex(current ? "#FFE50914" : "#18FFFFFF"),
            BorderThickness = new Thickness(1)
        };
        btn.Click += (_, _) => session.SwitchEpisode(idx);
        return btn;
    }

    public static void BuildAudioView(
        StackPanel host,
        TextBlock titleText,
        TextBlock subtitleText,
        PlayerSessionController session,
        bool settingsOpen,
        Action<bool> setSettingsOpen,
        Action redraw,
        Action pickExternalAudio)
    {
        var tracks = AppServices.Current.PlayerEngine.GetParsedTracks().Where(t => t.Type == "audio").ToList();
        var prefs = AppServices.Current.StorageAndPrefs;
        var catalogAudio = session.CurrentItem?.MediaInfo.AudioTracks ?? [];

        titleText.Text = settingsOpen ? "Audio Settings" : "Audio";
        subtitleText.Text = settingsOpen ? "Voice enhancement, night mode & delay sync" : $"{tracks.Count} track(s) detected";

        var topActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        topActions.Children.Add(DrawerUiFactory.MakePillButton("＋ External", false, pickExternalAudio));
        topActions.Children.Add(DrawerUiFactory.MakePillButton(settingsOpen ? "← Tracks" : "⚙ Settings", settingsOpen, () =>
        {
            setSettingsOpen(!settingsOpen);
            redraw();
        }));
        host.Children.Add(topActions);

        if (settingsOpen)
        {
            host.Children.Add(DrawerUiFactory.MakeSectionHeader("AUDIO PROFILE (EQ)"));
            var profGrid = new Grid { ColumnSpacing = 6 };
            string[] profiles = ["STANDARD", "CLEAR VOICE", "NIGHT"];
            for (int i = 0; i < profiles.Length; i++)
            {
                profGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var pr = profiles[i];
                bool on = prefs.AudioProfile.Equals(pr, StringComparison.OrdinalIgnoreCase);
                var b = DrawerUiFactory.MakePillButton(pr, on, () =>
                {
                    prefs.SetAudioPlayerPrefs(pr, prefs.AudioDelayMs, prefs.PlayerVolume);
                    AppServices.Current.PlayerEngine.SetAudioProfile(pr, prefs.VolumeNormalizationEnabled);
                    redraw();
                });
                Grid.SetColumn(b, i);
                profGrid.Children.Add(b);
            }
            host.Children.Add(profGrid);

            host.Children.Add(DrawerUiFactory.MakeSliderBlock("Audio Delay Sync", prefs.AudioDelayMs, -5000, 5000, 50, v => $"{(v > 0 ? "+" : "")}{(int)v} ms", v =>
            {
                var ms = (int)v;
                prefs.SetAudioPlayerPrefs(prefs.AudioProfile, ms, prefs.PlayerVolume);
                AppServices.Current.PlayerEngine.SetAudioDelayMs(ms);
            }));

            var steppers = new List<Button>
            {
                DrawerUiFactory.MakePillButton("-100 ms", false, () =>
                {
                    int ms = Math.Clamp(prefs.AudioDelayMs - 100, -5000, 5000);
                    prefs.SetAudioPlayerPrefs(prefs.AudioProfile, ms, prefs.PlayerVolume);
                    AppServices.Current.PlayerEngine.SetAudioDelayMs(ms);
                    redraw();
                }),
                DrawerUiFactory.MakePillButton("Reset 0", prefs.AudioDelayMs == 0, () =>
                {
                    prefs.SetAudioPlayerPrefs(prefs.AudioProfile, 0, prefs.PlayerVolume);
                    AppServices.Current.PlayerEngine.SetAudioDelayMs(0);
                    redraw();
                }),
                DrawerUiFactory.MakePillButton("+100 ms", false, () =>
                {
                    int ms = Math.Clamp(prefs.AudioDelayMs + 100, -5000, 5000);
                    prefs.SetAudioPlayerPrefs(prefs.AudioProfile, ms, prefs.PlayerVolume);
                    AppServices.Current.PlayerEngine.SetAudioDelayMs(ms);
                    redraw();
                })
            };
            host.Children.Add(DrawerUiFactory.MakeChipGrid(steppers, 3));
            return;
        }

        if (tracks.Count == 0)
        {
            host.Children.Add(new TextBlock { Text = "No audio tracks detected yet.", Foreground = DrawerUiFactory.BrushHex("#88FFFFFF"), FontSize = 12 });
            return;
        }

        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            string displayLabel = DrawerUiFactory.EnrichTrackLabel(track, i, catalogAudio, "Audio");
            string radio = track.IsSelected ? "◉" : "○";
            string sub = track.IsExternal ? "External Local Audio" : $"Track {i + 1} · Embedded";
            host.Children.Add(DrawerUiFactory.MakeOptionCard($"{radio}  {displayLabel}", sub, track.IsSelected, () =>
            {
                AppServices.Current.PlayerEngine.SetAudioTrack(track.Id);
                if (!string.IsNullOrWhiteSpace(track.Language))
                    session.SessionAudioLang = track.Language;
                session.NotifyToast($"Audio: {displayLabel}");
                redraw();
            }, suppressDefaultCheck: true));
        }
    }
}
