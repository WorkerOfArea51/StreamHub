using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StreamHub.Windows.Core;
using StreamHub.Windows.Data.Api;

namespace StreamHub.Windows.UI.Player.Sheets;

internal sealed class SubtitleSearchState
{
    public int TabIndex { get; set; } // 0 = Tracks, 1 = Customize, 2 = Online
    public string LangFilter { get; set; } = "all";
    public string Query { get; set; } = string.Empty;
    public int Season { get; set; } = 1;
    public int Episode { get; set; } = 1;
    public string? BoundEpisodeKey { get; set; }
    public bool IsSearching { get; set; }
    public bool IsDownloading { get; set; }
    public string? StatusMessage { get; set; }
    public IReadOnlyList<OnlineSubtitleResult> Results { get; set; } = Array.Empty<OnlineSubtitleResult>();
}

internal static class SubtitlesSheetBuilder
{
    public static void BuildSubtitlesView(
        StackPanel host,
        TextBlock titleText,
        TextBlock subtitleText,
        PlayerSessionController session,
        SubtitleSearchState state,
        Action pickExternalSubtitle,
        Func<System.Threading.Tasks.Task> runOnlineSearch,
        Action redraw)
    {
        var tracks = AppServices.Current.PlayerEngine.GetParsedTracks().Where(t => t.Type == "sub").ToList();
        bool anySelected = tracks.Any(t => t.IsSelected);
        titleText.Text = "Subtitles & Styling";
        subtitleText.Text = anySelected ? "Active" : "Off";

        var tabGrid = new Grid { ColumnSpacing = 6 };
        string[] tabs = ["Tracks", "Customize", "Online"];
        for (int i = 0; i < tabs.Length; i++)
        {
            tabGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int idx = i;
            var b = DrawerUiFactory.MakePillButton(tabs[i], state.TabIndex == idx, () => { state.TabIndex = idx; redraw(); });
            Grid.SetColumn(b, i);
            tabGrid.Children.Add(b);
        }
        host.Children.Add(tabGrid);

        if (state.TabIndex == 0)
        {
            host.Children.Add(DrawerUiFactory.MakeOptionCard(!anySelected ? "◉  Off" : "○  Off", "Disable subtitles", !anySelected, () =>
            {
                AppServices.Current.PlayerEngine.SetSubtitleTrack("no");
                session.SessionSubMode = "no";
                session.NotifyToast("Subtitles: Off");
                redraw();
            }, suppressDefaultCheck: true));

            var extBtn = DrawerUiFactory.MakePillButton("＋ Load External Subtitle (.srt, .ass, .vtt)", false, pickExternalSubtitle);
            extBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            host.Children.Add(extBtn);

            var subHints = session.CurrentItem?.MediaInfo.SubtitleTracks ?? [];
            for (int i = 0; i < tracks.Count; i++)
            {
                var track = tracks[i];
                var subLabel = DrawerUiFactory.EnrichTrackLabel(track, i, subHints, "Subtitle");
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var card = DrawerUiFactory.MakeOptionCard($"{(track.IsSelected ? "◉" : "○")}  {subLabel}", track.IsExternal ? "External Subtitle" : $"Track {i + 1} · Embedded", track.IsSelected, () =>
                {
                    AppServices.Current.PlayerEngine.SetSubtitleTrack(track.Id);
                    session.SessionSubMode = !string.IsNullOrWhiteSpace(track.Language) ? track.Language : "auto";
                    session.NotifyToast($"Subtitles: {subLabel}");
                    redraw();
                }, suppressDefaultCheck: true);
                row.Children.Add(card);
                if (track.IsExternal)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var del = DrawerUiFactory.MakePillButton("🗑", false, () =>
                    {
                        AppServices.Current.PlayerEngine.RemoveTrack(track.Id);
                        redraw();
                    });
                    Grid.SetColumn(del, 1);
                    row.Children.Add(del);
                }
                host.Children.Add(row);
            }
        }
        else if (state.TabIndex == 1)
        {
            BuildSubtitleCustomizer(host, redraw);
        }
        else
        {
            BuildOnlineSubSearch(host, session, state, runOnlineSearch, redraw);
        }
    }

    private static void BuildSubtitleCustomizer(StackPanel host, Action redraw)
    {
        var p = AppServices.Current.StorageAndPrefs;
        void ApplyAll()
        {
            AppServices.Current.PlayerEngine.ApplySubtitleStyle(
                p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic,
                p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleForceCleanStyle);
            AppServices.Current.PlayerEngine.SetSubtitleDelayMs(p.SubtitleDelayMs);
        }

        // Live Styled Subtitle Preview Box (Android parity)
        byte bgA = (byte)Math.Clamp((int)Math.Round((p.SubtitleBgOpacity / 100.0) * 255), 0, 230);
        var bgColorHex = $"#{bgA:X2}08090F";
        var previewBox = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 10, 12, 10),
            Background = DrawerUiFactory.BrushHex("#161822"),
            BorderBrush = DrawerUiFactory.BrushHex("#28FFFFFF"),
            BorderThickness = new Thickness(1)
        };
        var previewChip = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4, 10, 4),
            HorizontalAlignment = p.SubtitleAlign.Equals("left", StringComparison.OrdinalIgnoreCase)
                ? HorizontalAlignment.Left
                : (p.SubtitleAlign.Equals("right", StringComparison.OrdinalIgnoreCase) ? HorizontalAlignment.Right : HorizontalAlignment.Center),
            Background = DrawerUiFactory.BrushHex(bgColorHex),
            Child = new TextBlock
            {
                Text = "Live Subtitle Sample · StreamHub",
                FontSize = Math.Clamp(p.SubtitleFontSize * 0.34, 11, 22),
                FontWeight = p.SubtitleBold ? FontWeights.Bold : FontWeights.Normal,
                FontStyle = p.SubtitleItalic ? global::Windows.UI.Text.FontStyle.Italic : global::Windows.UI.Text.FontStyle.Normal,
                Foreground = DrawerUiFactory.BrushHex(p.SubtitleColor)
            }
        };
        previewBox.Child = previewChip;
        host.Children.Add(previewBox);

        host.Children.Add(DrawerUiFactory.MakeSectionHeader("STYLE PRESETS"));
        var presetButtons = new List<Button>
        {
            DrawerUiFactory.MakePillButton("Default", p.SubtitleColor == "#FFFFFF" && p.SubtitleBgOpacity == 35, () =>
            {
                p.SetSubtitleStylePrefs(46, true, false, "center", "#FFFFFF", 35, 92, p.SubtitleDelayMs);
                ApplyAll(); redraw();
            }),
            DrawerUiFactory.MakePillButton("Anime Crisp", p.SubtitleColor == "#FFFFFF" && p.SubtitleBgOpacity == 0 && p.SubtitleFontSize == 52, () =>
            {
                p.SetSubtitleStylePrefs(52, true, false, "center", "#FFFFFF", 0, 94, p.SubtitleDelayMs);
                ApplyAll(); redraw();
            }),
            DrawerUiFactory.MakePillButton("Classic Gold", p.SubtitleColor == "#FDE047", () =>
            {
                p.SetSubtitleStylePrefs(48, true, false, "center", "#FDE047", 45, 92, p.SubtitleDelayMs);
                ApplyAll(); redraw();
            }),
            DrawerUiFactory.MakePillButton("High Contrast", p.SubtitleBgOpacity >= 75, () =>
            {
                p.SetSubtitleStylePrefs(50, true, false, "center", "#FFFFFF", 80, 90, p.SubtitleDelayMs);
                ApplyAll(); redraw();
            })
        };
        host.Children.Add(DrawerUiFactory.MakeChipGrid(presetButtons, 2));

        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Subtitle Delay Sync", p.SubtitleDelayMs, -5000, 5000, 50, v => $"{(v > 0 ? "+" : "")}{(int)v} ms", v =>
        {
            p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, (int)v);
            ApplyAll();
        }));
        var delaySteps = new List<Button>
        {
            DrawerUiFactory.MakePillButton("-100 ms", false, () =>
            {
                p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, Math.Clamp(p.SubtitleDelayMs - 100, -5000, 5000));
                ApplyAll(); redraw();
            }),
            DrawerUiFactory.MakePillButton("Reset 0", p.SubtitleDelayMs == 0, () =>
            {
                p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, 0);
                ApplyAll(); redraw();
            }),
            DrawerUiFactory.MakePillButton("+100 ms", false, () =>
            {
                p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, Math.Clamp(p.SubtitleDelayMs + 100, -5000, 5000));
                ApplyAll(); redraw();
            })
        };
        host.Children.Add(DrawerUiFactory.MakeChipGrid(delaySteps, 3));

        var typo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        typo.Children.Add(DrawerUiFactory.MakePillButton("B", p.SubtitleBold, () =>
        {
            p.SetSubtitleStylePrefs(p.SubtitleFontSize, !p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleDelayMs);
            ApplyAll(); redraw();
        }));
        typo.Children.Add(DrawerUiFactory.MakePillButton("I", p.SubtitleItalic, () =>
        {
            p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, !p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleDelayMs);
            ApplyAll(); redraw();
        }));
        foreach (var al in new[] { "left", "center", "right" })
        {
            var alignVal = al;
            typo.Children.Add(DrawerUiFactory.MakePillButton(al[..1].ToUpperInvariant(), p.SubtitleAlign.Equals(alignVal, StringComparison.OrdinalIgnoreCase), () =>
            {
                p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, alignVal, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleDelayMs);
                ApplyAll(); redraw();
            }));
        }
        host.Children.Add(typo);

        host.Children.Add(DrawerUiFactory.MakePillButton(
            p.SubtitleForceCleanStyle ? "Override Styled Subs (ASS): ON" : "Override Styled Subs (ASS): OFF",
            p.SubtitleForceCleanStyle,
            () =>
            {
                p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleDelayMs, !p.SubtitleForceCleanStyle);
                ApplyAll(); redraw();
            }));

        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Font Size (libass)", p.SubtitleFontSize, 22, 84, 2, v => $"{(int)v}px", v =>
        {
            p.SetSubtitleStylePrefs((int)v, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleDelayMs);
            ApplyAll();
        }));
        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Vertical Position", p.SubtitleBottomPos, 50, 100, 2, v => $"{(int)v}%", v =>
        {
            p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, p.SubtitleBgOpacity, (int)v, p.SubtitleDelayMs);
            ApplyAll();
        }));
        host.Children.Add(DrawerUiFactory.MakeSliderBlock("Background Box Opacity", p.SubtitleBgOpacity, 0, 85, 5, v => $"{(int)v}%", v =>
        {
            p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, p.SubtitleColor, (int)v, p.SubtitleBottomPos, p.SubtitleDelayMs);
            ApplyAll();
        }));

        host.Children.Add(DrawerUiFactory.MakeSectionHeader("TEXT COLOR"));
        var colorsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var hex in new[] { "#FFFFFF", "#FDE047", "#67E8F9", "#86EFAC", "#FCA5A5", "#D0BCFF" })
        {
            var h = hex;
            bool selected = p.SubtitleColor.Equals(h, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = DrawerUiFactory.BrushHex(h),
                BorderBrush = DrawerUiFactory.BrushHex(selected ? "#FFD0BCFF" : "#55FFFFFF"),
                BorderThickness = new Thickness(selected ? 2.5 : 1)
            };
            btn.Click += (_, _) =>
            {
                p.SetSubtitleStylePrefs(p.SubtitleFontSize, p.SubtitleBold, p.SubtitleItalic, p.SubtitleAlign, h, p.SubtitleBgOpacity, p.SubtitleBottomPos, p.SubtitleDelayMs);
                ApplyAll(); redraw();
            };
            colorsRow.Children.Add(btn);
        }
        host.Children.Add(colorsRow);

        host.Children.Add(DrawerUiFactory.MakePillButton("↺ Reset Defaults", false, () =>
        {
            p.SetSubtitleStylePrefs(46, true, false, "center", "#FFFFFF", 35, 92, 0, false);
            ApplyAll(); redraw();
        }));
    }

    private static void BuildOnlineSubSearch(
        StackPanel host,
        PlayerSessionController session,
        SubtitleSearchState state,
        Func<System.Threading.Tasks.Task> runOnlineSearch,
        Action redraw)
    {
        var ep = session.CurrentEpisode;
        var epKey = $"{session.CurrentItem?.Id}:{session.CurrentEpisodeIndex}";
        if (state.BoundEpisodeKey != epKey)
        {
            state.BoundEpisodeKey = epKey;
            state.Results = Array.Empty<OnlineSubtitleResult>();
            state.Query = session.CurrentItem is not null ? OnlineSubtitleService.SanitizeTitle(session.CurrentItem.Title) : string.Empty;
            state.Season = ep?.SeasonNumber > 0 ? ep.SeasonNumber : (session.CurrentItem?.SeasonNumber > 0 ? session.CurrentItem.SeasonNumber : 1);
            state.Episode = ep?.EpisodeNumber > 0 ? ep.EpisodeNumber : 1;
            state.StatusMessage = null;
        }

        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tb = new TextBox { Text = state.Query, PlaceholderText = "Title or IMDb ID (tt...)..." };
        tb.TextChanged += (_, _) => state.Query = tb.Text;
        tb.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                _ = runOnlineSearch();
            }
        };
        var goBtn = DrawerUiFactory.MakePillButton(state.IsSearching ? "..." : "Search", true, () => _ = runOnlineSearch());
        row.Children.Add(tb);
        Grid.SetColumn(goBtn, 1);
        row.Children.Add(goBtn);
        host.Children.Add(row);

        if (!session.IsMovie)
        {
            var seRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            seRow.Children.Add(DrawerUiFactory.MakePillButton($"S{state.Season} -", false, () => { state.Season = Math.Max(1, state.Season - 1); redraw(); }));
            seRow.Children.Add(DrawerUiFactory.MakePillButton($"S{state.Season} +", false, () => { state.Season++; redraw(); }));
            seRow.Children.Add(DrawerUiFactory.MakePillButton($"E{state.Episode} -", false, () => { state.Episode = Math.Max(1, state.Episode - 1); redraw(); }));
            seRow.Children.Add(DrawerUiFactory.MakePillButton($"E{state.Episode} +", false, () => { state.Episode++; redraw(); }));
            host.Children.Add(seRow);
        }

        var langs = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled };
        var langPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Padding = new Thickness(0, 0, 0, 4) };
        foreach (var (code, label) in OnlineSubtitleService.SupportedLanguages)
        {
            var c = code;
            langPanel.Children.Add(DrawerUiFactory.MakePillButton(label, state.LangFilter == c, () => { state.LangFilter = c; redraw(); }));
        }
        langs.Content = langPanel;
        host.Children.Add(langs);

        var targetLangName = OnlineSubtitleService.GetLanguageDisplayName(state.LangFilter);
        var filtered = state.LangFilter == "all"
            ? state.Results
            : state.Results.Where(r =>
                r.LanguageCode.Equals(state.LangFilter, StringComparison.OrdinalIgnoreCase) ||
                OnlineSubtitleService.GetLanguageDisplayName(r.LanguageCode).Equals(targetLangName, StringComparison.OrdinalIgnoreCase) ||
                r.LanguageName.Equals(targetLangName, StringComparison.OrdinalIgnoreCase)).ToList();

        if (state.IsSearching)
        {
            host.Children.Add(new TextBlock { Text = "Searching OpenSubtitles v3...", Foreground = DrawerUiFactory.BrushHex("#A78BFA"), FontSize = 12 });
            return;
        }
        if (!string.IsNullOrWhiteSpace(state.StatusMessage))
        {
            host.Children.Add(new TextBlock { Text = state.StatusMessage, Foreground = DrawerUiFactory.BrushHex("#FBBF24"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        }
        if (filtered.Count == 0)
        {
            host.Children.Add(new TextBlock
            {
                Text = state.Results.Count == 0
                    ? "Enter a title or tt-ID and click Search."
                    : $"No subtitles matching {targetLangName} (tap All Languages).",
                Foreground = DrawerUiFactory.BrushHex("#88FFFFFF"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var sub in filtered.Take(24))
        {
            var s = sub;
            host.Children.Add(DrawerUiFactory.MakeOptionCard(s.Title, $"{s.LanguageName} · {s.Format.ToUpperInvariant()} · {s.Provider}", false, async () =>
            {
                if (state.IsDownloading) return;
                state.IsDownloading = true;
                session.NotifyToast("Downloading subtitle...");
                try
                {
                    var path = await AppServices.Current.OnlineSubtitles.DownloadSubtitleAsync(s);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        AppServices.Current.PlayerEngine.AddExternalSubtitle(path);
                        session.SessionSubMode = !string.IsNullOrWhiteSpace(s.LanguageCode) ? s.LanguageCode : "auto";
                        session.NotifyToast($"Applied: {s.LanguageName}");
                        state.TabIndex = 0;
                        redraw();
                    }
                    else
                    {
                        session.NotifyToast("Subtitle download failed.");
                    }
                }
                catch
                {
                    session.NotifyToast("Subtitle download failed.");
                }
                finally
                {
                    state.IsDownloading = false;
                }
            }));
        }
    }
}
