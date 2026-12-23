package com.streamhub.app.data.api

import com.streamhub.app.BuildConfig

/**
 * Read-only accessor for build-time configuration flags.
 *
 * TMDB requests now route exclusively through the authenticated Cloudflare Edge proxy
 * (/api/tmdb/...), so no TMDB API key is compiled into the APK.
 */
object Secrets {

    /** AniList v2 public GraphQL API base endpoint (zero authentication required). */
    const val ANILIST_GRAPHQL_URL: String = "https://graphql.anilist.co"

    /**
     * True only when built as debug. Used to gate verbose HTTP logging in TmdbClient.
     * Never use this to gate security features — only for log verbosity.
     */
    val DEBUG_LOGGING: Boolean get() = BuildConfig.DEBUG_LOGGING
}
