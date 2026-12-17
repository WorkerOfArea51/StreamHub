package com.streamhub.app.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import com.streamhub.app.data.api.CatalogEdgeClient
import com.streamhub.app.data.models.VoucherStatusCheck
import com.streamhub.app.data.models.VoucherVerificationResult
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

/**
 * Access Gate Manager — controls one-time community access code verification.
 * Persists unlock credentials and signed sync tokens strictly inside EncryptedSharedPreferences.
 */
object AccessGateManager {

    private const val TAG = "AccessGateManager"
    private const val LEGACY_PREFS_NAME = "streamhub_access_gate_prefs"
    private const val ENCRYPTED_PREFS_NAME = "streamhub_access_gate_encrypted_prefs"
    private const val KEY_MIGRATED = "migrated_encrypted_v1"
    private const val KEY_IS_UNLOCKED = "is_app_unlocked"
    private const val KEY_UNLOCKED_AT = "unlocked_timestamp"
    private const val KEY_UNLOCK_TYPE = "unlock_type" // "PERMANENT" or "VOUCHER"
    private const val KEY_VOUCHER_CODE = "voucher_code"
    private const val KEY_VOUCHER_EXPIRES_AT = "voucher_expires_at"
    private const val KEY_LAST_SEEN_UTC_MS = "last_seen_utc_ms"
    private const val KEY_SYNC_ID = "sync_id"
    private const val KEY_SYNC_TOKEN = "sync_token"
    private const val FOREGROUND_REVERIFY_THROTTLE_MS = 120_000L

    const val UNLOCK_TYPE_PERMANENT = "PERMANENT"
    const val UNLOCK_TYPE_VOUCHER = "VOUCHER"

    private val _isUnlocked = MutableStateFlow(false)
    val isUnlocked: StateFlow<Boolean> = _isUnlocked.asStateFlow()

    private val _remainingDays = MutableStateFlow(-1)
    val remainingDays: StateFlow<Int> = _remainingDays.asStateFlow()

    private var prefs: SharedPreferences? = null
    private var appContextRef: Context? = null
    @Volatile
    private var cachedHashedDeviceId: String = ""
    private val managerScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    fun getCachedDeviceId(): String {
        if (cachedHashedDeviceId.isNotBlank()) return cachedHashedDeviceId
        val ctx = appContextRef ?: return ""
        return VoucherManager.getHashedDeviceId(ctx).also { cachedHashedDeviceId = it }
    }

    @Volatile
    private var failedAttempts = 0
    @Volatile
    private var lockoutUntilMs = 0L
    @Volatile
    private var lastForegroundCheckMs = 0L

    /**
     * Guards against offline clock-rollback bypass by monotonically advancing stored last-seen UTC time.
     */
    private fun computeEffectiveNow(p: SharedPreferences?, wallNow: Long): Long {
        val lastSeen = p?.getLong(KEY_LAST_SEEN_UTC_MS, 0L) ?: 0L
        if (lastSeen > 0L && wallNow + 300_000L < lastSeen) {
            Log.w(TAG, "AccessGate: System clock rollback detected — holding effective timestamp at $lastSeen")
            return lastSeen
        }
        if (wallNow > lastSeen) {
            p?.edit()?.putLong(KEY_LAST_SEEN_UTC_MS, wallNow)?.apply()
        }
        return wallNow
    }

    private fun verifyRemoteSessionAsync(appContext: Context, unlockType: String) {
        managerScope.launch {
            if (unlockType == UNLOCK_TYPE_VOUCHER) {
                when (val status = VoucherManager.checkDeviceActiveVoucherStatus(appContext)) {
                    VoucherStatusCheck.Revoked -> {
                        Log.w(TAG, "Voucher revoked on Cloudflare Edge KV. Relocking.")
                        lockApp()
                    }
                    is VoucherStatusCheck.VerificationFailed -> {
                        Log.w(TAG, "Voucher verification inconclusive (${status.reason}) — keeping local unlock.")
                    }
                    is VoucherStatusCheck.Active -> {
                        val syncId = status.voucher.code.trim().uppercase()
                        if (syncId.isNotBlank() && status.syncToken.isNotBlank()) {
                            storeSyncCredentials(syncId, status.syncToken)
                        }
                        if (status.voucher.expiresAt > 0L) {
                            prefs?.edit()?.putLong(KEY_VOUCHER_EXPIRES_AT, status.voucher.expiresAt)?.apply()
                            _remainingDays.value = status.voucher.remainingDays.coerceAtLeast(1)
                        }
                    }
                }
            } else {
                val isRevoked = checkPermanentSessionRevoked(appContext)
                if (isRevoked) {
                    Log.w(TAG, "Permanent session revoked/banned on Cloudflare Edge — relocking app.")
                    lockApp()
                }
            }
        }
    }

    /**
     * Re-verifies active session ban/revocation on foreground resume (throttled to avoid KV quota drain).
     */
    fun checkSessionOnForeground(context: Context) {
        if (!_isUnlocked.value) return
        val p = prefs ?: return
        val appContext = context.applicationContext
        val now = System.currentTimeMillis()
        val unlockType = p.getString(KEY_UNLOCK_TYPE, UNLOCK_TYPE_PERMANENT) ?: UNLOCK_TYPE_PERMANENT

        if (unlockType == UNLOCK_TYPE_VOUCHER) {
            val voucherExpiresAt = p.getLong(KEY_VOUCHER_EXPIRES_AT, 0L)
            val effectiveNow = computeEffectiveNow(p, now)
            if (voucherExpiresAt in 1..effectiveNow) {
                Log.w(TAG, "AccessGate: 30-day VIP voucher expired on foreground check. Locking app.")
                lockApp()
                return
            }
        }

        if (now - lastForegroundCheckMs < FOREGROUND_REVERIFY_THROTTLE_MS) return
        lastForegroundCheckMs = now
        verifyRemoteSessionAsync(appContext, unlockType)
    }

    fun init(context: Context) {
        if (prefs != null) return
        val appContext = context.applicationContext
        appContextRef = appContext
        runCatching { cachedHashedDeviceId = VoucherManager.getHashedDeviceId(appContext) }
        prefs = try {
            val masterKey = androidx.security.crypto.MasterKey.Builder(appContext)
                .setKeyScheme(androidx.security.crypto.MasterKey.KeyScheme.AES256_GCM)
                .build()
            androidx.security.crypto.EncryptedSharedPreferences.create(
                appContext,
                ENCRYPTED_PREFS_NAME,
                masterKey,
                androidx.security.crypto.EncryptedSharedPreferences.PrefKeyEncryptionScheme.AES256_SIV,
                androidx.security.crypto.EncryptedSharedPreferences.PrefValueEncryptionScheme.AES256_GCM
            )
        } catch (e: Exception) {
            Log.e(TAG, "Failed to initialize EncryptedSharedPreferences for AccessGateManager — failing closed", e)
            null
        }

        migrateLegacyPlaintextPrefsIfNeeded(appContext)

        val p = prefs
        val unlocked = p?.getBoolean(KEY_IS_UNLOCKED, false) ?: false
        val unlockType = p?.getString(KEY_UNLOCK_TYPE, UNLOCK_TYPE_PERMANENT) ?: UNLOCK_TYPE_PERMANENT
        val voucherExpiresAt = p?.getLong(KEY_VOUCHER_EXPIRES_AT, 0L) ?: 0L
        val now = System.currentTimeMillis()

        if (unlocked) {
            val effectiveNow = computeEffectiveNow(p, now)
            if (unlockType == UNLOCK_TYPE_VOUCHER) {
                if (voucherExpiresAt in 1..effectiveNow) {
                    Log.w(TAG, "AccessGate: 30-day VIP voucher expired. Locking app.")
                    lockApp()
                } else {
                    val daysLeft = (((voucherExpiresAt - effectiveNow) / (1000L * 60 * 60 * 24L)).toInt()).coerceAtLeast(1)
                    _isUnlocked.value = true
                    _remainingDays.value = daysLeft
                    lastForegroundCheckMs = now
                    verifyRemoteSessionAsync(appContext, UNLOCK_TYPE_VOUCHER)
                }
            } else {
                _isUnlocked.value = true
                _remainingDays.value = -1
                lastForegroundCheckMs = now
                verifyRemoteSessionAsync(appContext, UNLOCK_TYPE_PERMANENT)
            }
        } else {
            _isUnlocked.value = false
            _remainingDays.value = 0
        }
    }

    private fun migrateLegacyPlaintextPrefsIfNeeded(appContext: Context) {
        val enc = prefs ?: return
        if (enc.getBoolean(KEY_MIGRATED, false)) return
        val legacy = appContext.getSharedPreferences(LEGACY_PREFS_NAME, Context.MODE_PRIVATE)
        if (legacy.all.isNotEmpty()) {
            val wasUnlocked = legacy.getBoolean(KEY_IS_UNLOCKED, false)
            val unlockType = legacy.getString(KEY_UNLOCK_TYPE, UNLOCK_TYPE_PERMANENT) ?: UNLOCK_TYPE_PERMANENT
            // Scrub any plaintext permanent password stored by older versions
            val safeVoucherCode = if (unlockType == UNLOCK_TYPE_VOUCHER) {
                legacy.getString(KEY_VOUCHER_CODE, "") ?: ""
            } else {
                ""
            }
            enc.edit()
                .putBoolean(KEY_IS_UNLOCKED, wasUnlocked)
                .putString(KEY_UNLOCK_TYPE, unlockType)
                .putString(KEY_VOUCHER_CODE, safeVoucherCode)
                .putLong(KEY_VOUCHER_EXPIRES_AT, legacy.getLong(KEY_VOUCHER_EXPIRES_AT, 0L))
                .putLong(KEY_UNLOCKED_AT, legacy.getLong(KEY_UNLOCKED_AT, 0L))
                .putBoolean(KEY_MIGRATED, true)
                .apply()
            legacy.edit().clear().apply()
        } else {
            enc.edit().putBoolean(KEY_MIGRATED, true).apply()
        }
    }

    /**
     * Verifies Permanent Owner/VIP codes via Cloudflare Worker Auth first,
     * then falls back to single-device 30-day VIP vouchers.
     */
    suspend fun verifyAndUnlockAsync(inputCode: String, context: Context): VoucherVerificationResult {
        val nowMs = System.currentTimeMillis()
        if (nowMs < lockoutUntilMs) {
            val waitSec = (((lockoutUntilMs - nowMs) / 1000L).toInt()).coerceAtLeast(1)
            return VoucherVerificationResult.Error("Too many failed attempts. Try again in ${waitSec}s.")
        }

        val clean = inputCode.trim()
        if (clean.isBlank()) return VoucherVerificationResult.InvalidCode

        val deviceId = VoucherManager.getHashedDeviceId(context)

        // 1. Server-verified Permanent Codes (Owner or VIP) — zero hardcoded secrets in APK
        if (!clean.startsWith("SH-", ignoreCase = true)) {
            val authRes = CatalogEdgeClient.authenticateUnlock(clean, deviceId)
            if (authRes.isSuccess) {
                val res = authRes.getOrThrow()
                failedAttempts = 0
                lockoutUntilMs = 0L
                saveUnlock(UNLOCK_TYPE_PERMANENT, "", 0L, res.syncId, res.syncToken)
                if (res.isAdmin && res.adminToken.isNotBlank()) {
                    AdminManager.enableAdminMode(res.adminToken, res.expiresAt)
                } else {
                    AdminManager.disableAdmin()
                }
                _remainingDays.value = -1
                CloudSyncManager.initAndSync(context)
                return VoucherVerificationResult.Success(
                    daysRemaining = -1,
                    isReactivation = false,
                    isPermanent = true,
                    syncToken = res.syncToken
                )
            }
            val errMsg = authRes.exceptionOrNull()?.message.orEmpty()
            if (errMsg == "RATE_LIMITED") {
                return VoucherVerificationResult.Error("Too many attempts. Please wait a minute.")
            }
            if (errMsg == "SERVER_AUTH_NOT_CONFIGURED" || errMsg == "WORKER_UPGRADE_REQUIRED") {
                return VoucherVerificationResult.Error("Server authentication is not configured on Cloudflare Worker.")
            }
            if (errMsg.equals("DEVICE_BANNED", ignoreCase = true) || errMsg.equals("SESSION_REVOKED", ignoreCase = true)) {
                return VoucherVerificationResult.Error("This device has been banned by the owner.")
            }
            if (errMsg.equals("IP_BANNED", ignoreCase = true)) {
                return VoucherVerificationResult.Error("This network IP has been banned by the owner.")
            }
            if (errMsg.startsWith("VIP_DEVICE_LIMIT_REACHED", ignoreCase = true)) {
                return VoucherVerificationResult.Error("Permanent VIP device limit reached. Contact @Fil3Stor3_bot for access.")
            }
            if (errMsg.equals("INVALID_DEVICE_ID", ignoreCase = true)) {
                return VoucherVerificationResult.Error("Device verification failed. Please update or restart the app.")
            }
        }

        // 2. Check 30-Day Single-Device Voucher in Cloudflare Edge KV
        val result = VoucherManager.verifyAndRedeemVoucher(clean, context)
        if (result is VoucherVerificationResult.Success) {
            failedAttempts = 0
            lockoutUntilMs = 0L
            AdminManager.disableAdmin()
            val normalizedCode = clean.uppercase()
            val expiresAt = if (result.expiresAtMs > 0L) {
                result.expiresAtMs
            } else {
                System.currentTimeMillis() + (result.daysRemaining.toLong() * 24 * 60 * 60 * 1000L)
            }
            saveUnlock(UNLOCK_TYPE_VOUCHER, normalizedCode, expiresAt, normalizedCode, result.syncToken)
            _remainingDays.value = result.daysRemaining
            CloudSyncManager.initAndSync(context)
        } else if (result is VoucherVerificationResult.InvalidCode ||
            result is VoucherVerificationResult.Expired ||
            result is VoucherVerificationResult.BoundToAnotherDevice
        ) {
            failedAttempts++
            if (failedAttempts >= 5) {
                val backoffSec = (5 shl (failedAttempts - 5).coerceAtMost(4)).coerceAtMost(120)
                lockoutUntilMs = System.currentTimeMillis() + backoffSec * 1000L
            }
        }

        return result
    }

    private fun saveUnlock(
        unlockType: String,
        code: String,
        expiresAt: Long,
        syncId: String = "",
        syncToken: String = ""
    ) {
        _isUnlocked.value = true
        val editor = prefs?.edit() ?: return
        editor.putBoolean(KEY_IS_UNLOCKED, true)
            .putString(KEY_UNLOCK_TYPE, unlockType)
            .putString(KEY_VOUCHER_CODE, code)
            .putLong(KEY_VOUCHER_EXPIRES_AT, expiresAt)
            .putLong(KEY_UNLOCKED_AT, System.currentTimeMillis())
        if (syncId.isNotBlank()) editor.putString(KEY_SYNC_ID, syncId)
        if (syncToken.isNotBlank()) editor.putString(KEY_SYNC_TOKEN, syncToken)
        editor.apply()
    }

    fun storeSyncCredentials(syncId: String, syncToken: String) {
        prefs?.edit()
            ?.putString(KEY_SYNC_ID, syncId)
            ?.putString(KEY_SYNC_TOKEN, syncToken)
            ?.apply()
    }

    fun getStoredSyncCredentials(): Pair<String, String> {
        val p = prefs ?: return "" to ""
        val syncId = p.getString(KEY_SYNC_ID, "") ?: ""
        val syncToken = p.getString(KEY_SYNC_TOKEN, "") ?: ""
        return syncId to syncToken
    }

    private fun checkPermanentSessionRevoked(appContext: Context): Boolean {
        return runCatching {
            val deviceId = getCachedDeviceId().ifBlank { VoucherManager.getHashedDeviceId(appContext) }
            val (_, syncToken) = getStoredSyncCredentials()
            val adminToken = AdminManager.getValidAdminToken().orEmpty()
            val reqBuilder = okhttp3.Request.Builder()
                .url("https://${StreamBackendConfig.DEFAULT_STREAMING_HOST}/api/pair/session-check?deviceId=${android.net.Uri.encode(deviceId)}")
                .header("X-Device-Id", deviceId)
                .header("X-Device-Name", VoucherManager.getDeviceModel())
                .header("X-App-Version", com.streamhub.app.BuildConfig.VERSION_NAME)
                .get()
            if (syncToken.isNotBlank()) reqBuilder.header("X-Sync-Token", syncToken)
            if (adminToken.isNotBlank()) reqBuilder.header("Authorization", "Bearer $adminToken")
            com.streamhub.app.data.api.SharedHttpClient.baseClient.newCall(reqBuilder.build()).execute().use { res ->
                if (res.code == 403) return@use true
                if (!res.isSuccessful) return@use false
                val body = res.body?.string().orEmpty()
                val json = org.json.JSONObject(body.ifBlank { "{}" })
                val revoked = json.optString("status", "ACTIVE").equals("REVOKED", ignoreCase = true) ||
                    (json.has("active") && !json.optBoolean("active", true))
                if (!revoked) {
                    val freshTok = json.optString("syncToken", "").trim()
                    if (freshTok.isNotBlank()) {
                        val (sid, _) = getStoredSyncCredentials()
                        if (sid.isNotBlank()) storeSyncCredentials(sid, freshTok)
                    }
                }
                revoked
            }
        }.getOrDefault(false)
    }

    fun lockApp() {
        _isUnlocked.value = false
        _remainingDays.value = 0
        AdminManager.disableAdmin()
        CloudSyncManager.resetSyncStateOnLock(appContextRef)
        prefs?.edit()
            ?.putBoolean(KEY_IS_UNLOCKED, false)
            ?.remove(KEY_UNLOCK_TYPE)
            ?.remove(KEY_VOUCHER_CODE)
            ?.remove(KEY_VOUCHER_EXPIRES_AT)
            ?.remove(KEY_SYNC_ID)
            ?.remove(KEY_SYNC_TOKEN)
            ?.apply()
    }

    /**
     * Backups never export plaintext access secrets or permanent unlocks.
     */
    fun getBackupUnlockInfo(): String? = null

    fun getStoredUnlockCredential(): Pair<String, String> {
        val p = prefs ?: return UNLOCK_TYPE_PERMANENT to ""
        val type = p.getString(KEY_UNLOCK_TYPE, UNLOCK_TYPE_PERMANENT) ?: UNLOCK_TYPE_PERMANENT
        val code = p.getString(KEY_VOUCHER_CODE, "") ?: ""
        return type to code
    }

    /**
     * Never trust offline JSON backups to grant permanent unlock.
     * Any legacy voucher code in a backup is re-verified online via Cloudflare.
     */
    fun restoreFromBackup(info: String?) {
        if (info.isNullOrBlank()) return
        val ctx = appContextRef ?: return
        val parts = info.split("::")
        val type = parts.getOrNull(0)?.trim().orEmpty()
        val code = parts.getOrNull(1)?.trim().orEmpty()
        if (type == UNLOCK_TYPE_VOUCHER && code.startsWith("SH-", ignoreCase = true)) {
            managerScope.launch {
                val res = VoucherManager.verifyAndRedeemVoucher(code, ctx)
                if (res is VoucherVerificationResult.Success) {
                    val exp = System.currentTimeMillis() + (res.daysRemaining.toLong() * 24 * 60 * 60 * 1000L)
                    saveUnlock(UNLOCK_TYPE_VOUCHER, code.uppercase(), exp, code.uppercase(), res.syncToken)
                    _remainingDays.value = res.daysRemaining
                }
            }
        }
    }
}
