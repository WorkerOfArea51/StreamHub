using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Data.Api;

public sealed record OnlineSubtitleResult(
    string Id,
    string Title,
    string LanguageCode,
    string LanguageName,
    string DownloadUrl,
    string Provider,
    string Format,
    int Season,
    int Episode,
    string ReleaseGroup);

/// <summary>
/// Resolves IMDb metadata via Cinemeta and searches/downloads subtitles from OpenSubtitles v3 Stremio CDN
/// matching Android OnlineSubtitleService with zero authentication required.
/// </summary>
public sealed class OnlineSubtitleService
{
    private readonly HighThroughputHttpClient _http;

    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "StreamHub",
        "OnlineSubtitles");

    public static readonly IReadOnlyList<(string Code, string Label)> SupportedLanguages =
    [
        ("all", "All Languages"),
        ("eng", "English"),
        ("jpn", "Japanese"),
        ("spa", "Spanish"),
        ("hin", "Hindi"),
        ("ben", "Bengali"),
        ("ara", "Arabic"),
        ("fra", "French"),
        ("deu", "German"),
        ("kor", "Korean"),
        ("zho", "Chinese"),
        ("por", "Portuguese"),
        ("rus", "Russian"),
        ("ita", "Italian"),
        ("ind", "Indonesian"),
        ("vie", "Vietnamese")
    ];

    public OnlineSubtitleService(HighThroughputHttpClient http)
    {
        _http = http;
    }

    public static string SanitizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var clean = Regex.Replace(title, @"(?i)\.(mkv|mp4|avi|webm|mov)$", "");
        clean = Regex.Replace(clean, @"(?i)\[.*?\]|\(.*?\)", "");
        clean = Regex.Replace(clean, @"(?i)\b(s\d{1,2}e\d{1,2}|season\s*\d+|episode\s*\d+|ep\s*\d+|1080p|720p|4k|2160p|web-?dl|bluray|x264|x265|hevc|aac)\b.*", "");
        clean = Regex.Replace(clean, @"\s*-\s*\d+.*$", "");
        clean = Regex.Replace(clean, @"[._\-]", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean;
    }

    public static string GetLanguageDisplayName(string code) => code.ToLowerInvariant() switch
    {
        "eng" or "en" => "English",
        "spa" or "es" or "spl" => "Spanish",
        "ara" or "ar" => "Arabic",
        "fra" or "fre" or "fr" => "French",
        "deu" or "ger" or "de" => "German",
        "hin" or "hi" => "Hindi",
        "ben" or "bn" => "Bengali",
        "jpn" or "ja" => "Japanese",
        "kor" or "ko" => "Korean",
        "zho" or "chi" or "zh" or "zht" => "Chinese",
        "por" or "pt" or "pob" => "Portuguese",
        "rus" or "ru" => "Russian",
        "ita" or "it" => "Italian",
        "ind" or "id" => "Indonesian",
        "vie" or "vi" => "Vietnamese",
        "tur" or "tr" => "Turkish",
        "pol" or "pl" => "Polish",
        "nld" or "nl" => "Dutch",
        _ => code.ToUpperInvariant()
    };

    public async Task<string?> ResolveImdbIdAsync(string query, bool isMovie, CancellationToken ct = default)
    {
        var clean = SanitizeTitle(query);
        if (string.IsNullOrWhiteSpace(clean)) return null;
        var encoded = Uri.EscapeDataString(clean);

        var primaryType = isMovie ? "movie" : "series";
        var secondaryType = isMovie ? "series" : "movie";
        string[] endpoints =
        [
            $"https://v3-cinemeta.strem.io/catalog/{primaryType}/top/search={encoded}.json",
            $"https://v3-cinemeta.strem.io/catalog/{secondaryType}/top/search={encoded}.json"
        ];

        foreach (var url in endpoints)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub/4.8");
                using var resp = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;

                var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("metas", out var metas) || metas.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var meta in metas.EnumerateArray().Take(3))
                {
                    var imdbId = meta.TryGetProperty("imdb_id", out var ii) ? ii.GetString() : null;
                    if (string.IsNullOrWhiteSpace(imdbId) && meta.TryGetProperty("id", out var idEl))
                        imdbId = idEl.GetString();

                    if (!string.IsNullOrWhiteSpace(imdbId) && imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                        return imdbId;
                }
            }
            catch (Exception ex)
            {
                SecureLogger.Warn("OnlineSubs", $"IMDb lookup failed for '{clean}': {ex.Message}");
            }
        }
        return null;
    }

    public async Task<IReadOnlyList<OnlineSubtitleResult>> SearchSubtitlesAsync(
        string query,
        bool isMovie,
        int season = 1,
        int episode = 1,
        string? imdbId = null,
        CancellationToken ct = default)
    {
        var targetImdb = !string.IsNullOrWhiteSpace(imdbId) && imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase)
            ? imdbId
            : await ResolveImdbIdAsync(query, isMovie, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(targetImdb))
            return Array.Empty<OnlineSubtitleResult>();

        var url = isMovie
            ? $"https://opensubtitles-v3.strem.io/subtitles/movie/{targetImdb}.json"
            : $"https://opensubtitles-v3.strem.io/subtitles/series/{targetImdb}:{season}:{episode}.json";

        var list = new List<OnlineSubtitleResult>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub/4.8");
            using var resp = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("subtitles", out var subsArr) || subsArr.ValueKind != JsonValueKind.Array)
                return list;

            int idx = 0;
            foreach (var item in subsArr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var iEl) ? iEl.ToString() : idx.ToString();
                var downloadUrl = item.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(downloadUrl)) { idx++; continue; }

                var lang = (item.TryGetProperty("lang", out var lEl) ? lEl.GetString() : "und")?.ToLowerInvariant() ?? "und";
                var subFile = item.TryGetProperty("subtitleFileName", out var sfEl) ? sfEl.GetString() : null;
                var relName = item.TryGetProperty("movieReleaseName", out var rnEl) ? rnEl.GetString() : null;
                var group = item.TryGetProperty("releaseGroup", out var rgEl) ? rgEl.GetString() ?? "" : "";
                var display = !string.IsNullOrWhiteSpace(subFile) ? subFile! : (!string.IsNullOrWhiteSpace(relName) ? relName! : $"Subtitle #{id}");

                var format = display.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) ? "vtt"
                    : (display.EndsWith(".ass", StringComparison.OrdinalIgnoreCase) ? "ass" : "srt");

                var epS = item.TryGetProperty("season", out var sEl) && sEl.TryGetInt32(out var sVal) ? sVal : season;
                var epE = item.TryGetProperty("episode", out var eEl) && eEl.TryGetInt32(out var eVal) ? eVal : episode;

                list.Add(new OnlineSubtitleResult(
                    id, display, lang, GetLanguageDisplayName(lang),
                    downloadUrl, "OpenSubtitles", format, epS, epE, group));
                idx++;
            }
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("OnlineSubs", $"OpenSubtitles search failed: {ex.Message}");
        }
        return list;
    }

    private const long MaxSubtitleUncompressedBytes = 10L * 1024 * 1024;

    public async Task<string?> DownloadSubtitleAsync(OnlineSubtitleResult subtitle, CancellationToken ct = default)
    {
        try
        {
            var safeDownloadUrl = subtitle.DownloadUrl?.Trim() ?? string.Empty;
            if (safeDownloadUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                safeDownloadUrl = "https://" + safeDownloadUrl[7..];
            if (!Uri.TryCreate(safeDownloadUrl, UriKind.Absolute, out var subUri) ||
                !string.Equals(subUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return null;

            using var req = new HttpRequestMessage(HttpMethod.Get, subUri);
            req.Headers.TryAddWithoutValidation("User-Agent", "StreamHub/4.8");
            using var resp = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > MaxSubtitleUncompressedBytes) return null;

            Directory.CreateDirectory(CacheDir);
            var safeId = Regex.Replace(subtitle.Id, @"[^a-zA-Z0-9]", "_");
            var ext = string.IsNullOrWhiteSpace(subtitle.Format) ? "srt" : subtitle.Format;
            var outPath = Path.Combine(CacheDir, $"sub_{subtitle.LanguageCode}_{safeId}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.{ext}");

            // Handle ZIP payload (PK magic bytes) with strict Zip-Bomb protection
            if (bytes.Length > 4 && bytes[0] == 0x50 && bytes[1] == 0x4B)
            {
                using var ms = new MemoryStream(bytes);
                using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
                var subEntry = zip.Entries.FirstOrDefault(e =>
                    e.Name.EndsWith(".ass", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase) ||
                    e.Name.EndsWith(".sub", StringComparison.OrdinalIgnoreCase));

                if (subEntry is null || subEntry.Length > MaxSubtitleUncompressedBytes) return null;
                var entryExt = Path.GetExtension(subEntry.Name).TrimStart('.');
                if (!string.IsNullOrWhiteSpace(entryExt))
                    outPath = Path.ChangeExtension(outPath, entryExt);

                await using var inStream = subEntry.Open();
                await using var outStream = File.Create(outPath);
                var copyBuf = new byte[16384];
                long totalCopied = 0;
                int n;
                while ((n = await inStream.ReadAsync(copyBuf, ct).ConfigureAwait(false)) > 0)
                {
                    totalCopied += n;
                    if (totalCopied > MaxSubtitleUncompressedBytes)
                    {
                        outStream.Close();
                        try { File.Delete(outPath); } catch { }
                        return null;
                    }
                    await outStream.WriteAsync(copyBuf.AsMemory(0, n), ct).ConfigureAwait(false);
                }
                return totalCopied > 0 ? outPath : null;
            }

            await File.WriteAllBytesAsync(outPath, bytes, ct).ConfigureAwait(false);
            return outPath;
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("OnlineSubs", $"Subtitle download failed: {ex.Message}");
            return null;
        }
    }
}
