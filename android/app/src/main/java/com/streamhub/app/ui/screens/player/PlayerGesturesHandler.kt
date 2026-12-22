package com.streamhub.app.ui.screens.player

import android.app.Activity
import android.media.AudioManager
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.systemGestures
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.FastForward
import androidx.compose.material.icons.filled.Subtitles
import androidx.compose.material.icons.filled.ZoomIn
import androidx.compose.material3.Icon
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.changedToUpIgnoreConsumed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.streamhub.app.data.PlayerSettings
import com.streamhub.app.data.SubtitleConfig
import com.streamhub.app.data.SubtitleSettingsManager
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.roundToInt

/**
 * 🖐️ WHAT IS THIS FILE?
 * This is the High-Precision Gesture Engine of the StreamHub video player.
 *
 * 💡 WHAT DOES IT DO IN SIMPLE WORDS?
 * Divides the player screen into 3 smart touch zones (active only when controls are hidden):
 * 1. Multi-Touch Pinch-to-Zoom & Pan: Use 2 fingers anywhere to smoothly zoom video from 50% to 500%
 *    and drag/pan across the frame.
 * 2. Left Zone (35% width):
 *    - Vertical drag: Swipes brightness up/down (or volume, based on user preference).
 *    - Double tap: Seeks backward (-10s) with continuous ripple counter (-10s, -20s, -30s).
 *    - Long press hold: Enters YouTube-style 2.0x playback speed until released.
 *    - Single tap: Reveals or hides player controls.
 * 3. Center Zone (30% width):
 *    - Vertical drag: Drag subtitles up/down the screen from 2% to 85% height.
 *    - Double tap: Toggles Play / Pause.
 *    - Long press hold: 2.0x speed boost.
 *    - Single tap: Reveals controls.
 * 4. Right Zone (35% width):
 *    - Vertical drag: Swipes volume up/down (including +200% audio boost).
 *    - Double tap: Seeks forward (+10s) with continuous counter (+10s, +20s, +30s).
 *    - Long press hold: 2.0x speed boost.
 *    - Single tap: Reveals controls.
 *
 * 🔗 HOW DOES IT CONNECT TO THE APP?
 * - Rendered by: `PlayerScreen.kt`
 */

@Composable
fun PlayerGesturesHandler(
    isControlsVisible: Boolean,
    isLocked: Boolean,
    isPlaying: Boolean,
    isPortrait: Boolean = false,
    isWindowFocused: Boolean = true,
    currentSpeed: Float,
    playerSettings: PlayerSettings,
    subConfig: SubtitleConfig,
    videoZoomScale: Float,
    videoZoomOffsetX: Float,
    videoZoomOffsetY: Float,
    currentBrightnessPercent: Float,
    currentVolumePercent: Float,
    maxVolume: Float,
    audioManager: AudioManager?,
    onZoomChange: (scale: Float, offsetX: Float, offsetY: Float) -> Unit,
    onHudPill: (String, ImageVector?) -> Unit,
    onSetPlaybackSpeed: (Float) -> Unit,
    onToggleControlsVisibility: () -> Unit,
    onTogglePlayPause: () -> Unit,
    onTriggerDoubleTapSeek: (isForward: Boolean) -> Unit,
    onUpdateSubtitleConfig: (SubtitleConfig) -> Unit,
    onBrightnessChange: (Float) -> Unit,
    onVolumeChange: (Float) -> Unit,
    onBrightnessDragStart: () -> Unit = {},
    onVolumeDragStart: () -> Unit = {},
    onBrightnessDragEnd: () -> Unit,
    onVolumeDragEnd: () -> Unit,
    onBrightnessDragCancel: (restorePercent: Float) -> Unit = {},
    onVolumeDragCancel: (restorePercent: Float) -> Unit = {},
    onCancelOverlayIndicators: () -> Unit = {},
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val activity = context as? Activity
    val density = LocalDensity.current
    val scope = rememberCoroutineScope()

    // Top edge exclusion zone so status bar / notification shade pull-downs never trigger volume/brightness/subtitles.
    // Immersive fullscreen hides statusBars (inset becomes 0), so keep a safe dp floor scaled for portrait vs landscape.
    val statusTopPx = WindowInsets.statusBars.getTop(density)
    val cutoutTopPx = WindowInsets.displayCutout.getTop(density)
    val topExclusionPx = remember(statusTopPx, cutoutTopPx, isPortrait, density) {
        val baseInsetPx = maxOf(statusTopPx, cutoutTopPx)
        val extraMarginPx = with(density) { 24.dp.toPx() }
        val minZonePx = with(density) { (if (isPortrait) 64.dp else 48.dp).toPx() }
        maxOf(baseInsetPx + extraMarginPx, minZonePx)
    }
    val layoutDirection = LocalLayoutDirection.current
    val verticalDeadZonePx = remember(density) { with(density) { 18.dp.toPx() } }
    val leftEdgeExclusionPx = maxOf(
        WindowInsets.displayCutout.getLeft(density, layoutDirection),
        WindowInsets.systemGestures.getLeft(density, layoutDirection)
    ).toFloat()
    val rightEdgeExclusionPx = maxOf(
        WindowInsets.displayCutout.getRight(density, layoutDirection),
        WindowInsets.systemGestures.getRight(density, layoutDirection)
    ).toFloat()
    val latestLeftEdgeExclusionPx by rememberUpdatedState(leftEdgeExclusionPx)
    val latestRightEdgeExclusionPx by rememberUpdatedState(rightEdgeExclusionPx)

    // Dynamic state holders to prevent stale closure captures across pointerInput coroutines
    val currentBrightness by rememberUpdatedState(currentBrightnessPercent)
    val currentVolume by rememberUpdatedState(currentVolumePercent)
    val currentSpeedState by rememberUpdatedState(currentSpeed)
    val currentIsPlaying by rememberUpdatedState(isPlaying)
    val latestIsWindowFocused by rememberUpdatedState(isWindowFocused)
    val latestTopExclusionPx by rememberUpdatedState(topExclusionPx)
    val latestVerticalDeadZonePx by rememberUpdatedState(verticalDeadZonePx)
    val latestSubConfigGlobal by rememberUpdatedState(subConfig)
    val volumeOnRight by rememberUpdatedState(playerSettings.volumeOnRight)
    val currentZoomScale by rememberUpdatedState(videoZoomScale)
    val currentZoomOffsetX by rememberUpdatedState(videoZoomOffsetX)
    val currentZoomOffsetY by rememberUpdatedState(videoZoomOffsetY)
    val latestOnZoomChange by rememberUpdatedState(onZoomChange)
    val maxVolumeBoost by rememberUpdatedState(playerSettings.maxVolumeBoostPercent.toFloat())
    val holdTo2X by rememberUpdatedState(playerSettings.holdTo2XEnabled)
    val subDragEnabled by rememberUpdatedState(playerSettings.subtitleVerticalDragEnabled)
    val latestOnHudPill by rememberUpdatedState(onHudPill)
    val latestOnSetPlaybackSpeed by rememberUpdatedState(onSetPlaybackSpeed)
    val latestOnToggleControlsVisibility by rememberUpdatedState(onToggleControlsVisibility)
    val latestOnTogglePlayPause by rememberUpdatedState(onTogglePlayPause)
    val latestOnTriggerDoubleTapSeek by rememberUpdatedState(onTriggerDoubleTapSeek)
    val latestOnUpdateSubtitleConfig by rememberUpdatedState(onUpdateSubtitleConfig)
    val latestOnBrightnessChange by rememberUpdatedState(onBrightnessChange)
    val latestOnVolumeChange by rememberUpdatedState(onVolumeChange)
    val latestOnBrightnessDragStart by rememberUpdatedState(onBrightnessDragStart)
    val latestOnVolumeDragStart by rememberUpdatedState(onVolumeDragStart)
    val latestOnBrightnessDragEnd by rememberUpdatedState(onBrightnessDragEnd)
    val latestOnVolumeDragEnd by rememberUpdatedState(onVolumeDragEnd)
    val latestOnBrightnessDragCancel by rememberUpdatedState(onBrightnessDragCancel)
    val latestOnVolumeDragCancel by rememberUpdatedState(onVolumeDragCancel)
    val latestOnCancelOverlayIndicators by rememberUpdatedState(onCancelOverlayIndicators)

    var isMultiTouchActive by remember { mutableStateOf(false) }
    var is2xSpeedHolding by remember { mutableStateOf(false) }
    var speedBeforeHold by remember { mutableFloatStateOf(1.0f) }

    var lastLeftTapTime by remember { mutableLongStateOf(0L) }
    var lastRightTapTime by remember { mutableLongStateOf(0L) }
    var lastCenterTapTime by remember { mutableLongStateOf(0L) }

    var leftTapJob by remember { mutableStateOf<Job?>(null) }
    var rightTapJob by remember { mutableStateOf<Job?>(null) }
    var centerTapJob by remember { mutableStateOf<Job?>(null) }
    var activeLongPressJob by remember { mutableStateOf<Job?>(null) }

    // Tracks any active or just-ended drag so focus loss (notification shade / OS takeover) reverts accidental micro-changes.
    var activeDragKind by remember { mutableStateOf<String?>(null) }
    var activeDragOriginal by remember { mutableFloatStateOf(0f) }
    var lastEndedDragKind by remember { mutableStateOf<String?>(null) }
    var lastEndedDragOriginal by remember { mutableFloatStateOf(0f) }
    var lastEndedDragAtMs by remember { mutableLongStateOf(0L) }

    LaunchedEffect(isWindowFocused) {
        if (!isWindowFocused) {
            leftTapJob?.cancel(); leftTapJob = null
            rightTapJob?.cancel(); rightTapJob = null
            centerTapJob?.cancel(); centerTapJob = null
            activeLongPressJob?.cancel(); activeLongPressJob = null
            isMultiTouchActive = false

            if (is2xSpeedHolding) {
                latestOnSetPlaybackSpeed(speedBeforeHold)
                is2xSpeedHolding = false
            }

            val now = System.currentTimeMillis()
            val kindToRevert = activeDragKind
                ?: if (now - lastEndedDragAtMs < 350L) lastEndedDragKind else null
            val originalToRestore = if (activeDragKind != null) activeDragOriginal else lastEndedDragOriginal

            activeDragKind = null
            lastEndedDragKind = null
            lastEndedDragAtMs = 0L

            when (kindToRevert) {
                "brightness" -> latestOnBrightnessDragCancel(originalToRestore)
                "volume" -> latestOnVolumeDragCancel(originalToRestore)
                "subtitle" -> {
                    latestOnUpdateSubtitleConfig(latestSubConfigGlobal.copy(bottomPaddingFraction = originalToRestore))
                    latestOnCancelOverlayIndicators()
                }
                else -> latestOnCancelOverlayIndicators()
            }
        }
    }

    // Multi-touch Pinch to Zoom & Pan
    if (!isLocked && !isControlsVisible) {
        Box(
            modifier = modifier
                .fillMaxSize()
                .pointerInput(playerSettings.pinchToZoomEnabled) {
                    if (!playerSettings.pinchToZoomEnabled) return@pointerInput
                    awaitEachGesture {
                        do {
                            val event = awaitPointerEvent(PointerEventPass.Initial)
                            if (!latestIsWindowFocused) {
                                isMultiTouchActive = false
                                break
                            }
                            val pressedPointers = event.changes.count { it.pressed }
                            if (pressedPointers >= 2) {
                                isMultiTouchActive = true

                                val zoomChange = event.calculateZoom()
                                val panChange = event.calculatePan()
                                if (zoomChange != 1.0f || (currentZoomScale > 1.05f && panChange != Offset.Zero)) {
                                    val newScale = (currentZoomScale * zoomChange).coerceIn(0.5f, 5.0f)
                                    val zoomPct = (newScale * 100).roundToInt()
                                    onHudPill("Zoom: $zoomPct%", Icons.Default.ZoomIn)

                                    val newOffsetX: Float
                                    val newOffsetY: Float
                                    if (newScale > 1.05f) {
                                        val maxX = (newScale - 1f) * 400f
                                        val maxY = (newScale - 1f) * 400f
                                        newOffsetX = (currentZoomOffsetX + panChange.x).coerceIn(-maxX, maxX)
                                        newOffsetY = (currentZoomOffsetY + panChange.y).coerceIn(-maxY, maxY)
                                    } else {
                                        newOffsetX = 0f
                                        newOffsetY = 0f
                                    }
                                    latestOnZoomChange(newScale, newOffsetX, newOffsetY)
                                }
                                event.changes.forEach { it.consume() }
                            } else if (pressedPointers == 0) {
                                isMultiTouchActive = false
                            }
                        } while (event.changes.any { it.pressed })
                        isMultiTouchActive = false
                    }
                }
        ) {
            Row(modifier = Modifier.fillMaxSize()) {
                // 1. Left Zone (35%)
                Box(
                    modifier = Modifier
                        .weight(0.35f)
                        .fillMaxHeight()
                        .pointerInput(Unit) {
                            var originalBrightness = 0f
                            var originalVolume = 0f
                            var dragStartY = 0f
                            var isDragging = false
                            var isLongPressed = false

                            awaitEachGesture {
                                val down = awaitFirstDown(requireUnconsumed = false)
                                val startPos = down.position
                                // Ignore touches starting inside top status bar / cutout or left system-gesture edge without consuming them.
                                if (!latestIsWindowFocused ||
                                    startPos.y < latestTopExclusionPx ||
                                    startPos.x < latestLeftEdgeExclusionPx
                                ) {
                                    return@awaitEachGesture
                                }

                                val dragDeadZonePx = maxOf(viewConfiguration.touchSlop, latestVerticalDeadZonePx)
                                var isPointerDown = true
                                var dragCommitted = false
                                isDragging = false
                                isLongPressed = false

                                val longPressJob = scope.launch {
                                    delay(450L)
                                    if (!isDragging && isPointerDown && latestIsWindowFocused && holdTo2X) {
                                        if (currentIsPlaying) {
                                            isLongPressed = true
                                            speedBeforeHold = currentSpeedState
                                            latestOnSetPlaybackSpeed(2.0f)
                                            is2xSpeedHolding = true
                                        }
                                    }
                                }
                                activeLongPressJob = longPressJob

                                try {
                                    while (true) {
                                        val event = awaitPointerEvent()
                                        if (!latestIsWindowFocused ||
                                            event.type == PointerEventType.Exit ||
                                            isMultiTouchActive ||
                                            event.changes.count { it.pressed } >= 2
                                        ) {
                                            longPressJob.cancel()
                                            break
                                        }
                                        val pointer = event.changes.firstOrNull { it.id == down.id } ?: break
                                        if (pointer.isConsumed && !isDragging) {
                                            longPressJob.cancel()
                                            break
                                        }

                                        val currentPos = pointer.position
                                        val deltaX = currentPos.x - startPos.x
                                        val deltaY = currentPos.y - startPos.y

                                        if (!isDragging && !isLongPressed && abs(deltaY) > dragDeadZonePx) {
                                            longPressJob.cancel()
                                            if (abs(deltaY) > abs(deltaX) * 1.35f) {
                                                isDragging = true
                                                dragStartY = currentPos.y
                                                if (volumeOnRight) {
                                                    originalBrightness = currentBrightness
                                                    activeDragKind = "brightness"
                                                    activeDragOriginal = originalBrightness
                                                    latestOnBrightnessDragStart()
                                                } else {
                                                    originalVolume = currentVolume
                                                    activeDragKind = "volume"
                                                    activeDragOriginal = originalVolume
                                                    latestOnVolumeDragStart()
                                                }
                                            }
                                        }

                                        if (isDragging) {
                                            pointer.consume()
                                            if (volumeOnRight) {
                                                val dragDelta = (dragStartY - currentPos.y) / (size.height * 0.75f) * 100f
                                                val newBrightness = (originalBrightness + dragDelta).coerceIn(1f, 100f)
                                                latestOnBrightnessChange(newBrightness)
                                            } else {
                                                val dragDelta = (dragStartY - currentPos.y) / (size.height * 0.85f) * 200f
                                                val newVol = (originalVolume + dragDelta).coerceIn(0f, maxVolumeBoost)
                                                latestOnVolumeChange(newVol)
                                            }
                                        }

                                        if (!pointer.pressed) {
                                            isPointerDown = false
                                            longPressJob.cancel()
                                            val cleanRelease = pointer.changedToUpIgnoreConsumed() && latestIsWindowFocused
                                            if (isLongPressed) {
                                                latestOnSetPlaybackSpeed(speedBeforeHold)
                                                is2xSpeedHolding = false
                                                isLongPressed = false
                                            } else if (isDragging) {
                                                if (cleanRelease) {
                                                    dragCommitted = true
                                                    lastEndedDragKind = if (volumeOnRight) "brightness" else "volume"
                                                    lastEndedDragOriginal = if (volumeOnRight) originalBrightness else originalVolume
                                                    lastEndedDragAtMs = System.currentTimeMillis()
                                                    activeDragKind = null
                                                    if (volumeOnRight) {
                                                        latestOnBrightnessDragEnd()
                                                    } else {
                                                        latestOnVolumeDragEnd()
                                                    }
                                                }
                                            } else if (cleanRelease) {
                                                val now = System.currentTimeMillis()
                                                if (now - lastLeftTapTime < 320L && abs(currentPos.x - startPos.x) < 50f) {
                                                    leftTapJob?.cancel()
                                                    leftTapJob = null
                                                    lastLeftTapTime = now
                                                    latestOnTriggerDoubleTapSeek(false)
                                                } else {
                                                    lastLeftTapTime = now
                                                    leftTapJob?.cancel()
                                                    leftTapJob = scope.launch {
                                                        delay(280L)
                                                        if (latestIsWindowFocused) latestOnToggleControlsVisibility()
                                                    }
                                                }
                                            }
                                            break
                                        }
                                    }
                                } finally {
                                    isPointerDown = false
                                    longPressJob.cancel()
                                    if (activeLongPressJob === longPressJob) activeLongPressJob = null
                                    if (isLongPressed) {
                                        latestOnSetPlaybackSpeed(speedBeforeHold)
                                        is2xSpeedHolding = false
                                        isLongPressed = false
                                    }
                                    if (isDragging && !dragCommitted) {
                                        activeDragKind = null
                                        if (volumeOnRight) {
                                            latestOnBrightnessDragCancel(originalBrightness)
                                        } else {
                                            latestOnVolumeDragCancel(originalVolume)
                                        }
                                    }
                                }
                            }
                        }
                )

                // 2. Center Zone (30%)
                val latestSubConfig by rememberUpdatedState(subConfig)
                val latestIsPlaying by rememberUpdatedState(isPlaying)
                val latestHoldTo2X by rememberUpdatedState(holdTo2X)
                val latestSubDragEnabled by rememberUpdatedState(subDragEnabled)
                val latestSpeedState by rememberUpdatedState(currentSpeedState)
                Box(
                    modifier = Modifier
                        .weight(0.30f)
                        .fillMaxHeight()
                        .pointerInput(Unit) {
                            var originalPadding = latestSubConfig.bottomPaddingFraction
                            var dragStartY = 0f
                            var isDragging = false
                            var isLongPressed = false

                            awaitEachGesture {
                                val down = awaitFirstDown(requireUnconsumed = false)
                                val startPos = down.position
                                if (!latestIsWindowFocused || startPos.y < latestTopExclusionPx) {
                                    return@awaitEachGesture
                                }

                                val dragDeadZonePx = maxOf(viewConfiguration.touchSlop, latestVerticalDeadZonePx)
                                var isPointerDown = true
                                var dragCommitted = false
                                isDragging = false
                                isLongPressed = false

                                val longPressJob = scope.launch {
                                    delay(450L)
                                    if (!isDragging && isPointerDown && latestIsWindowFocused && latestHoldTo2X) {
                                        if (latestIsPlaying) {
                                            isLongPressed = true
                                            speedBeforeHold = latestSpeedState
                                            latestOnSetPlaybackSpeed(2.0f)
                                            is2xSpeedHolding = true
                                        }
                                    }
                                }
                                activeLongPressJob = longPressJob

                                try {
                                    while (true) {
                                        val event = awaitPointerEvent()
                                        if (!latestIsWindowFocused ||
                                            event.type == PointerEventType.Exit ||
                                            isMultiTouchActive ||
                                            event.changes.count { it.pressed } >= 2
                                        ) {
                                            longPressJob.cancel()
                                            break
                                        }
                                        val pointer = event.changes.firstOrNull { it.id == down.id } ?: break
                                        if (pointer.isConsumed && !isDragging) {
                                            longPressJob.cancel()
                                            break
                                        }

                                        val currentPos = pointer.position
                                        val deltaX = currentPos.x - startPos.x
                                        val deltaY = currentPos.y - startPos.y

                                        if (!isDragging && !isLongPressed && abs(deltaY) > dragDeadZonePx) {
                                            longPressJob.cancel()
                                            if (abs(deltaY) > abs(deltaX) * 1.35f && latestSubDragEnabled) {
                                                isDragging = true
                                                dragStartY = currentPos.y
                                                originalPadding = latestSubConfig.bottomPaddingFraction
                                                activeDragKind = "subtitle"
                                                activeDragOriginal = originalPadding
                                                latestOnHudPill("Subtitle Position: ${(originalPadding * 100).toInt()}%", Icons.Default.Subtitles)
                                            }
                                        }

                                        if (isDragging) {
                                            pointer.consume()
                                            val dragDelta = (dragStartY - currentPos.y) / (size.height * 1.5f)
                                            val newPadding = (originalPadding + dragDelta).coerceIn(0.02f, 0.85f)
                                            latestOnUpdateSubtitleConfig(latestSubConfig.copy(bottomPaddingFraction = newPadding))
                                            latestOnHudPill("Subtitle Position: ${(newPadding * 100).toInt()}%", Icons.Default.Subtitles)
                                        }

                                        if (!pointer.pressed) {
                                            isPointerDown = false
                                            longPressJob.cancel()
                                            val cleanRelease = pointer.changedToUpIgnoreConsumed() && latestIsWindowFocused
                                            if (isLongPressed) {
                                                latestOnSetPlaybackSpeed(speedBeforeHold)
                                                is2xSpeedHolding = false
                                                isLongPressed = false
                                            } else if (isDragging) {
                                                if (cleanRelease) {
                                                    dragCommitted = true
                                                    lastEndedDragKind = "subtitle"
                                                    lastEndedDragOriginal = originalPadding
                                                    lastEndedDragAtMs = System.currentTimeMillis()
                                                    activeDragKind = null
                                                }
                                            } else if (cleanRelease) {
                                                val now = System.currentTimeMillis()
                                                if (now - lastCenterTapTime < 320L && abs(currentPos.x - startPos.x) < 50f) {
                                                    centerTapJob?.cancel()
                                                    centerTapJob = null
                                                    lastCenterTapTime = 0L
                                                    latestOnTogglePlayPause()
                                                } else {
                                                    lastCenterTapTime = now
                                                    centerTapJob?.cancel()
                                                    centerTapJob = scope.launch {
                                                        delay(280L)
                                                        if (latestIsWindowFocused) latestOnToggleControlsVisibility()
                                                    }
                                                }
                                            }
                                            break
                                        }
                                    }
                                } finally {
                                    isPointerDown = false
                                    longPressJob.cancel()
                                    if (activeLongPressJob === longPressJob) activeLongPressJob = null
                                    if (isLongPressed) {
                                        latestOnSetPlaybackSpeed(speedBeforeHold)
                                        is2xSpeedHolding = false
                                        isLongPressed = false
                                    }
                                    if (isDragging && !dragCommitted) {
                                        activeDragKind = null
                                        latestOnUpdateSubtitleConfig(latestSubConfig.copy(bottomPaddingFraction = originalPadding))
                                        latestOnCancelOverlayIndicators()
                                    }
                                }
                            }
                        }
                )

                // 3. Right Zone (35%)
                Box(
                    modifier = Modifier
                        .weight(0.35f)
                        .fillMaxHeight()
                        .pointerInput(Unit) {
                            var originalBrightness = 0f
                            var originalVolume = 0f
                            var dragStartY = 0f
                            var isDragging = false
                            var isLongPressed = false

                            awaitEachGesture {
                                val down = awaitFirstDown(requireUnconsumed = false)
                                val startPos = down.position
                                if (!latestIsWindowFocused ||
                                    startPos.y < latestTopExclusionPx ||
                                    startPos.x > (size.width - latestRightEdgeExclusionPx)
                                ) {
                                    return@awaitEachGesture
                                }

                                val dragDeadZonePx = maxOf(viewConfiguration.touchSlop, latestVerticalDeadZonePx)
                                var isPointerDown = true
                                var dragCommitted = false
                                isDragging = false
                                isLongPressed = false

                                val longPressJob = scope.launch {
                                    delay(450L)
                                    if (!isDragging && isPointerDown && latestIsWindowFocused && holdTo2X) {
                                        if (currentIsPlaying) {
                                            isLongPressed = true
                                            speedBeforeHold = currentSpeedState
                                            latestOnSetPlaybackSpeed(2.0f)
                                            is2xSpeedHolding = true
                                        }
                                    }
                                }
                                activeLongPressJob = longPressJob

                                try {
                                    while (true) {
                                        val event = awaitPointerEvent()
                                        if (!latestIsWindowFocused ||
                                            event.type == PointerEventType.Exit ||
                                            isMultiTouchActive ||
                                            event.changes.count { it.pressed } >= 2
                                        ) {
                                            longPressJob.cancel()
                                            break
                                        }
                                        val pointer = event.changes.firstOrNull { it.id == down.id } ?: break
                                        if (pointer.isConsumed && !isDragging) {
                                            longPressJob.cancel()
                                            break
                                        }

                                        val currentPos = pointer.position
                                        val deltaX = currentPos.x - startPos.x
                                        val deltaY = currentPos.y - startPos.y

                                        if (!isDragging && !isLongPressed && abs(deltaY) > dragDeadZonePx) {
                                            longPressJob.cancel()
                                            if (abs(deltaY) > abs(deltaX) * 1.35f) {
                                                isDragging = true
                                                dragStartY = currentPos.y
                                                if (volumeOnRight) {
                                                    originalVolume = currentVolume
                                                    activeDragKind = "volume"
                                                    activeDragOriginal = originalVolume
                                                    latestOnVolumeDragStart()
                                                } else {
                                                    originalBrightness = currentBrightness
                                                    activeDragKind = "brightness"
                                                    activeDragOriginal = originalBrightness
                                                    latestOnBrightnessDragStart()
                                                }
                                            }
                                        }

                                        if (isDragging) {
                                            pointer.consume()
                                            if (volumeOnRight) {
                                                val dragDelta = (dragStartY - currentPos.y) / (size.height * 0.85f) * 200f
                                                val newVol = (originalVolume + dragDelta).coerceIn(0f, maxVolumeBoost)
                                                latestOnVolumeChange(newVol)
                                            } else {
                                                val dragDelta = (dragStartY - currentPos.y) / (size.height * 0.75f) * 100f
                                                val newBrightness = (originalBrightness + dragDelta).coerceIn(1f, 100f)
                                                latestOnBrightnessChange(newBrightness)
                                            }
                                        }

                                        if (!pointer.pressed) {
                                            isPointerDown = false
                                            longPressJob.cancel()
                                            val cleanRelease = pointer.changedToUpIgnoreConsumed() && latestIsWindowFocused
                                            if (isLongPressed) {
                                                latestOnSetPlaybackSpeed(speedBeforeHold)
                                                is2xSpeedHolding = false
                                                isLongPressed = false
                                            } else if (isDragging) {
                                                if (cleanRelease) {
                                                    dragCommitted = true
                                                    lastEndedDragKind = if (volumeOnRight) "volume" else "brightness"
                                                    lastEndedDragOriginal = if (volumeOnRight) originalVolume else originalBrightness
                                                    lastEndedDragAtMs = System.currentTimeMillis()
                                                    activeDragKind = null
                                                    if (volumeOnRight) {
                                                        latestOnVolumeDragEnd()
                                                    } else {
                                                        latestOnBrightnessDragEnd()
                                                    }
                                                }
                                            } else if (cleanRelease) {
                                                val now = System.currentTimeMillis()
                                                if (now - lastRightTapTime < 320L && abs(currentPos.x - startPos.x) < 50f) {
                                                    rightTapJob?.cancel()
                                                    rightTapJob = null
                                                    lastRightTapTime = now
                                                    latestOnTriggerDoubleTapSeek(true)
                                                } else {
                                                    lastRightTapTime = now
                                                    rightTapJob?.cancel()
                                                    rightTapJob = scope.launch {
                                                        delay(280L)
                                                        if (latestIsWindowFocused) latestOnToggleControlsVisibility()
                                                    }
                                                }
                                            }
                                            break
                                        }
                                    }
                                } finally {
                                    isPointerDown = false
                                    longPressJob.cancel()
                                    if (activeLongPressJob === longPressJob) activeLongPressJob = null
                                    if (isLongPressed) {
                                        latestOnSetPlaybackSpeed(speedBeforeHold)
                                        is2xSpeedHolding = false
                                        isLongPressed = false
                                    }
                                    if (isDragging && !dragCommitted) {
                                        activeDragKind = null
                                        if (volumeOnRight) {
                                            latestOnVolumeDragCancel(originalVolume)
                                        } else {
                                            latestOnBrightnessDragCancel(originalBrightness)
                                        }
                                    }
                                }
                            }
                        }
                )
            }
        }
    }

    // 2X Speed Floating HUD Indicator
    AnimatedVisibility(
        visible = is2xSpeedHolding,
        enter = fadeIn(animationSpec = tween(150)) + slideInVertically(animationSpec = tween(150)) { -it / 2 },
        exit = fadeOut(animationSpec = tween(150)) + slideOutVertically(animationSpec = tween(150)) { -it / 2 },
        modifier = Modifier
            .fillMaxSize()
            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top))
            .padding(top = 28.dp),
        content = {
            Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
                Surface(
                    shape = RoundedCornerShape(20.dp),
                    color = Color(0xDD12121A),
                    border = BorderStroke(1.dp, Color(0xFFD0BCFF))
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
                    ) {
                        Icon(
                            Icons.Default.FastForward,
                            contentDescription = null,
                            tint = Color(0xFFD0BCFF),
                            modifier = Modifier.size(16.dp)
                        )
                        Spacer(modifier = Modifier.width(6.dp))
                        Text(
                            text = "2.0x Speed ▶▶",
                            color = Color.White,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.Bold,
                            fontFamily = FontFamily.Monospace
                        )
                    }
                }
            }
        }
    )
}
