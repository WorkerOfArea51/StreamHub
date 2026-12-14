package com.streamhub.app.data

import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.streamhub.app.MainActivity
import com.streamhub.app.R

/**
 * Foreground Service (`dataSync`) that keeps offline downloads alive with active CPU + Wi-Fi
 * wake locks when the user switches to another app (e.g. Messenger) or locks the screen.
 * Without an active `dataSync` foreground service, Android 14+/HyperOS cuts off background DNS & sockets.
 */
class DownloadForegroundService : Service() {

    private var wakeLock: PowerManager.WakeLock? = null
    private var wifiLock: WifiManager.WifiLock? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopSelfCleanly()
            return START_NOT_STICKY
        }

        val title = intent?.getStringExtra(EXTRA_TITLE)?.takeIf { it.isNotBlank() } ?: "Offline download"
        DownloadNotificationHelper.initChannel(this)

        val openAppIntent = Intent(this, MainActivity::class.java).apply {
            this.flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val contentIntent = PendingIntent.getActivity(
            this,
            FOREGROUND_NOTIFICATION_ID,
            openAppIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val notification = NotificationCompat.Builder(this, DownloadNotificationHelper.CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("Downloading in background")
            .setContentText(title)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setContentIntent(contentIntent)
            .build()

        val serviceType = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
        } else {
            0
        }
        ServiceCompat.startForeground(this, FOREGROUND_NOTIFICATION_ID, notification, serviceType)
        acquireLocks()

        if (!DownloadManager.hasActiveDownload()) {
            stopSelfCleanly()
            return START_NOT_STICKY
        }
        return START_STICKY
    }

    private fun acquireLocks() {
        try {
            if (wakeLock == null) {
                val pm = getSystemService(Context.POWER_SERVICE) as? PowerManager
                wakeLock = pm?.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "StreamHub:DownloadWakeLock")?.apply {
                    setReferenceCounted(false)
                }
            }
            if (wakeLock?.isHeld == false) {
                wakeLock?.acquire(4 * 60 * 60 * 1000L) // 4h safety cap
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed acquiring wakeLock: ${e.message}")
        }

        try {
            if (wifiLock == null) {
                val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
                val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    WifiManager.WIFI_MODE_FULL_LOW_LATENCY
                } else {
                    @Suppress("DEPRECATION")
                    WifiManager.WIFI_MODE_FULL_HIGH_PERF
                }
                wifiLock = wm?.createWifiLock(mode, "StreamHub:DownloadWifiLock")?.apply {
                    setReferenceCounted(false)
                }
            }
            if (wifiLock?.isHeld == false) {
                wifiLock?.acquire()
            }
        } catch (e: Exception) {
            Log.w(TAG, "Failed acquiring wifiLock: ${e.message}")
        }
    }

    private fun releaseLocks() {
        runCatching { if (wakeLock?.isHeld == true) wakeLock?.release() }
        runCatching { if (wifiLock?.isHeld == true) wifiLock?.release() }
    }

    private fun stopSelfCleanly() {
        releaseLocks()
        ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    override fun onDestroy() {
        isRunning = false
        releaseLocks()
        super.onDestroy()
    }

    companion object {
        private const val TAG = "DownloadFgService"
        private const val FOREGROUND_NOTIFICATION_ID = 99401
        private const val ACTION_STOP = "com.streamhub.app.ACTION_STOP_DOWNLOAD_FG"
        private const val EXTRA_TITLE = "extra_title"

        @Volatile
        private var isRunning = false

        fun start(context: Context, title: String) {
            val appCtx = context.applicationContext
            val intent = Intent(appCtx, DownloadForegroundService::class.java).apply {
                putExtra(EXTRA_TITLE, title)
            }
            isRunning = true
            runCatching {
                ContextCompat.startForegroundService(appCtx, intent)
            }.onFailure { e ->
                isRunning = false
                Log.w(TAG, "Could not start DownloadForegroundService: ${e.message}")
            }
        }

        fun stop(context: Context) {
            if (!isRunning) return
            isRunning = false
            val appCtx = context.applicationContext
            runCatching {
                appCtx.stopService(Intent(appCtx, DownloadForegroundService::class.java))
            }
        }
    }
}
