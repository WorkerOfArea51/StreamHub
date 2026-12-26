package com.streamhub.app.player

import androidx.media3.exoplayer.ExoPlayer
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * RC2 FIX: Dedicated Singleton holder for active ExoPlayer instance.
 * Decouples player state management from ViewModel companion objects
 * and provides lifecycle-aware StateFlow access across app components.
 */
object PlayerHolder {

    private val _currentPlayerFlow = MutableStateFlow<ExoPlayer?>(null)
    val currentPlayerFlow: StateFlow<ExoPlayer?> = _currentPlayerFlow.asStateFlow()

    var currentPlayer: ExoPlayer?
        get() = _currentPlayerFlow.value
        set(value) {
            _currentPlayerFlow.value = value
        }

    @Volatile
    var currentBandwidthTracker: StreamBandwidthTracker? = null
    @Volatile
    var currentTrackSelector: androidx.media3.exoplayer.trackselection.DefaultTrackSelector? = null
    @Volatile
    var currentVolumeBoostManager: VolumeBoostManager? = null
    @Volatile
    var currentAudioDelayProcessor: AudioDelayAudioProcessor? = null
    @Volatile
    var currentMediaId: String? = null
    @Volatile
    var currentEpisodeIndex: Int = 0
    @Volatile
    var currentStreamUrl: String = ""
    @Volatile
    var hasActiveUiClient: Boolean = false
    @Volatile
    var isBackgroundAudioActive: Boolean = false
    @Volatile
    var isOfflinePlayback: Boolean = false

    var onPlayNextAction: (() -> Unit)? = null
    var onPlayPrevAction: (() -> Unit)? = null

    @Volatile
    var ownsCacheReaderLock: Boolean = false

    fun consumeCacheReaderOwnership(): Boolean {
        val owned = ownsCacheReaderLock
        ownsCacheReaderLock = false
        return owned
    }

    fun setPlayer(player: ExoPlayer?) {
        _currentPlayerFlow.value = player
    }

    fun clear() {
        _currentPlayerFlow.value = null
        currentBandwidthTracker = null
        currentTrackSelector = null
        currentVolumeBoostManager = null
        currentAudioDelayProcessor = null
        currentMediaId = null
        currentEpisodeIndex = 0
        currentStreamUrl = ""
        hasActiveUiClient = false
        isBackgroundAudioActive = false
        isOfflinePlayback = false
        onPlayNextAction = null
        onPlayPrevAction = null
        ownsCacheReaderLock = false
    }
}
