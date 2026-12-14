using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Config;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Http;

namespace StreamHub.Windows.Data.Api;

/// <summary>
/// Handles Steam-style PC pairing (/api/pair/create, /api/pair/poll) and
/// bidirectional Profile/MyList/History synchronization (/api/sync).
/// </summary>
public sealed class PairingAndSyncClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly HighThroughputHttpClient _http;
    private readonly string _userAgent;
    private readonly string _appVersion;

    public PairingAndSyncClient(HighThroughputHttpClient http, string appVersion = "4.8.458")
    {
        _http = http;
        _appVersion = appVersion;
        _userAgent = $"StreamHub/{appVersion} (Windows; Desktop)";
    }

    private void AttachAuditHeaders(HttpRequestMessage req, string? pcDeviceId = null)
    {
        req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        req.Headers.TryAddWithoutValidation("X-Platform", "WINDOWS");
        req.Headers.TryAddWithoutValidation("X-Device-Name", Environment.MachineName);
        req.Headers.TryAddWithoutValidation("X-App-Version", _appVersion);
        if (!string.IsNullOrWhiteSpace(pcDeviceId))
            req.Headers.TryAddWithoutValidation("X-Device-Id", pcDeviceId);
    }

    public async Task<PairCreateResponse?> CreatePairSessionAsync(
        string pcDeviceId,
        string pcDeviceModel,
        CancellationToken ct = default)
    {
        try
        {
            var json = JsonSerializer.Serialize(new { pcDeviceId, pcDeviceModel });
            using var req = new HttpRequestMessage(HttpMethod.Post, BackendConfig.PairCreateUrl)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            AttachAuditHeaders(req, pcDeviceId);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;

            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PairCreateResponse>(body, JsonOptions);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("PairingClient", $"CreatePairSession failed: {ex.Message}");
            return null;
        }
    }

    public async Task<PairPollResponse?> PollPairSessionAsync(
        string token,
        string pollSecret,
        CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.PairPollUrl(token, pollSecret));
            AttachAuditHeaders(req, Core.Security.WindowsDeviceIdentity.GetHashedDeviceId());

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PairPollResponse>(body, JsonOptions);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("PairingClient", $"PollPairSession failed: {ex.Message}");
            return null;
        }
    }

    public async Task<bool> CheckPairSessionActiveAsync(
        string pcDeviceId,
        string syncToken = "",
        string adminToken = "",
        CancellationToken ct = default,
        Action<string>? onRefreshedSyncToken = null)
    {
        if (string.IsNullOrWhiteSpace(pcDeviceId)) return true;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.PairSessionCheckUrl(pcDeviceId));
            AttachAuditHeaders(req, pcDeviceId);
            if (!string.IsNullOrWhiteSpace(syncToken))
                req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            if (!string.IsNullOrWhiteSpace(adminToken))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == System.Net.HttpStatusCode.Forbidden ||
                res.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                return false;
            }
            if (!res.IsSuccessStatusCode) return true;
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("active", out var activeEl) &&
                activeEl.ValueKind == JsonValueKind.False)
            {
                return false;
            }
            if (doc.RootElement.TryGetProperty("status", out var statusEl) &&
                string.Equals(statusEl.GetString(), "REVOKED", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (doc.RootElement.TryGetProperty("syncToken", out var tokEl) &&
                tokEl.ValueKind == JsonValueKind.String)
            {
                var freshTok = tokEl.GetString();
                if (!string.IsNullOrWhiteSpace(freshTok))
                    onRefreshedSyncToken?.Invoke(freshTok.Trim());
            }
            return true;
        }
        catch
        {
            return true;
        }
    }

    public async Task<PairSessionsResponse?> FetchLinkedSessionsAsync(
        string syncToken = "",
        string adminToken = "",
        CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.PairSessionsUrl);
            AttachAuditHeaders(req, Core.Security.WindowsDeviceIdentity.GetHashedDeviceId());
            if (!string.IsNullOrWhiteSpace(syncToken))
                req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            if (!string.IsNullOrWhiteSpace(adminToken))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<PairSessionsResponse>(body, JsonOptions);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("PairingClient", $"FetchLinkedSessions failed: {ex.Message}");
            return null;
        }
    }

    public async Task<bool> TerminateSessionAsync(
        string targetPcDeviceId,
        string syncToken = "",
        string adminToken = "",
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetPcDeviceId)) return false;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Delete, BackendConfig.PairSessionDeleteUrl(targetPcDeviceId));
            AttachAuditHeaders(req, Core.Security.WindowsDeviceIdentity.GetHashedDeviceId());
            if (!string.IsNullOrWhiteSpace(syncToken))
                req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            if (!string.IsNullOrWhiteSpace(adminToken))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            return res.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("PairingClient", $"TerminateSession failed: {ex.Message}");
            return false;
        }
    }

    public async Task<CloudSyncPayload?> FetchCloudSyncAsync(
        string syncId,
        string pcDeviceId,
        string syncToken = "",
        string adminToken = "",
        CancellationToken ct = default)
    {
        var (_, payload) = await FetchCloudSyncStateAsync(syncId, pcDeviceId, syncToken, adminToken, ct).ConfigureAwait(false);
        return payload;
    }

    public async Task<(bool Reachable, CloudSyncPayload? Payload)> FetchCloudSyncStateAsync(
        string syncId,
        string pcDeviceId,
        string syncToken = "",
        string adminToken = "",
        CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.UserSyncUrl(syncId));
            AttachAuditHeaders(req, pcDeviceId);
            if (!string.IsNullOrWhiteSpace(syncToken))
                req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            if (!string.IsNullOrWhiteSpace(adminToken))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (res.StatusCode == System.Net.HttpStatusCode.Forbidden &&
                (body.Contains("SESSION_REVOKED", StringComparison.OrdinalIgnoreCase) ||
                 body.Contains("DEVICE_BANNED", StringComparison.OrdinalIgnoreCase) ||
                 body.Contains("IP_BANNED", StringComparison.OrdinalIgnoreCase)))
            {
                Core.AppServices.Current?.AccessGate.LockApp();
                return (false, null);
            }
            if (!res.IsSuccessStatusCode) return (false, null);

            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("payload", out var payloadEl) &&
                payloadEl.ValueKind == JsonValueKind.Object)
            {
                return (true, payloadEl.Deserialize<CloudSyncPayload>(JsonOptions));
            }
            return (true, null);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("SyncClient", $"FetchCloudSync failed: {ex.Message}");
            return (false, null);
        }
    }

    public async Task<(bool Ok, bool PermanentReject)> PushCloudSyncAsync(
        string syncId,
        string pcDeviceId,
        CloudSyncPayload payload,
        string syncToken = "",
        string adminToken = "",
        CancellationToken ct = default)
    {
        try
        {
            var bodyJson = JsonSerializer.Serialize(new { payload }, JsonOptions);
            using var req = new HttpRequestMessage(HttpMethod.Put, BackendConfig.UserSyncUrl(syncId))
            {
                Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
            };
            AttachAuditHeaders(req, pcDeviceId);
            if (!string.IsNullOrWhiteSpace(syncToken))
                req.Headers.TryAddWithoutValidation("X-Sync-Token", syncToken);
            if (!string.IsNullOrWhiteSpace(adminToken))
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (res.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (body.Contains("SESSION_REVOKED", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("DEVICE_BANNED", StringComparison.OrdinalIgnoreCase) ||
                    body.Contains("IP_BANNED", StringComparison.OrdinalIgnoreCase))
                {
                    Core.AppServices.Current?.AccessGate.LockApp();
                    return (false, true);
                }
            }
            if (res.StatusCode == System.Net.HttpStatusCode.RequestEntityTooLarge ||
                res.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                SecureLogger.Warn("SyncClient", $"PushCloudSync permanently rejected with HTTP {(int)res.StatusCode}");
                return (false, true);
            }
            return (res.IsSuccessStatusCode, false);
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("SyncClient", $"PushCloudSync failed: {ex.Message}");
            return (false, false);
        }
    }

    public async Task<List<string>> FetchGlobalTrendingSearchesAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, BackendConfig.SearchTrendingUrl);
            req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

            using var res = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return [];

            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("terms", out var termsEl) &&
                termsEl.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in termsEl.EnumerateArray())
                {
                    var term = item.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(term)) list.Add(term);
                }
                return list;
            }
            return [];
        }
        catch (Exception ex)
        {
            SecureLogger.Warn("SyncClient", $"FetchGlobalTrendingSearches failed: {ex.Message}");
            return [];
        }
    }

    public async Task TrackSearchQueryAsync(string query, CancellationToken ct = default)
    {
        var clean = query.Trim();
        if (clean.Length < 2 || clean.Length > 80 || clean.StartsWith('#')) return;
        try
        {
            var bodyJson = JsonSerializer.Serialize(new { query = clean }, JsonOptions);
            using var req = new HttpRequestMessage(HttpMethod.Post, BackendConfig.SearchTrackUrl)
            {
                Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            using var _ = await _http.ApiClient.SendAsync(req, ct).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal analytics ping
        }
    }
}
