package com.streamhub.app.data

import com.google.gson.Gson
import com.streamhub.app.data.api.SharedHttpClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody

data class AuditDeviceEntry(
    val deviceId: String = "",
    val platform: String = "UNKNOWN",
    val accountType: String = "VOUCHER",
    val accountRef: String = "",
    val lastIp: String = "",
    val userAgent: String = "",
    val firstSeen: Long = 0L,
    val lastSeen: Long = 0L,
    val isBanned: Boolean = false
)

data class AuditBannedIpEntry(
    val ip: String = "",
    val reason: String = "",
    val bannedAt: Long = 0L
)

data class AuditSummary(
    val total: Int = 0,
    val active15m: Int = 0,
    val active24h: Int = 0,
    val phones: Int = 0,
    val pcs: Int = 0,
    val ownerCount: Int = 0,
    val vipCount: Int = 0,
    val voucherCount: Int = 0,
    val bannedCount: Int = 0
)

data class DeviceAuditSnapshot(
    val ok: Boolean = false,
    val vipMaxDevices: Int = 0,
    val summary: AuditSummary = AuditSummary(),
    val devices: List<AuditDeviceEntry> = emptyList(),
    val bannedIps: List<AuditBannedIpEntry> = emptyList(),
    val error: String? = null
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
}
