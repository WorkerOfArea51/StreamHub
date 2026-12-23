using System;

namespace StreamHub.Windows.Core.Config;

/// <summary>
/// Centralized Cloudflare Edge &amp; Origin Backend Configuration for StreamHub Windows.
/// Mirrors Android's StreamBackendConfig invariants with URL migration and route normalization.
/// </summary>
public static class BackendConfig
{
    public const string DefaultStreamingHost = "stream-proxy.area-51-ancientworkers.workers.dev";
    public const string OriginServ00Host = "midnighthawk.serv00.net";
    public const string LegacyAlwaysdataHost = "streamhub69.alwaysdata.net";

    public static string BaseUrl => $"https://{DefaultStreamingHost}";
    public static string CatalogUrl => $"{BaseUrl}/api/catalog";
    public static string CatalogRefreshUrl => $"{BaseUrl}/api/catalog/refresh";
    public static string CatalogItemUrl => $"{BaseUrl}/api/catalog/item";
    public static string CatalogImportUrl => $"{BaseUrl}/api/catalog/import";
    public static string CatalogVersionUrl => $"{BaseUrl}/api/catalog/version";
    public static string AuthOwnerUrl => $"{BaseUrl}/api/auth/owner";
    public static string AuthUnlockUrl => $"{BaseUrl}/api/auth/unlock";
    public static string BroadcastUrl => $"{BaseUrl}/api/broadcasts";
    public static string VouchersUrl => $"{BaseUrl}/api/vouchers";
    public static string PairCreateUrl => $"{BaseUrl}/api/pair/create";
    public static string PairPollUrl(string token, string secret) =>
        $"{BaseUrl}/api/pair/poll?t={Uri.EscapeDataString(token)}&s={Uri.EscapeDataString(secret)}";
    public static string PairSessionCheckUrl(string deviceId) =>
        $"{BaseUrl}/api/pair/session-check?deviceId={Uri.EscapeDataString(deviceId)}";
    public static string PairSessionsUrl => $"{BaseUrl}/api/pair/sessions";
    public static string PairSessionDeleteUrl(string pcDeviceId) =>
        $"{BaseUrl}/api/pair/sessions/{Uri.EscapeDataString(pcDeviceId)}";
    public static string UserSyncUrl(string syncId) =>
        $"{BaseUrl}/api/sync/{Uri.EscapeDataString(syncId)}";
    public static string SearchTrendingUrl => $"{BaseUrl}/api/search/trending";
    public static string SearchTrackUrl => $"{BaseUrl}/api/search/track";
    public const string AniListGraphQlUrl = "https://graphql.anilist.co";
    public const string TmdbBaseUrl = "https://api.themoviedb.org/3/";
    public static string TmdbProxyBaseUrl => $"{BaseUrl}/api/tmdb/";
    public const string GitHubLatestReleaseApi = "https://api.github.com/repos/WorkerOfArea51/StreamHub/releases/latest";

    /// <summary>
    /// Strict exact-host check for endpoints authorized to receive StreamHub session/admin tokens.
    /// Prevents substring spoofing such as attacker.workers.dev.
    /// </summary>
    public static bool IsAuthHost(string? host) =>
        !string.IsNullOrWhiteSpace(host) &&
        string.Equals(host.Trim(), DefaultStreamingHost, StringComparison.OrdinalIgnoreCase);

    public static bool IsBackendHost(string? urlOrHost)
    {
        if (string.IsNullOrWhiteSpace(urlOrHost)) return false;
        return urlOrHost.Contains("workers.dev", StringComparison.OrdinalIgnoreCase) ||
               urlOrHost.Contains("serv00.net", StringComparison.OrdinalIgnoreCase) ||
               urlOrHost.Contains("alwaysdata.net", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Rewrites legacy alwaysdata/origin URLs to Cloudflare Anycast edge host
    /// and normalizes legacy /stream/ routes to /dl/.
    /// </summary>
    public static string MigrateUrl(string? url, string targetHost = DefaultStreamingHost)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        var migrated = url.Trim();

        if (migrated.Contains("alwaysdata.net", StringComparison.OrdinalIgnoreCase))
        {
            migrated = System.Text.RegularExpressions.Regex.Replace(
                migrated,
                @"(?i)\b[a-z0-9_.-]*alwaysdata\.net\b",
                targetHost);
            if (migrated.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                migrated = "https://" + migrated[7..];
        }

        if (migrated.Contains("serv00.net", StringComparison.OrdinalIgnoreCase) &&
            !targetHost.Contains("serv00.net", StringComparison.OrdinalIgnoreCase))
        {
            migrated = System.Text.RegularExpressions.Regex.Replace(
                migrated,
                @"(?i)\b[a-z0-9_.-]*serv00\.net\b",
                targetHost);
            if (migrated.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                migrated = "https://" + migrated[7..];
        }

        if (IsBackendHost(migrated) && migrated.Contains("/stream/", StringComparison.OrdinalIgnoreCase))
        {
            migrated = System.Text.RegularExpressions.Regex.Replace(migrated, @"(?i)/stream/", "/dl/");
        }

        return migrated;
    }

    /// <summary>
    /// Strips invisible zero-width characters, migrates legacy/origin hosts to Cloudflare edge,
    /// and appends ?stream=1 Mode A pipelining parameter for backend /dl/ playback endpoints.
    /// </summary>
    public static string SanitizePlayableUrl(string? url, bool appendStreamFlag = true)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        var clean = url
            .Replace("\u200B", string.Empty)
            .Replace("\u200C", string.Empty)
            .Replace("\u200D", string.Empty)
            .Replace("\uFEFF", string.Empty)
            .Trim();

        clean = MigrateUrl(clean);
        if (appendStreamFlag && IsBackendHost(clean) &&
            clean.Contains("/dl/", StringComparison.OrdinalIgnoreCase) &&
            !clean.Contains("stream=", StringComparison.OrdinalIgnoreCase))
        {
            clean += clean.Contains('?') ? "&stream=1" : "?stream=1";
        }
        return clean;
    }

    public static string FailoverToOriginUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        return System.Text.RegularExpressions.Regex.Replace(
            url,
            @"(?i)\b" + System.Text.RegularExpressions.Regex.Escape(DefaultStreamingHost) + @"\b",
            OriginServ00Host);
    }
}
