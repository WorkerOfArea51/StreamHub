package com.streamhub.app

/**
 * =====================================================================================
 * WHAT IS THIS FILE?
 * =====================================================================================
 * MainActivity.kt is the primary Android Activity entry point for StreamHub.
 *
 * Core Responsibilities:
 *  1. Window & System Bars: Configures edge-to-edge transparent system bars and 120Hz display.
 *  2. Navigation Host (NavHost): Defines root navigation transitions and screen destinations
 *     connecting all 13 modular packages.
 *  3. Picture-in-Picture (PiP): Manages auto-PiP mode on user navigation gestures.
 *  4. Global Overlays: AccessGate PIN protection, offline banner, and toast notifications.
 * =====================================================================================
 */

import android.app.PendingIntent
import android.app.PictureInPictureParams
import android.app.RemoteAction
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.res.Configuration
import android.graphics.drawable.Icon
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.util.Log
import android.util.Rational
import android.view.KeyEvent
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import kotlinx.coroutines.launch
import androidx.core.content.ContextCompat
import androidx.compose.material3.windowsizeclass.ExperimentalMaterial3WindowSizeClassApi
import androidx.compose.material3.windowsizeclass.WindowSizeClass
import androidx.compose.material3.windowsizeclass.calculateWindowSizeClass
import com.streamhub.app.ui.navigation.AdaptiveNavShell
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.ui.draw.blur
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavType
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.navArgument
import com.streamhub.app.data.models.MediaItem
import com.streamhub.app.data.repository.CatalogState
import com.streamhub.app.data.repository.CatalogRepository
import com.streamhub.app.player.StreamPlayerViewModel
import com.streamhub.app.ui.navigation.Screen
import com.streamhub.app.ui.screens.about.AboutScreen
import com.streamhub.app.ui.screens.broadcast.BroadcastAnnouncementScreen
import com.streamhub.app.ui.screens.details.DetailsScreen
import com.streamhub.app.ui.screens.downloads.DownloadsScreen
import com.streamhub.app.ui.screens.history.HistoryScreen
import com.streamhub.app.ui.screens.home.HomeScreen
import com.streamhub.app.ui.screens.mylist.MyListScreen
import com.streamhub.app.ui.screens.player.PlayerScreen
import com.streamhub.app.ui.screens.profile.EditProfileScreen
import com.streamhub.app.ui.screens.profile.MyProfileScreen
import com.streamhub.app.ui.screens.profile.ProfileScreen
import com.streamhub.app.ui.screens.search.SearchScreen
import com.streamhub.app.ui.screens.settings.SettingsScreen
import com.streamhub.app.ui.screens.settings.VideoSettingsScreen
import com.streamhub.app.ui.screens.splash.SplashScreen
import com.streamhub.app.ui.screens.storage.StorageManagementScreen
import com.streamhub.app.ui.components.StreamHubToastHost
import com.streamhub.app.ui.theme.PrimaryRed
import com.streamhub.app.ui.theme.StreamHubTheme
import com.streamhub.app.ui.theme.TextPrimary
import com.streamhub.app.ui.theme.TextSecondary
import kotlinx.coroutines.delay

class MainActivity : ComponentActivity() {

    companion object {
        private const val TAG = "MainActivity"
        private const val NOTIFICATION_PERMISSION_REQUEST_CODE = 101
        // FIX: PiP action broadcast IDs
        const val ACTION_PIP_PLAY_PAUSE = "com.streamhub.app.PIP_PLAY_PAUSE"
        const val ACTION_PIP_NEXT = "com.streamhub.app.PIP_NEXT"
        const val ACTION_PIP_PREV = "com.streamhub.app.PIP_PREV"
    }

    // FIX: BroadcastReceiver to handle PiP media button actions
    private var pipActionReceiver: BroadcastReceiver? = null

    private fun registerPipActionReceiver() {
        if (pipActionReceiver != null) return
        pipActionReceiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context?, intent: Intent?) {
                when (intent?.action) {
                    ACTION_PIP_PLAY_PAUSE -> {
                        val player = StreamPlayerViewModel.currentPlayer
                        player?.let { if (it.playWhenReady) it.pause() else it.play() }
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && isInPictureInPictureMode) {
                            try {
                                setPictureInPictureParams(buildPipParams())
                            } catch (_: Exception) {}
                        }
                    }
                    ACTION_PIP_NEXT -> {
                        val callback = com.streamhub.app.player.PlayerHolder.onPlayNextAction
                        if (callback != null) {
                            callback()
                        } else {
                            val player = StreamPlayerViewModel.currentPlayer
                            player?.let {
                                val target = (it.currentPosition + 10_000L).coerceAtMost(it.duration.coerceAtLeast(0L))
                                it.seekTo(target)
                            }
                        }
                    }
                    ACTION_PIP_PREV -> {
                        val callback = com.streamhub.app.player.PlayerHolder.onPlayPrevAction
                        if (callback != null) {
                            callback()
                        } else {
                            val player = StreamPlayerViewModel.currentPlayer
                            player?.let {
                                val target = (it.currentPosition - 10_000L).coerceAtLeast(0L)
                                it.seekTo(target)
                            }
                        }
                    }
                }
            }
        }
        val filter = IntentFilter().apply {
            addAction(ACTION_PIP_PLAY_PAUSE)
            addAction(ACTION_PIP_NEXT)
            addAction(ACTION_PIP_PREV)
        }
        val flags = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            ContextCompat.RECEIVER_NOT_EXPORTED
        } else {
            0
        }
        ContextCompat.registerReceiver(
            this,
            pipActionReceiver!!,
            filter,
            flags
        )
    }

    private fun unregisterPipActionReceiver() {
        pipActionReceiver?.let {
            try { unregisterReceiver(it) } catch (_: Exception) {}
        }
        pipActionReceiver = null
    }

    /**
     * FIX: Use a single mutableStateOf for the deep link, scoped to the Activity.
     */
    val deepLinkMediaId = mutableStateOf<String?>(null)
    val openPlayerRequest = mutableStateOf<Pair<String, Int>?>(null)

    @Volatile
    var shouldAutoEnterPip: Boolean = false
        internal set

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        if (savedInstanceState != null) {
            savedInstanceState.getString("deep_link_media_id")?.let { deepLinkMediaId.value = it }
            val savedPlayerId = savedInstanceState.getString("open_player_media_id")
            if (!savedPlayerId.isNullOrBlank()) {
                val savedEpIdx = savedInstanceState.getInt("open_player_ep_idx", 0)
                openPlayerRequest.value = savedPlayerId to savedEpIdx.coerceAtLeast(0)
            }
        } else {
            handleDeepLink(intent)
        }
        if (intent?.getBooleanExtra("open_update_dialog", false) == true) {
            com.streamhub.app.data.AppUpdateManager.requestUpdatePrompt()
        }
        registerPipActionReceiver()
        com.streamhub.app.data.NetworkMonitor.init(this)

        @OptIn(ExperimentalMaterial3WindowSizeClassApi::class)
        setContent {
            val windowSizeClass = calculateWindowSizeClass(this)
            StreamHubTheme {
                StreamHubApp(
                    deepLinkMediaId = deepLinkMediaId,
                    openPlayerRequest = openPlayerRequest,
                    windowSizeClass = windowSizeClass
                )
            }
        }

        // FIX: Defer notification permission request until AFTER first frame renders.
        // Asking during onCreate blocks the splash animation and confuses users.
        window.decorView.post {
            requestNotificationPermissionIfNeeded()
        }
    }

    override fun onDestroy() {
        super.onDestroy()
        unregisterPipActionReceiver()
    }

    /**
     * FIX: Separate method — only asks for permission if not already granted,
     * and only after the first frame is rendered (via decorView.post).
     */
    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return
        if (checkSelfPermission(android.Manifest.permission.POST_NOTIFICATIONS) ==
            android.content.pm.PackageManager.PERMISSION_GRANTED) return
        try {
            requestPermissions(
                arrayOf(android.Manifest.permission.POST_NOTIFICATIONS),
                NOTIFICATION_PERMISSION_REQUEST_CODE
            )
        } catch (e: Exception) {
            Log.w(TAG, "Notification permission request failed: ${e.message}")
        }
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putString("deep_link_media_id", deepLinkMediaId.value)
        openPlayerRequest.value?.let { (mediaId, epIdx) ->
            outState.putString("open_player_media_id", mediaId)
            outState.putInt("open_player_ep_idx", epIdx)
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        // FIX: setIntent so subsequent onResume can re-read it if needed.
        setIntent(intent)
        handleDeepLink(intent)
        if (intent.getBooleanExtra("open_update_dialog", false)) {
            com.streamhub.app.data.AppUpdateManager.requestUpdatePrompt()
        }
    }

    private fun isValidDeepLinkId(id: String?): Boolean {
        if (id.isNullOrBlank()) return false
        if (id.contains("..") || id.contains('/')) return false
        return id.matches(Regex("^[a-zA-Z0-9_.:-]{1,160}$"))
    }

    private fun handleDeepLink(intent: Intent?) {
        if (intent == null) return
        if (intent.action == Intent.ACTION_VIEW) {
            val uri = intent.data ?: return
            if (uri.scheme == "streamhub" && uri.host == "player") {
                val mediaId = uri.lastPathSegment
                val epIdx = uri.getQueryParameter("ep")?.toIntOrNull() ?: com.streamhub.app.player.PlayerHolder.currentEpisodeIndex
                if (isValidDeepLinkId(mediaId)) {
                    openPlayerRequest.value = mediaId!! to epIdx.coerceAtLeast(0)
                } else {
                    Log.w(TAG, "Invalid player deep link mediaId rejected: $mediaId")
                }
                return
            }
            if (uri.scheme != "streamhub" || uri.host != "media") return
            val mediaId = uri.lastPathSegment
            if (!isValidDeepLinkId(mediaId)) {
                Log.w(TAG, "Invalid deep link mediaId rejected: $mediaId")
                return
            }
            Log.d(TAG, "Deep link: streamhub://media/$mediaId")
            // FIX: Only update if different — prevents re-navigation when the same deep link
            // is delivered twice (e.g. via onNewIntent after onCreate already handled it).
            if (deepLinkMediaId.value != mediaId) {
                deepLinkMediaId.value = mediaId
            }
            return
        }

        // Notification tap fallback when launched with extras instead of ACTION_VIEW
        val extraMediaId = intent.getStringExtra("mediaId")?.trim()
        if (!extraMediaId.isNullOrBlank() && isValidDeepLinkId(extraMediaId)) {
            if (deepLinkMediaId.value != extraMediaId) {
                deepLinkMediaId.value = extraMediaId
            }
            return
        }

        val actionType = intent.getStringExtra("broadcast_action_type")?.trim()
        val actionTarget = intent.getStringExtra("broadcast_action_target")?.trim()
        if (!actionType.isNullOrBlank() && !actionTarget.isNullOrBlank()) {
            when (actionType) {
                "WATCH" -> if (isValidDeepLinkId(actionTarget) && deepLinkMediaId.value != actionTarget) {
                    deepLinkMediaId.value = actionTarget
                }
                "LINK" -> {
                    val isUnlocked = com.streamhub.app.data.AccessGateManager.isUnlocked.value
                    val isTrusted = com.streamhub.app.data.NotificationAlertManager.isTrustedBroadcastLink(this, actionTarget)
                    if (isUnlocked && isTrusted && actionTarget.lowercase().startsWith("https://")) {
                        runCatching {
                            startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(actionTarget)))
                        }.onFailure { e -> Log.w(TAG, "Failed to open broadcast link: ${e.message}") }
                    } else {
                        Log.w(TAG, "Blocked untrusted or gated broadcast LINK intent")
                    }
                }
            }
        }
    }

    /**
     * Optional callback set by PlayerScreen to intercept hardware volume keys (+/-)
     * and handle them internally without popping up the Android system volume UI.
     */
    var onVolumeKeyEvent: ((delta: Int) -> Boolean)? = null

    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        if (onVolumeKeyEvent != null) {
            when (event.keyCode) {
                KeyEvent.KEYCODE_VOLUME_UP -> {
                    if (event.action == KeyEvent.ACTION_DOWN) {
                        onVolumeKeyEvent?.invoke(1)
                    }
                    return true
                }
                KeyEvent.KEYCODE_VOLUME_DOWN -> {
                    if (event.action == KeyEvent.ACTION_DOWN) {
                        onVolumeKeyEvent?.invoke(-1)
                    }
                    return true
                }
            }
        }
        return super.dispatchKeyEvent(event)
    }

    /**
     * Called when the user leaves the activity (presses Home, recents, etc.).
     * If we are currently on the Player route and the player is actively playing,
     * enter PiP automatically. This matches YouTube/Netflix behavior.
     */
    override fun onUserLeaveHint() {
        super.onUserLeaveHint()
        val player = StreamPlayerViewModel.currentPlayer ?: return
        val isActiveIntent = player.playWhenReady && player.playbackState != androidx.media3.common.Player.STATE_ENDED
        if (!isActiveIntent) return

        if (shouldAutoEnterPip && Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            try {
                val params = buildPipParams(autoEnter = true)
                enterPictureInPictureMode(params)
            } catch (e: Exception) {
                Log.w(TAG, "PiP entry failed: ${e.message}")
            }
        } else if (!com.streamhub.app.player.PlayerHolder.isBackgroundAudioActive) {
            // When auto-PiP and Background Audio are both disabled, leaving the app auto-pauses playback.
            player.pause()
        }
    }

    /**
     * Dynamically updates Android 12+ system-level PiP auto-enter behavior.
     * When enabled = true (playing video in PlayerScreen), enables system auto-PiP.
     * When enabled = false (paused or exiting PlayerScreen), explicitly disables auto-PiP
     * so navigating back to Details/Home and pressing Home will NEVER enter PiP.
     */
    fun updatePipAutoEnter(enabled: Boolean) {
        shouldAutoEnterPip = enabled
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            try {
                if (enabled) {
                    val params = buildPipParams(autoEnter = true)
                    setPictureInPictureParams(params)
                } else {
                    val disabledParams = PictureInPictureParams.Builder()
                        .setAutoEnterEnabled(false)
                        .build()
                    setPictureInPictureParams(disabledParams)
                }
            } catch (e: Exception) {
                Log.w(TAG, "Failed to update PiP auto-enter params: ${e.message}")
            }
        }
    }

    /**
     * FIX: Build PiP params with custom RemoteActions for play/pause, next, prev.
     * These appear as buttons in the PiP window — matching YouTube/Netflix behavior.
     */
    @androidx.annotation.RequiresApi(Build.VERSION_CODES.O)
    fun buildPipParams(autoEnter: Boolean = true): PictureInPictureParams {
        val player = StreamPlayerViewModel.currentPlayer
        val videoSize = player?.videoSize
        val ratio = if (videoSize != null && videoSize.width > 0 && videoSize.height > 0) {
            val w = videoSize.width.toFloat()
            val h = videoSize.height.toFloat()
            val r = (w / h).coerceIn(0.42f, 2.39f)
            Rational((r * 1000).toInt(), 1000)
        } else {
            Rational(16, 9)
        }

        val builder = PictureInPictureParams.Builder()
            .setAspectRatio(ratio)

        // FIX: On Android 8-11, set source rect hint so the system knows the exact
        // video bounds — prevents the "black shape" cropping artifact.
        try {
            // Use the player's video size as the source rect hint
            if (videoSize != null && videoSize.width > 0 && videoSize.height > 0) {
                val sourceRect = android.graphics.Rect(0, 0, videoSize.width, videoSize.height)
                builder.setSourceRectHint(sourceRect)
            }
        } catch (_: Exception) {}

        // FIX: Add custom RemoteActions for play/pause, next, prev
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val actions = mutableListOf<RemoteAction>()

            // Previous button
            val prevIntent = PendingIntent.getBroadcast(
                this, 1,
                Intent(ACTION_PIP_PREV).setPackage(packageName),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            actions.add(
                RemoteAction(
                    Icon.createWithResource(this, android.R.drawable.ic_media_previous),
                    "Previous",
                    "Previous episode",
                    prevIntent
                )
            )

            // Play/Pause button — strictly bound to playWhenReady
            val isPlaying = player?.playWhenReady == true && player.playbackState != androidx.media3.common.Player.STATE_ENDED
            val playPauseDrawable = if (isPlaying) android.R.drawable.ic_media_pause else android.R.drawable.ic_media_play
            val playPauseIntent = PendingIntent.getBroadcast(
                this, 2,
                Intent(ACTION_PIP_PLAY_PAUSE).setPackage(packageName),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            actions.add(
                RemoteAction(
                    Icon.createWithResource(this, playPauseDrawable),
                    if (isPlaying) "Pause" else "Play",
                    "Play or pause",
                    playPauseIntent
                )
            )

            // Next button
            val nextIntent = PendingIntent.getBroadcast(
                this, 3,
                Intent(ACTION_PIP_NEXT).setPackage(packageName),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            actions.add(
                RemoteAction(
                    Icon.createWithResource(this, android.R.drawable.ic_media_next),
                    "Next",
                    "Next episode",
                    nextIntent
                )
            )

            builder.setActions(actions)
        }

        // FIX: On Android 12+, enable auto-enter so PiP transitions are seamless ONLY when requested.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            builder.setAutoEnterEnabled(autoEnter)
            builder.setSeamlessResizeEnabled(autoEnter)
        }

        return builder.build()
    }

    @androidx.annotation.RequiresApi(Build.VERSION_CODES.O)
    override fun onPictureInPictureModeChanged(isInPictureInPictureMode: Boolean, newConfig: Configuration) {
        super.onPictureInPictureModeChanged(isInPictureInPictureMode, newConfig)
        Log.d(TAG, "PiP mode changed: isInPip=$isInPictureInPictureMode")
        if (isInPictureInPictureMode) {
            // Disable auto-PiP re-entry while already in PiP
            shouldAutoEnterPip = false
        } else {
            // Returned from PiP mode to fullscreen/normal mode.
            // Check if player is still actively playing and restore/disable auto-enter accordingly.
            val player = StreamPlayerViewModel.currentPlayer
            val isActiveIntent = player?.playWhenReady == true && player.playbackState != androidx.media3.common.Player.STATE_ENDED
            updatePipAutoEnter(isActiveIntent)
        }
    }
}

@OptIn(ExperimentalMaterial3WindowSizeClassApi::class)
@Composable
fun StreamHubApp(
    deepLinkMediaId: androidx.compose.runtime.MutableState<String?>? = null,
    openPlayerRequest: androidx.compose.runtime.MutableState<Pair<String, Int>?>? = null,
    windowSizeClass: WindowSizeClass
) {
    val navController = rememberNavController()
    val repository = remember { CatalogRepository.getInstance() }

    LaunchedEffect(Unit) {
        repository.connect()
    }

    val navBackStackEntry by navController.currentBackStackEntryAsState()
    val currentRoute = navBackStackEntry?.destination?.route
    val isAccessKeyUnlockedFlow by com.streamhub.app.data.AccessGateManager.isUnlocked.collectAsState()
    val isAdminUnlockedFlow by com.streamhub.app.data.AdminManager.isAdminMode.collectAsState()
    val canHandleDeepLinks = (isAccessKeyUnlockedFlow || isAdminUnlockedFlow) &&
        currentRoute != null && currentRoute != Screen.Splash.route

    // FIX: Handle deep link with retry & gate behind splash + AccessGate unlock so
    // navigation neither gets wiped by Splash's popUpTo nor pushed under AccessGateOverlay.
    LaunchedEffect(deepLinkMediaId?.value, canHandleDeepLinks) {
        val mediaId = deepLinkMediaId?.value ?: return@LaunchedEffect
        if (!canHandleDeepLinks) return@LaunchedEffect
        // Wait up to 10 seconds for catalog to load before navigating.
        var attempts = 0
        while (repository.catalogState.value is CatalogState.Loading && attempts < 20) {
            delay(500L)
            attempts++
        }
        if (attempts >= 20) {
            Log.w("StreamHubApp", "Catalog still loading after 10s — navigating anyway with deep link $mediaId")
        }
        navController.navigate(Screen.Details.createRoute(mediaId)) {
            launchSingleTop = true
        }
        deepLinkMediaId.value = null  // Consumed
    }

    LaunchedEffect(openPlayerRequest?.value, canHandleDeepLinks) {
        val (mediaId, epIdx) = openPlayerRequest?.value ?: return@LaunchedEffect
        if (!canHandleDeepLinks) return@LaunchedEffect
        if (!mediaId.startsWith("offline:")) {
            var attempts = 0
            while (repository.catalogState.value is CatalogState.Loading && attempts < 20) {
                delay(500L)
                attempts++
            }
        }
        val currentEntry = navController.currentBackStackEntry
        val activeRoute = currentEntry?.destination?.route
        val currentPlayerMediaId = currentEntry?.arguments?.getString("mediaId")?.let { raw ->
            runCatching { java.net.URLDecoder.decode(raw, "UTF-8") }.getOrDefault(raw)
        }
        val currentPlayerEpIdx = currentEntry?.arguments?.getInt("episodeIndex")
        if (activeRoute == Screen.Player.route) {
            if (currentPlayerMediaId != mediaId || currentPlayerEpIdx != epIdx) {
                navController.navigate(Screen.Player.createRoute(mediaId, epIdx)) {
                    popUpTo(Screen.Player.route) { inclusive = true }
                    launchSingleTop = true
                }
            }
        } else {
            navController.navigate(Screen.Player.createRoute(mediaId, epIdx)) {
                launchSingleTop = true
            }
        }
        openPlayerRequest.value = null
    }

    val bottomBarScreens = remember {
        listOf(
            Screen.Home,
            Screen.Search,
            Screen.Downloads,
            Screen.MyList,
            Screen.Profile
        )
    }

    val isAccessKeyUnlocked by com.streamhub.app.data.AccessGateManager.isUnlocked.collectAsState()
    val isAdminMode by com.streamhub.app.data.AdminManager.isAdminMode.collectAsState()

    val isAppUnlocked = isAccessKeyUnlocked || isAdminMode
    val showBottomBar = bottomBarScreens.any { it.route == currentRoute }

    fun safeNavigate(route: String, builder: androidx.navigation.NavOptionsBuilder.() -> Unit = {}) {
        val state = navController.currentBackStackEntry?.lifecycle?.currentState
        if (state == null || state == Lifecycle.State.RESUMED) {
            navController.navigate(route) {
                launchSingleTop = true
                builder()
            }
        }
    }

    fun safePopBack() {
        if (navController.currentBackStackEntry?.lifecycle?.currentState == Lifecycle.State.RESUMED) {
            navController.popBackStack()
        }
    }

    val safePlayEpisode: (com.streamhub.app.data.models.MediaItem, Int) -> Unit = { media, episodeIndex ->
        if (navController.currentBackStackEntry?.lifecycle?.currentState == Lifecycle.State.RESUMED) {
            com.streamhub.app.player.StreamPreloadManager.cancelDetailsPrewarm()
            navController.navigate(Screen.Player.createRoute(media.id, episodeIndex)) {
                launchSingleTop = true
            }
        }
    }

    val playViaDetails: (com.streamhub.app.data.models.MediaItem, Int) -> Unit = { media, episodeIndex ->
        if (navController.currentBackStackEntry?.lifecycle?.currentState == Lifecycle.State.RESUMED) {
            com.streamhub.app.player.StreamPreloadManager.cancelDetailsPrewarm()
            if (!media.id.startsWith("offline:")) {
                navController.navigate(Screen.Details.createRoute(media.id, episodeIndex)) {
                    launchSingleTop = true
                }
            }
            navController.navigate(Screen.Player.createRoute(media.id, episodeIndex)) {
                launchSingleTop = true
            }
        }
    }

    Box(modifier = Modifier.fillMaxSize()) {
        AdaptiveNavShell(
            windowSizeClass = windowSizeClass,
            navController = navController,
            bottomBarScreens = bottomBarScreens,
            modifier = Modifier
                .fillMaxSize()
                .then(
                    if (!isAppUnlocked && currentRoute != Screen.Splash.route) {
                        Modifier.blur(14.dp)
                    } else {
                        Modifier
                    }
                )
        ) { navContentModifier ->
            NavHost(
                navController = navController,
                startDestination = Screen.Splash.route,
                modifier = navContentModifier,
                enterTransition = {
                    slideInHorizontally(
                        initialOffsetX = { (it * 0.10f).toInt() },
                        animationSpec = tween(280, easing = FastOutSlowInEasing)
                    ) + fadeIn(animationSpec = tween(280))
                },
                exitTransition = {
                    slideOutHorizontally(
                        targetOffsetX = { -(it * 0.10f).toInt() },
                        animationSpec = tween(280, easing = FastOutSlowInEasing)
                    ) + fadeOut(animationSpec = tween(280))
                },
                popEnterTransition = {
                    slideInHorizontally(
                        initialOffsetX = { -(it * 0.10f).toInt() },
                        animationSpec = tween(280, easing = FastOutSlowInEasing)
                    ) + fadeIn(animationSpec = tween(280))
                },
                popExitTransition = {
                    slideOutHorizontally(
                        targetOffsetX = { (it * 0.10f).toInt() },
                        animationSpec = tween(280, easing = FastOutSlowInEasing)
                    ) + fadeOut(animationSpec = tween(280))
                }
            ) {
            composable(
                route = Screen.Splash.route,
                enterTransition = { fadeIn(animationSpec = tween(300)) },
                exitTransition = {
                    fadeOut(animationSpec = tween(400, easing = FastOutSlowInEasing)) +
                    scaleOut(targetScale = 1.05f, animationSpec = tween(400, easing = FastOutSlowInEasing))
                }
            ) {
                SplashScreen(
                    repository = repository,
                    onSplashFinished = {
                        navController.navigate(Screen.Home.route) {
                            popUpTo(Screen.Splash.route) { inclusive = true }
                        }
                    }
                )
            }

            composable(
                route = Screen.Home.route,
                enterTransition = {
                    if (initialState.destination.route == Screen.Splash.route) {
                        fadeIn(animationSpec = tween(400, easing = FastOutSlowInEasing))
                    } else {
                        slideInHorizontally(
                            initialOffsetX = { (it * 0.10f).toInt() },
                            animationSpec = tween(280, easing = FastOutSlowInEasing)
                        ) + fadeIn(animationSpec = tween(280))
                    }
                }
            ) {
                HomeScreen(
                    repository = repository,
                    onMediaClick = { media ->
                        com.streamhub.app.data.api.MetadataFetchManager.prewarmExtendedDetails(media)
                        navController.navigate(Screen.Details.createRoute(media.id)) { launchSingleTop = true }
                    },
                    onPlayEpisode = playViaDetails,
                    onNavigateToHistory = {
                        navController.navigate(Screen.History.route)
                    },
                    onNavigateToDownloads = {
                        navController.navigate(Screen.Downloads.route) { launchSingleTop = true }
                    },
                    onNavigateToAdmin = {
                        navController.navigate(Screen.Admin.route)
                    },
                    onNavigateToNotifications = {
                        navController.navigate(Screen.NotificationsInbox.route) { launchSingleTop = true }
                    }
                )
            }

            composable(Screen.Search.route) {
                SearchScreen(
                    repository = repository,
                    onMediaClick = { media ->
                        com.streamhub.app.data.api.MetadataFetchManager.prewarmExtendedDetails(media)
                        navController.navigate(Screen.Details.createRoute(media.id)) { launchSingleTop = true }
                    },
                    onPlayEpisode = playViaDetails,
                    onNavigateToNotifications = {
                        navController.navigate(Screen.NotificationsInbox.route) { launchSingleTop = true }
                    }
                )
            }

            composable(Screen.Downloads.route) {
                DownloadsScreen(
                    onPlayEpisode = safePlayEpisode,
                    onNavigateToStorage = {
                        navController.navigate(Screen.StorageManagement.route)
                    },
                    onFindContent = {
                        navController.navigate(Screen.Search.route) {
                            launchSingleTop = true
                        }
                    },
                    onNavigateToNotifications = {
                        navController.navigate(Screen.NotificationsInbox.route) { launchSingleTop = true }
                    }
                )
            }

            composable(Screen.MyList.route) {
                MyListScreen(
                    repository = repository,
                    onMediaClick = { media ->
                        com.streamhub.app.data.api.MetadataFetchManager.prewarmExtendedDetails(media)
                        navController.navigate(Screen.Details.createRoute(media.id)) { launchSingleTop = true }
                    },
                    onExploreClick = {
                        navController.navigate(Screen.Search.route) { launchSingleTop = true }
                    },
                    onNavigateToNotifications = {
                        navController.navigate(Screen.NotificationsInbox.route) { launchSingleTop = true }
                    }
                )
            }

            composable(Screen.Profile.route) {
                ProfileScreen(
                    onNavigateToMyProfile = {
                        safeNavigate(Screen.MyProfile.route)
                    },
                    onNavigateToSettings = {
                        safeNavigate(Screen.Settings.route)
                    },
                    onNavigateToHistory = {
                        safeNavigate(Screen.History.route)
                    },
                    onNavigateToStorage = {
                        safeNavigate(Screen.StorageManagement.route)
                    },
                    onOpenAdminPanel = {
                        safeNavigate(Screen.Admin.route)
                    },
                    onNavigateToAbout = {
                        safeNavigate(Screen.About.route)
                    },
                    onNavigateToMyList = {
                        safeNavigate(Screen.MyList.route) {
                            popUpTo(navController.graph.findStartDestination().id) {
                                saveState = true
                            }
                            restoreState = true
                        }
                    },
                    onNavigateToBroadcastStudio = {
                        safeNavigate(Screen.BroadcastAnnouncement.route)
                    },
                    onNavigateToLinkedDevices = {
                        safeNavigate(Screen.LinkedDevices.route)
                    }
                )
            }

            composable(Screen.LinkedDevices.route) {
                com.streamhub.app.ui.screens.profile.LinkedDevicesScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.MyProfile.route) {
                MyProfileScreen(
                    onBackClick = ::safePopBack,
                    onNavigateToEditProfile = { safeNavigate(Screen.EditProfile.route) },
                    onNavigateToHistory = { safeNavigate(Screen.History.route) },
                    onNavigateToMyList = {
                        safeNavigate(Screen.MyList.route) {
                            popUpTo(navController.graph.findStartDestination().id) { saveState = true }
                            restoreState = true
                        }
                    }
                )
            }

            composable(Screen.EditProfile.route) {
                EditProfileScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.About.route) {
                AboutScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.History.route) {
                HistoryScreen(
                    repository = repository,
                    onBackClick = ::safePopBack,
                    onMediaClick = { media ->
                        safeNavigate(Screen.Details.createRoute(media.id))
                    },
                    onPlayEpisode = playViaDetails
                )
            }

            composable(Screen.StorageManagement.route) {
                StorageManagementScreen(
                    onBackClick = ::safePopBack,
                    onNavigateToDownloads = {
                        safeNavigate(Screen.Downloads.route)
                    }
                )
            }

            composable(Screen.BroadcastAnnouncement.route) {
                BroadcastAnnouncementScreen(
                    onBackClick = ::safePopBack,
                    repository = repository,
                    onMediaClick = { mediaItem ->
                        safeNavigate(Screen.Details.createRoute(mediaItem.id))
                    }
                )
            }

            composable(Screen.Admin.route) {
                com.streamhub.app.ui.components.AdminEditorDialog(
                    onDismiss = ::safePopBack,
                    onSave = { item ->
                        repository.saveMediaItem(item)
                        safePopBack()
                    }
                )
            }

            composable(Screen.AdminTools.route) {
                com.streamhub.app.ui.components.AdminToolsDialog(
                    onDismiss = ::safePopBack
                )
            }

            composable(Screen.Settings.route) {
                SettingsScreen(
                    onBackClick = ::safePopBack,
                    onNavigateToAppearance = {
                        safeNavigate(Screen.AppearanceSettings.route)
                    },
                    onNavigateToVideoSettings = {
                        safeNavigate(Screen.VideoSettings.route)
                    },
                    onNavigateToGestures = {
                        safeNavigate(Screen.GestureSettings.route)
                    },
                    onNavigateToAudio = {
                        safeNavigate(Screen.AudioSettings.route)
                    },
                    onNavigateToAdvanced = {
                        safeNavigate(Screen.AdvancedSettings.route)
                    },
                    onNavigateToStorage = {
                        safeNavigate(Screen.StorageManagement.route)
                    }
                )
            }

            composable(Screen.AppearanceSettings.route) {
                com.streamhub.app.ui.screens.settings.AppearancePreferencesScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.NotificationSettings.route) {
                com.streamhub.app.ui.screens.settings.NotificationPreferencesScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.NotificationsInbox.route) {
                com.streamhub.app.ui.screens.notifications.NotificationsInboxScreen(
                    repository = repository,
                    onBackClick = ::safePopBack,
                    onMediaClick = { media ->
                        com.streamhub.app.data.api.MetadataFetchManager.prewarmExtendedDetails(media)
                        safeNavigate(Screen.Details.createRoute(media.id))
                    },
                    onPlayEpisode = playViaDetails
                )
            }

            composable(Screen.VideoSettings.route) {
                VideoSettingsScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.GestureSettings.route) {
                com.streamhub.app.ui.screens.settings.GesturePreferencesScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.AudioSettings.route) {
                com.streamhub.app.ui.screens.settings.AudioPreferencesScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(Screen.AdvancedSettings.route) {
                com.streamhub.app.ui.screens.settings.AdvancedPreferencesScreen(
                    onBackClick = ::safePopBack
                )
            }

            composable(
                route = Screen.Details.route,
                arguments = listOf(
                    navArgument("mediaId") { type = NavType.StringType },
                    navArgument("episodeIndex") {
                        type = NavType.IntType
                        defaultValue = -1
                    }
                )
            ) { backStackEntry ->
                val rawMediaId = backStackEntry.arguments?.getString("mediaId") ?: ""
                val mediaId = runCatching { java.net.URLDecoder.decode(rawMediaId, "UTF-8") }.getOrDefault(rawMediaId)
                val initialEpisodeIndex = backStackEntry.arguments?.getInt("episodeIndex") ?: -1
                DetailsScreen(
                    mediaId = mediaId,
                    initialEpisodeIndex = initialEpisodeIndex,
                    repository = repository,
                    onBackClick = ::safePopBack,
                    onPlayEpisode = safePlayEpisode,
                    onMediaClick = { media ->
                        safeNavigate(Screen.Details.createRoute(media.id)) {
                            popUpTo(Screen.Details.route) { inclusive = true }
                        }
                    }
                )
            }

            composable(
                route = Screen.Player.route,
                arguments = listOf(
                    navArgument("mediaId") { type = NavType.StringType },
                    navArgument("episodeIndex") { type = NavType.IntType }
                ),
                enterTransition = {
                    scaleIn(initialScale = 0.94f, animationSpec = tween(320, easing = FastOutSlowInEasing)) + fadeIn(animationSpec = tween(320))
                },
                exitTransition = {
                    scaleOut(targetScale = 0.94f, animationSpec = tween(260, easing = FastOutSlowInEasing)) + fadeOut(animationSpec = tween(260))
                },
                popEnterTransition = {
                    scaleIn(initialScale = 0.94f, animationSpec = tween(320, easing = FastOutSlowInEasing)) + fadeIn(animationSpec = tween(320))
                },
                popExitTransition = {
                    scaleOut(targetScale = 0.94f, animationSpec = tween(260, easing = FastOutSlowInEasing)) + fadeOut(animationSpec = tween(260))
                }
            ) { backStackEntry ->
                val activity = androidx.compose.ui.platform.LocalContext.current as? MainActivity
                val playerViewModel: StreamPlayerViewModel = viewModel()
                val playerRouteScope = rememberCoroutineScope()
                DisposableEffect(playerViewModel, activity) {
                    val collectJob = playerRouteScope.launch {
                        playerViewModel.uiState
                            .map { it.isPlaying }
                            .distinctUntilChanged()
                            .collect { isPlaying ->
                                val autoPip = com.streamhub.app.data.PlayerSettingsManager.settingsFlow.value.autoPiPOnNavigation
                                activity?.updatePipAutoEnter(isPlaying && autoPip)
                            }
                    }
                    onDispose {
                        collectJob.cancel()
                        activity?.updatePipAutoEnter(false)
                    }
                }
                val rawMediaId = backStackEntry.arguments?.getString("mediaId") ?: ""
                val mediaId = runCatching { java.net.URLDecoder.decode(rawMediaId, "UTF-8") }.getOrDefault(rawMediaId)
                val episodeIndex = backStackEntry.arguments?.getInt("episodeIndex") ?: 0
                val catalogState by repository.catalogState.collectAsState()
                val catalog by repository.mediaCatalog.collectAsState()
                val downloadsList by com.streamhub.app.data.DownloadManager.downloads.collectAsState()

                // FIX: Handle offline playback — if mediaId starts with "offline:", construct
                // a complete MediaItem containing all downloaded episodes for this show in sequence.
                // This enables continuous offline binge auto-advance and unifies watch history.
                val mediaItem = remember(mediaId, catalog, downloadsList) {
                    if (mediaId.startsWith("offline:")) {
                        val raw = mediaId.removePrefix("offline:")
                        val parts = raw.split(":")
                        val realMediaId = parts.getOrNull(0) ?: ""
                        val showDownloads = downloadsList
                            .filter { it.mediaId == realMediaId && it.isCompleted }
                            .sortedBy { it.episodeIndex }

                        if (showDownloads.isNotEmpty()) {
                            val catalogMatch = catalog.firstOrNull { it.id == realMediaId }
                            val playlist = showDownloads.map { dl ->
                                val origEp = catalogMatch?.episodes?.getOrNull(dl.episodeIndex)
                                (origEp ?: com.streamhub.app.data.models.Episode(
                                    episodeNumber = dl.episodeIndex + 1,
                                    title = dl.episodeTitle
                                )).copy(streamUrl = dl.localFilePath)
                            }
                            val first = showDownloads.first()
                            if (catalogMatch != null) {
                                catalogMatch.copy(episodes = playlist)
                            } else {
                                val existingHistory = com.streamhub.app.data.WatchHistoryManager.getProgress(realMediaId)
                                val mediaType = existingHistory?.mediaType?.ifBlank { null }
                                    ?: if (showDownloads.size > 1 || showDownloads.any { it.episodeIndex > 0 }) "SERIES" else "MOVIE"
                                MediaItem(
                                    id = realMediaId,
                                    title = first.mediaTitle,
                                    posterUrl = first.posterUrl,
                                    type = mediaType,
                                    category = mediaType,
                                    episodes = playlist
                                )
                            }
                        } else {
                            null
                        }
                    } else {
                        catalog.firstOrNull { 
                            it.id == mediaId ||
                            (it.tmdbId.isNotBlank() && (it.tmdbId == mediaId || it.tmdbId == mediaId.removePrefix("tmdb_rec_").removePrefix("tmdb_"))) ||
                            (it.anilistId.isNotBlank() && (it.anilistId == mediaId || it.anilistId == mediaId.removePrefix("anilist_rec_").removePrefix("mal_rec_").removePrefix("mal_"))) ||
                            (it.title.isNotBlank() && (it.title.equals(mediaId, ignoreCase = true) || it.title.replace(":", "").equals(mediaId.replace(":", ""), ignoreCase = true)))
                        }
                    }
                }

                val resolvedEpisodeIndex = remember(mediaId, episodeIndex, downloadsList) {
                    if (mediaId.startsWith("offline:")) {
                        val raw = mediaId.removePrefix("offline:")
                        val parts = raw.split(":")
                        val realMediaId = parts.getOrNull(0) ?: ""
                        val specificEpIdx = parts.getOrNull(1)?.toIntOrNull()
                        val showDownloads = downloadsList
                            .filter { it.mediaId == realMediaId && it.isCompleted }
                            .sortedBy { it.episodeIndex }

                        if (showDownloads.isEmpty()) {
                            0
                        } else if (specificEpIdx != null) {
                            val matched = showDownloads.indexOfFirst { it.episodeIndex == specificEpIdx }
                            if (matched >= 0) matched else 0
                        } else {
                            episodeIndex.coerceIn(0, (showDownloads.size - 1).coerceAtLeast(0))
                        }
                    } else {
                        episodeIndex
                    }
                }

                when {
                    catalogState is CatalogState.Loading && mediaItem == null -> {
                        PlayerLoadingScreen()
                    }
                    mediaItem == null -> {
                        PlayerNotFoundScreen(
                            onBackClick = ::safePopBack
                        )
                    }
                    else -> {
                        PlayerScreen(
                            mediaItem = mediaItem,
                            initialEpisodeIndex = resolvedEpisodeIndex,
                            viewModel = playerViewModel,
                            onBackClick = ::safePopBack
                        )
                    }
                }
            }
        }
        }
        if (currentRoute != Screen.Splash.route) {
            com.streamhub.app.ui.components.AccessGateOverlay(isUnlocked = isAppUnlocked)
        }
        if (currentRoute != Screen.Splash.route && !currentRoute.orEmpty().startsWith("player/")) {
            com.streamhub.app.ui.components.OfflineBanner(
                onNavigateToDownloads = {
                    navController.navigate(Screen.Downloads.route) {
                        launchSingleTop = true
                    }
                },
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .navigationBarsPadding()
                    .padding(bottom = if (showBottomBar) 84.dp else 16.dp)
            )
        }
        StreamHubToastHost()
    }
}

@Composable
private fun PlayerLoadingScreen() {
    Box(
        modifier = Modifier.fillMaxSize(),
        contentAlignment = Alignment.Center
    ) {
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center
        ) {
            com.streamhub.app.ui.components.ExpressiveLoadingIndicator(size = 48.dp, color = PrimaryRed)
            Text(
                text = "Loading media...",
                color = TextSecondary,
                fontSize = 14.sp,
                modifier = Modifier.padding(top = 16.dp)
            )
        }
    }
}

@Composable
private fun PlayerNotFoundScreen(onBackClick: () -> Unit) {
    Box(
        modifier = Modifier.fillMaxSize(),
        contentAlignment = Alignment.Center
    ) {
        Column(
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.Center
        ) {
            Text(
                text = "Media not found",
                color = TextPrimary,
                fontSize = 18.sp,
                fontWeight = FontWeight.Bold
            )
            Text(
                text = "This item may have been removed.",
                color = TextSecondary,
                fontSize = 14.sp,
                modifier = Modifier.padding(top = 8.dp, bottom = 24.dp)
            )
            Button(
                onClick = onBackClick,
                colors = ButtonDefaults.buttonColors(
                    containerColor = PrimaryRed
                )
            ) {
                Text("Go back", color = Color.White)
            }
        }
    }
}
