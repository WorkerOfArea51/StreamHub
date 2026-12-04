using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StreamHub.Windows.Core.Models;

/// <summary>
/// Domain model representing a single media entry (movie, anime, or web series).
/// JSON schema strictly matches the Cloudflare Edge KV/D1 and Android MediaModel contract.
/// </summary>
public sealed class MediaItem
{
    public const long TrendingLifespanMs = 7L * 24L * 60L * 60L * 1000L;

    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("type")] public string Type { get; init; } = "MOVIE";
    [JsonPropertyName("category")] public string Category { get; init; } = "MOVIE";
    [JsonPropertyName("genres")] public List<string> Genres { get; init; } = new();
    [JsonPropertyName("rating")] public string Rating { get; init; } = string.Empty;
    [JsonPropertyName("releaseYear")] public string ReleaseYear { get; init; } = string.Empty;
    [JsonPropertyName("maturityRating")] public string MaturityRating { get; init; } = string.Empty;
    [JsonPropertyName("studio")] public string Studio { get; init; } = string.Empty;
    [JsonPropertyName("trailerId")] public string TrailerId { get; init; } = string.Empty;
    [JsonPropertyName("anilistId")] public string AnilistId { get; init; } = string.Empty;
    [JsonPropertyName("tmdbId")] public string TmdbId { get; init; } = string.Empty;
    [JsonPropertyName("synonyms")] public string Synonyms { get; init; } = string.Empty;
    [JsonPropertyName("totalEpisodes")] public string TotalEpisodes { get; init; } = string.Empty;
    [JsonPropertyName("status")] public string Status { get; init; } = string.Empty;
    [JsonPropertyName("aired")] public string Aired { get; init; } = string.Empty;
    [JsonPropertyName("premiered")] public string Premiered { get; init; } = string.Empty;
    [JsonPropertyName("producers")] public string Producers { get; init; } = string.Empty;
    [JsonPropertyName("source")] public string Source { get; init; } = string.Empty;
    [JsonPropertyName("duration")] public string Duration { get; init; } = string.Empty;
    [JsonPropertyName("castList")] public List<string> CastList { get; init; } = new();
    [JsonPropertyName("posterUrl")] public string PosterUrl { get; init; } = string.Empty;
    [JsonPropertyName("bannerUrl")] public string BannerUrl { get; init; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; init; } = string.Empty;
    [JsonPropertyName("isFeatured")] public bool IsFeatured { get; init; }
    [JsonPropertyName("isTrending")] public bool IsTrending { get; init; }
    [JsonPropertyName("trendingAt")] public long TrendingAt { get; init; }
    [JsonPropertyName("franchiseId")] public string FranchiseId { get; init; } = string.Empty;
    [JsonPropertyName("franchiseTitle")] public string FranchiseTitle { get; init; } = string.Empty;
    [JsonPropertyName("seasonNumber")] public int SeasonNumber { get; init; } = 1;
    [JsonPropertyName("partNumber")] public int PartNumber { get; init; }
    [JsonPropertyName("franchiseOrder")] public double FranchiseOrder { get; init; }
    [JsonPropertyName("seasonTitle")] public string SeasonTitle { get; init; } = string.Empty;
    [JsonPropertyName("relationType")] public string RelationType { get; init; } = string.Empty;
    [JsonPropertyName("relatedMediaIds")] public List<string> RelatedMediaIds { get; init; } = new();
    [JsonPropertyName("createdAt")] public long CreatedAt { get; init; }
    [JsonPropertyName("updatedAt")] public long UpdatedAt { get; init; }
    [JsonPropertyName("director")] public string Director { get; init; } = string.Empty;
    [JsonPropertyName("writers")] public string Writers { get; init; } = string.Empty;
    [JsonPropertyName("castMembers")] public List<CastMember> CastMembers { get; init; } = new();
    [JsonPropertyName("trailers")] public List<MediaTrailer> Trailers { get; init; } = new();
    [JsonPropertyName("mediaInfo")] public MediaInfo MediaInfo { get; init; } = new();
    [JsonPropertyName("episodes")] public List<Episode> Episodes { get; init; } = new();

    public bool MatchesCategory(string targetCategory)
    {
        return targetCategory.ToUpperInvariant() switch
        {
            "ALL" => true,
            "ANIME" => Category.Equals("ANIME", StringComparison.OrdinalIgnoreCase),
            "MOVIE" or "MOVIES" => Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
                                   Category.Equals("MOVIES", StringComparison.OrdinalIgnoreCase),
            "SERIES" or "WEB_SERIES" => Category.Equals("SERIES", StringComparison.OrdinalIgnoreCase) ||
                                        Category.Equals("WEB_SERIES", StringComparison.OrdinalIgnoreCase),
            _ => Category.Equals(targetCategory, StringComparison.OrdinalIgnoreCase)
        };
    }

    public bool IsActivelyTrending(long? nowMs = null)
    {
        if (!IsTrending) return false;
        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var effectiveTime = TrendingAt > 0 ? TrendingAt : (UpdatedAt > 0 ? UpdatedAt : CreatedAt);
        if (effectiveTime == 0) return true;
        var ageMs = now - effectiveTime;
        return ageMs >= -3_600_000L && ageMs <= TrendingLifespanMs;
    }
}
