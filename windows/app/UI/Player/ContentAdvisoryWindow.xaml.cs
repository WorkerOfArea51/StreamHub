using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.NativeOS;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Android ContentWarningBanner parity overlay featuring the 3px vertical cyan signature bar
/// and stacked category/severity rows derived from MaturityRating and Genres.
/// </summary>
public sealed partial class ContentAdvisoryWindow : Window
{
    public bool HasAdvisoryRows { get; private set; }
    public double DesiredWidthDip { get; private set; } = 210;
    public double DesiredHeightDip { get; private set; } = 68;

    public ContentAdvisoryWindow(nint ownerHwnd)
    {
        InitializeComponent();
        WindowBackdropHelper.ConfigureFloatingOverlayWindow(this, ownerHwnd, topMost: false, roundCorners: true, clickThrough: true);
    }

    public void BindItem(MediaItem? item)
    {
        RowsStack.Children.Clear();
        HasAdvisoryRows = false;
        if (item is null) return;

        var rows = BuildAdvisories(item.MaturityRating, item.Genres);
        if (rows.Count == 0) return;
        HasAdvisoryRows = true;
        foreach (var (cat, sev) in rows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            line.Children.Add(new TextBlock
            {
                Text = cat,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(255, 255, 255, 255))
            });
            line.Children.Add(new TextBlock
            {
                Text = "·",
                FontSize = 11,
                Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(160, 255, 255, 255))
            });
            var sevColor = sev.Equals("Severe", StringComparison.OrdinalIgnoreCase)
                ? global::Windows.UI.Color.FromArgb(255, 255, 112, 112)
                : global::Windows.UI.Color.FromArgb(255, 252, 211, 77);
            line.Children.Add(new TextBlock
            {
                Text = sev,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(sevColor)
            });
            RowsStack.Children.Add(line);
        }
        DesiredHeightDip = Math.Clamp(rows.Count * 19 + 18, 40, 140);
        CardRoot.Measure(new global::Windows.Foundation.Size(280, 140));
        DesiredWidthDip = Math.Clamp(CardRoot.DesiredSize.Width + 6, 175, 270);
    }

    private static List<(string Category, string Severity)> BuildAdvisories(string rating, IReadOnlyList<string> genres)
    {
        var list = new List<(string, string)>();
        var r = (rating ?? string.Empty).ToUpperInvariant();
        bool isHeavy = r.Contains("18") || r.Contains('R') || r.Contains("MA") || r.Contains("NC-17");

        foreach (var g in genres)
        {
            if (g.Contains("Action", StringComparison.OrdinalIgnoreCase) || g.Contains("War", StringComparison.OrdinalIgnoreCase))
                list.Add(("Violence", isHeavy ? "Severe" : "Moderate"));
            else if (g.Contains("Horror", StringComparison.OrdinalIgnoreCase) || g.Contains("Thriller", StringComparison.OrdinalIgnoreCase))
                list.Add(("Frightening", isHeavy ? "Severe" : "Moderate"));
            else if (g.Contains("Ecchi", StringComparison.OrdinalIgnoreCase) || g.Contains("Romance", StringComparison.OrdinalIgnoreCase))
                list.Add(("Nudity", isHeavy ? "Moderate" : "Mild"));
            else if (g.Contains("Crime", StringComparison.OrdinalIgnoreCase))
                list.Add(("Alcohol/Drugs", isHeavy ? "Moderate" : "Mild"));
            else if (g.Contains("Psychological", StringComparison.OrdinalIgnoreCase) || g.Contains("Mystery", StringComparison.OrdinalIgnoreCase))
                list.Add(("Profanity", isHeavy ? "Moderate" : "Mild"));
        }

        if (list.Count == 0)
        {
            if (isHeavy)
            {
                list.Add(("Violence", "Severe"));
                list.Add(("Frightening", "Severe"));
                list.Add(("Profanity", "Moderate"));
                list.Add(("Nudity", "Mild"));
            }
            else if (r.Contains("16") || r.Contains("14") || r.Contains("PG-13"))
            {
                list.Add(("Violence", "Moderate"));
                list.Add(("Profanity", "Moderate"));
                list.Add(("Frightening", "Mild"));
            }
            else if (!string.IsNullOrWhiteSpace(rating))
            {
                list.Add(("Parental Guidance", rating.Trim()));
            }
        }
        return list.DistinctBy(x => x.Item1).Take(5).ToList();
    }
}
