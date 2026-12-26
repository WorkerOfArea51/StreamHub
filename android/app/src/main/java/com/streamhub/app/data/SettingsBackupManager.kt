package com.streamhub.app.data

import android.content.Context
import android.net.Uri
import android.util.Log
import androidx.annotation.OptIn
import androidx.media3.common.util.UnstableApi
import com.google.gson.Gson
import com.google.gson.GsonBuilder
import com.google.gson.JsonObject
import com.google.gson.JsonParser
import com.streamhub.app.BuildConfig
import com.streamhub.app.data.models.PlaybackProgress
import com.streamhub.app.ui.theme.AppThemeAccent
import com.streamhub.app.ui.theme.ThemeManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.BufferedReader
import java.io.InputStreamReader
import java.io.OutputStreamWriter
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Summary metadata included in the backup header for fast UI inspection.
 */
data class AppBackupSummary(
    val watchlistCount: Int = 0,
    val historyCount: Int = 0,
    val customFoldersCount: Int = 0,
    val hasSettings: Boolean = true,
    val hasUserProfile: Boolean = false
)

/**
 * Format header for backup files.
 * formatVersion 1: Legacy Settings-only format.
 * formatVersion 2: Full Application Data Backup (Watchlist, History, Folders, Preferences, Profile).
 */
data class AppBackupHeader(
    val formatVersion: Int = 2,
    val appVersion: String = BuildConfig.VERSION_NAME,
    val buildNumber: Int = BuildConfig.VERSION_CODE,
    val exportedAt: Long = System.currentTimeMillis(),
    val exportDateFormatted: String = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(Date()),
    val summary: AppBackupSummary? = null
)

/**
 * Comprehensive, modular, and future-proof backup payload.
 * All fields are nullable with safe defaults to guarantee 100% backward and forward compatibility.
 */
@androidx.annotation.OptIn(UnstableApi::class)
data class AppBackupPayload(
    val header: AppBackupHeader = AppBackupHeader(),
    // Watchlist & Custom Folders
    val watchlist: List<MyListItem>? = null,
    val myListEntries: List<MyListEntryBackup>? = null,
    val myListIds: List<String>? = null,
    val customCollections: Set<String>? = null,
    // Watch History / Continue Watching
    val watchHistory: List<PlaybackProgress>? = null,
    // Player & UI Preferences
    val playerSettings: PlayerSettings? = null,
    val accentId: String? = null,
    val homeLayoutConfig: HomeLayoutConfig? = null,
    // Subtitle & Download Configurations
    val subtitleConfig: SubtitleConfig? = null,
    val downloadSettings: DownloadSettings? = null,
    // Search History
    val searchHistory: List<String>? = null,
    val recentSearches: List<String>? = null,
    // User Profile
    val userProfile: UserProfile? = null,
    val profile: UserProfile? = null,
    // Community / VIP Access Unlock Information
    val accessUnlockInfo: String? = null
)

data class MyListEntryBackup(
    val mediaId: String = "",
    val addedAtUtcMs: Long = 0L,
    val isFavorite: Boolean = true,
    val collection: String = "Favorites"
)

data class BackupInspectionResult(
    val payload: AppBackupPayload,
    val summary: AppBackupSummary,
    val isLegacyFormat: Boolean
)

data class RestoreExecutionResult(
    val restoredWatchlistCount: Int,
    val restoredHistoryCount: Int,
    val restoredCustomFoldersCount: Int,
    val restoredSettings: Boolean
)

@OptIn(UnstableApi::class)
object SettingsBackupManager {

    private const val TAG = "SettingsBackupManager"
    private const val MAX_BACKUP_BYTES = 5 * 1024 * 1024
    private val gson: Gson by lazy { GsonBuilder().setPrettyPrinting().create() }

    /**
     * Generates a complete JSON backup string containing Watchlist, Custom Folders,
     * Watch History, Player Settings, Subtitles, Downloads, Theme, and Layout.
     */
    fun generateBackupJson(): String {
        val watchlistItems = MyListManager.itemsFlow.value.values.toList()
        val customFolders = MyListManager.collectionsFlow.value
            .filterNot { MyListManager.isSystemCollection(it) }
            .toSet()
        val watchHistoryItems = WatchHistoryManager.historyFlow.value.values.toList()
        val userProf = UserProfileManager.profileFlow.value
        val hasUserProf = userProf.customName.isNotBlank() || userProf.customTagline.isNotBlank() || userProf.memberId.isNotBlank()

        val summary = AppBackupSummary(
            watchlistCount = watchlistItems.size,
            historyCount = watchHistoryItems.size,
            customFoldersCount = customFolders.size,
            hasSettings = true,
            hasUserProfile = hasUserProf
        )

        val header = AppBackupHeader(
            formatVersion = 2,
            appVersion = BuildConfig.VERSION_NAME,
            buildNumber = BuildConfig.VERSION_CODE,
            exportedAt = System.currentTimeMillis(),
            exportDateFormatted = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(Date()),
            summary = summary
        )

        val payload = AppBackupPayload(
            header = header,
            watchlist = watchlistItems,
            customCollections = customFolders,
            watchHistory = watchHistoryItems,
            playerSettings = PlayerSettingsManager.settingsFlow.value,
            accentId = ThemeManager.currentAccent.value.key,
            homeLayoutConfig = HomeScreenLayoutManager.layoutConfig.value,
            subtitleConfig = SubtitleSettingsManager.subtitleConfig.value,
            downloadSettings = DownloadSettingsManager.settingsFlow.value,
            searchHistory = SearchHistoryManager.historyFlow.value,
            userProfile = if (hasUserProf) userProf else null,
            // Never export plaintext unlock passwords or admin tokens in backup files
            accessUnlockInfo = null
        )

        return gson.toJson(payload)
    }

    /**
     * Exports full backup JSON directly to a user-selected file URI via Storage Access Framework.
     */
    suspend fun exportToUri(context: Context, uri: Uri): Result<AppBackupSummary> = withContext(Dispatchers.IO) {
        try {
            val json = generateBackupJson()
            context.contentResolver.openOutputStream(uri)?.use { os ->
                OutputStreamWriter(os).use { writer ->
                    writer.write(json)
                    writer.flush()
                }
            } ?: return@withContext Result.failure(Exception("Failed to open output stream for export"))

            val watchlistItems = MyListManager.itemsFlow.value.values.toList()
            val customFolders = MyListManager.collectionsFlow.value
                .filterNot { MyListManager.isSystemCollection(it) }
                .toSet()
            val watchHistoryItems = WatchHistoryManager.historyFlow.value.values.toList()
            val userProf = UserProfileManager.profileFlow.value
            val hasUserProf = userProf.customName.isNotBlank() || userProf.customTagline.isNotBlank()

            val summary = AppBackupSummary(
                watchlistCount = watchlistItems.size,
                historyCount = watchHistoryItems.size,
                customFoldersCount = customFolders.size,
                hasSettings = true,
                hasUserProfile = hasUserProf
            )

            Log.i(TAG, "Successfully exported comprehensive backup to URI: $uri ($summary)")
            Result.success(summary)
        } catch (e: Exception) {
            Log.e(TAG, "Error exporting backup to URI", e)
            Result.failure(e)
        }
    }

    /**
     * Inspects and validates a backup JSON file from URI without applying changes.
     * Returns the parsed payload and a summary to display in the UI confirmation preview.
     */
    suspend fun inspectBackupFromUri(context: Context, uri: Uri): Result<BackupInspectionResult> = withContext(Dispatchers.IO) {
        try {
            val content = readUriToString(context, uri)
                ?: return@withContext Result.failure(Exception("Could not read backup file"))
            if (content.toByteArray(Charsets.UTF_8).size > 5 * 1024 * 1024) {
                return@withContext Result.failure(Exception("Backup file is too large (max 5 MB)"))
            }

            val jsonElement = JsonParser.parseString(content)
            if (!jsonElement.isJsonObject) {
                return@withContext Result.failure(Exception("Backup file is not a valid JSON object"))
            }
            val rootObj = jsonElement.asJsonObject

            val headerObj = rootObj.getAsJsonObject("header")
            val formatVersion = headerObj?.get("formatVersion")?.asInt
                ?: rootObj.get("formatVersion")?.asInt
                ?: 1

            if (formatVersion >= 2) {
                val payload = gson.fromJson(content, AppBackupPayload::class.java)
                    ?: return@withContext Result.failure(Exception("Failed to parse v2 backup payload"))

                val watchlistCount = payload.watchlist?.size
                    ?: payload.myListEntries?.size
                    ?: payload.myListIds?.size
                    ?: 0
                val summary = AppBackupSummary(
                    watchlistCount = watchlistCount,
                    historyCount = payload.watchHistory?.size ?: 0,
                    customFoldersCount = payload.customCollections?.size ?: 0,
                    hasSettings = payload.playerSettings != null ||
                        payload.homeLayoutConfig != null ||
                        payload.subtitleConfig != null ||
                        payload.downloadSettings != null,
                    hasUserProfile = payload.userProfile != null || payload.profile != null
                )

                Result.success(
                    BackupInspectionResult(
                        payload = payload,
                        summary = summary,
                        isLegacyFormat = false
                    )
                )
            } else {
                // Legacy v1 Format (Settings-only)
                val playerSettings = rootObj.getAsJsonObject("playerSettings")?.let {
                    gson.fromJson(it, PlayerSettings::class.java)
                }
                val accentId = rootObj.get("accentId")?.asString
                val homeLayout = rootObj.getAsJsonObject("homeLayoutConfig")?.let {
                    gson.fromJson(it, HomeLayoutConfig::class.java)
                }

                val legacyHeader = AppBackupHeader(
                    formatVersion = 1,
                    appVersion = headerObj?.get("appVersion")?.asString ?: "Legacy",
                    exportedAt = headerObj?.get("exportedAt")?.asLong ?: System.currentTimeMillis(),
                    exportDateFormatted = headerObj?.get("exportDateFormatted")?.asString ?: "Unknown Date",
                    summary = AppBackupSummary(
                        watchlistCount = 0,
                        historyCount = 0,
                        customFoldersCount = 0,
                        hasSettings = playerSettings != null,
                        hasUserProfile = false
                    )
                )

                val legacyPayload = AppBackupPayload(
                    header = legacyHeader,
                    playerSettings = playerSettings,
                    accentId = accentId,
                    homeLayoutConfig = homeLayout
                )

                Result.success(
                    BackupInspectionResult(
                        payload = legacyPayload,
                        summary = legacyHeader.summary!!,
                        isLegacyFormat = true
                    )
                )
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed to inspect backup file from URI", e)
            Result.failure(e)
        }
    }

    /**
     * Executes restoration of the inspected backup payload.
     * @param mergeMode If true, merges watchlist and history with existing data; if false, performs a clean overwrite.
     */
    suspend fun applyBackup(
        context: Context,
        payload: AppBackupPayload,
        mergeMode: Boolean
    ): Result<RestoreExecutionResult> = withContext(Dispatchers.IO) {
        var restoreSucceeded = false
        CloudSyncManager.beginBatchRestore()
        try {
            var restoredWatchlist = 0
            var restoredHistory = 0
            var restoredFolders = 0

            // 1. Restore Watchlist & Custom Folders (supports Android MyListItem & Windows myListEntries/myListIds)
            val resolvedWatchlist = payload.watchlist
                ?: payload.myListEntries?.filter { it.mediaId.isNotBlank() }?.map {
                    MyListItem(
                        mediaId = it.mediaId,
                        addedAt = if (it.addedAtUtcMs > 0L) it.addedAtUtcMs else System.currentTimeMillis(),
                        isFavorite = it.isFavorite,
                        collection = it.collection.ifBlank { "Favorites" }
                    )
                }
                ?: payload.myListIds?.filter { it.isNotBlank() }?.map { MyListItem(mediaId = it) }
            if (resolvedWatchlist != null || payload.customCollections != null) {
                restoredWatchlist = MyListManager.restoreFromBackup(
                    items = resolvedWatchlist,
                    customCollections = payload.customCollections,
                    mergeMode = mergeMode
                )
                restoredFolders = payload.customCollections?.size ?: 0
                CloudSyncManager.markMyListMutated(
                    upsertedIds = resolvedWatchlist.orEmpty().map { it.mediaId },
                    clearedAll = !mergeMode && resolvedWatchlist.isNullOrEmpty()
                )
            }

            // 2. Restore Watch History / Continue Watching
            if (payload.watchHistory != null) {
                restoredHistory = WatchHistoryManager.restoreFromBackup(
                    historyList = payload.watchHistory,
                    mergeMode = mergeMode
                )
                CloudSyncManager.markHistoryMutated(
                    upsertedIds = payload.watchHistory.map { it.mediaId },
                    clearedAll = !mergeMode && payload.watchHistory.isEmpty(),
                    immediate = true
                )
            }

            // 3. Restore Player Settings
            payload.playerSettings?.let { ps ->
                PlayerSettingsManager.restoreSettings(ps)
            }

            // 4. Restore Theme Accent
            payload.accentId?.let { accId ->
                AppThemeAccent.entries.firstOrNull { it.key == accId }?.let { accent ->
                    withContext(Dispatchers.Main) {
                        ThemeManager.setAccent(accent)
                    }
                }
            }

            // 5. Restore Home Screen Layout
            payload.homeLayoutConfig?.let { hl ->
                HomeScreenLayoutManager.updateConfig(hl)
            }

            // 6. Restore Subtitle Appearance
            payload.subtitleConfig?.let { sc ->
                SubtitleSettingsManager.updateConfig(sc)
            }

            // 7. Restore Download Settings
            payload.downloadSettings?.let { ds ->
                DownloadSettingsManager.restoreSettings(ds)
            }

            // 8. Restore Search History (supports searchHistory or Windows recentSearches)
            val resolvedSearches = payload.searchHistory ?: payload.recentSearches
            resolvedSearches?.let { sh ->
                SearchHistoryManager.restoreFromBackup(sh, mergeMode = mergeMode)
                CloudSyncManager.markSearchesMutated()
            }

            // 9. Restore User Profile (supports userProfile or Windows profile)
            (payload.userProfile ?: payload.profile)?.let { up ->
                UserProfileManager.restoreProfile(up)
                CloudSyncManager.markProfileMutated()
            }

            // 10. Never allow legacy backups to overwrite Owner mode into a lower role without clearing admin
            payload.accessUnlockInfo?.let { au ->
                if (!AdminManager.isAdminMode.value) {
                    AccessGateManager.restoreFromBackup(au)
                }
            }

            val result = RestoreExecutionResult(
                restoredWatchlistCount = restoredWatchlist,
                restoredHistoryCount = restoredHistory,
                restoredCustomFoldersCount = restoredFolders,
                restoredSettings = payload.playerSettings != null || payload.homeLayoutConfig != null
            )
            Log.i(TAG, "Successfully restored backup: $result (mergeMode=$mergeMode)")
            restoreSucceeded = true
            Result.success(result)
        } catch (e: Exception) {
            Log.e(TAG, "Error applying backup", e)
            Result.failure(e)
        } finally {
            CloudSyncManager.endBatchRestore(commitPush = restoreSucceeded)
        }
    }

    private fun readUriToString(context: Context, uri: Uri): String? {
        return try {
            val out = java.io.ByteArrayOutputStream()
            val buf = ByteArray(8192)
            var total = 0
            context.contentResolver.openInputStream(uri)?.use { inputStream ->
                while (true) {
                    val read = inputStream.read(buf)
                    if (read == -1) break
                    total += read
                    if (total > MAX_BACKUP_BYTES) {
                        throw IllegalArgumentException("Backup file is too large (max 5 MB)")
                    }
                    out.write(buf, 0, read)
                }
            } ?: return null
            out.toString(Charsets.UTF_8.name())
        } catch (e: IllegalArgumentException) {
            throw e
        } catch (e: Exception) {
            Log.e(TAG, "Failed reading URI content: $uri", e)
            null
        }
    }
}
