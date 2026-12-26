package com.streamhub.app.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import com.google.gson.Gson
import com.streamhub.app.data.api.SharedHttpClient
import com.streamhub.app.data.models.PlaybackProgress
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject

/**
 * Bidirectional Cloudflare KV cloud continuity manager linking Android & Windows PC.
 *
 * Syncs Profile, My List, Watch History, and Recent Searches automatically across:
 * - Permanent Owner account (signed via Owner password or QR)
 * - Permanent VIP account (signed via VIP code or QR)
 * - Single-device 30-day Voucher accounts bound to the same voucher code
 */
object CloudSyncManager {

    private const val TAG = "CloudSyncManager"
    private const val META_PREFS = "streamhub_cloud_sync_meta"
    private const val KEY_META_JSON = "sync_meta_v1"
    private const val KEY_LAST_ACCOUNT_PREFIX = "last_account_prefix_v1"
    private const val FOREGROUND_POLL_MS = 15_000L

    private val gson = Gson()
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()
    private val baseUrl = StreamBackendConfig.DEFAULT_BASE_URL
    private val syncScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val syncMutex = Mutex()
    private val metaLock = Any()

    enum class SyncState { IDLE, RESTORING, SYNCED, NEEDS_REAUTH, ERROR }

    private val _syncState = MutableStateFlow(SyncState.IDLE)
    val syncState: StateFlow<SyncState> = _syncState.asStateFlow()

    private val _lastSyncedAtMs = MutableStateFlow(0L)
    val lastSyncedAtMs: StateFlow<Long> = _lastSyncedAtMs.asStateFlow()

    @Volatile
    private var initialPullCompleted: Boolean = false

    @Volatile
    private var appContext: Context? = null

    @Volatile
    private var isApplyingRemote: Boolean = false

    @Volatile
    private var syncDirty: Boolean = false

    private var batchRestoreDepth: Int = 0
    private var batchRestoreHadMutation: Boolean = false

    @Volatile
    private var cachedMeta: SyncMeta? = null

    private var pendingPushJob: Job? = null
    private var foregroundSyncJob: Job? = null
    private val managersReady = CompletableDeferred<Unit>()

    fun notifyManagersReady() {
        managersReady.complete(Unit)
    }

    private data class SyncCredentials(val syncId: String, val syncToken: String, val adminToken: String)

    private data class SyncMeta(
        var profileUpdatedAt: Long = 0L,
        var myListUpdatedAt: Long = 0L,
        var watchHistoryUpdatedAt: Long = 0L,
        var recentSearchesUpdatedAt: Long = 0L,
        var myListClearedAt: Long = 0L,
        var watchHistoryClearedAt: Long = 0L,
        var deletedMyListIds: MutableMap<String, Long>? = mutableMapOf(),
        var deletedHistoryIds: MutableMap<String, Long>? = mutableMapOf()
    )

    private data class SyncedProfileDto(
        val customName: String = "",
        val customTagline: String = "",
        val avatarPresetIndex: Int = 0,
        val memberId: String = "",
        val avatarUri: String = "",
        val backgroundUri: String = ""
    )

    private data class SyncedStatsDto(
        val totalWatchMs: Long = 0L,
        val animeWatchMs: Long = 0L,
        val movieWatchMs: Long = 0L,
        val seriesWatchMs: Long = 0L,
        val streakDays: Int = 0,
        val lastWatchDate: String = ""
    )

    private data class CloudSyncPayloadDto(
        val sourcePlatform: String = "",
        val profile: SyncedProfileDto? = null,
        val userStats: SyncedStatsDto? = null,
        val myListIds: List<String>? = null,
        val watchHistory: List<PlaybackProgress>? = null,
        val recentSearches: List<String>? = null,
        val profileUpdatedAt: Long = 0L,
        val myListUpdatedAt: Long = 0L,
        val watchHistoryUpdatedAt: Long = 0L,
        val recentSearchesUpdatedAt: Long = 0L,
        val myListClearedAt: Long = 0L,
        val watchHistoryClearedAt: Long = 0L,
        val deletedMyListIds: Map<String, Long>? = null,
        val deletedHistoryIds: Map<String, Long>? = null
    )

    fun initAndSync(context: Context) {
        val ctx = context.applicationContext
        appContext = ctx
        syncScope.launch {
            withTimeoutOrNull(10_000L) { managersReady.await() }
            syncMutex.withLock {
                pullAndMergeLocked(ctx)
                if (syncDirty && AccessGateManager.isUnlocked.value) {
                    pushSnapshotLocked(ctx)
                }
            }
        }
    }

    fun startForegroundSync(context: Context) {
        val ctx = context.applicationContext
        appContext = ctx
        foregroundSyncJob?.cancel()
        foregroundSyncJob = syncScope.launch {
            while (isActive) {
                delay(FOREGROUND_POLL_MS)
                pullAndMerge(ctx)
            }
        }
    }

    fun stopForegroundSync() {
        foregroundSyncJob?.cancel()
        foregroundSyncJob = null
    }

    fun pullAndMergeAsync(context: Context? = null) {
        val ctx = context?.applicationContext ?: appContext ?: return
        appContext = ctx
        syncScope.launch { pullAndMerge(ctx) }
    }

    fun pushSnapshotAsync(context: Context? = null) {
        val ctx = context?.applicationContext ?: appContext ?: return
        appContext = ctx
        syncScope.launch { pushSnapshot(ctx) }
    }

    fun markProfileMutated() {
        if (isApplyingRemote || appContext == null) return
        synchronized(metaLock) {
            val meta = loadMeta()
            meta.profileUpdatedAt = nextTimestamp(meta.profileUpdatedAt)
            saveMetaLocked(meta)
        }
        syncDirty = true
        scheduleDebouncedPush(50L)
    }

    fun markStatsMutated() {
        if (isApplyingRemote || appContext == null) return
        syncDirty = true
        scheduleDebouncedPush(2500L)
    }

    fun markSearchesMutated() {
        if (isApplyingRemote || appContext == null) return
        synchronized(metaLock) {
            val meta = loadMeta()
            meta.recentSearchesUpdatedAt = nextTimestamp(meta.recentSearchesUpdatedAt)
            saveMetaLocked(meta)
        }
        syncDirty = true
        scheduleDebouncedPush(50L)
    }

    fun markMyListMutated(
        upsertedIds: Collection<String> = emptyList(),
        removedIds: Collection<String> = emptyList(),
        clearedAll: Boolean = false
    ) {
        if (isApplyingRemote || appContext == null) return
        synchronized(metaLock) {
            val meta = loadMeta()
            val ts = nextTimestamp(meta.myListUpdatedAt)
            meta.myListUpdatedAt = ts
            if (clearedAll) {
                meta.myListClearedAt = ts
                meta.deletedMyListIds = mutableMapOf()
            } else {
                val delMap = meta.deletedMyListIds ?: mutableMapOf<String, Long>().also { meta.deletedMyListIds = it }
                upsertedIds.forEach { removeIgnoreCase(delMap, it) }
                removedIds.forEach { if (it.isNotBlank()) delMap[it] = ts }
                pruneTombstones(delMap, meta.myListClearedAt)
            }
            saveMetaLocked(meta)
        }
        syncDirty = true
        scheduleDebouncedPush(50L)
    }

    fun markHistoryMutated(
        upsertedIds: Collection<String> = emptyList(),
        removedIds: Collection<String> = emptyList(),
        clearedAll: Boolean = false,
        immediate: Boolean = true
    ) {
        if (isApplyingRemote || appContext == null) return
        synchronized(metaLock) {
            val meta = loadMeta()
            val ts = nextTimestamp(meta.watchHistoryUpdatedAt)
            meta.watchHistoryUpdatedAt = ts
            if (clearedAll) {
                meta.watchHistoryClearedAt = ts
                meta.deletedHistoryIds = mutableMapOf()
            } else {
                val delMap = meta.deletedHistoryIds ?: mutableMapOf<String, Long>().also { meta.deletedHistoryIds = it }
                upsertedIds.forEach { removeIgnoreCase(delMap, it) }
                removedIds.forEach { if (it.isNotBlank()) delMap[it] = ts }
                pruneTombstones(delMap, meta.watchHistoryClearedAt)
            }
            saveMetaLocked(meta)
        }
        syncDirty = true
        scheduleDebouncedPush(if (immediate) 50L else 3500L)
    }

    fun beginBatchRestore() {
        synchronized(metaLock) {
            batchRestoreDepth++
            if (batchRestoreDepth == 1) batchRestoreHadMutation = false
            pendingPushJob?.cancel()
            pendingPushJob = null
        }
    }

    fun endBatchRestore(commitPush: Boolean = true) {
        val ctx = appContext
        synchronized(metaLock) {
            if (batchRestoreDepth > 0) batchRestoreDepth--
            if (batchRestoreDepth == 0) {
                val shouldPush = commitPush && batchRestoreHadMutation
                batchRestoreHadMutation = false
                if (shouldPush && ctx != null) {
                    syncDirty = true
                    pendingPushJob?.cancel()
                    pendingPushJob = syncScope.launch {
                        delay(150L)
                        pushSnapshot(ctx)
                    }
                }
            }
        }
    }

    private fun scheduleDebouncedPush(delayMs: Long) {
        val ctx = appContext ?: return
        synchronized(metaLock) {
            if (batchRestoreDepth > 0) {
                batchRestoreHadMutation = true
                return
            }
            pendingPushJob?.cancel()
            pendingPushJob = syncScope.launch {
                delay(delayMs.coerceAtLeast(50L))
                pushSnapshot(ctx)
            }
        }
    }

    fun buildSyncPayload(): Map<String, Any> {
        val profile = UserProfileManager.profileFlow.value
        val stats = UserStatsManager.exportStatsSnapshot()
        val metaSnapshot = synchronized(metaLock) {
            val m = loadMeta()
            m.copy(
                deletedMyListIds = m.deletedMyListIds?.toMutableMap() ?: mutableMapOf(),
                deletedHistoryIds = m.deletedHistoryIds?.toMutableMap() ?: mutableMapOf()
            )
        }
        val syncedAvatarUri = when {
            profile.avatarUri.isBlank() -> ""
            profile.avatarUri.startsWith("https://", ignoreCase = true) ||
                profile.avatarUri.startsWith("data:image/", ignoreCase = true) -> profile.avatarUri
            else -> UserProfileManager.getAvatarThumbnailBase64()
        }
        val syncedBackgroundUri = when {
            profile.backgroundUri.startsWith("https://", ignoreCase = true) ||
                (profile.backgroundUri.startsWith("data:image/", ignoreCase = true) && profile.backgroundUri.length <= 49_152) ->
                profile.backgroundUri
            else -> ""
        }
        return mapOf(
            "sourcePlatform" to "ANDROID",
            "profile" to mapOf(
                "customName" to profile.customName,
                "customTagline" to profile.customTagline,
                "avatarPresetIndex" to profile.avatarPresetIndex,
                "memberId" to profile.memberId,
                "avatarUri" to syncedAvatarUri,
                "backgroundUri" to syncedBackgroundUri
            ),
            "userStats" to mapOf(
                "totalWatchMs" to stats.totalWatchMs,
                "animeWatchMs" to stats.animeWatchMs,
                "movieWatchMs" to stats.movieWatchMs,
                "seriesWatchMs" to stats.seriesWatchMs,
                "streakDays" to stats.streakDays,
                "lastWatchDate" to stats.lastWatchDate
            ),
            "myListIds" to MyListManager.myListFlow.value.toList(),
            "watchHistory" to WatchHistoryManager.historyFlow.value.values
                .sortedByDescending { it.lastUpdated }
                .take(50),
            "recentSearches" to SearchHistoryManager.historyFlow.value.take(12),
            "profileUpdatedAt" to metaSnapshot.profileUpdatedAt,
            "myListUpdatedAt" to metaSnapshot.myListUpdatedAt,
            "watchHistoryUpdatedAt" to metaSnapshot.watchHistoryUpdatedAt,
            "recentSearchesUpdatedAt" to metaSnapshot.recentSearchesUpdatedAt,
            "myListClearedAt" to metaSnapshot.myListClearedAt,
            "watchHistoryClearedAt" to metaSnapshot.watchHistoryClearedAt,
            "deletedMyListIds" to (metaSnapshot.deletedMyListIds ?: emptyMap()),
            "deletedHistoryIds" to (metaSnapshot.deletedHistoryIds ?: emptyMap())
        )
    }

    suspend fun pullAndMerge(context: Context? = appContext) {
        val ctx = context?.applicationContext ?: return
        withTimeoutOrNull(10_000L) { managersReady.await() }
        syncMutex.withLock {
            pullAndMergeLocked(ctx)
            if (syncDirty) {
                pushSnapshotLocked(ctx)
            }
        }
    }

    private suspend fun pullAndMergeLocked(ctx: Context) {
        val creds = resolveSyncCredentials()
        if (creds == null) {
            if (AccessGateManager.isUnlocked.value) _syncState.value = SyncState.NEEDS_REAUTH
            return
        }
        val prefs = ctx.getSharedPreferences(META_PREFS, Context.MODE_PRIVATE)
        val curPrefix = when {
            creds.syncId.startsWith("owner_") -> "owner"
            creds.syncId.startsWith("vip_perm_") -> "vip"
            else -> "voucher"
        }
        val prevPrefix = prefs.getString(KEY_LAST_ACCOUNT_PREFIX, "").orEmpty()
        val switchedAccountTier = prevPrefix.isNotBlank() && prevPrefix != curPrefix
        if (switchedAccountTier) {
            Log.w(TAG, "Account tier switched ($prevPrefix -> $curPrefix) — skipping auto-push of previous account's local data.")
            syncDirty = false
        }
        if (!initialPullCompleted) _syncState.value = SyncState.RESTORING
        runCatching {
            val deviceId = VoucherManager.getHashedDeviceId(ctx)
            val reqBuilder = Request.Builder()
                .url("$baseUrl/api/sync/${android.net.Uri.encode(creds.syncId)}")
                .get()
                .header("X-Device-Id", deviceId)
                .header("X-Platform", "ANDROID")
                .header("X-Device-Name", resolveDeviceName())
                .header("X-App-Version", com.streamhub.app.BuildConfig.VERSION_NAME)
            if (creds.syncToken.isNotBlank()) {
                reqBuilder.header("X-Sync-Token", creds.syncToken)
            }
            if (creds.adminToken.isNotBlank()) {
                reqBuilder.header("Authorization", "Bearer ${creds.adminToken}")
            }

            SharedHttpClient.baseClient.newCall(reqBuilder.build()).execute().use { res ->
                val body = res.body?.string().orEmpty()
                if (res.code == 401 || res.code == 403) {
                    val isBan = res.code == 403 &&
                        (body.contains("SESSION_REVOKED", ignoreCase = true) ||
                            body.contains("DEVICE_BANNED", ignoreCase = true) ||
                            body.contains("IP_BANNED", ignoreCase = true))
                    if (isBan) {
                        Log.w(TAG, "Cloud sync rejected (${res.code}) — relocking app.")
                        syncDirty = false
                        AccessGateManager.lockApp()
                    } else {
                        Log.w(TAG, "Cloud sync auth missing/expired (HTTP ${res.code}) — prompting re-auth.")
                        _syncState.value = SyncState.NEEDS_REAUTH
                    }
                    return@use
                }
                if (!res.isSuccessful) {
                    _syncState.value = SyncState.ERROR
                    return@use
                }
                val json = JSONObject(body.ifBlank { "{}" })
                val payloadObj = json.optJSONObject("payload")
                if (payloadObj == null) {
                    initialPullCompleted = true
                    prefs.edit().putString(KEY_LAST_ACCOUNT_PREFIX, curPrefix).apply()
                    _lastSyncedAtMs.value = System.currentTimeMillis()
                    _syncState.value = SyncState.SYNCED
                    if (!switchedAccountTier && hasNonEmptyLocalSyncData()) {
                        syncDirty = true
                    }
                    return@use
                }
                val dto = gson.fromJson(payloadObj.toString(), CloudSyncPayloadDto::class.java) ?: return@use

                applyIncomingDto(dto)
                // Only open the restore gate AFTER incoming remote state is fully applied locally.
                initialPullCompleted = true
                prefs.edit().putString(KEY_LAST_ACCOUNT_PREFIX, curPrefix).apply()
                _lastSyncedAtMs.value = System.currentTimeMillis()
                _syncState.value = SyncState.SYNCED
            }
        }.onFailure {
            _syncState.value = SyncState.ERROR
            Log.w(TAG, "pullAndMerge failed: ${it.message}")
        }
    }

    private fun hasNonEmptyLocalSyncData(): Boolean {
        val prof = UserProfileManager.profileFlow.value
        return prof.customName.isNotBlank() ||
            prof.customTagline.isNotBlank() ||
            prof.avatarPresetIndex != 0 ||
            prof.avatarUri.isNotBlank() ||
            prof.backgroundUri.isNotBlank() ||
            MyListManager.myListFlow.value.isNotEmpty() ||
            WatchHistoryManager.historyFlow.value.isNotEmpty() ||
            SearchHistoryManager.historyFlow.value.isNotEmpty() ||
            UserStatsManager.exportStatsSnapshot().totalWatchMs > 0L
    }

    private fun applyIncomingDto(dto: CloudSyncPayloadDto) {
        isApplyingRemote = true
        try {
            var shouldPushBack = false
            var metaChanged = false
            var applyProfile = false
            var allowProfileBlankOverwrite = false
            var replaceSearches = false
            var mergeLegacySearches = false
            val effListCleared: Long
            val mergedListDeletes: MutableMap<String, Long>
            val effHistCleared: Long
            val mergedHistDeletes: MutableMap<String, Long>

            synchronized(metaLock) {
                val meta = loadMeta()

                // 1. Profile LWW
                if (dto.profile != null) {
                    if (dto.profileUpdatedAt > meta.profileUpdatedAt ||
                        (dto.profileUpdatedAt == 0L && meta.profileUpdatedAt == 0L)
                    ) {
                        applyProfile = true
                        allowProfileBlankOverwrite = dto.profileUpdatedAt > meta.profileUpdatedAt
                        if (dto.profileUpdatedAt > meta.profileUpdatedAt) {
                            meta.profileUpdatedAt = dto.profileUpdatedAt
                            metaChanged = true
                        }
                    } else if (meta.profileUpdatedAt > dto.profileUpdatedAt) {
                        shouldPushBack = true
                    }
                }

                // 2. RecentSearches LWW (empty list wipes recents when newer)
                if (dto.recentSearchesUpdatedAt > meta.recentSearchesUpdatedAt) {
                    replaceSearches = true
                    meta.recentSearchesUpdatedAt = dto.recentSearchesUpdatedAt
                    metaChanged = true
                } else if (meta.recentSearchesUpdatedAt > dto.recentSearchesUpdatedAt) {
                    shouldPushBack = true
                } else if (dto.recentSearchesUpdatedAt == 0L &&
                    meta.recentSearchesUpdatedAt == 0L &&
                    !dto.recentSearches.isNullOrEmpty()
                ) {
                    mergeLegacySearches = true
                }

                // 3. MyList CRDT LWW-Element-Set + Clear watermark
                val localListClearedBefore = meta.myListClearedAt
                effListCleared = maxOf(meta.myListClearedAt, dto.myListClearedAt)
                val localListDeletes = meta.deletedMyListIds ?: mutableMapOf()
                val remoteListDeletes = dto.deletedMyListIds.orEmpty()
                mergedListDeletes = mergeTombstones(localListDeletes, remoteListDeletes, effListCleared)
                if (effListCleared != meta.myListClearedAt || mergedListDeletes != localListDeletes) {
                    meta.myListClearedAt = effListCleared
                    meta.deletedMyListIds = mergedListDeletes
                    metaChanged = true
                }
                if (dto.myListUpdatedAt > meta.myListUpdatedAt) {
                    meta.myListUpdatedAt = dto.myListUpdatedAt
                    metaChanged = true
                } else if (meta.myListUpdatedAt > dto.myListUpdatedAt) {
                    shouldPushBack = true
                }
                if (localListClearedBefore > dto.myListClearedAt ||
                    hasExtraTombstones(mergedListDeletes, remoteListDeletes)
                ) {
                    shouldPushBack = true
                }

                // 4. WatchHistory CRDT LWW-Element-Set + Clear watermark
                val localHistClearedBefore = meta.watchHistoryClearedAt
                effHistCleared = maxOf(meta.watchHistoryClearedAt, dto.watchHistoryClearedAt)
                val localHistDeletes = meta.deletedHistoryIds ?: mutableMapOf()
                val remoteHistDeletes = dto.deletedHistoryIds.orEmpty()
                mergedHistDeletes = mergeTombstones(localHistDeletes, remoteHistDeletes, effHistCleared)
                if (effHistCleared != meta.watchHistoryClearedAt || mergedHistDeletes != localHistDeletes) {
                    meta.watchHistoryClearedAt = effHistCleared
                    meta.deletedHistoryIds = mergedHistDeletes
                    metaChanged = true
                }
                if (dto.watchHistoryUpdatedAt > meta.watchHistoryUpdatedAt) {
                    meta.watchHistoryUpdatedAt = dto.watchHistoryUpdatedAt
                    metaChanged = true
                } else if (meta.watchHistoryUpdatedAt > dto.watchHistoryUpdatedAt) {
                    shouldPushBack = true
                }
                if (localHistClearedBefore > dto.watchHistoryClearedAt ||
                    hasExtraTombstones(mergedHistDeletes, remoteHistDeletes)
                ) {
                    shouldPushBack = true
                }

                if (metaChanged) saveMetaLocked(meta)
            }

            if (applyProfile) {
                dto.profile?.let { p ->
                    if (allowProfileBlankOverwrite ||
                        p.customName.isNotBlank() ||
                        p.customTagline.isNotBlank() ||
                        p.memberId.isNotBlank() ||
                        p.avatarUri.isNotBlank() ||
                        p.backgroundUri.isNotBlank()
                    ) {
                        UserProfileManager.restoreProfile(
                            UserProfile(
                                customName = p.customName,
                                customTagline = p.customTagline,
                                avatarPresetIndex = p.avatarPresetIndex,
                                memberId = p.memberId,
                                avatarUri = p.avatarUri,
                                backgroundUri = p.backgroundUri
                            ),
                            allowBlankOverwrite = allowProfileBlankOverwrite
                        )
                    }
                }
            }

            MyListManager.applyCloudSync(
                cloudIds = dto.myListIds.orEmpty(),
                cloudUpdatedAtMs = dto.myListUpdatedAt,
                effectiveClearedAtMs = effListCleared,
                deletedIds = mergedListDeletes
            )

            WatchHistoryManager.applyCloudSync(
                cloudEntries = dto.watchHistory.orEmpty(),
                effectiveClearedAtMs = effHistCleared,
                deletedIds = mergedHistDeletes,
                sourcePlatform = dto.sourcePlatform
            )

            dto.userStats?.let { s ->
                val localStats = UserStatsManager.exportStatsSnapshot()
                if (localStats.totalWatchMs > s.totalWatchMs ||
                    localStats.animeWatchMs > s.animeWatchMs ||
                    localStats.movieWatchMs > s.movieWatchMs ||
                    localStats.seriesWatchMs > s.seriesWatchMs ||
                    localStats.streakDays > s.streakDays
                ) {
                    shouldPushBack = true
                }
                UserStatsManager.mergeCloudStats(
                    UserStatsSnapshot(
                        totalWatchMs = s.totalWatchMs,
                        animeWatchMs = s.animeWatchMs,
                        movieWatchMs = s.movieWatchMs,
                        seriesWatchMs = s.seriesWatchMs,
                        streakDays = s.streakDays,
                        lastWatchDate = s.lastWatchDate
                    )
                )
            }

            if (replaceSearches) {
                SearchHistoryManager.replaceFromCloud(dto.recentSearches.orEmpty())
            } else if (mergeLegacySearches) {
                SearchHistoryManager.restoreFromBackup(dto.recentSearches, mergeMode = true)
            }

            if (shouldPushBack) {
                syncDirty = true
            }
        } finally {
            isApplyingRemote = false
        }
    }

    suspend fun pushSnapshot(context: Context? = appContext) {
        val ctx = context?.applicationContext ?: return
        withTimeoutOrNull(10_000L) { managersReady.await() }
        syncMutex.withLock {
            pushSnapshotLocked(ctx)
        }
    }

    private fun pushSnapshotLocked(ctx: Context) {
        synchronized(metaLock) {
            if (batchRestoreDepth > 0) {
                batchRestoreHadMutation = true
                Log.i(TAG, "Deferring cloud push while batch restore is active.")
                return
            }
        }
        if (!initialPullCompleted) {
            // Restore gate: never overwrite cloud data before the first pull succeeds.
            Log.i(TAG, "Deferring cloud push until initial pull completes.")
            syncDirty = true
            return
        }
        val creds = resolveSyncCredentials()
        if (creds == null) {
            if (AccessGateManager.isUnlocked.value) _syncState.value = SyncState.NEEDS_REAUTH
            return
        }
        runCatching {
            val deviceId = VoucherManager.getHashedDeviceId(ctx)
            var payloadMap = buildSyncPayload()
            var bodyJson = gson.toJson(mapOf("payload" to payloadMap))
            if (bodyJson.toByteArray(Charsets.UTF_8).size > 124_000) {
                val trimmed = payloadMap.toMutableMap()
                val hist = (trimmed["watchHistory"] as? List<*>) ?: emptyList<Any>()
                if (hist.size > 20) trimmed["watchHistory"] = hist.take(20)
                bodyJson = gson.toJson(mapOf("payload" to trimmed))
                if (bodyJson.toByteArray(Charsets.UTF_8).size > 124_000) {
                    val prof = (trimmed["profile"] as? Map<*, *>)?.mapValues { (k, v) ->
                        if ((k == "avatarUri" || k == "backgroundUri") && (v as? String)?.startsWith("data:image/") == true) "" else v
                    }
                    if (prof != null) trimmed["profile"] = prof
                    bodyJson = gson.toJson(mapOf("payload" to trimmed))
                }
                if (bodyJson.toByteArray(Charsets.UTF_8).size > 128_000) {
                    Log.w(TAG, "Cloud sync payload still exceeds 128 KB after trim — skipping push.")
                    syncDirty = false
                    return@runCatching
                }
            }
            val reqBuilder = Request.Builder()
                .url("$baseUrl/api/sync/${android.net.Uri.encode(creds.syncId)}")
                .put(bodyJson.toRequestBody(jsonMediaType))
                .header("X-Device-Id", deviceId)
                .header("X-Platform", "ANDROID")
                .header("X-Device-Name", resolveDeviceName())
                .header("X-App-Version", com.streamhub.app.BuildConfig.VERSION_NAME)
            if (creds.syncToken.isNotBlank()) {
                reqBuilder.header("X-Sync-Token", creds.syncToken)
            }
            if (creds.adminToken.isNotBlank()) {
                reqBuilder.header("Authorization", "Bearer ${creds.adminToken}")
            }

            SharedHttpClient.baseClient.newCall(reqBuilder.build()).execute().use { res ->
                val respBody = if (res.code == 403) res.body?.string().orEmpty() else ""
                if (res.code == 401 || res.code == 403) {
                    val isBan = res.code == 403 &&
                        (respBody.contains("SESSION_REVOKED", ignoreCase = true) ||
                            respBody.contains("DEVICE_BANNED", ignoreCase = true) ||
                            respBody.contains("IP_BANNED", ignoreCase = true))
                    if (isBan) {
                        Log.w(TAG, "Cloud sync PUT rejected (${res.code}) — relocking app.")
                        syncDirty = false
                        AccessGateManager.lockApp()
                    } else {
                        Log.w(TAG, "Cloud sync PUT auth error (HTTP ${res.code}) — prompting re-auth.")
                        syncDirty = false
                        _syncState.value = SyncState.NEEDS_REAUTH
                    }
                    return@use
                }
                if (res.code == 413 || res.code == 400) {
                    Log.w(TAG, "Cloud sync PUT rejected with HTTP ${res.code} — dropping retry loop.")
                    syncDirty = false
                    _syncState.value = SyncState.ERROR
                    return@use
                }
                if (res.isSuccessful) {
                    syncDirty = false
                    _lastSyncedAtMs.value = System.currentTimeMillis()
                    _syncState.value = SyncState.SYNCED
                } else {
                    syncDirty = AccessGateManager.isUnlocked.value
                    _syncState.value = SyncState.ERROR
                }
            }
        }.onFailure {
            if (AccessGateManager.isUnlocked.value) {
                syncDirty = true
                _syncState.value = SyncState.ERROR
            }
            Log.w(TAG, "pushSnapshot failed: ${it.message}")
        }
    }

    fun resetSyncStateOnLock(context: Context? = appContext) {
        pendingPushJob?.cancel()
        pendingPushJob = null
        foregroundSyncJob?.cancel()
        foregroundSyncJob = null
        syncDirty = false
        initialPullCompleted = false
        _syncState.value = SyncState.IDLE
        _lastSyncedAtMs.value = 0L
        synchronized(metaLock) {
            cachedMeta = SyncMeta()
            val ctx = context?.applicationContext ?: appContext
            ctx?.getSharedPreferences(META_PREFS, Context.MODE_PRIVATE)?.edit()?.remove(KEY_META_JSON)?.apply()
        }
    }

    private fun resolveDeviceName(): String {
        val mfg = android.os.Build.MANUFACTURER.orEmpty().trim()
        val model = android.os.Build.MODEL.orEmpty().trim()
        if (model.isBlank()) return mfg.ifBlank { "Android" }
        return if (mfg.isNotBlank() && !model.startsWith(mfg, ignoreCase = true)) "$mfg $model" else model
    }

    private fun resolveSyncCredentials(): SyncCredentials? {
        if (!AccessGateManager.isUnlocked.value) return null
        val (unlockType, storedCode) = AccessGateManager.getStoredUnlockCredential()
        val (storedSyncId, storedSyncToken) = AccessGateManager.getStoredSyncCredentials()
        val adminToken = AdminManager.getValidAdminToken().orEmpty()
        return if (unlockType == AccessGateManager.UNLOCK_TYPE_PERMANENT) {
            if (storedSyncId.isBlank() || (storedSyncToken.isBlank() && adminToken.isBlank())) null
            else SyncCredentials(storedSyncId, storedSyncToken, adminToken)
        } else {
            val code = storedSyncId.ifBlank { storedCode.trim().uppercase() }
            if (code.isBlank() || storedSyncToken.isBlank()) null
            else SyncCredentials(code, storedSyncToken, "")
        }
    }

    private fun nextTimestamp(existing: Long): Long =
        maxOf(existing + 1L, System.currentTimeMillis())

    private fun removeIgnoreCase(map: MutableMap<String, Long>, id: String) {
        val keys = map.keys.filter { it.equals(id, ignoreCase = true) }
        keys.forEach { map.remove(it) }
    }

    private fun mergeTombstones(
        local: Map<String, Long>,
        remote: Map<String, Long>,
        clearedAtMs: Long
    ): MutableMap<String, Long> {
        val merged = mutableMapOf<String, Long>()
        local.forEach { (k, v) -> if (v > clearedAtMs) merged[k] = v }
        remote.forEach { (k, v) ->
            if (v > clearedAtMs) {
                val existingKey = merged.keys.firstOrNull { it.equals(k, ignoreCase = true) }
                if (existingKey == null) {
                    merged[k] = v
                } else if (v > (merged[existingKey] ?: 0L)) {
                    merged[existingKey] = v
                }
            }
        }
        pruneTombstones(merged, clearedAtMs)
        return merged
    }

    private fun pruneTombstones(map: MutableMap<String, Long>, clearedAtMs: Long) {
        val thirtyDaysAgo = System.currentTimeMillis() - (30L * 24 * 60 * 60 * 1000)
        val cutoff = maxOf(clearedAtMs, thirtyDaysAgo)
        map.entries.removeIf { it.value <= cutoff }
        if (map.size > 100) {
            val toDrop = map.entries.sortedBy { it.value }.take(map.size - 100).map { it.key }
            toDrop.forEach { map.remove(it) }
        }
    }

    private fun hasExtraTombstones(local: Map<String, Long>, remote: Map<String, Long>): Boolean {
        return local.any { (k, v) ->
            val remoteVal = remote.entries.firstOrNull { it.key.equals(k, ignoreCase = true) }?.value ?: 0L
            v > remoteVal
        }
    }

    private fun getMetaPrefs(): SharedPreferences? =
        appContext?.getSharedPreferences(META_PREFS, Context.MODE_PRIVATE)

    private fun loadMeta(): SyncMeta {
        cachedMeta?.let { return it }
        val json = getMetaPrefs()?.getString(KEY_META_JSON, null)
        val parsed = runCatching {
            if (json.isNullOrBlank()) SyncMeta() else gson.fromJson(json, SyncMeta::class.java) ?: SyncMeta()
        }.getOrDefault(SyncMeta())
        if (parsed.deletedMyListIds == null) parsed.deletedMyListIds = mutableMapOf()
        if (parsed.deletedHistoryIds == null) parsed.deletedHistoryIds = mutableMapOf()
        cachedMeta = parsed
        return parsed
    }

    private fun saveMetaLocked(meta: SyncMeta) {
        cachedMeta = meta
        getMetaPrefs()?.edit()?.putString(KEY_META_JSON, gson.toJson(meta))?.apply()
    }
}
