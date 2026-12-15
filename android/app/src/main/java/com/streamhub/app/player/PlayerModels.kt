package com.streamhub.app.player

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
    val playerErrorInfo: PlayerErrorInfo? = null,  // Structured error for UI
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
