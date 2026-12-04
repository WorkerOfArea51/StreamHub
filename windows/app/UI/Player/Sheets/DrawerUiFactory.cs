using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Player.Engine;

namespace StreamHub.Windows.UI.Player.Sheets;

internal static class DrawerUiFactory
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public static TextBlock MakeSectionHeader(string text) => new()
    {
        Text = text,
        FontSize = 10.5,
        FontWeight = FontWeights.Bold,
        CharacterSpacing = 90,
        Foreground = BrushHex("#FFD0BCFF"),
        Margin = new Thickness(0, 6, 0, 2)
    };

    public static Button MakePillButton(string label, bool selected, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            Padding = new Thickness(12, 6, 12, 6),
            CornerRadius = new CornerRadius(10),
            FontSize = 12,
            FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold,
            Background = BrushHex(selected ? "#FFE50914" : "#18FFFFFF"),
            Foreground = new SolidColorBrush(Colors.White),
            BorderBrush = BrushHex(selected ? "#FFFF5C66" : "#22FFFFFF"),
            BorderThickness = new Thickness(1)
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    public static Button MakeOptionCard(string title, string subtitle, bool selected, Action onClick, bool suppressDefaultCheck = false, string? swatchHex = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrWhiteSpace(swatchHex))
        {
            row.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = BrushHex(swatchHex),
                BorderBrush = BrushHex("#66FFFFFF"),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        var stack = new StackPanel { Spacing = 2 };
        var prefix = (!suppressDefaultCheck && selected) ? "✓ " : "";
        stack.Children.Add(new TextBlock
        {
            Text = prefix + title,
            FontSize = 12.5,
            FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = BrushHex(selected ? "#FFD0BCFF" : "#FFFFFFFF"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11,
                Foreground = BrushHex("#88FFFFFF"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        row.Children.Add(stack);

        var b = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 9, 12, 9),
            CornerRadius = new CornerRadius(12),
            Background = BrushHex(selected ? "#336750A4" : "#12FFFFFF"),
            BorderBrush = BrushHex(selected ? "#FFD0BCFF" : "#1CFFFFFF"),
            BorderThickness = new Thickness(1)
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    public static StackPanel MakeSliderBlock(string label, double initial, double min, double max, double step, Func<double, string> format, Action<double> onChanged)
    {
        var wrap = new StackPanel { Spacing = 4 };
        var top = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            }
        };
        var clamped = Math.Clamp(initial, min, max);
        var valText = new TextBlock { Text = format(clamped), FontSize = 12, FontFamily = new FontFamily("Consolas"), Foreground = BrushHex("#FFD0BCFF") };
        top.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = BrushHex("#CCFFFFFF") });
        Grid.SetColumn(valText, 1);
        top.Children.Add(valText);
        wrap.Children.Add(top);

        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, Value = clamped };
        slider.ValueChanged += (_, e) => { valText.Text = format(e.NewValue); onChanged(e.NewValue); };
        wrap.Children.Add(slider);
        return wrap;
    }

    public static Grid MakeChipGrid(IReadOnlyList<Button> buttons, int columns)
    {
        var g = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < columns; c++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (buttons.Count + columns - 1) / columns;
        for (int r = 0; r < rows; r++)
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < buttons.Count; i++)
        {
            var btn = buttons[i];
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetRow(btn, i / columns);
            Grid.SetColumn(btn, i % columns);
            g.Children.Add(btn);
        }
        return g;
    }

    public static string EnrichTrackLabel(MpvTrackItem track, int index, IReadOnlyList<string> catalogHints, string kind)
    {
        var lbl = track.Label;
        if (string.IsNullOrWhiteSpace(track.Language) && index < catalogHints.Count && !string.IsNullOrWhiteSpace(catalogHints[index]))
        {
            var hint = catalogHints[index].Trim();
            if (!lbl.Contains(hint, StringComparison.OrdinalIgnoreCase))
                lbl = $"{hint} · {lbl}";
        }
        return string.IsNullOrWhiteSpace(lbl) ? $"{kind} {index + 1}" : lbl;
    }

    public static SolidColorBrush BrushHex(string hex)
    {
        if (BrushCache.TryGetValue(hex, out var cached)) return cached;
        var raw = hex.TrimStart('#');
        byte a = 255, r = 20, g = 20, b = 30;
        if (raw.Length == 8)
        {
            a = Convert.ToByte(raw[..2], 16);
            r = Convert.ToByte(raw.Substring(2, 2), 16);
            g = Convert.ToByte(raw.Substring(4, 2), 16);
            b = Convert.ToByte(raw.Substring(6, 2), 16);
        }
        else if (raw.Length == 6)
        {
            r = Convert.ToByte(raw[..2], 16);
            g = Convert.ToByte(raw.Substring(2, 2), 16);
            b = Convert.ToByte(raw.Substring(4, 2), 16);
        }
        var created = new SolidColorBrush(global::Windows.UI.Color.FromArgb(a, r, g, b));
        BrushCache[hex] = created;
        return created;
    }
}
