using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core.Models;
using Windows.UI;

namespace StreamHub.Windows.UI.Pages;

public sealed record SpecBadgeModel(string Label, Brush BgBrush, Brush BorderBrush, Brush FgBrush);

public sealed record CastCardModel(
    string Name,
    string Character,
    string? ProfileUrl,
    string Initials,
    Visibility PhotoVisibility,
    Visibility InitialsVisibility);

public sealed record TrailerCardModel(
    string VideoId,
    string Title,
    string TypeLabel,
    string ThumbnailUrl,
    Visibility OfficialVisibility);

public sealed class EpisodeRowViewModel : INotifyPropertyChanged
{
    private Brush _titleBrush;
    private string _metaSubtitle;
    private string _durationTag;
    private Visibility _durationTagVisibility;
    private string? _thumbnailUrl;
    private double _progressRatio;
    private Brush _progressColor;
    private Visibility _progressBarVisibility;
    private bool _isWatched;
    private string _watchedGlyph;
    private Brush _watchedBg;
    private Brush _watchedFg;
    private Brush _borderBrush;
    private string _downloadGlyph;
    private Brush _downloadBg;
    private Brush _downloadColor;
    private string _downloadTooltip;
    private double _downloadProgress;
    private Visibility _downloadRingVisibility;

    public int GlobalIndex { get; }
    public int EpisodeNumber { get; }
    public string DisplayTitle { get; private set; }
    public Brush TitleBrush { get => _titleBrush; private set => SetRef(ref _titleBrush, value, nameof(TitleBrush)); }
    public string MetaSubtitle { get => _metaSubtitle; private set => SetVal(ref _metaSubtitle, value, nameof(MetaSubtitle)); }
    public string DurationTag { get => _durationTag; private set => SetVal(ref _durationTag, value, nameof(DurationTag)); }
    public Visibility DurationTagVisibility { get => _durationTagVisibility; private set => SetVal(ref _durationTagVisibility, value, nameof(DurationTagVisibility)); }
    public string? ThumbnailUrl { get => _thumbnailUrl; private set => SetVal(ref _thumbnailUrl, value, nameof(ThumbnailUrl)); }
    public double ProgressRatio { get => _progressRatio; private set => SetVal(ref _progressRatio, value, nameof(ProgressRatio)); }
    public Brush ProgressColor { get => _progressColor; private set => SetRef(ref _progressColor, value, nameof(ProgressColor)); }
    public Visibility ProgressBarVisibility { get => _progressBarVisibility; private set => SetVal(ref _progressBarVisibility, value, nameof(ProgressBarVisibility)); }
    public bool IsWatched { get => _isWatched; private set => SetVal(ref _isWatched, value, nameof(IsWatched)); }
    public string WatchedGlyph { get => _watchedGlyph; private set => SetVal(ref _watchedGlyph, value, nameof(WatchedGlyph)); }
    public Brush WatchedBg { get => _watchedBg; private set => SetRef(ref _watchedBg, value, nameof(WatchedBg)); }
    public Brush WatchedFg { get => _watchedFg; private set => SetRef(ref _watchedFg, value, nameof(WatchedFg)); }
    public Brush BorderBrush
    {
        get => _borderBrush;
        set => SetRef(ref _borderBrush, value, nameof(BorderBrush));
    }
    public string DownloadGlyph { get => _downloadGlyph; private set => SetVal(ref _downloadGlyph, value, nameof(DownloadGlyph)); }
    public Brush DownloadBg { get => _downloadBg; private set => SetRef(ref _downloadBg, value, nameof(DownloadBg)); }
    public Brush DownloadColor { get => _downloadColor; private set => SetRef(ref _downloadColor, value, nameof(DownloadColor)); }
    public string DownloadTooltip { get => _downloadTooltip; private set => SetVal(ref _downloadTooltip, value, nameof(DownloadTooltip)); }
    public double DownloadProgress { get => _downloadProgress; private set => SetVal(ref _downloadProgress, value, nameof(DownloadProgress)); }
    public Visibility DownloadRingVisibility { get => _downloadRingVisibility; private set => SetVal(ref _downloadRingVisibility, value, nameof(DownloadRingVisibility)); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void SetRef<T>(ref T field, T value, string propName) where T : class?
    {
        if (ReferenceEquals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }

    private void SetVal<T>(ref T field, T value, string propName)
    {
        if (System.Collections.Generic.EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
    }

    public void UpdateFrom(EpisodeRowViewModel src)
    {
        if (!string.Equals(DisplayTitle, src.DisplayTitle, System.StringComparison.Ordinal))
        {
            DisplayTitle = src.DisplayTitle;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTitle)));
        }
        TitleBrush = src.TitleBrush;
        MetaSubtitle = src.MetaSubtitle;
        DurationTag = src.DurationTag;
        DurationTagVisibility = src.DurationTagVisibility;
        ThumbnailUrl = src.ThumbnailUrl;
        ProgressRatio = src.ProgressRatio;
        ProgressColor = src.ProgressColor;
        ProgressBarVisibility = src.ProgressBarVisibility;
        IsWatched = src.IsWatched;
        WatchedGlyph = src.WatchedGlyph;
        WatchedBg = src.WatchedBg;
        WatchedFg = src.WatchedFg;
        BorderBrush = src.BorderBrush;
        DownloadGlyph = src.DownloadGlyph;
        DownloadBg = src.DownloadBg;
        DownloadColor = src.DownloadColor;
        DownloadTooltip = src.DownloadTooltip;
        DownloadProgress = src.DownloadProgress;
        DownloadRingVisibility = src.DownloadRingVisibility;
    }

    public EpisodeRowViewModel(
        int globalIndex,
        int episodeNumber,
        string displayTitle,
        Brush titleBrush,
        string metaSubtitle,
        string durationTag,
        Visibility durationTagVisibility,
        string? thumbnailUrl,
        double progressRatio,
        Brush progressColor,
        Visibility progressBarVisibility,
        bool isWatched,
        string watchedGlyph,
        Brush watchedBg,
        Brush watchedFg,
        Brush borderBrush,
        string downloadGlyph,
        Brush downloadBg,
        Brush downloadColor,
        string downloadTooltip,
        double downloadProgress,
        Visibility downloadRingVisibility)
    {
        GlobalIndex = globalIndex;
        EpisodeNumber = episodeNumber;
        DisplayTitle = displayTitle;
        _titleBrush = titleBrush;
        _metaSubtitle = metaSubtitle;
        _durationTag = durationTag;
        _durationTagVisibility = durationTagVisibility;
        _thumbnailUrl = thumbnailUrl;
        _progressRatio = progressRatio;
        _progressColor = progressColor;
        _progressBarVisibility = progressBarVisibility;
        _isWatched = isWatched;
        _watchedGlyph = watchedGlyph;
        _watchedBg = watchedBg;
        _watchedFg = watchedFg;
        _borderBrush = borderBrush;
        _downloadGlyph = downloadGlyph;
        _downloadBg = downloadBg;
        _downloadColor = downloadColor;
        _downloadTooltip = downloadTooltip;
        _downloadProgress = downloadProgress;
        _downloadRingVisibility = downloadRingVisibility;
    }
}

public sealed record FranchiseRelationChipModel(
    string Label,
    Brush Bg,
    Brush Border,
    Brush Fg);

public sealed record FranchiseCardModel(
    MediaItem Item,
    string Title,
    string? PosterUrl,
    string Badge,
    Visibility BadgeVisibility,
    Brush BadgeBg,
    Brush BadgeFg,
    Brush BadgeBorder,
    IReadOnlyList<FranchiseRelationChipModel> RelationChips,
    Visibility RelationVisibility,
    string YearLabel,
    bool IsCurrent,
    Visibility CurrentVisibility,
    Visibility CompletedVisibility,
    Brush CardBg,
    Brush BorderBrush,
    Thickness CardBorderThickness,
    double ProgressRatio,
    Visibility ProgressVisibility,
    Brush ProgressBrush);

public sealed record ExtendedInfoRowModel(string Label, string Value);

public sealed record RecommendationCardModel(
    MediaItem RawItem,
    MediaItem? CatalogMatch,
    string Title,
    string? PosterUrl,
    string RatingText,
    Visibility RatingVisibility,
    string YearTypeText,
    string AvailabilityLabel,
    Visibility AvailabilityVisibility,
    Brush AvailabilityBg,
    Brush AvailabilityFg);

internal static class DetailsPalette
{
    public static Brush BrushFromArgb(byte a, byte r, byte g, byte b) =>
        new SolidColorBrush(ColorHelper.FromArgb(a, r, g, b));
}
