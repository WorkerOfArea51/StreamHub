package com.streamhub.app.data

import androidx.annotation.Keep
import com.google.gson.Gson
import com.google.gson.annotations.SerializedName
import com.streamhub.app.data.api.SharedHttpClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

@Keep
data class AuditDeviceEntry(
    @SerializedName("deviceId") val deviceId: String = "",
    @SerializedName("platform") val platform: String = "UNKNOWN",
    @SerializedName("accountType") val accountType: String = "VOUCHER",
    @SerializedName("accountRef") val accountRef: String = "",
    @SerializedName("lastIp") val lastIp: String = "",
    @SerializedName("userAgent") val userAgent: String = "",
    @SerializedName("deviceName") val deviceName: String = "",
    @SerializedName("appVersion") val appVersion: String = "",
    @SerializedName("holderName") val holderName: String = "",
    @SerializedName("voucherNote") val voucherNote: String = "",
    @SerializedName("expiresAt") val expiresAt: Long = 0L,
    @SerializedName("firstSeen") val firstSeen: Long = 0L,
    @SerializedName("lastSeen") val lastSeen: Long = 0L,
    @SerializedName("isBanned") val isBanned: Boolean = false
)

@Keep
data class AuditBannedIpEntry(
    @SerializedName("ip") val ip: String = "",
    @SerializedName("reason") val reason: String = "",
    @SerializedName("bannedAt") val bannedAt: Long = 0L
)

@Keep
data class AuditSummary(
    @SerializedName("total") val total: Int = 0,
    @SerializedName("active15m") val active15m: Int = 0,
    @SerializedName("active24h") val active24h: Int = 0,
    @SerializedName("phones") val phones: Int = 0,
    @SerializedName("pcs") val pcs: Int = 0,
    @SerializedName("ownerCount") val ownerCount: Int = 0,
    @SerializedName("vipCount") val vipCount: Int = 0,
    @SerializedName("voucherCount") val voucherCount: Int = 0,
    @SerializedName("bannedCount") val bannedCount: Int = 0
)

@Keep
data class DeviceAuditSnapshot(
    @SerializedName("ok") val ok: Boolean = false,
    @SerializedName("vipMaxDevices") val vipMaxDevices: Int = 0,
    @SerializedName("summary") val summary: AuditSummary = AuditSummary(),
    @SerializedName("devices") val devices: List<AuditDeviceEntry> = emptyList(),
    @SerializedName("bannedIps") val bannedIps: List<AuditBannedIpEntry> = emptyList(),
    @SerializedName("error") val error: String? = null
)

/**
 * Pure Data-layer client for Cloudflare D1 Device & VIP Audit,
 * dynamic VIP max device limit, and Device/IP Ban & Unban controls.
 */
object DeviceAuditManager {

    private val gson = Gson()
    private val jsonMedia = "application/json; charset=utf-8".toMediaType()
    private val baseUrl = StreamBackendConfig.DEFAULT_BASE_URL

    suspend fun fetchAuditSnapshot(): Result<DeviceAuditSnapshot> = withContext(Dispatchers.IO) {
        val token = AdminManager.getValidAdminToken()
            ?: return@withContext Result.failure(IllegalStateException("Admin session required"))
        runCatching {
            val req = Request.Builder()
                .url("$baseUrl/api/admin/audit/devices")
                .get()
                .header("Authorization", "Bearer $token")
                .build()
            SharedHttpClient.edgeClient.newCall(req).execute().use { res ->
                val body = res.body?.string().orEmpty()
                if (!res.isSuccessful) {
                    val parsed = runCatching { gson.fromJson(body, DeviceAuditSnapshot::class.java) }.getOrNull()
                    throw IllegalStateException(parsed?.error ?: "HTTP ${res.code}")
                }
                val parsed = gson.fromJson(body, DeviceAuditSnapshot::class.java)
                if (!parsed.ok) {
                    throw IllegalStateException(parsed.error ?: "Audit endpoint not active — deploy latest cloudflare/worker.js")
                }
                parsed
            }
        }
    }

    suspend fun setVipMaxDevices(maxDevices: Int): Result<Int> = withContext(Dispatchers.IO) {
        val token = AdminManager.getValidAdminToken()
            ?: return@withContext Result.failure(IllegalStateException("Admin session required"))
        runCatching {
            val payload = gson.toJson(mapOf("maxDevices" to maxDevices.coerceIn(0, 500)))
            val req = Request.Builder()
                .url("$baseUrl/api/admin/audit/vip-limit")
                .put(payload.toRequestBody(jsonMedia))
                .header("Authorization", "Bearer $token")
                .build()
            SharedHttpClient.edgeClient.newCall(req).execute().use { res ->
                val body = res.body?.string().orEmpty()
                if (!res.isSuccessful) throw IllegalStateException("HTTP ${res.code}: $body")
                val parsed = gson.fromJson(body, DeviceAuditSnapshot::class.java)
                parsed.vipMaxDevices
            }
        }
    }

    suspend fun banTarget(
        deviceId: String?,
        ip: String?,
        banDevice: Boolean,
        banIp: Boolean,
        reason: String = "Banned by Admin"
    ): Result<Unit> = withContext(Dispatchers.IO) {
        val token = AdminManager.getValidAdminToken()
            ?: return@withContext Result.failure(IllegalStateException("Admin session required"))
        runCatching {
            val payload = gson.toJson(
                mapOf(
                    "deviceId" to deviceId.orEmpty(),
                    "ip" to ip.orEmpty(),
                    "banDevice" to banDevice,
                    "banIp" to banIp,
                    "reason" to reason
                )
            )
            val req = Request.Builder()
                .url("$baseUrl/api/admin/audit/ban")
                .post(payload.toRequestBody(jsonMedia))
                .header("Authorization", "Bearer $token")
                .build()
            SharedHttpClient.edgeClient.newCall(req).execute().use { res ->
                if (!res.isSuccessful) throw IllegalStateException("Ban failed: HTTP ${res.code}")
            }
        }
    }

    suspend fun unbanTarget(deviceId: String?, ip: String?): Result<Unit> = withContext(Dispatchers.IO) {
        val token = AdminManager.getValidAdminToken()
            ?: return@withContext Result.failure(IllegalStateException("Admin session required"))
        runCatching {
            val payload = gson.toJson(
                mapOf(
                    "deviceId" to deviceId.orEmpty(),
                    "ip" to ip.orEmpty()
                )
            )
            val req = Request.Builder()
                .url("$baseUrl/api/admin/audit/unban")
                .post(payload.toRequestBody(jsonMedia))
                .header("Authorization", "Bearer $token")
                .build()
            SharedHttpClient.edgeClient.newCall(req).execute().use { res ->
                if (!res.isSuccessful) throw IllegalStateException("Unban failed: HTTP ${res.code}")
            }
        }
    }

    suspend fun removeDevice(deviceId: String): Result<Unit> = withContext(Dispatchers.IO) {
        val token = AdminManager.getValidAdminToken()
            ?: return@withContext Result.failure(IllegalStateException("Admin session required"))
        runCatching {
            val req = Request.Builder()
                .url("$baseUrl/api/admin/audit/device/${android.net.Uri.encode(deviceId)}")
                .delete()
                .header("Authorization", "Bearer $token")
                .build()
            SharedHttpClient.edgeClient.newCall(req).execute().use { res ->
                if (!res.isSuccessful) throw IllegalStateException("Remove failed: HTTP ${res.code}")
            }
        }
    }
}
