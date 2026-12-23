using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Config;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Core.Secrets;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Data.Api;

public sealed record ExtendedMediaDetails(
    string Director,
    string Writers,
    IReadOnlyList<CastMember> CastMembers,
    IReadOnlyList<MediaTrailer> Trailers);

/// <summary>
/// Fetches & caches TMDb / AniList cast avatars, directors, writers, trailers, and More Like This recommendations.
/// </summary>
public sealed class DetailsMetadataService
{
    private const int MaxCacheEntries = 200;
    private readonly HighThroughputHttpClient _http;
    private readonly ConcurrentDictionary<string, ExtendedMediaDetails> _extCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IReadOnlyList<MediaItem>> _recCache = new(StringComparer.OrdinalIgnoreCase);
    private long _tmdbProxyUnavailableUntilTicks;

    public Func<string>? AdminTokenProvider { get; set; }
    public Func<string>? SyncTokenProvider { get; set; }
    public Func<string>? DeviceIdProvider { get; set; }

    private static void TrimCacheIfOversized<T>(ConcurrentDictionary<string, T> cache)
    {
        if (cache.Count < MaxCacheEntries) return;
        int removeTarget = cache.Count - MaxCacheEntries + 40;
        foreach (var k in cache.Keys)
        {
            if (removeTarget <= 0) break;
            if (cache.TryRemove(k, out _)) removeTarget--;
        }
    }

    public DetailsMetadataService(HighThroughputHttpClient http)
    {
        _http = http;
    }

    public async Task<ExtendedMediaDetails> FetchExtendedDetailsAsync(MediaItem item, CancellationToken ct = default)
    {
        var key = !string.IsNullOrWhiteSpace(item.Id) ? item.Id : item.Title;
        if (_extCache.TryGetValue(key, out var cached)) return cached;

        bool isAnime = IsAnime(item);
        bool hasPhotos = item.CastMembers.Count > 0 && item.CastMembers.Any(c => !string.IsNullOrWhiteSpace(c.ProfileUrl));
        bool needFetch = item.CastMembers.Count == 0 || !hasPhotos || item.Trailers.Count == 0 || string.IsNullOrWhiteSpace(item.Director);

        if (!needFetch)
        {
            var local = new ExtendedMediaDetails(item.Director, item.Writers, item.CastMembers, item.Trailers);
            TrimCacheIfOversized(_extCache);
            _extCache[key] = local;
            return local;
        }

        ExtendedMediaDetails? remote = isAnime
            ? await FetchAniListExtendedAsync(item, ct).ConfigureAwait(false)
            : await FetchTmdbExtendedAsync(item, ct).ConfigureAwait(false);

        var merged = new ExtendedMediaDetails(
            !string.IsNullOrWhiteSpace(remote?.Director) ? remote!.Director : item.Director,
            !string.IsNullOrWhiteSpace(remote?.Writers) ? remote!.Writers : item.Writers,
            remote is { CastMembers.Count: > 0 } ? remote.CastMembers : item.CastMembers,
            remote is { Trailers.Count: > 0 } ? remote.Trailers : item.Trailers);

        if (merged.CastMembers.Count > 0 || merged.Trailers.Count > 0 || !string.IsNullOrWhiteSpace(merged.Director))
        {
            TrimCacheIfOversized(_extCache);
            _extCache[key] = merged;
        }

        return merged;
    }

    public async Task<IReadOnlyList<MediaItem>> FetchRecommendationsAsync(MediaItem item, CancellationToken ct = default)
    {
        var key = $"{item.Id}_{item.TmdbId}_{item.AnilistId}";
        if (_recCache.TryGetValue(key, out var cached)) return cached;

        IReadOnlyList<MediaItem> list = Array.Empty<MediaItem>();
        if (IsAnime(item))
            list = await FetchAniListRecsAsync(item, ct).ConfigureAwait(false);
        if (list.Count == 0)
            list = await FetchTmdbRecsAsync(item, IsMovie(item), ct).ConfigureAwait(false);

        if (list.Count > 0)
        {
            TrimCacheIfOversized(_recCache);
            _recCache[key] = list;
        }
        return list;
    }

    private async Task<ExtendedMediaDetails?> FetchTmdbExtendedAsync(MediaItem item, CancellationToken ct)
    {
        bool isMovie = IsMovie(item);
        var mediaKind = isMovie ? "movie" : "tv";
        int? tmdbId = int.TryParse(item.TmdbId?.Trim(), out var parsedId) && parsedId > 0 ? parsedId : null;

        if (tmdbId is null)
        {
            var clean = NormalizeSearchTitle(item.Title);
            var doc = await GetTmdbJsonAsync($"search/{mediaKind}?query={Uri.EscapeDataString(clean)}", ct).ConfigureAwait(false);
            var best = PickBestTmdbCandidate(doc?["results"]?.AsArray(), clean, item.ReleaseYear, isMovie);
            if (best?["id"] is JsonValue idVal && idVal.TryGetValue<int>(out var resolved)) tmdbId = resolved;
        }
        if (tmdbId is null or <= 0) return null;

        var langs = "en,hi,ja,ko,es,fr,de,it,zh,null";
        var root = await GetTmdbJsonAsync($"{mediaKind}/{tmdbId}?append_to_response=credits,aggregate_credits,videos&include_video_language={langs}", ct).ConfigureAwait(false);
        if (root is null) return null;

        var dirs = new List<string>();
        var writers = new List<string>();
        var crewArr = root["credits"]?["crew"]?.AsArray() ?? root["aggregate_credits"]?["crew"]?.AsArray();
        if (crewArr is not null)
        {
            foreach (var c in crewArr)
            {
                var job = c?["job"]?.GetValue<string>() ?? "";
                var name = (c?["name"]?.GetValue<string>() ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (job.Equals("Director", StringComparison.OrdinalIgnoreCase) && !dirs.Contains(name)) dirs.Add(name);
                else if (job is "Writer" or "Screenplay" or "Story" && !writers.Contains(name)) writers.Add(name);
            }
        }

        var cast = new List<CastMember>();
        var aggCast = root["aggregate_credits"]?["cast"]?.AsArray();
        var stdCast = root["credits"]?["cast"]?.AsArray();
        var castArr = aggCast is { Count: > 0 } ? aggCast : stdCast;
        if (castArr is not null)
        {
            foreach (var c in castArr.Take(24))
            {
                var name = (c?["name"]?.GetValue<string>() ?? "").Trim();
                if (string.IsNullOrEmpty(name)) continue;
                var role = (c?["character"]?.GetValue<string>() ?? "").Trim();
                if (string.IsNullOrEmpty(role))
                    role = (c?["roles"]?.AsArray().FirstOrDefault()?["character"]?.GetValue<string>() ?? "").Trim();
                var pPath = (c?["profile_path"]?.GetValue<string>() ?? "").Trim();
                var profileUrl = !string.IsNullOrEmpty(pPath) ? $"https://image.tmdb.org/t/p/w185{pPath}" : "";
                cast.Add(new CastMember { Name = name, Character = role, ProfileUrl = profileUrl });
            }
        }

        var trailers = new List<MediaTrailer>();
        var videos = root["videos"]?["results"]?.AsArray();
        if (videos is not null)
        {
            foreach (var v in videos)
            {
                var site = v?["site"]?.GetValue<string>() ?? "";
                var key = v?["key"]?.GetValue<string>() ?? "";
                if (!site.Equals("YouTube", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(key)) continue;
                trailers.Add(new MediaTrailer
                {
                    Id = key,
                    Title = v?["name"]?.GetValue<string>() ?? "Trailer",
                    Type = v?["type"]?.GetValue<string>() ?? "Trailer",
                    IsOfficial = v?["official"]?.GetValue<bool>() ?? false
                });
            }
        }

        return new ExtendedMediaDetails(string.Join(", ", dirs.Take(2)), string.Join(", ", writers.Take(3)), cast, trailers);
    }

    private async Task<ExtendedMediaDetails?> FetchAniListExtendedAsync(MediaItem item, CancellationToken ct)
    {
        bool byId = int.TryParse(item.AnilistId?.Trim(), out int aniId) && aniId > 0;
        var cleanTitle = NormalizeSearchTitle(item.Title);
        var query = byId
            ? "query ($id: Int) { Media(id: $id, type: ANIME) { " + AniListDetailFields + " } }"
            : "query ($search: String) { Media(search: $search, type: ANIME) { " + AniListDetailFields + " } }";
        object vars = byId ? new { id = aniId } : new { search = cleanTitle };

        var json = await PostAniListAsync(query, vars, ct).ConfigureAwait(false);
        var media = json?["data"]?["Media"];
        if (media is null) return null;

        var dirs = new List<string>();
        var writers = new List<string>();
        foreach (var edge in media["staff"]?["edges"]?.AsArray() ?? [])
        {
            var role = edge?["role"]?.GetValue<string>() ?? "";
            var name = edge?["node"]?["name"]?["full"]?.GetValue<string>()?.Trim() ?? "";
            if (string.IsNullOrEmpty(name)) continue;
            if (role.Contains("Director", StringComparison.OrdinalIgnoreCase) && !dirs.Contains(name)) dirs.Add(name);
            else if ((role.Contains("Original Creator", StringComparison.OrdinalIgnoreCase) || role.Contains("Script", StringComparison.OrdinalIgnoreCase)) && !writers.Contains(name)) writers.Add(name);
        }

        var cast = new List<CastMember>();
        foreach (var edge in (media["characters"]?["edges"]?.AsArray() ?? []).Take(24))
        {
            var charName = edge?["node"]?["name"]?["full"]?.GetValue<string>()?.Trim() ?? "";
            var va = edge?["voiceActors"]?.AsArray().FirstOrDefault();
            var vaName = va?["name"]?["full"]?.GetValue<string>()?.Trim() ?? charName;
            var vaImg = va?["image"]?["large"]?.GetValue<string>() ?? edge?["node"]?["image"]?["large"]?.GetValue<string>() ?? "";
            if (!string.IsNullOrEmpty(vaName))
                cast.Add(new CastMember { Name = vaName, Character = charName, ProfileUrl = vaImg });
        }

        var trailers = new List<MediaTrailer>();
        var tr = media["trailer"];
        var trSite = tr?["site"]?.GetValue<string>() ?? "";
        var trId = tr?["id"]?.GetValue<string>() ?? "";
        if (trSite.Equals("youtube", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(trId))
            trailers.Add(new MediaTrailer { Id = trId, Title = "Official AniList Trailer", Type = "Trailer", IsOfficial = true });

        return new ExtendedMediaDetails(string.Join(", ", dirs.Take(2)), string.Join(", ", writers.Take(3)), cast, trailers);
    }

    private async Task<IReadOnlyList<MediaItem>> FetchAniListRecsAsync(MediaItem item, CancellationToken ct)
    {
        bool byId = int.TryParse(item.AnilistId?.Trim(), out int id) && id > 0;
        var cleanTitle = NormalizeSearchTitle(item.Title);
        var q = byId
            ? """
              query ($id: Int) {
                Media(id: $id, type: ANIME) {
                  recommendations(perPage: 12, sort: [RATING_DESC]) {
                    nodes { mediaRecommendation { id format seasonYear averageScore genres bannerImage title { english romaji userPreferred } coverImage { extraLarge large } } }
                  }
                }
              }
              """
            : """
              query ($search: String) {
                Media(search: $search, type: ANIME) {
                  recommendations(perPage: 12, sort: [RATING_DESC]) {
                    nodes { mediaRecommendation { id format seasonYear averageScore genres bannerImage title { english romaji userPreferred } coverImage { extraLarge large } } }
                  }
                }
              }
              """;
        var root = await PostAniListAsync(q, byId ? new { id } : new { search = cleanTitle }, ct).ConfigureAwait(false);
        var nodes = root?["data"]?["Media"]?["recommendations"]?["nodes"]?.AsArray();
        if (nodes is null) return Array.Empty<MediaItem>();

        var results = new List<MediaItem>();
        foreach (var n in nodes)
        {
            var mr = n?["mediaRecommendation"];
            var recId = mr?["id"]?.GetValue<int>() ?? 0;
            if (recId <= 0) continue;
            var title = mr?["title"]?["english"]?.GetValue<string>()
                ?? mr?["title"]?["romaji"]?.GetValue<string>()
                ?? mr?["title"]?["userPreferred"]?.GetValue<string>() ?? "";
            var poster = mr?["coverImage"]?["extraLarge"]?.GetValue<string>() ?? mr?["coverImage"]?["large"]?.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(poster)) continue;
            int avg = mr?["averageScore"]?.GetValue<int>() ?? 0;
            int year = mr?["seasonYear"]?.GetValue<int>() ?? 0;
            var fmt = mr?["format"]?.GetValue<string>() ?? "TV";

            results.Add(new MediaItem
            {
                Id = $"anilist_rec_{recId}",
                Title = title,
                Category = "ANIME",
                Type = fmt.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ? "MOVIE" : "SERIES",
                PosterUrl = poster,
                BannerUrl = mr?["bannerImage"]?.GetValue<string>() ?? poster,
                Rating = avg > 0 ? (avg / 10.0).ToString("F1", CultureInfo.InvariantCulture) : "",
                ReleaseYear = year > 0 ? year.ToString(CultureInfo.InvariantCulture) : "",
                AnilistId = recId.ToString(CultureInfo.InvariantCulture)
            });
        }
        return results;
    }

    private async Task<IReadOnlyList<MediaItem>> FetchTmdbRecsAsync(MediaItem item, bool isMovie, CancellationToken ct)
    {
        var kind = isMovie ? "movie" : "tv";
        var tmdbId = item.TmdbId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(tmdbId))
        {
            var clean = NormalizeSearchTitle(item.Title);
            var sRoot = await GetTmdbJsonAsync($"search/{kind}?query={Uri.EscapeDataString(clean)}", ct).ConfigureAwait(false);
            var best = PickBestTmdbCandidate(sRoot?["results"]?.AsArray(), clean, item.ReleaseYear, isMovie);
            var firstId = best?["id"]?.GetValue<int>() ?? 0;
            if (firstId > 0) tmdbId = firstId.ToString(CultureInfo.InvariantCulture);
        }
        if (string.IsNullOrWhiteSpace(tmdbId)) return Array.Empty<MediaItem>();
        foreach (var path in new[] { "recommendations", "similar" })
        {
            var root = await GetTmdbJsonAsync($"{kind}/{Uri.EscapeDataString(tmdbId.Trim())}/{path}", ct).ConfigureAwait(false);
            var arr = root?["results"]?.AsArray();
            if (arr is null || arr.Count == 0) continue;
            var list = new List<MediaItem>();
            foreach (var obj in arr.Take(12))
            {
                var id = obj?["id"]?.GetValue<int>() ?? 0;
                var title = (isMovie ? obj?["title"] : obj?["name"])?.GetValue<string>() ?? "";
                var pPath = obj?["poster_path"]?.GetValue<string>() ?? "";
                if (id <= 0 || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(pPath)) continue;
                var bPath = obj?["backdrop_path"]?.GetValue<string>() ?? "";
                double vote = obj?["vote_average"]?.GetValue<double>() ?? 0.0;
                var date = (isMovie ? obj?["release_date"] : obj?["first_air_date"])?.GetValue<string>() ?? "";
                list.Add(new MediaItem
                {
                    Id = $"tmdb_rec_{id}",
                    Title = title,
                    Category = isMovie ? "MOVIE" : "WEB_SERIES",
                    Type = isMovie ? "MOVIE" : "SERIES",
                    PosterUrl = $"https://image.tmdb.org/t/p/w500{pPath}",
                    BannerUrl = !string.IsNullOrEmpty(bPath) ? $"https://image.tmdb.org/t/p/w1280{bPath}" : $"https://image.tmdb.org/t/p/w500{pPath}",
                    Rating = vote > 0 ? vote.ToString("F1", CultureInfo.InvariantCulture) : "",
                    ReleaseYear = date.Length >= 4 ? date[..4] : "",
                    TmdbId = id.ToString(CultureInfo.InvariantCulture)
                });
            }
            if (list.Count > 0) return list;
        }
        return Array.Empty<MediaItem>();
    }

    private static JsonNode? PickBestTmdbCandidate(JsonArray? results, string cleanTitle, string releaseYear, bool isMovie)
    {
        if (results is null || results.Count == 0) return null;
        int.TryParse(releaseYear, out int targetYear);
        JsonNode? bestNode = results[0];
        int bestScore = int.MinValue;

        foreach (var node in results.Take(10))
        {
            var candTitle = ((isMovie ? node?["title"] : node?["name"])?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(candTitle)) continue;
            int score = 0;
            if (candTitle.Equals(cleanTitle, StringComparison.OrdinalIgnoreCase)) score += 100;
            else if (candTitle.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase) || cleanTitle.Contains(candTitle, StringComparison.OrdinalIgnoreCase)) score += 45;

            var date = (isMovie ? node?["release_date"] : node?["first_air_date"])?.GetValue<string>() ?? "";
            if (targetYear > 0 && date.Length >= 4 && int.TryParse(date[..4], out int cy))
            {
                if (cy == targetYear) score += 60;
                else if (Math.Abs(cy - targetYear) <= 1) score += 25;
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestNode = node;
            }
        }
        return bestNode;
    }

    private async Task<JsonNode?> GetTmdbJsonAsync(string relativePathAndQuery, CancellationToken ct)
    {
        var apiKey = GeneratedSecrets.TmdbApiKey?.Trim() ?? string.Empty;
        bool proxyCoolingDown = !string.IsNullOrEmpty(apiKey) &&
            Environment.TickCount64 < Interlocked.Read(ref _tmdbProxyUnavailableUntilTicks);

        if (!proxyCoolingDown)
        {
            var proxyUrl = $"{BackendConfig.TmdbProxyBaseUrl}{relativePathAndQuery}";
            var (proxyDoc, proxyStatus, proxyBody) = await GetJsonWithStatusAsync(proxyUrl, ct, includeProxyAuth: true).ConfigureAwait(false);
            if (proxyDoc is not null) return proxyDoc;

            bool isTmdbNotFound = proxyStatus == System.Net.HttpStatusCode.NotFound &&
                proxyBody is not null &&
                proxyBody.Contains("\"status_code\"", StringComparison.Ordinal);

            bool shouldFallback = proxyStatus is null ||
                proxyStatus == System.Net.HttpStatusCode.ServiceUnavailable ||
                proxyStatus == System.Net.HttpStatusCode.BadGateway ||
                proxyStatus == System.Net.HttpStatusCode.GatewayTimeout ||
                (proxyStatus == System.Net.HttpStatusCode.NotFound && !isTmdbNotFound);

            if (!shouldFallback || string.IsNullOrEmpty(apiKey)) return null;

            if (proxyStatus == System.Net.HttpStatusCode.ServiceUnavailable ||
                (proxyStatus == System.Net.HttpStatusCode.NotFound && !isTmdbNotFound))
            {
                Interlocked.Exchange(ref _tmdbProxyUnavailableUntilTicks, Environment.TickCount64 + 5 * 60_000L);
            }
        }

        if (string.IsNullOrEmpty(apiKey)) return null;
        var sep = relativePathAndQuery.Contains('?') ? '&' : '?';
        var directUrl = $"{BackendConfig.TmdbBaseUrl}{relativePathAndQuery}{sep}api_key={Uri.EscapeDataString(apiKey)}";
        var (directDoc, _, _) = await GetJsonWithStatusAsync(directUrl, ct).ConfigureAwait(false);
        return directDoc;
    }

    private async Task<(JsonNode? Doc, System.Net.HttpStatusCode? Status, string? RawBody)> GetJsonWithStatusAsync(string url, CancellationToken ct, bool includeProxyAuth = false)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (includeProxyAuth)
                {
                    var adminToken = AdminTokenProvider?.Invoke();
                    if (!string.IsNullOrWhiteSpace(adminToken))
                        req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);
                    var syncToken = SyncTokenProvider?.Invoke();
                    if (!string.IsNullOrWhiteSpace(syncToken))
                        req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
                    var deviceId = DeviceIdProvider?.Invoke();
                    if (!string.IsNullOrWhiteSpace(deviceId))
                        req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
                }
                using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
                if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt == 0)
                {
                    var delayMs = Math.Clamp((int)(res.Headers.RetryAfter?.Delta?.TotalMilliseconds ?? 800), 250, 1500);
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    continue;
                }
                if (!res.IsSuccessStatusCode)
                {
                    string? errText = null;
                    if (res.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        try { errText = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch { }
                    }
                    return (null, res.StatusCode, errText);
                }
                var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return (string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text), res.StatusCode, null);
            }
            catch { return (null, null, null); }
        }
        return (null, null, null);
    }

    private async Task<JsonNode?> PostAniListAsync(string query, object variables, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var payload = JsonSerializer.Serialize(new { query, variables });
                using var req = new HttpRequestMessage(HttpMethod.Post, BackendConfig.AniListGraphQlUrl)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) StreamHub/4.8");
                using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
                if (res.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt == 0)
                {
                    var delayMs = Math.Clamp((int)(res.Headers.RetryAfter?.Delta?.TotalMilliseconds ?? 900), 300, 1500);
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    continue;
                }
                if (!res.IsSuccessStatusCode) return null;
                var text = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
            }
            catch { return null; }
        }
        return null;
    }

    private static string NormalizeSearchTitle(string rawTitle)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(rawTitle ?? string.Empty, @"(?i)\s*[:\-–]?\s*Season\s*\d+.*$", "").Trim();
        return string.IsNullOrWhiteSpace(s) ? (rawTitle ?? string.Empty).Trim() : s;
    }

    private static bool IsAnime(MediaItem item) =>
        item.Category.Contains("ANIME", StringComparison.OrdinalIgnoreCase) || item.Type.Equals("ANIME", StringComparison.OrdinalIgnoreCase);

    private static bool IsMovie(MediaItem item) =>
        item.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) || item.Category.Equals("MOVIES", StringComparison.OrdinalIgnoreCase) || item.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase);

    private const string AniListDetailFields = """
        trailer { id site }
        staff(perPage: 10) { edges { role node { name { full } } } }
        characters(sort: [ROLE, RELEVANCE], perPage: 20) {
          edges {
            node { name { full } image { large } }
            voiceActors(language: JAPANESE) { name { full } image { large } }
          }
        }
        """;
}
