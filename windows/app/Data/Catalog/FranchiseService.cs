using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using StreamHub.Windows.Core.Models;

namespace StreamHub.Windows.Data.Catalog;

public sealed record SeasonArcOption(
    string Id,
    string Title,
    string Subtitle,
    string ShortLabel,
    string Badge,
    int EpisodeCount,
    bool IsExternalMedia,
    MediaItem? TargetMediaItem,
    int InternalSeasonNumber,
    string InternalArcName,
    bool IsCurrent);

/// <summary>
/// Single source of truth for franchise grouping, chronological scoring, and poster badges.
/// Strictly enforces GEMINI.md zero timeline-to-badge conflation (franchiseOrder never prints on badges).
/// </summary>
public static partial class FranchiseService
{
    [GeneratedRegex(@"(?i)\bMovie\s*0*(\d+)\b")]
    private static partial Regex MovieNumberRegex();

    [GeneratedRegex(@"(?i)\bSeason\s*0*(\d+)\b")]
    private static partial Regex SeasonNumberRegex();

    [GeneratedRegex(@"(?i)\bS0*(\d+)\b")]
    private static partial Regex ShortSeasonRegex();

    public static bool IsMovieItem(MediaItem item)
    {
        var typeUpper = item.Type.Trim().ToUpperInvariant();
        var catUpper = item.Category.Trim().ToUpperInvariant();
        var relUpper = item.RelationType.Trim().ToUpperInvariant();
        var titleUpper = item.Title.Trim().ToUpperInvariant();

        if (typeUpper == "SERIES" || catUpper == "SERIES" || catUpper == "WEB_SERIES") return false;
        if (catUpper == "MOVIE" || catUpper == "MOVIES" || relUpper.Contains("MOVIE")) return true;
        if (titleUpper.Contains("SEASON ") || titleUpper.EndsWith(" SEASON") || titleUpper.Contains(" S1") || titleUpper.Contains(" S2")) return false;
        return typeUpper == "MOVIE";
    }

    public static int GetEffectiveSeasonNumber(MediaItem item)
    {
        if (item.PartNumber > 0 && item.SeasonNumber > 0) return item.SeasonNumber;
        if (item.SeasonNumber > 1) return item.SeasonNumber;

        var relUpper = item.RelationType.Trim().ToUpperInvariant();
        bool isNonSeason = IsMovieItem(item) ||
                           relUpper.Contains("EXTRA") ||
                           relUpper.Contains("SPECIAL") ||
                           relUpper.Contains("OVA") ||
                           relUpper.Contains("ONA") ||
                           relUpper.Contains("ENCORE") ||
                           relUpper.Contains("EXTENDED") ||
                           relUpper.Contains("DIRECTOR") ||
                           relUpper.Contains("REMASTER");

        if (isNonSeason && item.SeasonNumber == 0) return 0;

        int detected = DetectSeasonNumber(item.Title);
        if (detected > 1) return detected;
        return item.SeasonNumber;
    }

    private static int DetectSeasonNumber(string title)
    {
        var m1 = SeasonNumberRegex().Match(title);
        if (m1.Success && int.TryParse(m1.Groups[1].Value, out var s1)) return s1;
        var m2 = ShortSeasonRegex().Match(title);
        if (m2.Success && int.TryParse(m2.Groups[1].Value, out var s2)) return s2;
        return 1;
    }

    public static string GetSeasonCardSubtitle(MediaItem item, bool includeDuration = false)
    {
        int sNum = GetEffectiveSeasonNumber(item);
        int pNum = item.PartNumber;
        var relUpper = item.RelationType.Trim().ToUpperInvariant();
        bool isMovie = IsMovieItem(item);
        var parts = new List<string>();

        if (!isMovie && sNum > 0)
        {
            parts.Add(pNum > 0 ? $"Season {sNum} Pt {pNum}" : $"Season {sNum}");
            if (!string.IsNullOrWhiteSpace(item.ReleaseYear))
                parts.Add(item.ReleaseYear.Trim());

            if (!string.IsNullOrWhiteSpace(item.TotalEpisodes))
            {
                var epText = item.TotalEpisodes.Trim();
                parts.Add(epText.EndsWith("Eps", StringComparison.OrdinalIgnoreCase) || epText.EndsWith("Episodes", StringComparison.OrdinalIgnoreCase)
                    ? epText
                    : $"{epText} Episodes");
            }
            else if (item.Episodes.Count > 0)
            {
                parts.Add($"{item.Episodes.Count} Episodes");
            }
        }
        else if (isMovie)
        {
            if (sNum > 0 && pNum > 0) parts.Add($"Movie {sNum} Pt {pNum}");
            else if (sNum > 0) parts.Add($"Movie {sNum}");
            else if (pNum > 0) parts.Add($"Part {pNum}");
            else if (relUpper.Contains("ENCORE")) parts.Add("Encore Cut");
            else if (relUpper.Contains("EXTENDED")) parts.Add("Extended Cut");
            else if (relUpper.Contains("DIRECTOR")) parts.Add("Director's Cut");
            else if (relUpper.Contains("REMASTER")) parts.Add("Remaster");

            if (!string.IsNullOrWhiteSpace(item.ReleaseYear))
                parts.Add(item.ReleaseYear.Trim());

            if (includeDuration && !string.IsNullOrWhiteSpace(item.Duration))
            {
                var dur = item.Duration.Trim();
                parts.Add(dur.EndsWith("min", StringComparison.OrdinalIgnoreCase) || dur.EndsWith("m", StringComparison.OrdinalIgnoreCase) ? dur : $"{dur}m");
            }
        }
        else
        {
            if (relUpper.Contains("EXTRA")) parts.Add(pNum > 1 ? $"Extras Pt {pNum}" : "Extras");
            else if (relUpper.Contains("OVA")) parts.Add(pNum > 1 ? $"OVA Pt {pNum}" : "OVA");
            else if (relUpper.Contains("ONA")) parts.Add(pNum > 1 ? $"ONA Pt {pNum}" : "ONA");
            else if (relUpper.Contains("SPECIAL")) parts.Add(pNum > 1 ? $"SPECIAL Pt {pNum}" : "SPECIAL");
            else if (!string.IsNullOrWhiteSpace(item.Category) && !item.Category.Equals("ANIME", StringComparison.OrdinalIgnoreCase))
                parts.Add(item.Category.Trim());

            if (!string.IsNullOrWhiteSpace(item.ReleaseYear))
                parts.Add(item.ReleaseYear.Trim());

            if (!string.IsNullOrWhiteSpace(item.TotalEpisodes))
            {
                var epText = item.TotalEpisodes.Trim();
                parts.Add(epText.EndsWith("Eps", StringComparison.OrdinalIgnoreCase) || epText.EndsWith("Episodes", StringComparison.OrdinalIgnoreCase)
                    ? epText
                    : $"{epText} Episodes");
            }
            else if (item.Episodes.Count > 0)
            {
                parts.Add($"{item.Episodes.Count} Episodes");
            }
        }

        return string.Join(" • ", parts);
    }

    public static string GetPosterBadge(MediaItem item)
    {
        var isMovie = IsMovieItem(item);
        var rel = item.RelationType.Trim().ToUpperInvariant();

        if (isMovie)
        {
            if (rel.Contains("ENCORE")) return "ENCORE";
            if (rel.Contains("EXTENDED")) return "EXTENDED";
            if (rel.Contains("DIRECTOR")) return "DIRECTOR";
            if (rel.Contains("REMASTER")) return "REMASTER";

            if (rel.Contains("EXTRA")) return "EXTRA";
            if (rel.Contains("OVA")) return "OVA";
            if (rel.Contains("ONA")) return "ONA";
            if (rel.Contains("SPECIAL")) return "SPECIAL";

            var m = ExtractMovieNumber(item);
            var p = item.PartNumber > 0 ? item.PartNumber : 0;

            if (m > 0 && p > 0) return $"M{m} P{p}";
            if (m > 0) return $"M{m}";
            if (p > 0) return $"Pt {p}";
            return "MOVIE";
        }

        var s = GetEffectiveSeasonNumber(item);
        if (s <= 0)
        {
            if (rel.Contains("OVA")) return "OVA";
            if (rel.Contains("ONA")) return "ONA";
            if (rel.Contains("EXTRA")) return "EXTRA";
            if (rel.Contains("SPECIAL")) return "SPECIAL";
            return item.Category.Equals("ANIME", StringComparison.OrdinalIgnoreCase) ? "SPECIAL" : "SERIES";
        }

        if (item.PartNumber > 0) return $"S{s} P{item.PartNumber}";
        return $"S{s}";
    }

    public static double GetChronologicalScore(MediaItem item)
    {
        if (item.FranchiseOrder > 0) return item.FranchiseOrder * 100_000_000.0;
        var baseSeason = Math.Max(0, item.SeasonNumber) * 1000.0;
        var partOffset = Math.Max(0, item.PartNumber);
        return baseSeason + partOffset;
    }

    public static List<MediaItem> GetFranchiseItems(MediaItem current, IEnumerable<MediaItem> catalog)
    {
        var slug = !string.IsNullOrWhiteSpace(current.FranchiseId)
            ? current.FranchiseId.Trim().ToLowerInvariant().Replace(' ', '-')
            : current.Title.Trim().ToLowerInvariant();

        var matches = catalog.Where(c =>
            (!string.IsNullOrWhiteSpace(c.FranchiseId) &&
             c.FranchiseId.Trim().ToLowerInvariant().Replace(' ', '-') == slug) ||
            c.RelatedMediaIds.Contains(current.Id) ||
            current.RelatedMediaIds.Contains(c.Id)).ToList();

        if (!matches.Any(m => string.Equals(m.Id, current.Id, StringComparison.OrdinalIgnoreCase)))
            matches.Add(current);

        return matches
            .GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(GetChronologicalScore)
            .ThenBy(i => int.TryParse(i.ReleaseYear, out var y) ? y : 9999)
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static List<SeasonArcOption> BuildSeasonOptions(MediaItem currentItem, IEnumerable<MediaItem> catalog)
    {
        var franchiseList = GetFranchiseItems(currentItem, catalog);
        var options = new List<SeasonArcOption>();
        foreach (var fItem in franchiseList)
        {
            bool isThis = fItem.Id.Equals(currentItem.Id, StringComparison.OrdinalIgnoreCase);
            bool isMovie = fItem.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase);
            int sNum = fItem.SeasonNumber;
            int pNum = fItem.PartNumber;
            int epCount = fItem.Episodes.Count > 0
                ? fItem.Episodes.Count
                : (int.TryParse(new string(fItem.TotalEpisodes.Where(char.IsDigit).ToArray()), out var n) ? n : 0);

            var relUpper = fItem.RelationType.Trim().ToUpperInvariant();
            string badge = GetPosterBadge(fItem);
            string shortLabel = relUpper switch
            {
                var r when r.Contains("ENCORE") => "Encore Cut",
                var r when r.Contains("EXTENDED") => "Extended Cut",
                var r when r.Contains("DIRECTOR") => "Director's Cut",
                var r when r.Contains("REMASTER") => "Remaster",
                var r when r.Contains("EXTRA") => "Extras",
                var r when r.Contains("OVA") && sNum == 0 => "OVA",
                var r when r.Contains("ONA") && sNum == 0 => "ONA",
                var r when r.Contains("SPECIAL") && sNum == 0 => "SPECIAL",
                _ when isMovie && sNum > 0 && pNum > 0 => $"Movie {sNum} Pt {pNum}",
                _ when isMovie && sNum > 0 => $"Movie {sNum}",
                _ when isMovie && pNum > 0 => $"Part {pNum}",
                _ when isMovie => "Movie",
                _ when sNum > 0 && pNum > 0 => $"Season {sNum} Pt {pNum}",
                _ when sNum > 0 => $"Season {sNum}",
                _ => badge
            };

            var sub = (!string.IsNullOrWhiteSpace(fItem.ReleaseYear) ? $"{fItem.ReleaseYear} · " : string.Empty) +
                      (epCount > 0 ? $"{epCount} Episodes" : "Episodes Pending");

            if (options.All(o => !o.Id.Equals(fItem.Id, StringComparison.OrdinalIgnoreCase)))
            {
                options.Add(new SeasonArcOption(
                    fItem.Id,
                    fItem.Title,
                    sub,
                    shortLabel,
                    badge,
                    epCount,
                    !isThis,
                    fItem,
                    sNum,
                    string.Empty,
                    isThis));
            }
        }
        return options;
    }

    public static List<SeasonArcOption> BuildArcOptions(MediaItem currentItem)
    {
        var arcs = currentItem.Episodes
            .Select(e => e.ArcName.Trim())
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (arcs.Count == 0) return new List<SeasonArcOption>();

        return arcs.Select((arcName, idx) =>
        {
            var arcEps = currentItem.Episodes.Where(e => e.ArcName.Trim().Equals(arcName, StringComparison.OrdinalIgnoreCase)).ToList();
            return new SeasonArcOption(
                $"internal_arc_{idx}",
                $"Arc {idx + 1}: {arcName}",
                $"{arcEps.Count} Episodes",
                $"Arc {idx + 1}",
                $"ARC {idx + 1}",
                arcEps.Count,
                false,
                currentItem,
                arcEps.FirstOrDefault()?.SeasonNumber ?? 1,
                arcName,
                false);
        }).ToList();
    }

    private static int ExtractMovieNumber(MediaItem item)
    {
        if (item.SeasonNumber > 0 && item.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase))
            return item.SeasonNumber;

        var match = MovieNumberRegex().Match(item.Title);
        return match.Success && int.TryParse(match.Groups[1].Value, out var n) ? n : 0;
    }
}
