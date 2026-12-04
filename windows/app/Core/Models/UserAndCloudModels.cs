using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StreamHub.Windows.Core.Models;

public sealed class PlaybackProgress
{
    [JsonPropertyName("mediaId")] public string MediaId { get; init; } = string.Empty;
    [JsonPropertyName("episodeNumber")] public int EpisodeNumber { get; init; } = 1;
    [JsonPropertyName("positionMs")] public long PositionMs { get; init; }
    [JsonPropertyName("durationMs")] public long DurationMs { get; init; }
    [JsonPropertyName("lastUpdated")] public long LastUpdated { get; init; }
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("posterUrl")] public string PosterUrl { get; init; } = string.Empty;
    [JsonPropertyName("backdropUrl")] public string BackdropUrl { get; init; } = string.Empty;
    [JsonPropertyName("mediaType")] public string MediaType { get; init; } = string.Empty;
    [JsonPropertyName("episodeTitle")] public string EpisodeTitle { get; init; } = string.Empty;
    [JsonPropertyName("seasonNumber")] public int SeasonNumber { get; init; } = 1;
    [JsonPropertyName("isCompleted")] public bool IsCompleted { get; init; }
    [JsonPropertyName("completedEpisodeIndices")] public HashSet<int> CompletedEpisodeIndices { get; init; } = new();
}

public sealed class VipVoucher
{
    public const string StatusAvailable = "AVAILABLE";
    public const string StatusActive = "ACTIVE";
    public const string StatusExpired = "EXPIRED";

    [JsonPropertyName("code")] public string Code { get; init; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; init; } = string.Empty;
    [JsonPropertyName("status")] public string Status { get; init; } = StatusAvailable;
    [JsonPropertyName("createdAt")] public long CreatedAt { get; init; }
    [JsonPropertyName("activatedAt")] public long ActivatedAt { get; init; }
    [JsonPropertyName("expiresAt")] public long ExpiresAt { get; init; }
    [JsonPropertyName("durationDays")] public int DurationDays { get; init; } = 30;
    [JsonPropertyName("boundDeviceId")] public string BoundDeviceId { get; init; } = string.Empty;
    [JsonPropertyName("deviceModel")] public string DeviceModel { get; init; } = string.Empty;

    [JsonIgnore]
    public bool IsExpired =>
        Status == StatusExpired || (ExpiresAt > 0 && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() > ExpiresAt);

    [JsonIgnore]
    public int RemainingDays
    {
        get
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (ExpiresAt <= now) return 0;
            return Math.Max(1, (int)((ExpiresAt - now) / (1000L * 60 * 60 * 24L)));
        }
    }
}

public abstract record VoucherVerificationResult
{
    public sealed record Success(int DaysRemaining, bool IsReactivation, bool IsPermanent = false, string SyncToken = "", long ExpiresAtMs = 0L) : VoucherVerificationResult;
    public sealed record InvalidCode : VoucherVerificationResult;
    public sealed record Expired : VoucherVerificationResult;
    public sealed record BoundToAnotherDevice : VoucherVerificationResult;
    public sealed record Error(string Message) : VoucherVerificationResult;
}

public abstract record VoucherStatusCheck
{
    public sealed record Active(VipVoucher Voucher, string SyncToken = "") : VoucherStatusCheck;
    public sealed record Revoked : VoucherStatusCheck;
    public sealed record VerificationFailed(string Reason) : VoucherStatusCheck;
}

public sealed class BroadcastPayload
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("message")] public string Message { get; init; } = string.Empty;
    [JsonPropertyName("timestamp")] public long Timestamp { get; init; }
    [JsonPropertyName("expiresAt")] public long ExpiresAt { get; init; }
    [JsonPropertyName("sender")] public string Sender { get; init; } = "Owner Admin";
    [JsonPropertyName("category")] public string Category { get; init; } = "INFO";
    [JsonPropertyName("actionType")] public string ActionType { get; init; } = "NONE";
    [JsonPropertyName("actionTarget")] public string ActionTarget { get; init; } = string.Empty;
    [JsonPropertyName("actionLabel")] public string ActionLabel { get; init; } = string.Empty;
}
