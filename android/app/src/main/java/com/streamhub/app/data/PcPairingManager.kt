package com.streamhub.app.data

import android.content.Context
import android.net.Uri
import com.google.gson.Gson
import com.streamhub.app.data.api.SharedHttpClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONObject

data class LinkedPcSession(
    val pcDeviceId: String,
    val pcDeviceModel: String,
    val unlockType: String,
    val role: String,
    val phoneModel: String,
    val linkedAt: Long,
    val lastActiveAt: Long
)

/**
 * Handles Steam-style QR / Link Code pairing from Android Phone to StreamHub Windows PC,
 * active linked session management, and Profile/MyList/History sync.
 */
object PcPairingManager {

    private val gson = Gson()
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()
    private val baseUrl = StreamBackendConfig.DEFAULT_BASE_URL
    @Volatile
    private var appContext: Context? = null

    private fun attachSessionAuthHeaders(reqBuilder: Request.Builder, context: Context? = appContext) {
        val adminToken = AdminManager.getValidAdminToken()
        val (_, storedSyncToken) = AccessGateManager.getStoredSyncCredentials()
        context?.let { ctx ->
            val devId = VoucherManager.getHashedDeviceId(ctx)
            if (devId.isNotBlank()) {
                reqBuilder.header("X-Device-Id", devId)
            }
        }
        if (!adminToken.isNullOrBlank()) {
            reqBuilder.header("Authorization", "Bearer $adminToken")
        }
        if (storedSyncToken.isNotBlank()) {
            reqBuilder.header("X-Sync-Token", storedSyncToken)
        }
    }

    suspend fun approvePcPairing(rawInput: String, context: Context): Result<String> =
        withContext(Dispatchers.IO) {
            appContext = context.applicationContext
            runCatching {
                val cleaned = rawInput.trim()
                if (cleaned.isBlank()) throw IllegalArgumentException("Empty pairing code or QR")

                val token = resolveSessionToken(cleaned)
                val (unlockType, storedCode) = AccessGateManager.getStoredUnlockCredential()
                val (_, storedSyncToken) = AccessGateManager.getStoredSyncCredentials()
                val phoneDeviceId = VoucherManager.getHashedDeviceId(context)
                val phoneModel = VoucherManager.getDeviceModel()
                var syncPayload: Any? = CloudSyncManager.buildSyncPayload()
                val testEnvelopeBytes = gson.toJson(syncPayload).toByteArray(Charsets.UTF_8).size
                if (testEnvelopeBytes > 120_000) {
                    @Suppress("UNCHECKED_CAST")
                    val mutable = (syncPayload as? Map<String, Any>)?.toMutableMap()
                    if (mutable != null) {
                        val hist = (mutable["watchHistory"] as? List<*>) ?: emptyList<Any>()
                        if (hist.size > 20) mutable["watchHistory"] = hist.take(20)
                        if (gson.toJson(mutable).toByteArray(Charsets.UTF_8).size > 120_000) {
                            val prof = (mutable["profile"] as? Map<*, *>)?.mapValues { (k, v) ->
                                if ((k == "avatarUri" || k == "backgroundUri") && (v as? String)?.startsWith("data:image/") == true) "" else v
                            }
                            if (prof != null) mutable["profile"] = prof
                        }
                        syncPayload = if (gson.toJson(mutable).toByteArray(Charsets.UTF_8).size <= 124_000) mutable else null
                    }
                }

                val requestPayload = mapOf(
                    "token" to token,
                    "phoneDeviceId" to phoneDeviceId,
                    "phoneModel" to phoneModel,
                    "unlockType" to unlockType,
                    "voucherCode" to if (unlockType == AccessGateManager.UNLOCK_TYPE_VOUCHER) storedCode else "",
                    "syncPayload" to syncPayload
                )

                val body = gson.toJson(requestPayload).toRequestBody(jsonMediaType)
                val reqBuilder = Request.Builder()
                    .url("$baseUrl/api/pair/approve")
                    .post(body)
                attachSessionAuthHeaders(reqBuilder, context)
                val req = reqBuilder.build()

                SharedHttpClient.baseClient.newCall(req).execute().use { res ->
                    val resBody = res.body?.string().orEmpty()
                    val json = JSONObject(resBody.ifBlank { "{}" })
                    if (!res.isSuccessful || !json.optBoolean("ok", false)) {
                        val err = json.optString("error", "Pairing failed (${res.code})")
                        val friendly = when (err) {
                            "PAIR_SESSION_EXPIRED" -> "QR code expired. Click Refresh QR on your PC."
                            "BOUND_TO_ANOTHER_PC" -> "Your VIP pass is already linked to a different PC."
                            "VOUCHER_INACTIVE_OR_EXPIRED" -> "Your active VIP pass has expired."
                            else -> err
                        }
                        throw IllegalStateException(friendly)
                    }
                    json.optString("pcDeviceModel", "Windows PC")
                }
            }
        }

    suspend fun fetchLinkedPcs(context: Context): Result<List<LinkedPcSession>> =
        withContext(Dispatchers.IO) {
            appContext = context.applicationContext
            runCatching {
                val reqBuilder = Request.Builder()
                    .url("$baseUrl/api/pair/sessions")
                    .get()
                attachSessionAuthHeaders(reqBuilder, context)

                SharedHttpClient.baseClient.newCall(reqBuilder.build()).execute().use { res ->
                    val raw = res.body?.string().orEmpty()
                    val json = JSONObject(raw.ifBlank { "{}" })
                    if (!res.isSuccessful || !json.optBoolean("ok", false)) {
                        throw IllegalStateException(json.optString("error", "Unable to load linked PCs (${res.code})"))
                    }
                    val arr = json.optJSONArray("sessions") ?: return@use emptyList()
                    buildList {
                        for (i in 0 until arr.length()) {
                            val obj = arr.optJSONObject(i) ?: continue
                            val id = obj.optString("pcDeviceId", "").trim()
                            if (id.isBlank()) continue
                            add(
                                LinkedPcSession(
                                    pcDeviceId = id,
                                    pcDeviceModel = obj.optString("pcDeviceModel", "Windows PC"),
                                    unlockType = obj.optString("unlockType", "PERMANENT"),
                                    role = obj.optString("role", "VIP"),
                                    phoneModel = obj.optString("phoneModel", ""),
                                    linkedAt = obj.optLong("linkedAt", 0L),
                                    lastActiveAt = obj.optLong("lastActiveAt", 0L)
                                )
                            )
                        }
                    }
                }
            }
        }

    suspend fun unlinkPcSession(pcDeviceId: String): Result<Int> =
        withContext(Dispatchers.IO) {
            runCatching {
                val encodedId = Uri.encode(pcDeviceId.trim())
                val reqBuilder = Request.Builder()
                    .url("$baseUrl/api/pair/sessions/$encodedId")
                    .delete()
                attachSessionAuthHeaders(reqBuilder)

                SharedHttpClient.baseClient.newCall(reqBuilder.build()).execute().use { res ->
                    val raw = res.body?.string().orEmpty()
                    val json = JSONObject(raw.ifBlank { "{}" })
                    if (!res.isSuccessful || !json.optBoolean("ok", false)) {
                        throw IllegalStateException(json.optString("error", "Failed to unlink PC (${res.code})"))
                    }
                    json.optInt("remainingCount", 0)
                }
            }
        }

    private fun resolveSessionToken(rawInput: String): String {
        if (rawInput.startsWith("streamhub://pair", ignoreCase = true)) {
            val parsed = Uri.parse(rawInput)
            val token = parsed.getQueryParameter("t")?.trim().orEmpty()
            if (token.isNotBlank()) return token
        }

        if (rawInput.length == 32 && rawInput.all { it.isLetterOrDigit() }) {
            return rawInput
        }

        // Otherwise treat as 6-char manual short code (e.g. A7K-9M2)
        val shortCode = rawInput.uppercase().replace(Regex("[^A-Z0-9]"), "")
        if (shortCode.length != 6) {
            throw IllegalArgumentException("Invalid QR or 6-character link code")
        }

        val req = Request.Builder()
            .url("$baseUrl/api/pair/resolve?code=$shortCode")
            .get()
            .build()

        SharedHttpClient.baseClient.newCall(req).execute().use { res ->
            val resBody = res.body?.string().orEmpty()
            val json = JSONObject(resBody.ifBlank { "{}" })
            val token = json.optString("token", "")
            if (!res.isSuccessful || token.isBlank()) {
                throw IllegalStateException("Link code expired or not found")
            }
            return token
        }
    }
}
