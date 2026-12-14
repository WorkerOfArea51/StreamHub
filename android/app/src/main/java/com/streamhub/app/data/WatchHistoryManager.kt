package com.streamhub.app.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import com.streamhub.app.data.models.PlaybackProgress
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject

/**
 * Persists per-media playback progress in SharedPreferences.
 */
object WatchHistoryManager {

    private const val TAG = "WatchHistoryManager"
    private const val PREFS_NAME = "streamhub_watch_history"
    private const val KEY_ALL_HISTORY_IDS = "all_history_ids_set"

    private lateinit var appContext: Context

    private val _historyFlow = MutableStateFlow<Map<String, PlaybackProgress>>(emptyMap())
    val historyFlow: StateFlow<Map<String, PlaybackProgress>> = _historyFlow.asStateFlow()

    fun init(context: Context) {
        if (::appContext.isInitialized) return
        appContext = context.applicationContext
        loadFromDisk()
    }

    private fun parseProgress(jsonStr: String): PlaybackProgress? {
        return try {
            val json = JSONObject(jsonStr)
            val completedIndices = mutableSetOf<Int>()
            val compArr = json.optJSONArray("completedEpisodes")
            if (compArr != null) {
                for (i in 0 until compArr.length()) {
                    completedIndices.add(compArr.optInt(i))
                }
            } else if (json.optBoolean("isCompleted", false)) {
                completedIndices.add(json.optInt("episodeNumber", 0))
            }

            PlaybackProgress(
                mediaId = json.getString("mediaId"),
                episodeNumber = json.optInt("episodeNumber", 0),
                positionMs = json.optLong("positionMs", 0L),
                durationMs = json.optLong("durationMs", 0L),
                lastUpdated = json.optLong("lastUpdated", System.currentTimeMillis()),
                title = json.optString("title", ""),
                posterUrl = json.optString("posterUrl", ""),
                backdropUrl = json.optString("backdropUrl", ""),
                mediaType = json.optString("mediaType", ""),
                episodeTitle = json.optString("episodeTitle", ""),
                seasonNumber = json.optInt("seasonNumber", 0),
                isCompleted = json.optBoolean("isCompleted", false),
                completedEpisodeIndices = completedIndices
            )
        } catch (e: Exception) {
            Log.w(TAG, "Failed to parse progress JSON", e)
            null
        }
    }

    private fun loadFromDisk() {
        val prefs = getPrefs()
        val historyMap = mutableMapOf<String, PlaybackProgress>()
        val allKeys = (prefs.getStringSet(KEY_ALL_HISTORY_IDS, emptySet()) ?: emptySet()).toSet()

        if (allKeys.isNotEmpty()) {
            for (mediaId in allKeys) {
                val jsonStr = prefs.getString(mediaId, null) ?: continue
                parseProgress(jsonStr)?.let { historyMap[mediaId] = it }
            }
        } else {
            // Fallback for migration from old prefs.all
            val allEntries = prefs.all
            for ((mediaId, jsonStr) in allEntries) {
                if (mediaId == KEY_ALL_HISTORY_IDS) continue
                if (jsonStr is String) {
                    parseProgress(jsonStr)?.let { historyMap[mediaId] = it }
                }
            }
        }
        _historyFlow.value = historyMap
    }

    private fun persistProgressInternal(progress: PlaybackProgress, evictedKeys: List<String> = emptyList()) {
        try {
            val json = JSONObject().apply {
                put("mediaId", progress.mediaId)
                put("episodeNumber", progress.episodeNumber)
                put("positionMs", progress.positionMs)
                put("durationMs", progress.durationMs)
                put("lastUpdated", progress.lastUpdated)
                put("title", progress.title)
                put("posterUrl", progress.posterUrl)
                put("backdropUrl", progress.backdropUrl)
                put("mediaType", progress.mediaType)
                put("episodeTitle", progress.episodeTitle)
                put("seasonNumber", progress.seasonNumber)
                put("isCompleted", progress.isCompleted)
                val compArr = org.json.JSONArray()
                progress.completedEpisodeIndices.forEach { compArr.put(it) }
                put("completedEpisodes", compArr)
            }
            val prefs = getPrefs()
            val currentIds = (prefs.getStringSet(KEY_ALL_HISTORY_IDS, emptySet()) ?: emptySet()).toMutableSet()
            currentIds.add(progress.mediaId)
            currentIds.removeAll(evictedKeys)

            val editor = prefs.edit()
                .putString(progress.mediaId, json.toString())
                .putStringSet(KEY_ALL_HISTORY_IDS, currentIds)
            for (evictedKey in evictedKeys) {
                editor.remove(evictedKey)
            }
            editor.apply()
        } catch (e: Exception) {
            Log.e(TAG, "Failed to persist progress for ${progress.mediaId}", e)
        }
    }

    @Synchronized
    fun saveProgress(
        mediaId: String,
        episodeNumber: Int,
        positionMs: Long,
        durationMs: Long,
        title: String = "",
        posterUrl: String = "",
        backdropUrl: String = "",
        mediaType: String = "",
        episodeTitle: String = "",
        seasonNumber: Int = 0,
        isLastEpisode: Boolean = true
    ) {
        if (!::appContext.isInitialized) {
            Log.w(TAG, "saveProgress called before init — no-op")
            return
        }
        if (mediaId.isBlank()) return

        val existing = _historyFlow.value[mediaId]
        val effectiveDuration = when {
            durationMs > 0L -> durationMs
            (existing?.durationMs ?: 0L) > 0L -> existing!!.durationMs
            else -> 0L
        }

        // Auto-complete ONLY if valid duration is known (>= 30s) and reached >= 92%.
        // For episodic series, early episodes NEVER mark the entire series completed.
        val isAtEndOfMedia = effectiveDuration >= 30_000L && (positionMs.toFloat() / effectiveDuration.toFloat()) >= 0.92f
        val isCompleted = if (isLastEpisode) isAtEndOfMedia else false

        val completedSet = existing?.completedEpisodeIndices?.toMutableSet() ?: mutableSetOf()
        if (isAtEndOfMedia) {
            completedSet.add(episodeNumber)
        }

        val progress = PlaybackProgress(
            mediaId = mediaId,
            episodeNumber = episodeNumber,
            positionMs = positionMs,
            durationMs = effectiveDuration,
            lastUpdated = System.currentTimeMillis(),
            title = title.ifEmpty { existing?.title ?: "" },
            posterUrl = posterUrl.ifEmpty { existing?.posterUrl ?: "" },
            backdropUrl = backdropUrl.ifEmpty { existing?.backdropUrl ?: "" },
            mediaType = mediaType.ifEmpty { existing?.mediaType ?: "" },
            episodeTitle = episodeTitle.ifEmpty { existing?.episodeTitle ?: "" },
            seasonNumber = if (seasonNumber >= 0) seasonNumber else (existing?.seasonNumber ?: 0),
            isCompleted = isCompleted,
            completedEpisodeIndices = completedSet
        )

        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap[mediaId] = progress

        val evictedKeys = mutableListOf<String>()
        if (updatedMap.size > 200) {
            val sortedByAge = updatedMap.entries.sortedBy { it.value.lastUpdated }
            val toRemove = sortedByAge.take(updatedMap.size - 200)
            for ((oldKey, _) in toRemove) {
                updatedMap.remove(oldKey)
                evictedKeys.add(oldKey)
            }
        }

        _historyFlow.value = updatedMap
        persistProgressInternal(progress, evictedKeys)
        CloudSyncManager.markHistoryMutated(upsertedIds = listOf(mediaId), immediate = false)
    }

    fun getProgress(mediaId: String): PlaybackProgress? {
        return _historyFlow.value[mediaId]
    }

    /**
     * Returns history list sorted newest to oldest, optionally filtered.
     */
    fun getHistoryList(filterType: String = "All", searchQuery: String = ""): List<PlaybackProgress> {
        return _historyFlow.value.values
            .sortedByDescending { it.lastUpdated }
            .filter { item ->
                val matchesType = when (filterType.lowercase()) {
                    "all" -> true
                    "movies" -> item.mediaType.equals("Movie", ignoreCase = true) || item.mediaType.equals("Movies", ignoreCase = true)
                    "anime" -> item.mediaType.equals("Anime", ignoreCase = true)
                    "series" -> item.mediaType.equals("Series", ignoreCase = true) || item.mediaType.equals("Web Series", ignoreCase = true)
                    else -> true
                }
                val matchesSearch = searchQuery.isBlank() ||
                        item.title.contains(searchQuery, ignoreCase = true) ||
                        item.episodeTitle.contains(searchQuery, ignoreCase = true)
                matchesType && matchesSearch
            }
    }

    /**
     * Groups watch history chronologically into Today, Yesterday, This Week, and Older.
     */
    fun getGroupedHistory(filterType: String = "All", searchQuery: String = ""): Map<String, List<PlaybackProgress>> {
        val items = getHistoryList(filterType, searchQuery)
        val now = System.currentTimeMillis()
        val oneDayMs = 24 * 60 * 60 * 1000L
        val calendar = java.util.Calendar.getInstance()

        // Today start midnight
        calendar.set(java.util.Calendar.HOUR_OF_DAY, 0)
        calendar.set(java.util.Calendar.MINUTE, 0)
        calendar.set(java.util.Calendar.SECOND, 0)
        calendar.set(java.util.Calendar.MILLISECOND, 0)
        val todayMidnight = calendar.timeInMillis
        val yesterdayMidnight = todayMidnight - oneDayMs
        val weekMidnight = todayMidnight - (6 * oneDayMs)

        val groups = linkedMapOf<String, MutableList<PlaybackProgress>>()
        groups["Today"] = mutableListOf()
        groups["Yesterday"] = mutableListOf()
        groups["This Week"] = mutableListOf()
        groups["Older"] = mutableListOf()

        for (item in items) {
            when {
                item.lastUpdated >= todayMidnight -> groups["Today"]?.add(item)
                item.lastUpdated >= yesterdayMidnight -> groups["Yesterday"]?.add(item)
                item.lastUpdated >= weekMidnight -> groups["This Week"]?.add(item)
                else -> groups["Older"]?.add(item)
            }
        }

        return groups.filterValues { it.isNotEmpty() }
    }

    @Synchronized
    fun removeMediaProgress(mediaId: String) {
        if (!::appContext.isInitialized) {
            Log.w(TAG, "removeMediaProgress called before init — no-op")
            return
        }
        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap.remove(mediaId)
        _historyFlow.value = updatedMap

        val prefs = getPrefs()
        val currentIds = (prefs.getStringSet(KEY_ALL_HISTORY_IDS, emptySet()) ?: emptySet()).toMutableSet()
        currentIds.remove(mediaId)

        prefs.edit()
            .remove(mediaId)
            .putStringSet(KEY_ALL_HISTORY_IDS, currentIds)
            .apply()
        CloudSyncManager.markHistoryMutated(removedIds = listOf(mediaId), immediate = true)
    }

    /**
     * Explicitly marks a media item as fully completed/watched.
     * Updates persistent preferences and emits immediately to _historyFlow.
     */
    @Synchronized
    fun markAsCompleted(
        mediaId: String,
        title: String = "",
        posterUrl: String = "",
        backdropUrl: String = "",
        mediaType: String = "",
        episodeNumber: Int = 0,
        seasonNumber: Int = 0
    ) {
        if (!::appContext.isInitialized) {
            Log.w(TAG, "markAsCompleted called before init — no-op")
            return
        }
        if (mediaId.isBlank()) return

        val existing = _historyFlow.value[mediaId]
        val effectiveDuration = if ((existing?.durationMs ?: 0L) > 0L) existing!!.durationMs else 1000L
        val completedSet = existing?.completedEpisodeIndices?.toMutableSet() ?: mutableSetOf()
        completedSet.add(episodeNumber)

        val progress = PlaybackProgress(
            mediaId = mediaId,
            episodeNumber = episodeNumber.coerceAtLeast(existing?.episodeNumber ?: 0),
            positionMs = effectiveDuration,
            durationMs = effectiveDuration,
            lastUpdated = System.currentTimeMillis(),
            title = title.ifEmpty { existing?.title ?: "" },
            posterUrl = posterUrl.ifEmpty { existing?.posterUrl ?: "" },
            backdropUrl = backdropUrl.ifEmpty { existing?.backdropUrl ?: "" },
            mediaType = mediaType.ifEmpty { existing?.mediaType ?: "" },
            episodeTitle = existing?.episodeTitle ?: "",
            seasonNumber = if (seasonNumber >= 0) seasonNumber else (existing?.seasonNumber ?: 0),
            isCompleted = true,
            completedEpisodeIndices = completedSet
        )

        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap[mediaId] = progress
        _historyFlow.value = updatedMap
        persistProgressInternal(progress)
        CloudSyncManager.markHistoryMutated(upsertedIds = listOf(mediaId), immediate = true)
    }

    /**
     * Convenience helper to mark a MediaItem as completed.
     */
    @Synchronized
    fun markAsCompleted(media: com.streamhub.app.data.models.MediaItem) {
        if (!::appContext.isInitialized) return
        val lastEpIndex = (media.episodes.size - 1).coerceAtLeast(0)
        val allIndices = if (media.episodes.isNotEmpty()) media.episodes.indices.toSet() else setOf(0)
        val existing = _historyFlow.value[media.id]
        val effectiveDuration = if ((existing?.durationMs ?: 0L) > 0L) existing!!.durationMs else 1000L

        val progress = PlaybackProgress(
            mediaId = media.id,
            episodeNumber = lastEpIndex,
            positionMs = effectiveDuration,
            durationMs = effectiveDuration,
            lastUpdated = System.currentTimeMillis(),
            title = media.title,
            posterUrl = media.posterUrl,
            backdropUrl = media.bannerUrl,
            mediaType = media.category,
            episodeTitle = media.episodes.getOrNull(lastEpIndex)?.title ?: (existing?.episodeTitle ?: ""),
            seasonNumber = media.episodes.getOrNull(lastEpIndex)?.seasonNumber ?: 1,
            isCompleted = true,
            completedEpisodeIndices = allIndices
        )

        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap[media.id] = progress
        _historyFlow.value = updatedMap
        persistProgressInternal(progress)
        CloudSyncManager.markHistoryMutated(upsertedIds = listOf(media.id), immediate = true)
    }

    /**
     * Marks or unmarks a specific episode as watched.
     * Updates reactive _historyFlow and persists immediately.
     */
    @Synchronized
    fun markEpisodeWatched(
        mediaId: String,
        episodeIndex: Int,
        isWatched: Boolean,
        mediaItem: com.streamhub.app.data.models.MediaItem? = null,
        title: String = "",
        posterUrl: String = "",
        backdropUrl: String = "",
        mediaType: String = "",
        episodeTitle: String = ""
    ) {
        if (!::appContext.isInitialized || mediaId.isBlank()) return
        val existing = _historyFlow.value[mediaId]
        val completedSet = existing?.completedEpisodeIndices?.toMutableSet() ?: mutableSetOf()
        if (isWatched) {
            completedSet.add(episodeIndex)
        } else {
            completedSet.remove(episodeIndex)
        }

        val totalEpCount = mediaItem?.episodes?.size ?: 0
        val allEpisodesCompleted = totalEpCount > 0 && mediaItem!!.episodes.indices.all { completedSet.contains(it) }
        val isCompleted = if (isWatched) {
            if (totalEpCount > 0) allEpisodesCompleted else (existing?.isCompleted ?: false)
        } else {
            false
        }

        val ep = mediaItem?.episodes?.getOrNull(episodeIndex)
        val effectiveDuration = existing?.durationMs?.takeIf { it > 0L } ?: (ep?.durationMs ?: 0L)

        val resolvedTitle = mediaItem?.title?.ifEmpty { existing?.title?.ifEmpty { title } ?: title }
            ?: existing?.title?.ifEmpty { title } ?: title
        val resolvedPoster = mediaItem?.posterUrl?.ifEmpty { existing?.posterUrl?.ifEmpty { posterUrl } ?: posterUrl }
            ?: existing?.posterUrl?.ifEmpty { posterUrl } ?: posterUrl
        val resolvedBackdrop = mediaItem?.bannerUrl?.ifEmpty { existing?.backdropUrl?.ifEmpty { backdropUrl } ?: backdropUrl }
            ?: existing?.backdropUrl?.ifEmpty { backdropUrl } ?: backdropUrl
        val resolvedCategory = mediaItem?.category?.ifEmpty { existing?.mediaType?.ifEmpty { mediaType } ?: mediaType }
            ?: existing?.mediaType?.ifEmpty { mediaType } ?: mediaType
        val resolvedEpTitle = ep?.title?.ifEmpty { existing?.episodeTitle?.ifEmpty { episodeTitle } ?: episodeTitle }
            ?: existing?.episodeTitle?.ifEmpty { episodeTitle } ?: episodeTitle

        val progress = PlaybackProgress(
            mediaId = mediaId,
            episodeNumber = if (isWatched) episodeIndex else (existing?.episodeNumber ?: episodeIndex),
            positionMs = if (isWatched) (existing?.positionMs ?: 0L) else 0L,
            durationMs = effectiveDuration,
            lastUpdated = System.currentTimeMillis(),
            title = resolvedTitle,
            posterUrl = resolvedPoster,
            backdropUrl = resolvedBackdrop,
            mediaType = resolvedCategory,
            episodeTitle = resolvedEpTitle,
            seasonNumber = ep?.seasonNumber ?: (existing?.seasonNumber ?: 1),
            isCompleted = isCompleted,
            completedEpisodeIndices = completedSet
        )

        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap[mediaId] = progress
        _historyFlow.value = updatedMap
        persistProgressInternal(progress)
        CloudSyncManager.markHistoryMutated(upsertedIds = listOf(mediaId), immediate = true)
    }

    /**
     * Batch marks or unmarks all episodes in a season or collection as watched.
     */
    @Synchronized
    fun markSeasonWatched(
        mediaId: String,
        episodeIndices: Collection<Int>,
        isWatched: Boolean,
        mediaItem: com.streamhub.app.data.models.MediaItem? = null
    ) {
        if (!::appContext.isInitialized || mediaId.isBlank() || episodeIndices.isEmpty()) return
        val existing = _historyFlow.value[mediaId]
        val completedSet = existing?.completedEpisodeIndices?.toMutableSet() ?: mutableSetOf()
        if (isWatched) {
            completedSet.addAll(episodeIndices)
        } else {
            completedSet.removeAll(episodeIndices.toSet())
        }

        val totalEpCount = mediaItem?.episodes?.size ?: 0
        val allEpisodesCompleted = totalEpCount > 0 && mediaItem!!.episodes.indices.all { completedSet.contains(it) }
        val isCompleted = if (isWatched) {
            if (totalEpCount > 0) allEpisodesCompleted else (existing?.isCompleted ?: false)
        } else {
            false
        }

        val progress = PlaybackProgress(
            mediaId = mediaId,
            episodeNumber = existing?.episodeNumber ?: 0,
            positionMs = existing?.positionMs ?: 0L,
            durationMs = existing?.durationMs ?: 0L,
            lastUpdated = System.currentTimeMillis(),
            title = mediaItem?.title?.ifEmpty { existing?.title ?: "" } ?: (existing?.title ?: ""),
            posterUrl = mediaItem?.posterUrl?.ifEmpty { existing?.posterUrl ?: "" } ?: (existing?.posterUrl ?: ""),
            backdropUrl = mediaItem?.bannerUrl?.ifEmpty { existing?.backdropUrl ?: "" } ?: (existing?.backdropUrl ?: ""),
            mediaType = mediaItem?.category?.ifEmpty { existing?.mediaType ?: "" } ?: (existing?.mediaType ?: ""),
            episodeTitle = existing?.episodeTitle ?: "",
            seasonNumber = existing?.seasonNumber ?: 1,
            isCompleted = isCompleted,
            completedEpisodeIndices = completedSet
        )

        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap[mediaId] = progress
        _historyFlow.value = updatedMap
        persistProgressInternal(progress)
        CloudSyncManager.markHistoryMutated(upsertedIds = listOf(mediaId), immediate = true)
    }

    /**
     * Checks if a specific episode index is marked watched.
     */
    fun isEpisodeWatched(mediaId: String, episodeIndex: Int): Boolean {
        val progress = _historyFlow.value[mediaId] ?: return false
        return progress.isCompleted || progress.completedEpisodeIndices.contains(episodeIndex)
    }

    /**
     * Marks media as unwatched by removing its playback progress entirely,
     * immediately removing any completion/progress indicators.
     */
    @Synchronized
    fun markAsUnwatched(mediaId: String) {
        removeMediaProgress(mediaId)
    }

    @Synchronized
    fun restoreMediaProgress(progress: PlaybackProgress) {
        if (!::appContext.isInitialized || progress.mediaId.isBlank()) return
        val updatedMap = _historyFlow.value.toMutableMap()
        updatedMap[progress.mediaId] = progress
        _historyFlow.value = updatedMap
        persistProgressInternal(progress)
    }

    @Synchronized
    fun clearAllHistory() {
        if (!::appContext.isInitialized) {
            Log.w(TAG, "clearAllHistory called before init — no-op")
            return
        }
        _historyFlow.value = emptyMap()
        getPrefs().edit().clear().apply()
        CloudSyncManager.markHistoryMutated(clearedAll = true, immediate = true)
    }

    /**
     * Applies bidirectional cloud sync with tombstone & clear-watermark protection.
     */
    @Synchronized
    fun applyCloudSync(
        cloudEntries: List<PlaybackProgress>,
        effectiveClearedAtMs: Long,
        deletedIds: Map<String, Long>,
        sourcePlatform: String = ""
    ): Boolean {
        if (!::appContext.isInitialized) return false
        val currentMap = _historyFlow.value.toMutableMap()
        val prefs = getPrefs().edit()
        var changed = false
        val catalogById = runCatching {
            com.streamhub.app.data.repository.CatalogRepository.getInstance().mediaCatalog.value
                .associateBy { it.id }
        }.getOrDefault(emptyMap())
        val fromWindows = sourcePlatform.equals("WINDOWS", ignoreCase = true)

        val keysToRemove = currentMap.entries.filter { (id, existing) ->
            val cleared = effectiveClearedAtMs > 0L && existing.lastUpdated <= effectiveClearedAtMs
            val delTs = deletedIds.entries.firstOrNull { it.key.equals(id, ignoreCase = true) }?.value ?: 0L
            val tombstoned = delTs > existing.lastUpdated
            cleared || tombstoned
        }.map { it.key }

        keysToRemove.forEach { key ->
            currentMap.remove(key)
            prefs.remove(key)
            changed = true
        }

        cloudEntries.forEach { rawEntry ->
            val id = rawEntry.mediaId
            if (id.isBlank()) return@forEach
            val cleared = effectiveClearedAtMs > 0L && rawEntry.lastUpdated <= effectiveClearedAtMs
            val delTs = deletedIds.entries.firstOrNull { it.key.equals(id, ignoreCase = true) }?.value ?: 0L
            if (cleared || delTs > rawEntry.lastUpdated) return@forEach

            val media = catalogById[id]
            val resolvedEpIdx = if (media != null && media.episodes.isNotEmpty()) {
                val ordered = EpisodeOrderingManager.normalizeAndSort(media.episodes)
                val byTitle = if (rawEntry.episodeTitle.isNotBlank()) {
                    ordered.indexOfFirst { it.title.equals(rawEntry.episodeTitle, ignoreCase = true) }
                } else -1
                when {
                    byTitle >= 0 -> byTitle
                    fromWindows -> {
                        val byNum = ordered.indexOfFirst { it.episodeNumber == rawEntry.episodeNumber }
                        if (byNum >= 0) byNum else (rawEntry.episodeNumber - 1).coerceIn(0, ordered.lastIndex)
                    }
                    else -> rawEntry.episodeNumber.coerceIn(0, ordered.lastIndex)
                }
            } else {
                val existing = currentMap[id]
                if (existing != null && existing.episodeTitle.isNotBlank() &&
                    existing.episodeTitle.equals(rawEntry.episodeTitle, ignoreCase = true)
                ) {
                    existing.episodeNumber
                } else if (fromWindows && rawEntry.episodeNumber > 0) {
                    rawEntry.episodeNumber - 1
                } else {
                    rawEntry.episodeNumber.coerceAtLeast(0)
                }
            }
            val entry = rawEntry.copy(episodeNumber = resolvedEpIdx)

            val existing = currentMap[id]
            val mergedCompleted = (existing?.completedEpisodeIndices ?: emptySet()) + entry.completedEpisodeIndices
            val completedExpanded = existing != null && mergedCompleted.size > existing.completedEpisodeIndices.size

            if (existing == null || entry.lastUpdated > existing.lastUpdated || completedExpanded) {
                val winner = if (existing != null && existing.lastUpdated >= entry.lastUpdated) existing else entry
                val updated = winner.copy(
                    durationMs = if (winner.durationMs > 0L) winner.durationMs else (existing?.durationMs ?: 0L),
                    lastUpdated = maxOf(existing?.lastUpdated ?: 0L, entry.lastUpdated),
                    title = winner.title.ifEmpty { existing?.title ?: "" },
                    posterUrl = winner.posterUrl.ifEmpty { existing?.posterUrl ?: "" },
                    backdropUrl = winner.backdropUrl.ifEmpty { existing?.backdropUrl ?: "" },
                    mediaType = winner.mediaType.ifEmpty { existing?.mediaType ?: "" },
                    episodeTitle = winner.episodeTitle.ifEmpty { existing?.episodeTitle ?: "" },
                    seasonNumber = if (winner.seasonNumber > 0) winner.seasonNumber else (existing?.seasonNumber ?: 0),
                    isCompleted = (existing?.isCompleted == true) || entry.isCompleted,
                    completedEpisodeIndices = mergedCompleted
                )
                currentMap[id] = updated
                val json = JSONObject().apply {
                    put("mediaId", updated.mediaId)
                    put("episodeNumber", updated.episodeNumber)
                    put("positionMs", updated.positionMs)
                    put("durationMs", updated.durationMs)
                    put("lastUpdated", updated.lastUpdated)
                    put("title", updated.title)
                    put("posterUrl", updated.posterUrl)
                    put("backdropUrl", updated.backdropUrl)
                    put("mediaType", updated.mediaType)
                    put("episodeTitle", updated.episodeTitle)
                    put("seasonNumber", updated.seasonNumber)
                    put("isCompleted", updated.isCompleted)
                    val compArr = org.json.JSONArray()
                    updated.completedEpisodeIndices.forEach { compArr.put(it) }
                    put("completedEpisodes", compArr)
                }
                prefs.putString(id, json.toString())
                changed = true
            }
        }

        if (currentMap.size > 200) {
            val sortedToDrop = currentMap.entries
                .sortedBy { it.value.lastUpdated }
                .take(currentMap.size - 200)
            sortedToDrop.forEach { entry ->
                currentMap.remove(entry.key)
                prefs.remove(entry.key)
            }
        }

        if (changed) {
            prefs.putStringSet(KEY_ALL_HISTORY_IDS, currentMap.keys.toSet()).apply()
            _historyFlow.value = currentMap
        }
        return changed
    }

    /**
     * Restores watch history from backup payload.
     * @param historyList List of PlaybackProgress from backup.
     * @param mergeMode If true, merges entries keeping newest timestamps; if false, performs clean replacement.
     * @return Number of entries restored.
     */
    @Synchronized
    fun restoreFromBackup(
        historyList: List<PlaybackProgress>?,
        mergeMode: Boolean
    ): Int {
        if (!::appContext.isInitialized) return 0
        val incoming = historyList ?: emptyList()
        val prefs = getPrefs().edit()

        if (mergeMode) {
            val currentMap = _historyFlow.value.toMutableMap()
            var appliedCount = 0
            incoming.forEach { item ->
                if (item.mediaId.isBlank()) return@forEach
                val existing = currentMap[item.mediaId]
                if (existing == null || item.lastUpdated > existing.lastUpdated) {
                    currentMap[item.mediaId] = item
                    appliedCount++
                    val json = JSONObject().apply {
                        put("mediaId", item.mediaId)
                        put("episodeNumber", item.episodeNumber)
                        put("positionMs", item.positionMs)
                        put("durationMs", item.durationMs)
                        put("lastUpdated", item.lastUpdated)
                        put("title", item.title)
                        put("posterUrl", item.posterUrl)
                        put("backdropUrl", item.backdropUrl)
                        put("mediaType", item.mediaType)
                        put("episodeTitle", item.episodeTitle)
                        put("seasonNumber", item.seasonNumber)
                        put("isCompleted", item.isCompleted)
                        val compArr = org.json.JSONArray()
                        item.completedEpisodeIndices.forEach { compArr.put(it) }
                        put("completedEpisodes", compArr)
                    }
                    prefs.putString(item.mediaId, json.toString())
                }
            }
            if (currentMap.size > 200) {
                val sortedToDrop = currentMap.entries
                    .sortedBy { it.value.lastUpdated }
                    .take(currentMap.size - 200)
                sortedToDrop.forEach { entry ->
                    currentMap.remove(entry.key)
                    prefs.remove(entry.key)
                }
            }
            prefs.putStringSet(KEY_ALL_HISTORY_IDS, currentMap.keys.toSet()).apply()
            _historyFlow.value = currentMap
            return appliedCount
        } else {
            // Replace mode: clear all existing
            val oldKeys = (getPrefs().getStringSet(KEY_ALL_HISTORY_IDS, emptySet()) ?: emptySet()).toSet()
            oldKeys.forEach { prefs.remove(it) }
            val newMap = mutableMapOf<String, PlaybackProgress>()
            incoming.forEach { item ->
                newMap[item.mediaId] = item
                val json = JSONObject().apply {
                    put("mediaId", item.mediaId)
                    put("episodeNumber", item.episodeNumber)
                    put("positionMs", item.positionMs)
                    put("durationMs", item.durationMs)
                    put("lastUpdated", item.lastUpdated)
                    put("title", item.title)
                    put("posterUrl", item.posterUrl)
                    put("backdropUrl", item.backdropUrl)
                    put("mediaType", item.mediaType)
                    put("episodeTitle", item.episodeTitle)
                    put("seasonNumber", item.seasonNumber)
                    put("isCompleted", item.isCompleted)
                    val compArr = org.json.JSONArray()
                    item.completedEpisodeIndices.forEach { compArr.put(it) }
                    put("completedEpisodes", compArr)
                }
                prefs.putString(item.mediaId, json.toString())
            }
            prefs.putStringSet(KEY_ALL_HISTORY_IDS, newMap.keys).apply()
            _historyFlow.value = newMap
            return incoming.size
        }
    }

    private var prefs: SharedPreferences? = null

    private fun getPrefs(): SharedPreferences {
        if (prefs == null && ::appContext.isInitialized) {
            prefs = appContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        }
        return prefs ?: throw IllegalStateException("WatchHistoryManager not initialized — call init(context) first")
    }
}
