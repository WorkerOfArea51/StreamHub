using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Config;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Data.Api;

public sealed record CatalogFetchResult(
    bool NotModified,
    string? ETag,
    List<MediaItem> Items);

/// <summary>
/// Cloudflare Edge Worker KV/D1 API Client for Windows.
/// Uses HTTP 304 ETag caching (~15ms edge validation) and mirrors Android endpoints.
/// </summary>
public sealed class CloudflareCatalogClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HighThroughputHttpClient _http;
    private readonly string _userAgent;
    private readonly string _appVersion;
    public Func<string>? AdminTokenProvider { get; set; }

    public CloudflareCatalogClient(HighThroughputHttpClient http, string appVersion = "4.8.458")
    {
        _http = http;
        _appVersion = appVersion;
        _userAgent = $"StreamHub/{appVersion} (Windows; Desktop)";
    }

    private void AttachAuditHeaders(HttpRequestMessage req, string? deviceId = null)
    {
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        req.Headers.TryAddWithoutValidation("X-Platform", "WINDOWS");
        req.Headers.TryAddWithoutValidation("X-Device-Name", Environment.MachineName);
        req.Headers.TryAddWithoutValidation("X-App-Version", _appVersion);
        if (!string.IsNullOrWhiteSpace(deviceId))
            req.Headers.TryAddWithoutValidation("X-Device-Id", deviceId);
    }

    public async Task<CatalogFetchResult> FetchCatalogAsync(string? currentETag = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.CatalogUrl);
        AttachAuditHeaders(req, Core.Security.WindowsDeviceIdentity.GetHashedDeviceId());
        if (!string.IsNullOrWhiteSpace(currentETag) &&
            EntityTagHeaderValue.TryParse(currentETag, out var parsedEtag))
        {
            req.Headers.IfNoneMatch.Add(parsedEtag);
        }

        using var res = await _http.EdgeClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.NotModified)
        {
            return new CatalogFetchResult(true, currentETag, new List<MediaItem>());
        }

        res.EnsureSuccessStatusCode();
        var newEtag = res.Headers.ETag?.ToString();

        await using var stream = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        List<MediaItem>? parsed = null;
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            parsed = doc.RootElement.Deserialize<List<MediaItem>>(JsonOptions);
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                 doc.RootElement.TryGetProperty("items", out var itemsProp))
        {
            parsed = itemsProp.Deserialize<List<MediaItem>>(JsonOptions);
        }

        var normalized = NormalizeCatalog(parsed ?? new List<MediaItem>());
        SecureLogger.Debug("CloudflareClient", $"Loaded {normalized.Count} catalog items from Cloudflare Edge.");
        return new CatalogFetchResult(false, newEtag, normalized);
    }

    public async Task<BroadcastPayload?> FetchActiveBroadcastAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BackendConfig.BroadcastUrl}/latest");
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

        using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) return null;

        var json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}") return null;

        return JsonSerializer.Deserialize<BroadcastPayload>(json, JsonOptions);
    }

    public async Task<VoucherVerificationResult> RedeemVoucherAsync(
        string code,
        string hashedDeviceId,
        string deviceModel,
        CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                code,
                deviceId = hashedDeviceId,
                deviceModel,
                platform = "WINDOWS"
            });
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{BackendConfig.VouchersUrl}/redeem")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);

            var root = doc.RootElement;
            var result = root.TryGetProperty("result", out var r) ? r.GetString() : "ERROR";

            return result switch
            {
                "SUCCESS" => new VoucherVerificationResult.Success(
                    root.TryGetProperty("daysRemaining", out var d) ? d.GetInt32() : 30,
                    root.TryGetProperty("isReactivation", out var re) && re.GetBoolean(),
                    false,
                    root.TryGetProperty("syncToken", out var st) ? (st.GetString() ?? string.Empty) : string.Empty,
                    root.TryGetProperty("expiresAt", out var ex) && ex.TryGetInt64(out var exVal) ? exVal : 0L),
                "INVALID_CODE" => new VoucherVerificationResult.InvalidCode(),
                "EXPIRED" => new VoucherVerificationResult.Expired(),
                "BOUND_TO_ANOTHER_DEVICE" => new VoucherVerificationResult.BoundToAnotherDevice(),
                _ => new VoucherVerificationResult.Error(
                    root.TryGetProperty("error", out var err) ? err.GetString() ?? "Verification failed" : "Verification failed")
            };
        }
        catch (Exception ex)
        {
            return new VoucherVerificationResult.Error(ex.Message);
        }
    }

    public async Task<VoucherStatusCheck> CheckDeviceVoucherAsync(
        string hashedDeviceId,
        string? syncToken = null,
        string? voucherCode = null,
        CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{BackendConfig.VouchersUrl}/check/{Uri.EscapeDataString(hashedDeviceId)}");
            req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            if (!string.IsNullOrWhiteSpace(syncToken))
                req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            if (!string.IsNullOrWhiteSpace(voucherCode))
                req.Headers.TryAddWithoutValidation("X-Voucher-Code", voucherCode);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode)
                return new VoucherStatusCheck.VerificationFailed($"HTTP {(int)res.StatusCode}");

            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);

            var root = doc.RootElement;
            var status = root.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String
                ? (s.GetString() ?? string.Empty).Trim().ToUpperInvariant()
                : string.Empty;

            if (status == "ACTIVE" && root.TryGetProperty("voucher", out var voucherEl))
            {
                var voucher = voucherEl.Deserialize<VipVoucher>(JsonOptions);
                var returnedSyncToken = root.TryGetProperty("syncToken", out var stEl)
                    ? (stEl.GetString() ?? string.Empty)
                    : string.Empty;
                if (voucher is not null) return new VoucherStatusCheck.Active(voucher, returnedSyncToken);
            }

            if (status == "REVOKED") return new VoucherStatusCheck.Revoked();

            var reason = root.TryGetProperty("reason", out var re) ? re.GetString() ?? "Unknown status" : "Unrecognized status";
            return new VoucherStatusCheck.VerificationFailed(reason);
        }
        catch (Exception ex)
        {
            return new VoucherStatusCheck.VerificationFailed(ex.Message);
        }
    }

    public sealed record ServerUnlockAuthResult(
        bool Ok,
        bool IsAdmin,
        string Role,
        string AdminToken,
        long AdminExpiresAt,
        string SyncId,
        string SyncToken,
        string ErrorCode);

    public async Task<ServerUnlockAuthResult> AuthenticateUnlockAsync(
        string code,
        string hashedDeviceId,
        CancellationToken ct = default)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new { code, deviceId = hashedDeviceId });
            using var req = new HttpRequestMessage(HttpMethod.Post, BackendConfig.AuthUnlockUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            var ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            if (ok)
            {
                var role = root.TryGetProperty("role", out var rEl) ? (rEl.GetString() ?? string.Empty) : string.Empty;
                var isAdmin = (root.TryGetProperty("isAdmin", out var aEl) && aEl.ValueKind == JsonValueKind.True) ||
                              role.Equals("OWNER", StringComparison.OrdinalIgnoreCase);
                var adminToken = root.TryGetProperty("adminToken", out var atEl) ? (atEl.GetString() ?? string.Empty) : string.Empty;
                var adminExp = root.TryGetProperty("expiresAt", out var exEl) && exEl.TryGetInt64(out var expVal) ? expVal : 0L;
                var syncId = root.TryGetProperty("syncId", out var siEl) ? (siEl.GetString() ?? string.Empty) : string.Empty;
                var syncToken = root.TryGetProperty("syncToken", out var stEl) ? (stEl.GetString() ?? string.Empty) : string.Empty;
                return new ServerUnlockAuthResult(true, isAdmin, role, adminToken, adminExp, syncId, syncToken, string.Empty);
            }

            var err = root.TryGetProperty("error", out var erEl) ? (erEl.GetString() ?? string.Empty) : string.Empty;
            if (string.IsNullOrEmpty(err) && root.TryGetProperty("status", out var statusEl) &&
                string.Equals(statusEl.GetString(), "healthy", StringComparison.OrdinalIgnoreCase))
            {
                err = "WORKER_UPGRADE_REQUIRED";
            }
            return new ServerUnlockAuthResult(false, false, string.Empty, string.Empty, 0, string.Empty, string.Empty, err);
        }
        catch (Exception ex)
        {
            return new ServerUnlockAuthResult(false, false, string.Empty, string.Empty, 0, string.Empty, string.Empty, ex.Message);
        }
    }

    public async Task SaveMediaItemAsync(MediaItem item, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(item, JsonOptions);
        using var req = new HttpRequestMessage(HttpMethod.Put, BackendConfig.CatalogItemUrl)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        var adminToken = AdminTokenProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(adminToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
            Core.AppServices.Current?.AdminGate.DisableAdminMode();
        res.EnsureSuccessStatusCode();
    }

    public async Task DeleteMediaItemAsync(string itemId, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"{BackendConfig.CatalogItemUrl}/{Uri.EscapeDataString(itemId)}");
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        var adminToken = AdminTokenProvider?.Invoke();
        if (!string.IsNullOrWhiteSpace(adminToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
        if (res.StatusCode == HttpStatusCode.Unauthorized)
            Core.AppServices.Current?.AdminGate.DisableAdminMode();
        res.EnsureSuccessStatusCode();
    }

    private static List<MediaItem> NormalizeCatalog(List<MediaItem> rawItems)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<MediaItem>(rawItems.Count);

        foreach (var item in rawItems)
        {
            if (string.IsNullOrWhiteSpace(item.Id) || !seen.Add(item.Id)) continue;

            var migratedEpisodes = new List<Episode>(item.Episodes.Count);
            foreach (var ep in item.Episodes)
            {
                migratedEpisodes.Add(new Episode
                {
                    EpisodeNumber = ep.EpisodeNumber,
                    SeasonNumber = ep.SeasonNumber,
                    ArcName = ep.ArcName,
                    Title = ep.Title,
                    ThumbnailUrl = ep.ThumbnailUrl,
                    StreamUrl = BackendConfig.MigrateUrl(ep.StreamUrl),
                    MirrorStreamUrl = BackendConfig.MigrateUrl(ep.MirrorStreamUrl),
                    FileId = ep.FileId,
                    DurationMs = ep.DurationMs,
                    FileName = ep.FileName,
                    FileSize = ep.FileSize
                });
            }

            result.Add(new MediaItem
            {
                Id = item.Id,
                Title = item.Title,
                Type = item.Type,
                Category = item.Category,
                Genres = item.Genres,
                Rating = item.Rating,
                ReleaseYear = item.ReleaseYear,
                MaturityRating = item.MaturityRating,
                Studio = item.Studio,
                TrailerId = item.TrailerId,
                AnilistId = item.AnilistId,
                TmdbId = item.TmdbId,
                Synonyms = item.Synonyms,
                TotalEpisodes = item.TotalEpisodes,
                Status = item.Status,
                Aired = item.Aired,
                Premiered = item.Premiered,
                Producers = item.Producers,
                Source = item.Source,
                Duration = item.Duration,
                CastList = item.CastList,
                PosterUrl = item.PosterUrl,
                BannerUrl = item.BannerUrl,
                Description = item.Description,
                IsFeatured = item.IsFeatured,
                IsTrending = item.IsTrending,
                TrendingAt = item.TrendingAt,
                FranchiseId = item.FranchiseId,
                FranchiseTitle = item.FranchiseTitle,
                SeasonNumber = item.SeasonNumber,
                PartNumber = item.PartNumber,
                FranchiseOrder = item.FranchiseOrder,
                SeasonTitle = item.SeasonTitle,
                RelationType = item.RelationType,
                RelatedMediaIds = item.RelatedMediaIds,
                CreatedAt = item.CreatedAt,
                UpdatedAt = item.UpdatedAt,
                Director = item.Director,
                Writers = item.Writers,
                CastMembers = item.CastMembers,
                Trailers = item.Trailers,
                MediaInfo = item.MediaInfo,
                Episodes = EpisodeOrderingService.NormalizeAndSort(migratedEpisodes)
            });
        }

        return result;
    }
}
