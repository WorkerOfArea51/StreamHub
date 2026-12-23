package com.streamhub.app.data.api

import com.streamhub.app.data.AccessGateManager
import com.streamhub.app.data.AdminManager
import com.streamhub.app.data.StreamBackendConfig
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import okhttp3.logging.HttpLoggingInterceptor
import retrofit2.Retrofit
import retrofit2.converter.gson.GsonConverterFactory
import java.io.IOException

object TmdbClient {
    private const val BASE_URL = "https://api.themoviedb.org/3/"
    private const val PROXY_COOLDOWN_MS = 5 * 60_000L

    @Volatile
    private var proxyUnavailableUntilMs: Long = 0L

    /**
     * Shared OkHttpClient that routes TMDB requests through the Cloudflare Edge proxy first
     * so future builds can ship without an embedded TMDB key, while falling back seamlessly
     * to direct api.themoviedb.org if the proxy is not yet deployed/configured and a local key exists.
     */
    val okHttpClient: OkHttpClient by lazy {
        SharedHttpClient.baseClient.newBuilder().apply {
            addInterceptor { chain ->
                val original = chain.request()
                val origUrl = original.url
                val apiKey = Secrets.TMDB_API_KEY.trim()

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
                val proxyReq = proxyReqBuilder.build()

                val proxyCoolingDown = apiKey.isNotBlank() && System.currentTimeMillis() < proxyUnavailableUntilMs
                if (!proxyCoolingDown) {
                    try {
                        val proxyResp = chain.proceed(proxyReq)
                        val code = proxyResp.code
                        if (apiKey.isBlank()) {
                            return@addInterceptor proxyResp
                        }
                        val isProxyUnconfigured = code == 503 || code == 502 || code == 504
                        val isUnmountedRoute = code == 404 && runCatching {
                            !proxyResp.peekBody(512).string().contains("\"status_code\"")
                        }.getOrDefault(false)

                        if (!isProxyUnconfigured && !isUnmountedRoute) {
                            return@addInterceptor proxyResp
                        }
                        if (code == 503 || isUnmountedRoute) {
                            proxyUnavailableUntilMs = System.currentTimeMillis() + PROXY_COOLDOWN_MS
                        }
                        proxyResp.close()
                    } catch (e: IOException) {
                        if (apiKey.isBlank()) throw e
                    }
                }

                val directUrl = origUrl.newBuilder()
                    .removeAllQueryParameters("api_key")
                    .addQueryParameter("api_key", apiKey)
                    .build()
                chain.proceed(original.newBuilder().url(directUrl).build())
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
