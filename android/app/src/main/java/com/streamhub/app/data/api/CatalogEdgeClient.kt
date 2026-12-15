package com.streamhub.app.data.api

import android.net.Uri
import android.util.Log
import com.google.gson.Gson
import com.google.gson.GsonBuilder
import com.google.gson.JsonArray
import com.google.gson.JsonParser
import com.google.gson.reflect.TypeToken
import com.google.gson.stream.JsonReader
import com.google.gson.stream.JsonToken
import com.streamhub.app.BuildConfig
import com.streamhub.app.data.AccessGateManager
import com.streamhub.app.data.AdminManager
import com.streamhub.app.data.EpisodeOrderingManager
import com.streamhub.app.data.StreamBackendConfig
import com.streamhub.app.data.VoucherManager
import com.streamhub.app.data.models.MediaItem
import com.streamhub.app.data.models.VipVoucher
import com.streamhub.app.data.models.VoucherStatusCheck
import com.streamhub.app.data.models.VoucherVerificationResult
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.io.InputStreamReader
import java.net.SocketTimeoutException

sealed class EdgeServerStatus {
    data object Healthy : EdgeServerStatus()
    data object Slow : EdgeServerStatus()
    data class Down(val statusCode: Int, val message: String) : EdgeServerStatus()
}

data class CatalogVersionInfo(
    val version: String = "",
    val count: Int = 0,
    val updatedAt: Long = 0L
)

data class BroadcastPayload(
    val id: String = "",
    val title: String = "",
    val message: String = "",
    val timestamp: Long = 0L,
    val expiresAt: Long = 0L,
    val sender: String = "Owner Admin",
    val category: String = CATEGORY_INFO,
    val actionType: String = ACTION_NONE,
    val actionTarget: String = "",
    val actionLabel: String = ""
) {
    companion object {
        const val CATEGORY_INFO = "INFO"
        const val CATEGORY_CONTENT = "CONTENT"
        const val CATEGORY_ALERT = "ALERT"

        const val ACTION_NONE = "NONE"
        const val ACTION_WATCH = "WATCH"
        const val ACTION_LINK = "LINK"
    }
}

/**
 * Cloudflare Edge Catalog, Auth, Vouchers & Broadcast Client.
 * Closes every OkHttp Response cleanly and authenticates admin mutations with signed Bearer tokens.
 */
object CatalogEdgeClient {

    private const val TAG = "CatalogEdgeClient"
    private val BASE_URL = "https://${StreamBackendConfig.DEFAULT_STREAMING_HOST}"
    private val CATALOG_URL = "$BASE_URL/api/catalog"
    private val REFRESH_URL = "$BASE_URL/api/catalog/refresh"
    private val ITEM_URL = "$BASE_URL/api/catalog/item"
    private val IMPORT_URL = "$BASE_URL/api/catalog/import"
    private val VERSION_URL = "$BASE_URL/api/catalog/version"
    private val BROADCAST_URL = "$BASE_URL/api/broadcasts"
    private val VOUCHERS_URL = "$BASE_URL/api/vouchers"
    private val AUTH_OWNER_URL = "$BASE_URL/api/auth/owner"
    private val AUTH_UNLOCK_URL = "$BASE_URL/api/auth/unlock"

    data class ServerAuthResult(
        val role: String,
        val isAdmin: Boolean,
        val adminToken: String,
        val expiresAt: Long,
        val syncId: String,
        val syncToken: String
    )

    private val gson: Gson by lazy { GsonBuilder().create() }
    private val mediaListType = object : TypeToken<List<MediaItem>>() {}.type
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()

    private val _edgeStatus = MutableStateFlow<EdgeServerStatus>(EdgeServerStatus.Healthy)
    val edgeStatus: StateFlow<EdgeServerStatus> = _edgeStatus.asStateFlow()

    private fun userAgentHeader(): String = "StreamHub/${BuildConfig.VERSION_NAME} (Android; Mobile)"

    private fun Request.Builder.withAdminAuth(): Request.Builder {
        AdminManager.getValidAdminToken()?.let { token ->
            header("Authorization", "Bearer $token")
        }
        return withDeviceHeader()
    }

    @Volatile
    var lastCatalogUpdatedAt: Long = 0L
        private set

    private fun parseUpdatedAtFromEtag(etag: String?): Long {
        if (etag.isNullOrBlank()) return 0L
        val parts = etag.removePrefix("W/").trim('"').split('_')
        return parts.getOrNull(1)?.toLongOrNull() ?: 0L
    }

    private fun Request.Builder.withDeviceHeader(explicitDeviceId: String = ""): Request.Builder {
        val devId = explicitDeviceId.ifBlank { AccessGateManager.getCachedDeviceId() }
        if (devId.isNotBlank()) {
            header("X-Device-Id", devId)
        }
        val model = VoucherManager.getDeviceModel()
        if (model.isNotBlank()) {
            header("X-Device-Name", model)
        }
        header("X-App-Version", BuildConfig.VERSION_NAME)
        header("X-Platform", "ANDROID")
        return this
    }

    suspend fun fetchCatalog(): Result<List<MediaItem>> = withContext(Dispatchers.IO) {
        runCatching {
            val request = Request.Builder()
                .url(CATALOG_URL)
                .header("User-Agent", userAgentHeader())
                .withDeviceHeader()
                .get()
                .build()

            val response = try {
                SharedHttpClient.edgeClient.newCall(request).execute()
            } catch (e: SocketTimeoutException) {
                Log.w(TAG, "Cloudflare Edge catalog read timed out — connection is slow")
                _edgeStatus.value = EdgeServerStatus.Slow
                throw e
            } catch (e: Exception) {
                Log.w(TAG, "Cloudflare Edge catalog connection error: ${e.message}")
                throw e
            }

            val items = response.use { res ->
                if (!res.isSuccessful) {
                    val code = res.code
                    if (code in 500..599) {
                        _edgeStatus.value = EdgeServerStatus.Down(code, "Server temporarily unavailable ($code)")
                    }
                    throw IllegalStateException("Cloudflare Edge catalog returned HTTP $code: ${res.message}")
                }

                val etagUpdatedAt = parseUpdatedAtFromEtag(res.header("ETag"))
                if (etagUpdatedAt > 0L) {
                    lastCatalogUpdatedAt = etagUpdatedAt
                }
                val body = res.body ?: throw IllegalStateException("Empty body from Cloudflare Edge catalog")
                InputStreamReader(body.byteStream(), Charsets.UTF_8).use { isr ->
                    JsonReader(isr).use { reader ->
                        parseCatalogStream(reader)
                    }
                }
            }

            _edgeStatus.value = EdgeServerStatus.Healthy

            if (items.isEmpty()) {
                Log.d(TAG, "Cloudflare Edge returned 0 items")
                return@runCatching emptyList()
            }

            val normalized = items.map { item ->
                val migratedEpisodes = item.episodes.map { ep ->
                    ep.copy(
                        streamUrl = StreamBackendConfig.migrateUrl(ep.streamUrl),
                        mirrorStreamUrl = StreamBackendConfig.migrateUrl(ep.mirrorStreamUrl)
                    )
                }
                item.copy(
                    episodes = EpisodeOrderingManager.normalizeAndSort(migratedEpisodes)
                )
            }.distinctBy { it.id }

            Log.d(TAG, "Loaded ${normalized.size} items from Cloudflare Edge")
            normalized
        }
    }

    suspend fun fetchCatalogVersion(): Result<CatalogVersionInfo> = withContext(Dispatchers.IO) {
        runCatching {
            val request = Request.Builder()
                .url(VERSION_URL)
                .header("User-Agent", userAgentHeader())
                .get()
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                if (!response.isSuccessful) {
                    throw IllegalStateException("Version check failed HTTP ${response.code}")
                }
                val bodyStr = response.body?.string() ?: "{}"
                gson.fromJson(bodyStr, CatalogVersionInfo::class.java)
            }
        }
    }

    private suspend fun <T> executeWithRetry(
        maxAttempts: Int = 3,
        initialDelayMs: Long = 1000L,
        backoffMultiplier: Double = 1.5,
        tag: String = "EdgeOperation",
        block: () -> T
    ): T {
        var currentDelay = initialDelayMs
        var lastException: Throwable? = null

        for (attempt in 1..maxAttempts) {
            try {
                return block()
            } catch (e: Exception) {
                lastException = e
                val isNetworkError = e is IOException || e is SocketTimeoutException || e.message?.contains("50") == true
                if (!isNetworkError || attempt == maxAttempts) {
                    Log.e(TAG, "$tag failed permanently on attempt $attempt: ${e.message}")
                    throw e
                }
                kotlinx.coroutines.delay(currentDelay)
                currentDelay = (currentDelay * backoffMultiplier).toLong()
            }
        }
        throw (lastException ?: IllegalStateException("$tag failed after $maxAttempts attempts"))
    }

    suspend fun authenticateOwner(password: String, deviceId: String): Result<ServerAuthResult> = withContext(Dispatchers.IO) {
        authenticateInternal(AUTH_OWNER_URL, mapOf("password" to password, "deviceId" to deviceId), deviceId)
    }

    suspend fun authenticateUnlock(code: String, deviceId: String): Result<ServerAuthResult> = withContext(Dispatchers.IO) {
        authenticateInternal(AUTH_UNLOCK_URL, mapOf("code" to code, "deviceId" to deviceId), deviceId)
    }

    private fun authenticateInternal(url: String, payloadMap: Map<String, String>, deviceId: String = ""): Result<ServerAuthResult> = runCatching {
        val body = gson.toJson(payloadMap).toRequestBody(jsonMediaType)
        val request = Request.Builder()
            .url(url)
            .header("User-Agent", userAgentHeader())
            .withDeviceHeader(deviceId)
            .post(body)
            .build()

        SharedHttpClient.baseClient.newCall(request).execute().use { response ->
            val bodyStr = response.body?.string().orEmpty()
            val json = runCatching { JsonParser.parseString(bodyStr).asJsonObject }.getOrNull()
                ?: throw IllegalStateException("Unexpected auth response (${response.code})")
            val ok = json.get("ok")?.asBoolean == true
            if (ok) {
                val role = json.get("role")?.asString.orEmpty()
                val isAdmin = json.get("isAdmin")?.asBoolean == true || role.equals("OWNER", ignoreCase = true)
                val adminToken = json.get("adminToken")?.asString.orEmpty()
                val expiresAt = json.get("expiresAt")?.asLong ?: 0L
                val syncId = json.get("syncId")?.asString.orEmpty()
                val syncToken = json.get("syncToken")?.asString.orEmpty()
                ServerAuthResult(role, isAdmin, adminToken, expiresAt, syncId, syncToken)
            } else {
                val err = json.get("error")?.asString.orEmpty().ifBlank {
                    if (json.get("status")?.asString.equals("healthy", ignoreCase = true)) "WORKER_UPGRADE_REQUIRED"
                    else "INVALID_CODE"
                }
                throw IllegalStateException(err)
            }
        }
    }

    suspend fun saveMediaItem(item: MediaItem): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            executeWithRetry(tag = "saveMediaItem(${item.id})") {
                val jsonPayload = gson.toJson(item)
                val body = jsonPayload.toRequestBody(jsonMediaType)
                val request = Request.Builder()
                    .url(ITEM_URL)
                    .header("User-Agent", userAgentHeader())
                    .withAdminAuth()
                    .put(body)
                    .build()

                SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                    if (response.code == 401) AdminManager.disableAdmin()
                    if (!response.isSuccessful) {
                        throw IllegalStateException("Cloudflare Edge save item returned HTTP ${response.code}: ${response.message}")
                    }
                }
                Unit
            }
        }
    }

    suspend fun deleteMediaItem(itemId: String): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            executeWithRetry(tag = "deleteMediaItem($itemId)") {
                val request = Request.Builder()
                    .url("$ITEM_URL/${Uri.encode(itemId)}")
                    .header("User-Agent", userAgentHeader())
                    .withAdminAuth()
                    .delete()
                    .build()

                SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                    if (response.code == 401) AdminManager.disableAdmin()
                    if (!response.isSuccessful) {
                        throw IllegalStateException("Cloudflare Edge delete item returned HTTP ${response.code}: ${response.message}")
                    }
                }
                Unit
            }
        }
    }

    suspend fun saveMediaItemsBatch(items: List<MediaItem>): Result<Int> = withContext(Dispatchers.IO) {
        runCatching {
            if (items.isEmpty()) return@runCatching 0
            var totalSaved = 0
            val chunks = items.chunked(500)
            for ((idx, chunk) in chunks.withIndex()) {
                executeWithRetry(tag = "saveMediaItemsBatch(${chunk.size} items, chunk ${idx + 1}/${chunks.size})") {
                    val payload = mapOf("items" to chunk)
                    val jsonPayload = gson.toJson(payload)
                    val body = jsonPayload.toRequestBody(jsonMediaType)
                    val request = Request.Builder()
                        .url(IMPORT_URL)
                        .header("User-Agent", userAgentHeader())
                        .withAdminAuth()
                        .post(body)
                        .build()

                    SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                        if (response.code == 401) AdminManager.disableAdmin()
                        if (!response.isSuccessful) {
                            throw IllegalStateException("Cloudflare Edge batch import returned HTTP ${response.code}: ${response.message}")
                        }
                    }
                    totalSaved += chunk.size
                }
            }
            totalSaved
        }
    }

    suspend fun sendGlobalBroadcast(
        title: String,
        message: String,
        expiryHours: Int = 24,
        category: String = BroadcastPayload.CATEGORY_INFO,
        actionType: String = BroadcastPayload.ACTION_NONE,
        actionTarget: String = "",
        actionLabel: String = ""
    ): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            executeWithRetry(tag = "sendGlobalBroadcast") {
                val payload = mapOf(
                    "title" to title,
                    "message" to message,
                    "expiryHours" to expiryHours,
                    "category" to category,
                    "actionType" to actionType,
                    "actionTarget" to actionTarget,
                    "actionLabel" to actionLabel,
                    "timestamp" to System.currentTimeMillis()
                )
                val body = gson.toJson(payload).toRequestBody(jsonMediaType)
                val request = Request.Builder()
                    .url(BROADCAST_URL)
                    .header("User-Agent", userAgentHeader())
                    .withAdminAuth()
                    .post(body)
                    .build()

                SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                    if (response.code == 401) AdminManager.disableAdmin()
                    if (!response.isSuccessful) {
                        throw IllegalStateException("Broadcast publish failed HTTP ${response.code}: ${response.message}")
                    }
                }
                Unit
            }
        }
    }

    suspend fun clearActiveBroadcast(): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            executeWithRetry(tag = "clearActiveBroadcast") {
                val request = Request.Builder()
                    .url(BROADCAST_URL)
                    .header("User-Agent", userAgentHeader())
                    .withAdminAuth()
                    .delete()
                    .build()

                SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                    if (response.code == 401) AdminManager.disableAdmin()
                    if (!response.isSuccessful) {
                        throw IllegalStateException("Clear broadcast failed HTTP ${response.code}: ${response.message}")
                    }
                }
                Unit
            }
        }
    }

    suspend fun fetchActiveBroadcast(): Result<BroadcastPayload?> = withContext(Dispatchers.IO) {
        runCatching {
            val request = Request.Builder()
                .url("$BROADCAST_URL/latest")
                .header("User-Agent", userAgentHeader())
                .get()
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                if (!response.isSuccessful) {
                    return@runCatching null
                }
                val bodyStr = response.body?.string() ?: ""
                if (bodyStr.isBlank() || bodyStr == "{}") return@runCatching null
                gson.fromJson(bodyStr, BroadcastPayload::class.java)
            }
        }
    }

    suspend fun refreshEdgeCatalog(): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            val emptyBody = "".toRequestBody(jsonMediaType)
            val request = Request.Builder()
                .url(REFRESH_URL)
                .header("User-Agent", userAgentHeader())
                .withAdminAuth()
                .post(emptyBody)
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                if (!response.isSuccessful) {
                    Log.w(TAG, "Cloudflare Edge refresh returned HTTP ${response.code}")
                }
            }
            Unit
        }
    }

    fun parseCatalogJson(jsonStr: String): List<MediaItem> {
        return try {
            val reader = JsonReader(java.io.StringReader(jsonStr.trim()))
            parseCatalogStream(reader)
        } catch (e: Exception) {
            emptyList()
        }
    }

    private fun parseCatalogStream(reader: JsonReader): List<MediaItem> {
        return try {
            when (reader.peek()) {
                JsonToken.BEGIN_OBJECT -> {
                    reader.beginObject()
                    var result: List<MediaItem> = emptyList()
                    while (reader.hasNext()) {
                        val name = reader.nextName()
                        if (name == "items") {
                            result = gson.fromJson(reader, mediaListType) ?: emptyList()
                        } else {
                            reader.skipValue()
                        }
                    }
                    reader.endObject()
                    result
                }
                JsonToken.BEGIN_ARRAY -> {
                    gson.fromJson(reader, mediaListType) ?: emptyList()
                }
                else -> emptyList()
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed to parse Cloudflare catalog JSON stream", e)
            emptyList()
        }
    }

    suspend fun fetchVouchers(): Result<List<VipVoucher>> = withContext(Dispatchers.IO) {
        runCatching {
            val request = Request.Builder()
                .url(VOUCHERS_URL)
                .header("User-Agent", userAgentHeader())
                .withAdminAuth()
                .get()
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                if (!response.isSuccessful) {
                    throw IOException("Fetch vouchers failed: HTTP ${response.code}")
                }
                val body = response.body?.string() ?: ""
                val json = JsonParser.parseString(body).asJsonObject
                val array = json.getAsJsonArray("vouchers") ?: JsonArray()
                val type = object : TypeToken<List<VipVoucher>>() {}.type
                gson.fromJson<List<VipVoucher>>(array, type) ?: emptyList()
            }
        }
    }

    suspend fun createVoucher(code: String, label: String, durationDays: Int): Result<VipVoucher> = withContext(Dispatchers.IO) {
        runCatching {
            val payload = mapOf(
                "code" to code,
                "label" to label,
                "durationDays" to durationDays
            )
            val body = gson.toJson(payload).toRequestBody(jsonMediaType)
            val request = Request.Builder()
                .url(VOUCHERS_URL)
                .header("User-Agent", userAgentHeader())
                .withAdminAuth()
                .post(body)
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                if (response.code == 401) AdminManager.disableAdmin()
                if (!response.isSuccessful) {
                    throw IOException("Create voucher failed: HTTP ${response.code}")
                }
                val bodyStr = response.body?.string() ?: ""
                val json = JsonParser.parseString(bodyStr).asJsonObject
                val voucherObj = json.getAsJsonObject("voucher")
                gson.fromJson(voucherObj, VipVoucher::class.java)
            }
        }
    }

    suspend fun redeemVoucher(code: String, deviceId: String, deviceModel: String): VoucherVerificationResult = withContext(Dispatchers.IO) {
        try {
            val payload = mapOf(
                "code" to code,
                "deviceId" to deviceId,
                "deviceModel" to deviceModel
            )
            val body = gson.toJson(payload).toRequestBody(jsonMediaType)
            val request = Request.Builder()
                .url("$VOUCHERS_URL/redeem")
                .header("User-Agent", userAgentHeader())
                .withDeviceHeader(deviceId)
                .post(body)
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                val bodyStr = response.body?.string() ?: ""
                val json = JsonParser.parseString(bodyStr).asJsonObject
                val result = json.get("result")?.asString ?: "ERROR"

                when (result) {
                    "SUCCESS" -> {
                        val daysRemaining = json.get("daysRemaining")?.asInt ?: 30
                        val isReactivation = json.get("isReactivation")?.asBoolean ?: false
                        val syncToken = json.get("syncToken")?.asString ?: ""
                        val expiresAtMs = json.get("expiresAt")?.asLong ?: 0L
                        VoucherVerificationResult.Success(
                            daysRemaining = daysRemaining,
                            isReactivation = isReactivation,
                            isPermanent = false,
                            syncToken = syncToken,
                            expiresAtMs = expiresAtMs
                        )
                    }
                    "INVALID_CODE" -> VoucherVerificationResult.InvalidCode
                    "EXPIRED" -> VoucherVerificationResult.Expired
                    "BOUND_TO_ANOTHER_DEVICE" -> VoucherVerificationResult.BoundToAnotherDevice
                    else -> {
                        val msg = json.get("error")?.asString ?: "Verification failed"
                        VoucherVerificationResult.Error(msg)
                    }
                }
            }
        } catch (e: Exception) {
            VoucherVerificationResult.Error(e.localizedMessage ?: "Failed to verify access code")
        }
    }

    suspend fun checkDeviceVoucher(deviceId: String): VoucherStatusCheck = withContext(Dispatchers.IO) {
        try {
            val (unlockType, storedCode) = AccessGateManager.getStoredUnlockCredential()
            val (_, storedSyncToken) = AccessGateManager.getStoredSyncCredentials()
            val reqBuilder = Request.Builder()
                .url("$VOUCHERS_URL/check/${Uri.encode(deviceId)}")
                .header("User-Agent", userAgentHeader())
                .withDeviceHeader(deviceId)
                .get()
            if (storedSyncToken.isNotBlank()) reqBuilder.header("X-Sync-Token", storedSyncToken)
            if (unlockType == AccessGateManager.UNLOCK_TYPE_VOUCHER && storedCode.isNotBlank()) {
                reqBuilder.header("X-Voucher-Code", storedCode)
            }
            val request = reqBuilder.build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                val bodyStr = response.body?.string() ?: ""
                val json = JsonParser.parseString(bodyStr).asJsonObject
                val status = json.get("status")?.asString ?: "REVOKED"

                when (status) {
                    "ACTIVE" -> {
                        val voucherObj = json.getAsJsonObject("voucher")
                        val voucher = gson.fromJson(voucherObj, VipVoucher::class.java)
                        val syncToken = json.get("syncToken")?.asString ?: ""
                        VoucherStatusCheck.Active(voucher, syncToken)
                    }
                    "REVOKED" -> VoucherStatusCheck.Revoked
                    else -> {
                        val reason = json.get("reason")?.asString ?: "Unknown status"
                        VoucherStatusCheck.VerificationFailed(reason)
                    }
                }
            }
        } catch (e: Exception) {
            VoucherStatusCheck.VerificationFailed(e.localizedMessage ?: e.javaClass.simpleName)
        }
    }

    suspend fun deleteVoucher(code: String): Result<Unit> = withContext(Dispatchers.IO) {
        runCatching {
            val request = Request.Builder()
                .url("$VOUCHERS_URL/${Uri.encode(code)}")
                .header("User-Agent", userAgentHeader())
                .withAdminAuth()
                .delete()
                .build()

            SharedHttpClient.baseClient.newCall(request).execute().use { response ->
                if (response.code == 401) AdminManager.disableAdmin()
                if (!response.isSuccessful) {
                    throw IOException("Delete voucher failed: HTTP ${response.code}")
                }
            }
            Unit
        }
    }
}
