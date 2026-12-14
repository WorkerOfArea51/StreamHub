using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using StreamHub.Windows.Core;

namespace StreamHub.Windows.Data.User;

/// <summary>
/// Persistent disk cache for posters, backdrops, cast photos, and episode thumbnails
/// inside %LocalAppData%\StreamHub\ImageCache\, surfaced in Storage &amp; Cache breakdown.
/// </summary>
public static class ImageDiskCacheService
{
    private const long MaxCacheBytes = 512L * 1024L * 1024L;
    private static readonly ConcurrentDictionary<string, Task<string?>> InFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Uri> VerifiedCacheUris = new(StringComparer.OrdinalIgnoreCase);
    private static int _pruneCounter;
    private static int _isPruning;

    // Dedicated attached property avoids clobbering FrameworkElement.Tag used by shelf/card click handlers
    private static readonly DependencyProperty BoundUrlProperty = DependencyProperty.RegisterAttached(
        "BoundUrl",
        typeof(string),
        typeof(ImageDiskCacheService),
        new PropertyMetadata(null));

    private static readonly DependencyProperty FailureHookedProperty = DependencyProperty.RegisterAttached(
        "FailureHooked",
        typeof(bool),
        typeof(ImageDiskCacheService),
        new PropertyMetadata(false));

    public static string CacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "ImageCache");

    public static void ClearInMemoryCache() => VerifiedCacheUris.Clear();

    public static string GetCachePathForUrl(string url)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
        return Path.Combine(CacheDirectory, $"{hash}.img");
    }

    public static bool TryGetCachedFileUri(string? url, out Uri? localUri)
    {
        localUri = null;
        if (string.IsNullOrWhiteSpace(url) ||
            (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase) &&
             !url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)))
            return false;

        if (VerifiedCacheUris.TryGetValue(url, out var cached) && cached is not null)
        {
            localUri = cached;
            return true;
        }

        try
        {
            var path = GetCachePathForUrl(url);
            if (File.Exists(path) && new FileInfo(path).Length > 64)
            {
                localUri = new Uri(path);
                VerifiedCacheUris[url] = localUri;
                return true;
            }
        }
        catch { }
        return false;
    }

    private static BitmapImage CreateSizedBitmap(Uri uri, Image target)
    {
        int decodeWidth = 380;
        var name = target.Name ?? string.Empty;
        if (name.Contains("Banner", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Backdrop", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("CustomBg", StringComparison.OrdinalIgnoreCase))
        {
            decodeWidth = 1080;
        }
        else if (!double.IsNaN(target.Width) && target.Width > 0)
        {
            decodeWidth = Math.Clamp((int)Math.Ceiling(target.Width * 1.5), 96, 960);
        }

        return new BitmapImage(uri)
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = decodeWidth
        };
    }

    public static void BindImage(Image target, string? url)
    {
        if (!(bool)target.GetValue(FailureHookedProperty))
        {
            target.SetValue(FailureHookedProperty, true);
            target.ImageFailed += OnTargetImageFailed;
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            target.SetValue(BoundUrlProperty, null);
            target.Source = null;
            return;
        }

        if (Equals(target.GetValue(BoundUrlProperty), url) && target.Source is not null)
            return;

        target.SetValue(BoundUrlProperty, url);
        if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            if (TryGetCachedFileUri(url, out var cachedDataUri) && cachedDataUri is not null)
            {
                target.Source = CreateSizedBitmap(cachedDataUri, target);
                return;
            }
            target.Source = null;
            var dq = target.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
            var wt = new WeakReference<Image>(target);
            _ = EnsureDataUriCachedAndBindAsync(wt, url, dq);
            return;
        }
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            target.Source = Uri.TryCreate(url, UriKind.Absolute, out var u) ? CreateSizedBitmap(u, target) : null;
            return;
        }

        if (TryGetCachedFileUri(url, out var cachedUri) && cachedUri is not null)
        {
            target.Source = CreateSizedBitmap(cachedUri, target);
            return;
        }

        // Clear any recycled cell image immediately while fetching asynchronously
        target.Source = null;

        // Fast initial load while atomically caching to SSD for instant subsequent views + Storage stats
        var queue = target.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
        var weakTarget = new WeakReference<Image>(target);
        _ = EnsureCachedAndBindAsync(weakTarget, url, queue);
    }

    private static void OnTargetImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (sender is not Image img) return;
        var failedUrl = img.GetValue(BoundUrlProperty) as string;
        img.Source = null;
        if (!string.IsNullOrWhiteSpace(failedUrl) &&
            (failedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
             failedUrl.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)))
        {
            VerifiedCacheUris.TryRemove(failedUrl, out _);
            // Evict corrupted cached file off the UI thread so the next view can retry cleanly
            _ = Task.Run(() =>
            {
                try
                {
                    var cached = GetCachePathForUrl(failedUrl);
                    if (File.Exists(cached)) File.Delete(cached);
                }
                catch { }
            });
        }
    }

    private static async Task EnsureCachedAndBindAsync(WeakReference<Image> weakTarget, string url, DispatcherQueue? queue)
    {
        var localPath = await GetOrDownloadPathAsync(url).ConfigureAwait(false);
        var uri = !string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath)
            ? new Uri(localPath)
            : (Uri.TryCreate(url, UriKind.Absolute, out var remote) ? remote : null);
        if (uri is null || queue is null) return;

        queue.TryEnqueue(() =>
        {
            if (weakTarget.TryGetTarget(out var target) && Equals(target.GetValue(BoundUrlProperty), url))
                target.Source = CreateSizedBitmap(uri, target);
        });
    }

    private static async Task EnsureDataUriCachedAndBindAsync(WeakReference<Image> weakTarget, string dataUri, DispatcherQueue? queue)
    {
        if (queue is null) return;
        var localPath = await Task.Run(() =>
        {
            try
            {
                var path = GetCachePathForUrl(dataUri);
                if (File.Exists(path) && new FileInfo(path).Length > 64)
                    return path;
                int commaIdx = dataUri.IndexOf(',');
                if (commaIdx <= 0 || commaIdx >= dataUri.Length - 1) return null;
                var bytes = Convert.FromBase64String(dataUri[(commaIdx + 1)..]);
                if (bytes.Length <= 64) return null;
                Directory.CreateDirectory(CacheDirectory);
                var tmp = path + ".tmp." + Guid.NewGuid().ToString("N")[..6];
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, overwrite: true);
                VerifiedCacheUris[dataUri] = new Uri(path);
                return path;
            }
            catch
            {
                return null;
            }
        }).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath)) return;
        var uri = new Uri(localPath);
        queue.TryEnqueue(() =>
        {
            if (weakTarget.TryGetTarget(out var target) && Equals(target.GetValue(BoundUrlProperty), dataUri))
                target.Source = CreateSizedBitmap(uri, target);
        });
    }

    public static Task<string?> GetOrDownloadPathAsync(string url)
    {
        var path = GetCachePathForUrl(url);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 64)
                return Task.FromResult<string?>(path);
        }
        catch { }

        return InFlight.GetOrAdd(url, _ => DownloadCoreAsync(url, path));
    }

    private static async Task<string?> DownloadCoreAsync(string url, string finalPath)
    {
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var resp = await AppServices.Current.Http.EdgeClient.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var bytes = await resp.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
            if (bytes.Length <= 64) return null;

            var tmp = finalPath + ".tmp." + Guid.NewGuid().ToString("N")[..6];
            await File.WriteAllBytesAsync(tmp, bytes, cts.Token).ConfigureAwait(false);
            File.Move(tmp, finalPath, overwrite: true);
            if (VerifiedCacheUris.Count > 1000) VerifiedCacheUris.Clear();
            VerifiedCacheUris[url] = new Uri(finalPath);

            if (Interlocked.Increment(ref _pruneCounter) % 40 == 0)
                PruneIfOversized();
            return finalPath;
        }
        catch
        {
            return null;
        }
        finally
        {
            InFlight.TryRemove(url, out _);
        }
    }

    private static void PruneIfOversized()
    {
        if (Interlocked.Exchange(ref _isPruning, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(CacheDirectory)) return;
                var files = new DirectoryInfo(CacheDirectory)
                    .GetFiles("*.img")
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();
                long total = files.Sum(f => f.Length);
                var cutoffUtc = DateTime.UtcNow.AddSeconds(-10);
                var removedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in files)
                {
                    if (total <= MaxCacheBytes * 0.8) break;
                    if (f.LastWriteTimeUtc >= cutoffUtc) continue;
                    var len = f.Length;
                    var full = f.FullName;
                    try
                    {
                        f.Delete();
                        removedPaths.Add(full);
                        total -= len;
                    }
                    catch { }
                }
                if (removedPaths.Count > 0)
                {
                    foreach (var kv in VerifiedCacheUris)
                    {
                        if (kv.Value.IsFile && removedPaths.Contains(kv.Value.LocalPath))
                            VerifiedCacheUris.TryRemove(kv.Key, out _);
                    }
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _isPruning, 0);
            }
        });
    }
}
