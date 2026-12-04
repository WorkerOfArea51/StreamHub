using System;
using System.IO;
using System.Text.Json.Serialization;

namespace StreamHub.Windows.Core.Models;

public enum DownloadItemStatus
{
    Queued,
    Downloading,
    Paused,
    PausedWaitingNetwork,
    Completed,
    Failed
}

public sealed class DownloadedItem
{
    public string MediaId { get; set; } = string.Empty;
    public string MediaTitle { get; set; } = string.Empty;
    public string PosterUrl { get; set; } = string.Empty;
    public int EpisodeIndex { get; set; }
    public int EpisodeNumber { get; set; }
    public string EpisodeTitle { get; set; } = string.Empty;
    public string LocalFilePath { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public long BytesDownloaded { get; set; }
    public long TotalBytes { get; set; }
    public DownloadItemStatus Status { get; set; } = DownloadItemStatus.Queued;
    public long CreatedAtUtcMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long CompletedAtUtcMs { get; set; }
    public string LastError { get; set; } = string.Empty;

    [JsonIgnore]
    public double SpeedBytesPerSec { get; set; }

    [JsonIgnore]
    public bool IsCompleted => Status == DownloadItemStatus.Completed && !string.IsNullOrWhiteSpace(LocalFilePath) && File.Exists(LocalFilePath);

    [JsonIgnore]
    public double ProgressPercent => TotalBytes > 0
        ? Math.Clamp((double)BytesDownloaded / TotalBytes * 100.0, 0.0, 100.0)
        : (Status == DownloadItemStatus.Completed ? 100.0 : 0.0);

    [JsonIgnore]
    public double FileSizeMb => (TotalBytes > 0 ? TotalBytes : BytesDownloaded) / (1024.0 * 1024.0);
}

public sealed record DriveStorageOption(
    string RootPath,
    string DisplayLabel,
    string SuggestedFolder,
    long FreeBytes,
    long TotalBytes)
{
    public string SpaceSummary => $"{FreeBytes / (1024.0 * 1024.0 * 1024.0):F0} GB free";
}
