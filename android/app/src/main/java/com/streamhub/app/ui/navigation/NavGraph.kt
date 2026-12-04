package com.streamhub.app.ui.navigation

/**
 * =====================================================================================
 * WHAT IS THIS FILE?
 * =====================================================================================
 * NavGraph.kt defines the strongly-typed route definitions and navigation arguments
 * for StreamHub's Compose Navigation Graph.
 *
 * Key components:
 *  - Screen: Sealed class defining unique route strings for all app destinations
 *    (Home, Player, Details, MyList, Downloads, Search, Profile, Settings, About, Splash).
 * =====================================================================================
 */

import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Bookmark
import androidx.compose.material.icons.filled.Download
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Search
import androidx.compose.ui.graphics.vector.ImageVector

sealed class Screen(val route: String, val title: String, val icon: ImageVector? = null) {
    object Splash : Screen("splash", "Splash")
    object Home : Screen("home", "Home", Icons.Default.Home)
    object Search : Screen("search", "Explore", Icons.Default.Search)
    object Downloads : Screen("downloads", "Downloads", Icons.Default.Download)
    object MyList : Screen("mylist", "My List", Icons.Default.Bookmark)
    object Profile : Screen("profile", "Profile", Icons.Default.Person)
    object Settings : Screen("settings", "Settings")
    object VideoSettings : Screen("video-settings", "Video Settings")
    object AppearanceSettings : Screen("appearance-settings", "Appearance")
    object NotificationSettings : Screen("notification-settings", "Notifications")
    object NotificationsInbox : Screen("notifications-inbox", "Notifications")
    object GestureSettings : Screen("gesture-settings", "Gestures")
    object AudioSettings : Screen("audio-settings", "Audio & Sound")
    object AdvancedSettings : Screen("advanced-settings", "Advanced & Backup")
    object StorageManagement : Screen("storage-management", "Storage & Cache")
    object History : Screen("history", "Watch History")
    object Admin : Screen("admin", "Admin Panel")
    object AdminTools : Screen("admin-tools", "Studio Tools")
    object About : Screen("about", "About StreamHub")
    object MyProfile : Screen("my-profile", "My Profile")
    object EditProfile : Screen("edit-profile", "Edit Profile")
    object LinkedDevices : Screen("linked-devices", "Devices")
    object BroadcastAnnouncement : Screen("broadcast-announcement", "Broadcast Studio")
    
    object Details : Screen("details/{mediaId}?episodeIndex={episodeIndex}", "Details") {
        fun createRoute(mediaId: String, episodeIndex: Int = -1): String {
            val encoded = android.net.Uri.encode(mediaId)
            return if (episodeIndex >= 0) "details/$encoded?episodeIndex=$episodeIndex" else "details/$encoded"
        }
    }
    
    object Player : Screen("player/{mediaId}/{episodeIndex}", "Player") {
        fun createRoute(mediaId: String, episodeIndex: Int = 0) = "player/${android.net.Uri.encode(mediaId)}/$episodeIndex"
    }
}
