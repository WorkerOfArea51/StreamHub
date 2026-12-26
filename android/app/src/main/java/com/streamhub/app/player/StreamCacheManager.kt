package com.streamhub.app.player

import android.content.Context
import android.util.Log
import androidx.annotation.OptIn
import androidx.media3.common.util.UnstableApi
import androidx.media3.database.StandaloneDatabaseProvider
import androidx.media3.datasource.cache.LeastRecentlyUsedCacheEvictor
import androidx.media3.datasource.cache.SimpleCache
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.io.File
import java.util.concurrent.locks.ReentrantReadWriteLock
import kotlin.concurrent.read
import kotlin.concurrent.write

data class CachedResourceInfo(
    val key: String,
    val sizeBytes: Long,
    val lastTouchTimestamp: Long
)

@OptIn(UnstableApi::class)
object StreamCacheManager {
    private const val TAG = "StreamCacheManager"
    private const val CACHE_SIZE_BYTES = 2048L * 1024 * 1024 // 2 GB

    private var simpleCache: SimpleCache? = null
    private var databaseProvider: StandaloneDatabaseProvider? = null
    private var cacheDir: File? = null
    private var activeReaderCount: Int = 0
    private var pendingClearRequest: Boolean = false
    private val cacheLock = ReentrantReadWriteLock()
    private val cacheScope = kotlinx.coroutines.CoroutineScope(
        kotlinx.coroutines.SupervisorJob() + kotlinx.coroutines.Dispatchers.IO
    )

    /** Observable cache state so UI can show "cache locked" indicators. */
    private val _cacheStateFlow = MutableStateFlow(CacheState.IDLE)
    val cacheStateFlow: StateFlow<CacheState> = _cacheStateFlow.asStateFlow()

    enum class CacheState { IDLE, ACTIVE_READERS, PENDING_CLEAR }

    fun getCachedResources(context: Context): List<CachedResourceInfo> {
        val cache = getCache(context)
        return cacheLock.read {
            try {
                val keys = cache.keys
                keys.mapNotNull { key ->
                    val spans = cache.getCachedSpans(key)
                    if (spans.isEmpty()) null
                    else {
                        val totalBytes = spans.sumOf { it.length }
                        val lastTouch = spans.maxOfOrNull { it.lastTouchTimestamp } ?: 0L
                        CachedResourceInfo(
                            key = key,
                            sizeBytes = totalBytes,
                            lastTouchTimestamp = lastTouch
                        )
                    }
                }
            } catch (e: Exception) {
                Log.e(TAG, "Failed to get cached resources", e)
                emptyList()
            }
        }
    }

    fun hasCachedSpans(context: Context, key: String): Boolean {
        val cache = getCache(context)
        return cacheLock.read {
            try {
                cache.getCachedSpans(key).isNotEmpty()
            } catch (e: Exception) {
                false
            }
        }
    }

    fun isCached(context: Context, key: String, position: Long, length: Long): Boolean {
        val cache = getCache(context)
        return cacheLock.read {
            try {
                cache.isCached(key, position, length)
            } catch (e: Exception) {
                false
            }
        }
    }

    /**
     * Reads an exact pre-cached byte range from [SimpleCache] without opening any network socket.
     * Returns null unless the entire [startByte, startByte + length) span is already persisted locally.
     */
    fun readCachedRange(key: String, startByte: Long, length: Int): ByteArray? {
        if (length <= 0 || startByte < 0L) return null
        acquireReader()
        try {
            val cache = cacheLock.read { simpleCache }
                ?: cachedContext?.let { getCache(it) }
                ?: return null
            val isFullyCached = cacheLock.read {
                try {
                    cache.isCached(key, startByte, length.toLong())
                } catch (_: Exception) {
                    false
                }
            }
            if (!isFullyCached) return null

            val dataSource = try {
                androidx.media3.datasource.cache.CacheDataSource.Factory()
                    .setCache(cache)
                    .setCacheWriteDataSinkFactory(null)
                    .setUpstreamDataSourceFactory(null)
                    .setCacheKeyFactory { ds -> ds.key ?: key }
                    .createDataSource()
            } catch (_: Exception) {
                return null
            }

            return try {
                val spec = androidx.media3.datasource.DataSpec.Builder()
                    .setUri(android.net.Uri.EMPTY)
                    .setKey(key)
                    .setPosition(startByte)
                    .setLength(length.toLong())
                    .build()
                dataSource.open(spec)
                val out = ByteArray(length)
                var totalRead = 0
                while (totalRead < length) {
                    val n = dataSource.read(out, totalRead, length - totalRead)
                    if (n <= 0) break
                    totalRead += n
                }
                if (totalRead == length) out else null
            } catch (_: Exception) {
                null
            } finally {
                try {
                    dataSource.close()
                } catch (_: Exception) {}
            }
        } finally {
            releaseReader()
        }
    }

    fun getCachedBytesForResource(context: Context, key: String): Long {
        val cache = getCache(context)
        return cacheLock.read {
            try {
                cache.getCachedSpans(key).sumOf { it.length }
            } catch (e: Exception) {
                0L
            }
        }
    }

    fun getCache(context: Context): SimpleCache {
        cachedContext = context.applicationContext
        // FIX: Use READ lock for the hot path — only upgrade to WRITE if creation needed.
        cacheLock.read {
            simpleCache?.let { return it }
        }
        // Upgrade to write lock for creation.
        return cacheLock.write {
            // Double-check after acquiring write lock.
            simpleCache?.let { return it }
            val configuredLimitMb = try {
                val prefs = context.applicationContext.getSharedPreferences("streamhub_storage_settings", Context.MODE_PRIVATE)
                prefs.getInt("cache_limit_mb", -1)
            } catch (_: Exception) { -1 }

            val effectiveLimitBytes = if (configuredLimitMb > 0) {
                configuredLimitMb * 1024L * 1024L
            } else {
                // Cap "Unlimited" safely to 25% of free disk space (clamped between 1 GB and 20 GB).
                val usable = runCatching { context.cacheDir.usableSpace }.getOrDefault(0L)
                val quarterFree = (usable / 4L).coerceAtLeast(1L * 1024 * 1024 * 1024L)
                quarterFree.coerceAtMost(20L * 1024 * 1024 * 1024L)
            }

            val evictor = LeastRecentlyUsedCacheEvictor(effectiveLimitBytes)
            cacheDir = File(context.cacheDir, "media_stream_cache").apply { mkdirs() }
            databaseProvider = StandaloneDatabaseProvider(context.applicationContext)
            simpleCache = SimpleCache(cacheDir!!, evictor, databaseProvider!!)
            simpleCache!!
        }
    }

    fun activeReaderCountSnapshot(): Int {
        return cacheLock.read { activeReaderCount }
    }

    fun acquireReader() {
        cacheLock.write {
            activeReaderCount++
            _cacheStateFlow.value =
                if (pendingClearRequest) CacheState.PENDING_CLEAR else CacheState.ACTIVE_READERS
        }
    }

    fun releaseReader() {
        cacheLock.write {
            if (activeReaderCount > 0) activeReaderCount--
            // FIX: If a clear was requested while readers were active, execute it now.
            if (activeReaderCount == 0 && pendingClearRequest) {
                Log.i(TAG, "All readers released — executing deferred cache clear")
                pendingClearRequest = false
                _cacheStateFlow.value = CacheState.IDLE
                // Don't call clearCache here to avoid recursive locking — run inline.
                val cache = simpleCache
                simpleCache = null
                databaseProvider = null
                try { cache?.release() } catch (e: Exception) { Log.e(TAG, "Failed to release cache", e) }
                val dirToDelete = getEffectiveCacheDir()
                cacheDir = null
                if (dirToDelete != null && dirToDelete.exists()) {
                    // Atomically rename inside write lock so any new getCache() creates a clean directory without racing deletion
                    val tombstoneDir = File(dirToDelete.parentFile, "${dirToDelete.name}_deleting_${System.currentTimeMillis()}")
                    val targetDelete = if (dirToDelete.renameTo(tombstoneDir)) tombstoneDir else {
                        runCatching { dirToDelete.deleteRecursively() }
                        null
                    }
                    if (targetDelete != null) {
                        cacheScope.launch {
                            try {
                                targetDelete.deleteRecursively()
                            } catch (e: Exception) { Log.e(TAG, "Failed to delete cache dir", e) }
                        }
                    }
                }
            } else if (activeReaderCount == 0) {
                _cacheStateFlow.value = CacheState.IDLE
            }
        }
    }

    @Volatile private var cachedContext: Context? = null
    private fun getEffectiveCacheDir(): File? {
        return cacheDir ?: cachedContext?.let { File(it.cacheDir, "media_stream_cache") }
    }

    fun clearCache(context: Context): Boolean {
        cachedContext = context.applicationContext
        return cacheLock.write {
            if (activeReaderCount > 0) {
                Log.w(TAG, "Cannot clear cache — $activeReaderCount active readers. Deferring clear.")
                pendingClearRequest = true
                _cacheStateFlow.value = CacheState.PENDING_CLEAR
                return@write false
            }
            val cache = simpleCache
            simpleCache = null
            databaseProvider = null
            try { cache?.release() } catch (e: Exception) { Log.e(TAG, "Failed to release cache", e) }
            try {
                (cacheDir ?: File(context.cacheDir, "media_stream_cache")).deleteRecursively()
            } catch (e: Exception) { Log.e(TAG, "Failed to delete cache dir", e) }
            cacheDir = null
            _cacheStateFlow.value = CacheState.IDLE
            true
        }
    }

    fun removeResource(key: String) {
        cacheLock.write {
            val cache = simpleCache ?: return
            try {
                cache.removeResource(key)
                Log.i(TAG, "Evicted stale cache for resource: $key")
            } catch (e: Exception) {
                Log.w(TAG, "Failed to remove resource $key from cache: ${e.message}")
            }
        }
    }

    fun release() {
        cacheLock.write {
            if (activeReaderCount > 0) {
                Log.w(TAG, "release() called with $activeReaderCount active readers — deferring")
                pendingClearRequest = true
                _cacheStateFlow.value = CacheState.PENDING_CLEAR
                return@write
            }
            val cache = simpleCache
            simpleCache = null
            databaseProvider = null
            cacheDir = null
            try { cache?.release() } catch (e: Exception) { Log.e(TAG, "Failed to release simpleCache", e) }
            _cacheStateFlow.value = CacheState.IDLE
        }
    }
}
