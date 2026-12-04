package com.streamhub.app.data.models

/**
 * Domain model representing a single media entry (movie, anime, or web series).
 *
 * All defaults are EMPTY — never fabricated data. If a field is missing from
 * the document, the UI should display empty (or hide the row), not
 * invent data.
 *
 * Required fields (no sensible empty default): id, title, type, category.
 * All other fields are optional and may be empty.
 */
data class MediaItem(
    val id: String = "",
    val title: String = "",
    val type: String = "MOVIE",          // "MOVIE" or "SERIES"
    val category: String = "MOVIE",      // "ANIME", "MOVIE", "WEB_SERIES"
    val genres: List<String> = emptyList(),
    val rating: String = "",             // e.g. "8.14" — empty if unknown
    val releaseYear: String = "",        // e.g. "2024" — empty if unknown
    val maturityRating: String = "",     // e.g. "16+" — empty if unknown
    val studio: String = "",             // e.g. "A-1 Pictures" — empty if unknown
    val trailerId: String = "",          // YouTube video ID — empty if unknown
    val anilistId: String = "",
    val tmdbId: String = "",
    val synonyms: String = "",           // alternative titles — empty if unknown
    val totalEpisodes: String = "",      // e.g. "12 Episodes" — empty if unknown
    val status: String = "",             // e.g. "Finished Airing" — empty if unknown
    val aired: String = "",              // e.g. "Jan 7, 2024 to Mar 31, 2024" — empty if unknown
    val premiered: String = "",          // e.g. "Winter 2024" — empty if unknown
    val producers: String = "",          // e.g. "Aniplex, Crunchyroll" — empty if unknown
    val source: String = "",             // e.g. "Web manga" — empty if unknown
    val duration: String = "",           // e.g. "23 min. per ep" — empty if unknown
    val castList: List<String> = emptyList(),
    val posterUrl: String = "",
    val bannerUrl: String = "",
    val description: String = "",
    val isFeatured: Boolean = false,
    val isTrending: Boolean = false,
    val trendingAt: Long = 0L,           // Epoch millis when marked trending (for 7-day decay window)
    val franchiseId: String = "",        // e.g. "solo-leveling", "naruto" — for universe grouping
    val franchiseTitle: String = "",     // e.g. "Solo Leveling Franchise", "Naruto Universe"
    val seasonNumber: Int = 1,           // chronological season order (1, 2, 3... or 0 for movie/special)
    val partNumber: Int = 0,             // chronological part / cour order (e.g. 1 for Part 1, 2 for Part 2, 0 for none)
    val franchiseOrder: Double = 0.0,    // explicit chronological master order across franchise (e.g. 1.0, 2.0, 3.0 or 1.5)
    val seasonTitle: String = "",        // e.g. "Season 2: Arise from the Shadow", "Land of Waves Arc"
    val relationType: String = "",       // e.g. "Main Story", "Sequel", "Prequel", "Movie", "Side Story", "Spin-Off"
    val relatedMediaIds: List<String> = emptyList(), // linked document IDs in cloud catalog
    val createdAt: Long = 0L,            // Epoch millis when uploaded/created for accurate chronologic sorting
    val updatedAt: Long = 0L,            // Epoch millis when last modified/updated
    val director: String = "",
    val writers: String = "",
    val castMembers: List<CastMember> = emptyList(),
    val trailers: List<MediaTrailer> = emptyList(),
    val mediaInfo: MediaInfo = MediaInfo(),
    val episodes: List<Episode> = emptyList()
)

/**
 * Cast member representation with actor name, character name, and profile headshot.
 */
data class CastMember(
    val name: String = "",
    val character: String = "",
    val profileUrl: String = ""
)

/**
 * Trailer/clip representation with YouTube video ID, display title, and category type.
 */
data class MediaTrailer(
    val id: String = "",
    val title: String = "",
    val type: String = "Trailer",
    val isOfficial: Boolean = false
)

/**
 * Technical specifications for a media item.
 *
 * All defaults are EMPTY — UI hides badges/rows when fields are empty.
 */
data class MediaInfo(
    val resolution: String = "",         // e.g. "1080p FHD" — empty if unknown
    val videoCodec: String = "",         // e.g. "HEVC / x265" — empty if unknown
    val bitrate: String = "",            // e.g. "3450 kb/s" — empty if unknown
    val frameRate: String = "",          // e.g. "23.976 FPS" — empty if unknown
    val aspectRatio: String = "",        // e.g. "2.35:1" — empty if unknown
    val fileSize: String = "",           // e.g. "2.3 GB" — empty if unknown
    val audioTracks: List<String> = emptyList(),
    val subtitleTracks: List<String> = emptyList(),
    val qualityBadges: List<String> = emptyList()
)

/**
 * Single episode of a series (or the single "episode" representing a movie).
 *
 * Supports seasonNumber and arcName for long-running anime / sagas (e.g. Naruto, Bleach, One Piece).
 */
data class Episode(
    val episodeNumber: Int = 1,
    val seasonNumber: Int = 1,
    val arcName: String = "",            // e.g. "Land of Waves", "Chunin Exams", "Alabasta Saga"
    val title: String = "",
    val thumbnailUrl: String = "",
    val streamUrl: String = "",
    val mirrorStreamUrl: String = "",
    val fileId: String = "",
    val durationMs: Long = 0L,
    val fileName: String = "",           // e.g. "Minions & Monsters 2026.mkv"
    val fileSize: String = ""            // e.g. "1005.8 MB"
) {
    /** Backward compatibility accessor for legacy callers */
    val telegramFileId: String get() = fileId
}

/**
 * Persisted playback position for resume-watching.
 *
 * Stored in SharedPreferences by WatchHistoryManager, keyed by mediaId.
 */
data class PlaybackProgress(
    val mediaId: String,
    val episodeNumber: Int,
    val positionMs: Long,
    val durationMs: Long,
    val lastUpdated: Long = System.currentTimeMillis(),
    val title: String = "",
    val posterUrl: String = "",
    val backdropUrl: String = "",
    val mediaType: String = "",       // "Movie", "Anime", "Series"
    val episodeTitle: String = "",
    val seasonNumber: Int = 1,
    val isCompleted: Boolean = false,
    val completedEpisodeIndices: Set<Int> = emptySet()
)

/**
 * Canonical helper for completion checking across all cards, screens, and dialogs.
 * Ensures single source of truth for both movies and multi-episode series.
 */
fun PlaybackProgress.isFullyCompleted(totalEpisodes: Int = 0): Boolean {
    if (isCompleted) return true
    if (totalEpisodes > 0) {
        return (0 until totalEpisodes).all { completedEpisodeIndices.contains(it) }
    }
    return false
}

/**
 * Canonical helper for category matching across StreamHub.
 * Safely handles plurals and synonyms (e.g. MOVIE/MOVIES, SERIES/WEB_SERIES).
 */
fun MediaItem.matchesCategory(targetCategory: String): Boolean {
    return when (targetCategory.uppercase()) {
        "ALL" -> true
        "ANIME" -> category.equals("ANIME", ignoreCase = true)
        "MOVIE", "MOVIES" -> category.equals("MOVIE", ignoreCase = true) || category.equals("MOVIES", ignoreCase = true)
        "SERIES", "WEB_SERIES" -> category.equals("SERIES", ignoreCase = true) || category.equals("WEB_SERIES", ignoreCase = true)
        else -> category.equals(targetCategory, ignoreCase = true)
    }
}

/**
 * 7-Day Auto-Decay Lifespan Window for Trending Content (7 * 24 * 60 * 60 * 1000 ms).
 */
const val TRENDING_LIFESPAN_MS = 7L * 24L * 60L * 60L * 1000L

/**
 * Returns whether this item is actively trending within the 7-day decay window.
 * Content marked as trending automatically expires after 7 days, causing the show
 * (or the entire Trending section if no other items remain) to cleanly vanish.
 */
fun MediaItem.isActivelyTrending(now: Long = System.currentTimeMillis()): Boolean {
    if (!isTrending) return false
    val effectiveTime = when {
        trendingAt > 0L -> trendingAt
        updatedAt > 0L -> updatedAt
        createdAt > 0L -> createdAt
        else -> 0L
    }
    // If no timestamp was recorded at all, keep it active to prevent sudden unexpected drops
    if (effectiveTime == 0L) return true
    val ageMs = now - effectiveTime
    // Allow for slight future clock skew (up to 1 hour ahead) while strictly capping lifespan at 7 days
    return ageMs >= -3600_000L && ageMs <= TRENDING_LIFESPAN_MS
}

/**
 * Calculates remaining trending duration in days (e.g., 7 down to 1), or 0 if expired.
 */
fun MediaItem.remainingTrendingDays(now: Long = System.currentTimeMillis()): Int {
    if (!isTrending) return 0
    val effectiveTime = when {
        trendingAt > 0L -> trendingAt
        updatedAt > 0L -> updatedAt
        createdAt > 0L -> createdAt
        else -> 0L
    }
    if (effectiveTime == 0L) return 7
    val ageMs = now - effectiveTime
    if (ageMs > TRENDING_LIFESPAN_MS || ageMs < -3600_000L) return 0
    val remainingMs = TRENDING_LIFESPAN_MS - ageMs.coerceAtLeast(0L)
    if (remainingMs <= 0L) return 0
    val oneDayMs = 24L * 60L * 60L * 1000L
    val days = ((remainingMs + oneDayMs - 1L) / oneDayMs).toInt()
    return days.coerceIn(1, 7)
}

fun MediaItem.isAnimeMedia(): Boolean =
    category.equals("ANIME", ignoreCase = true) ||
        category.equals("ANIMES", ignoreCase = true) ||
        type.equals("ANIME", ignoreCase = true)

fun MediaItem.isMovieMedia(): Boolean =
    type.equals("MOVIE", ignoreCase = true) ||
        category.equals("MOVIE", ignoreCase = true) ||
        category.equals("Movies", ignoreCase = true)


