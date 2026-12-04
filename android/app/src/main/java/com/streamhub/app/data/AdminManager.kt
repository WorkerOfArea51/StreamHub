package com.streamhub.app.data

import android.content.Context
import android.util.Log
import com.streamhub.app.data.api.CatalogEdgeClient
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.security.MessageDigest

/**
 * Admin mode gate — enabled automatically when user is authenticated via Cloudflare Owner Auth
 * and backed by an HMAC-signed Bearer token stored in EncryptedSharedPreferences.
 */
object AdminManager {

    private const val TAG = "AdminManager"
    private const val KEY_OWNER_VERIFIED = "owner_verified"
    private const val KEY_ADMIN_TOKEN = "admin_bearer_token"
    private const val KEY_ADMIN_EXPIRES_AT = "admin_bearer_expires_at"

    private val _isAdminMode = MutableStateFlow(false)
    val isAdminMode: StateFlow<Boolean> = _isAdminMode.asStateFlow()

    private var prefs: android.content.SharedPreferences? = null

    private var ownerVerified: Boolean = false
        get() = (prefs?.getBoolean(KEY_OWNER_VERIFIED, false) == true) || field
        set(value) {
            field = value
            prefs?.edit()?.putBoolean(KEY_OWNER_VERIFIED, value)?.apply()
        }

    fun init(context: android.content.Context) {
        if (prefs != null) return
        val appContext = context.applicationContext
        prefs = try {
            val masterKey = androidx.security.crypto.MasterKey.Builder(appContext)
                .setKeyScheme(androidx.security.crypto.MasterKey.KeyScheme.AES256_GCM)
                .build()
            androidx.security.crypto.EncryptedSharedPreferences.create(
                appContext,
                "streamhub_admin_prefs",
                masterKey,
                androidx.security.crypto.EncryptedSharedPreferences.PrefKeyEncryptionScheme.AES256_SIV,
                androidx.security.crypto.EncryptedSharedPreferences.PrefValueEncryptionScheme.AES256_GCM
            )
        } catch (e: Exception) {
            Log.e(TAG, "Failed to initialize EncryptedSharedPreferences for AdminManager — admin mode disabled for security", e)
            null
        }
        val tokenValid = getValidAdminToken() != null
        if (ownerVerified && tokenValid) {
            _isAdminMode.value = true
        } else if (ownerVerified && !tokenValid) {
            ownerVerified = false
            _isAdminMode.value = false
        }
    }

    fun sha256(input: String): String {
        val md = MessageDigest.getInstance("SHA-256")
        val digest = md.digest(input.toByteArray(Charsets.UTF_8))
        return digest.joinToString("") { "%02x".format(it) }
    }

    fun constantTimeEquals(a: String, b: String): Boolean {
        val bytesA = a.toByteArray(Charsets.UTF_8)
        val bytesB = b.toByteArray(Charsets.UTF_8)
        return MessageDigest.isEqual(bytesA, bytesB)
    }

    fun getValidAdminToken(): String? {
        val p = prefs ?: return null
        if (!p.getBoolean(KEY_OWNER_VERIFIED, false)) return null
        val token = p.getString(KEY_ADMIN_TOKEN, "")?.trim().orEmpty()
        if (token.isBlank()) return null
        val expiresAt = p.getLong(KEY_ADMIN_EXPIRES_AT, 0L)
        if (expiresAt > 0L && System.currentTimeMillis() >= expiresAt) {
            return null
        }
        return token
    }

    internal fun markOwnerVerified(adminToken: String? = null, expiresAt: Long = 0L) {
        enableAdminMode(adminToken, expiresAt)
    }

    suspend fun authenticateOwnerAsync(inputPin: String, context: Context): Result<Unit> {
        val pin = inputPin.trim()
        if (pin.isBlank()) return Result.failure(IllegalArgumentException("Empty password"))
        val deviceId = VoucherManager.getHashedDeviceId(context)
        val authRes = CatalogEdgeClient.authenticateOwner(pin, deviceId)
        return authRes.map { res ->
            enableAdminMode(res.adminToken, res.expiresAt)
            if (res.syncId.isNotBlank() && res.syncToken.isNotBlank()) {
                AccessGateManager.storeSyncCredentials(res.syncId, res.syncToken)
            }
        }
    }

    fun enableAdminMode(adminToken: String? = null, expiresAt: Long = 0L) {
        if (adminToken.isNullOrBlank()) return
        ownerVerified = true
        prefs?.edit()
            ?.putBoolean(KEY_OWNER_VERIFIED, true)
            ?.putString(KEY_ADMIN_TOKEN, adminToken)
            ?.putLong(KEY_ADMIN_EXPIRES_AT, expiresAt)
            ?.apply()
        _isAdminMode.value = true
    }

    /**
     * Disable admin mode (locks Creator Studio again).
     */
    fun disableAdmin() {
        ownerVerified = false
        prefs?.edit()
            ?.putBoolean(KEY_OWNER_VERIFIED, false)
            ?.putBoolean("is_owner", false)
            ?.remove(KEY_ADMIN_TOKEN)
            ?.remove(KEY_ADMIN_EXPIRES_AT)
            ?.apply()
        _isAdminMode.value = false
    }
}
