using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Data.Api;

namespace StreamHub.Windows.UI.Dialogs;

/// <summary>
/// WinUI 3 adaptation of Android's Material 3 Expressive UpdateBottomSheet.
/// Presents a styled dark card with version/size pills, parsed WHAT'S NEW changelog,
/// and inline reactive download progress without falling back to a plain native prompt.
/// </summary>
public sealed class AppUpdateDialog : ContentDialog
{
    private static readonly Brush SheetBg = new SolidColorBrush(ColorHelper.FromArgb(255, 20, 19, 28));
    private static readonly Brush CardBg = new SolidColorBrush(ColorHelper.FromArgb(255, 27, 26, 38));
    private static readonly Brush CardBorder = new SolidColorBrush(ColorHelper.FromArgb(255, 43, 40, 61));
    private static readonly Brush BadgeBg = new SolidColorBrush(ColorHelper.FromArgb(255, 37, 35, 54));
    private static readonly Brush EmeraldBg = new SolidColorBrush(ColorHelper.FromArgb(38, 16, 185, 129));
    private static readonly Brush EmeraldBorder = new SolidColorBrush(ColorHelper.FromArgb(90, 16, 185, 129));
    private static readonly Brush EmeraldBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 16, 185, 129));
    private static readonly Brush ErrorBg = new SolidColorBrush(ColorHelper.FromArgb(38, 239, 68, 68));
    private static readonly Brush ErrorBorder = new SolidColorBrush(ColorHelper.FromArgb(90, 239, 68, 68));
    private static readonly Brush ErrorTextBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 252, 165, 165));
    private static readonly Brush MutedBrush = new SolidColorBrush(ColorHelper.FromArgb(175, 255, 255, 255));
    private static readonly Brush SubtleBrush = new SolidColorBrush(ColorHelper.FromArgb(215, 240, 242, 248));

    private readonly WindowsReleaseUpdateInfo _update;
    private readonly Brush _primaryBrush;
    private readonly Brush _onPrimaryBrush;
    private readonly Border _actionHost = new();
    private CancellationTokenSource? _dlCts;
    private bool _isDownloading;

    public AppUpdateDialog(WindowsReleaseUpdateInfo update)
    {
        _update = update;

        RequestedTheme = ElementTheme.Dark;
        Background = SheetBg;
        BorderBrush = CardBorder;
        CornerRadius = new CornerRadius(24);

        _primaryBrush = Application.Current.Resources.TryGetValue("ShPrimaryRedBrush", out var pb) && pb is Brush br
            ? br
            : new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20));
        _onPrimaryBrush = Application.Current.Resources.TryGetValue("ShOnPrimaryBrush", out var op) && op is Brush obr
            ? obr
            : new SolidColorBrush(Colors.White);

        Title = BuildHeader();
        Content = BuildBody();

        Closing += (_, args) =>
        {
            if (_isDownloading)
            {
                try { _dlCts?.Cancel(); } catch { }
            }
        };
    }

    private UIElement BuildHeader()
    {
        var headerGrid = new Grid { Width = 430, ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var badgeGlow = new LinearGradientBrush
        {
            StartPoint = new global::Windows.Foundation.Point(0, 0),
            EndPoint = new global::Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = ColorHelper.FromArgb(95, 229, 9, 20), Offset = 0.0 },
                new GradientStop { Color = ColorHelper.FromArgb(255, 34, 31, 51), Offset = 1.0 }
            }
        };

        var iconBadge = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(14),
            Background = badgeGlow,
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(75, 229, 9, 20)),
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = "\uE896",
                FontSize = 21,
                Foreground = _primaryBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        Grid.SetColumn(iconBadge, 0);

        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
        titleCol.Children.Add(new TextBlock
        {
            Text = $"StreamHub {_update.TagName}",
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Colors.White)
        });

        var pillRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        pillRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = EmeraldBg,
            BorderBrush = EmeraldBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(7, 2, 7, 2),
            Child = new TextBlock
            {
                Text = "● Latest Release",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = EmeraldBrush
            }
        });

        if (_update.InstallerSizeBytes > 0)
        {
            pillRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = BadgeBg,
                Padding = new Thickness(7, 2, 7, 2),
                Child = new TextBlock
                {
                    Text = $"{_update.InstallerSizeBytes / (1024.0 * 1024.0):F1} MB",
                    FontSize = 11,
                    FontWeight = FontWeights.Medium,
                    Foreground = MutedBrush
                }
            });
        }
        titleCol.Children.Add(pillRow);
        Grid.SetColumn(titleCol, 1);

        var closeBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12, Foreground = MutedBrush },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(ColorHelper.FromArgb(28, 255, 255, 255)),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top
        };
        closeBtn.Click += (_, _) => Hide();
        Grid.SetColumn(closeBtn, 2);

        headerGrid.Children.Add(iconBadge);
        headerGrid.Children.Add(titleCol);
        headerGrid.Children.Add(closeBtn);
        return headerGrid;
    }

    private UIElement BuildBody()
    {
        var root = new StackPanel { Width = 430, Spacing = 12 };

        // WHAT'S NEW Divider
        var dividerRow = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        dividerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dividerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var whatsNewLabel = new TextBlock
        {
            Text = "WHAT'S NEW",
            FontSize = 11,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = 90,
            Foreground = MutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        var line = new Border
        {
            Height = 1,
            Background = CardBorder,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(whatsNewLabel, 0);
        Grid.SetColumn(line, 1);
        dividerRow.Children.Add(whatsNewLabel);
        dividerRow.Children.Add(line);
        root.Children.Add(dividerRow);

        // Rich Formatted Release Notes Box
        var notesPanel = new StackPanel { Spacing = 8 };
        var parsed = ParseChangelog(_update.NotesPreview);
        if (parsed.Count == 0)
        {
            notesPanel.Children.Add(new TextBlock
            {
                Text = "Bug fixes, stability upgrades, and performance improvements.",
                FontSize = 13,
                Foreground = MutedBrush,
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            foreach (var entry in parsed)
            {
                if (entry.IsHeader)
                {
                    notesPanel.Children.Add(new TextBlock
                    {
                        Text = entry.Text,
                        FontSize = 13,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(Colors.White),
                        Margin = new Thickness(0, 4, 0, 1),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else
                {
                    var bulletRow = new Grid
                    {
                        ColumnSpacing = 9,
                        Margin = new Thickness(entry.IsSubBullet ? 14 : 0, 0, 0, 0)
                    };
                    bulletRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    bulletRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var dot = new Border
                    {
                        Width = entry.IsSubBullet ? 5 : 6,
                        Height = entry.IsSubBullet ? 5 : 6,
                        CornerRadius = new CornerRadius(3),
                        Background = _primaryBrush,
                        Opacity = entry.IsSubBullet ? 0.65 : 1.0,
                        Margin = new Thickness(0, 6, 0, 0),
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    var txt = new TextBlock
                    {
                        Text = entry.Text,
                        FontSize = entry.IsSubBullet ? 12 : 12.5,
                        Foreground = entry.IsSubBullet ? MutedBrush : SubtleBrush,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = entry.IsSubBullet ? 16 : 18
                    };
                    Grid.SetColumn(dot, 0);
                    Grid.SetColumn(txt, 1);
                    bulletRow.Children.Add(dot);
                    bulletRow.Children.Add(txt);
                    notesPanel.Children.Add(bulletRow);
                }
            }
        }

        var notesBox = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Child = new ScrollViewer
            {
                MaxHeight = 250,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = notesPanel
            }
        };
        root.Children.Add(notesBox);

        ShowIdleActions();
        root.Children.Add(_actionHost);
        return root;
    }

    private void ShowIdleActions()
    {
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        var sizeSuffix = _update.InstallerSizeBytes > 0
            ? $" ({_update.InstallerSizeBytes / (1024.0 * 1024.0):F1} MB)"
            : string.Empty;
        var hasInstaller = !string.IsNullOrWhiteSpace(_update.InstallerDownloadUrl);

        var primaryBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 46,
            CornerRadius = new CornerRadius(14),
            Background = _primaryBrush,
            Foreground = _onPrimaryBrush,
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE896", FontSize = 16, Foreground = _onPrimaryBrush },
                    new TextBlock
                    {
                        Text = hasInstaller ? $"Update Now{sizeSuffix}" : "Open Release Page",
                        FontSize = 14.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = _onPrimaryBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        primaryBtn.Click += async (_, _) =>
        {
            if (!hasInstaller)
            {
                try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(_update.ReleasePageUrl)); } catch { }
                Hide();
                return;
            }
            await StartDownloadAsync();
        };

        var laterBtn = new Button
        {
            Content = "Maybe Later",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Colors.Transparent),
            Foreground = MutedBrush,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            FontSize = 13
        };
        laterBtn.Click += (_, _) => Hide();

        stack.Children.Add(primaryBtn);
        stack.Children.Add(laterBtn);
        _actionHost.Child = stack;
    }

    private async Task StartDownloadAsync()
    {
        _isDownloading = true;
        _dlCts?.Dispose();
        _dlCts = new CancellationTokenSource();
        var ct = _dlCts.Token;

        var statusLabel = new TextBlock
        {
            Text = "Downloading update...",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White)
        };
        var metricsLabel = new TextBlock
        {
            Text = "Connecting...",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            Foreground = _primaryBrush,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            IsIndeterminate = true,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Foreground = _primaryBrush
        };

        var hdr = new Grid();
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                new FontIcon { Glyph = "\uE896", FontSize = 15, Foreground = _primaryBrush },
                statusLabel
            }
        };
        Grid.SetColumn(left, 0);
        Grid.SetColumn(metricsLabel, 1);
        hdr.Children.Add(left);
        hdr.Children.Add(metricsLabel);

        var cancelBtn = new Button
        {
            Content = "Cancel",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Colors.Transparent),
            Foreground = MutedBrush,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5
        };
        cancelBtn.Click += (_, _) => { try { _dlCts?.Cancel(); } catch { } };

        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14),
            Child = new StackPanel { Spacing = 10, Children = { hdr, bar, cancelBtn } }
        };
        _actionHost.Child = card;

        try
        {
            var destPath = await AppUpdateService.DownloadInstallerAsync(
                _update,
                (pct, receivedBytes, totalBytes) =>
                {
                    DispatcherQueue?.TryEnqueue(() =>
                    {
                        if (totalBytes > 0)
                        {
                            bar.IsIndeterminate = false;
                            bar.Value = pct;
                            metricsLabel.Text = $"{pct:F0}% • {receivedBytes / (1024.0 * 1024.0):F1} MB / {totalBytes / (1024.0 * 1024.0):F1} MB";
                        }
                        else
                        {
                            metricsLabel.Text = $"{receivedBytes / (1024.0 * 1024.0):F1} MB";
                        }
                    });
                },
                ct);

            Hide();
            AppUpdateService.LaunchSilentUpdateAndExit(destPath);
        }
        catch (OperationCanceledException)
        {
            ShowIdleActions();
        }
        catch (Exception ex)
        {
            ShowErrorActions(ex.Message);
        }
        finally
        {
            _isDownloading = false;
            try { _dlCts?.Dispose(); } catch { }
            _dlCts = null;
        }
    }

    private void ShowErrorActions(string message)
    {
        var stack = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = ErrorBg,
            BorderBrush = ErrorBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Child = new TextBlock
            {
                Text = $"⚠ {message}",
                FontSize = 12,
                Foreground = ErrorTextBrush,
                TextWrapping = TextWrapping.Wrap
            }
        });

        var retryBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 44,
            CornerRadius = new CornerRadius(14),
            Background = _primaryBrush,
            Foreground = _onPrimaryBrush,
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = "\uE72C", FontSize = 15, Foreground = _onPrimaryBrush },
                    new TextBlock { Text = "Retry Download", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = _onPrimaryBrush }
                }
            }
        };
        retryBtn.Click += async (_, _) => await StartDownloadAsync();

        var browserBtn = new Button
        {
            Content = "Open Release Page Instead",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = 36,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Colors.Transparent),
            Foreground = MutedBrush,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            FontSize = 12.5
        };
        browserBtn.Click += async (_, _) =>
        {
            try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(_update.ReleasePageUrl)); } catch { }
            Hide();
        };

        stack.Children.Add(retryBtn);
        stack.Children.Add(browserBtn);
        _actionHost.Child = stack;
    }

    private sealed record ChangelogItem(string Text, bool IsHeader, bool IsSubBullet);

    private static List<ChangelogItem> ParseChangelog(string raw)
    {
        var items = new List<ChangelogItem>();
        if (string.IsNullOrWhiteSpace(raw)) return items;

        foreach (var rawLine in raw.Split('\n'))
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith("---")) continue;

            if (trimmed.StartsWith('#'))
            {
                var header = trimmed.TrimStart('#', ' ').Replace("**", "").Trim();
                if (!string.IsNullOrEmpty(header))
                    items.Add(new ChangelogItem(header, IsHeader: true, IsSubBullet: false));
                continue;
            }

            bool indented = rawLine.StartsWith("  ") || rawLine.StartsWith("\t");
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
            {
                var body = trimmed[2..].Replace("**", "").Replace("`", "").Trim();
                if (!string.IsNullOrEmpty(body))
                    items.Add(new ChangelogItem(body, IsHeader: false, IsSubBullet: indented));
                continue;
            }

            if (trimmed.StartsWith("**") && trimmed.EndsWith("**") && trimmed.Length > 4)
            {
                items.Add(new ChangelogItem(trimmed.Trim('*').Trim(), IsHeader: true, IsSubBullet: false));
                continue;
            }

            var clean = trimmed.Replace("**", "").Replace("`", "").Trim();
            if (!string.IsNullOrEmpty(clean))
                items.Add(new ChangelogItem(clean, IsHeader: false, IsSubBullet: false));
        }
        return items;
    }
}
