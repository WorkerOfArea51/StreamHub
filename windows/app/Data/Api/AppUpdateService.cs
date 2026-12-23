using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using StreamHub.Windows;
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
    long InstallerSizeBytes,
    string? Sha256SumsUrl = null);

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
                if (body.Length > 1800) body = body[..1800].TrimEnd() + "...";

                string? exeUrl = null;
                long exeBytes = 0;
                string? sumsUrl = null;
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
                        }
                        else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                        {
                            sumsUrl = asset.TryGetProperty("browser_download_url", out var dl) ? dl.GetString() : null;
                        }
                    }
                }

                return new WindowsReleaseUpdateInfo(tag, remoteVer, body, htmlUrl, exeUrl, exeBytes, sumsUrl);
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
                    var directSumsUrl = $"https://github.com/WorkerOfArea51/StreamHub/releases/download/{Uri.EscapeDataString(tag)}/SHA256SUMS.txt";
                    var notes = await FetchReleaseNotesFallbackAsync(tag, ct).ConfigureAwait(false);
                    return new WindowsReleaseUpdateInfo(
                        tag,
                        remoteVer,
                        notes,
                        finalUrl,
                        directExeUrl,
                        0,
                        directSumsUrl);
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
        var dlg = new AppUpdateDialog(update);
        await DialogHostHelper.TryShowAsync(xamlRoot, dlg);
    }

    public static async Task<string> DownloadInstallerAsync(
        WindowsReleaseUpdateInfo update,
        Action<double, long, long> onProgress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerDownloadUrl))
            throw new InvalidOperationException("No Windows installer URL found in release.");
        if (!IsAllowedGitHubHttpsUrl(update.InstallerDownloadUrl))
            throw new InvalidOperationException("Blocked installer URL outside official GitHub HTTPS release hosts.");

        var safeTag = System.Text.RegularExpressions.Regex.Replace(update.TagName ?? "latest", @"[^A-Za-z0-9._-]", "_");
        var tempDir = Path.Combine(Path.GetTempPath(), $"StreamHub-Update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var destPath = Path.Combine(tempDir, $"StreamHub-Setup-x64-{safeTag}.exe");
        using var req = new HttpRequestMessage(HttpMethod.Get, update.InstallerDownloadUrl);
        req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub-Windows-Updater");
        using var res = await AppServices.Current.Http.DownloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        if (res.RequestMessage?.RequestUri is { } finalUri && !IsAllowedGitHubHttpsUrl(finalUri.ToString()))
            throw new InvalidOperationException("Blocked redirected installer URL outside official GitHub HTTPS hosts.");

        long totalBytes = res.Content.Headers.ContentLength ?? update.InstallerSizeBytes;
        long received = 0;
        var buffer = new byte[65536];
        var lastUiTick = Environment.TickCount64;

        await using (var src = await res.Content.ReadAsStreamAsync(ct))
        await using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                var now = Environment.TickCount64;
                if (now - lastUiTick >= 80)
                {
                    lastUiTick = now;
                    double pct = totalBytes > 0 ? Math.Clamp(received * 100.0 / totalBytes, 0, 100) : 0;
                    onProgress(pct, received, totalBytes);
                }
            }
        }

        if ((totalBytes > 0 && received < totalBytes) || received < 1_000_000)
        {
            try { if (File.Exists(destPath)) File.Delete(destPath); } catch { }
            throw new IOException($"Installer download incomplete ({received}/{totalBytes} bytes)");
        }

        await VerifyInstallerSha256Async(destPath, update.Sha256SumsUrl, ct).ConfigureAwait(false);

        onProgress(100, received, Math.Max(totalBytes, received));
        return destPath;
    }

    private static bool IsAllowedGitHubHttpsUrl(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host;
        return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task VerifyInstallerSha256Async(string exePath, string? sumsUrl, CancellationToken ct)
    {
        static void CleanupExe(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && dir.Contains("StreamHub-Update-", StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(dir, recursive: true);
            }
            catch { }
        }

        if (string.IsNullOrWhiteSpace(sumsUrl) || !IsAllowedGitHubHttpsUrl(sumsUrl))
        {
            CleanupExe(exePath);
            throw new InvalidDataException("Update rejected: release does not include a valid SHA256SUMS.txt checksum URL.");
        }

        string? sumsText;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, sumsUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub-Windows-Updater");
            using var res = await AppServices.Current.Http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
            {
                CleanupExe(exePath);
                throw new InvalidDataException($"Update rejected: failed to fetch SHA256SUMS.txt (HTTP {(int)res.StatusCode}).");
            }
            sumsText = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            CleanupExe(exePath);
            throw new InvalidDataException($"Update rejected: unable to verify SHA256SUMS.txt ({ex.Message}).", ex);
        }

        if (string.IsNullOrWhiteSpace(sumsText))
        {
            CleanupExe(exePath);
            throw new InvalidDataException("Update rejected: SHA256SUMS.txt is empty.");
        }

        string? expectedHash = null;
        foreach (var rawLine in sumsText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            var parts = line.Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^1].Equals("StreamHub-Setup-x64.exe", StringComparison.OrdinalIgnoreCase))
            {
                expectedHash = parts[0].Trim().ToLowerInvariant();
                break;
            }
        }
        if (string.IsNullOrWhiteSpace(expectedHash) || expectedHash.Length != 64)
        {
            CleanupExe(exePath);
            throw new InvalidDataException("Update rejected: missing or invalid SHA-256 entry for StreamHub-Setup-x64.exe.");
        }

        await using var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var actualBytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        var actualHash = Convert.ToHexString(actualBytes).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(actualHash),
                System.Text.Encoding.ASCII.GetBytes(expectedHash)))
        {
            fs.Close();
            CleanupExe(exePath);
            throw new InvalidDataException("Installer SHA-256 checksum mismatch — download rejected for safety.");
        }
    }

    public static void LaunchSilentUpdateAndExit(string installerPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/SP- /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /RELAUNCH=1",
            UseShellExecute = true
        });
        MainWindow.ActiveInstance?.DispatcherQueue.TryEnqueue(() =>
        {
            try { MainWindow.ActiveInstance?.Close(); } catch { }
        });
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
                if (slice.Length > 1800) slice = slice[..1800].TrimEnd() + "...";
                return slice;
            }
        }
        catch { }
        return $"A new StreamHub Desktop release ({tag}) is available on GitHub.";
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        return v is null ? new Version(4, 8, 475) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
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
