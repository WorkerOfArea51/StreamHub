using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StreamHub.Windows.Core.Models;

public sealed class Episode
{
    [JsonPropertyName("episodeNumber")] public int EpisodeNumber { get; init; } = 1;
    [JsonPropertyName("seasonNumber")] public int SeasonNumber { get; init; } = 1;
    [JsonPropertyName("arcName")] public string ArcName { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("thumbnailUrl")] public string ThumbnailUrl { get; init; } = string.Empty;
    [JsonPropertyName("streamUrl")] public string StreamUrl { get; init; } = string.Empty;
    [JsonPropertyName("mirrorStreamUrl")] public string MirrorStreamUrl { get; init; } = string.Empty;
    [JsonPropertyName("fileId")] public string FileId { get; init; } = string.Empty;
    [JsonPropertyName("durationMs")] public long DurationMs { get; init; }
    [JsonPropertyName("fileName")] public string FileName { get; init; } = string.Empty;
    [JsonPropertyName("fileSize")] public string FileSize { get; init; } = string.Empty;
}

public sealed class MediaInfo
{
    [JsonPropertyName("resolution")] public string Resolution { get; init; } = string.Empty;
    [JsonPropertyName("videoCodec")] public string VideoCodec { get; init; } = string.Empty;
    [JsonPropertyName("bitrate")] public string Bitrate { get; init; } = string.Empty;
    [JsonPropertyName("frameRate")] public string FrameRate { get; init; } = string.Empty;
    [JsonPropertyName("aspectRatio")] public string AspectRatio { get; init; } = string.Empty;
    [JsonPropertyName("fileSize")] public string FileSize { get; init; } = string.Empty;
    [JsonPropertyName("audioTracks")] public List<string> AudioTracks { get; init; } = new();
    [JsonPropertyName("subtitleTracks")] public List<string> SubtitleTracks { get; init; } = new();
    [JsonPropertyName("qualityBadges")] public List<string> QualityBadges { get; init; } = new();
}

public sealed class CastMember
{
    [JsonPropertyName("name")] public string Name { get; init; } = string.Empty;
    [JsonPropertyName("character")] public string Character { get; init; } = string.Empty;
    [JsonPropertyName("profileUrl")] public string ProfileUrl { get; init; } = string.Empty;
}

public sealed class MediaTrailer
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; init; } = string.Empty;
    [JsonPropertyName("type")] public string Type { get; init; } = "Trailer";
    [JsonPropertyName("isOfficial")] public bool IsOfficial { get; init; }
}
