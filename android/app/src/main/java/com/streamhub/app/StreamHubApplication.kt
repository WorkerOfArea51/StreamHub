package com.streamhub.app

/**
 * =====================================================================================
 * WHAT IS THIS FILE?
 * =====================================================================================
 * StreamHubApplication.kt is the global Application subclass for StreamHub.
 *
 * Lifecycle & Startup Responsibilities:
 *  1. App Initialization: Sets up logging, Coil image cache loaders, and lifecycle observers.
 *  2. Process Lifecycle: Monitors foreground/background transitions for memory optimization.
 *  3. Notification Channels: Pre-registers notification channels for downloads and alerts.
 * =====================================================================================
 */

import android.app.Application
import android.content.ComponentCallbacks2
import android.util.Log
import com.streamhub.app.data.AccessGateManager
import com.streamhub.app.data.AdminManager
import com.streamhub.app.data.AppUpdateManager
import com.streamhub.app.data.DownloadManager
import com.streamhub.app.data.HomeScreenLayoutManager
import com.streamhub.app.data.MyListManager
import com.streamhub.app.data.NotificationAlertManager
import com.streamhub.app.data.PlayerSettingsManager
import com.streamhub.app.data.StorageCacheManager
import com.streamhub.app.data.SubtitleSettingsManager
import com.streamhub.app.data.UserStatsManager
import com.streamhub.app.data.WatchHistoryManager
import com.streamhub.app.data.YoutubeStreamExtractor
import com.streamhub.app.player.StreamCacheManager
import com.streamhub.app.player.VideoThumbnailHelper
import com.streamhub.app.ui.theme.ThemeManager
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.ProcessLifecycleOwner
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

class StreamHubApplication : Application(), coil.ImageLoaderFactory {

    companion object {
        private const val TAG = "StreamHubApplication"
        @Volatile
        private var instance: StreamHubApplication? = null

        fun getInstance(): StreamHubApplication = instance ?: error("StreamHubApplication not yet initialized")
    }

    override fun newImageLoader(): coil.ImageLoader {
        return coil.ImageLoader.Builder(this)
            .memoryCache {
                coil.memory.MemoryCache.Builder(this)
                    .maxSizePercent(0.25)
                    .strongReferencesEnabled(true)
                    .build()
            }
            .diskCache {
                coil.disk.DiskCache.Builder()
                    .directory(cacheDir.resolve("image_cache"))
                    .maxSizeBytes(250L * 1024 * 1024)
                    .build()
            }
            .crossfade(true)
            .respectCacheHeaders(false)
            .build()
    }

    private val initScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    @Volatile
    private var lastForegroundTimeMs: Long = System.currentTimeMillis()

    override fun onCreate() {
        super.onCreate()
        instance = this


        if (BuildConfig.DEBUG) {
            android.os.StrictMode.setThreadPolicy(
                android.os.StrictMode.ThreadPolicy.Builder()
                    .detectDiskReads()
                    .detectDiskWrites()
                    .detectNetwork()
                    .penaltyLog()
                    .build()
            )
            android.os.StrictMode.setVmPolicy(
                android.os.StrictMode.VmPolicy.Builder()
                    .detectLeakedSqlLiteObjects()
                    .detectLeakedClosableObjects()
                    .penaltyLog()
                    .build()
            )
        }
        initializeManagers()
        startBackgroundServices()

        // FIX: Track foreground/background transitions WITHOUT releasing caches on every stop.
        // StreamCacheManager is kept warm so video resumes instantly.
        ProcessLifecycleOwner.get().lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onStart(owner: LifecycleOwner) {
                lastForegroundTimeMs = System.currentTimeMillis()
                Log.d(TAG, "App returned to foreground — caches preserved")
                runCatching { DownloadManager.resumeProgressPolling() }
                runCatching { AccessGateManager.checkSessionOnForeground(applicationContext) }
                runCatching { com.streamhub.app.data.BroadcastManager.checkBroadcast() }
                runCatching { com.streamhub.app.data.CloudSyncManager.pullAndMergeAsync(applicationContext) }
                runCatching { com.streamhub.app.data.CloudSyncManager.startForegroundSync(applicationContext) }
                runCatching { com.streamhub.app.data.SearchHistoryManager.refreshGlobalTrending() }
            }

            override fun onStop(owner: LifecycleOwner) {
                val backgroundDuration = System.currentTimeMillis() - lastForegroundTimeMs
                Log.d(TAG, "App moved to background (foreground lasted ${backgroundDuration}ms)")
                // FIX: Only pause download progress polling, do NOT wipe media caches.
                runCatching { DownloadManager.pauseProgressPolling() }
                runCatching { com.streamhub.app.data.CloudSyncManager.stopForegroundSync() }
            }
        })
    }

    @Suppress("DEPRECATION")
    override fun onTrimMemory(level: Int) {
        super.onTrimMemory(level)
        if (level != ComponentCallbacks2.TRIM_MEMORY_UI_HIDDEN && level >= TRIM_MEMORY_RUNNING_LOW) {
            Log.w(TAG, "Low memory detected (level=$level) — evicting thumbnail & image caches")
            runCatching { VideoThumbnailHelper.release() }
            runCatching { coil.Coil.imageLoader(this).memoryCache?.clear() }
            runCatching { com.streamhub.app.data.ThumbnailPrefetchManager.clearHistory() }
            System.gc()
        }
    }

    /**
     * Public entry-point for explicit cache flush — called ONLY from the user-initiated
     * "Clear Cache" button in StorageManagementScreen, never automatically on app switch.
     */
    fun performEmergencyCacheFlush() {
        Log.w(TAG, "Emergency cache flush invoked by user/system pressure")
        runCatching { StreamCacheManager.release() }
        runCatching { DownloadManager.pauseProgressPolling() }
        runCatching { com.streamhub.app.data.CatalogCacheManager.clearCache(this) }
    }

    private fun initializeManagers() {
        // Critical for initial UI shell, theme, and gate check (synchronous)
        runCatching { ThemeManager.init(applicationContext) }
            .onFailure { Log.e(TAG, "ThemeManager.init failed", it) }
        runCatching { AccessGateManager.init(applicationContext) }
            .onFailure { Log.e(TAG, "AccessGateManager.init failed", it) }
        runCatching { AdminManager.init(applicationContext) }
            .onFailure { Log.e(TAG, "AdminManager.init failed", it) }
        runCatching { PlayerSettingsManager.init(applicationContext) }
            .onFailure { Log.e(TAG, "PlayerSettingsManager.init failed", it) }
        runCatching { com.streamhub.app.data.TrackPreferenceManager.init(applicationContext) }
            .onFailure { Log.e(TAG, "TrackPreferenceManager.init failed", it) }

        // Non-critical background managers: loaded asynchronously on Dispatchers.IO
        // Keeps Main Thread 100% free of disk I/O and JSON parsing for 120fps Splash Screen animation
        initScope.launch {
            runCatching { MyListManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "MyListManager.init failed", it) }
            runCatching { WatchHistoryManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "WatchHistoryManager.init failed", it) }
            runCatching { com.streamhub.app.data.SearchHistoryManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "SearchHistoryManager.init failed", it) }
            runCatching { SubtitleSettingsManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "SubtitleSettingsManager.init failed", it) }
            runCatching { HomeScreenLayoutManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "HomeScreenLayoutManager.init failed", it) }
            runCatching { com.streamhub.app.data.DownloadSettingsManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "DownloadSettingsManager.init failed", it) }
            runCatching { DownloadManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "DownloadManager.init failed", it) }
            runCatching { UserStatsManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "UserStatsManager.init failed", it) }
            runCatching { YoutubeStreamExtractor.init(applicationContext) }
                .onFailure { Log.e(TAG, "YoutubeStreamExtractor.init failed", it) }
            runCatching { StorageCacheManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "StorageCacheManager.init failed", it) }
            runCatching { com.streamhub.app.data.NotificationInboxManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "NotificationInboxManager.init failed", it) }
            runCatching { com.streamhub.app.data.NotificationAlertManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "NotificationAlertManager.init failed", it) }
            runCatching { com.streamhub.app.data.BroadcastManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "BroadcastManager.init failed", it) }
            runCatching { com.streamhub.app.data.UserProfileManager.init(applicationContext) }
                .onFailure { Log.e(TAG, "UserProfileManager.init failed", it) }
            com.streamhub.app.data.CloudSyncManager.notifyManagersReady()
            runCatching { com.streamhub.app.data.CloudSyncManager.initAndSync(applicationContext) }
                .onFailure { Log.e(TAG, "CloudSyncManager.initAndSync failed", it) }
            runCatching { com.streamhub.app.data.SearchHistoryManager.refreshGlobalTrending() }
                .onFailure { Log.e(TAG, "SearchHistoryManager.refreshGlobalTrending failed", it) }

        }
    }

    private fun startBackgroundServices() {
        initScope.launch {
            runCatching {
                val vName = try {
                    packageManager.getPackageInfo(packageName, 0).versionName ?: BuildConfig.VERSION_NAME
                } catch (_: Exception) { BuildConfig.VERSION_NAME }
                val vCode = try {
                    if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.P) {
                        packageManager.getPackageInfo(packageName, 0).longVersionCode
                    } else {
                        @Suppress("DEPRECATION")
                        packageManager.getPackageInfo(packageName, 0).versionCode.toLong()
                    }
                } catch (_: Exception) { BuildConfig.VERSION_CODE.toLong() }

                AppUpdateManager.init(applicationContext)
                AppUpdateManager.checkForUpdate(
                    currentVersionCode = vCode,
                    currentVersionName = vName
                )
            }.onFailure { Log.e(TAG, "AppUpdateManager.checkForUpdate failed", it) }
        }
    }
}
