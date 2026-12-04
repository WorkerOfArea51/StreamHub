package com.streamhub.app.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject

data class MyListItem(
    val mediaId: String,
    val addedAt: Long = System.currentTimeMillis(),
    val isFavorite: Boolean = true,
    val collection: String = "Favorites"
)

/**
 * Enhanced Netflix & Crunchyroll Grade MyList & Watchlist Manager.
 *
 * Persists:
 * - Added timestamp for chronological "Recently Added" sorting.
 * - Favorites status.
 * - Custom user collections & folders.
 * - Backward-compatible `myListFlow` for instant lookups.
 */
object MyListManager {

    private const val TAG = "MyListManager"
    private const val PREFS_NAME = "streamhub_my_list"
    private const val KEY_BOOKMARKS = "bookmarked_ids"
    private const val KEY_ITEM_PREFIX = "item_meta_"
    private const val KEY_COLLECTIONS = "user_collections_set"

    val SYSTEM_COLLECTIONS = linkedSetOf("Watchlist", "Favorites", "Must Watch", "Rewatch")

    private lateinit var appContext: Context

    private val _itemsFlow = MutableStateFlow<Map<String, MyListItem>>(emptyMap())
    val itemsFlow: StateFlow<Map<String, MyListItem>> = _itemsFlow.asStateFlow()

    private val _myListFlow = MutableStateFlow<Set<String>>(emptySet())
    val myListFlow: StateFlow<Set<String>> = _myListFlow.asStateFlow()

    private val _collectionsFlow = MutableStateFlow<Set<String>>(SYSTEM_COLLECTIONS)
    val collectionsFlow: StateFlow<Set<String>> = _collectionsFlow.asStateFlow()

    fun isSystemCollection(collectionName: String): Boolean {
        return SYSTEM_COLLECTIONS.any { it.equals(collectionName.trim(), ignoreCase = true) }
    }

    fun isReservedCollectionName(collectionName: String): Boolean {
        val clean = collectionName.trim()
        return isSystemCollection(clean) ||
            clean.equals("All", ignoreCase = true) ||
            clean.equals("All saved", ignoreCase = true)
    }

    fun init(context: Context) {
        if (::appContext.isInitialized) return
        appContext = context.applicationContext
        loadFromDisk()
    }

    private fun loadFromDisk() {
        val prefs = getPrefs()
        val savedIds = (prefs.getStringSet(KEY_BOOKMARKS, emptySet()) ?: emptySet()).toSet()
        val customCollections = (prefs.getStringSet(KEY_COLLECTIONS, emptySet()) ?: emptySet()).toSet()

        val map = mutableMapOf<String, MyListItem>()
        savedIds.forEach { id ->
            val jsonStr = prefs.getString(KEY_ITEM_PREFIX + id, null)
            if (jsonStr != null) {
                try {
                    val json = JSONObject(jsonStr)
                    map[id] = MyListItem(
                        mediaId = id,
                        addedAt = json.optLong("addedAt", System.currentTimeMillis()),
                        isFavorite = json.optBoolean("isFavorite", true),
                        collection = json.optString("collection", "Favorites")
                    )
                } catch (e: Exception) {
                    map[id] = MyListItem(mediaId = id)
                }
            } else {
                map[id] = MyListItem(mediaId = id)
            }
        }

        _itemsFlow.value = map
        _myListFlow.value = map.keys
        _collectionsFlow.value = (SYSTEM_COLLECTIONS + customCollections).toSet()
    }

    /**
     * Toggle bookmark state for a media item.
     * @return true if the item was added, false if it was removed
     */
    @Synchronized
    fun toggleBookmark(mediaId: String): Boolean {
        if (!::appContext.isInitialized) {
            Log.w(TAG, "toggleBookmark called before init — no-op")
            return false
        }
        val currentMap = _itemsFlow.value.toMutableMap()
        val prefs = getPrefs().edit()
        val isAdded: Boolean

        if (currentMap.containsKey(mediaId)) {
            currentMap.remove(mediaId)
            prefs.remove(KEY_ITEM_PREFIX + mediaId)
            isAdded = false
        } else {
            val item = MyListItem(
                mediaId = mediaId,
                addedAt = System.currentTimeMillis(),
                isFavorite = true,
                collection = "Favorites"
            )
            currentMap[mediaId] = item
            saveItemToPrefs(prefs, item)
            isAdded = true
        }

        val idSet = currentMap.keys.toSet()
        _itemsFlow.value = currentMap
        _myListFlow.value = idSet
        prefs.putStringSet(KEY_BOOKMARKS, idSet).apply()
        CloudSyncManager.markMyListMutated(
            upsertedIds = if (isAdded) listOf(mediaId) else emptyList(),
            removedIds = if (isAdded) emptyList() else listOf(mediaId)
        )
        return isAdded
    }

    fun toggle(mediaId: String): Boolean = toggleBookmark(mediaId)

    @Synchronized
    fun toggleFavorite(mediaId: String): Boolean {
        if (!::appContext.isInitialized) return false
        val currentMap = _itemsFlow.value.toMutableMap()
        val existing = currentMap[mediaId] ?: MyListItem(
            mediaId = mediaId,
            addedAt = System.currentTimeMillis(),
            isFavorite = false,
            collection = "Favorites"
        )
        val newFav = !existing.isFavorite
        val updated = existing.copy(
            isFavorite = newFav,
            collection = if (newFav && (existing.collection.equals("Watchlist", ignoreCase = true) || existing.collection.equals("Watch Later", ignoreCase = true))) "Favorites" else existing.collection
        )
        currentMap[mediaId] = updated

        val prefs = getPrefs().edit()
        saveItemToPrefs(prefs, updated)
        prefs.putStringSet(KEY_BOOKMARKS, currentMap.keys.toSet()).apply()

        _itemsFlow.value = currentMap
        _myListFlow.value = currentMap.keys.toSet()
        CloudSyncManager.markMyListMutated(upsertedIds = listOf(mediaId))
        return newFav
    }

    fun isBookmarked(mediaId: String): Boolean {
        return _myListFlow.value.contains(mediaId)
    }

    fun isFavorite(mediaId: String): Boolean {
        return _itemsFlow.value[mediaId]?.isFavorite == true
    }

    @Synchronized
    fun setCollection(mediaId: String, collectionName: String) {
        if (!::appContext.isInitialized) return
        val currentMap = _itemsFlow.value.toMutableMap()
        val existing = currentMap[mediaId] ?: MyListItem(
            mediaId = mediaId,
            addedAt = System.currentTimeMillis(),
            isFavorite = collectionName.equals("Favorites", ignoreCase = true),
            collection = collectionName
        )
        val updated = existing.copy(
            collection = collectionName,
            isFavorite = if (collectionName.equals("Favorites", ignoreCase = true)) true else existing.isFavorite
        )
        currentMap[mediaId] = updated

        val prefs = getPrefs().edit()
        saveItemToPrefs(prefs, updated)
        val idSet = currentMap.keys.toSet()
        prefs.putStringSet(KEY_BOOKMARKS, idSet).apply()

        _itemsFlow.value = currentMap
        _myListFlow.value = idSet
        CloudSyncManager.markMyListMutated(upsertedIds = listOf(mediaId))
    }

    @Synchronized
    fun removeFromList(mediaId: String) {
        if (!::appContext.isInitialized) return
        val currentMap = _itemsFlow.value.toMutableMap()
        if (currentMap.containsKey(mediaId)) {
            currentMap.remove(mediaId)
            val prefs = getPrefs().edit()
            prefs.remove(KEY_ITEM_PREFIX + mediaId)
            val idSet = currentMap.keys.toSet()
            prefs.putStringSet(KEY_BOOKMARKS, idSet).apply()
            _itemsFlow.value = currentMap
            _myListFlow.value = idSet
            CloudSyncManager.markMyListMutated(removedIds = listOf(mediaId))
        }
    }

    fun getItemCollection(mediaId: String): String {
        return _itemsFlow.value[mediaId]?.collection ?: "Favorites"
    }

    fun getItemsInCollectionCount(collectionName: String): Int {
        return _itemsFlow.value.values.count { it.collection.equals(collectionName.trim(), ignoreCase = true) }
    }

    @Synchronized
    fun addCustomCollection(collectionName: String): Boolean {
        if (!::appContext.isInitialized || collectionName.isBlank()) return false
        val trimmed = collectionName.trim()
        if (trimmed.length > 40 || isReservedCollectionName(trimmed) || _collectionsFlow.value.any { it.equals(trimmed, ignoreCase = true) }) {
            return false
        }
        val set = _collectionsFlow.value.toMutableSet()
        set.add(trimmed)
        _collectionsFlow.value = set

        val customOnly = set.filterNot { isSystemCollection(it) }.toSet()
        getPrefs().edit().putStringSet(KEY_COLLECTIONS, customOnly).apply()
        return true
    }

    @Synchronized
    fun renameCustomCollection(oldName: String, newName: String): Boolean {
        if (!::appContext.isInitialized || oldName.isBlank() || newName.isBlank()) return false
        val trimmedNew = newName.trim()
        val trimmedOld = oldName.trim()
        if (trimmedNew.length > 40 || isReservedCollectionName(trimmedOld) || isReservedCollectionName(trimmedNew)) return false
        if (_collectionsFlow.value.any { it.equals(trimmedNew, ignoreCase = true) }) return false

        val set = _collectionsFlow.value.toMutableSet()
        val match = set.firstOrNull { it.equals(trimmedOld, ignoreCase = true) } ?: return false
        set.remove(match)
        set.add(trimmedNew)
        _collectionsFlow.value = set

        val customOnly = set.filterNot { isSystemCollection(it) }.toSet()
        val prefs = getPrefs().edit()
        prefs.putStringSet(KEY_COLLECTIONS, customOnly)

        // Safe migration: update all items in this collection to the new name
        val currentMap = _itemsFlow.value.toMutableMap()
        var hasChanges = false
        currentMap.forEach { (id, item) ->
            if (item.collection.equals(trimmedOld, ignoreCase = true)) {
                val updated = item.copy(collection = trimmedNew)
                currentMap[id] = updated
                saveItemToPrefs(prefs, updated)
                hasChanges = true
            }
        }
        prefs.apply()

        if (hasChanges) {
            _itemsFlow.value = currentMap
        }
        return true
    }

    @Synchronized
    fun deleteCustomCollection(collectionName: String): Boolean {
        if (!::appContext.isInitialized || collectionName.isBlank()) return false
        val trimmed = collectionName.trim()
        if (isSystemCollection(trimmed)) return false

        val set = _collectionsFlow.value.toMutableSet()
        val match = set.firstOrNull { it.equals(trimmed, ignoreCase = true) } ?: return false
        set.remove(match)
        _collectionsFlow.value = set

        val customOnly = set.filterNot { isSystemCollection(it) }.toSet()
        val prefs = getPrefs().edit()
        prefs.putStringSet(KEY_COLLECTIONS, customOnly)

        // Safe migration: reassign items from deleted collection back to default "Favorites"
        val currentMap = _itemsFlow.value.toMutableMap()
        var hasChanges = false
        currentMap.forEach { (id, item) ->
            if (item.collection.equals(trimmed, ignoreCase = true)) {
                val updated = item.copy(collection = "Favorites", isFavorite = true)
                currentMap[id] = updated
                saveItemToPrefs(prefs, updated)
                hasChanges = true
            }
        }
        prefs.apply()

        if (hasChanges) {
            _itemsFlow.value = currentMap
        }
        return true
    }

    @Synchronized
    fun removeCompletedItems(completedMediaIds: Set<String>) {
        if (!::appContext.isInitialized || completedMediaIds.isEmpty()) return
        val currentMap = _itemsFlow.value.toMutableMap()
        val prefs = getPrefs().edit()

        completedMediaIds.forEach { id ->
            currentMap.remove(id)
            prefs.remove(KEY_ITEM_PREFIX + id)
        }

        val idSet = currentMap.keys.toSet()
        _itemsFlow.value = currentMap
        _myListFlow.value = idSet
        prefs.putStringSet(KEY_BOOKMARKS, idSet).apply()
        CloudSyncManager.markMyListMutated(removedIds = completedMediaIds)
    }

    @Synchronized
    fun clearAll() {
        if (!::appContext.isInitialized) return
        val prefs = getPrefs().edit()
        _itemsFlow.value.keys.forEach { id ->
            prefs.remove(KEY_ITEM_PREFIX + id)
        }
        prefs.remove(KEY_BOOKMARKS).apply()
        _itemsFlow.value = emptyMap()
        _myListFlow.value = emptySet()
        CloudSyncManager.markMyListMutated(clearedAll = true)
    }

    /**
     * Applies bidirectional cloud sync with tombstone & clear-watermark protection.
     */
    @Synchronized
    fun applyCloudSync(
        cloudIds: List<String>,
        cloudUpdatedAtMs: Long,
        effectiveClearedAtMs: Long,
        deletedIds: Map<String, Long>
    ): Boolean {
        if (!::appContext.isInitialized) return false
        val currentMap = _itemsFlow.value.toMutableMap()
        val prefs = getPrefs().edit()
        var changed = false

        val keysToRemove = currentMap.entries.filter { (id, item) ->
            val cleared = effectiveClearedAtMs > 0L && item.addedAt <= effectiveClearedAtMs
            val delTs = deletedIds.entries.firstOrNull { it.key.equals(id, ignoreCase = true) }?.value ?: 0L
            val tombstoned = delTs > item.addedAt
            cleared || tombstoned
        }.map { it.key }

        keysToRemove.forEach { id ->
            currentMap.remove(id)
            prefs.remove(KEY_ITEM_PREFIX + id)
            changed = true
        }

        cloudIds.forEach { rawId ->
            val clean = rawId.trim()
            if (clean.isBlank() || currentMap.containsKey(clean)) return@forEach
            val delTs = deletedIds.entries.firstOrNull { it.key.equals(clean, ignoreCase = true) }?.value
            val tombstoned = delTs != null && (cloudUpdatedAtMs <= 0L || delTs >= cloudUpdatedAtMs)
            val clearedAfterRemote = cloudUpdatedAtMs > 0L && effectiveClearedAtMs >= cloudUpdatedAtMs
            if (tombstoned || clearedAfterRemote) return@forEach

            val newItem = MyListItem(
                mediaId = clean,
                addedAt = if (cloudUpdatedAtMs > 0L) cloudUpdatedAtMs else System.currentTimeMillis(),
                isFavorite = true,
                collection = "Favorites"
            )
            currentMap[clean] = newItem
            saveItemToPrefs(prefs, newItem)
            changed = true
        }

        if (changed) {
            val idSet = currentMap.keys.toSet()
            prefs.putStringSet(KEY_BOOKMARKS, idSet).apply()
            _itemsFlow.value = currentMap
            _myListFlow.value = idSet
        }
        return changed
    }

    /**
     * Restores watchlist items and custom collections from backup payload.
     * @param items List of MyListItem from backup.
     * @param customCollections Set of user custom folders from backup.
     * @param mergeMode If true, merges with existing; if false, performs clean replacement.
     * @return Number of watchlist items restored.
     */
    @Synchronized
    fun restoreFromBackup(
        items: List<MyListItem>?,
        customCollections: Set<String>?,
        mergeMode: Boolean
    ): Int {
        if (!::appContext.isInitialized) return 0
        val incomingItems = items ?: emptyList()
        val incomingCustom = (customCollections ?: emptySet()).filterNot { isSystemCollection(it) }.toSet()
        val prefs = getPrefs().edit()

        if (mergeMode) {
            val currentMap = _itemsFlow.value.toMutableMap()
            val existingCustom = (_collectionsFlow.value - SYSTEM_COLLECTIONS).toMutableSet()
            existingCustom.addAll(incomingCustom)

            incomingItems.forEach { inc ->
                val existing = currentMap[inc.mediaId]
                if (existing != null) {
                    val merged = existing.copy(
                        isFavorite = existing.isFavorite || inc.isFavorite,
                        collection = if (existing.collection != "Watchlist") existing.collection else inc.collection,
                        addedAt = minOf(existing.addedAt, inc.addedAt)
                    )
                    currentMap[inc.mediaId] = merged
                    saveItemToPrefs(prefs, merged)
                } else {
                    currentMap[inc.mediaId] = inc
                    saveItemToPrefs(prefs, inc)
                }
            }

            prefs.putStringSet(KEY_COLLECTIONS, existingCustom.toSet())
            prefs.putStringSet(KEY_BOOKMARKS, currentMap.keys.toSet())
            prefs.apply()

            _itemsFlow.value = currentMap
            _myListFlow.value = currentMap.keys.toSet()
            _collectionsFlow.value = (SYSTEM_COLLECTIONS + existingCustom).toSet()
            return incomingItems.size
        } else {
            // Replace mode: clear previous items from prefs
            _itemsFlow.value.keys.forEach { id ->
                prefs.remove(KEY_ITEM_PREFIX + id)
            }
            val newMap = mutableMapOf<String, MyListItem>()
            incomingItems.forEach { item ->
                newMap[item.mediaId] = item
                saveItemToPrefs(prefs, item)
            }
            prefs.putStringSet(KEY_COLLECTIONS, incomingCustom.toSet())
            prefs.putStringSet(KEY_BOOKMARKS, newMap.keys.toSet())
            prefs.apply()

            _itemsFlow.value = newMap
            _myListFlow.value = newMap.keys.toSet()
            _collectionsFlow.value = (SYSTEM_COLLECTIONS + incomingCustom).toSet()
            return incomingItems.size
        }
    }

    private fun saveItemToPrefs(editor: SharedPreferences.Editor, item: MyListItem) {
        val json = JSONObject().apply {
            put("mediaId", item.mediaId)
            put("addedAt", item.addedAt)
            put("isFavorite", item.isFavorite)
            put("collection", item.collection)
        }
        editor.putString(KEY_ITEM_PREFIX + item.mediaId, json.toString())
    }

    private fun getPrefs(): SharedPreferences {
        return appContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    }
}
