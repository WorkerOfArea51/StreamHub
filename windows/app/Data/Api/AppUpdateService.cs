using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Config;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.UI.Dialogs;

namespace StreamHub.Windows.Data.Api;

public sealed record WindowsReleaseUpdateInfo(
    string TagName,
    Version RemoteVersion,
    string NotesPreview,
    string ReleasePageUrl,
    string? InstallerDownloadUrl,
    long InstallerSizeBytes);

/// <summary>
/// Checks GitHub Releases for newer StreamHub Windows releases (StreamHub-Setup-x64.exe),
/// displays an update prompt, and downloads/launches the installer cleanly.
/// </summary>
public static class AppUpdateService
{
    private static bool _checkedThisSession;

    public static async Task<WindowsReleaseUpdateInfo?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var localVer = GetCurrentVersion();

        // 1. Try GitHub REST API first (includes release notes & asset sizes)
        try
        {
            var http = AppServices.Current.Http.ApiClient;
            using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.GitHubLatestReleaseApi);
            req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub-Windows-Updater");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (res.IsSuccessStatusCode)
            {
                var json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                var tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? string.Empty).Trim() : string.Empty;
                var remoteVer = ParseSemVer(tag);
                if (remoteVer is null || remoteVer <= localVer) return null;

                var htmlUrl = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? string.Empty) : "https://github.com/WorkerOfArea51/StreamHub/releases/latest";
                var body = root.TryGetProperty("body", out var b) ? (b.GetString() ?? string.Empty).Trim() : string.Empty;
                if (body.Length > 420) body = body[..420].TrimEnd() + "...";

                string? exeUrl = null;
                long exeBytes = 0;
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        var name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                            name.Contains("StreamHub", StringComparison.OrdinalIgnoreCase))
                        {
                            exeUrl = asset.TryGetProperty("browser_download_url", out var dl) ? dl.GetString() : null;
                            exeBytes = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var sVal) ? sVal : 0;
                            break;
                        }
                    }
                }

                return new WindowsReleaseUpdateInfo(tag, remoteVer, body, htmlUrl, exeUrl, exeBytes);
            }
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("AppUpdate", $"API check failed, falling back to web redirect: {ex.Message}");
        }

        // 2. Rate-limit-free GitHub Web Redirect fallback (mirrors Android AppUpdateManager)
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = true };
            using var webClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            using var req = new HttpRequestMessage(HttpMethod.Head, "https://github.com/WorkerOfArea51/StreamHub/releases/latest");
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 StreamHub-Windows");
            using var res = await webClient.SendAsync(req, ct).ConfigureAwait(false);
            var finalUrl = res.RequestMessage?.RequestUri?.ToString() ?? string.Empty;
            const string marker = "/releases/tag/";
            var idx = finalUrl.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var tag = finalUrl[(idx + marker.Length)..].Split('/', '?', '#')[0].Trim();
                var remoteVer = ParseSemVer(tag);
                if (remoteVer is not null && remoteVer > localVer)
                {
                    var directExeUrl = $"https://github.com/WorkerOfArea51/StreamHub/releases/download/{Uri.EscapeDataString(tag)}/StreamHub-Setup-x64.exe";
                    var notes = await FetchReleaseNotesFallbackAsync(tag, ct).ConfigureAwait(false);
                    return new WindowsReleaseUpdateInfo(
                        tag,
                        remoteVer,
                        notes,
                        finalUrl,
                        directExeUrl,
                        0);
                }
            }
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("AppUpdate", $"Web redirect fallback failed: {ex.Message}");
        }

        return null;
    }

    public static async Task CheckOnStartupOnceAsync(XamlRoot? xamlRoot)
    {
        if (_checkedThisSession || xamlRoot is null) return;
        _checkedThisSession = true;
        await Task.Delay(1200);
        var update = await CheckForUpdateAsync();
        if (update is not null)
        {
            await PromptUpdateDialogAsync(xamlRoot, update);
        }
    }

    public static async Task PromptUpdateDialogAsync(XamlRoot xamlRoot, WindowsReleaseUpdateInfo update)
    {
        var sizeText = update.InstallerSizeBytes > 0
            ? $" ({update.InstallerSizeBytes / (1024.0 * 1024.0):F1} MB)"
            : string.Empty;
        var notes = string.IsNullOrWhiteSpace(update.NotesPreview)
            ? "A new version of StreamHub Desktop is available."
            : update.NotesPreview;

        var dlg = new ContentDialog
        {
            Title = $"Update Available — {update.TagName}",
            Content = $"StreamHub {update.TagName}{sizeText} is ready to install.\n\n{notes}",
            PrimaryButtonText = string.IsNullOrWhiteSpace(update.InstallerDownloadUrl) ? "Open Release Page" : "Download & Install",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await DialogHostHelper.TryShowAsync(xamlRoot, dlg) != ContentDialogResult.Primary)
            return;

        if (string.IsNullOrWhiteSpace(update.InstallerDownloadUrl))
        {
            try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(update.ReleasePageUrl)); } catch { }
            return;
        }

        await DownloadAndLaunchWithProgressAsync(xamlRoot, update);
    }

    private static async Task<string> FetchReleaseNotesFallbackAsync(string tag, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://raw.githubusercontent.com/WorkerOfArea51/StreamHub/main/RELEASE_NOTES.md");
            req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub-Windows-Updater");
            using var res = await AppServices.Current.Http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return $"A new StreamHub Desktop release ({tag}) is available on GitHub.";
            var md = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var idx = md.IndexOf(tag, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var end = md.IndexOf("\n---", idx, StringComparison.Ordinal);
                var slice = (end > idx ? md[idx..end] : md[idx..]).Trim();
                if (slice.Length > 500) slice = slice[..500].TrimEnd() + "...";
                return slice;
            }
        }
        catch { }
        return $"A new StreamHub Desktop release ({tag}) is available on GitHub.";
    }

    private static async Task DownloadAndLaunchWithProgressAsync(XamlRoot xamlRoot, WindowsReleaseUpdateInfo update)
    {
        using var dlCts = new CancellationTokenSource();
        var statusText = new TextBlock
        {
            Text = "Connecting to GitHub Releases...",
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            IsIndeterminate = true,
            Height = 6
        };
        var pctText = new TextBlock
        {
            Text = "0%",
            FontSize = 12,
            Opacity = 0.8
        };
        var panel = new StackPanel { Spacing = 10, MinWidth = 340 };
        panel.Children.Add(statusText);
        panel.Children.Add(progressBar);
        panel.Children.Add(pctText);

        var dlDialog = new ContentDialog
        {
            Title = $"Downloading {update.TagName}",
            Content = panel,
            CloseButtonText = "Cancel"
        };

        void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
        {
            try { dlCts.Cancel(); } catch { }
        }
        dlDialog.Closed += OnDialogClosed;
        var dialogTask = DialogHostHelper.TryShowAsync(xamlRoot, dlDialog);

        try
        {
            var destPath = Path.Combine(Path.GetTempPath(), $"StreamHub-Setup-x64-{update.TagName}.exe");
            using var req = new HttpRequestMessage(HttpMethod.Get, update.InstallerDownloadUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub-Windows-Updater");
            using var res = await AppServices.Current.Http.DownloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, dlCts.Token);
            res.EnsureSuccessStatusCode();

            long totalBytes = res.Content.Headers.ContentLength ?? update.InstallerSizeBytes;
            long received = 0;
            var buffer = new byte[65536];
            var lastUiTick = Environment.TickCount64;

            await using (var src = await res.Content.ReadAsStreamAsync(dlCts.Token))
            await using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = await src.ReadAsync(buffer, dlCts.Token)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), dlCts.Token);
                    received += read;
                    var now = Environment.TickCount64;
                    if (now - lastUiTick >= 100)
                    {
                        lastUiTick = now;
                        dlDialog.DispatcherQueue.TryEnqueue(() =>
                        {
                            if (totalBytes > 0)
                            {
                                double pct = Math.Clamp(received * 100.0 / totalBytes, 0, 100);
                                progressBar.IsIndeterminate = false;
                                progressBar.Value = pct;
                                statusText.Text = $"{received / (1024.0 * 1024.0):F1} MB / {totalBytes / (1024.0 * 1024.0):F1} MB";
                                pctText.Text = $"{pct:F0}%";
                            }
                            else
                            {
                                statusText.Text = $"{received / (1024.0 * 1024.0):F1} MB downloaded...";
                            }
                        });
                    }
                }
            }

            if ((totalBytes > 0 && received < totalBytes) || received < 1_000_000)
            {
                try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
                throw new IOException($"Installer download incomplete ({received}/{totalBytes} bytes)");
            }

            dlDialog.DispatcherQueue.TryEnqueue(() => { try { dlDialog.Hide(); } catch { } });
            Process.Start(new ProcessStartInfo { FileName = destPath, UseShellExecute = true });
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            dlDialog.DispatcherQueue.TryEnqueue(() => { try { dlDialog.Hide(); } catch { } });
            try { await global::Windows.System.Launcher.LaunchUriAsync(new Uri(update.ReleasePageUrl)); } catch { }
        }
        finally
        {
            dlDialog.Closed -= OnDialogClosed;
        }
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? new Version(4, 8, 458) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    private static Version? ParseSemVer(string raw)
    {
        var clean = raw.Trim().TrimStart('v', 'V').Split('-')[0];
        var parts = clean.Split('.');
        if (parts.Length < 2) return null;
        if (int.TryParse(parts[0], out int maj) && int.TryParse(parts[1], out int min))
        {
            int bld = parts.Length >= 3 && int.TryParse(parts[2], out int b) ? b : 0;
            return new Version(maj, min, bld);
        }
        return null;
    }
}
