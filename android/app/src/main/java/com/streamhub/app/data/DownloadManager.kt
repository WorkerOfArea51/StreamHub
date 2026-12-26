package com.streamhub.app.data

import android.app.DownloadManager as SystemDownloadManager
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.SharedPreferences
import android.database.Cursor
import android.net.Uri
import android.os.Environment
import android.os.StatFs
import android.util.Log
import com.streamhub.app.data.models.Episode
import com.streamhub.app.data.models.MediaItem
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

sealed class StorageCheckResult {
    data class Available(val freeMb: Double, val totalMb: Double) : StorageCheckResult()
    data class Insufficient(val freeMb: Double, val requiredMb: Double) : StorageCheckResult()
    data class Error(val message: String) : StorageCheckResult()
}

data class DownloadedItem(
    val mediaId: String,
    val mediaTitle: String,
    val posterUrl: String,
    val episodeIndex: Int,
    val episodeTitle: String,
    val localFilePath: String,
    val fileSizeMb: Double = 0.0,
    val downloadId: Long = -1L,
    val progressPercent: Int = 0,
    val isCompleted: Boolean = false,
    val isPaused: Boolean = false,
    val isUserPaused: Boolean = false,
    val isCanceled: Boolean = false,
    val isQueued: Boolean = false,
    val isFailed: Boolean = false,
    val errorMessage: String = "",
    val streamUrl: String = "",
    // FIX: Persist already-downloaded byte count for true HTTP Range resume.
    val resumeFromBytes: Long = 0L,
    // Timestamp when download reached 100% completion (for TTL retention calculations)
    val completedAt: Long = 0L
)

object DownloadManager {

    private const val TAG = "DownloadManager"
    private const val PREFS_NAME = "streamhub_downloads_prefs"
    private val FILENAME_SANITIZE_REGEX = Regex("[^a-zA-Z0-9]")
    private const val KEY_DOWNLOADS_LIST = "downloads_json"
    private const val KEY_CUSTOM_DOWNLOAD_PATH = "custom_download_path"
    private const val KEY_CUSTOM_SCREENSHOT_PATH = "custom_screenshot_path"
    private const val PROGRESS_POLL_INTERVAL_MS = 2000L

    private var prefs: SharedPreferences? = null
    private var systemDownloadManager: SystemDownloadManager? = null
    private var appContext: Context? = null

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val queueMutex = Mutex()
    private val queueLock = Any()
    private val videoExtensions = setOf("mkv", "mp4", "webm", "m4v", "avi", "mov", "ts")
    private var progressPollJob: Job? = null
    private var completionReceiver: BroadcastReceiver? = null

    fun getDownloadKey(mediaId: String, episodeIndex: Int): String = "${mediaId}_${episodeIndex}"

    fun getNotificationId(mediaId: String, episodeIndex: Int): Long {
        return ((mediaId.hashCode().toLong() and 0x7FFFFFL) * 10000L) + episodeIndex.coerceIn(0, 9999)
    }

    private val _downloads = MutableStateFlow<List<DownloadedItem>>(emptyList())
    val downloads: StateFlow<List<DownloadedItem>> = _downloads.asStateFlow()

    private val _customDownloadPath = MutableStateFlow("")
    val customDownloadPath: StateFlow<String> = _customDownloadPath.asStateFlow()

    private val _customScreenshotPath = MutableStateFlow("")
    val customScreenshotPath: StateFlow<String> = _customScreenshotPath.asStateFlow()

    fun init(context: Context) {
        if (prefs != null) return
        appContext = context.applicationContext
        prefs = appContext?.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        systemDownloadManager = appContext?.getSystemService(Context.DOWNLOAD_SERVICE) as? SystemDownloadManager

        _customDownloadPath.value = prefs?.getString(KEY_CUSTOM_DOWNLOAD_PATH, "") ?: ""
        _customScreenshotPath.value = prefs?.getString(KEY_CUSTOM_SCREENSHOT_PATH, "") ?: ""

        loadFromDisk(context)
        registerCompletionReceiver()
        enforceDownloadTtlPolicy()
        if (_downloads.value.any { !it.isCompleted && !it.isPaused && !it.isFailed && it.downloadId != -1L && it.downloadId != getNotificationId(it.mediaId, it.episodeIndex) }) {
            startProgressPolling()
        }
        if (!hasActiveDownload() && _downloads.value.any { it.isQueued && !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isFailed }) {
            processNextQueuedDownload(context)
        }
    }

    fun addOrUpdateDownload(item: DownloadedItem) {
        _downloads.update { currentList ->
            val mutableList = currentList.toMutableList()
            mutableList.removeAll { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
            mutableList.add(item)
            mutableList
        }
    }

    /**
     * FIX: Use RECEIVER_EXPORTED on Android 13+ so ACTION_DOWNLOAD_COMPLETE actually fires.
     * Previously RECEIVER_NOT_EXPORTED silently dropped the broadcast on Android 14.
     */
    private fun registerCompletionReceiver() {
        val ctx = appContext ?: return
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                if (intent.action == SystemDownloadManager.ACTION_DOWNLOAD_COMPLETE) {
                    val completedId = intent.getLongExtra(SystemDownloadManager.EXTRA_DOWNLOAD_ID, -1L)
                    if (completedId == -1L) return
                    onDownloadCompleted(completedId)
                }
            }
        }
        val flags = if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.TIRAMISU) {
            androidx.core.content.ContextCompat.RECEIVER_EXPORTED
        } else {
            androidx.core.content.ContextCompat.RECEIVER_NOT_EXPORTED
        }
        androidx.core.content.ContextCompat.registerReceiver(
            ctx,
            receiver,
            IntentFilter(SystemDownloadManager.ACTION_DOWNLOAD_COMPLETE),
            flags
        )
        completionReceiver = receiver
    }

    private fun onDownloadCompleted(completedId: Long) {
        scope.launch {
            _downloads.update { currentList ->
                val mutableList = currentList.toMutableList()
                val index = mutableList.indexOfFirst { it.downloadId == completedId }
                if (index != -1) {
                    val item = mutableList[index]
                    val file = File(item.localFilePath)
                    val realSizeMb = if (file.exists()) file.length() / (1024.0 * 1024.0) else item.fileSizeMb
                    mutableList[index] = item.copy(
                        progressPercent = 100,
                        isCompleted = true,
                        isPaused = false,
                        isQueued = false,
                        isFailed = false,
                        errorMessage = "",
                        fileSizeMb = realSizeMb,
                        resumeFromBytes = 0L,
                        completedAt = System.currentTimeMillis()
                    )
                    appContext?.let { ctx ->
                        DownloadNotificationHelper.showCompleted(
                            context = ctx,
                            downloadId = completedId,
                            mediaTitle = item.mediaTitle,
                            episodeTitle = item.episodeTitle
                        )
                    }
                }
                mutableList
            }
            saveToDisk()
        syncForegroundService()
            appContext?.let { processNextQueuedDownload(it) }
        }
    }

    @Synchronized
    private fun startProgressPolling() {
        if (progressPollJob?.isActive == true) return
        progressPollJob = scope.launch {
            while (isActive) {
                pollActiveDownloads()
                delay(PROGRESS_POLL_INTERVAL_MS)
            }
        }
    }

    /**
     * FIX: pauseProgressPolling() — called by StreamHubApplication.onStop instead of cleanup().
     * Stops the polling coroutine (CPU cost) without unregistering the completion receiver,
     * so downloads still complete in the background and the UI is updated when app returns.
     */
    @Synchronized
    fun pauseProgressPolling() {
        progressPollJob?.cancel()
        progressPollJob = null
        Log.i(TAG, "Progress polling paused (receiver still active)")
    }

    /**
     * FIX: resumeProgressPolling() — called by StreamHubApplication.onStart to resume polling
     * if active downloads are present.
     */
    fun resumeProgressPolling() {
        if (_downloads.value.any { !it.isCompleted && !it.isPaused && it.downloadId != -1L && it.downloadId != getNotificationId(it.mediaId, it.episodeIndex) }) {
            startProgressPolling()
            Log.i(TAG, "Legacy progress polling resumed")
        }
    }

    private fun pollActiveDownloads() {
        val dm = systemDownloadManager ?: return
        val activeItems = _downloads.value.filter { 
            !it.isCompleted && !it.isPaused && it.downloadId != -1L && it.downloadId != getNotificationId(it.mediaId, it.episodeIndex) 
        }
        if (activeItems.isEmpty()) {
            progressPollJob?.cancel()
            progressPollJob = null
            return
        }

        for (item in activeItems) {
            try {
                val query = SystemDownloadManager.Query().setFilterById(item.downloadId)
                val cursor: Cursor? = dm.query(query)
                cursor?.use {
                    if (it.moveToFirst()) {
                        val bytesDownloaded = it.getLong(it.getColumnIndexOrThrow(SystemDownloadManager.COLUMN_BYTES_DOWNLOADED_SO_FAR))
                        val bytesTotal = it.getLong(it.getColumnIndexOrThrow(SystemDownloadManager.COLUMN_TOTAL_SIZE_BYTES))

                        val progress = if (bytesTotal > 0) {
                            ((bytesDownloaded * 100) / bytesTotal).toInt().coerceIn(0, 100)
                        } else 0
                        val currentSizeMb = bytesDownloaded / (1024.0 * 1024.0)

                        _downloads.update { list ->
                            val mutableList = list.toMutableList()
                            val index = mutableList.indexOfFirst { it.downloadId == item.downloadId }
                            if (index != -1) {
                                mutableList[index] = mutableList[index].copy(
                                    progressPercent = progress,
                                    fileSizeMb = if (bytesTotal > 0) bytesTotal / (1024.0 * 1024.0) else currentSizeMb,
                                    resumeFromBytes = bytesDownloaded
                                )
                            }
                            mutableList
                        }

                        appContext?.let { ctx ->
                            DownloadNotificationHelper.showProgress(
                                context = ctx,
                                downloadId = item.downloadId,
                                mediaId = item.mediaId,
                                episodeIndex = item.episodeIndex,
                                mediaTitle = item.mediaTitle,
                                episodeTitle = item.episodeTitle,
                                progressPercent = progress,
                                downloadedMb = currentSizeMb,
                                totalMb = if (bytesTotal > 0) bytesTotal / (1024.0 * 1024.0) else 0.0
                            )
                        }
                    }
                }
            } catch (e: Exception) {
                Log.w(TAG, "Progress poll failed for downloadId=${item.downloadId}: ${e.message}")
            }
        }
    }

    fun setCustomScreenshotPath(path: String) {
        val cleanPath = if (path.startsWith("content://")) "" else path
        _customScreenshotPath.value = cleanPath
        prefs?.edit()?.putString(KEY_CUSTOM_SCREENSHOT_PATH, cleanPath)?.apply()
    }

    fun getEffectiveDownloadDir(context: Context): File {
        val custom = _customDownloadPath.value
        if (custom.isNotBlank() && !custom.startsWith("content://")) {
            val customDir = File(custom)
            // FIX: Verify the path is writable before returning it.
            if (customDir.exists() || customDir.mkdirs()) {
                if (customDir.canWrite()) return customDir
                Log.w(TAG, "Custom download dir not writable: $custom — falling back to default")
            }
        }
        val externalDir = context.getExternalFilesDir(Environment.DIRECTORY_MOVIES)
        val defaultDir = if (externalDir != null) {
            File(externalDir, "StreamHub")
        } else {
            File(context.filesDir, "StreamHub")
        }
        if (!defaultDir.exists()) defaultDir.mkdirs()
        return defaultDir
    }

    /**
     * Storage Pre-Allocation & Headroom Check:
     * Validates if there is enough free disk space for the download plus a 150 MB safety margin.
     */
    fun checkStorageAvailability(context: Context, requiredMb: Double = 350.0): StorageCheckResult {
        return try {
            val downloadsDir = getEffectiveDownloadDir(context)
            if (!downloadsDir.exists() && !downloadsDir.mkdirs()) {
                return StorageCheckResult.Error("Cannot access download storage directory")
            }
            val stat = StatFs(downloadsDir.absolutePath)
            val freeBytes = stat.availableBlocksLong * stat.blockSizeLong
            val totalBytes = stat.blockCountLong * stat.blockSizeLong
            val freeMb = freeBytes / (1024.0 * 1024.0)
            val totalMb = totalBytes / (1024.0 * 1024.0)

            val safetyThresholdMb = requiredMb + 150.0

            if (freeMb < safetyThresholdMb) {
                StorageCheckResult.Insufficient(freeMb = freeMb, requiredMb = safetyThresholdMb)
            } else {
                StorageCheckResult.Available(freeMb = freeMb, totalMb = totalMb)
            }
        } catch (e: Exception) {
            Log.e(TAG, "Storage check failed", e)
            StorageCheckResult.Error(e.message ?: "Unknown storage error")
        }
    }

    fun getEffectiveScreenshotDir(context: Context): File {
        val custom = _customScreenshotPath.value
        if (custom.isNotBlank() && !custom.startsWith("content://")) {
            val customDir = File(custom)
            if ((customDir.exists() || customDir.mkdirs()) && customDir.canWrite()) {
                return customDir
            }
        }
        val externalDir = context.getExternalFilesDir(Environment.DIRECTORY_PICTURES)
        val defaultDir = if (externalDir != null) {
            File(externalDir, "StreamHub_Screenshots")
        } else {
            File(context.filesDir, "StreamHub_Screenshots")
        }
        if (!defaultDir.exists()) defaultDir.mkdirs()
        return defaultDir
    }

    private fun loadFromDisk(context: Context) {
        val jsonStr = prefs?.getString(KEY_DOWNLOADS_LIST, "[]") ?: "[]"
        val list = mutableListOf<DownloadedItem>()

        try {
            var changed = false
            val array = JSONArray(jsonStr)
            for (i in 0 until array.length()) {
                val obj = array.getJSONObject(i)
                val mediaId = obj.getString("mediaId")
                val episodeIndex = obj.optInt("episodeIndex", 0)
                val filePath = obj.optString("localFilePath", "")
                val file = File(filePath)
                val partFile = File("$filePath.part")
                val realSizeMb = if (file.exists()) file.length() / (1024.0 * 1024.0) else 0.0

                val savedCompletedAt = obj.optLong("completedAt", 0L)
                val effectiveCompletedAt = if (savedCompletedAt > 0L) savedCompletedAt else if (file.exists()) file.lastModified() else 0L

                var isCompleted = obj.optBoolean("isCompleted", false)
                var isPaused = obj.optBoolean("isPaused", false)
                val isCanceled = obj.optBoolean("isCanceled", false)
                var isQueued = obj.optBoolean("isQueued", false)
                var isFailed = obj.optBoolean("isFailed", false)
                val errorMessage = obj.optString("errorMessage", "")
                val isUserPaused = obj.optBoolean("isUserPaused", isPaused && errorMessage.isBlank())
                var downloadId = obj.optLong("downloadId", -1L)
                var resumeFromBytes = obj.optLong("resumeFromBytes", 0L)
                var progressPercent = obj.optInt("progressPercent", 0)

                // Reconcile externally deleted completed files & interrupted in-process HTTP Range downloads after process kill
                if (isCompleted && !file.exists()) {
                    isCompleted = false
                    isPaused = true
                    isQueued = false
                    progressPercent = 0
                    resumeFromBytes = if (partFile.exists()) partFile.length() else 0L
                    downloadId = -1L
                    changed = true
                } else if (!isCompleted && !isPaused && !isCanceled && !isQueued && !isFailed &&
                    downloadId == getNotificationId(mediaId, episodeIndex)
                ) {
                    isPaused = true
                    downloadId = -1L
                    if (partFile.exists()) resumeFromBytes = partFile.length()
                    changed = true
                }

                list.add(
                    DownloadedItem(
                        mediaId = mediaId,
                        mediaTitle = obj.getString("mediaTitle"),
                        posterUrl = obj.optString("posterUrl", ""),
                        episodeIndex = episodeIndex,
                        episodeTitle = obj.optString("episodeTitle", "Episode 1"),
                        localFilePath = filePath,
                        fileSizeMb = if (realSizeMb > 0) realSizeMb else obj.optDouble("fileSizeMb", 0.0),
                        downloadId = downloadId,
                        progressPercent = progressPercent,
                        isCompleted = isCompleted,
                        isPaused = isPaused,
                        isUserPaused = isUserPaused,
                        isCanceled = isCanceled,
                        isQueued = isQueued,
                        isFailed = isFailed,
                        errorMessage = errorMessage,
                        streamUrl = obj.optString("streamUrl", ""),
                        resumeFromBytes = resumeFromBytes,
                        completedAt = effectiveCompletedAt
                    )
                )
            }
            _downloads.value = list
            if (changed) saveToDisk()
            return
        } catch (e: Exception) {
            Log.e(TAG, "Error parsing downloads JSON", e)
        }

        _downloads.value = list
    }

    @Synchronized
    private fun saveToDisk() {
        val array = JSONArray()
        for (item in _downloads.value) {
            val obj = JSONObject().apply {
                put("mediaId", item.mediaId)
                put("mediaTitle", item.mediaTitle)
                put("posterUrl", item.posterUrl)
                put("episodeIndex", item.episodeIndex)
                put("episodeTitle", item.episodeTitle)
                put("localFilePath", item.localFilePath)
                put("fileSizeMb", item.fileSizeMb)
                put("downloadId", item.downloadId)
                put("progressPercent", item.progressPercent)
                put("isCompleted", item.isCompleted)
                put("isPaused", item.isPaused)
                put("isUserPaused", item.isUserPaused)
                put("isCanceled", item.isCanceled)
                put("isQueued", item.isQueued)
                put("isFailed", item.isFailed)
                put("errorMessage", item.errorMessage)
                // FIX: Persist streamUrl AS-IS — Telegram CDN tokens are required for resume.
                put("streamUrl", item.streamUrl)
                put("resumeFromBytes", item.resumeFromBytes)
                put("completedAt", item.completedAt)
            }
            array.put(obj)
        }
        prefs?.edit()?.putString(KEY_DOWNLOADS_LIST, array.toString())?.apply()
    }

    fun hasActiveDownload(): Boolean {
        return _downloads.value.any { 
            !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isQueued && !it.isFailed
        }
    }

    private fun syncForegroundService(context: Context? = appContext) {
        val ctx = context ?: return
        val active = _downloads.value.firstOrNull {
            !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isQueued && !it.isFailed
        }
        if (active != null) {
            DownloadForegroundService.start(ctx, active.mediaTitle)
        } else {
            DownloadForegroundService.stop(ctx)
        }
    }

    fun processNextQueuedDownload(context: Context) {
        val promotedItem: DownloadedItem = synchronized(queueLock) {
            if (hasActiveDownload()) {
                Log.d(TAG, "processNextQueuedDownload: an active download is already in progress")
                return
            }

            val nextItem = _downloads.value.firstOrNull { 
                it.isQueued && !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isFailed
            } ?: return

            Log.i(TAG, "Promoting queued item to active: ${nextItem.mediaTitle} (Ep ${nextItem.episodeIndex + 1})")

            _downloads.update { currentList ->
                val mutableList = currentList.toMutableList()
                val index = mutableList.indexOfFirst { it.mediaId == nextItem.mediaId && it.episodeIndex == nextItem.episodeIndex }
                if (index != -1) {
                    mutableList[index] = mutableList[index].copy(isQueued = false, isFailed = false, errorMessage = "")
                }
                mutableList
            }
            saveToDisk()
        syncForegroundService()
            nextItem.copy(isQueued = false, isFailed = false, errorMessage = "")
        }

        resumeDownload(promotedItem, context)
    }

    fun enqueueBatch(context: Context, mediaItem: MediaItem, episodeIndices: List<Int>) {
        if (episodeIndices.isEmpty()) return
        val appCtx = context.applicationContext ?: context
        scope.launch(Dispatchers.IO) {
            queueMutex.withLock {
                for (index in episodeIndices) {
                    if (isDownloaded(mediaItem.id, index)) continue
                    val alreadyInFlight = _downloads.value.any { 
                        it.mediaId == mediaItem.id && it.episodeIndex == index &&
                        !it.isCompleted && !it.isPaused && !it.isFailed
                    }
                    if (alreadyInFlight) continue

                    startDownloadInternal(appCtx, mediaItem, index)
                }
            }
        }
    }

    fun startDownload(context: Context, mediaItem: MediaItem, episodeIndex: Int) {
        val appCtx = context.applicationContext ?: context
        scope.launch(Dispatchers.IO) {
            queueMutex.withLock {
                startDownloadInternal(appCtx, mediaItem, episodeIndex)
            }
        }
    }

    private suspend fun startDownloadInternal(context: Context, mediaItem: MediaItem, episodeIndex: Int) {
        val episode = mediaItem.episodes.getOrNull(episodeIndex) ?: return
        val rawUrl = episode.streamUrl.ifEmpty { episode.mirrorStreamUrl.ifEmpty { episode.fileId } }
        if (rawUrl.isBlank()) {
            Log.w(TAG, "Cannot download: streamUrl is blank")
            return
        }

        val resolvedUrl = try {
            if (rawUrl.startsWith("http://") || rawUrl.startsWith("https://")) {
                if (rawUrl.contains("t.me/")) {
                    StreamLinkResolver.resolveAsync(rawUrl)
                } else {
                    // Downloads deliberately target the /dl/ (attachment) endpoint,
                    // while the PLAYER uses /stream/ (inline).
                    StreamLinkResolver.toDownloadUrl(rawUrl)
                }
            } else {
                StreamLinkResolver.resolveAsync(rawUrl)
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed to resolve download URL: $rawUrl", e)
            rawUrl
        }

        if (resolvedUrl.isBlank()) {
            Log.w(TAG, "Cannot download blank resolved URL")
            return
        }

        val isMovie = mediaItem.category.equals("Movie", ignoreCase = true) ||
                      mediaItem.category.equals("Movies", ignoreCase = true) ||
                      mediaItem.type.equals("Movie", ignoreCase = true)
        val estimatedMb = if (isMovie) 900.0 else 350.0

        // Pre-Allocation & Free Space Validation
        when (val storageCheck = checkStorageAvailability(context, estimatedMb)) {
            is StorageCheckResult.Insufficient -> {
                val msg = "⚠️ Low Storage: Only ${storageCheck.freeMb.toInt()} MB free. At least ${storageCheck.requiredMb.toInt()} MB required."
                Log.e(TAG, msg)
                withContext(Dispatchers.Main) {
                    android.widget.Toast.makeText(context, msg, android.widget.Toast.LENGTH_LONG).show()
                }
                return
            }
            is StorageCheckResult.Error -> {
                val msg = "Storage Error: ${storageCheck.message}"
                Log.e(TAG, msg)
                withContext(Dispatchers.Main) {
                    android.widget.Toast.makeText(context, msg, android.widget.Toast.LENGTH_LONG).show()
                }
                return
            }
            is StorageCheckResult.Available -> {
                Log.i(TAG, "Storage pre-allocated & verified: ${storageCheck.freeMb.toInt()} MB free (Estimated: ${estimatedMb.toInt()} MB)")
            }
        }

        val downloadsDir = getEffectiveDownloadDir(context)
        val fileExt = extractFileExtension(resolvedUrl, rawUrl, mediaItem.title)
        val cleanTitle = mediaItem.title
            .removeSuffix(".mkv").removeSuffix(".mp4").removeSuffix(".webm").removeSuffix(".avi")
            .removeSuffix(".MKV").removeSuffix(".MP4").removeSuffix(".WEBM").removeSuffix(".AVI")
            .replace(FILENAME_SANITIZE_REGEX, "_")
            .trim('_')
            .take(64)
            .trim('_')
            .ifBlank { "Media" }
        val idSuffix = if (mediaItem.id.isNotBlank()) "_${mediaItem.id.takeLast(6)}" else ""
        val fileName = if (isMovie && mediaItem.episodes.size <= 1) {
            "${cleanTitle}${idSuffix}.$fileExt"
        } else if (isMovie) {
            "${cleanTitle}${idSuffix}_S${episodeIndex + 1}.$fileExt"
        } else {
            "${cleanTitle}${idSuffix}_Ep${episodeIndex + 1}.$fileExt"
        }
        val targetFile = File(downloadsDir, fileName)
        val epTitle = if (isMovie) mediaItem.title else (episode.title.ifEmpty { "Episode ${episodeIndex + 1}" })

        // Handle local file
        if (resolvedUrl.startsWith("/") || File(resolvedUrl).exists()) {
            val sourceFile = File(resolvedUrl)
            if (sourceFile.exists() && sourceFile.length() > 0L) {
                val actualExt = sourceFile.extension.ifBlank { fileExt }
                val finalTargetName = if (isMovie) "${cleanTitle}${idSuffix}.$actualExt" else "${cleanTitle}${idSuffix}_Ep${episodeIndex + 1}.$actualExt"
                val finalTarget = File(downloadsDir, finalTargetName)
                try {
                    if (sourceFile.absolutePath != finalTarget.absolutePath) {
                        sourceFile.copyTo(finalTarget, overwrite = true)
                    }
                } catch (e: Exception) {
                    Log.e(TAG, "Failed copying completed local file to target: ${finalTarget.absolutePath}", e)
                }
                val effectiveFile = if (finalTarget.exists()) finalTarget else sourceFile
                val sizeMb = effectiveFile.length() / (1024.0 * 1024.0)
                val notifId = getNotificationId(mediaItem.id, episodeIndex)
                val newItem = DownloadedItem(
                    mediaId = mediaItem.id,
                    mediaTitle = mediaItem.title,
                    posterUrl = mediaItem.posterUrl,
                    episodeIndex = episodeIndex,
                    episodeTitle = epTitle,
                    localFilePath = effectiveFile.absolutePath,
                    fileSizeMb = sizeMb,
                    downloadId = notifId,
                    progressPercent = 100,
                    isCompleted = true,
                    isPaused = false,
                    isQueued = false,
                    streamUrl = rawUrl,
                    completedAt = System.currentTimeMillis()
                )
                _downloads.update { currentList ->
                    val mutableList = currentList.toMutableList()
                    mutableList.removeAll { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }
                    mutableList.add(newItem)
                    mutableList
                }
                saveToDisk()
        syncForegroundService()
                Log.i(TAG, "Attached completed download for ${mediaItem.title}: ${effectiveFile.absolutePath} (${sizeMb} MB)")
                processNextQueuedDownload(context)
                return
            }
        }

        if (!resolvedUrl.startsWith("http://") && !resolvedUrl.startsWith("https://")) {
            Log.w(TAG, "Cannot download non-HTTP URL: $resolvedUrl")
            return
        }

        val partFile = File(downloadsDir, "$fileName.part")
        val notifId = getNotificationId(mediaItem.id, episodeIndex)
        val key = getDownloadKey(mediaItem.id, episodeIndex)

        val (isAnotherActive, newItem, initialBytes) = synchronized(queueLock) {
            val existing = _downloads.value.firstOrNull { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }
            if (existing != null && (existing.isCompleted || (!existing.isPaused && !existing.isFailed))) {
                if (existing.isCompleted && File(existing.localFilePath).exists()) return
                if (!existing.isCompleted) return
            }

            val anotherActive = hasActiveDownload()
            val wifiBlocked = DownloadSettingsManager.settingsFlow.value.downloadOverWifiOnly && !NetworkMonitor.isWifiConnected(context)
            val bytes = if (partFile.exists()) partFile.length() else 0L

            val created = DownloadedItem(
                mediaId = mediaItem.id,
                mediaTitle = mediaItem.title,
                posterUrl = mediaItem.posterUrl,
                episodeIndex = episodeIndex,
                episodeTitle = epTitle,
                localFilePath = targetFile.absolutePath,
                fileSizeMb = estimatedMb,
                downloadId = notifId,
                progressPercent = if (estimatedMb > 0) ((bytes * 100.0) / (estimatedMb * 1024.0 * 1024.0)).toInt().coerceIn(0, 99) else 0,
                isCompleted = false,
                isPaused = wifiBlocked && !anotherActive,
                isUserPaused = false,
                isQueued = anotherActive,
                isFailed = false,
                errorMessage = if (wifiBlocked && !anotherActive) "Waiting for Wi-Fi connection" else "",
                streamUrl = resolvedUrl,
                resumeFromBytes = bytes
            )

            _downloads.update { currentList ->
                val mutableList = currentList.toMutableList()
                mutableList.removeAll { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }
                mutableList.add(created)
                mutableList
            }
            saveToDisk()
        syncForegroundService()
            Triple(anotherActive || wifiBlocked, created, bytes)
        }

        if (isAnotherActive) {
            Log.i(TAG, "Active download in progress; enqueued ${mediaItem.title} Ep ${episodeIndex + 1}")
            return
        }

        appContext?.let { ctx ->
            DownloadNotificationHelper.showProgress(
                context = ctx,
                downloadId = notifId,
                mediaId = mediaItem.id,
                episodeIndex = episodeIndex,
                mediaTitle = mediaItem.title,
                episodeTitle = epTitle,
                progressPercent = newItem.progressPercent,
                downloadedMb = initialBytes / (1024.0 * 1024.0),
                totalMb = estimatedMb
            )
            syncForegroundService(ctx)
        }

        HttpRangeResumeEngine.download(
            key = key,
            url = resolvedUrl,
            partFile = partFile,
            targetFile = targetFile,
            client = com.streamhub.app.data.api.SharedHttpClient.downloadClient,
            context = context,
            onProgress = { percent, writtenBytes, totalBytes ->
                val currentMb = writtenBytes / (1024.0 * 1024.0)
                val totalMb = if (totalBytes > 0) totalBytes / (1024.0 * 1024.0) else 0.0
                _downloads.update { currentList ->
                    val mutableList = currentList.toMutableList()
                    val index = mutableList.indexOfFirst { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }
                    if (index != -1 && !mutableList[index].isCompleted) {
                        mutableList[index] = mutableList[index].copy(
                            progressPercent = percent,
                            fileSizeMb = if (totalMb > 0) totalMb else mutableList[index].fileSizeMb,
                            resumeFromBytes = writtenBytes
                        )
                    }
                    mutableList
                }
                appContext?.let { ctx ->
                    DownloadNotificationHelper.showProgress(
                        context = ctx,
                        downloadId = notifId,
                        mediaId = mediaItem.id,
                        episodeIndex = episodeIndex,
                        mediaTitle = mediaItem.title,
                        episodeTitle = epTitle,
                        progressPercent = percent,
                        downloadedMb = currentMb,
                        totalMb = totalMb
                    )
                }
            },
            onFinished = { result ->
                if (result.completed && result.error == null) {
                    val finalFile = if (targetFile.exists()) targetFile else partFile
                    val realMb = if (finalFile.exists()) finalFile.length() / (1024.0 * 1024.0) else (result.bytesWritten / (1024.0 * 1024.0))
                    _downloads.update { currentList ->
                        val mutableList = currentList.toMutableList()
                        val index = mutableList.indexOfFirst { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }
                        if (index != -1) {
                            mutableList[index] = mutableList[index].copy(
                                localFilePath = finalFile.absolutePath,
                                progressPercent = 100,
                                isCompleted = true,
                                isPaused = false,
                                isUserPaused = false,
                                isQueued = false,
                                isFailed = false,
                                errorMessage = "",
                                resumeFromBytes = 0L,
                                fileSizeMb = realMb,
                                completedAt = System.currentTimeMillis()
                            )
                        }
                        mutableList
                    }
                    saveToDisk()
        syncForegroundService()
                    appContext?.let { ctx ->
                        DownloadNotificationHelper.showCompleted(
                            context = ctx,
                            downloadId = notifId,
                            mediaTitle = mediaItem.title,
                            episodeTitle = epTitle
                        )
                        processNextQueuedDownload(ctx)
                        syncForegroundService(ctx)
                    }
                } else if (!result.completed && result.error != "cancelled") {
                    val errText = result.error?.takeIf { it.isNotBlank() } ?: "Download interrupted"
                    Log.w(TAG, "Download interrupted for ${mediaItem.title}: $errText")
                    _downloads.update { currentList ->
                        val mutableList = currentList.toMutableList()
                        val index = mutableList.indexOfFirst { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }
                        if (index != -1) {
                            mutableList[index] = mutableList[index].copy(
                                isPaused = false,
                                isQueued = false,
                                isFailed = true,
                                errorMessage = errText,
                                downloadId = -1L,
                                resumeFromBytes = result.bytesWritten
                            )
                        }
                        mutableList
                    }
                    saveToDisk()
        syncForegroundService()
                    appContext?.let { ctx ->
                        val currentPercent = _downloads.value.firstOrNull { it.mediaId == mediaItem.id && it.episodeIndex == episodeIndex }?.progressPercent ?: 0
                        DownloadNotificationHelper.showPaused(
                            context = ctx,
                            downloadId = notifId,
                            mediaId = mediaItem.id,
                            episodeIndex = episodeIndex,
                            mediaTitle = mediaItem.title,
                            episodeTitle = epTitle,
                            progressPercent = currentPercent
                        )
                        processNextQueuedDownload(ctx)
                        syncForegroundService(ctx)
                    }
                }
            }
        )
    }

    fun pauseDownload(item: DownloadedItem, processQueue: Boolean = true, userInitiated: Boolean = true) {
        val current = _downloads.value.firstOrNull { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
        if (current?.isCompleted == true || item.isCompleted) {
            Log.i(TAG, "Ignoring pauseDownload for already-completed item: ${item.mediaTitle}")
            return
        }
        val key = getDownloadKey(item.mediaId, item.episodeIndex)
        HttpRangeResumeEngine.cancel(key)

        val targetFile = File(item.localFilePath)
        val partFile = File(item.localFilePath + ".part")

        // CRITICAL FIX: GUARD the partial file BEFORE systemDownloadManager.remove().
        // The OS unlinks the destination on remove() — measuring first only fixed the
        // bookkeeping, not the data. Renaming the file away means the OS cannot
        // delete it, and the bytes survive for a true HTTP Range resume.
        val guardedBytes = runCatching {
            if (targetFile.exists() && targetFile.length() > 0L) {
                if (!targetFile.renameTo(partFile)) {
                    Log.w(TAG, "Failed to guard partial as ${partFile.name} — pause will lose resume data")
                    targetFile.length()
                } else {
                    partFile.length()
                }
            } else if (partFile.exists()) {
                partFile.length()
            } else 0L
        }.getOrDefault(0L)

        if (item.downloadId != -1L) {
            systemDownloadManager?.remove(item.downloadId)
        }

        val notifId = getNotificationId(item.mediaId, item.episodeIndex)

        _downloads.update { currentList ->
            val mutableList = currentList.toMutableList()
            val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
            if (index != -1) {
                mutableList[index] = mutableList[index].copy(
                    isPaused = true,
                    isUserPaused = if (userInitiated) true else mutableList[index].isUserPaused,
                    isQueued = false,
                    isFailed = false,
                    downloadId = -1L,
                    resumeFromBytes = guardedBytes
                )
            }
            mutableList
        }
        saveToDisk()
        syncForegroundService()

        appContext?.let { ctx ->
            DownloadNotificationHelper.showPaused(
                context = ctx,
                downloadId = notifId,
                mediaId = item.mediaId,
                episodeIndex = item.episodeIndex,
                mediaTitle = item.mediaTitle,
                episodeTitle = item.episodeTitle,
                progressPercent = item.progressPercent
            )
            if (processQueue) processNextQueuedDownload(ctx)
            syncForegroundService(ctx)
        }
    }

    /**
     * Resumes an existing download (supports Telegram and HTTP streams) via the high-throughput OkHttp engine.
     */
    fun resumeDownload(item: DownloadedItem, context: Context? = null) {
        if (item.isCompleted) return
        val ctx = context?.applicationContext ?: appContext ?: return
        if (DownloadSettingsManager.settingsFlow.value.downloadOverWifiOnly && !NetworkMonitor.isWifiConnected(ctx)) {
            Log.i(TAG, "Wi-Fi-only enabled and Wi-Fi unavailable; holding ${item.mediaTitle} Ep ${item.episodeIndex + 1} paused")
            pauseDownload(item, processQueue = false, userInitiated = false)
            return
        }

        synchronized(queueLock) {
            val isAlreadyRunningSelf = _downloads.value.any {
                !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isQueued && !it.isFailed &&
                    it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex &&
                    HttpRangeResumeEngine.isRunning(getDownloadKey(it.mediaId, it.episodeIndex))
            }
            if (isAlreadyRunningSelf) return
            // If another item is actively running, put this item into queue instead of parallel running
            val isAnotherRunning = _downloads.value.any { 
                !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isQueued && !it.isFailed &&
                !(it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex)
            }
            if (isAnotherRunning) {
                _downloads.update { currentList ->
                    val mutableList = currentList.toMutableList()
                    val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
                    if (index != -1) {
                        mutableList[index] = mutableList[index].copy(isPaused = false, isUserPaused = false, isQueued = true, isFailed = false, errorMessage = "")
                    }
                    mutableList
                }
                saveToDisk()
        syncForegroundService()
                Log.i(TAG, "Another download is running; queued ${item.mediaTitle} Ep ${item.episodeIndex + 1}")
                return
            }

            _downloads.update { currentList ->
                val mutableList = currentList.toMutableList()
                val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
                if (index != -1) {
                    mutableList[index] = mutableList[index].copy(
                        downloadId = getNotificationId(item.mediaId, item.episodeIndex),
                        isPaused = false,
                        isUserPaused = false,
                        isQueued = false,
                        isFailed = false,
                        errorMessage = ""
                    )
                }
                mutableList
            }
            saveToDisk()
        syncForegroundService()
        }

        val url = item.streamUrl
        if (url.isBlank() || !url.startsWith("http")) {
            markAsPaused(item)
            return
        }

        // Storage verification before resume
        val remainingMb = if (item.fileSizeMb > 0)
            (item.fileSizeMb - (item.resumeFromBytes / (1024.0 * 1024.0))).coerceAtLeast(50.0)
        else
            150.0
        val storageCheck = checkStorageAvailability(ctx, remainingMb)
        if (storageCheck is StorageCheckResult.Insufficient) {
            val msg = "⚠️ Low Storage: Only ${storageCheck.freeMb.toInt()} MB free to resume ${item.mediaTitle}."
            Log.w(TAG, msg)
            android.os.Handler(android.os.Looper.getMainLooper()).post {
                android.widget.Toast.makeText(ctx, msg, android.widget.Toast.LENGTH_LONG).show()
            }
            markAsPaused(item)
            return
        }

        val targetFile = File(item.localFilePath)
        val partFile = File(item.localFilePath + ".part")
        val key = getDownloadKey(item.mediaId, item.episodeIndex)
        val notifId = getNotificationId(item.mediaId, item.episodeIndex)
        syncForegroundService(ctx)

        HttpRangeResumeEngine.download(
            key = key,
            url = url,
            partFile = partFile,
            targetFile = targetFile,
            client = com.streamhub.app.data.api.SharedHttpClient.downloadClient,
            context = ctx,
            onProgress = { percent, writtenBytes, totalBytes ->
                val currentMb = writtenBytes / (1024.0 * 1024.0)
                val totalMb = if (totalBytes > 0) totalBytes / (1024.0 * 1024.0) else 0.0
                _downloads.update { currentList ->
                    val mutableList = currentList.toMutableList()
                    val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
                    if (index != -1 && !mutableList[index].isCompleted) {
                        mutableList[index] = mutableList[index].copy(
                            progressPercent = percent,
                            fileSizeMb = if (totalMb > 0) totalMb else mutableList[index].fileSizeMb,
                            resumeFromBytes = writtenBytes
                        )
                    }
                    mutableList
                }
                DownloadNotificationHelper.showProgress(
                    context = ctx,
                    downloadId = notifId,
                    mediaId = item.mediaId,
                    episodeIndex = item.episodeIndex,
                    mediaTitle = item.mediaTitle,
                    episodeTitle = item.episodeTitle,
                    progressPercent = percent,
                    downloadedMb = currentMb,
                    totalMb = totalMb
                )
            },
            onFinished = { result ->
                if (result.completed && result.error == null) {
                    val existingFinal = when {
                        targetFile.exists() -> targetFile
                        partFile.exists() -> partFile
                        else -> null
                    }
                    if (existingFinal == null) {
                        _downloads.update { currentList ->
                            currentList.map {
                                if (it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex) {
                                    it.copy(isPaused = true, isQueued = false, downloadId = -1L)
                                } else it
                            }
                        }
                        saveToDisk()
        syncForegroundService()
                        return@download
                    }
                    val realMb = existingFinal.length() / (1024.0 * 1024.0)
                    _downloads.update { currentList ->
                        val mutableList = currentList.toMutableList()
                        val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
                        if (index != -1) {
                            mutableList[index] = mutableList[index].copy(
                                localFilePath = existingFinal.absolutePath,
                                progressPercent = 100,
                                isCompleted = true,
                                isPaused = false,
                                isUserPaused = false,
                                isQueued = false,
                                resumeFromBytes = 0L,
                                fileSizeMb = realMb,
                                completedAt = System.currentTimeMillis()
                            )
                        }
                        mutableList
                    }
                    saveToDisk()
        syncForegroundService()
                    DownloadNotificationHelper.showCompleted(
                        context = ctx,
                        downloadId = notifId,
                        mediaTitle = item.mediaTitle,
                        episodeTitle = item.episodeTitle
                    )
                    processNextQueuedDownload(ctx)
                    syncForegroundService(ctx)
                } else if (!result.completed && result.error != "cancelled") {
                    val errText = result.error?.takeIf { it.isNotBlank() } ?: "Download interrupted"
                    Log.w(TAG, "Resume engine stopped for ${item.mediaTitle}: $errText")
                    _downloads.update { currentList ->
                        val mutableList = currentList.toMutableList()
                        val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
                        if (index != -1) {
                            mutableList[index] = mutableList[index].copy(
                                isPaused = false,
                                isQueued = false,
                                isFailed = true,
                                errorMessage = errText,
                                downloadId = -1L,
                                resumeFromBytes = result.bytesWritten
                            )
                        }
                        mutableList
                    }
                    saveToDisk()
        syncForegroundService()
                    DownloadNotificationHelper.showPaused(
                        context = ctx,
                        downloadId = notifId,
                        mediaId = item.mediaId,
                        episodeIndex = item.episodeIndex,
                        mediaTitle = item.mediaTitle,
                        episodeTitle = item.episodeTitle,
                        progressPercent = _downloads.value.firstOrNull { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }?.progressPercent ?: 0
                    )
                    processNextQueuedDownload(ctx)
                    syncForegroundService(ctx)
                }
            }
        )
    }

    private fun markAsPaused(item: DownloadedItem, userPaused: Boolean = true) {
        _downloads.update { currentList ->
            val mutableList = currentList.toMutableList()
            val index = mutableList.indexOfFirst { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
            if (index != -1) {
                mutableList[index] = mutableList[index].copy(
                    isPaused = true,
                    isUserPaused = userPaused,
                    isQueued = false,
                    downloadId = -1L
                )
            }
            mutableList
        }
        saveToDisk()
        syncForegroundService()
        Log.w(TAG, "Resume failed for ${item.mediaTitle} — marked as paused instead of deleting")
        appContext?.let { processNextQueuedDownload(it) }
    }

    fun setCustomDownloadPath(path: String) {
        val cleanPath = if (path.startsWith("content://")) "" else path
        if (cleanPath.isNotBlank()) {
            val file = File(cleanPath)
            if (!file.exists() && !file.mkdirs()) {
                Log.w(TAG, "Cannot create directory: $cleanPath — using default")
                return
            }
            val availBlocks = runCatching { StatFs(file.absolutePath).availableBlocksLong }.getOrDefault(0L)
            if (availBlocks <= 0) {
                Log.w(TAG, "Storage not mounted: $cleanPath — using default")
                return
            }
            if (!file.canWrite()) {
                Log.w(TAG, "Directory not writable: $cleanPath — using default")
                return
            }
            val canonical = file.canonicalPath
            val suspiciousPaths = listOf("/data/", "/system/", "/proc/", "/dev/", "/sys/")
            if (suspiciousPaths.any { canonical.startsWith(it) }) {
                Log.w(TAG, "Suspicious path rejected: $cleanPath")
                return
            }
        }
        _customDownloadPath.value = cleanPath
        prefs?.edit()?.putString(KEY_CUSTOM_DOWNLOAD_PATH, cleanPath)?.apply()
    }

    fun cancelDownload(item: DownloadedItem) {
        deleteDownload(item)
    }

    fun deleteDownload(item: DownloadedItem) {
        val notifId = if (item.downloadId != -1L) item.downloadId else getNotificationId(item.mediaId, item.episodeIndex)
        val cancelJob = HttpRangeResumeEngine.cancel(getDownloadKey(item.mediaId, item.episodeIndex))

        _downloads.update { currentList ->
            val mutableList = currentList.toMutableList()
            mutableList.removeAll { it.mediaId == item.mediaId && it.episodeIndex == item.episodeIndex }
            mutableList
        }
        saveToDisk()
        syncForegroundService()

        scope.launch {
            try {
                if (cancelJob != null) {
                    kotlinx.coroutines.withTimeoutOrNull(2000L) { cancelJob.join() }
                }
                File(item.localFilePath + ".part").delete()
                if (item.downloadId != -1L) {
                    systemDownloadManager?.remove(item.downloadId)
                }
                appContext?.let { ctx ->
                    DownloadNotificationHelper.cancel(ctx, notifId)
                    if (item.downloadId != -1L && item.downloadId != notifId) {
                        DownloadNotificationHelper.cancel(ctx, item.downloadId)
                    }
                }
                val file = File(item.localFilePath)
                if (file.exists()) {
                    file.delete()
                }
                val parentDir = file.parentFile
                val baseName = file.nameWithoutExtension
                parentDir?.listFiles()?.forEach { sibling ->
                    if (sibling.name.startsWith("$baseName.") && (sibling.name.endsWith(".part") || sibling.name.endsWith(".temp"))) {
                        sibling.delete()
                    }
                }
            } catch (e: Exception) {
                Log.e(TAG, "Error deleting download file", e)
            }
            appContext?.let { processNextQueuedDownload(it) }
        }
    }

    /**
     * Cascade cleanup: Purges all downloaded episodes and files for a specific media item.
     */
    fun deleteDownloadsForMedia(mediaId: String) {
        val targets = _downloads.value.filter { it.mediaId == mediaId }
        targets.forEach { deleteDownload(it) }
    }

    /**
     * Downloads Auto-Delete TTL Enforcement:
     * Automatically evicts completed offline downloads whose age exceeds the configured TTL retention window.
     */
    fun enforceDownloadTtlPolicy() {
        val ttlDays = DownloadSettingsManager.settingsFlow.value.downloadTtlDays
        if (ttlDays <= 0) return
        val ttlMillis = ttlDays * 24L * 3600_000L
        val now = System.currentTimeMillis()

        scope.launch {
            val completedItems = _downloads.value.filter { it.isCompleted }
            for (item in completedItems) {
                val file = File(item.localFilePath)
                val effectiveTime = if (item.completedAt > 0L) item.completedAt else if (file.exists()) file.lastModified() else now
                val age = now - effectiveTime
                if (age >= ttlMillis) {
                    val ageDays = age / (24L * 3600_000L)
                    Log.i(TAG, "Download TTL Expired for ${item.mediaTitle} - ${item.episodeTitle} (Age: ${ageDays}d >= ${ttlDays}d). Evicting offline file.")
                    deleteDownload(item)
                }
            }
        }
    }

    /**
     * Purges all completed offline downloaded items and files.
     */
    fun clearCompletedDownloads() {
        val targets = _downloads.value.filter { it.isCompleted }
        targets.forEach { deleteDownload(it) }
    }

    /**
     * Purges all offline downloaded items and files across all media.
     */
    fun deleteAllDownloads() {
        val targets = _downloads.value.toList()
        targets.forEach { deleteDownload(it) }
    }

    fun pauseDownloadByKeys(mediaId: String, episodeIndex: Int) {
        val item = _downloads.value.firstOrNull { it.mediaId == mediaId && it.episodeIndex == episodeIndex }
        if (item != null) {
            pauseDownload(item)
        }
    }

    fun pauseAllActiveDownloads() {
        val active = _downloads.value.filter { !it.isCompleted && !it.isPaused && !it.isCanceled && !it.isFailed }
        Log.i(TAG, "Pausing ${active.size} active downloads for cellular connection")
        active.forEach { pauseDownload(it, processQueue = false, userInitiated = false) }
    }

    fun resumeDownloadByKeys(mediaId: String, episodeIndex: Int, context: Context? = null) {
        val item = _downloads.value.firstOrNull { it.mediaId == mediaId && it.episodeIndex == episodeIndex }
        if (item != null) {
            resumeDownload(item, context)
        }
    }

    fun resumeAllInterruptedDownloads(context: Context) {
        if (DownloadSettingsManager.settingsFlow.value.downloadOverWifiOnly && !NetworkMonitor.isWifiConnected(context)) return
        val interrupted = _downloads.value.filter {
            !it.isCompleted && !it.isCanceled && !it.isUserPaused && !it.isFailed && (it.isPaused || it.isQueued)
        }
        Log.i(TAG, "Auto-resuming ${interrupted.size} interrupted/queued downloads on Wi-Fi connection (skipping active, failed & user-paused)")
        interrupted.forEach { resumeDownload(it, context) }
    }

    fun cancelDownloadByKeys(mediaId: String, episodeIndex: Int) {
        val item = _downloads.value.firstOrNull { it.mediaId == mediaId && it.episodeIndex == episodeIndex }
        if (item != null) {
            deleteDownload(item)
        } else {
            val notifId = getNotificationId(mediaId, episodeIndex)
            appContext?.let { DownloadNotificationHelper.cancel(it, notifId) }
        }
    }

    fun verifyLocalFiles() {
        var changed = false
        _downloads.update { list ->
            list.map { item ->
                if (item.isCompleted && (item.localFilePath.isBlank() || !File(item.localFilePath).exists())) {
                    changed = true
                    val part = File("${item.localFilePath}.part")
                    item.copy(
                        isCompleted = false,
                        isPaused = true,
                        isQueued = false,
                        isFailed = false,
                        progressPercent = 0,
                        downloadId = -1L,
                        resumeFromBytes = if (part.exists()) part.length() else 0L
                    )
                } else item
            }
        }
        if (changed) saveToDisk()
    }

    fun isDownloaded(mediaId: String, episodeIndex: Int): Boolean {
        return _downloads.value.any { it.mediaId == mediaId && it.episodeIndex == episodeIndex && it.isCompleted }
    }

    /**
     * Accurately extracts the real container file extension (.mkv, .mp4, .webm, .avi, etc.)
     * from proxy query params, TDLib file state, local paths, or stream URLs.
     */
    fun extractFileExtension(
        resolvedUrl: String?,
        rawUrl: String?,
        mediaTitle: String? = null,
        fallback: String = "mkv"
    ): String {
        val candidates = listOfNotNull(resolvedUrl, rawUrl)

        // 1. Check &name=... or &filename=... query parameters
        for (url in candidates) {
            try {
                val uri = Uri.parse(url)
                val nameParam = uri.getQueryParameter("name") ?: uri.getQueryParameter("filename")
                if (!nameParam.isNullOrBlank()) {
                    val ext = File(nameParam).extension.trim().lowercase()
                    if (ext in videoExtensions) return ext
                }
            } catch (_: Exception) {}
        }

        // 2. Direct local file path
        for (url in candidates) {
            try {
                if (url.startsWith("/") || File(url).exists()) {
                    val ext = File(url).extension.trim().lowercase()
                    if (ext in videoExtensions) return ext
                }
            } catch (_: Exception) {}
        }

        // 3. URL path segment
        for (url in candidates) {
            try {
                val uri = Uri.parse(url)
                val path = uri.path
                if (!path.isNullOrBlank()) {
                    val ext = File(path).extension.trim().lowercase()
                    if (ext in videoExtensions) return ext
                }
            } catch (_: Exception) {}
        }

        // 4. Media Title ending with video extension
        if (!mediaTitle.isNullOrBlank()) {
            val ext = File(mediaTitle).extension.trim().lowercase()
            if (ext in videoExtensions) return ext
        }

        return fallback
    }

    /**
     * FIX: Only cancel the scope and unregister the receiver — do NOT wipe state.
     * The downloads list itself is persisted in SharedPreferences; full cleanup is
     * only needed on Application.onTerminate (which Android rarely calls).
     */
    fun cleanup() {
        scope.cancel()
        progressPollJob?.cancel()
        progressPollJob = null
        try {
            completionReceiver?.let { appContext?.unregisterReceiver(it) }
        } catch (e: Exception) {
            Log.w(TAG, "Failed to unregister completion receiver", e)
        }
        completionReceiver = null
    }
}
