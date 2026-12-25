package com.streamhub.app.player

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.Player
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.session.MediaSession
import androidx.media3.session.MediaSessionService
import com.streamhub.app.MainActivity
import com.streamhub.app.R
import com.streamhub.app.data.NotificationIconHelper

class StreamMediaService : MediaSessionService() {

    companion object {
        private const val TAG = "StreamMediaService"
        private const val NOTIFICATION_ID = 1001
        private const val CHANNEL_ID = "streamhub_media_playback"
        private const val WAKELOCK_TIMEOUT_MS = 3 * 60 * 60 * 1000L // 3 hours covers full feature films
        const val ACTION_PLAY_PAUSE = "com.streamhub.app.ACTION_PLAY_PAUSE"
        const val ACTION_REWIND = "com.streamhub.app.ACTION_REWIND"
        const val ACTION_FORWARD = "com.streamhub.app.ACTION_FORWARD"
        const val ACTION_STOP = "com.streamhub.app.ACTION_STOP"
    }

    private var mediaSession: MediaSession? = null
    private var wakeLock: android.os.PowerManager.WakeLock? = null
    private var fallbackPlayer: ExoPlayer? = null
    private var playerListener: Player.Listener? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_PLAY_PAUSE -> {
                mediaSession?.player?.let { p ->
                    if (p.playWhenReady) p.pause() else p.play()
                }
            }
            ACTION_REWIND -> {
                mediaSession?.player?.let { p ->
                    val cur = p.currentPosition.coerceAtLeast(0L)
                    p.seekTo((cur - 10000L).coerceAtLeast(0L))
                }
            }
            ACTION_FORWARD -> {
                mediaSession?.player?.let { p ->
                    val cur = p.currentPosition.coerceAtLeast(0L)
                    val dur = p.duration.coerceAtLeast(0L)
                    val target = if (dur > 0) (cur + 10000L).coerceAtMost(dur) else cur + 10000L
                    p.seekTo(target)
                }
            }
            ACTION_STOP -> {
                PlayerHolder.isBackgroundAudioActive = false
                if (!PlayerHolder.hasActiveUiClient) {
                    mediaSession?.player?.let { p ->
                        p.pause()
                        p.stop()
                    }
                }
                stopForeground(STOP_FOREGROUND_REMOVE)
                stopSelf()
                return START_NOT_STICKY
            }
        }
        updateForegroundNotification()
        super.onStartCommand(intent, flags, startId)
        return START_NOT_STICKY
    }

    override fun onCreate() {
        super.onCreate()
        createNotificationChannel()

        val sharedPlayer = StreamPlayerViewModel.currentPlayer
        val player = sharedPlayer ?: createFallbackPlayer().also { fallbackPlayer = it }

        // FIX: Register fallback player in PlayerHolder so the ViewModel can pick it up
        // if it (re)initializes after the service has started.
        if (sharedPlayer == null) {
            PlayerHolder.setPlayer(player)
        }

        mediaSession = MediaSession.Builder(this, player)
            .setCallback(StreamSessionCallback())
            .build()

        // FIX: Attach a listener to update the foreground notification when media item changes.
        val listener = object : Player.Listener {
            override fun onMediaItemTransition(mediaItem: androidx.media3.common.MediaItem?, reason: Int) {
                updateForegroundNotification()
            }
            override fun onIsPlayingChanged(isPlaying: Boolean) {
                updateForegroundNotification()
                if (isPlaying) {
                    acquireWakeLock()
                } else {
                    releaseWakeLock()
                }
            }
            override fun onPlaybackStateChanged(playbackState: Int) {
                updateForegroundNotification()
                if (playbackState == androidx.media3.common.Player.STATE_ENDED || playbackState == androidx.media3.common.Player.STATE_IDLE) {
                    releaseWakeLock()
                }
            }
        }
        playerListener = listener
        player.addListener(listener)

        // FIX: Start foreground AFTER session is built, so notification title reflects actual media.
        startForegroundNotification()
        if (player.isPlaying) {
            acquireWakeLock()
        }
    }

    private fun createFallbackPlayer(): ExoPlayer {
        val audioAttributes = AudioAttributes.Builder()
            .setUsage(C.USAGE_MEDIA)
            .setContentType(C.AUDIO_CONTENT_TYPE_MOVIE)
            .build()

        val renderersFactory = androidx.media3.exoplayer.DefaultRenderersFactory(this).apply {
            setEnableDecoderFallback(true)
            setExtensionRendererMode(androidx.media3.exoplayer.DefaultRenderersFactory.EXTENSION_RENDERER_MODE_PREFER)
            setEnableAudioTrackPlaybackParams(true)
        }

        return ExoPlayer.Builder(this, renderersFactory)
            .setAudioAttributes(audioAttributes, true)
            .setHandleAudioBecomingNoisy(true)
            .build()
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaSession? {
        return mediaSession
    }

    private fun startForegroundNotification() {
        // FIX: Pull title from mediaSession.player (now guaranteed non-null).
        val player = mediaSession?.player
        val title = player?.currentMediaItem?.mediaMetadata?.title?.toString()
            ?.ifBlank { "StreamHub" } ?: "StreamHub"
        val isIntendedPlaying = player?.playWhenReady == true && player.playbackState != Player.STATE_ENDED
        val subtitle = if (isIntendedPlaying) "Playing in background" else "Paused"
        val notification = buildPlaybackNotification(title, subtitle)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(NOTIFICATION_ID, notification, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PLAYBACK)
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    /**
     * FIX: Update the existing foreground notification without re-calling startForeground
     * (which can crash on Android 12+ if called too frequently).
     */
    private fun updateForegroundNotification() {
        val player = mediaSession?.player ?: return
        val title = player.currentMediaItem?.mediaMetadata?.title?.toString()
            ?.ifBlank { "StreamHub" } ?: "StreamHub"
        val subtitle = when {
            player.playbackState == Player.STATE_ENDED -> "Playback ended"
            player.playbackState == Player.STATE_BUFFERING && player.playWhenReady -> "Buffering…"
            player.playWhenReady -> "Playing in background"
            else -> "Paused"
        }
        val notification = buildPlaybackNotification(title, subtitle)
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
        try {
            nm?.notify(NOTIFICATION_ID, notification)
        } catch (_: SecurityException) {}
    }

    private fun buildPlaybackNotification(title: String, subtitle: String): Notification {
        val rawMediaId = PlayerHolder.currentMediaId
        val activeEpIdx = PlayerHolder.currentEpisodeIndex
        val routeMediaId = if (!rawMediaId.isNullOrBlank() && PlayerHolder.isOfflinePlayback && !rawMediaId.startsWith("offline:")) {
            "offline:$rawMediaId:$activeEpIdx"
        } else {
            rawMediaId
        }
        val intent = Intent(this, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            if (!routeMediaId.isNullOrBlank()) {
                action = Intent.ACTION_VIEW
                data = android.net.Uri.parse("streamhub://player/${android.net.Uri.encode(routeMediaId)}?ep=$activeEpIdx")
            }
        }
        val pendingIntent = PendingIntent.getActivity(
            this, 0, intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val player = mediaSession?.player
        val isPlaying = player?.playWhenReady == true && player.playbackState != Player.STATE_ENDED

        val playPauseIntent = PendingIntent.getService(
            this, 1,
            Intent(this, StreamMediaService::class.java).apply { action = ACTION_PLAY_PAUSE },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val rewIntent = PendingIntent.getService(
            this, 2,
            Intent(this, StreamMediaService::class.java).apply { action = ACTION_REWIND },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val fwdIntent = PendingIntent.getService(
            this, 3,
            Intent(this, StreamMediaService::class.java).apply { action = ACTION_FORWARD },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val stopIntent = PendingIntent.getService(
            this, 4,
            Intent(this, StreamMediaService::class.java).apply { action = ACTION_STOP },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val playPauseIcon = if (isPlaying) android.R.drawable.ic_media_pause else android.R.drawable.ic_media_play

        val appIcon = NotificationIconHelper.getAppIconBitmap(this)
        val builder = NotificationCompat.Builder(this, CHANNEL_ID)
            .setContentTitle(title)
            .setContentText(subtitle)
            .setSmallIcon(R.drawable.ic_notification)
            .setColor(0xFFE50914.toInt())
            .apply {
                if (appIcon != null) setLargeIcon(appIcon)
            }
            .setContentIntent(pendingIntent)
            .setOngoing(isPlaying)
            .setShowWhen(false)
            .addAction(android.R.drawable.ic_media_rew, "Rewind 10s", rewIntent)
            .addAction(playPauseIcon, if (isPlaying) "Pause" else "Play", playPauseIntent)
            .addAction(android.R.drawable.ic_media_ff, "Forward 10s", fwdIntent)
            .addAction(android.R.drawable.ic_menu_close_clear_cancel, "Close", stopIntent)

        mediaSession?.let { session ->
            builder.setStyle(androidx.media3.session.MediaStyleNotificationHelper.MediaStyle(session))
        }

        return builder.build()
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "Media Playback",
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = "Shows when media is playing in the background"
                setShowBadge(false)
                lockscreenVisibility = Notification.VISIBILITY_PUBLIC
            }
            val nm = getSystemService(Context.NOTIFICATION_SERVICE) as? NotificationManager
            nm?.createNotificationChannel(channel)
        }
    }

    private fun acquireWakeLock() {
        if (wakeLock == null) {
            val pm = getSystemService(Context.POWER_SERVICE) as? android.os.PowerManager
            wakeLock = pm?.newWakeLock(
                android.os.PowerManager.PARTIAL_WAKE_LOCK,
                "StreamHub::PlaybackWakeLock"
            )
        }
        if (wakeLock?.isHeld == false) {
            wakeLock?.acquire(WAKELOCK_TIMEOUT_MS)
        }
    }

    private fun releaseWakeLock() {
        wakeLock?.let {
            if (it.isHeld) it.release()
        }
        wakeLock = null
    }

    override fun onTaskRemoved(rootIntent: Intent?) {
        val player = mediaSession?.player
        if (player != null && !PlayerHolder.hasActiveUiClient && player.playWhenReady) {
            player.stop()
            player.clearMediaItems()
        }
        releaseWakeLock()
        stopSelf()
        super.onTaskRemoved(rootIntent)
    }

    override fun onDestroy() {
        releaseWakeLock()
        // FIX: Remove listener before releasing session.
        mediaSession?.player?.let { p ->
            playerListener?.let { p.removeListener(it) }
        }
        playerListener = null

        val uiStillOwnsPlayer = PlayerHolder.hasActiveUiClient
        mediaSession?.run {
            val sharedPlayer = StreamPlayerViewModel.currentPlayer
            val sessionPlayer = player
            if (sessionPlayer !== sharedPlayer) {
                sessionPlayer.release()
            } else if (!uiStillOwnsPlayer) {
                sessionPlayer.release()
                StreamPlayerViewModel.currentPlayer = null
            }
            release()
        }
        if (!uiStillOwnsPlayer) {
            PlayerHolder.currentVolumeBoostManager?.release()
            if (PlayerHolder.consumeCacheReaderOwnership()) {
                StreamCacheManager.releaseReader()
            }
            PlayerHolder.clear()
        }
        mediaSession = null
        fallbackPlayer = null
        super.onDestroy()
    }

    private inner class StreamSessionCallback : MediaSession.Callback
}
