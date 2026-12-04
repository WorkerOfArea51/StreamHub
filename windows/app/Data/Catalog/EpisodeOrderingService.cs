using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using StreamHub.Windows.Core.Models;

namespace StreamHub.Windows.Data.Catalog;

/// <summary>
/// Episode normalization and storyline ordering engine for Windows.
/// Ensures absolute episode numbers and prevents multi-arc episode interleaving.
/// </summary>
public static partial class EpisodeOrderingService
{
    [GeneratedRegex(@"(?i)\b(?:ep|episode|e)\s*[-_.:#]?\s*0*(\d+)\b")]
    private static partial Regex ExplicitEpisodeRegex();

    [GeneratedRegex(@"\[\s*0*(\d{1,4})\s*\]")]
    private static partial Regex BracketedNumRegex();

    private static readonly HashSet<int> ExcludedNumbers = new()
    {
        240, 360, 480, 540, 576, 720, 1080, 1440, 2160, 4320,
        264, 265, 8, 10, 24, 30, 60, 120
    };

    public static int? ExtractAbsoluteEpisodeNumber(string title, string fileName = "")
    {
        var candidates = new List<int>();
        CollectCandidates(title, candidates);
        if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(fileName))
            CollectCandidates(fileName, candidates);

        return candidates.Count == 0 ? null : candidates.Max();
    }

    private static void CollectCandidates(string input, List<int> candidates)
    {
        foreach (Match match in ExplicitEpisodeRegex().Matches(input))
        {
            if (int.TryParse(match.Groups[1].Value, out var n) && n is >= 1 and <= 9999 && !ExcludedNumbers.Contains(n))
                candidates.Add(n);
        }
        foreach (Match match in BracketedNumRegex().Matches(input))
        {
            if (int.TryParse(match.Groups[1].Value, out var n) && n is >= 1 and <= 9999 && !ExcludedNumbers.Contains(n))
                candidates.Add(n);
        }
    }

    public static List<Episode> NormalizeAndSort(List<Episode> episodes)
    {
        if (episodes.Count == 0) return new List<Episode>();

        var resolved = episodes.Select(ep =>
        {
            var abs = ExtractAbsoluteEpisodeNumber(ep.Title, ep.FileName);
            if (abs.HasValue && (abs.Value > ep.EpisodeNumber || ep.EpisodeNumber <= 0))
            {
                return new Episode
                {
                    EpisodeNumber = abs.Value,
                    SeasonNumber = ep.SeasonNumber,
                    ArcName = ep.ArcName,
                    Title = ep.Title,
                    ThumbnailUrl = ep.ThumbnailUrl,
                    StreamUrl = ep.StreamUrl,
                    MirrorStreamUrl = ep.MirrorStreamUrl,
                    FileId = ep.FileId,
                    DurationMs = ep.DurationMs,
                    FileName = ep.FileName,
                    FileSize = ep.FileSize
                };
            }
            return ep;
        }).ToList();

        var arcOrder = resolved
            .Select(e => e.ArcName.Trim())
            .Where(a => !string.IsNullOrEmpty(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select((name, idx) => (name, idx))
            .ToDictionary(x => x.name, x => x.idx, StringComparer.OrdinalIgnoreCase);

        var hasDuplicates = resolved
            .GroupBy(e => e.SeasonNumber)
            .Any(g => g.Select(e => e.EpisodeNumber).Distinct().Count() != g.Count());

        if (!hasDuplicates)
        {
            return resolved
                .OrderBy(e => e.SeasonNumber)
                .ThenBy(e => e.EpisodeNumber)
                .ToList();
        }

        return resolved
            .OrderBy(e => e.SeasonNumber)
            .ThenBy(e => arcOrder.TryGetValue(e.ArcName.Trim(), out var idx) ? idx : 9999)
            .ThenBy(e => e.EpisodeNumber)
            .ToList();
    }
}
