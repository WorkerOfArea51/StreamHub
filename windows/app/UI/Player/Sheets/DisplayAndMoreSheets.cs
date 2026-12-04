using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StreamHub.Windows.Core;

namespace StreamHub.Windows.UI.Player.Sheets;

internal static class DisplayAndMoreSheets
{
    public static void BuildAspectView(
        StackPanel host,
        TextBlock titleText,
        TextBlock subtitleText,
        PlayerSessionController session,
        ref string customW,
        ref string customH,
        Action<string, string> setCustom,
        Action mutate,
        Action redraw)
    {
        titleText.Text = "Aspect Ratio & Zoom";
        subtitleText.Text = $"Active: {session.AspectPresetId.Replace("_", ":")}";

        (string Id, string Label)[] presets =
        [
            ("DEFAULT", "Default"), ("FIT", "Fit"), ("FILL", "Fill"), ("STRETCH", "Stretch"),
            ("4_3", "4:3"), ("16_9", "16:9"), ("16_10", "16:10"), ("21_9", "21:9"),
            ("32_9", "32:9"), ("1_1", "1:1"), ("2.35_1", "2.35:1"), ("2.39_1", "2.39:1")
        ];

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < (presets.Length + 1) / 2; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < presets.Length; i++)
        {
            var (id, lbl) = presets[i];
            bool active = session.AspectPresetId.Equals(id, StringComparison.OrdinalIgnoreCase);
            var btn = DrawerUiFactory.MakePillButton(active ? $"✓ {lbl}" : lbl, active, () =>
            {
                session.AspectPresetId = id;
                AppServices.Current.PlayerEngine.SetAspectRatio(id);
                session.NotifyToast($"Aspect Ratio: {lbl}");
                mutate();
                redraw();
            });
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetRow(btn, i / 2);
            Grid.SetColumn(btn, i % 2);
            grid.Children.Add(btn);
        }
        host.Children.Add(grid);

        host.Children.Add(DrawerUiFactory.MakeSectionHeader("CUSTOM RATIO (W : H)"));
        var errText = new TextBlock { FontSize = 11, Foreground = DrawerUiFactory.BrushHex("#F87171"), Visibility = Visibility.Collapsed };
        var cRow = new Grid { ColumnSpacing = 6 };
        cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var wBox = new TextBox { PlaceholderText = "21", Text = customW };
        var hBox = new TextBox { PlaceholderText = "9", Text = customH };
        void UpdateInputs() => setCustom(wBox.Text, hBox.Text);
        wBox.TextChanged += (_, _) => UpdateInputs();
        hBox.TextChanged += (_, _) => UpdateInputs();
        var colon = new TextBlock { Text = ":", VerticalAlignment = VerticalAlignment.Center, Foreground = DrawerUiFactory.BrushHex("#CCFFFFFF"), FontWeight = FontWeights.Bold };
        var applyBtn = DrawerUiFactory.MakePillButton("Apply", false, () =>
        {
            var ws = wBox.Text.Trim().Replace(',', '.');
            var hs = hBox.Text.Trim().Replace(',', '.');
            if (double.TryParse(ws, NumberStyles.Float, CultureInfo.InvariantCulture, out var wv) &&
                double.TryParse(hs, NumberStyles.Float, CultureInfo.InvariantCulture, out var hv) &&
                wv > 0 && hv > 0 && (wv / hv) >= 0.25 && (wv / hv) <= 5.0)
            {
                errText.Visibility = Visibility.Collapsed;
                var rStr = $"{ws}:{hs}";
                session.AspectPresetId = "CUSTOM";
                session.CustomAspectRatio = rStr;
                AppServices.Current.PlayerEngine.SetAspectRatio("CUSTOM", rStr);
                session.NotifyToast($"Aspect Ratio: {rStr}");
                mutate();
                redraw();
            }
            else
            {
                errText.Text = "Enter valid positive numbers between 0.25:1 and 5:1.";
                errText.Visibility = Visibility.Visible;
            }
        });
        cRow.Children.Add(wBox);
        Grid.SetColumn(colon, 1); cRow.Children.Add(colon);
        Grid.SetColumn(hBox, 2); cRow.Children.Add(hBox);
        Grid.SetColumn(applyBtn, 3); cRow.Children.Add(applyBtn);
        host.Children.Add(cRow);
        host.Children.Add(errText);

        host.Children.Add(DrawerUiFactory.MakeSectionHeader("DESKTOP ZOOM (Ctrl + Wheel)"));
        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Video Zoom", Math.Round(session.ZoomScale * 100), 100, 300, 5, v => $"{(int)v}%", v =>
        {
            session.ZoomScale = Math.Round(v / 100.0, 2);
            AppServices.Current.PlayerEngine.SetVideoZoom(session.ZoomScale);
            if (session.ZoomScale <= 1.01)
            {
                session.ZoomPanX = 0;
                session.ZoomPanY = 0;
                AppServices.Current.PlayerEngine.SetVideoPan(0, 0);
            }
            mutate();
        }));
        host.Children.Add(DrawerUiFactory.MakePillButton("Reset Zoom to 100%", false, () =>
        {
            session.ZoomScale = 1.0;
            session.ZoomPanX = 0;
            session.ZoomPanY = 0;
            AppServices.Current.PlayerEngine.SetVideoZoom(1.0);
            AppServices.Current.PlayerEngine.SetVideoPan(0, 0);
            mutate();
            redraw();
        }));
    }

    public static void BuildSpeedView(StackPanel host, TextBlock titleText, TextBlock subtitleText, PlayerSessionController session, Action mutate, Action redraw)
    {
        var eng = AppServices.Current.PlayerEngine;
        var prefs = AppServices.Current.StorageAndPrefs;
        titleText.Text = "Playback Speed";
        subtitleText.Text = $"{eng.CurrentSpeed:0.##}x";

        host.Children.Add(DrawerUiFactory.MakeSectionHeader("PRESETS"));
        var speedButtons = new List<Button>();
        foreach (var s in new[] { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 3.0 })
        {
            var spd = s;
            bool active = Math.Abs(eng.CurrentSpeed - spd) < 0.02;
            speedButtons.Add(DrawerUiFactory.MakePillButton($"{spd:0.##}x", active, () =>
            {
                eng.SetSpeed(spd);
                session.NotifyToast($"Speed: {spd:0.##}x");
                mutate();
                redraw();
            }));
        }
        host.Children.Add(DrawerUiFactory.MakeChipGrid(speedButtons, 4));

        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Fine Speed Tuning", eng.CurrentSpeed, 0.25, 4.0, 0.05, v => $"{v:0.00}x", v =>
        {
            eng.SetSpeed(Math.Round(v, 2));
            mutate();
        }));

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Hold Space / K Speed Boost", "Temporarily boost speed while holding Space or K", prefs.HoldTo2xEnabled, () =>
        {
            prefs.SetHoldTo2xEnabled(!prefs.HoldTo2xEnabled);
            redraw();
        }));

        var holdRow = new List<Button>();
        foreach (var h in new[] { 1.5, 2.0, 2.5, 3.0 })
        {
            var hs = h;
            bool on = Math.Abs(prefs.HoldTo2xSpeed - hs) < 0.05;
            holdRow.Add(DrawerUiFactory.MakePillButton($"{hs:0.#}x", on, () =>
            {
                prefs.SetHoldTo2xSpeed(hs);
                session.NotifyToast($"Hold Space/K → {hs:0.#}x");
                redraw();
            }));
        }
        host.Children.Add(DrawerUiFactory.MakeChipGrid(holdRow, 4));
    }

    public static void BuildAmbientView(StackPanel host, TextBlock titleText, TextBlock subtitleText, PlayerSessionController session, Action mutate, Action redraw)
    {
        var p = AppServices.Current.StorageAndPrefs;
        titleText.Text = "Ambient Mode";
        subtitleText.Text = p.AmbientLightingEnabled ? "Cinema halo active" : "Off";

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Enable Ambient Backlight", "Soft diffused cinema glow around video", p.AmbientLightingEnabled, () =>
        {
            p.SetAmbientPrefs(!p.AmbientLightingEnabled, p.AmbientIntensity, p.AmbientMoodId);
            AppServices.Current.PlayerEngine.SetAmbientBackgroundColor(session.GetAmbientBgHex());
            mutate();
            redraw();
        }));

        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Ambient Glow Intensity", p.AmbientIntensity * 100.0, 5, 50, 1, v => $"{(int)v}%", v =>
        {
            p.SetAmbientPrefs(true, v / 100.0, p.AmbientMoodId);
            mutate();
        }));

        foreach (var m in PlayerSessionController.AmbientPresets)
        {
            var preset = m;
            bool selected = p.AmbientMoodId.Equals(preset.Id, StringComparison.OrdinalIgnoreCase);
            var swatchHex = preset.Id switch
            {
                "WARM_AMBER" => "#FFB74D",
                "OLED_SPACE" => "#3F51B5",
                "VIBRANT" => "#00E676",
                _ => "#7C4DFF"
            };
            host.Children.Add(DrawerUiFactory.MakeOptionCard(preset.Title, preset.Subtitle, selected, () =>
            {
                p.SetAmbientPrefs(true, p.AmbientIntensity, preset.Id);
                AppServices.Current.PlayerEngine.SetAmbientBackgroundColor(preset.HexBg);
                mutate();
                redraw();
            }, swatchHex: swatchHex));
        }
    }

    public static void BuildMoreView(StackPanel host, TextBlock titleText, TextBlock subtitleText, PlayerSessionController session, Action mutate, Action redraw)
    {
        var p = AppServices.Current.StorageAndPrefs;
        titleText.Text = "More Options";
        subtitleText.Text = "libmpv Direct3D11 & HUD";

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Stats for Nerds", "Draggable D3D11 decoder, FPS & throughput HUD", session.StatsForNerdsEnabled, () =>
        {
            session.StatsForNerdsEnabled = !session.StatsForNerdsEnabled;
            mutate();
            redraw();
        }));

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Player Status (HUD)", "Live network & clock (+ Battery on laptops)", p.PlayerHudOverlayEnabled, () =>
        {
            p.SetPlayerHudOverlayEnabled(!p.PlayerHudOverlayEnabled);
            mutate();
            redraw();
        }));

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Night Shield (Eye Comfort)", "Warm amber low-blue-light filter over video", p.NightShieldEnabled, () =>
        {
            p.SetNightShieldEnabled(!p.NightShieldEnabled);
            mutate();
            redraw();
        }));

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Content Advisory", "Show parental guidance rating & mature descriptors on start", p.ContentWarningsEnabled, () =>
        {
            p.SetPlaybackEnginePrefs(p.HardwareDecodeEnabled, p.AutoPipEnabled, p.KeepAwakeWhenPaused, p.AutoPlayNextEpisode, !p.ContentWarningsEnabled, p.SkipIntroSeconds, p.SmartPrewarmEnabled, p.BingePrecacheEnabled);
            mutate();
            redraw();
        }));

        host.Children.Add(DrawerUiFactory.MakeOptionCard("Hardware Decoding (D3D11VA)", "Use native GPU decode pipeline", p.HardwareDecodeEnabled, () =>
        {
            bool next = !p.HardwareDecodeEnabled;
            p.SetPlaybackEnginePrefs(next, p.AutoPipEnabled, p.KeepAwakeWhenPaused, p.AutoPlayNextEpisode, p.ContentWarningsEnabled, p.SkipIntroSeconds, p.SmartPrewarmEnabled, p.BingePrecacheEnabled);
            AppServices.Current.PlayerEngine.SetHardwareDecode(next);
            redraw();
        }));

        host.Children.Add(DrawerUiFactory.MakeSectionHeader("SEEKBAR STYLE"));
        var seekBtns = new List<Button>();
        foreach (var style in new[] { "Thick", "Standard", "Wavy" })
        {
            var st = style;
            seekBtns.Add(DrawerUiFactory.MakePillButton(st, p.SeekbarStyle.Equals(st, StringComparison.OrdinalIgnoreCase), () =>
            {
                p.SetSeekbarStyle(st);
                mutate();
                redraw();
            }));
        }
        host.Children.Add(DrawerUiFactory.MakeChipGrid(seekBtns, 3));

        var remaining = session.SleepEndsAtUtc is { } end && end > DateTimeOffset.UtcNow
            ? $" · {(int)Math.Ceiling((end - DateTimeOffset.UtcNow).TotalMinutes)}m left"
            : string.Empty;
        host.Children.Add(DrawerUiFactory.MakeSectionHeader($"SLEEP TIMER{remaining}"));
        var sleepBtns = new List<Button>();
        foreach (var mins in new[] { 0, 15, 30, 45, 60, 90 })
        {
            var m = mins;
            sleepBtns.Add(DrawerUiFactory.MakePillButton(m == 0 ? "Off" : $"{m}m", session.SleepTimerMinutes == m, () =>
            {
                session.SetSleepTimer(m);
                redraw();
            }));
        }
        host.Children.Add(DrawerUiFactory.MakeChipGrid(sleepBtns, 3));
    }
}
