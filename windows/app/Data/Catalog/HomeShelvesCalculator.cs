using System;
using System.Collections.Generic;
using System.Linq;
using StreamHub.Windows.Core.Models;

namespace StreamHub.Windows.Data.Catalog;

public enum CatalogSortOrder
{
    NewestFirst,
    OldestFirst,
    HighestRated,
    LowestRated,
    ReleaseYear,
    OldestRelease,
    Alphabetical,
    ReverseAlphabetical
}

public sealed record CategoryShelf(string Key, string Title, List<MediaItem> Items, int NewestIndex);

public sealed record ContinueWatchingEntry(
    MediaItem Item,
    PlaybackProgress Progress,
    double Fraction,
    string Subtitle,
    string RemainingLabel,
    string EpisodeTitle,
    int TotalEpisodes);

public sealed record HomeShelvesSnapshot(
    IReadOnlyList<MediaItem> FilteredCatalog,
    IReadOnlyList<MediaItem> FeaturedItems,
    IReadOnlyList<ContinueWatchingEntry> ContinueWatching,
    IReadOnlyList<MediaItem> TrendingItems,
    IReadOnlyList<MediaItem> RecentlyAdded,
    (string Title, IReadOnlyList<MediaItem> Items)? BecauseYouWatched,
    IReadOnlyList<CategoryShelf> CategoryShelves,
    IReadOnlyList<(string Title, IReadOnlyList<MediaItem> Items)> MicroGenres);

/// <summary>
/// Port of Android's HomeShelvesCalculator.kt: partitions the Cloudflare catalog into Hero Carousel,
/// Continue Watching, Trending, Recently Added, Because You Watched, Ranked Categories, and Micro-Genres.
/// </summary>
public static class HomeShelvesCalculator
{
    public static HomeShelvesSnapshot Compute(
        IReadOnlyList<MediaItem> catalog,
        IReadOnlyList<PlaybackProgress> historyRecent,
        string categoryFilter,
        CatalogSortOrder sortOrder)
    {
        var sorted = SortCatalog(catalog, sortOrder);
        var filtered = categoryFilter.Equals("ALL", StringComparison.OrdinalIgnoreCase)
            ? sorted
            : sorted.Where(i => i.MatchesCategory(categoryFilter)).ToList();

        var featured = CalculateFeatured(filtered);
        var continueWatching = CalculateContinueWatching(catalog, historyRecent, categoryFilter);
        var (trending, categoryShelves) = CalculateTrendingAndCategories(filtered);
        var recentlyAdded = CalculateRecentlyAdded(filtered);
        var becauseYouWatched = CalculateBecauseYouWatched(catalog, historyRecent, filtered);
        var microGenres = CalculateMicroGenres(filtered);

        return new HomeShelvesSnapshot(
            filtered,
            featured,
            continueWatching,
            trending,
            recentlyAdded,
            becauseYouWatched,
            categoryShelves,
            microGenres);
    }

    public static List<MediaItem> SortCatalog(IReadOnlyList<MediaItem> catalog, CatalogSortOrder order) => order switch
    {
        CatalogSortOrder.OldestFirst => catalog
            .OrderBy(i => i.CreatedAt > 0 ? i.CreatedAt : long.MaxValue)
            .ThenBy(i => int.TryParse(i.ReleaseYear, out var y) ? y : 9999)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList(),
        CatalogSortOrder.HighestRated => catalog
            .OrderByDescending(i => ParseRating(i.Rating))
            .ThenByDescending(i => i.CreatedAt)
            .ToList(),
        CatalogSortOrder.LowestRated => catalog
            .OrderBy(i => ParseRating(i.Rating) <= 0 ? 999.0 : ParseRating(i.Rating))
            .ThenBy(i => i.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList(),
        CatalogSortOrder.ReleaseYear => catalog
            .OrderByDescending(i => int.TryParse(i.ReleaseYear, out var y) ? y : 0)
            .ThenByDescending(i => ParseRating(i.Rating))
            .ToList(),
        CatalogSortOrder.OldestRelease => catalog
            .OrderBy(i => int.TryParse(i.ReleaseYear, out var y) && y > 0 ? y : 9999)
            .ThenBy(i => i.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList(),
        CatalogSortOrder.Alphabetical => catalog
            .OrderBy(i => i.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList(),
        CatalogSortOrder.ReverseAlphabetical => catalog
            .OrderByDescending(i => i.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToList(),
        _ => catalog
            .OrderByDescending(i => i.CreatedAt)
            .ThenByDescending(i => int.TryParse(i.ReleaseYear, out var y) ? y : 0)
            .ThenByDescending(i => i.Id, StringComparer.Ordinal)
            .ToList()
    };

    private static List<MediaItem> CalculateFeatured(List<MediaItem> filtered)
    {
        var explicitFeatured = filtered.Where(i => i.IsFeatured).ToList();
        var pool = explicitFeatured.Count > 0 ? explicitFeatured : filtered;
        return pool
            .OrderByDescending(i => Math.Max(i.UpdatedAt, i.CreatedAt))
            .ThenByDescending(i => i.CreatedAt)
            .ThenByDescending(i => i.Id, StringComparer.Ordinal)
            .Take(5)
            .ToList();
    }

    private static List<ContinueWatchingEntry> CalculateContinueWatching(
        IReadOnlyList<MediaItem> catalog,
        IReadOnlyList<PlaybackProgress> historyRecent,
        string categoryFilter)
    {
        var byId = catalog
            .Where(i => !string.IsNullOrWhiteSpace(i.Id))
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var list = new List<ContinueWatchingEntry>();

        foreach (var p in historyRecent)
        {
            if (!byId.TryGetValue(p.MediaId, out var media)) continue;
            if (!media.MatchesCategory(categoryFilter)) continue;

            var isMovie = media.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) || media.Episodes.Count <= 1;
            var completed = Data.User.WatchHistoryService.IsMediaCompleted(p, isMovie ? 1 : media.Episodes.Count);
            if (completed) continue;

            var fraction = p.DurationMs > 0 ? Math.Clamp((double)p.PositionMs / p.DurationMs, 0.03, 0.98) : 0.08;
            var remMs = Math.Max(0, p.DurationMs - p.PositionMs);
            var remMin = (int)Math.Ceiling(remMs / 60_000.0);
            var remLabel = p.DurationMs > 0 ? $"{remMin}m left" : "Resume";
            var sub = media.Episodes.Count > 1 ? $"S{Math.Max(1, p.SeasonNumber)} · EP {Math.Max(1, p.EpisodeNumber)}" : FranchiseService.GetPosterBadge(media);
            var matchedEp = EpisodeOrderingService.NormalizeAndSort(media.Episodes)
                .FirstOrDefault(ep => (!string.IsNullOrWhiteSpace(p.EpisodeTitle) && ep.Title.Equals(p.EpisodeTitle, StringComparison.OrdinalIgnoreCase)) ||
                                      ep.EpisodeNumber == p.EpisodeNumber);
            var epTitle = !string.IsNullOrWhiteSpace(p.EpisodeTitle) ? p.EpisodeTitle : (matchedEp?.Title ?? string.Empty);

            list.Add(new ContinueWatchingEntry(media, p, fraction, sub, remLabel, epTitle, media.Episodes.Count));
        }

        return list.Take(12).ToList();
    }

    private static List<MediaItem> CalculateRecentlyAdded(List<MediaItem> filtered)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var cutoff = now - (3L * 24L * 60L * 60L * 1000L);
        return filtered.Where(i => i.CreatedAt >= cutoff && i.CreatedAt <= now + 3_600_000L).Take(20).ToList();
    }

    private static (string Title, IReadOnlyList<MediaItem> Items)? CalculateBecauseYouWatched(
        IReadOnlyList<MediaItem> catalog,
        IReadOnlyList<PlaybackProgress> historyRecent,
        List<MediaItem> filtered)
    {
        var last = historyRecent.FirstOrDefault();
        if (last is null) return null;
        var source = catalog.FirstOrDefault(i => i.Id.Equals(last.MediaId, StringComparison.OrdinalIgnoreCase));
        if (source is null) return null;

        var sourceGenres = source.Genres
            .Select(g => g.Trim().ToLowerInvariant())
            .Where(g => !string.IsNullOrWhiteSpace(g))
            .ToHashSet();

        var scored = new List<(MediaItem Item, int Score)>();
        foreach (var cand in filtered)
        {
            if (cand.Id.Equals(source.Id, StringComparison.OrdinalIgnoreCase)) continue;
            int score = 0;
            if (!string.IsNullOrWhiteSpace(cand.FranchiseId) && cand.FranchiseId.Equals(source.FranchiseId, StringComparison.OrdinalIgnoreCase))
                score += 4;
            if (cand.MatchesCategory(source.Category))
                score += 2;
            score += cand.Genres.Count(g => sourceGenres.Contains(g.Trim().ToLowerInvariant())) * 2;
            if (!string.IsNullOrWhiteSpace(cand.Studio) && cand.Studio.Equals(source.Studio, StringComparison.OrdinalIgnoreCase))
                score += 1;
            if (ParseRating(cand.Rating) >= 7.5)
                score += 1;

            if (score >= 2) scored.Add((cand, score));
        }

        if (scored.Count < 2) return null;
        var recs = scored
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => ParseRating(x.Item.Rating))
            .Select(x => x.Item)
            .Take(16)
            .ToList();

        return ($"💡 Because You Watched {source.Title}", recs);
    }

    private static (List<MediaItem> Trending, List<CategoryShelf> Shelves) CalculateTrendingAndCategories(List<MediaItem> filtered)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var trending = new List<MediaItem>();
        var movies = new List<MediaItem>();
        var anime = new List<MediaItem>();
        var series = new List<MediaItem>();
        int firstMovie = int.MaxValue, firstAnime = int.MaxValue, firstSeries = int.MaxValue;

        for (int idx = 0; idx < filtered.Count; idx++)
        {
            var item = filtered[idx];
            if (item.IsActivelyTrending(now)) trending.Add(item);

            if (item.MatchesCategory("ANIME"))
            {
                anime.Add(item);
                if (firstAnime == int.MaxValue) firstAnime = idx;
            }
            else if (item.MatchesCategory("MOVIE"))
            {
                movies.Add(item);
                if (firstMovie == int.MaxValue) firstMovie = idx;
            }
            else if (item.MatchesCategory("SERIES"))
            {
                series.Add(item);
                if (firstSeries == int.MaxValue) firstSeries = idx;
            }
        }

        trending = trending
            .OrderByDescending(i => i.TrendingAt > 0 ? i.TrendingAt : (i.UpdatedAt > 0 ? i.UpdatedAt : i.CreatedAt))
            .ThenByDescending(i => ParseRating(i.Rating))
            .Take(20)
            .ToList();

        var shelves = new List<CategoryShelf>();
        if (movies.Count > 0) shelves.Add(new CategoryShelf("MOVIES", "🎬 Blockbuster Movies", movies.Take(24).ToList(), firstMovie));
        if (anime.Count > 0) shelves.Add(new CategoryShelf("ANIME", "🌸 Top Rated Anime", anime.Take(24).ToList(), firstAnime));
        if (series.Count > 0) shelves.Add(new CategoryShelf("SERIES", "📺 Popular Web Series", series.Take(24).ToList(), firstSeries));
        shelves.Sort((a, b) => a.NewestIndex.CompareTo(b.NewestIndex));

        return (trending, shelves);
    }

    private static List<(string Title, IReadOnlyList<MediaItem> Items)> CalculateMicroGenres(List<MediaItem> filtered)
    {
        var result = new List<(string, IReadOnlyList<MediaItem>)>();

        var acclaimed = filtered
            .Where(i => ParseRating(i.Rating) >= 8.0)
            .OrderByDescending(i => ParseRating(i.Rating))
            .Take(20)
            .ToList();
        if (acclaimed.Count >= 2)
            result.Add(("⭐ Critically Acclaimed (8.0+)", acclaimed));

        void AddGenre(string title, params string[] keywords)
        {
            var matches = filtered.Where(item =>
            {
                var text = string.Join(" ", item.Genres) + " " + item.Category + " " + item.Description;
                return keywords.Any(k => text.Contains(k, StringComparison.OrdinalIgnoreCase));
            }).Take(20).ToList();

            if (matches.Count >= 2) result.Add((title, matches));
        }

        AddGenre("💥 Action & High Stakes", "action", "adventure", "martial arts", "military");
        AddGenre("🔮 Fantasy & Supernatural", "fantasy", "supernatural", "magic", "isekai", "mythology");
        AddGenre("🕵️ Mystery & Thrillers", "mystery", "thriller", "psychological", "crime", "detective", "suspense");
        AddGenre("💖 Romance & Drama", "romance", "drama", "school", "slice of life");
        AddGenre("🚀 Sci-Fi & Cyberpunk", "sci-fi", "science fiction", "mecha", "space", "cyberpunk");
        AddGenre("😂 Comedy & Satire", "comedy", "parody", "funny");

        return result;
    }

    public static double ParseRating(string rating) =>
        double.TryParse(rating, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0.0;
}
