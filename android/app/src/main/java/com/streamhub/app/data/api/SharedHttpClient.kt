package com.streamhub.app.data.api

import com.streamhub.app.data.AccessGateManager
import com.streamhub.app.data.AdminManager
import com.streamhub.app.data.StreamBackendConfig
import okhttp3.Interceptor
import okhttp3.OkHttpClient
import java.net.InetAddress
import java.net.Socket
import java.util.concurrent.TimeUnit
import javax.net.SocketFactory

/**
 * Custom SocketFactory for cinema-grade streaming throughput.
 * Pre-configures 1 MB TCP receive buffer and tcpNoDelay on raw sockets
 * before connection, ensuring TCP window scaling is negotiated in the SYN packet.
 */
class HighThroughputSocketFactory(
    private val delegate: SocketFactory = SocketFactory.getDefault(),
    private val bufferSizeBytes: Int = 2 * 1024 * 1024 // 2 MB TCP window scaling buffer for line saturation
) : SocketFactory() {

    private fun configureSocket(socket: Socket): Socket {
        try {
            socket.tcpNoDelay = true
            socket.keepAlive = true
            socket.receiveBufferSize = bufferSizeBytes
            socket.sendBufferSize = 512 * 1024
        } catch (_: Exception) {}
        return socket
    }

    override fun createSocket(): Socket =
        configureSocket(delegate.createSocket())

    override fun createSocket(host: String, port: Int): Socket =
        configureSocket(delegate.createSocket(host, port))

    override fun createSocket(host: String, port: Int, localHost: InetAddress, localPort: Int): Socket =
        configureSocket(delegate.createSocket(host, port, localHost, localPort))

    override fun createSocket(host: InetAddress, port: Int): Socket =
        configureSocket(delegate.createSocket(host, port))

    override fun createSocket(address: InetAddress, port: Int, localAddress: InetAddress, localPort: Int): Socket =
        configureSocket(delegate.createSocket(address, port, localAddress, localPort))
}

/**
 * M10 FIX: Shared OkHttpClient singleton — all HTTP clients in the app
 * derive from this base instance to share connection pools, socket pools,
 * and thread dispatchers efficiently.
 */
object SharedHttpClient {
    /**
     * Network interceptor that runs on every HTTP hop (including redirects).
     * Attaches signed session/admin tokens and device identity strictly to the
     * exact HTTPS Cloudflare Edge Worker host, and explicitly strips them on any
     * other host so cross-host redirects can never leak tokens.
     */
    private val backendAuthInterceptor = Interceptor { chain ->
        val original = chain.request()
        val isTrustedAuthTarget =
            original.url.scheme.equals("https", ignoreCase = true) &&
                StreamBackendConfig.isAuthHost(original.url.host)
        val builder = original.newBuilder()
        if (!isTrustedAuthTarget) {
            builder.removeHeader("Authorization")
            builder.removeHeader("X-Sync-Token")
            builder.removeHeader("X-Device-Id")
            return@Interceptor chain.proceed(builder.build())
        }
        if (original.header("Authorization").isNullOrBlank()) {
            AdminManager.getValidAdminToken()?.takeIf { it.isNotBlank() }?.let { token ->
                builder.header("Authorization", "Bearer $token")
            }
        }
        if (original.header("X-Sync-Token").isNullOrBlank()) {
            val (_, syncToken) = AccessGateManager.getStoredSyncCredentials()
            if (syncToken.isNotBlank()) {
                builder.header("X-Sync-Token", syncToken)
            }
        }
        if (original.header("X-Device-Id").isNullOrBlank()) {
            val devId = AccessGateManager.getCachedDeviceId()
            if (devId.isNotBlank()) {
                builder.header("X-Device-Id", devId)
            }
        }
        chain.proceed(builder.build())
    }

    val baseClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .addNetworkInterceptor(backendAuthInterceptor)
            .connectTimeout(20, TimeUnit.SECONDS)
            .readTimeout(30, TimeUnit.SECONDS)
            .writeTimeout(30, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .retryOnConnectionFailure(true)
            .build()
    }

    /**
     * Dedicated OkHttpClient instance tailored for progressive video streaming.
     * Features:
     * - Pillar 1: HighThroughputSocketFactory (1 MB TCP window scaling + tcpNoDelay) for 2-4 MB/s spikes
     * - Pillar 2: 45s read timeout (generous upstream breathing room for Telegram/Serv00 chunk fetching)
     * - 30s connect/write timeouts
     * - Keep-alive connection pooling and auto-retry on connection failure
     */
    val streamingClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .socketFactory(HighThroughputSocketFactory())
            .addNetworkInterceptor(backendAuthInterceptor)
            .connectTimeout(30, TimeUnit.SECONDS)
            .readTimeout(0, TimeUnit.MILLISECONDS) // 0 = Infinite / No Timeout: Prevents premature socket suicide during smooth playback
            .writeTimeout(30, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .retryOnConnectionFailure(true)
            .connectionPool(okhttp3.ConnectionPool(10, 10, TimeUnit.MINUTES)) // 10 minutes keep-alive
            .build()
    }

    /**
     * Dedicated OkHttpClient instance exclusively for background episode downloads.
     * Owns its own Dispatcher & ConnectionPool so streamingClient.dispatcher.cancelAll()
     * on episode switches or stall recovery NEVER aborts active background downloads.
     */
    val downloadClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .dispatcher(okhttp3.Dispatcher())
            .socketFactory(HighThroughputSocketFactory())
            .addNetworkInterceptor(backendAuthInterceptor)
            .connectTimeout(30, TimeUnit.SECONDS)
            .readTimeout(45, TimeUnit.SECONDS)
            .writeTimeout(30, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .retryOnConnectionFailure(true)
            .connectionPool(okhttp3.ConnectionPool(4, 10, TimeUnit.MINUTES))
            .build()
    }

    /**
     * Dedicated OkHttpClient instance tailored for Cloudflare Edge Catalog fetching.
     * Features:
     * - HighThroughputSocketFactory (2 MB TCP window scaling + tcpNoDelay) for line saturation
     * - 60s read timeout (prevents premature timeouts on slow 12 KB/s mobile networks)
     * - 15s connect timeout
     */
    val edgeClient: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .socketFactory(HighThroughputSocketFactory())
            .addNetworkInterceptor(backendAuthInterceptor)
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(60, TimeUnit.SECONDS)
            .writeTimeout(30, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .retryOnConnectionFailure(true)
            .build()
    }
}

