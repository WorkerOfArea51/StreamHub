using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StreamHub.Windows.Core.Models;

public sealed class PairCreateResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("token")] public string Token { get; init; } = string.Empty;
    [JsonPropertyName("pollSecret")] public string PollSecret { get; init; } = string.Empty;
    [JsonPropertyName("shortCode")] public string ShortCode { get; init; } = string.Empty;
    [JsonPropertyName("expiresInSec")] public int ExpiresInSec { get; init; } = 300;
    [JsonPropertyName("qrPayload")] public string QrPayload { get; init; } = string.Empty;
}

public sealed class PairGrant
{
    [JsonPropertyName("unlockType")] public string UnlockType { get; init; } = string.Empty;
    [JsonPropertyName("voucherCode")] public string VoucherCode { get; init; } = string.Empty;
    [JsonPropertyName("expiresAt")] public long ExpiresAt { get; init; }
    [JsonPropertyName("daysRemaining")] public int DaysRemaining { get; init; }
    [JsonPropertyName("isAdmin")] public bool IsAdmin { get; init; }
    [JsonPropertyName("syncId")] public string SyncId { get; init; } = string.Empty;
    [JsonPropertyName("syncToken")] public string SyncToken { get; init; } = string.Empty;
    [JsonPropertyName("adminToken")] public string AdminToken { get; init; } = string.Empty;
}

public sealed class PairPollResponse
{
    [JsonPropertyName("status")] public string Status { get; init; } = "PENDING";
    [JsonPropertyName("grant")] public PairGrant? Grant { get; init; }
    [JsonPropertyName("syncPayload")] public CloudSyncPayload? SyncPayload { get; init; }
    [JsonPropertyName("error")] public string Error { get; init; } = string.Empty;
}

public sealed class LinkedPcSessionDto
{
    [JsonPropertyName("pcDeviceId")] public string PcDeviceId { get; init; } = string.Empty;
    [JsonPropertyName("pcDeviceModel")] public string PcDeviceModel { get; init; } = "Windows PC";
    [JsonPropertyName("unlockType")] public string UnlockType { get; init; } = string.Empty;
    [JsonPropertyName("role")] public string Role { get; init; } = string.Empty;
    [JsonPropertyName("phoneModel")] public string PhoneModel { get; init; } = string.Empty;
    [JsonPropertyName("linkedAt")] public long LinkedAt { get; init; }
    [JsonPropertyName("lastActiveAt")] public long LastActiveAt { get; init; }
}

public sealed class PairSessionsResponse
{
    [JsonPropertyName("ok")] public bool Ok { get; init; }
    [JsonPropertyName("syncId")] public string SyncId { get; init; } = string.Empty;
    [JsonPropertyName("sessions")] public List<LinkedPcSessionDto> Sessions { get; init; } = new();
}

public sealed class SyncedUserProfile
{
    [JsonPropertyName("customName")] public string CustomName { get; init; } = string.Empty;
    [JsonPropertyName("customTagline")] public string CustomTagline { get; init; } = string.Empty;
    [JsonPropertyName("avatarPresetIndex")] public int AvatarPresetIndex { get; init; }
    [JsonPropertyName("memberId")] public string MemberId { get; init; } = string.Empty;
    [JsonPropertyName("avatarUri")] public string AvatarUri { get; init; } = string.Empty;
    [JsonPropertyName("backgroundUri")] public string BackgroundUri { get; init; } = string.Empty;
}

public sealed record PresetAvatarInfo(
    int Index,
    string Name,
    string Category,
    string RingHex,
    string FillHex,
    string Glyph,
    string AssetFileName = "")
{
    public string LocalAssetPath => string.IsNullOrWhiteSpace(AssetFileName)
        ? string.Empty
        : System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Avatars", AssetFileName);

    public Uri? AssetUri => !string.IsNullOrEmpty(LocalAssetPath) && System.IO.File.Exists(LocalAssetPath)
        ? new Uri(LocalAssetPath)
        : null;
}

public sealed class SyncedUserStats
{
    [JsonPropertyName("totalWatchMs")] public long TotalWatchMs { get; init; }
    [JsonPropertyName("animeWatchMs")] public long AnimeWatchMs { get; init; }
    [JsonPropertyName("movieWatchMs")] public long MovieWatchMs { get; init; }
    [JsonPropertyName("seriesWatchMs")] public long SeriesWatchMs { get; init; }
    [JsonPropertyName("streakDays")] public int StreakDays { get; init; }
    [JsonPropertyName("lastWatchDate")] public string LastWatchDate { get; init; } = string.Empty;
}

public sealed class CloudSyncPayload
{
    [JsonPropertyName("sourcePlatform")] public string SourcePlatform { get; init; } = "WINDOWS";
    [JsonPropertyName("profile")] public SyncedUserProfile? Profile { get; init; }
    [JsonPropertyName("userStats")] public SyncedUserStats? UserStats { get; init; }
    [JsonPropertyName("myListIds")] public List<string> MyListIds { get; init; } = new();
    [JsonPropertyName("watchHistory")] public List<PlaybackProgress> WatchHistory { get; init; } = new();
    [JsonPropertyName("recentSearches")] public List<string> RecentSearches { get; init; } = new();
    [JsonPropertyName("profileUpdatedAt")] public long ProfileUpdatedAt { get; init; }
    [JsonPropertyName("myListUpdatedAt")] public long MyListUpdatedAt { get; init; }
    [JsonPropertyName("watchHistoryUpdatedAt")] public long WatchHistoryUpdatedAt { get; init; }
    [JsonPropertyName("recentSearchesUpdatedAt")] public long RecentSearchesUpdatedAt { get; init; }
    [JsonPropertyName("myListClearedAt")] public long MyListClearedAt { get; init; }
    [JsonPropertyName("watchHistoryClearedAt")] public long WatchHistoryClearedAt { get; init; }
    [JsonPropertyName("deletedMyListIds")] public Dictionary<string, long> DeletedMyListIds { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    [JsonPropertyName("deletedHistoryIds")] public Dictionary<string, long> DeletedHistoryIds { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}
