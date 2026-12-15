package com.streamhub.app.data.api

import com.streamhub.app.data.models.CastMember
import com.streamhub.app.data.models.MediaTrailer
import org.json.JSONArray
import org.json.JSONObject

data class FetchedMetadata(
    val title: String,
    val synopsis: String,
    val posterUrl: String,
    val backdropUrl: String,
    val releaseYear: Int,
    val rating: String,
    val category: String,
    val genres: List<String>,
    val resolution: String = "1080p",
    val studio: String = "",
    val producers: String = "",
    val source: String = "",
    val duration: String = "",
    val status: String = "",
    val totalEpisodes: String = "",
    val alternativeTitles: String = "",
    val anilistId: String = "",
    val tmdbId: String = "",
    val castList: String = "",
    val youtubeTrailerId: String = "",
    val aired: String = "",
    val maturityRating: String = "",
    val franchiseId: String = "",
    val franchiseTitle: String = "",
    val seasonNumber: Int = 1,
    val seasonTitle: String = "",
    val relationType: String = "",
    val director: String = "",
    val writers: String = "",
    val castMembers: List<CastMember> = emptyList(),
    val trailers: List<MediaTrailer> = emptyList()
)

data class ExtendedMediaDetails(
    val director: String = "",
    val writers: String = "",
    val castMembers: List<CastMember> = emptyList(),
    val trailers: List<MediaTrailer> = emptyList()
)

internal fun JSONObject?.optCleanString(key: String, fallback: String = ""): String {
    if (this == null || isNull(key)) return fallback
    val v = optString(key, fallback).trim()
    return if (v.isEmpty() || v.equals("null", ignoreCase = true)) fallback else v
}

internal fun JSONArray?.optCleanString(index: Int, fallback: String = ""): String {
    if (this == null || isNull(index)) return fallback
    val v = optString(index, fallback).trim()
    return if (v.isEmpty() || v.equals("null", ignoreCase = true)) fallback else v
}
