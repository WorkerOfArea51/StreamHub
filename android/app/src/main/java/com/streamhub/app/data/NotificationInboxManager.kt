package com.streamhub.app.data

import android.app.NotificationManager
import android.content.Context
import android.content.SharedPreferences
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject

data class AppNotificationItem(
    val id: String,
    val title: String,
    val message: String,
    val category: String, // "RELEASE", "BROADCAST", "SYSTEM"
    val mediaId: String = "",
    val episodeIndex: Int = -1,
    val createdAtUtcMs: Long = System.currentTimeMillis(),
    val expiresAtUtcMs: Long = 0L,
    val isSeen: Boolean = false
)

/**
 * Persistent in-app Notification Inbox manager for Android (Data layer - zero UI imports).
 * Tracks My List new episodes/franchise releases, Cloudflare broadcasts, and system alerts
 * until explicitly dismissed or expired, powering the Notification Bell badge & Inbox screen.
 */
object NotificationInboxManager {

    const val CATEGORY_RELEASE = "RELEASE"
    const val CATEGORY_BROADCAST = "BROADCAST"
    const val CATEGORY_SYSTEM = "SYSTEM"

    private const val PREFS_NAME = "streamhub_notifications_inbox"
    private const val KEY_ITEMS_JSON = "items_json"
    private const val KEY_DISMISSED_IDS = "dismissed_ids"
    private const val KEY_BROADCAST_ALERTS = "broadcast_alerts_enabled"
    private const val MAX_ITEMS = 80
    private const val MAX_DISMISSED_IDS = 200

    private val lock = Any()
    private val expiryScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var expiryTimerJob: Job? = null
    private var appContext: Context? = null
    private var prefs: SharedPreferences? = null
    private val items = mutableListOf<AppNotificationItem>()
    private val dismissedIds = linkedSetOf<String>()

    private val _itemsFlow = MutableStateFlow<List<AppNotificationItem>>(emptyList())
    val itemsFlow: StateFlow<List<AppNotificationItem>> = _itemsFlow.asStateFlow()

    private val _unreadCountFlow = MutableStateFlow(0)
    val unreadCountFlow: StateFlow<Int> = _unreadCountFlow.asStateFlow()

    private val _broadcastAlertsEnabled = MutableStateFlow(true)
    val broadcastAlertsEnabled: StateFlow<Boolean> = _broadcastAlertsEnabled.asStateFlow()

    fun init(context: Context) {
        synchronized(lock) {
            appContext = context.applicationContext
            if (prefs != null) {
                if (pruneExpiredLocked()) {
                    saveLocked()
                    publishLocked()
                }
                return
            }
            val p = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            prefs = p
            _broadcastAlertsEnabled.value = p.getBoolean(KEY_BROADCAST_ALERTS, true)

            p.getStringSet(KEY_DISMISSED_IDS, null)?.let { saved ->
                dismissedIds.addAll(saved)
            }

            val rawJson = p.getString(KEY_ITEMS_JSON, null)
            if (!rawJson.isNullOrBlank()) {
                runCatching {
                    val arr = JSONArray(rawJson)
                    for (i in 0 until arr.length()) {
                        val o = arr.getJSONObject(i)
                        items.add(
                            AppNotificationItem(
                                id = o.optString("id", ""),
                                title = o.optString("title", ""),
                                message = o.optString("message", ""),
                                category = o.optString("category", CATEGORY_SYSTEM),
                                mediaId = o.optString("mediaId", ""),
                                episodeIndex = o.optInt("episodeIndex", -1),
                                createdAtUtcMs = o.optLong("createdAtUtcMs", System.currentTimeMillis()),
                                expiresAtUtcMs = o.optLong("expiresAtUtcMs", 0L),
                                isSeen = o.optBoolean("isSeen", false)
                            )
                        )
                    }
                }
            }
            pruneExpiredLocked()
            publishLocked()
        }
    }

    fun setBroadcastAlertsEnabled(enabled: Boolean) {
        synchronized(lock) {
            _broadcastAlertsEnabled.value = enabled
            prefs?.edit()?.putBoolean(KEY_BROADCAST_ALERTS, enabled)?.apply()
        }
    }

    fun recordReleaseNotification(
        id: String,
        title: String,
        message: String,
        mediaId: String,
        episodeIndex: Int = -1
    ) {
        val now = System.currentTimeMillis()
        addIfNotDismissed(
            AppNotificationItem(
                id = id,
                title = title,
                message = message,
                category = CATEGORY_RELEASE,
                mediaId = mediaId,
                episodeIndex = episodeIndex,
                createdAtUtcMs = now,
                expiresAtUtcMs = now + 7L * 86_400_000L,
                isSeen = false
            )
        )
    }

    fun recordBroadcastNotification(
        id: String,
        title: String,
        message: String,
        createdAtMs: Long,
        expiresAtMs: Long
    ) {
        if (!_broadcastAlertsEnabled.value) return
        val now = System.currentTimeMillis()
        val effectiveCreated = if (createdAtMs > 0L) createdAtMs else now
        val effectiveExpires = if (expiresAtMs > 0L) expiresAtMs else now + 7L * 86_400_000L
        if (effectiveExpires <= now) return

        val normalizedId = if (id.startsWith("bcast_")) id else "bcast_$id"
        addIfNotDismissed(
            AppNotificationItem(
                id = normalizedId,
                title = title.ifBlank { "StreamHub Announcement" },
                message = message,
                category = CATEGORY_BROADCAST,
                createdAtUtcMs = effectiveCreated,
                expiresAtUtcMs = effectiveExpires,
                isSeen = false
            )
        )
    }

    fun recordSystemTestNotification() {
        val now = System.currentTimeMillis()
        addIfNotDismissed(
            AppNotificationItem(
                id = "test_$now",
                title = "StreamHub Notification Active",
                message = "New episode releases for My List titles and system alerts will appear here automatically.",
                category = CATEGORY_SYSTEM,
                createdAtUtcMs = now,
                expiresAtUtcMs = now + 24L * 3_600_000L,
                isSeen = false
            )
        )
    }

    fun markAsSeen(id: String) {
        if (id.isBlank()) return
        synchronized(lock) {
            val idx = items.indexOfFirst { it.id == id }
            if (idx >= 0 && !items[idx].isSeen) {
                items[idx] = items[idx].copy(isSeen = true)
                saveLocked()
                publishLocked()
            }
        }
    }

    fun markAllAsSeen() {
        synchronized(lock) {
            var changed = false
            for (i in items.indices) {
                if (!items[i].isSeen) {
                    items[i] = items[i].copy(isSeen = true)
                    changed = true
                }
            }
            if (changed) {
                saveLocked()
                publishLocked()
            }
        }
    }

    fun dismissById(id: String) {
        if (id.isBlank()) return
        synchronized(lock) {
            val removed = items.removeAll { it.id == id }
            if (removed) {
                addDismissedIdLocked(id)
                saveLocked()
                publishLocked()
            }
        }
    }

    fun dismissAll() {
        synchronized(lock) {
            if (items.isEmpty()) return
            items.forEach { addDismissedIdLocked(it.id) }
            items.clear()
            saveLocked()
            publishLocked()
        }
    }

    private fun addIfNotDismissed(entry: AppNotificationItem) {
        if (entry.id.isBlank()) return
        synchronized(lock) {
            if (entry.category == CATEGORY_BROADCAST) {
                if (items.removeAll { it.category == CATEGORY_BROADCAST && it.id != entry.id }) {
                    saveLocked()
                    publishLocked()
                }
            }
            if (dismissedIds.contains(entry.id)) return
            if (items.any { it.id == entry.id }) return
            pruneExpiredLocked()
            items.add(0, entry)
            while (items.size > MAX_ITEMS) {
                items.removeAt(items.lastIndex)
            }
            saveLocked()
            publishLocked()
        }
    }

    private fun addDismissedIdLocked(id: String) {
        dismissedIds.add(id)
        while (dismissedIds.size > MAX_DISMISSED_IDS) {
            val oldest = dismissedIds.firstOrNull() ?: break
            dismissedIds.remove(oldest)
        }
    }

    fun pruneExpiredNow() {
        var expiredBroadcastRemoved = false
        synchronized(lock) {
            val now = System.currentTimeMillis()
            expiredBroadcastRemoved = items.any { it.category == CATEGORY_BROADCAST && it.expiresAtUtcMs in 1L..now }
            if (pruneExpiredLocked()) {
                saveLocked()
                publishLocked()
            } else {
                scheduleNextExpiryLocked()
            }
        }
        if (expiredBroadcastRemoved) {
            cancelSystemBroadcastNotification()
        }
    }

    fun clearBroadcastNotifications() {
        var changed = false
        synchronized(lock) {
            changed = items.removeAll { it.category == CATEGORY_BROADCAST }
            if (changed) {
                saveLocked()
                publishLocked()
            }
        }
        if (changed) {
            cancelSystemBroadcastNotification()
        }
    }

    private fun cancelSystemBroadcastNotification() {
        appContext?.let { ctx ->
            val nm = ctx.getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
            nm?.cancel(NotificationAlertManager.NOTIFICATION_ID_ADMIN_ANNOUNCEMENT)
        }
    }

    private fun pruneExpiredLocked(): Boolean {
        val now = System.currentTimeMillis()
        return items.removeAll { it.expiresAtUtcMs in 1L..now }
    }

    private fun publishLocked() {
        val sorted = items.sortedByDescending { it.createdAtUtcMs }
        _itemsFlow.value = sorted
        _unreadCountFlow.value = sorted.count { !it.isSeen }
        scheduleNextExpiryLocked(sorted)
    }

    private fun scheduleNextExpiryLocked(currentItems: List<AppNotificationItem> = items) {
        expiryTimerJob?.cancel()
        val now = System.currentTimeMillis()
        val nextExpiry = currentItems
            .asSequence()
            .filter { it.expiresAtUtcMs > 0L }
            .minOfOrNull { it.expiresAtUtcMs } ?: return

        val waitMs = (nextExpiry - now).coerceAtLeast(250L)
        expiryTimerJob = expiryScope.launch {
            var remaining = waitMs
            while (remaining > 0L) {
                val slice = remaining.coerceAtMost(3_600_000L)
                delay(slice)
                remaining -= slice
            }
            pruneExpiredNow()
        }
    }

    private fun saveLocked() {
        val p = prefs ?: return
        val arr = JSONArray()
        for (n in items) {
            arr.put(
                JSONObject().apply {
                    put("id", n.id)
                    put("title", n.title)
                    put("message", n.message)
                    put("category", n.category)
                    put("mediaId", n.mediaId)
                    put("episodeIndex", n.episodeIndex)
                    put("createdAtUtcMs", n.createdAtUtcMs)
                    put("expiresAtUtcMs", n.expiresAtUtcMs)
                    put("isSeen", n.isSeen)
                }
            )
        }
        p.edit()
            .putString(KEY_ITEMS_JSON, arr.toString())
            .putStringSet(KEY_DISMISSED_IDS, dismissedIds.toSet())
            .apply()
    }
}
