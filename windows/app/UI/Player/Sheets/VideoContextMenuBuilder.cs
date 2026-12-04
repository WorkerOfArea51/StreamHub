using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;

namespace StreamHub.Windows.UI.Player.Sheets;

internal static class VideoContextMenuBuilder
{
    private static Style BuildDarkMenuStyle()
    {
        var style = new Style(typeof(MenuFlyoutPresenter));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(global::Windows.UI.Color.FromArgb(245, 16, 18, 28))));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(global::Windows.UI.Color.FromArgb(46, 255, 255, 255))));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        return style;
    }

    public static MenuFlyout Build(
        PlayerSessionController session,
        bool isPaused,
        bool isPlaylistOpen,
        bool isPinnedOnTop,
        Action<PlayerBarAction> triggerAction,
        Action<double> setSpeed,
        Action<string> setAspect,
        Action resetZoom,
        Action togglePinOnTop,
        Action takeScreenshot,
        Action toggleStats)
    {
        var darkStyle = BuildDarkMenuStyle();
        var menu = new MenuFlyout
        {
            ShouldConstrainToRootBounds = false,
            MenuFlyoutPresenterStyle = darkStyle
        };

        var playItem = new MenuFlyoutItem { Text = isPaused ? "Play (Space)" : "Pause (Space)" };
        playItem.Click += (_, _) => triggerAction(PlayerBarAction.PlayPause);
        menu.Items.Add(playItem);

        var skipItem = new MenuFlyoutItem { Text = $"Skip Intro (+{AppServices.Current.StorageAndPrefs.SkipIntroSeconds}s)" };
        skipItem.Click += (_, _) => triggerAction(PlayerBarAction.SkipIntro);
        menu.Items.Add(skipItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var speedSub = new MenuFlyoutSubItem { Text = "Playback Speed" };
        foreach (var sp in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 })
        {
            var val = sp;
            var it = new MenuFlyoutItem { Text = Math.Abs(val - 1.0) < 0.01 ? "1.0x (Reset · Z)" : $"{val:0.##}x" };
            it.Click += (_, _) => setSpeed(val);
            speedSub.Items.Add(it);
        }
        menu.Items.Add(speedSub);

        var aspectSub = new MenuFlyoutSubItem { Text = "Aspect Ratio & Zoom" };
        foreach (var (id, lbl) in new[]
        {
            ("FIT", "Keep Aspect Ratio (FIT)"),
            ("FILL", "Fill & Crop (FILL)"),
            ("STRETCH", "Stretch to Window"),
            ("4_3", "4:3"),
            ("16_9", "16:9"),
            ("16_10", "16:10"),
            ("21_9", "21:9 Ultrawide"),
            ("2.35_1", "2.35:1 Cinema")
        })
        {
            var pId = id;
            var it = new MenuFlyoutItem { Text = lbl };
            it.Click += (_, _) => setAspect(pId);
            aspectSub.Items.Add(it);
        }
        aspectSub.Items.Add(new MenuFlyoutSeparator());
        var resetZ = new MenuFlyoutItem { Text = "Reset Zoom (100%)" };
        resetZ.Click += (_, _) => resetZoom();
        aspectSub.Items.Add(resetZ);
        menu.Items.Add(aspectSub);

        var nextAud = new MenuFlyoutItem { Text = "Next Audio Track" };
        nextAud.Click += (_, _) => triggerAction(PlayerBarAction.CycleAudio);
        menu.Items.Add(nextAud);

        var subToggle = new MenuFlyoutItem { Text = "Toggle Subtitles (C)" };
        subToggle.Click += (_, _) => triggerAction(PlayerBarAction.ToggleSubtitles);
        menu.Items.Add(subToggle);

        var ambToggle = new MenuFlyoutItem { Text = "Toggle Ambient Aura" };
        ambToggle.Click += (_, _) => triggerAction(PlayerBarAction.ToggleAmbient);
        menu.Items.Add(ambToggle);

        menu.Items.Add(new MenuFlyoutSeparator());

        var plItem = new MenuFlyoutItem { Text = isPlaylistOpen ? "Hide Playlist Panel (F6)" : "Playlist Panel (F6)" };
        plItem.Click += (_, _) => triggerAction(PlayerBarAction.TogglePlaylist);
        menu.Items.Add(plItem);

        var pinItem = new MenuFlyoutItem { Text = isPinnedOnTop ? "Unpin Always on Top" : "Pin Always on Top" };
        pinItem.Click += (_, _) => togglePinOnTop();
        menu.Items.Add(pinItem);

        var snapItem = new MenuFlyoutItem { Text = "Take Screenshot (Ctrl+E)" };
        snapItem.Click += (_, _) => takeScreenshot();
        menu.Items.Add(snapItem);

        var statsItem = new MenuFlyoutItem { Text = session.StatsForNerdsEnabled ? "Hide Stats for Nerds" : "Stats for Nerds" };
        statsItem.Click += (_, _) => toggleStats();
        menu.Items.Add(statsItem);

        var miniItem = new MenuFlyoutItem { Text = "Mini Player (I)" };
        miniItem.Click += (_, _) => triggerAction(PlayerBarAction.MiniPlayer);
        menu.Items.Add(miniItem);

        return menu;
    }
}
