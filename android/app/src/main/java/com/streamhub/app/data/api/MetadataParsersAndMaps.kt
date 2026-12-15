package com.streamhub.app.data.api

import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.ConcurrentHashMap

internal object MetadataParsersAndMaps {

    val movieGenreMap = ConcurrentHashMap<Int, String>().apply {
        put(28, "Action")
        put(12, "Adventure")
        put(16, "Animation")
        put(35, "Comedy")
        put(80, "Crime")
        put(99, "Documentary")
        put(18, "Drama")
        put(10751, "Family")
        put(14, "Fantasy")
        put(36, "History")
        put(27, "Horror")
        put(10402, "Music")
        put(9648, "Mystery")
        put(10749, "Romance")
        put(878, "Sci-Fi")
        put(10770, "TV Movie")
        put(53, "Thriller")
        put(10752, "War")
        put(37, "Western")
    }

    val tvGenreMap = ConcurrentHashMap<Int, String>().apply {
        put(10759, "Action & Adventure")
        put(16, "Animation")
        put(35, "Comedy")
        put(80, "Crime")
        put(99, "Documentary")
        put(18, "Drama")
        put(10751, "Family")
        put(10762, "Kids")
        put(9648, "Mystery")
        put(10763, "News")
        put(10764, "Reality")
        put(10765, "Sci-Fi & Fantasy")
        put(10766, "Soap")
        put(10767, "Talk")
        put(10768, "War & Politics")
        put(37, "Western")
    }

    fun findBestMatchingTmdbResult(
        results: JSONArray,
        searchCleanTerm: String,
        isMovie: Boolean
    ): JSONObject {
        if (results.length() == 0) return JSONObject()
        val normTarget = searchCleanTerm.lowercase().replace(Regex("[^a-z0-9]"), "")
        var bestObj: JSONObject = results.getJSONObject(0)
        var bestScore = -1

        for (i in 0 until results.length()) {
            val obj = results.optJSONObject(i) ?: continue
            val title = if (isMovie) obj.optString("title", "") else obj.optString("name", "")
            val origTitle = if (isMovie) obj.optString("original_title", "") else obj.optString("original_name", "")
            val normTitle = title.lowercase().replace(Regex("[^a-z0-9]"), "")
            val normOrig = origTitle.lowercase().replace(Regex("[^a-z0-9]"), "")

            val score = when {
                normTitle == normTarget -> 100
                normOrig == normTarget -> 95
                normTitle.startsWith(normTarget) -> 80
                normTarget.startsWith(normTitle) -> 75
                normTitle.contains(normTarget) -> 60
                normTarget.contains(normTitle) -> 50
                else -> 0
            }

            if (score > bestScore) {
                bestScore = score
                bestObj = obj
            }
        }
        return bestObj
    }

    fun extractAniListId(query: String): Pair<Int?, Int?> {
        val trimmed = query.trim()
        Regex("""(?i)anilist\.co/anime/(\d+)""").find(trimmed)?.let {
            return Pair(it.groupValues[1].toIntOrNull(), null)
        }
        Regex("""(?i)^anilist[:/\s-]+(\d+)""").find(trimmed)?.let {
            return Pair(it.groupValues[1].toIntOrNull(), null)
        }
        Regex("""(?i)myanimelist\.net/anime/(\d+)""").find(trimmed)?.let {
            return Pair(null, it.groupValues[1].toIntOrNull())
        }
        Regex("""(?i)^mal[:/\s-]+(\d+)""").find(trimmed)?.let {
            return Pair(null, it.groupValues[1].toIntOrNull())
        }
        if (trimmed.toIntOrNull() != null && trimmed.toInt() in 1..999999) {
            return Pair(trimmed.toInt(), null)
        }
        return Pair(null, null)
    }

    fun extractTmdbTarget(query: String): Pair<Int, Boolean?>? {
        val trimmed = query.trim()
        Regex("""(?i)themoviedb\.org/tv/(\d+)""").find(trimmed)?.let {
            return Pair(it.groupValues[1].toIntOrNull() ?: return null, false)
        }
        Regex("""(?i)themoviedb\.org/movie/(\d+)""").find(trimmed)?.let {
            return Pair(it.groupValues[1].toIntOrNull() ?: return null, true)
        }
        Regex("""(?i)^tmdb:\s*(?:tv/|series/)?(\d+)""").find(trimmed)?.let {
            return Pair(it.groupValues[1].toIntOrNull() ?: return null, false)
        }
        Regex("""(?i)^tmdb:\s*movie/(\d+)""").find(trimmed)?.let {
            return Pair(it.groupValues[1].toIntOrNull() ?: return null, true)
        }
        return null
    }

    fun extractTargetSeasonNumber(query: String, explicitSeason: Int = 1): Int {
        if (query.isBlank()) return if (explicitSeason > 0) explicitSeason else 1
        val t = query.trim()

        Regex("""(?i)\bseason\s*(\d+)\b""").find(t)?.let {
            it.groupValues[1].toIntOrNull()?.let { s -> if (s > 0) return s }
        }
        Regex("""(?i)\bS(\d+)\b""").find(t)?.let {
            it.groupValues[1].toIntOrNull()?.let { s -> if (s > 0) return s }
        }
        Regex("""(?i)\b(\d+)(?:nd|rd|th|st)\s+season\b""").find(t)?.let {
            it.groupValues[1].toIntOrNull()?.let { s -> if (s > 0) return s }
        }
        Regex("""(?i)\b(?:part|cour)\s*(\d+)\b""").find(t)?.let {
            it.groupValues[1].toIntOrNull()?.let { s -> if (s > 0) return s }
        }
        Regex("""(?i)(?:^|\s)(\d+)$""").find(t)?.let {
            val num = it.groupValues[1].toIntOrNull()
            if (num != null && num in 1..20) return num
        }
        if (Regex("""(?i)\b(II|2nd)\b\s*$""").containsMatchIn(t)) return 2
        if (Regex("""(?i)\b(III|3rd)\b\s*$""").containsMatchIn(t)) return 3
        if (Regex("""(?i)\b(IV|4th)\b\s*$""").containsMatchIn(t)) return 4
        if (Regex("""(?i)\b(V|5th)\b\s*$""").containsMatchIn(t)) return 5

        return if (explicitSeason > 0) explicitSeason else 1
    }
}
