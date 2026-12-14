package com.streamhub.app.player

import android.app.ActivityManager
import android.content.Context
import android.content.Intent
import android.util.Log
import androidx.annotation.OptIn
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import androidx.media3.common.MediaItem as ExoMediaItem
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.HttpDataSource
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.trackselection.DefaultTrackSelector
import com.streamhub.app.data.WatchHistoryManager
import com.streamhub.app.data.StreamLinkResolver
import com.streamhub.app.data.NetworkMonitor
import com.streamhub.app.data.StreamBackendConfig
import com.streamhub.app.data.models.Episode
import com.streamhub.app.data.models.MediaItem
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

enum class AspectRatioMode {
    FIT, CROP, STRETCH, FILL
}

enum class PlayerErrorType {
    NETWORK,           // Connection timeout, DNS failure, socket reset
    STREAM_RESOLVE,    // Stream link couldn't be resolved
    DECODER,           // Codec init failure, unsupported format
    SOURCE_NOT_FOUND,  // 404, file deleted, TDLib file gone
    UNKNOWN            // Fallback
}

data class PlayerErrorInfo(
    val type: PlayerErrorType,
    val message: String,
    val canRetry: Boolean,
    val httpStatusCode: Int = 0
)

data class PlayerUiState(
    val isPlaying: Boolean = false,
    val currentPositionMs: Long = 0L,
    val bufferedPositionMs: Long = 0L,
    val durationMs: Long = 0L,
    val isBuffering: Boolean = true,
    val playbackSpeed: Float = 1.0f,
    val pitchCorrection: Boolean = true,
    val aspectRatioMode: AspectRatioMode = AspectRatioMode.FIT,
    val currentEpisodeIndex: Int = 0,
    val isControlsVisible: Boolean = true,
    val isLocked: Boolean = false,
    val showEpisodeDrawer: Boolean = false,
    val selectedAudioTrack: String = "",
    val selectedSubtitleTrack: String = "Off",
    val showAudioDialog: Boolean = false,
    val showSubtitleDialog: Boolean = false,
    val availableAudioTracks: List<String> = emptyList(),
    val availableSubtitleTracks: List<String> = listOf("Off"),
    val sleepTimerMinutesRemaining: Int? = null,
    val volumeBoostPercent: Int = 0,
    val playerError: String? = null,
    val playerErrorInfo: PlayerErrorInfo? = null,  // NEW: structured error for UI
    val resolvedStreamUrl: String = "",
    val posterUrl: String = "",
    val pendingResumePositionMs: Long = 0L,
    val showResumePrompt: Boolean = false,
    val networkSpeedKbps: Long = 0L,        // Rolling average bytes/sec from ExoPlayer
    val bufferHealthSeconds: Long = 0L,      // (buffered - current) / 1000
    val isLowQuality: Boolean = false,       // True if adaptive bitrate dropped quality
    val subtitleOffsetMs: Long = 0L,         // Negative = subs earlier, positive = subs later
    val isBackgroundAudioEnabled: Boolean = false,
    val isReconnecting: Boolean = false,
    val reconnectAttempt: Int = 0,
    val streamRestoredToast: Boolean = false,
    val isFirstFrameRendered: Boolean = false,
    val isStreamPrecached: Boolean = false,
    val isResumedPlayback: Boolean = false,
    val isSeeking: Boolean = false,
    val audioProfile: com.streamhub.app.data.AudioProfile = com.streamhub.app.data.AudioProfile.STANDARD,
    val shouldAutoExit: Boolean = false
)

data class PlaybackProgress(
    val currentPositionMs: Long = 0L,
    val bufferedPositionMs: Long = 0L,
    val durationMs: Long = 0L,
    val bufferHealthSeconds: Long = 0L,
    val networkSpeedKbps: Long = 0L
)

@OptIn(UnstableApi::class)
class StreamPlayerViewModel : ViewModel() {

    companion object {
        val currentPlayerFlow: StateFlow<ExoPlayer?>
            get() = PlayerHolder.currentPlayerFlow

        var currentPlayer: ExoPlayer?
            get() = PlayerHolder.currentPlayer
            internal set(value) {
                PlayerHolder.currentPlayer = value
            }
    }

    private var exoPlayer: ExoPlayer? = null
    private var trackSelector: DefaultTrackSelector? = null
    private var volumeBoostManager = PlayerHolder.currentVolumeBoostManager ?: VolumeBoostManager().also {
        PlayerHolder.currentVolumeBoostManager = it
    }
    private var audioDelayProcessor = PlayerHolder.currentAudioDelayProcessor ?: AudioDelayAudioProcessor().also {
        PlayerHolder.currentAudioDelayProcessor = it
    }

    init {
        viewModelScope.launch {
            com.streamhub.app.data.PlayerSettingsManager.settingsFlow.collect { s ->
                volumeBoostManager.setVolumeNormalization(s.volumeNormalization)
                audioDelayProcessor.setDelayMs(s.defaultAudioDelayMs.toLong())
            }
        }
    }

    private val _uiState = MutableStateFlow(
        PlayerUiState(
            audioProfile = com.streamhub.app.data.PlayerSettingsManager.settingsFlow.value.audioProfile
        )
    )
    val uiState: StateFlow<PlayerUiState> = _uiState.asStateFlow()

    private val _playbackProgress = MutableStateFlow(PlaybackProgress())
    val playbackProgress: StateFlow<PlaybackProgress> = _playbackProgress.asStateFlow()

    private var currentMediaItem: MediaItem? = null
    private var episodesList: List<Episode> = emptyList()
    private var appContext: Context? = null

    // FIX: Track whether THIS ViewModel instance has acquired a reader — prevents double-acquire.
    private var hasAcquiredReader: Boolean = false

    private var positionTrackerJob: Job? = null
    private var resolutionJob: Job? = null
    private var playerListener: Player.Listener? = null
    private var nextEpisodePreloadJob: Job? = null
    var pendingSeekTargetMs: Long? = null
        private set
    private var pendingSeekTimeoutJob: Job? = null
    private var debouncedSeekJob: Job? = null
    private var sleepTimerJob: Job? = null
    private val triedMirrorUrls = mutableSetOf<String>()

    private var bandwidthTracker: StreamBandwidthTracker? = null
    private var prepareStartTimeMs: Long = 0L
    private var isStartupPerfLogged: Boolean = false
    private var lastBackgroundTimestampMs: Long = 0L
    private var lastPauseTimestampMs: Long = 0L
    private var stallAccumulatorMs: Long = 0L

    private data class TrackTarget(
        val mediaTrackGroup: androidx.media3.common.TrackGroup,
        val trackIndex: Int,
        val format: androidx.media3.common.Format
    )
    private val subtitleTrackMap = mutableMapOf<String, TrackTarget>()
    private val audioTrackMap = mutableMapOf<String, TrackTarget>()
    private var mediaSourceFactory: androidx.media3.exoplayer.source.MediaSource.Factory? = null

    init {
        viewModelScope.launch {
            NetworkMonitor.lastReconnectedAt.collect { timestamp ->
                if (timestamp > 0L) {
                    val player = exoPlayer ?: return@collect
                    val snapshot = _uiState.value
                    val isExplicitNetworkError = snapshot.playerErrorInfo?.type == PlayerErrorType.NETWORK ||
                                                 snapshot.isReconnecting
                    val isActivelyStalledWhilePlaying = player.playWhenReady &&
                                                        snapshot.isBuffering &&
                                                        snapshot.bufferHealthSeconds == 0L &&
                                                        !hasHealthyForwardBuffer(player, 1_000L)
                    val isLocalStream = isStreamLocal(snapshot.resolvedStreamUrl)
                    if ((isExplicitNetworkError || isActivelyStalledWhilePlaying) && !snapshot.isPlaying && !isLocalStream) {
                        Log.i("StreamPlayerViewModel", "Network restored ($timestamp). Auto-healing player connection immediately.")
                        autoRetryCount = 0
                        val lastProgressPos = _playbackProgress.value.currentPositionMs
                        val playerPos = player.currentPosition.takeIf { it > 0L }
                        val historyPos = WatchHistoryManager.getProgress(currentMediaItem?.id ?: "")?.positionMs ?: 0L
                        val resumePos = pendingSeekTargetMs
                            ?: playerPos
                            ?: (if (lastProgressPos > 0L) lastProgressPos else null)
                            ?: (if (historyPos > 0L) historyPos else null)
                            ?: snapshot.currentPositionMs
                        _uiState.update { 
                            it.copy(
                                isBuffering = true, 
                                isReconnecting = true, 
                                reconnectAttempt = 1, 
                                playerError = null, 
                                playerErrorInfo = null
                            ) 
                        }
                        scheduleAutoReconnect(resumePos, serverDown = false)
                    }
                }
            }
        }
    }

    fun getPlayer(): ExoPlayer? = exoPlayer

    private fun adoptOrphanedPlayer(orphaned: ExoPlayer) {
        Log.i("StreamPlayerViewModel", "Adopting active background player (state=${orphaned.playbackState}, playWhenReady=${orphaned.playWhenReady})")
        exoPlayer = orphaned
        currentPlayer = orphaned
        PlayerHolder.currentPlayer = orphaned
        PlayerHolder.hasActiveUiClient = true
        PlayerHolder.currentVolumeBoostManager?.let { volumeBoostManager = it } ?: run {
            PlayerHolder.currentVolumeBoostManager = volumeBoostManager
        }
        PlayerHolder.currentAudioDelayProcessor?.let { audioDelayProcessor = it } ?: run {
            PlayerHolder.currentAudioDelayProcessor = audioDelayProcessor
        }

        if (!hasAcquiredReader) {
            if (PlayerHolder.consumeCacheReaderOwnership()) {
                hasAcquiredReader = true
            } else {
                StreamCacheManager.acquireReader()
                hasAcquiredReader = true
            }
        }

        if (bandwidthTracker == null) {
            bandwidthTracker = PlayerHolder.currentBandwidthTracker ?: appContext?.let { StreamBandwidthTracker(it) }
        }

        val listener = createPlayerListener()
        playerListener = listener
        orphaned.addListener(listener)

        orphaned.audioSessionId.let { sessionId ->
            volumeBoostManager.attachToAudioSession(sessionId)
        }

        val isBuffering = orphaned.playbackState == Player.STATE_BUFFERING
        val duration = orphaned.duration.coerceAtLeast(0L)
        val buffered = orphaned.bufferedPosition.coerceAtLeast(0L)
        val currentPos = orphaned.currentPosition.coerceAtLeast(0L)
        val restoredEpisodeIndex = PlayerHolder.currentEpisodeIndex

        _playbackProgress.value = PlaybackProgress(
            currentPositionMs = currentPos,
            bufferedPositionMs = buffered,
            durationMs = duration
        )

        _uiState.update {
            it.copy(
                isPlaying = orphaned.playWhenReady && orphaned.playbackState != androidx.media3.common.Player.STATE_ENDED,
                isBuffering = isBuffering,
                isBackgroundAudioEnabled = PlayerHolder.isBackgroundAudioActive,
                currentPositionMs = currentPos,
                durationMs = if (duration > 0) duration else it.durationMs,
                bufferedPositionMs = buffered,
                currentEpisodeIndex = restoredEpisodeIndex,
                resolvedStreamUrl = PlayerHolder.currentStreamUrl.ifBlank { it.resolvedStreamUrl },
                playerError = null,
                playerErrorInfo = null
            )
        }

        updateAvailableTracks(orphaned.currentTracks)
        startPositionTracker()

        PlayerHolder.onPlayNextAction = { playNextEpisode() }
        PlayerHolder.onPlayPrevAction = { playPreviousEpisode() }
    }

    private fun createPlayerListener(): Player.Listener {
        return object : Player.Listener {
            override fun onTimelineChanged(timeline: androidx.media3.common.Timeline, reason: Int) {
                val dur = exoPlayer?.duration?.coerceAtLeast(0L) ?: 0L
                if (dur > 0L) {
                    _uiState.update { it.copy(durationMs = dur) }
                    _playbackProgress.update { it.copy(durationMs = dur) }
                }
            }

            override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
                val isEnded = exoPlayer?.playbackState == Player.STATE_ENDED
                val isPlayingNow = playWhenReady && !isEnded
                _uiState.update { it.copy(isPlaying = isPlayingNow) }
                if (!playWhenReady || isEnded) {
                    lastPauseTimestampMs = System.currentTimeMillis()
                } else {
                    lastPauseTimestampMs = 0L
                }
            }

            override fun onIsPlayingChanged(isPlaying: Boolean) {
                val isEnded = exoPlayer?.playbackState == Player.STATE_ENDED
                val pwr = (exoPlayer?.playWhenReady ?: isPlaying) && !isEnded
                _uiState.update { it.copy(isPlaying = pwr) }

            }

            override fun onPlaybackStateChanged(playbackState: Int) {
                val isBuffering = playbackState == Player.STATE_BUFFERING
                val duration = exoPlayer?.duration?.coerceAtLeast(0L) ?: 0L
                val buffered = exoPlayer?.bufferedPosition?.coerceAtLeast(0L) ?: 0L
                _uiState.update {
                    it.copy(
                        isBuffering = isBuffering,
                        durationMs = if (duration > 0) duration else it.durationMs,
                        bufferedPositionMs = buffered
                    )
                }
                if (duration > 0L) {
                    _playbackProgress.update { it.copy(durationMs = duration) }
                }

                if (playbackState == Player.STATE_READY) {
                    _uiState.update { it.copy(isSeeking = false) }
                    if (!isStartupPerfLogged && prepareStartTimeMs > 0L) {
                        val elapsed = System.currentTimeMillis() - prepareStartTimeMs
                        Log.i("StreamPlayerViewModel", "[StartupPerf] Video ready for playback in ${elapsed}ms")
                        isStartupPerfLogged = true
                    }
                    exoPlayer?.let { updateAvailableTracks(it.currentTracks) }
                    resetRetryCounter()  // NEW: clear retry counter on successful playback
                }



                if (playbackState == Player.STATE_ENDED) {
                    handlePlaybackEnded()
                }
            }

            override fun onRenderedFirstFrame() {
                _uiState.update { it.copy(isFirstFrameRendered = true, isResumedPlayback = false, isSeeking = false) }
            }

            override fun onPositionDiscontinuity(
                oldPosition: Player.PositionInfo,
                newPosition: Player.PositionInfo,
                reason: Int
            ) {
                if (reason == Player.DISCONTINUITY_REASON_SEEK) {
                    if (debouncedSeekJob == null) {
                        pendingSeekTargetMs = null
                        // FIX: Cancel the seek timeout — the seek completed successfully.
                        pendingSeekTimeoutJob?.cancel()
                        pendingSeekTimeoutJob = null
                        _uiState.update { it.copy(currentPositionMs = newPosition.positionMs, isSeeking = false) }
                    }
                }
                // FIX: Also clear pending seek on auto-transition (e.g. next episode).
                if (reason == Player.DISCONTINUITY_REASON_AUTO_TRANSITION) {
                    debouncedSeekJob?.cancel()
                    debouncedSeekJob = null
                    pendingSeekTargetMs = null
                    pendingSeekTimeoutJob?.cancel()
                    pendingSeekTimeoutJob = null
                }
            }

            override fun onPlayerError(error: androidx.media3.common.PlaybackException) {
                Log.e("StreamPlayerViewModel", "ExoPlayer error occurred (errorCode=${error.errorCode})", error)
                val errorInfo = classifyError(error)
                val currentPos = _uiState.value.currentPositionMs

                // Only evict cached resource on non-retryable fatal container/source errors
                if (!errorInfo.canRetry) {
                    _uiState.value.resolvedStreamUrl.let { currentUrl ->
                        if (currentUrl.isNotBlank()) {
                            StreamCacheManager.removeResource(currentUrl)
                        }
                    }
                }

                // Smart Auto-Reconnect: attempt budget bounded by maxAutoRetries.
                // Server-side (5xx) failures use longer backoff so we do not hammer
                // an already struggling single-worker backend into a crash loop.
                val serverDown = errorInfo.httpStatusCode in 500..599
                if (errorInfo.canRetry && autoRetryCount < maxAutoRetries) {
                    autoRetryCount++
                    _uiState.update {
                        it.copy(
                            isBuffering = true,
                            isPlaying = false,
                            isReconnecting = true,
                            reconnectAttempt = autoRetryCount.coerceIn(1, maxAutoRetries),
                            playerError = null,
                            playerErrorInfo = null
                        )
                    }
                    scheduleAutoReconnect(currentPos, serverDown)
                } else {
                    _uiState.update {
                        it.copy(
                            isBuffering = false,
                            isPlaying = false,
                            isReconnecting = false,
                            reconnectAttempt = 0,
                            playerError = errorInfo.message,
                            playerErrorInfo = errorInfo
                        )
                    }
                }
            }

            override fun onTracksChanged(tracks: androidx.media3.common.Tracks) {
                updateAvailableTracks(tracks)
            }

            override fun onAudioSessionIdChanged(audioSessionId: Int) {
                volumeBoostManager.attachToAudioSession(audioSessionId)
            }
        }
    }

    fun updateMediaItem(mediaItem: MediaItem) {
        if (mediaItem.id != currentMediaItem?.id) return
        currentMediaItem = mediaItem
        episodesList = mediaItem.episodes
    }

    fun initializePlayer(context: Context, mediaItem: MediaItem, initialEpisodeIndex: Int = 0) {
        resetAutoExit()
        StreamPreloadManager.cancelDetailsPrewarm()
        val safeContext = context.applicationContext
        appContext = safeContext
        val isDifferentMedia = currentMediaItem?.id != mediaItem.id
        val currentTargetUrl = episodesList.getOrNull(initialEpisodeIndex)?.let { it.streamUrl.ifBlank { it.mirrorStreamUrl } }
        val newTargetUrl = mediaItem.episodes.getOrNull(initialEpisodeIndex)?.let { it.streamUrl.ifBlank { it.mirrorStreamUrl } }
        val streamUrlChanged = currentTargetUrl != null && newTargetUrl != null && currentTargetUrl != newTargetUrl

        currentMediaItem = mediaItem
        episodesList = mediaItem.episodes

        if (isDifferentMedia) {
            _uiState.update { it.copy(selectedSubtitleTrack = "Off") }
            trackSelector?.let { sel ->
                sel.parameters = sel.buildUponParameters()
                    .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, true)
                    .clearOverridesOfType(androidx.media3.common.C.TRACK_TYPE_TEXT)
                    .build()
            }
        }

        // 1. If this ViewModel already has an active ExoPlayer playing this exact media & episode,
        // PRESERVE IT directly! Do not restart, do not seek to 0s, do not re-buffer UNLESS stream URL changed.
        if (exoPlayer != null && exoPlayer?.playbackState != Player.STATE_IDLE && !streamUrlChanged) {
            val activeMediaId = currentMediaItem?.id ?: PlayerHolder.currentMediaId
            val activeEpisodeIndex = _uiState.value.currentEpisodeIndex
            if (activeMediaId == mediaItem.id && activeEpisodeIndex == initialEpisodeIndex) {
                Log.i("StreamPlayerViewModel", "initializePlayer: Active player already playing ${mediaItem.id} ep $initialEpisodeIndex (position=${exoPlayer?.currentPosition}ms). Preserving playback without rewinding.")
                if (playerListener == null) {
                    val listener = createPlayerListener()
                    playerListener = listener
                    exoPlayer?.addListener(listener)
                }
                exoPlayer?.audioSessionId?.let { sessionId ->
                    volumeBoostManager.attachToAudioSession(sessionId)
                }
                startPositionTracker()
                return
            }
        }

        // 2. CRITICAL FIX (ghost player / service handoff): if a previous ViewModel handed its player to
        // StreamMediaService via PlayerHolder, ADOPT it instead of constructing a second
        // instance (which causes double-audio and leaks memory), provided it is playing the SAME media & episode.
        val orphanedPlayer = PlayerHolder.currentPlayer
        if (exoPlayer == null && orphanedPlayer != null) {
            val orphanedMediaId = PlayerHolder.currentMediaId
                ?: (orphanedPlayer.currentMediaItem?.localConfiguration?.tag as? String)
            val orphanedEpisodeIndex = PlayerHolder.currentEpisodeIndex

            if (orphanedPlayer.playbackState != Player.STATE_IDLE &&
                orphanedMediaId != null &&
                orphanedMediaId == mediaItem.id &&
                orphanedEpisodeIndex == initialEpisodeIndex
            ) {
                adoptOrphanedPlayer(orphanedPlayer)
                return
            } else {
                // Different media/episode or idle orphaned player: stop background service cleanly and release all native handles
                Log.i("StreamPlayerViewModel", "Releasing orphaned player ($orphanedMediaId ep $orphanedEpisodeIndex state=${orphanedPlayer.playbackState})")
                runCatching { safeContext.stopService(android.content.Intent(safeContext, StreamMediaService::class.java)) }
                orphanedPlayer.stop()
                orphanedPlayer.clearMediaItems()
                orphanedPlayer.release()
                PlayerHolder.currentVolumeBoostManager?.release()
                if (PlayerHolder.consumeCacheReaderOwnership()) {
                    StreamCacheManager.releaseReader()
                }
                PlayerHolder.clear()
                volumeBoostManager = VolumeBoostManager().also { PlayerHolder.currentVolumeBoostManager = it }
                audioDelayProcessor = AudioDelayAudioProcessor().also { PlayerHolder.currentAudioDelayProcessor = it }
            }
        }

        PlayerHolder.isOfflinePlayback = mediaItem.episodes.any { it.streamUrl.startsWith("/") || it.streamUrl.startsWith("file://") }

        if (exoPlayer == null) {
            val createResult = runCatching {
                if (bandwidthTracker == null) {
                    bandwidthTracker = StreamBandwidthTracker(safeContext)
                }
                val tracker = bandwidthTracker!!
                PlayerHolder.currentBandwidthTracker = tracker
                val dataSourceFactory = StreamDataSourceFactory(safeContext, tracker)
                val renderersFactory = object : androidx.media3.exoplayer.DefaultRenderersFactory(safeContext) {
                    override fun buildAudioSink(
                        context: Context,
                        enableFloatOutput: Boolean,
                        enableAudioTrackPlaybackParams: Boolean
                    ): androidx.media3.exoplayer.audio.AudioSink {
                        return androidx.media3.exoplayer.audio.DefaultAudioSink.Builder(context)
                            .setEnableFloatOutput(enableFloatOutput)
                            .setEnableAudioTrackPlaybackParams(enableAudioTrackPlaybackParams)
                            .setAudioProcessors(arrayOf(audioDelayProcessor))
                            .build()
                    }
                }.apply {
                    setEnableDecoderFallback(true) // Software decoder fallback if hardware EAC3/DTS/AC3 decoder missing
                    setExtensionRendererMode(androidx.media3.exoplayer.DefaultRenderersFactory.EXTENSION_RENDERER_MODE_PREFER)
                    setEnableAudioTrackPlaybackParams(false) // Use Sonic software pitch/speed processor: buttery-smooth 2x playback, zero hardware AudioTrack stutter
                    forceEnableMediaCodecAsynchronousQueueing()
                }
                trackSelector = DefaultTrackSelector(safeContext).apply {
                    parameters = buildUponParameters()
                        .setViewportSizeToPhysicalDisplaySize(safeContext, true)
                        .setExceedRendererCapabilitiesIfNecessary(true) // Ensure EAC3/AC3/DTS audio and all video tracks play on all devices
                        .setAllowAudioMixedMimeTypeAdaptiveness(true)
                        .setAllowAudioMixedChannelCountAdaptiveness(true)
                        .setAllowAudioNonSeamlessAdaptiveness(true)
                        .setAllowMultipleAdaptiveSelections(true)
                        .setForceHighestSupportedBitrate(false)
                        .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, true)
                        .build()
                }
                val audioAttributes = androidx.media3.common.AudioAttributes.Builder()
                    .setContentType(androidx.media3.common.C.AUDIO_CONTENT_TYPE_MOVIE)
                    .setUsage(androidx.media3.common.C.USAGE_MEDIA)
                    .build()

                // Cinema-grade progressive streaming with 15m-20m continuous charging & hard 320 MB RAM lock:
                // - minBufferMs = 900_000: 15-minute continuous charging floor ensures uninterrupted playback
                // - maxBufferMs = 1_200_000: 20-minute forward ceiling (full episode for anime, 20m runway for movies)
                // - bufferForPlaybackMs = 250: Instant 250ms cold-start pad (optimized time to first frame)
                // - bufferForPlaybackAfterRebufferMs = 600: Rapid 600ms safe buffer pad after seek or rebuffer
                // - setPrioritizeTimeOverSizeThresholds(false): Pure native hard lock: size ceiling rules over time,
                //   strictly halting allocation once RAM reaches 320 MB without needing delegating wrapper classes.
                // - targetBufferBytes = 320 MB: Hard allocation ceiling in DefaultAllocator, preventing heap runaway.
                // - backBuffer = 15_000: Purges watched frames from RAM; disk cache handles persistence.
                val loadControl = androidx.media3.exoplayer.DefaultLoadControl.Builder()
                    .setBufferDurationsMs(
                        720_000,        // minBufferMs (12-minute continuous charging floor)
                        900_000,        // maxBufferMs (15-minute forward ceiling)
                        250,            // bufferForPlaybackMs (instant 250ms cold-start pad)
                        600             // bufferForPlaybackAfterRebufferMs (600ms rapid seek & scrub recovery pad)
                    )
                    .setBackBuffer(15_000, false)
                    .setPrioritizeTimeOverSizeThresholds(false)
                    .setTargetBufferBytes(256 * 1024 * 1024)
                    .build()

                // CRITICAL: DO NOT ADD FLAG_DISABLE_SEEK_FOR_CUES.
                // Disabling seek for cues completely breaks seeking in MKV videos because Matroska video
                // frames are variable bitrate and require the Cues index to locate keyframes. Without Cues,
                // ExoPlayer cannot map timestamps to byte offsets and rewinds to 0s on any seek or scrub.
                // SmartExtractorsFactory integrates SmartMatroskaExtractor which handles both standard MKVs
                // and Split-SeekHead/HandBrake MKVs with tracks and cues metadata stored near EOF.
                val extractorsFactory = com.streamhub.app.player.extractor.SmartExtractorsFactory()

                // Pillar 3: Silent Fast In-Place Range Reconnect Policy:
                // If a remote streaming socket drops or resets, immediately retry in 150ms with HTTP Range.
                // Evicts OkHttp connection pool on retry to force a clean TCP handshake directly to the server.
                // Keeps recovery completely silent in the background while forward buffer is playing.
                val loadErrorHandlingPolicy = object : androidx.media3.exoplayer.upstream.DefaultLoadErrorHandlingPolicy(8) {
                    override fun getRetryDelayMsFor(loadErrorInfo: androidx.media3.exoplayer.upstream.LoadErrorHandlingPolicy.LoadErrorInfo): Long {
                        try {
                            com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
                        } catch (_: Exception) {}
                        return if (loadErrorInfo.errorCount <= 6) 150L else super.getRetryDelayMsFor(loadErrorInfo)
                    }
                }

                val mediaSourceFactory = androidx.media3.exoplayer.source.DefaultMediaSourceFactory(dataSourceFactory, extractorsFactory)
                    .setLoadErrorHandlingPolicy(loadErrorHandlingPolicy)
                this@StreamPlayerViewModel.mediaSourceFactory = mediaSourceFactory

                ExoPlayer.Builder(safeContext, renderersFactory)
                    .setTrackSelector(trackSelector!!)
                    .setAudioAttributes(audioAttributes, true)
                    .setHandleAudioBecomingNoisy(true)
                    .setLoadControl(loadControl)
                    .setSeekParameters(androidx.media3.exoplayer.SeekParameters.CLOSEST_SYNC)
                    .setMediaSourceFactory(mediaSourceFactory)
                    .build()
            }

            if (createResult.isFailure) {
                _uiState.update {
                    it.copy(
                        isBuffering = false,
                        playerError = createResult.exceptionOrNull()?.message ?: "Failed to initialize player"
                    )
                }
                return
            }

            exoPlayer = createResult.getOrNull()
            currentPlayer = exoPlayer
            PlayerHolder.currentPlayer = exoPlayer
            PlayerHolder.hasActiveUiClient = true

            // FIX: Only acquire reader ONCE per ViewModel instance — releasePlayer releases once.
            if (!hasAcquiredReader) {
                StreamCacheManager.acquireReader()
                hasAcquiredReader = true
            }

            val listener = createPlayerListener()
            playerListener = listener
            exoPlayer?.addListener(listener)
            exoPlayer?.audioSessionId?.let { sessionId ->
                volumeBoostManager.attachToAudioSession(sessionId)
            }
        }

        // FIX: Smart resume prompt — only resume saved position if playing the same episode
        val isSeries = mediaItem.type.equals("SERIES", ignoreCase = true) ||
                      mediaItem.category.equals("Anime", ignoreCase = true) ||
                      mediaItem.category.equals("Web Series", ignoreCase = true) ||
                      mediaItem.category.equals("Series", ignoreCase = true)
        val isMovie = !isSeries && (
                      mediaItem.type.equals("MOVIE", ignoreCase = true) ||
                      mediaItem.category.equals("Movie", ignoreCase = true) ||
                      mediaItem.category.equals("Movies", ignoreCase = true) ||
                      mediaItem.relationType.equals("Movie", ignoreCase = true) ||
                      episodesList.size <= 1
        )
        val targetEpisodeIndex = if (episodesList.isNotEmpty()) initialEpisodeIndex.coerceIn(episodesList.indices) else 0

        val targetEp = episodesList.getOrNull(targetEpisodeIndex)
        val savedProgress = WatchHistoryManager.getProgress(mediaItem.id)
        val isSameEpisode = savedProgress != null && when {
            savedProgress.episodeTitle.isNotBlank() && targetEp?.title.orEmpty().isNotBlank() -> {
                savedProgress.episodeTitle.equals(targetEp?.title, ignoreCase = true) &&
                (savedProgress.seasonNumber == (targetEp?.seasonNumber ?: 1) || isMovie)
            }
            else -> {
                savedProgress.episodeNumber == targetEpisodeIndex &&
                (savedProgress.seasonNumber == (targetEp?.seasonNumber ?: 1) || isMovie)
            }
        }
        val savedPositionMs = if (isSameEpisode) savedProgress?.positionMs ?: 0L else 0L

        val initialDurationMs = when {
            episodesList.getOrNull(targetEpisodeIndex)?.durationMs ?: 0L > 0L -> episodesList[targetEpisodeIndex].durationMs
            savedProgress?.durationMs ?: 0L > 0L -> savedProgress!!.durationMs
            !mediaItem.duration.isNullOrBlank() -> com.streamhub.app.ui.screens.player.parseMediaDurationMs(mediaItem.duration)
            else -> 0L
        }
        if (initialDurationMs > 0L) {
            _uiState.update { it.copy(durationMs = initialDurationMs) }
            _playbackProgress.update { it.copy(durationMs = initialDurationMs) }
        }

        if (savedPositionMs > 5_000L &&
            (savedProgress?.durationMs ?: 0L) - savedPositionMs > 5_000L) {
            _uiState.update {
                it.copy(
                    pendingResumePositionMs = savedPositionMs,
                    showResumePrompt = true
                )
            }
            // Auto-resume directly from saved position so playback starts instantly
            playEpisode(targetEpisodeIndex, savedPositionMs)
        } else {
            playEpisode(targetEpisodeIndex, 0L)
        }
        PlayerHolder.onPlayNextAction = { playNextEpisode() }
        PlayerHolder.onPlayPrevAction = { playPreviousEpisode() }
        startPositionTracker()
    }

    private val KNOWN_LANGUAGES = listOf(
        "english" to "English",
        "hindi" to "Hindi",
        "japanese" to "Japanese",
        "spanish" to "Spanish",
        "french" to "French",
        "german" to "German",
        "korean" to "Korean",
        "chinese" to "Chinese",
        "mandarin" to "Chinese",
        "cantonese" to "Cantonese",
        "tamil" to "Tamil",
        "telugu" to "Telugu",
        "malayalam" to "Malayalam",
        "kannada" to "Kannada",
        "bengali" to "Bengali",
        "marathi" to "Marathi",
        "punjabi" to "Punjabi",
        "gujarati" to "Gujarati",
        "russian" to "Russian",
        "italian" to "Italian",
        "portuguese" to "Portuguese",
        "arabic" to "Arabic",
        "turkish" to "Turkish",
        "vietnamese" to "Vietnamese",
        "thai" to "Thai",
        "indonesian" to "Indonesian",
        "polish" to "Polish",
        "dutch" to "Dutch",
        "swedish" to "Swedish",
        "norwegian" to "Norwegian",
        "danish" to "Danish",
        "finnish" to "Finnish",
        "greek" to "Greek",
        "hebrew" to "Hebrew",
        "ukrainian" to "Ukrainian",
        "czech" to "Czech",
        "hungarian" to "Hungarian",
        "romanian" to "Romanian",
        "persian" to "Persian",
        "farsi" to "Persian",
        "filipino" to "Filipino",
        "tagalog" to "Filipino",
        "urdu" to "Urdu"
    )

    private fun cleanTrackName(label: String?, language: String?, isSubtitle: Boolean = false): String {
        // 1. Try standard ISO language code first if valid
        var langDisplay = if (!language.isNullOrBlank() && language != "und") {
            try {
                val loc = java.util.Locale(language)
                val name = loc.displayLanguage
                if (name.isNotBlank() && !name.equals(language, ignoreCase = true)) {
                    name.replaceFirstChar { if (it.isLowerCase()) it.titlecase(java.util.Locale.ROOT) else it.toString() }
                } else ""
            } catch (_: Exception) { "" }
        } else ""

        // 2. If language code was missing or undefined, inspect the label for known language names
        if (langDisplay.isBlank() && !label.isNullOrBlank()) {
            val lower = label.lowercase(java.util.Locale.ROOT)
            val matched = KNOWN_LANGUAGES.firstOrNull { (pattern, _) ->
                lower.contains(Regex("""\b$pattern\b""", RegexOption.IGNORE_CASE))
            }
            if (matched != null) {
                langDisplay = matched.second
            }
        }

        // Return strictly the clean language name (or empty if unknown)
        return langDisplay
    }

    /**
     * Walks the exception cause chain looking for an HTTP status code attached
     * by Media3's HttpDataSource layer (InvalidResponseCodeException).
     */
    private fun findHttpStatus(error: Throwable): Int {
        var current: Throwable? = error
        var depth = 0
        while (current != null && depth < 6) {
            if (current is HttpDataSource.InvalidResponseCodeException) {
                return current.responseCode
            }
            current = current.cause
            depth++
        }
        return 0
    }

    private fun classifyError(error: Throwable): PlayerErrorInfo {
        val message = error.localizedMessage ?: error.message ?: "Unknown playback error"
        val httpStatus = findHttpStatus(error)

        return when (error) {
            is androidx.media3.common.PlaybackException -> {
                when {
                    // Server-side failure: the F2L backend is a uvicorn worker
                    // on the VPS/backend that goes down/restarts under load. 502/503/504 is
                    // the dominant real-world failure mode — surface it clearly
                    // instead of the opaque "Source error".
                    httpStatus in 500..599 -> PlayerErrorInfo(
                        PlayerErrorType.STREAM_RESOLVE,
                        "Streaming server is offline or restarting (HTTP $httpStatus). Try again shortly.",
                        canRetry = true,
                        httpStatusCode = httpStatus
                    )
                    // Link expired / file removed on the bot backend
                    httpStatus == 404 || httpStatus == 410 -> PlayerErrorInfo(
                        PlayerErrorType.SOURCE_NOT_FOUND,
                        "This video link has expired or was removed (HTTP $httpStatus). Refresh the episode links.",
                        canRetry = true,
                        httpStatusCode = httpStatus
                    )
                    // Backend reachable but refusing us (rate limit / hotlink protection)
                    httpStatus == 403 || httpStatus == 429 -> PlayerErrorInfo(
                        PlayerErrorType.STREAM_RESOLVE,
                        "Server refused the stream (HTTP $httpStatus). Too many requests or link protection.",
                        canRetry = true,
                        httpStatusCode = httpStatus
                    )
                    else -> when (error.errorCode) {
                        androidx.media3.common.PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_FAILED,
                        androidx.media3.common.PlaybackException.ERROR_CODE_IO_NETWORK_CONNECTION_TIMEOUT,
                        androidx.media3.common.PlaybackException.ERROR_CODE_IO_INVALID_HTTP_CONTENT_TYPE,
                        androidx.media3.common.PlaybackException.ERROR_CODE_IO_BAD_HTTP_STATUS -> {
                            PlayerErrorInfo(PlayerErrorType.NETWORK, message, canRetry = true, httpStatusCode = httpStatus)
                        }
                        androidx.media3.common.PlaybackException.ERROR_CODE_DECODER_INIT_FAILED,
                        androidx.media3.common.PlaybackException.ERROR_CODE_DECODING_FAILED,
                        androidx.media3.common.PlaybackException.ERROR_CODE_DECODER_QUERY_FAILED -> {
                            PlayerErrorInfo(PlayerErrorType.DECODER, "This video format isn't supported by your device's decoder.", canRetry = false)
                        }
                        androidx.media3.common.PlaybackException.ERROR_CODE_IO_FILE_NOT_FOUND,
                        androidx.media3.common.PlaybackException.ERROR_CODE_IO_NO_PERMISSION -> {
                            PlayerErrorInfo(PlayerErrorType.SOURCE_NOT_FOUND, "This video source is currently unreachable or unavailable.", canRetry = true, httpStatusCode = httpStatus)
                        }
                        else -> PlayerErrorInfo(PlayerErrorType.UNKNOWN, message, canRetry = true, httpStatusCode = httpStatus)
                    }
                }
            }
            is java.io.IOException,
            is java.net.SocketTimeoutException,
            is java.net.UnknownHostException -> {
                PlayerErrorInfo(PlayerErrorType.NETWORK, "Network connection failed. Check your internet and retry.", canRetry = true, httpStatusCode = httpStatus)
            }
            else -> PlayerErrorInfo(PlayerErrorType.UNKNOWN, message, canRetry = true, httpStatusCode = httpStatus)
        }
    }

    @OptIn(UnstableApi::class)
    private fun getSubtitleTrackLabel(format: androidx.media3.common.Format, fallbackIndex: Int): String {
        if (!format.label.isNullOrBlank() && format.label!!.startsWith("[Ext]")) {
            return format.label!!
        }
        val lang = cleanTrackName(format.label, format.language, isSubtitle = true)
        val isSdh = (format.label?.contains("sdh", ignoreCase = true) == true) ||
                    (format.roleFlags and androidx.media3.common.C.ROLE_FLAG_DESCRIBES_MUSIC_AND_SOUND != 0)
        val isForced = (format.selectionFlags and androidx.media3.common.C.SELECTION_FLAG_FORCED != 0) ||
                      (format.label?.contains("forced", ignoreCase = true) == true)
        val isDefault = (format.selectionFlags and androidx.media3.common.C.SELECTION_FLAG_DEFAULT != 0)

        val mime = format.sampleMimeType?.lowercase(java.util.Locale.ROOT) ?: ""
        val codecs = format.codecs?.lowercase(java.util.Locale.ROOT) ?: ""
        val labelLower = format.label?.lowercase(java.util.Locale.ROOT) ?: ""
        val isAss = mime.contains("ssa") || mime.contains("ass") || codecs.contains("ass") || codecs.contains("ssa") || labelLower.contains(".ass") || labelLower.contains("ass")
        val isPgs = mime.contains("pgs") || mime.contains("hdmv") || mime.contains("dvb") || mime.contains("vobsub") || labelLower.contains("pgs")
        val isVtt = mime.contains("vtt") || mime.contains("webvtt") || labelLower.contains(".vtt") || labelLower.contains("vtt")
        val isSrt = mime.contains("subrip") || mime.contains("x-subrip") || labelLower.contains(".srt") || labelLower.contains("srt")
        val isTtml = mime.contains("ttml") || mime.contains("xml")

        val codecBadge = when {
            isAss -> "[ASS]"
            isPgs -> "[PGS]"
            isSrt -> "[SRT]"
            isVtt -> "[VTT]"
            isTtml -> "[TTML]"
            else -> null
        }

        val defaultBadge = if (isDefault) "(Default)" else if (isForced) "(Forced)" else null
        val sdhBadge = if (isSdh && !isForced) "[SDH]" else null

        val baseName = lang.ifEmpty { "Subtitle $fallbackIndex" }
        return listOfNotNull(
            baseName,
            defaultBadge,
            sdhBadge,
            codecBadge
        ).joinToString(" ")
    }

    @OptIn(UnstableApi::class)
    private fun getAudioTrackLabel(format: androidx.media3.common.Format, fallbackIndex: Int): String {
        val lang = cleanTrackName(format.label, format.language, isSubtitle = false)
        val mime = format.sampleMimeType?.lowercase(java.util.Locale.ROOT)
        val codecs = format.codecs?.lowercase(java.util.Locale.ROOT) ?: ""
        val labelLower = format.label?.lowercase(java.util.Locale.ROOT) ?: ""
        val codec = when {
            mime?.contains("eac3") == true || mime?.contains("e-ac-3") == true || codecs.contains("eac3") || codecs.contains("ec-3") || labelLower.contains("e-ac-3") || labelLower.contains("eac3") || labelLower.contains("ddp") || labelLower.contains("dd+") -> "E-AC3"
            mime?.contains("ac-3") == true || mime?.contains("ac3") == true || codecs.contains("ac-3") || codecs.contains("ac3") || labelLower.contains("ac-3") || labelLower.contains("ac3") || labelLower.contains("dd5.1") || labelLower.contains("dd 5.1") -> "AC3"
            mime?.contains("true-hd") == true || mime?.contains("truehd") == true || codecs.contains("truehd") || codecs.contains("mlp") || labelLower.contains("truehd") -> "Dolby TrueHD"
            mime?.contains("dts-hd") == true || codecs.contains("dts-hd") || labelLower.contains("dts-hd") || labelLower.contains("dtshd") -> "DTS-HD"
            mime?.contains("dts") == true || codecs.contains("dts") || labelLower.contains("dts") -> "DTS"
            mime?.contains("opus") == true || codecs.contains("opus") || labelLower.contains("opus") -> "Opus"
            mime?.contains("flac") == true || codecs.contains("flac") || labelLower.contains("flac") -> "FLAC"
            mime?.contains("vorbis") == true || codecs.contains("vorbis") || labelLower.contains("vorbis") -> "Vorbis"
            mime?.contains("mp4a-latm") == true || mime?.contains("aac") == true || codecs.contains("mp4a") || codecs.contains("aac") || labelLower.contains("aac") -> "AAC"
            mime?.contains("mpeg") == true || mime?.contains("mp3") == true || labelLower.contains("mp3") -> "MP3"
            else -> null
        }
        val isDefault = format.selectionFlags and androidx.media3.common.C.SELECTION_FLAG_DEFAULT != 0
        val isForced = format.selectionFlags and androidx.media3.common.C.SELECTION_FLAG_FORCED != 0
        val defaultSuffix = if (isDefault) " (Default)" else if (isForced) " (Forced)" else ""
        val codecSuffix = if (codec != null) " [$codec]" else ""
        val baseName = lang.ifEmpty { "Audio ${fallbackIndex + 1}" }
        return "$baseName$defaultSuffix$codecSuffix"
    }

    @OptIn(UnstableApi::class)
    private fun updateAvailableTracks(tracks: androidx.media3.common.Tracks) {
        val audioTrackNames = mutableListOf<String>()
        val subtitleTrackNames = mutableListOf("Off")
        audioTrackMap.clear()
        subtitleTrackMap.clear()

        for (trackGroup in tracks.groups) {
            val trackType = trackGroup.type
            if (trackType == androidx.media3.common.C.TRACK_TYPE_AUDIO) {
                for (i in 0 until trackGroup.length) {
                    val format = trackGroup.getTrackFormat(i)
                    var label = getAudioTrackLabel(format, audioTrackNames.size)
                    if (audioTrackNames.contains(label)) {
                        val parts = label.split(" ")
                        val langPart = parts.firstOrNull() ?: label
                        val restPart = if (parts.size > 1) " " + parts.drop(1).joinToString(" ") else ""
                        val dupCount = audioTrackNames.count { it.startsWith(langPart) } + 1
                        label = "$langPart $dupCount$restPart"
                    }
                    audioTrackNames.add(label)
                    audioTrackMap[label] = TrackTarget(trackGroup.mediaTrackGroup, i, format)
                }
            } else if (trackType == androidx.media3.common.C.TRACK_TYPE_TEXT) {
                for (i in 0 until trackGroup.length) {
                    val format = trackGroup.getTrackFormat(i)
                    var label = getSubtitleTrackLabel(format, subtitleTrackNames.size)
                    if (subtitleTrackNames.contains(label)) {
                        val parts = label.split(" ")
                        val langPart = parts.firstOrNull() ?: label
                        val restPart = if (parts.size > 1) " " + parts.drop(1).joinToString(" ") else ""
                        val dupCount = subtitleTrackNames.count { it.startsWith(langPart) } + 1
                        label = "$langPart $dupCount$restPart"
                    }
                    subtitleTrackNames.add(label)
                    subtitleTrackMap[label] = TrackTarget(trackGroup.mediaTrackGroup, i, format)
                }
            }
        }

        _uiState.update {
            it.copy(
                availableAudioTracks = if (audioTrackNames.isNotEmpty()) audioTrackNames else listOf("Default"),
                availableSubtitleTracks = subtitleTrackNames
            )
        }

        val mediaId = currentMediaItem?.id.orEmpty()

        // 1. Audio Track Restoration
        val currentAudio = _uiState.value.selectedAudioTrack
        val savedAudio = com.streamhub.app.data.TrackPreferenceManager.getAudioPreference(mediaId)
        val targetAudioLabel = currentAudio.ifBlank { savedAudio?.trackLabel.orEmpty() }

        if (targetAudioLabel.isNotBlank()) {
            var matchedAudioTrack: String? = null
            if (audioTrackNames.contains(targetAudioLabel)) {
                matchedAudioTrack = targetAudioLabel
            } else {
                val targetLang = savedAudio?.languageCode?.lowercase(java.util.Locale.ROOT)
                val targetClean = cleanTrackName(targetAudioLabel, targetLang, false).lowercase(java.util.Locale.ROOT)
                for ((trackName, target) in audioTrackMap) {
                    val lang = target.format.language?.lowercase(java.util.Locale.ROOT)
                    val clean = cleanTrackName(target.format.label, target.format.language, false).lowercase(java.util.Locale.ROOT)
                    if (!targetLang.isNullOrBlank() && (lang == targetLang || lang?.startsWith(targetLang) == true)) {
                        matchedAudioTrack = trackName
                        break
                    }
                    if (targetClean.isNotBlank() && clean == targetClean) {
                        matchedAudioTrack = trackName
                        break
                    }
                }
            }
            if (matchedAudioTrack != null) {
                if (_uiState.value.selectedAudioTrack != matchedAudioTrack) {
                    selectAudioTrack(matchedAudioTrack)
                }
            } else {
                _uiState.update { it.copy(selectedAudioTrack = audioTrackNames.firstOrNull() ?: "Default") }
            }
        } else {
            _uiState.update { it.copy(selectedAudioTrack = audioTrackNames.firstOrNull() ?: "Default") }
        }

        // 2. Subtitle Track Restoration (Carry-over for Series/Anime if chosen, otherwise strictly Off)
        val savedSub = com.streamhub.app.data.TrackPreferenceManager.getSubtitlePreference(mediaId)

        if (savedSub != null && !savedSub.trackLabel.equals("Off", ignoreCase = true)) {
            val targetSubLabel = savedSub.trackLabel
            var matchedSubTrack: String? = null
            if (subtitleTrackNames.contains(targetSubLabel)) {
                matchedSubTrack = targetSubLabel
            } else {
                val targetLang = savedSub.languageCode?.lowercase(java.util.Locale.ROOT)
                val targetClean = cleanTrackName(targetSubLabel, targetLang, true).lowercase(java.util.Locale.ROOT)
                for ((trackName, target) in subtitleTrackMap) {
                    val lang = target.format.language?.lowercase(java.util.Locale.ROOT)
                    val clean = cleanTrackName(target.format.label, target.format.language, true).lowercase(java.util.Locale.ROOT)
                    if (!targetLang.isNullOrBlank() && (lang == targetLang || lang?.startsWith(targetLang) == true)) {
                        matchedSubTrack = trackName
                        break
                    }
                    if (targetClean.isNotBlank() && clean == targetClean) {
                        matchedSubTrack = trackName
                        break
                    }
                }
            }
            if (matchedSubTrack != null) {
                if (_uiState.value.selectedSubtitleTrack != matchedSubTrack) {
                    selectSubtitleTrack(matchedSubTrack)
                }
            } else if (_uiState.value.selectedSubtitleTrack.startsWith("[Ext]")) {
                // Preserve newly added external subtitle configuration across TrackSelector updates
            } else {
                _uiState.update { it.copy(selectedSubtitleTrack = "Off") }
                trackSelector?.let { sel ->
                    sel.parameters = sel.buildUponParameters()
                        .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, true)
                        .clearOverridesOfType(androidx.media3.common.C.TRACK_TYPE_TEXT)
                        .build()
                }
            }
        } else if (!_uiState.value.selectedSubtitleTrack.startsWith("[Ext]")) {
            // User did not explicitly choose a subtitle for this media/series — strictly Off by default
            _uiState.update { it.copy(selectedSubtitleTrack = "Off") }
            trackSelector?.let { sel ->
                sel.parameters = sel.buildUponParameters()
                    .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, true)
                    .clearOverridesOfType(androidx.media3.common.C.TRACK_TYPE_TEXT)
                    .build()
            }
        }
    }

    fun playPreviousEpisode() {
        val currentState = _uiState.value
        val prevIndex = currentState.currentEpisodeIndex - 1
        if (prevIndex in episodesList.indices) {
            playEpisode(prevIndex, 0L)
        } else {
            exoPlayer?.seekTo(0L)
        }
    }

    fun playEpisode(index: Int, startPositionMs: Long = 0L) {
        debouncedSeekJob?.cancel()
        debouncedSeekJob = null
        if (episodesList.isEmpty() || index !in episodesList.indices) return

        // 1. Immediately pause previous playback and clear old media items without destroying decoders
        exoPlayer?.apply {
            pause()
            clearMediaItems()
        }
        // Force-cancel and evict previous episode's streaming HTTP sockets so the server immediately
        // terminates the old episode's worker pipeline instead of double-tasking bots in the background!
        try {
            com.streamhub.app.data.api.SharedHttpClient.streamingClient.dispatcher.cancelAll()
            com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
        } catch (_: Exception) {}
        bandwidthTracker?.reset()

        val episode = episodesList[index]
        val rawUrl = episode.streamUrl.ifEmpty { episode.mirrorStreamUrl }
        val isResumed = startPositionMs > 5_000L
        val isInitiallyPrecached = appContext?.let { ctx ->
            StreamPreloadManager.isStreamPrecached(ctx, rawUrl) || StreamPreloadManager.hasAnyCachedData(ctx, rawUrl)
        } ?: false
        val savedProg = WatchHistoryManager.getProgress(currentMediaItem?.id ?: "")
        val savedDuration = if (savedProg != null && savedProg.episodeNumber == index) savedProg.durationMs else 0L
        val fallbackDurationMs = when {
            episode.durationMs > 0L -> episode.durationMs
            savedDuration > 0L -> savedDuration
            !currentMediaItem?.duration.isNullOrBlank() -> com.streamhub.app.ui.screens.player.parseMediaDurationMs(currentMediaItem?.duration)
            else -> 0L
        }
        _uiState.update {
            it.copy(
                currentEpisodeIndex = index,
                playerError = null,
                playerErrorInfo = null,
                isFirstFrameRendered = false,
                isBuffering = true,
                isStreamPrecached = isInitiallyPrecached,
                isResumedPlayback = isResumed,
                isSeeking = false,
                resolvedStreamUrl = rawUrl,
                durationMs = if (fallbackDurationMs > 0) fallbackDurationMs else it.durationMs,
                shouldAutoExit = false
            )
        }
        _playbackProgress.update {
            it.copy(
                currentPositionMs = startPositionMs,
                durationMs = if (fallbackDurationMs > 0) fallbackDurationMs else it.durationMs
            )
        }

        nextEpisodePreloadJob?.cancel()
        nextEpisodePreloadJob = null

        // Fresh episode transition: cancel pending auto-reconnect and reset retry budget
        autoRetryJob?.cancel()
        autoRetryJob = null
        reconnectWatchdogJob?.cancel()
        reconnectWatchdogJob = null
        autoRetryCount = 0

        resolutionJob?.cancel()
        resolutionJob = viewModelScope.launch {
            // Cancel and await active preload writers so SimpleCache reader/writer locks are released cleanly
            StreamPreloadManager.cancelDetailsPrewarmAwait()
            StreamPreloadManager.cancelBingePrecacheAwait()
            // FIX: If rawUrl is already a local file path, bypass URL resolution entirely.
            // This makes offline playback instant — no network calls, no StreamLinkResolver.
            val isLocal = rawUrl.startsWith("/") || rawUrl.startsWith("file://")
            val resolvedUrl = if (isLocal) {
                rawUrl.removePrefix("file://")
            } else if (!NetworkMonitor.isOnline.value) {
                val errorMsg = "Cannot stream online video while offline. Connect to internet or play downloaded media."
                _uiState.update {
                    it.copy(
                        isBuffering = false,
                        playerError = errorMsg,
                        playerErrorInfo = PlayerErrorInfo(
                            PlayerErrorType.NETWORK,
                            errorMsg,
                            canRetry = true
                        )
                    )
                }
                return@launch
            } else {
                resolveStreamUrl(rawUrl)
            }
            if (resolvedUrl.isBlank()) {
                val errorMsg = "Couldn't resolve the stream link. It may have expired or is unavailable."
                _uiState.update {
                    it.copy(
                        isBuffering = false,
                        playerError = errorMsg,
                        playerErrorInfo = PlayerErrorInfo(
                            PlayerErrorType.STREAM_RESOLVE,
                            errorMsg,
                            canRetry = true
                        )
                    )
                }
                return@launch
            }
            val isPrecached = isInitiallyPrecached || (appContext?.let { ctx ->
                StreamPreloadManager.isStreamPrecached(ctx, resolvedUrl) || StreamPreloadManager.hasAnyCachedData(ctx, resolvedUrl)
            } ?: false)
            _uiState.update {
                it.copy(
                    resolvedStreamUrl = resolvedUrl,
                    posterUrl = currentMediaItem?.posterUrl ?: "",
                    isStreamPrecached = isPrecached,
                    isResumedPlayback = isResumed
                )
            }
            val uri = if (resolvedUrl.startsWith("/")) android.net.Uri.fromFile(java.io.File(resolvedUrl)) else android.net.Uri.parse(resolvedUrl)
            com.streamhub.app.player.extractor.SmartMatroskaExtractor.activeStreamUri = uri
            val cacheKey = StreamDataSourceFactory.sanitizeCacheKey(uri)
            val mediaItem = ExoMediaItem.fromUri(uri)
                .buildUpon()
                .setTag(currentMediaItem?.id)
                .setCustomCacheKey(cacheKey)
                .build()

            val ep = episodesList.getOrNull(index)
            val subtitleStr = when {
                ep != null && ep.seasonNumber > 0 -> "Season ${ep.seasonNumber} • Episode ${ep.episodeNumber}${if (ep.title.isNotBlank()) ": ${ep.title}" else ""}"
                ep != null && ep.episodeNumber > 0 -> "Episode ${ep.episodeNumber}${if (ep.title.isNotBlank()) ": ${ep.title}" else ""}"
                else -> "Movie"
            }
            com.streamhub.app.data.StorageCacheManager.registerCachedStream(
                cacheKey = cacheKey,
                mediaId = currentMediaItem?.id,
                title = currentMediaItem?.title ?: "Video Stream",
                subtitle = subtitleStr,
                posterUrl = currentMediaItem?.posterUrl
            )

            PlayerHolder.currentMediaId = currentMediaItem?.id
            PlayerHolder.currentEpisodeIndex = index
            PlayerHolder.currentStreamUrl = _uiState.value.resolvedStreamUrl

            prepareStartTimeMs = System.currentTimeMillis()
            isStartupPerfLogged = false

            exoPlayer?.apply {
                setMediaItem(mediaItem, startPositionMs)
                prepare()
                playWhenReady = true
            }
        }
    }

    private suspend fun resolveStreamUrl(url: String): String {
        return try {
            StreamLinkResolver.resolveAsync(url)
        } catch (e: kotlinx.coroutines.CancellationException) {
            throw e
        } catch (e: Exception) {
            Log.w("StreamPlayerViewModel", "Failed to resolve URL: $url", e)
            url
        }
    }

    fun playNextEpisode() {
        val currentState = _uiState.value
        val nextIndex = currentState.currentEpisodeIndex + 1
        if (nextIndex in episodesList.indices) {
            playEpisode(nextIndex, 0L)
        }
    }

    fun resetAutoExit() {
        if (_uiState.value.shouldAutoExit) {
            _uiState.update { it.copy(shouldAutoExit = false) }
        }
    }

    private fun handlePlaybackEnded() {
        if (_uiState.value.shouldAutoExit) return
        pendingSeekTargetMs = null
        val player = exoPlayer
        val currentPos = player?.currentPosition ?: _playbackProgress.value.currentPositionMs
        val totalDuration = player?.duration?.takeIf { it > 0L }
            ?: _playbackProgress.value.durationMs.takeIf { it > 0L }
            ?: _uiState.value.durationMs
        val isFirstFrameDone = _uiState.value.isFirstFrameRendered

        val hasGenuinePlayback = when {
            totalDuration > 0L -> {
                val remainingMs = totalDuration - currentPos
                (remainingMs <= 20_000L || (currentPos.toFloat() / totalDuration.toFloat()) >= 0.85f) &&
                    (isFirstFrameDone || currentPos >= 1_000L)
            }
            isFirstFrameDone -> currentPos >= 30_000L
            else -> false
        }

        if (hasGenuinePlayback) {
            val currentState = _uiState.value
            currentMediaItem?.let { media ->
                viewModelScope.launch(Dispatchers.IO) {
                    WatchHistoryManager.markEpisodeWatched(
                        mediaId = media.id,
                        episodeIndex = currentState.currentEpisodeIndex,
                        isWatched = true,
                        mediaItem = media
                    )
                }
            }
            val nextIndex = currentState.currentEpisodeIndex + 1
            val hasNextEpisode = nextIndex in episodesList.indices
            val autoPlayNext = com.streamhub.app.data.PlayerSettingsManager.settingsFlow.value.autoPlayNextEpisode

            if (hasNextEpisode && autoPlayNext) {
                Log.i("StreamPlayerViewModel", "STATE_ENDED reached with genuine playback ($currentPos ms / $totalDuration ms). Auto-playing next episode.")
                playNextEpisode()
            } else {
                Log.i("StreamPlayerViewModel", "STATE_ENDED reached at end of playlist (hasNext=$hasNextEpisode, autoPlay=$autoPlayNext). Triggering auto-finish.")
                player?.pause()
                _uiState.update { it.copy(isPlaying = false, shouldAutoExit = true) }
            }
        } else {
            Log.w("StreamPlayerViewModel", "STATE_ENDED reached without genuine playback completion (pos=$currentPos ms, dur=$totalDuration ms, firstFrame=$isFirstFrameDone). Suppressing autoPlayNextEpisode.")
            player?.pause()
            _uiState.update { it.copy(isPlaying = false) }
        }
    }

    fun retryCurrentEpisode() {
        val snapshot = _uiState.value
        val ep = episodesList.getOrNull(snapshot.currentEpisodeIndex)
        _uiState.update { it.copy(playerError = null, playerErrorInfo = null, isBuffering = true) }

        // Manual retry replays the full failover cycle (primary -> mirror)
        autoRetryCount = 0
        autoRetryJob?.cancel()
        autoRetryJob = null
        reconnectWatchdogJob?.cancel()
        reconnectWatchdogJob = null

        val lastProgressPos = _playbackProgress.value.currentPositionMs
        val playerPos = exoPlayer?.currentPosition?.takeIf { it > 0L }
        val historyPos = WatchHistoryManager.getProgress(currentMediaItem?.id ?: "")?.positionMs ?: 0L
        val retryPositionMs = pendingSeekTargetMs
            ?: playerPos
            ?: (if (lastProgressPos > 0L) lastProgressPos else null)
            ?: (if (historyPos > 0L) historyPos else null)
            ?: snapshot.currentPositionMs

        if (ep != null) {
            val currentUrl = snapshot.resolvedStreamUrl
            val mirrorUrl = StreamLinkResolver.sanitizePlayableUrl(ep.mirrorStreamUrl)
            if (mirrorUrl.isNotBlank() && mirrorUrl.startsWith("http") && mirrorUrl != currentUrl) {
                Log.i("StreamPlayerViewModel", "Retrying with failover mirror URL at ${retryPositionMs}ms: $mirrorUrl")
                playEpisodeWithExplicitUrl(snapshot.currentEpisodeIndex, mirrorUrl, retryPositionMs)
                return
            }
        }

        // Same-URL retry: resume from exact stopped timestamp
        playEpisode(snapshot.currentEpisodeIndex, retryPositionMs)
    }

    private fun playEpisodeWithExplicitUrl(index: Int, rawUrl: String, startPositionMs: Long = 0L) {
        if (episodesList.isEmpty() || index !in episodesList.indices) return
        exoPlayer?.apply {
            pause()
            clearMediaItems()
        }
        try {
            com.streamhub.app.data.api.SharedHttpClient.streamingClient.dispatcher.cancelAll()
            com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
        } catch (_: Exception) {}
        bandwidthTracker?.reset()
        val playUrl = if (rawUrl.startsWith("/") || rawUrl.startsWith("file://")) {
            rawUrl
        } else {
            StreamLinkResolver.sanitizePlayableUrl(rawUrl)
        }
        val isPrecached = appContext?.let { ctx ->
            StreamPreloadManager.isStreamPrecached(ctx, playUrl)
        } ?: false
        nextEpisodePreloadJob?.cancel()
        nextEpisodePreloadJob = null

        // Fresh episode transition: cancel pending auto-reconnect and reset retry budget
        autoRetryJob?.cancel()
        autoRetryJob = null
        reconnectWatchdogJob?.cancel()
        reconnectWatchdogJob = null
        autoRetryCount = 0
        val episode = episodesList.getOrNull(index)
        val savedProg = WatchHistoryManager.getProgress(currentMediaItem?.id ?: "")
        val savedDuration = if (savedProg != null && savedProg.episodeNumber == index) savedProg.durationMs else 0L
        val fallbackDurationMs = when {
            (episode?.durationMs ?: 0L) > 0L -> episode!!.durationMs
            savedDuration > 0L -> savedDuration
            !currentMediaItem?.duration.isNullOrBlank() -> com.streamhub.app.ui.screens.player.parseMediaDurationMs(currentMediaItem?.duration)
            else -> 0L
        }
        _uiState.update {
            it.copy(
                currentEpisodeIndex = index,
                playerError = null,
                playerErrorInfo = null,
                resolvedStreamUrl = playUrl,
                isFirstFrameRendered = false,
                isBuffering = true,
                isStreamPrecached = isPrecached,
                durationMs = if (fallbackDurationMs > 0) fallbackDurationMs else it.durationMs
            )
        }
        _playbackProgress.update {
            it.copy(
                currentPositionMs = startPositionMs,
                durationMs = if (fallbackDurationMs > 0) fallbackDurationMs else it.durationMs
            )
        }
        val uri = if (playUrl.startsWith("/")) android.net.Uri.fromFile(java.io.File(playUrl)) else android.net.Uri.parse(playUrl)
        com.streamhub.app.player.extractor.SmartMatroskaExtractor.activeStreamUri = uri
        val cacheKey = StreamDataSourceFactory.sanitizeCacheKey(uri)
        currentMediaItem?.let { m ->
            val sub = if (episode != null && !episode.title.equals(m.title, ignoreCase = true)) episode.title else "Episode ${index + 1}"
            com.streamhub.app.data.StorageCacheManager.registerCachedStream(cacheKey, m.id, m.title, sub, m.posterUrl)
        }
        val mediaItem = ExoMediaItem.fromUri(uri)
            .buildUpon()
            .setTag(currentMediaItem?.id)
            .setCustomCacheKey(cacheKey)
            .build()

        PlayerHolder.currentMediaId = currentMediaItem?.id
        PlayerHolder.currentEpisodeIndex = index
        PlayerHolder.currentStreamUrl = playUrl
        PlayerHolder.isOfflinePlayback = playUrl.startsWith("/") || playUrl.startsWith("file://")

        prepareStartTimeMs = System.currentTimeMillis()
        isStartupPerfLogged = false
        resolutionJob?.cancel()
        resolutionJob = viewModelScope.launch {
            StreamPreloadManager.cancelDetailsPrewarmAwait()
            StreamPreloadManager.cancelBingePrecacheAwait()
            exoPlayer?.apply {
                setMediaItem(mediaItem, startPositionMs)
                prepare()
                playWhenReady = true
            }
        }
    }

    fun skipIntro(seconds: Int = 90) {
        exoPlayer?.let {
            val duration = it.duration.coerceAtLeast(0L)
            if (duration <= 0L) return@let
            val skipMs = seconds * 1000L
            val currentPos = it.currentPosition.coerceAtLeast(0L)
            val target = (currentPos + skipMs).coerceAtMost(duration)
            it.seekTo(target)
            _uiState.update { state -> state.copy(currentPositionMs = target) }
        }
    }

    @OptIn(UnstableApi::class)
    fun selectAudioTrack(trackName: String) {
        val player = exoPlayer ?: return
        val selector = trackSelector ?: return

        val cachedTarget = audioTrackMap[trackName]
        if (cachedTarget != null) {
            val override = androidx.media3.common.TrackSelectionOverride(
                cachedTarget.mediaTrackGroup,
                listOf(cachedTarget.trackIndex)
            )
            val newPlayerParams = player.trackSelectionParameters.buildUpon()
                .setOverrideForType(override)
                .build()
            player.trackSelectionParameters = newPlayerParams
            selector.parameters = selector.buildUponParameters()
                .setOverrideForType(override)
                .build()

            _uiState.update {
                it.copy(
                    selectedAudioTrack = trackName,
                    showAudioDialog = false
                )
            }

            val mediaId = currentMediaItem?.id.orEmpty()
            com.streamhub.app.data.TrackPreferenceManager.saveAudioPreference(
                mediaId = mediaId,
                trackLabel = trackName,
                languageCode = cachedTarget.format.language
            )
            return
        }

        val tracks = player.currentTracks
        val generatedAudioNames = mutableListOf<String>()
        var groupIndex = -1
        var trackIndex = -1

        outer@ for ((gi, trackGroup) in tracks.groups.withIndex()) {
            if (trackGroup.type != androidx.media3.common.C.TRACK_TYPE_AUDIO) continue
            for (ti in 0 until trackGroup.length) {
                val format = trackGroup.getTrackFormat(ti)
                var label = getAudioTrackLabel(format, generatedAudioNames.size)
                if (generatedAudioNames.contains(label)) {
                    val parts = label.split(" ")
                    val langPart = parts.firstOrNull() ?: label
                    val restPart = if (parts.size > 1) " " + parts.drop(1).joinToString(" ") else ""
                    val dupCount = generatedAudioNames.count { it.startsWith(langPart) } + 1
                    label = "$langPart $dupCount$restPart"
                }
                generatedAudioNames.add(label)

                if (label == trackName || format.label == trackName || format.language == trackName || trackName == "Audio ${generatedAudioNames.size}") {
                    groupIndex = gi
                    trackIndex = ti
                    break@outer
                }
            }
        }

        if (groupIndex >= 0 && trackIndex >= 0) {
            val format = tracks.groups[groupIndex].getTrackFormat(trackIndex)
            val override = androidx.media3.common.TrackSelectionOverride(
                tracks.groups[groupIndex].mediaTrackGroup,
                listOf(trackIndex)
            )
            val newPlayerParams = player.trackSelectionParameters.buildUpon()
                .setOverrideForType(override)
                .build()
            player.trackSelectionParameters = newPlayerParams
            selector.parameters = selector.buildUponParameters()
                .setOverrideForType(override)
                .build()

            _uiState.update {
                it.copy(
                    selectedAudioTrack = trackName,
                    showAudioDialog = false
                )
            }

            // Persist audio track selection to disk
            val mediaId = currentMediaItem?.id.orEmpty()
            com.streamhub.app.data.TrackPreferenceManager.saveAudioPreference(
                mediaId = mediaId,
                trackLabel = trackName,
                languageCode = format.language
            )
        } else {
            // Tracks not ready or track match not found — dismiss dialog without desyncing UI state
            _uiState.update {
                it.copy(showAudioDialog = false)
            }
        }
    }

    @OptIn(UnstableApi::class)
    fun selectSubtitleTrack(trackName: String) {
        val player = exoPlayer ?: return
        val selector = trackSelector ?: return

        if (trackName.equals("Off", ignoreCase = true)) {
            val parameters = selector.buildUponParameters()
                .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, true)
                .clearOverridesOfType(androidx.media3.common.C.TRACK_TYPE_TEXT)
            selector.parameters = parameters.build()
            player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, true)
                .clearOverridesOfType(androidx.media3.common.C.TRACK_TYPE_TEXT)
                .build()

            _uiState.update {
                it.copy(
                    selectedSubtitleTrack = "Off",
                    showSubtitleDialog = false
                )
            }

            // Persist subtitle selection (Off) to disk
            val mediaId = currentMediaItem?.id.orEmpty()
            com.streamhub.app.data.TrackPreferenceManager.saveSubtitlePreference(
                mediaId = mediaId,
                trackLabel = "Off",
                languageCode = null
            )
            return
        }

        val cachedTarget = subtitleTrackMap[trackName]
        if (cachedTarget != null) {
            val override = androidx.media3.common.TrackSelectionOverride(
                cachedTarget.mediaTrackGroup,
                listOf(cachedTarget.trackIndex)
            )
            val parameters = selector.buildUponParameters()
                .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, false)
                .setOverrideForType(override)
            selector.parameters = parameters.build()
            player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, false)
                .setOverrideForType(override)
                .build()

            _uiState.update {
                it.copy(
                    selectedSubtitleTrack = trackName,
                    showSubtitleDialog = false
                )
            }

            // Persist subtitle selection to disk
            val mediaId = currentMediaItem?.id.orEmpty()
            com.streamhub.app.data.TrackPreferenceManager.saveSubtitlePreference(
                mediaId = mediaId,
                trackLabel = trackName,
                languageCode = cachedTarget.format.language
            )
            return
        }

        val tracks = player.currentTracks
        val generatedSubtitleNames = mutableListOf<String>()
        var groupIndex = -1
        var trackIndex = -1

        outer@ for ((gi, trackGroup) in tracks.groups.withIndex()) {
            if (trackGroup.type != androidx.media3.common.C.TRACK_TYPE_TEXT) continue
            for (ti in 0 until trackGroup.length) {
                val format = trackGroup.getTrackFormat(ti)
                var label = getSubtitleTrackLabel(format, generatedSubtitleNames.size + 1)
                if (generatedSubtitleNames.contains(label)) {
                    val parts = label.split(" ")
                    val langPart = parts.firstOrNull() ?: label
                    val restPart = if (parts.size > 1) " " + parts.drop(1).joinToString(" ") else ""
                    val dupCount = generatedSubtitleNames.count { it.startsWith(langPart) } + 1
                    label = "$langPart $dupCount$restPart"
                }
                generatedSubtitleNames.add(label)

                if (label == trackName || format.label == trackName || format.language == trackName ||
                    cleanTrackName(format.label, format.language, isSubtitle = true) == trackName) {
                    groupIndex = gi
                    trackIndex = ti
                    break@outer
                }
            }
        }

        if (groupIndex >= 0 && trackIndex >= 0) {
            val format = tracks.groups[groupIndex].getTrackFormat(trackIndex)
            val override = androidx.media3.common.TrackSelectionOverride(
                tracks.groups[groupIndex].mediaTrackGroup,
                listOf(trackIndex)
            )
            val parameters = selector.buildUponParameters()
                .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, false)
                .setOverrideForType(override)
            selector.parameters = parameters.build()
            player.trackSelectionParameters = player.trackSelectionParameters.buildUpon()
                .setTrackTypeDisabled(androidx.media3.common.C.TRACK_TYPE_TEXT, false)
                .setOverrideForType(override)
                .build()

            _uiState.update {
                it.copy(
                    selectedSubtitleTrack = trackName,
                    showSubtitleDialog = false
                )
            }

            // Persist subtitle selection to disk
            val mediaId = currentMediaItem?.id.orEmpty()
            com.streamhub.app.data.TrackPreferenceManager.saveSubtitlePreference(
                mediaId = mediaId,
                trackLabel = trackName,
                languageCode = format.language
            )
        } else {
            // Tracks not ready or match not found — dismiss dialog without desyncing UI state
            _uiState.update {
                it.copy(showSubtitleDialog = false)
            }
        }
    }

    @OptIn(UnstableApi::class)
    fun setSubtitleOffset(offsetMs: Long) {
        val clamped = offsetMs.coerceIn(-5000L, 5000L)  // Full ±5s stepper & slider range
        _uiState.update { it.copy(subtitleOffsetMs = clamped) }
    }

    fun adjustSubtitleOffset(deltaMs: Long) {
        setSubtitleOffset(_uiState.value.subtitleOffsetMs + deltaMs)
    }

    /**
     * Dynamically attaches an external subtitle file (.srt, .vtt, .ass) picked by user
     * to the active ExoPlayer MediaItem without restarting playback position.
     */
    fun addExternalSubtitle(uri: android.net.Uri, label: String = "External Subtitle") {
        val player = exoPlayer ?: return
        val currentItem = player.currentMediaItem ?: return

        val uriString = uri.toString().lowercase(java.util.Locale.ROOT)
        val mimeType = when {
            uriString.endsWith(".vtt") -> androidx.media3.common.MimeTypes.TEXT_VTT
            uriString.endsWith(".ssa") || uriString.endsWith(".ass") -> androidx.media3.common.MimeTypes.TEXT_SSA
            else -> androidx.media3.common.MimeTypes.APPLICATION_SUBRIP
        }
        val extCodecBadge = when {
            uriString.endsWith(".ass") || uriString.endsWith(".ssa") -> " [ASS]"
            uriString.endsWith(".vtt") -> " [VTT]"
            else -> " [SRT]"
        }
        val detectedLang = cleanTrackName(label.ifEmpty { uri.lastPathSegment }, null, isSubtitle = true)
        val cleanLabel = if (detectedLang.isNotBlank()) {
            "[Ext] $detectedLang$extCodecBadge"
        } else {
            "[Ext] ${label.ifEmpty { "Subtitle" }}$extCodecBadge"
        }

        val subtitleConfig = androidx.media3.common.MediaItem.SubtitleConfiguration.Builder(uri)
            .setMimeType(mimeType)
            .setLanguage("und")
            .setSelectionFlags(androidx.media3.common.C.SELECTION_FLAG_DEFAULT)
            .setLabel(cleanLabel)
            .build()

        val currentPosition = player.currentPosition
        val wasPlayWhenReady = player.playWhenReady
        val updatedMediaItem = currentItem.buildUpon()
            .setSubtitleConfigurations(listOf(subtitleConfig))
            .build()

        _uiState.update {
            it.copy(
                selectedSubtitleTrack = cleanLabel,
                availableSubtitleTracks = (it.availableSubtitleTracks + cleanLabel).distinct()
            )
        }
        currentMediaItem?.id?.takeIf { it.isNotBlank() }?.let { mId ->
            com.streamhub.app.data.TrackPreferenceManager.saveSubtitlePreference(mId, cleanLabel, "und")
        }
        player.setMediaItem(updatedMediaItem, currentPosition)
        player.prepare()
        player.playWhenReady = wasPlayWhenReady
    }

    /**
     * Dynamically merges an external audio file picked by user alongside the active video source.
     */
    fun addExternalAudio(uri: android.net.Uri) {
        val player = exoPlayer ?: return
        val currentItem = player.currentMediaItem ?: return
        val factory = mediaSourceFactory ?: return
        val ctx = appContext ?: return

        val videoSource = factory.createMediaSource(currentItem)
        val audioSource = androidx.media3.exoplayer.source.ProgressiveMediaSource.Factory(
            androidx.media3.datasource.DefaultDataSource.Factory(ctx),
            com.streamhub.app.player.extractor.SmartExtractorsFactory()
        ).createMediaSource(androidx.media3.common.MediaItem.Builder().setUri(uri).build())

        val mergedSource = androidx.media3.exoplayer.source.MergingMediaSource(true, videoSource, audioSource)
        val currentPosition = player.currentPosition
        val wasPlayWhenReady = player.playWhenReady

        player.setMediaSource(mergedSource, currentPosition)
        player.prepare()
        player.playWhenReady = wasPlayWhenReady
    }

    fun toggleAudioDialog() {
        _uiState.update { it.copy(showAudioDialog = !it.showAudioDialog, showSubtitleDialog = false) }
    }

    fun toggleSubtitleDialog() {
        _uiState.update { it.copy(showSubtitleDialog = !it.showSubtitleDialog, showAudioDialog = false) }
    }

    private fun isStreamLocal(url: String): Boolean =
        url.startsWith("/") || url.startsWith("file://") || url.startsWith("content://")

    private fun isBufferedToEnd(player: ExoPlayer): Boolean {
        val duration = player.duration.coerceAtLeast(0L)
        return duration > 10_000L && player.bufferedPosition.coerceAtLeast(0L) >= (duration - 3_000L)
    }

    private fun hasHealthyForwardBuffer(player: ExoPlayer, minAheadMs: Long = 3_000L): Boolean {
        val buffered = player.bufferedPosition.coerceAtLeast(0L)
        val current = player.currentPosition.coerceAtLeast(0L)
        return isBufferedToEnd(player) || (buffered - current).coerceAtLeast(0L) >= minAheadMs
    }

    /**
     * Silently refreshes stale HTTP keep-alive sockets after pause or backgrounding without
     * wiping ExoPlayer's active SampleQueue buffer. Only forces stream recovery when playback
     * genuinely cannot continue from its existing buffer (IDLE, error state, or stalled at 0s).
     */
    private fun recoverConnectionAfterIdleIfNeeded(
        player: ExoPlayer,
        assumeWantsPlay: Boolean,
        cancelInFlight: Boolean = false
    ) {
        if (isStreamLocal(_uiState.value.resolvedStreamUrl)) return
        if (!isBufferedToEnd(player)) {
            try {
                com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
            } catch (e: Exception) {
                Log.w("StreamPlayerViewModel", "Failed to evict streaming connection pool", e)
            }
        }
        val isEmptyStalled = !hasHealthyForwardBuffer(player, 1_000L) &&
            player.playbackState == Player.STATE_BUFFERING &&
            (bandwidthTracker?.timeSinceLastTransferMs ?: Long.MAX_VALUE) >= 4_000L
        val isBrokenOrIdle = player.playbackState == Player.STATE_IDLE || _uiState.value.playerErrorInfo != null
        if (isBrokenOrIdle || (assumeWantsPlay && isEmptyStalled)) {
            Log.i("StreamPlayerViewModel", "Recovering stalled/idle stream pipeline after pause (state=${player.playbackState}, error=${_uiState.value.playerErrorInfo != null})")
            if (cancelInFlight) {
                try {
                    com.streamhub.app.data.api.SharedHttpClient.streamingClient.dispatcher.cancelAll()
                    com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
                } catch (_: Exception) {}
            }
            val pos = pendingSeekTargetMs ?: player.currentPosition
            if (player.playbackState == Player.STATE_IDLE) {
                player.prepare()
            }
            player.seekTo(pos)
        }
    }

    fun togglePlayPause() {
        val player = exoPlayer ?: return
        if (player.playbackState == Player.STATE_ENDED) {
            resetAutoExit()
            player.seekTo(0L)
            player.play()
            return
        }
        if (player.playWhenReady) {
            lastPauseTimestampMs = System.currentTimeMillis()
            player.pause()
        } else {
            val pauseDurationMs = if (lastPauseTimestampMs > 0L) System.currentTimeMillis() - lastPauseTimestampMs else 0L
            lastPauseTimestampMs = 0L
            if (pauseDurationMs >= 10_000L) {
                Log.d("StreamPlayerViewModel", "Resuming after pause (${pauseDurationMs}ms); checking buffer & socket state...")
                recoverConnectionAfterIdleIfNeeded(player, assumeWantsPlay = true, cancelInFlight = false)
            }
            player.play()
        }
    }

    fun pause() {
        val player = exoPlayer ?: return
        if (player.playWhenReady) {
            lastPauseTimestampMs = System.currentTimeMillis()
            player.pause()
        }
    }

    fun onAppBackgrounded(isInPip: Boolean = false) {
        lastBackgroundTimestampMs = System.currentTimeMillis()
        Log.i("StreamPlayerViewModel", "App backgrounded at $lastBackgroundTimestampMs (isInPip=$isInPip)")
        StreamPreloadManager.cancelDetailsPrewarm()
        StreamPreloadManager.cancelBingePrecache()
        nextEpisodePreloadJob?.cancel()
        nextEpisodePreloadJob = null
        if (!isInPip && !_uiState.value.isBackgroundAudioEnabled) {
            pause()
        }
    }

    fun onAppForegrounded() {
        val now = System.currentTimeMillis()
        val elapsedMs = if (lastBackgroundTimestampMs > 0L) now - lastBackgroundTimestampMs else 0L
        lastBackgroundTimestampMs = 0L
        Log.i("StreamPlayerViewModel", "App foregrounded after ${elapsedMs}ms in background")

        stallAccumulatorMs = 0L // Reset stall accumulator to prevent false watchdog trigger upon returning

        val url = _uiState.value.resolvedStreamUrl
        if (elapsedMs >= 3000L && exoPlayer != null && url.isNotBlank() && !isStreamLocal(url)) {
            refreshStreamConnection()
        }
    }

    fun refreshStreamConnection() {
        val player = exoPlayer ?: return
        recoverConnectionAfterIdleIfNeeded(
            player = player,
            assumeWantsPlay = player.playWhenReady,
            cancelInFlight = true
        )
    }

    fun seekTo(positionMs: Long) {
        resetAutoExit()
        debouncedSeekJob?.cancel()
        debouncedSeekJob = null
        stallAccumulatorMs = 0L
        val player = exoPlayer ?: return
        val duration = player.duration.coerceAtLeast(0L)
        val target = if (duration > 0L) positionMs.coerceIn(0L, duration) else positionMs.coerceAtLeast(0L)
        Log.i("StreamPlayerViewModel", "seekTo: requested $positionMs ms -> target $target ms (duration: $duration ms)")
        pendingSeekTargetMs = target
        player.seekTo(target)
        _playbackProgress.value = _playbackProgress.value.copy(
            currentPositionMs = target,
            bufferedPositionMs = player.bufferedPosition.coerceAtLeast(target)
        )
        _uiState.update {
            it.copy(
                currentPositionMs = target,
                bufferedPositionMs = player.bufferedPosition.coerceAtLeast(target),
                isSeeking = true
            )
        }

        // FIX: Safety timeout — if ExoPlayer doesn't fire onPositionDiscontinuity within 12s
        // (e.g. broken source, network stall), clear pendingSeekTargetMs so future seeks
        // compute from the actual player position instead of a stale target.
        // 12s accommodates remote range queries over cellular/edge networks without premature snapping.
        pendingSeekTimeoutJob?.cancel()
        pendingSeekTimeoutJob = viewModelScope.launch {
            delay(12_000L)
            if (pendingSeekTargetMs != null) {
                Log.w("StreamPlayerViewModel", "Seek timeout — clearing stale pendingSeekTargetMs=$pendingSeekTargetMs")
                pendingSeekTargetMs = null
                _uiState.update { it.copy(isSeeking = false) }
            }
        }
    }

    /**
     * Immediately renders the target position preview (seekbar thumb, time label)
     * and locks pendingSeekTargetMs so the background telemetry loop does not jump back.
     */
    fun previewSeek(positionMs: Long) {
        val player = exoPlayer ?: return
        val duration = player.duration.coerceAtLeast(0L)
        val target = if (duration > 0L) positionMs.coerceIn(0L, duration) else positionMs.coerceAtLeast(0L)
        pendingSeekTargetMs = target
        _playbackProgress.value = _playbackProgress.value.copy(
            currentPositionMs = target,
            bufferedPositionMs = player.bufferedPosition.coerceAtLeast(target)
        )
        _uiState.update {
            it.copy(
                currentPositionMs = target,
                bufferedPositionMs = player.bufferedPosition.coerceAtLeast(target),
                isSeeking = true
            )
        }
    }

    /**
     * Fluid Rapid Seeking Engine:
     * Immediately renders the target position preview for 0ms UI responsiveness,
     * but debounces the actual heavy hardware seekTo(targetMs) on ExoPlayer by debounceMs.
     * Prevents decoder flushes, network socket aborts, and buffer drops during continuous double-tapping.
     */
    fun seekDebounced(targetMs: Long, debounceMs: Long = 400L) {
        previewSeek(targetMs)
        debouncedSeekJob?.cancel()
        debouncedSeekJob = viewModelScope.launch {
            delay(debounceMs)
            debouncedSeekJob = null
            seekTo(targetMs)
        }
    }

    fun cancelDebouncedSeek() {
        debouncedSeekJob?.cancel()
        debouncedSeekJob = null
        _uiState.update { it.copy(isSeeking = false) }
    }

    fun seekForward(offsetMs: Long = 10000L) {
        val player = exoPlayer ?: return
        val duration = player.duration.coerceAtLeast(0L)
        // FIX: Use the ACTUAL current player position, not the stale currentPositionMs.
        // pendingSeekTargetMs is only set during an in-flight seek — if it's null, the
        // previous seek completed, so use the real player position.
        val current = pendingSeekTargetMs ?: player.currentPosition.coerceAtLeast(0L)
        val target = if (duration > 0L) (current + offsetMs).coerceAtMost(duration) else current + offsetMs
        Log.i("StreamPlayerViewModel", "seekForward: from $current + $offsetMs -> $target (pending=$pendingSeekTargetMs)")
        seekDebounced(target, 350L)
    }

    fun seekBackward(offsetMs: Long = 10000L) {
        val player = exoPlayer ?: return
        // FIX: Same as seekForward — use actual player position.
        val current = pendingSeekTargetMs ?: player.currentPosition.coerceAtLeast(0L)
        val target = (current - offsetMs).coerceAtLeast(0L)
        Log.i("StreamPlayerViewModel", "seekBackward: from $current - $offsetMs -> $target (pending=$pendingSeekTargetMs)")
        seekDebounced(target, 350L)
    }

    fun setPlaybackSpeed(speed: Float, pitchCorrection: Boolean = _uiState.value.pitchCorrection) {
        val clamped = speed.coerceIn(0.25f, 4.0f)
        val pitch = if (pitchCorrection) 1.0f else clamped
        exoPlayer?.playbackParameters = androidx.media3.common.PlaybackParameters(clamped, pitch)
        _uiState.update { it.copy(playbackSpeed = clamped, pitchCorrection = pitchCorrection) }
    }

    fun cycleAspectRatio() {
        val nextMode = when (_uiState.value.aspectRatioMode) {
            AspectRatioMode.FIT -> AspectRatioMode.CROP
            AspectRatioMode.CROP -> AspectRatioMode.STRETCH
            AspectRatioMode.STRETCH -> AspectRatioMode.FILL
            AspectRatioMode.FILL -> AspectRatioMode.FIT
        }
        _uiState.update { it.copy(aspectRatioMode = nextMode) }
    }

    fun setBackgroundAudio(enabled: Boolean, context: Context? = null) {
        _uiState.update { it.copy(isBackgroundAudioEnabled = enabled) }
        PlayerHolder.isBackgroundAudioActive = enabled
        val ctx = context ?: appContext
        if (ctx != null) {
            val intent = Intent(ctx, StreamMediaService::class.java)
            if (enabled) {
                PlayerHolder.setPlayer(exoPlayer)
                try {
                    androidx.core.content.ContextCompat.startForegroundService(ctx, intent)
                } catch (e: Exception) {
                    Log.e("StreamPlayerViewModel", "Failed to start StreamMediaService", e)
                }
            } else {
                try {
                    ctx.stopService(intent)
                } catch (e: Exception) {
                    Log.e("StreamPlayerViewModel", "Failed to stop StreamMediaService", e)
                }
            }
        }
    }

    fun toggleLock() {
        _uiState.update { state ->
            val nextLocked = !state.isLocked
            state.copy(
                isLocked = nextLocked,
                isControlsVisible = if (!nextLocked) true else state.isControlsVisible
            )
        }
    }

    fun setSleepTimer(minutes: Int) {
        sleepTimerJob?.cancel()
        if (minutes <= 0) {
            _uiState.update { it.copy(sleepTimerMinutesRemaining = null) }
            return
        }
        _uiState.update { it.copy(sleepTimerMinutesRemaining = minutes) }
        sleepTimerJob = viewModelScope.launch {
            var remaining = minutes
            while (remaining > 0 && isActive) {
                delay(60_000L)
                remaining--
                _uiState.update { it.copy(sleepTimerMinutesRemaining = if (remaining > 0) remaining else null) }
            }
            exoPlayer?.pause()
            _uiState.update { it.copy(sleepTimerMinutesRemaining = null) }
        }
    }

    fun setVolumeBoost(percent: Int) {
        val clamped = percent.coerceIn(0, 100)
        volumeBoostManager.setBoostPercent(clamped)
        _uiState.update { it.copy(volumeBoostPercent = clamped) }
    }

    fun setAudioDelayMs(delayMs: Long) {
        audioDelayProcessor.setDelayMs(delayMs)
    }

    fun setAudioProfile(profile: com.streamhub.app.data.AudioProfile) {
        volumeBoostManager.setAudioProfile(profile)
        _uiState.update { it.copy(audioProfile = profile) }
        com.streamhub.app.data.PlayerSettingsManager.updateAudioProfile(profile)
    }

    fun toggleEpisodeDrawer() {
        _uiState.update { it.copy(showEpisodeDrawer = !it.showEpisodeDrawer) }
    }

    fun toggleControlsVisibility() {
        if (!_uiState.value.isLocked) {
            _uiState.update { it.copy(isControlsVisible = !it.isControlsVisible) }
        }
    }

    private fun startPositionTracker() {
        var lastProgressSaveMs = 0L
        var watchTimeAccumulatorMs = 0L
        stallAccumulatorMs = 0L
        positionTrackerJob?.cancel()
        positionTrackerJob = viewModelScope.launch {
            while (isActive) {
                exoPlayer?.let { player ->
                    val playerPos = player.currentPosition.coerceAtLeast(0L)
                    val totalDuration = player.duration.coerceAtLeast(0L)
                    val buffered = player.bufferedPosition.coerceAtLeast(0L)
                    val isBuffering = player.playbackState == Player.STATE_BUFFERING

                    val currentPos = pendingSeekTargetMs ?: playerPos

                    val effectiveBuffered = buffered
                    val bufferHealthSec = ((effectiveBuffered - currentPos).coerceAtLeast(0L) / 1000L)

                    // Estimate real network throughput from TransferListener byte window
                    val speedKbps = bandwidthTracker?.sampleSpeedKBps() ?: 0L

                    val effectiveDur = when {
                        totalDuration > 0L -> totalDuration
                        _uiState.value.durationMs > 0L -> _uiState.value.durationMs
                        _playbackProgress.value.durationMs > 0L -> _playbackProgress.value.durationMs
                        else -> 0L
                    }

                    _playbackProgress.value = PlaybackProgress(
                        currentPositionMs = currentPos,
                        durationMs = effectiveDur,
                        bufferedPositionMs = effectiveBuffered,
                        bufferHealthSeconds = bufferHealthSec,
                        networkSpeedKbps = speedKbps
                    )

                    // Only update _uiState if buffering state actually changed to avoid 200ms recomposition storms
                    if (_uiState.value.isBuffering != isBuffering) {
                        _uiState.update { it.copy(isBuffering = isBuffering) }
                    }



                    // Active Stream Stall Watchdog:
                    // Guard: Offline local files (downloads, storage files) are not network streams.
                    // StreamBandwidthTracker has 0 throughput for disk files, and buffer health
                    // naturally drops to 0 at the end of the video. Skip all stall watchdogs for local media.
                    val resolvedUrl = _uiState.value.resolvedStreamUrl
                    val isLocalStream = resolvedUrl.startsWith("/") ||
                        resolvedUrl.startsWith("file://") ||
                        resolvedUrl.startsWith("content://")

                    if (isLocalStream) {
                        stallAccumulatorMs = 0L
                    } else {
                        // Detects if the player is buffering with 0s buffer while trying to play (playWhenReady == true).
                        // Startup grace: 25s before first frame renders, 15s after first frame renders.
                        val timeSincePrepare = if (prepareStartTimeMs > 0L) System.currentTimeMillis() - prepareStartTimeMs else Long.MAX_VALUE
                        val isFirstFrameDone = _uiState.value.isFirstFrameRendered
                        val isPastStartupGrace = if (isFirstFrameDone) timeSincePrepare >= 15_000L else timeSincePrepare >= 25_000L
                        val timeSinceLastByteMs = bandwidthTracker?.timeSinceLastTransferMs ?: Long.MAX_VALUE

                        // When stalled at 0s buffer, a slow trickle (< 250 KB/s) cannot unfreeze a 1080p movie (~450 KB/s).
                        val isActivelyTransferring = (speedKbps >= 250L && timeSinceLastByteMs < 2_500L) ||
                            (timeSinceLastByteMs < 4_000L && bufferHealthSec > 0L)
                        val isNearEnd = totalDuration > 10_000L && currentPos >= totalDuration - 2_000L
                        val isStalledAtZeroBuffer = isBuffering && bufferHealthSec == 0L && player.playWhenReady &&
                            !isActivelyTransferring && !isNearEnd &&
                            pendingSeekTargetMs == null && !_uiState.value.isReconnecting && isPastStartupGrace

                        if (isStalledAtZeroBuffer) {
                            stallAccumulatorMs += 200L
                            // 4.0s threshold: fast recovery from frozen 0s buffer without interrupting active playback
                            if (stallAccumulatorMs >= 4_000L) {
                                stallAccumulatorMs = 0L
                                Log.w("StreamPlayerViewModel", "Stall watchdog triggered: 0s buffer starved for 4.0s (speed: ${speedKbps} KB/s, last byte: ${timeSinceLastByteMs}ms ago). Reconnecting...")
                                handleStreamStall(playerPos)
                            }
                        } else if (!isBuffering || bufferHealthSec > 0L || isActivelyTransferring) {
                            stallAccumulatorMs = 0L
                        }
                    }

                    // Natural playback completion backup: only when playback is intended (playWhenReady == true)
                    val isNearEof = player.playWhenReady && totalDuration > 10_000L && (
                        playerPos >= (totalDuration - 400L) ||
                        (playerPos >= (totalDuration - 1500L) && (!player.isPlaying || isBuffering))
                    )
                    if (isNearEof && pendingSeekTargetMs == null && !_uiState.value.isSeeking &&
                        !_uiState.value.shouldAutoExit && player.playbackState != Player.STATE_ENDED) {
                        Log.i("StreamPlayerViewModel", "Position tracker reached EOF ($playerPos ms / $totalDuration ms, state=${player.playbackState}). Triggering completion.")
                        handlePlaybackEnded()
                    }

                    // Keep bufferSec for bandwidth protection below, but do not constrain video track sizes
                    val bufferSec = (buffered - currentPos) / 1000L

                    if (player.isPlaying) {
                        val remainingMs = totalDuration - currentPos

                        // Bandwidth Protection: If active episode buffer is thin, prioritize current playback
                        if (bufferSec < 20L && nextEpisodePreloadJob?.isActive == true) {
                            StreamPreloadManager.cancelBingePrecache(resetCompleted = false)
                            nextEpisodePreloadJob = null
                        }

                        // Intelligent Binge Pre-Caching for Episode N+1:
                        // Bandwidth Priority: Running video has 100% network exclusivity until closing phase.
                        // Pre-caching ONLY triggers when:
                        // 1. Current episode is 100% fully cached on disk (ExoPlayer idle, network free), OR
                        // 2. Playback reaches closing stretch (progress >= 65% OR remaining <= 8m with progress >= 55%)
                        //    AND active forward buffer is healthy (>= 30s) so current playback is NEVER starved.
                        val progressFraction = if (totalDuration > 0L) currentPos.toFloat() / totalDuration.toFloat() else 0f
                        val isFullyBuffered = totalDuration > 10_000L && buffered >= (totalDuration - 3_000L)
                        val isInClosingPhase = (progressFraction >= 0.65f || (remainingMs in 1..480_000L && progressFraction >= 0.55f))
                        val isEligibleForNextEpPrecache = isFullyBuffered || (isInClosingPhase && bufferSec >= 30L)

                        val isPrecacheFinished = StreamPreloadManager.bingePrecacheStatus.value.isCompleted
                        val isPrecacheRunning = nextEpisodePreloadJob?.isActive == true

                        if (totalDuration > 30_000L && isEligibleForNextEpPrecache &&
                            !isPrecacheRunning && !isPrecacheFinished &&
                            com.streamhub.app.data.PlayerSettingsManager.settingsFlow.value.bingePrecacheEnabled) {
                            val nextIdx = _uiState.value.currentEpisodeIndex + 1
                            if (nextIdx in episodesList.indices) {
                                val nextEp = episodesList[nextIdx]
                                val nextUrl = nextEp.streamUrl.ifEmpty { nextEp.mirrorStreamUrl }
                                if (nextUrl.isNotBlank()) {
                                    appContext?.let { ctx ->
                                        Log.i("StreamPlayerViewModel", "Active playback healthy ($bufferSec s ahead). Enqueuing binge pre-cache for: ${nextEp.title}")
                                        val job = StreamPreloadManager.precacheNextEpisode(
                                            context = ctx,
                                            rawNextUrl = nextUrl,
                                            episodeTitle = nextEp.title,
                                            targetBytes = StreamPreloadManager.BINGE_PRECACHE_BYTES,
                                            scope = viewModelScope
                                        )
                                        job.invokeOnCompletion { cause ->
                                            if (cause != null && cause !is kotlinx.coroutines.CancellationException) {
                                                Log.w("StreamPlayerViewModel", "Binge pre-cache failed: ${cause.message}")
                                                nextEpisodePreloadJob = null
                                            }
                                        }
                                        nextEpisodePreloadJob = job
                                    }
                                }
                            }
                        }

                        watchTimeAccumulatorMs += 200L
                        if (watchTimeAccumulatorMs >= 1000L) {
                            com.streamhub.app.data.UserStatsManager.addWatchTimeMillis(
                                watchTimeAccumulatorMs,
                                currentMediaItem?.category ?: "ANIME"
                            )
                            watchTimeAccumulatorMs = 0L
                        }

                        val now = System.currentTimeMillis()
                        if (now - lastProgressSaveMs >= 5_000L) {
                            currentMediaItem?.let { media ->
                                val isSeries = media.type.equals("SERIES", ignoreCase = true) ||
                                              media.category.equals("Anime", ignoreCase = true) ||
                                              media.category.equals("Web Series", ignoreCase = true) ||
                                              media.category.equals("Series", ignoreCase = true)
                                val isMovie = !isSeries && (
                                              media.type.equals("MOVIE", ignoreCase = true) ||
                                              media.category.equals("Movie", ignoreCase = true) ||
                                              media.category.equals("Movies", ignoreCase = true) ||
                                              media.relationType.equals("Movie", ignoreCase = true) ||
                                              episodesList.size <= 1
                                )
                                val epIdx = _uiState.value.currentEpisodeIndex
                                val ep = episodesList.getOrNull(epIdx)
                                val effectiveDur = if (totalDuration > 0L) totalDuration else _uiState.value.durationMs

                                val totalEpCount = media.totalEpisodes.filter { it.isDigit() }.toIntOrNull()
                                    ?: (if (isSeries) 0 else episodesList.size)
                                val isLastEp = if (isMovie) {
                                    true
                                } else if (totalEpCount > 0) {
                                    epIdx >= (totalEpCount - 1) || (ep?.episodeNumber ?: (epIdx + 1)) >= totalEpCount
                                } else {
                                    episodesList.size > 1 && epIdx >= (episodesList.size - 1)
                                }

                                viewModelScope.launch(Dispatchers.IO) {
                                    WatchHistoryManager.saveProgress(
                                        mediaId = media.id,
                                        episodeNumber = if (isMovie) 0 else epIdx,
                                        positionMs = currentPos,
                                        durationMs = effectiveDur,
                                        title = media.title,
                                        posterUrl = media.posterUrl,
                                        backdropUrl = media.bannerUrl,
                                        mediaType = if (isMovie) "Movie" else media.category,
                                        episodeTitle = if (isMovie) "" else (ep?.title ?: ""),
                                        seasonNumber = if (isMovie) 0 else (ep?.seasonNumber ?: 1),
                                        isLastEpisode = isLastEp
                                    )
                                }
                            }
                            lastProgressSaveMs = now
                        }
                    }
                }
                delay(200L)
            }
        }
    }

    private var autoRetryCount: Int = 0
    private var autoRetryJob: Job? = null
    private var reconnectWatchdogJob: Job? = null

    /** Hard cap for automatic reconnect attempts before the error overlay is shown. */
    private val maxAutoRetries: Int = 3

    /**
     * Seamless stream reload preserving exact playback timestamp with a fresh HTTP Range request.
     * Bypasses slow URL re-resolution and guarantees stale sockets are purged.
     */
    private fun reloadStreamAtPosition(savedPositionMs: Long, customUrl: String? = null) {
        debouncedSeekJob?.cancel()
        debouncedSeekJob = null
        val snapshot = _uiState.value
        val urlToUse = (customUrl ?: snapshot.resolvedStreamUrl).trim()
        if (urlToUse.isBlank()) return

        // Capture play intent before pausing/clearing items so background reconnects preserve paused state
        val preservePlayWhenReady = exoPlayer?.playWhenReady ?: snapshot.isPlaying

        exoPlayer?.apply {
            pause()
            clearMediaItems()
        }
        try {
            com.streamhub.app.data.api.SharedHttpClient.streamingClient.dispatcher.cancelAll()
            com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
        } catch (_: Exception) {}
        bandwidthTracker?.reset()

        val uri = if (urlToUse.startsWith("/")) android.net.Uri.fromFile(java.io.File(urlToUse)) else android.net.Uri.parse(urlToUse)
        com.streamhub.app.player.extractor.SmartMatroskaExtractor.activeStreamUri = uri
        val cacheKey = StreamDataSourceFactory.sanitizeCacheKey(uri)
        val mediaItem = ExoMediaItem.fromUri(uri)
            .buildUpon()
            .setTag(currentMediaItem?.id)
            .setCustomCacheKey(cacheKey)
            .build()

        prepareStartTimeMs = System.currentTimeMillis()
        isStartupPerfLogged = false

        exoPlayer?.apply {
            setMediaItem(mediaItem, savedPositionMs)
            prepare()
            playWhenReady = preservePlayWhenReady
        }
    }

    private fun handleStreamStall(stalledPositionMs: Long) {
        val snapshot = _uiState.value
        val isLocal = snapshot.resolvedStreamUrl.startsWith("/") ||
            snapshot.resolvedStreamUrl.startsWith("file://") ||
            snapshot.resolvedStreamUrl.startsWith("content://")
        if (isLocal) {
            // Local disk stream: not a network stall
            return
        }

        if (!NetworkMonitor.isOnline.value) {
            Log.w("StreamPlayerViewModel", "Stream stall watchdog detected network loss at ${stalledPositionMs}ms. Waiting for network restoration...")
            _uiState.update {
                it.copy(
                    isBuffering = true,
                    isPlaying = false,
                    isReconnecting = true,
                    reconnectAttempt = 1,
                    playerError = null,
                    playerErrorInfo = PlayerErrorInfo(
                        PlayerErrorType.NETWORK,
                        "Offline — Waiting for network connection...",
                        canRetry = true
                    )
                )
            }
            return
        }

        if (autoRetryCount < maxAutoRetries) {
            autoRetryCount++
            Log.w(
                "StreamPlayerViewModel",
                "Stream stall watchdog triggered at ${stalledPositionMs}ms. Auto-reconnecting attempt #$autoRetryCount/$maxAutoRetries..."
            )
            // CRITICAL: Always evict OkHttp connection pool on ANY stall (including attempt 1).
            // A stalled or throttled proxy socket is poisoned/choked. Re-using it from the pool causes
            // a guaranteed second stall. Evicting forces a fresh TCP handshake, immediately restoring 1-2 MB/s line speed.
            try {
                com.streamhub.app.data.api.SharedHttpClient.streamingClient.dispatcher.cancelAll()
                com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
            } catch (e: Exception) {
                Log.w("StreamPlayerViewModel", "Failed to cancel and evict streaming connection pool on stall", e)
            }
            StreamPreloadManager.cancelDetailsPrewarm()
            StreamPreloadManager.cancelBingePrecache()
            nextEpisodePreloadJob?.cancel()
            nextEpisodePreloadJob = null

            _uiState.update {
                it.copy(
                    isBuffering = true,
                    isPlaying = false,
                    isReconnecting = true,
                    reconnectAttempt = autoRetryCount.coerceIn(1, maxAutoRetries),
                    playerError = null,
                    playerErrorInfo = null
                )
            }
            scheduleAutoReconnect(stalledPositionMs, serverDown = false)
        } else {
            Log.e("StreamPlayerViewModel", "Stream stall watchdog exhausted $maxAutoRetries attempts at ${stalledPositionMs}ms")
            autoRetryJob?.cancel()
            autoRetryJob = null
            reconnectWatchdogJob?.cancel()
            reconnectWatchdogJob = null
            val errorMsg = "Stream connection stalled. The server may be busy or your connection was interrupted."
            val errorInfo = PlayerErrorInfo(
                type = PlayerErrorType.NETWORK,
                message = errorMsg,
                canRetry = true
            )
            _uiState.update {
                it.copy(
                    isBuffering = false,
                    isPlaying = false,
                    isReconnecting = false,
                    reconnectAttempt = 0,
                    playerError = errorMsg,
                    playerErrorInfo = errorInfo
                )
            }
        }
    }

    private fun scheduleAutoReconnect(savedPositionMs: Long, serverDown: Boolean = false) {
        autoRetryJob?.cancel()
        reconnectWatchdogJob?.cancel()
        if (!NetworkMonitor.isOnline.value) {
            Log.i("StreamPlayerViewModel", "Network offline; suspending auto-reconnect until connection returns.")
            _uiState.update {
                it.copy(
                    isBuffering = true,
                    isPlaying = false,
                    isReconnecting = true,
                    reconnectAttempt = 1,
                    playerError = null,
                    playerErrorInfo = PlayerErrorInfo(
                        PlayerErrorType.NETWORK,
                        "Offline — Waiting for network connection...",
                        canRetry = true
                    )
                )
            }
            return
        }
        val backoffMs = when {
            // Server is returning 5xx — give the backend room to recover instead of
            // re-firing into a single-worker process every second.
            serverDown -> when (autoRetryCount) { 1 -> 2_000L; 2 -> 5_000L; else -> 9_000L }
            else -> when (autoRetryCount) { 1 -> 350L; 2 -> 1_000L; else -> 2_500L }
        }
        Log.i(
            "StreamPlayerViewModel",
            "Scheduling smart auto-reconnect #$autoRetryCount/$maxAutoRetries in ${backoffMs}ms " +
                "at position ${savedPositionMs}ms (serverDown=$serverDown)"
        )

        autoRetryJob = viewModelScope.launch {
            delay(backoffMs)
            val snapshot = _uiState.value
            val ep = episodesList.getOrNull(snapshot.currentEpisodeIndex)

            _uiState.update { it.copy(isBuffering = true, playerError = null, playerErrorInfo = null) }

            // Ensure stale/hung TCP sockets are cancelled and evicted on every reconnect
            try {
                com.streamhub.app.data.api.SharedHttpClient.streamingClient.dispatcher.cancelAll()
                com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
            } catch (_: Exception) {}

            var targetUrl: String? = null
            // Failover: switch to alternative mirror or Serv00 origin on genuine 5xx outage or repeated failures
            if ((serverDown || autoRetryCount >= 2) && ep != null) {
                val currentUrl = snapshot.resolvedStreamUrl
                if (serverDown && currentUrl.contains("workers.dev", ignoreCase = true)) {
                    val serv00Url = StreamBackendConfig.migrateUrl(currentUrl, StreamBackendConfig.SERV00_ORIGIN_HOST)
                    if (serv00Url != currentUrl) {
                        Log.i("StreamPlayerViewModel", "Cloudflare 5xx outage detected — failing over directly to Serv00 origin: $serv00Url")
                        targetUrl = serv00Url
                        _uiState.update { it.copy(resolvedStreamUrl = serv00Url) }
                    }
                } else {
                    val mirrorUrl = StreamLinkResolver.sanitizePlayableUrl(ep.mirrorStreamUrl)
                    if (mirrorUrl.isNotBlank() && mirrorUrl.startsWith("http") && mirrorUrl != currentUrl) {
                        Log.i("StreamPlayerViewModel", "Auto-reconnecting using failover mirror URL: $mirrorUrl")
                        targetUrl = mirrorUrl
                        _uiState.update { it.copy(resolvedStreamUrl = mirrorUrl) }
                    }
                }
            }

            // Cleanly reload stream from exact saved position with fresh HTTP Range request
            Log.i("StreamPlayerViewModel", "Re-establishing clean stream pipeline at ${savedPositionMs}ms (attempt #$autoRetryCount)")
            reloadStreamAtPosition(savedPositionMs, targetUrl)

            // Reconnect escalation watchdog: If playback does not transition to STATE_READY or acquire forward buffer within 8.5s,
            // automatically force escalation to the next attempt (or fail gracefully).
            // This prevents EVER getting stuck on "Reconnecting stream... (1/3)"!
            reconnectWatchdogJob?.cancel()
            reconnectWatchdogJob = viewModelScope.launch {
                delay(8_500L)
                val currentSnapshot = _uiState.value
                val isPlayingNow = exoPlayer?.isPlaying == true
                val hasForwardBuffer = ((exoPlayer?.bufferedPosition ?: 0L) - (exoPlayer?.currentPosition ?: 0L)) > 1500L
                val isActivelyTransferring = (bandwidthTracker?.currentSpeedKBps ?: 0L) >= 15L &&
                    (bandwidthTracker?.timeSinceLastTransferMs ?: Long.MAX_VALUE) < 3_500L
                if (currentSnapshot.isReconnecting && !isPlayingNow && !hasForwardBuffer && !isActivelyTransferring) {
                    Log.w("StreamPlayerViewModel", "Reconnect attempt #$autoRetryCount timed out after 8.5s without resuming playback. Escalating...")
                    handleStreamStall(savedPositionMs)
                }
            }
        }
    }

    /**
     * Reset retry counter on successful playback start — call from onPlaybackStateChanged STATE_READY
     */
    private fun resetRetryCounter() {
        val hadReconnected = _uiState.value.isReconnecting
        autoRetryCount = 0
        autoRetryJob?.cancel()
        autoRetryJob = null
        reconnectWatchdogJob?.cancel()
        reconnectWatchdogJob = null
        _uiState.update {
            it.copy(
                isReconnecting = false,
                reconnectAttempt = 0,
                playerError = null,
                playerErrorInfo = null,
                streamRestoredToast = hadReconnected
            )
        }
    }

    fun clearStreamRestoredToast() {
        _uiState.update { it.copy(streamRestoredToast = false) }
    }

    fun restartFromBeginning() {
        _uiState.update {
            it.copy(showResumePrompt = false, pendingResumePositionMs = 0L, currentPositionMs = 0L)
        }
        debouncedSeekJob?.cancel()
        debouncedSeekJob = null
        stallAccumulatorMs = 0L
        autoRetryJob?.cancel()
        autoRetryJob = null
        seekTo(0L)
    }

    fun dismissResume() {
        // Non-intrusive dismiss: do NOT seek to 0s.
        // Playback seamlessly continues from the current auto-resumed position.
        _uiState.update {
            it.copy(showResumePrompt = false, pendingResumePositionMs = 0L)
        }
    }

    fun releasePlayer() {
        // FIX: If background audio is enabled, DON'T release the player — hand it off to
        // StreamMediaService for background playback. The service owns the player lifecycle
        // until the user stops it from the notification.
        PlayerHolder.hasActiveUiClient = false
        if (_uiState.value.isBackgroundAudioEnabled && exoPlayer != null) {
            Log.i("StreamPlayerViewModel", "Background audio enabled — keeping player alive for service")
            playerListener?.let { exoPlayer?.removeListener(it) }
            playerListener = null
            // Transfer cache reader ownership to StreamMediaService and clear ViewModel lambdas to avoid retaining this ViewModel
            PlayerHolder.ownsCacheReaderLock = hasAcquiredReader
            hasAcquiredReader = false
            PlayerHolder.onPlayNextAction = null
            PlayerHolder.onPlayPrevAction = null
            autoRetryJob?.cancel()
            autoRetryJob = null
            reconnectWatchdogJob?.cancel()
            reconnectWatchdogJob = null
            autoRetryCount = 0
            positionTrackerJob?.cancel()
            positionTrackerJob = null
            resolutionJob?.cancel()
            resolutionJob = null
            StreamPreloadManager.cancelBingePrecache()
            nextEpisodePreloadJob?.cancel()
            nextEpisodePreloadJob = null
            sleepTimerJob?.cancel()
            sleepTimerJob = null
            debouncedSeekJob?.cancel()
            debouncedSeekJob = null
            pendingSeekTimeoutJob?.cancel()
            pendingSeekTimeoutJob = null
            pendingSeekTargetMs = null
            return
        }

        autoRetryJob?.cancel()
        autoRetryJob = null
        reconnectWatchdogJob?.cancel()
        reconnectWatchdogJob = null
        autoRetryCount = 0  // FIX: Reset retry budget for next playback session
        positionTrackerJob?.cancel()
        positionTrackerJob = null
        resolutionJob?.cancel()
        resolutionJob = null
        StreamPreloadManager.cancelDetailsPrewarm()
        StreamPreloadManager.cancelBingePrecache()
        nextEpisodePreloadJob?.cancel()
        nextEpisodePreloadJob = null
        sleepTimerJob?.cancel()
        sleepTimerJob = null
        debouncedSeekJob?.cancel()
        debouncedSeekJob = null
        pendingSeekTimeoutJob?.cancel()
        pendingSeekTimeoutJob = null

        exoPlayer?.let { player ->
            playerListener?.let { player.removeListener(it) }
            currentMediaItem?.let { media ->
                val isSeries = media.type.equals("SERIES", ignoreCase = true) ||
                              media.category.equals("Anime", ignoreCase = true) ||
                              media.category.equals("Web Series", ignoreCase = true) ||
                              media.category.equals("Series", ignoreCase = true)
                val isMovie = !isSeries && (
                              media.type.equals("MOVIE", ignoreCase = true) ||
                              media.category.equals("Movie", ignoreCase = true) ||
                              media.category.equals("Movies", ignoreCase = true) ||
                              media.relationType.equals("Movie", ignoreCase = true) ||
                              episodesList.size <= 1
                )
                val epIdx = _uiState.value.currentEpisodeIndex
                val ep = episodesList.getOrNull(epIdx)
                val effectiveDur = if (player.duration > 0L) player.duration else _uiState.value.durationMs

                val totalEpCount = media.totalEpisodes.filter { it.isDigit() }.toIntOrNull()
                    ?: (if (isSeries) 0 else episodesList.size)
                val isLastEp = if (isMovie) {
                    true
                } else if (totalEpCount > 0) {
                    epIdx >= (totalEpCount - 1) || (ep?.episodeNumber ?: (epIdx + 1)) >= totalEpCount
                } else {
                    episodesList.size > 1 && epIdx >= (episodesList.size - 1)
                }

                val capturedPos = player.currentPosition.coerceAtLeast(0L)
                kotlinx.coroutines.CoroutineScope(Dispatchers.IO + kotlinx.coroutines.NonCancellable).launch {
                    WatchHistoryManager.saveProgress(
                        mediaId = media.id,
                        episodeNumber = if (isMovie) 0 else epIdx,
                        positionMs = capturedPos,
                        durationMs = effectiveDur,
                        title = media.title,
                        posterUrl = media.posterUrl,
                        backdropUrl = media.bannerUrl,
                        mediaType = if (isMovie) "Movie" else media.category,
                        episodeTitle = if (isMovie) "" else (ep?.title ?: ""),
                        seasonNumber = if (isMovie) 0 else (ep?.seasonNumber ?: 1),
                        isLastEpisode = isLastEp
                    )
                }
            }
            // FIX: Only release reader if THIS ViewModel acquired it. Prevents double-release.
            if (hasAcquiredReader) {
                StreamCacheManager.releaseReader()
                hasAcquiredReader = false
            }
            volumeBoostManager.release()
            VideoThumbnailHelper.release()
            player.release()
            try {
                com.streamhub.app.data.api.SharedHttpClient.streamingClient.connectionPool.evictAll()
            } catch (e: Exception) {
                Log.w("StreamPlayerViewModel", "Failed to evict streaming connection pool", e)
            }
        }
        playerListener = null
        exoPlayer = null
        currentPlayer = null
        PlayerHolder.clear()
        trackSelector = null
        pendingSeekTargetMs = null
        bandwidthTracker = null
        PlayerHolder.currentBandwidthTracker = null
        com.streamhub.app.data.UserStatsManager.flushToDisk()
        com.streamhub.app.data.StorageCacheManager.enforceCachePolicies()
    }



    override fun onCleared() {
        super.onCleared()
        releasePlayer()
    }
}
