package com.streamhub.app.data.api

import com.streamhub.app.data.AccessGateManager
import com.streamhub.app.data.AdminManager
import com.streamhub.app.data.StreamBackendConfig
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import okhttp3.logging.HttpLoggingInterceptor
import retrofit2.Retrofit
import retrofit2.converter.gson.GsonConverterFactory

object TmdbClient {
    private const val BASE_URL = "https://api.themoviedb.org/3/"

    /**
     * Shared OkHttpClient that routes all TMDB requests exclusively through the
     * authenticated Cloudflare Edge proxy (/api/tmdb/...) with zero embedded API key.
     */
    val okHttpClient: OkHttpClient by lazy {
        SharedHttpClient.baseClient.newBuilder().apply {
            addInterceptor { chain ->
                val original = chain.request()
                val origUrl = original.url

                if (origUrl.host != "api.themoviedb.org" || !origUrl.encodedPath.startsWith("/3/")) {
                    return@addInterceptor chain.proceed(original)
                }

                val subPath = origUrl.encodedPath.removePrefix("/3/")
                val proxyBase = "https://${StreamBackendConfig.DEFAULT_STREAMING_HOST}/api/tmdb/$subPath".toHttpUrl()
                val proxyUrlBuilder = proxyBase.newBuilder()
                for (i in 0 until origUrl.querySize) {
                    val name = origUrl.queryParameterName(i)
                    if (name.equals("api_key", ignoreCase = true)) continue
                    val value = origUrl.queryParameterValue(i)
                    if (value != null) proxyUrlBuilder.addQueryParameter(name, value)
                }
                val proxyReqBuilder = original.newBuilder().url(proxyUrlBuilder.build())
                AdminManager.getValidAdminToken()?.takeIf { it.isNotBlank() }?.let { token ->
                    proxyReqBuilder.header("Authorization", "Bearer $token")
                }
                val (_, syncToken) = AccessGateManager.getStoredSyncCredentials()
                if (syncToken.isNotBlank()) {
                    proxyReqBuilder.header("X-Sync-Token", syncToken)
                }
                val devId = AccessGateManager.getCachedDeviceId()
                if (devId.isNotBlank()) {
                    proxyReqBuilder.header("X-Device-Id", devId)
                }
                chain.proceed(proxyReqBuilder.build())
            }

            if (Secrets.DEBUG_LOGGING) {
                addInterceptor(
                    HttpLoggingInterceptor().apply {
                        level = HttpLoggingInterceptor.Level.BASIC
                    }
                )
            }
        }.build()
    }

    val instance: TmdbApiService by lazy {
        Retrofit.Builder()
            .baseUrl(BASE_URL)
            .client(okHttpClient)
            .addConverterFactory(GsonConverterFactory.create())
            .build()
            .create(TmdbApiService::class.java)
    }
}
