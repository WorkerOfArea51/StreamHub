using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace StreamHub.Windows.UI.Dialogs;

/// <summary>
/// Clean 16:9 In-App Cinema Trailer Player backed by WinUI 3 WebView2.
/// Supports YouTube IFrame API error fallback (101/150/152/153), async close cancellation, and responsive sizing.
/// </summary>
public static class TrailerPlayerDialog
{
    public static string CleanYouTubeId(string raw)
    {
        var s = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(s) || s.Equals("null", StringComparison.OrdinalIgnoreCase)) return string.Empty;
        if (s.Contains("v=", StringComparison.OrdinalIgnoreCase))
        {
            var after = s[(s.IndexOf("v=", StringComparison.OrdinalIgnoreCase) + 2)..];
            int amp = after.IndexOf('&');
            return amp >= 0 ? after[..amp] : after;
        }
        if (s.Contains("youtu.be/", StringComparison.OrdinalIgnoreCase))
        {
            var after = s[(s.IndexOf("youtu.be/", StringComparison.OrdinalIgnoreCase) + 9)..];
            int q = after.IndexOf('?');
            return q >= 0 ? after[..q] : after;
        }
        if (s.Contains("/embed/", StringComparison.OrdinalIgnoreCase))
        {
            var after = s[(s.IndexOf("/embed/", StringComparison.OrdinalIgnoreCase) + 7)..];
            int q = after.IndexOf('?');
            return q >= 0 ? after[..q] : after;
        }
        return s;
    }

    public static async Task ShowAsync(XamlRoot xamlRoot, string videoIdOrUrl, string title = "Official Trailer")
    {
        var cleanId = CleanYouTubeId(videoIdOrUrl);
        if (string.IsNullOrEmpty(cleanId)) return;

        bool isDirectNonYtUrl = Uri.TryCreate(videoIdOrUrl, UriKind.Absolute, out var directUri)
            && (directUri.Scheme == Uri.UriSchemeHttp || directUri.Scheme == Uri.UriSchemeHttps)
            && !videoIdOrUrl.Contains("youtube", StringComparison.OrdinalIgnoreCase)
            && !videoIdOrUrl.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);

        var watchUrl = Uri.TryCreate(videoIdOrUrl, UriKind.Absolute, out var rawUri)
            && (rawUri.Scheme == Uri.UriSchemeHttp || rawUri.Scheme == Uri.UriSchemeHttps)
            ? rawUri.AbsoluteUri
            : $"https://www.youtube.com/watch?v={Uri.EscapeDataString(cleanId)}";

        var encodedFrameSrc = System.Net.WebUtility.HtmlEncode(isDirectNonYtUrl ? directUri!.AbsoluteUri : string.Empty);
        var jsSafeVideoId = System.Text.Json.JsonSerializer.Serialize(cleanId);

        var trailerDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "StreamHubTrailerHost");
        System.IO.Directory.CreateDirectory(trailerDir);

        string html = isDirectNonYtUrl
            ? $$"""
                <!DOCTYPE html><html><head><meta charset="utf-8"/>
                <style>html,body,iframe{margin:0;padding:0;width:100%;height:100%;background:#000;border:0;overflow:hidden;}</style>
                </head><body>
                <iframe src="{{encodedFrameSrc}}" allow="autoplay; encrypted-media; fullscreen" allowfullscreen></iframe>
                </body></html>
                """
            : $$"""
                <!DOCTYPE html><html><head><meta charset="utf-8"/>
                <meta name="referrer" content="strict-origin-when-cross-origin"/>
                <style>html,body,#ytplayer{margin:0;padding:0;width:100%;height:100%;background:#000;overflow:hidden;}</style>
                </head><body>
                <div id="ytplayer"></div>
                <script src="https://www.youtube.com/iframe_api"></script>
                <script>
                  function onYouTubeIframeAPIReady() {
                    new YT.Player('ytplayer', {
                      width: '100%', height: '100%',
                      host: 'https://www.youtube-nocookie.com',
                      videoId: {{jsSafeVideoId}},
                      playerVars: { autoplay: 1, rel: 0, modestbranding: 1, fs: 1 },
                      events: {
                        onReady: function() { window.chrome?.webview?.postMessage('ready'); },
                        onError: function(e) { window.chrome?.webview?.postMessage('error:' + e.data); }
                      }
                    });
                  }
                </script>
                </body></html>
                """;
        System.IO.File.WriteAllText(System.IO.Path.Combine(trailerDir, "index.html"), html);

        double stageW = Math.Clamp(xamlRoot.Size.Width - 96, 560, 860);
        double stageH = Math.Round(stageW * 9.0 / 16.0);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 14, 15, 22)),
            BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(110, 229, 9, 20)),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(18)
        };
        dialog.Resources["ContentDialogMaxWidth"] = stageW + 64;
        dialog.Resources["ContentDialogMinWidth"] = stageW;

        var root = new StackPanel { Spacing = 12, Width = stageW };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new Border
        {
            Width = 10, Height = 10, CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20)),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? "Official Trailer" : title,
            FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = new SolidColorBrush(Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        header.Children.Add(titleStack);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Grid.SetColumn(actions, 1);

        var extBtn = new Button
        {
            Content = "Open on YouTube \u2197",
            Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(ColorHelper.FromArgb(30, 255, 255, 255)),
            BorderThickness = new Thickness(0), FontSize = 12
        };
        extBtn.Click += async (_, _) => { try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(watchUrl)); } catch { } };
        actions.Children.Add(extBtn);

        var closeBtn = new Button
        {
            Content = "\u2715 Close",
            Padding = new Thickness(14, 6, 14, 6), CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20)),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            BorderThickness = new Thickness(0), FontSize = 12
        };
        closeBtn.Click += (_, _) => dialog.Hide();
        actions.Children.Add(closeBtn);
        header.Children.Add(actions);
        root.Children.Add(header);

        var stage = new Border
        {
            Width = stageW, Height = stageH,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Colors.Black)
        };
        var stageGrid = new Grid();
        var webView = new WebView2 { DefaultBackgroundColor = Colors.Black };
        var loadingRing = new ProgressRing { IsActive = true, Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        var fallbackBox = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        fallbackBox.Children.Add(new TextBlock
        {
            Text = "Video embedding disabled by uploader (YouTube error 150/153).",
            Foreground = new SolidColorBrush(ColorHelper.FromArgb(255, 212, 216, 228)),
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var fallbackLaunchBtn = new Button
        {
            Content = "Watch on YouTube \u2197",
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 229, 9, 20)),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 9, 18, 9),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        fallbackLaunchBtn.Click += async (_, _) => { try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(watchUrl)); } catch { } };
        fallbackBox.Children.Add(fallbackLaunchBtn);

        webView.NavigationCompleted += (_, _) => loadingRing.IsActive = false;
        webView.WebMessageReceived += (_, msg) =>
        {
            var payload = msg.TryGetWebMessageAsString();
            if (payload.StartsWith("error:", StringComparison.OrdinalIgnoreCase))
            {
                loadingRing.IsActive = false;
                webView.Visibility = Visibility.Collapsed;
                fallbackBox.Visibility = Visibility.Visible;
            }
        };
        webView.CoreWebView2Initialized += (_, args) =>
        {
            if (args.Exception is not null)
            {
                loadingRing.IsActive = false;
                fallbackBox.Visibility = Visibility.Visible;
            }
        };

        stageGrid.Children.Add(webView);
        stageGrid.Children.Add(loadingRing);
        stageGrid.Children.Add(fallbackBox);
        stage.Child = stageGrid;
        root.Children.Add(stage);

        var closeAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Escape };
        closeAccel.Invoked += (_, e) => { e.Handled = true; try { dialog.Hide(); } catch { } };
        root.KeyboardAccelerators.Add(closeAccel);
        dialog.Content = root;
        var dialogClosed = false;
        dialog.Opened += async (_, _) =>
        {
            try
            {
                await webView.EnsureCoreWebView2Async();
                if (dialogClosed || webView.CoreWebView2 is null) return;
                webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "streamhub-trailer.local",
                    trailerDir,
                    Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                webView.Source = new Uri("https://streamhub-trailer.local/index.html");
            }
            catch
            {
                if (!dialogClosed)
                {
                    loadingRing.IsActive = false;
                    fallbackBox.Visibility = Visibility.Visible;
                }
            }
        };
        dialog.Closed += (_, _) =>
        {
            dialogClosed = true;
            try { webView.Close(); } catch { }
        };

        await DialogHostHelper.TryShowAsync(xamlRoot, dialog);
    }
}
