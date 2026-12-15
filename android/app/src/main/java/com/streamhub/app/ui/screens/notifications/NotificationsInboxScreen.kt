package com.streamhub.app.ui.screens.notifications

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Campaign
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.DoneAll
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.outlined.Campaign
import androidx.compose.material.icons.outlined.Notifications
import androidx.compose.material.icons.outlined.NotificationsActive
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import coil.compose.AsyncImage
import coil.request.ImageRequest
import com.streamhub.app.data.AppNotificationItem
import com.streamhub.app.data.NotificationAlertManager
import com.streamhub.app.data.NotificationInboxManager
import com.streamhub.app.data.models.MediaItem
import com.streamhub.app.data.repository.CatalogRepository
import com.streamhub.app.ui.components.ToastManager
import com.streamhub.app.ui.screens.settings.components.PreferenceCard
import com.streamhub.app.ui.screens.settings.components.PreferenceDivider
import com.streamhub.app.ui.screens.settings.components.PreferenceSwitchItem
import com.streamhub.app.ui.theme.BackgroundDark
import com.streamhub.app.ui.theme.TextPrimary
import com.streamhub.app.ui.theme.TextSecondary
import com.streamhub.app.ui.theme.ThemeManager
import com.streamhub.app.ui.theme.bouncyClickable
import com.streamhub.app.ui.theme.bouncyTouch

private data class InboxFilterChip(val key: String, val label: String, val count: Int)

@Composable
fun NotificationsInboxScreen(
    repository: CatalogRepository,
    onBackClick: () -> Unit,
    onMediaClick: (MediaItem) -> Unit,
    onPlayEpisode: (MediaItem, Int) -> Unit,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val isAmoled by ThemeManager.isAmoledBlack.collectAsState()
    val currentAccent by ThemeManager.currentAccent.collectAsState()
    val alertsEnabled by NotificationAlertManager.alertsEnabled.collectAsState()
    val broadcastAlertsEnabled by NotificationInboxManager.broadcastAlertsEnabled.collectAsState()
    val inboxItems by NotificationInboxManager.itemsFlow.collectAsState()
    val catalog by repository.mediaCatalog.collectAsState()

    var selectedCategory by rememberSaveable { mutableStateOf("ALL") }
    var searchQuery by rememberSaveable { mutableStateOf("") }
    var showClearAllConfirm by remember { mutableStateOf(false) }
    var isSystemNotificationsEnabled by remember {
        mutableStateOf(NotificationManagerCompat.from(context).areNotificationsEnabled())
    }
    val lifecycleOwner = androidx.lifecycle.compose.LocalLifecycleOwner.current
    DisposableEffect(lifecycleOwner) {
        NotificationInboxManager.pruneExpiredNow()
        val observer = androidx.lifecycle.LifecycleEventObserver { _, event ->
            if (event == androidx.lifecycle.Lifecycle.Event.ON_RESUME) {
                NotificationInboxManager.pruneExpiredNow()
                isSystemNotificationsEnabled = NotificationManagerCompat.from(context).areNotificationsEnabled()
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    val permissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission()
    ) { granted ->
        isSystemNotificationsEnabled = granted
        val sent = NotificationAlertManager.sendTestNotification(context)
        ToastManager.showToast(
            if (sent) "Test notification added to inbox & shade!"
            else "Test notification added to your inbox"
        )
    }

    // Preserve NEW state while viewing; mark seen on exit so Bell badge clears automatically
    DisposableEffect(Unit) {
        onDispose {
            NotificationInboxManager.markAllAsSeen()
        }
    }

    val catalogById = remember(catalog) { catalog.associateBy { it.id } }
    val unreadCount = remember(inboxItems) { inboxItems.count { !it.isSeen } }

    val filterChips = remember(inboxItems, unreadCount) {
        listOf(
            InboxFilterChip("ALL", "All", inboxItems.size),
            InboxFilterChip("UNREAD", "Unread", unreadCount),
            InboxFilterChip(
                NotificationInboxManager.CATEGORY_RELEASE,
                "Episodes",
                inboxItems.count { it.category == NotificationInboxManager.CATEGORY_RELEASE }
            ),
            InboxFilterChip(
                NotificationInboxManager.CATEGORY_BROADCAST,
                "Notices",
                inboxItems.count { it.category == NotificationInboxManager.CATEGORY_BROADCAST }
            ),
            InboxFilterChip(
                NotificationInboxManager.CATEGORY_SYSTEM,
                "System",
                inboxItems.count { it.category == NotificationInboxManager.CATEGORY_SYSTEM }
            )
        )
    }

    val visibleItems = remember(inboxItems, selectedCategory, searchQuery) {
        val q = searchQuery.trim().lowercase()
        inboxItems.filter { n ->
            val matchesCat = when (selectedCategory) {
                "ALL" -> true
                "UNREAD" -> !n.isSeen
                else -> n.category.equals(selectedCategory, ignoreCase = true)
            }
            if (!matchesCat) return@filter false
            if (q.isEmpty()) true
            else n.title.lowercase().contains(q) ||
                n.message.lowercase().contains(q) ||
                n.category.lowercase().contains(q)
        }
    }

    Column(
        modifier = modifier
            .fillMaxSize()
            .background(if (isAmoled) Color.Black else BackgroundDark)
            .statusBarsPadding()
            .navigationBarsPadding()
    ) {
        // 1. Clean Top App Bar
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 12.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Box(
                modifier = Modifier
                    .size(38.dp)
                    .bouncyTouch()
                    .clip(CircleShape)
                    .background(Color(0x18FFFFFF))
                    .border(1.dp, Color(0x28FFFFFF), CircleShape)
                    .clickable { onBackClick() },
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    imageVector = Icons.AutoMirrored.Filled.ArrowBack,
                    contentDescription = "Back",
                    tint = TextPrimary,
                    modifier = Modifier.size(19.dp)
                )
            }

            Spacer(modifier = Modifier.width(12.dp))

            Column(modifier = Modifier.weight(1f)) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Text(
                        text = "Notifications",
                        color = TextPrimary,
                        fontSize = 21.sp,
                        fontWeight = FontWeight.ExtraBold
                    )
                    if (unreadCount > 0) {
                        Box(
                            modifier = Modifier
                                .clip(CircleShape)
                                .background(Color(0x2AE50914))
                                .border(1.dp, Color(0x55E50914), CircleShape)
                                .padding(horizontal = 8.dp, vertical = 2.dp)
                        ) {
                            Text(
                                text = "$unreadCount new",
                                color = Color(0xFFFCA5A5),
                                fontSize = 10.sp,
                                fontWeight = FontWeight.Bold
                            )
                        }
                    }
                }
                Text(
                    text = "Episode drops, announcements & release alerts",
                    color = TextSecondary,
                    fontSize = 11.sp
                )
            }

            if (unreadCount > 0) {
                IconButton(
                    onClick = { NotificationInboxManager.markAllAsSeen() },
                    modifier = Modifier.bouncyTouch()
                ) {
                    Icon(
                        imageVector = Icons.Default.DoneAll,
                        contentDescription = "Mark all read",
                        tint = currentAccent.color,
                        modifier = Modifier.size(20.dp)
                    )
                }
            }

            if (inboxItems.isNotEmpty()) {
                Surface(
                    onClick = { showClearAllConfirm = true },
                    shape = CircleShape,
                    color = Color(0x24E50914),
                    border = BorderStroke(1.dp, Color(0x44E50914)),
                    modifier = Modifier.bouncyTouch()
                ) {
                    Text(
                        text = "Clear All",
                        color = Color(0xFFFCA5A5),
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold,
                        modifier = Modifier.padding(horizontal = 12.dp, vertical = 7.dp)
                    )
                }
            }
        }

        // 2. Scrollable Feed + Filter Chips + Alert Preferences
        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 28.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            // Category Filter Chips
            item(key = "filter_chips") {
                LazyRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    items(filterChips, key = { it.key }) { chip ->
                        val active = selectedCategory == chip.key
                        Surface(
                            onClick = { selectedCategory = chip.key },
                            shape = CircleShape,
                            color = if (active) currentAccent.color else Color(0xFF151722),
                            border = BorderStroke(
                                1.dp,
                                if (active) currentAccent.color else Color(0x24FFFFFF)
                            )
                        ) {
                            Row(
                                modifier = Modifier.padding(horizontal = 12.dp, vertical = 7.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(6.dp)
                            ) {
                                Text(
                                    text = chip.label,
                                    color = if (active) Color.White else TextSecondary,
                                    fontSize = 12.sp,
                                    fontWeight = if (active) FontWeight.Bold else FontWeight.SemiBold
                                )
                                Box(
                                    modifier = Modifier
                                        .clip(CircleShape)
                                        .background(Color(0x26FFFFFF))
                                        .padding(horizontal = 6.dp, vertical = 1.dp)
                                ) {
                                    Text(
                                        text = chip.count.toString(),
                                        color = if (active) Color.White else TextSecondary,
                                        fontSize = 10.sp,
                                        fontWeight = FontWeight.Bold
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Inline Search Filter when inbox has entries or search is non-empty
            if (inboxItems.isNotEmpty() || searchQuery.isNotEmpty()) {
                item(key = "inbox_search") {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(18.dp))
                            .background(Color(0xFF14161F))
                            .border(1.dp, Color(0x22FFFFFF), RoundedCornerShape(18.dp))
                            .padding(horizontal = 14.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Icon(
                            imageVector = Icons.Default.Search,
                            contentDescription = null,
                            tint = TextSecondary,
                            modifier = Modifier.size(16.dp)
                        )
                        Spacer(modifier = Modifier.width(8.dp))
                        Box(modifier = Modifier.weight(1f)) {
                            if (searchQuery.isEmpty()) {
                                Text(
                                    text = "Filter alerts or show titles...",
                                    color = TextSecondary.copy(alpha = 0.65f),
                                    fontSize = 13.sp
                                )
                            }
                            BasicTextField(
                                value = searchQuery,
                                onValueChange = { searchQuery = it },
                                singleLine = true,
                                textStyle = TextStyle(color = TextPrimary, fontSize = 13.sp),
                                cursorBrush = SolidColor(currentAccent.color),
                                modifier = Modifier.fillMaxWidth()
                            )
                        }
                        if (searchQuery.isNotEmpty()) {
                            Icon(
                                imageVector = Icons.Default.Close,
                                contentDescription = "Clear",
                                tint = TextSecondary,
                                modifier = Modifier
                                    .size(17.dp)
                                    .clickable { searchQuery = "" }
                            )
                        }
                    }
                }
            }

            // Empty State or Inbox Cards
            if (visibleItems.isEmpty()) {
                item(key = "empty_state") {
                    Surface(
                        shape = RoundedCornerShape(22.dp),
                        color = Color(0xFF14161F),
                        border = BorderStroke(1.dp, Color(0x20FFFFFF)),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(
                            modifier = Modifier.padding(horizontal = 24.dp, vertical = 34.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            Box(
                                modifier = Modifier
                                    .size(54.dp)
                                    .clip(CircleShape)
                                    .background(Color(0x18FFFFFF)),
                                contentAlignment = Alignment.Center
                            ) {
                                Icon(
                                    imageVector = Icons.Outlined.Notifications,
                                    contentDescription = null,
                                    tint = TextSecondary,
                                    modifier = Modifier.size(24.dp)
                                )
                            }
                            Text(
                                text = if (inboxItems.isEmpty()) "All caught up" else "No matching notifications",
                                color = TextPrimary,
                                fontSize = 16.sp,
                                fontWeight = FontWeight.Bold
                            )
                            Text(
                                text = if (inboxItems.isEmpty()) {
                                    "New episode releases for My List shows and announcements stay here until dismissed."
                                } else {
                                    "Try clearing your category filter or search query."
                                },
                                color = TextSecondary,
                                fontSize = 12.sp,
                                lineHeight = 17.sp
                            )
                            if (inboxItems.isNotEmpty()) {
                                Surface(
                                    onClick = {
                                        selectedCategory = "ALL"
                                        searchQuery = ""
                                    },
                                    shape = CircleShape,
                                    color = Color(0x1FFFFFFF)
                                ) {
                                    Text(
                                        text = "Show All Alerts",
                                        color = TextPrimary,
                                        fontSize = 12.sp,
                                        fontWeight = FontWeight.SemiBold,
                                        modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp)
                                    )
                                }
                            }
                        }
                    }
                }
            } else {
                items(visibleItems, key = { it.id }) { n ->
                    val media = catalogById[n.mediaId]
                    NotificationInboxCard(
                        item = n,
                        media = media,
                        accentColor = currentAccent.color,
                        onOpenDetails = {
                            NotificationInboxManager.markAsSeen(n.id)
                            media?.let(onMediaClick)
                        },
                        onPlayEpisode = { targetEpIndex ->
                            NotificationInboxManager.markAsSeen(n.id)
                            media?.let { m ->
                                val idx = if (targetEpIndex in m.episodes.indices) targetEpIndex
                                else (m.episodes.size - 1).coerceAtLeast(0)
                                onPlayEpisode(m, idx)
                            }
                        },
                        onDismiss = { NotificationInboxManager.dismissById(n.id) }
                    )
                }
            }

            // 3. Inline Alert Preferences & Test Dispatch (Parity with PC Control Dock)
            item(key = "alert_prefs_header") {
                Spacer(modifier = Modifier.height(6.dp))
                Text(
                    text = "ALERT CONTROLS",
                    color = currentAccent.color,
                    fontSize = 11.sp,
                    fontWeight = FontWeight.ExtraBold,
                    letterSpacing = 1.2.sp,
                    modifier = Modifier.padding(horizontal = 4.dp)
                )
            }

            item(key = "alert_prefs_card") {
                PreferenceCard {
                    PreferenceSwitchItem(
                        title = "Episode & Franchise Alerts",
                        subtitle = "Notify when My List shows get new episodes or franchise releases.",
                        checked = alertsEnabled,
                        onCheckedChange = { NotificationAlertManager.setAlertsEnabled(context, it) },
                        icon = Icons.Outlined.NotificationsActive,
                        iconTint = currentAccent.color,
                        accentColor = currentAccent.color
                    )
                    PreferenceDivider()
                    PreferenceSwitchItem(
                        title = "Edge Announcements",
                        subtitle = "Show Cloudflare broadcast banners & inbox notices.",
                        checked = broadcastAlertsEnabled,
                        onCheckedChange = { NotificationInboxManager.setBroadcastAlertsEnabled(it) },
                        icon = Icons.Outlined.Campaign,
                        iconTint = Color(0xFF60A5FA),
                        accentColor = currentAccent.color
                    )
                    Column(modifier = Modifier.padding(horizontal = 16.dp, vertical = 12.dp)) {
                        Button(
                            onClick = {
                                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
                                    ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                                ) {
                                    permissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                                } else {
                                    val sent = NotificationAlertManager.sendTestNotification(context)
                                    ToastManager.showToast(
                                        if (sent) "Test notification added to inbox & shade!"
                                        else "Test notification added to your inbox"
                                    )
                                }
                            },
                            colors = ButtonDefaults.buttonColors(
                                containerColor = currentAccent.color,
                                contentColor = Color.White
                            ),
                            shape = RoundedCornerShape(24.dp),
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(44.dp)
                                .bouncyTouch()
                        ) {
                            Icon(
                                imageVector = Icons.Outlined.Notifications,
                                contentDescription = null,
                                modifier = Modifier.size(18.dp)
                            )
                            Spacer(modifier = Modifier.width(8.dp))
                            Text(
                                text = "Send Test Notification",
                                fontWeight = FontWeight.Bold,
                                fontSize = 13.5.sp
                            )
                        }

                        if (!isSystemNotificationsEnabled) {
                            Spacer(modifier = Modifier.height(10.dp))
                            Text(
                                text = "System shade alerts are currently off. Tap here to enable in Android Settings (in-app inbox still works).",
                                color = Color(0xFFFF6B6B),
                                fontSize = 11.sp,
                                lineHeight = 15.sp,
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clickable {
                                        runCatching {
                                            context.startActivity(
                                                Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).apply {
                                                    putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                                                }
                                            )
                                        }.onFailure {
                                            context.startActivity(
                                                Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                                                    data = Uri.fromParts("package", context.packageName, null)
                                                }
                                            )
                                        }
                                    }
                            )
                        }
                    }
                }
            }
        }
    }

    if (showClearAllConfirm) {
        AlertDialog(
            onDismissRequest = { showClearAllConfirm = false },
            title = { Text("Clear all notifications?", fontWeight = FontWeight.Bold) },
            text = { Text("All alerts and episode notices in your inbox will be dismissed.") },
            confirmButton = {
                Button(
                    onClick = {
                        showClearAllConfirm = false
                        NotificationInboxManager.dismissAll()
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFE50914), contentColor = Color.White)
                ) { Text("Clear All", fontWeight = FontWeight.Bold) }
            },
            dismissButton = {
                TextButton(onClick = { showClearAllConfirm = false }) { Text("Cancel") }
            }
        )
    }
}

@Composable
private fun NotificationInboxCard(
    item: AppNotificationItem,
    media: MediaItem?,
    accentColor: Color,
    onOpenDetails: () -> Unit,
    onPlayEpisode: (Int) -> Unit,
    onDismiss: () -> Unit
) {
    val isUnread = !item.isSeen
    val isRelease = item.category == NotificationInboxManager.CATEGORY_RELEASE
    val (catLabel, badgeBg, badgeFg) = when (item.category) {
        NotificationInboxManager.CATEGORY_RELEASE -> Triple("NEW EPISODE", Color(0x2610B981), Color(0xFF4ADE80))
        NotificationInboxManager.CATEGORY_BROADCAST -> Triple("ANNOUNCEMENT", Color(0x263B82F6), Color(0xFF60A5FA))
        else -> Triple("SYSTEM ALERT", Color(0x26F59E0B), Color(0xFFFBBF24))
    }

    val ageText = remember(item.createdAtUtcMs) {
        val ageMin = ((System.currentTimeMillis() - item.createdAtUtcMs).coerceAtLeast(0L)) / 60_000L
        when {
            ageMin < 2 -> "Just now"
            ageMin < 60 -> "${ageMin}m ago"
            ageMin < 1440 -> "${ageMin / 60}h ago"
            else -> "${ageMin / 1440}d ago"
        }
    }

    val navigable = media != null && item.mediaId.isNotBlank()
    val posterUrl = media?.posterUrl?.takeIf { it.isNotBlank() }

    Surface(
        shape = RoundedCornerShape(18.dp),
        color = if (isUnread) Color(0xFF1A141D) else Color(0xFF14161F),
        border = BorderStroke(
            1.dp,
            if (isUnread) accentColor.copy(alpha = 0.5f) else Color(0x22FFFFFF)
        ),
        modifier = Modifier
            .fillMaxWidth()
            .then(if (navigable) Modifier.bouncyClickable { onOpenDetails() } else Modifier)
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(14.dp),
            verticalAlignment = Alignment.Top
        ) {
            if (posterUrl != null) {
                AsyncImage(
                    model = ImageRequest.Builder(LocalContext.current)
                        .data(posterUrl)
                        .crossfade(true)
                        .build(),
                    contentDescription = media?.title ?: item.title,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier
                        .size(width = 50.dp, height = 72.dp)
                        .clip(RoundedCornerShape(10.dp))
                        .background(Color(0xFF1D2030))
                        .border(1.dp, Color(0x28FFFFFF), RoundedCornerShape(10.dp))
                )
            } else {
                Box(
                    modifier = Modifier
                        .size(42.dp)
                        .clip(CircleShape)
                        .background(badgeBg),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(
                        imageVector = when (item.category) {
                            NotificationInboxManager.CATEGORY_RELEASE -> Icons.Default.PlayArrow
                            NotificationInboxManager.CATEGORY_BROADCAST -> Icons.Default.Campaign
                            else -> Icons.Default.Notifications
                        },
                        contentDescription = null,
                        tint = badgeFg,
                        modifier = Modifier.size(20.dp)
                    )
                }
            }

            Spacer(modifier = Modifier.width(12.dp))

            Column(modifier = Modifier.weight(1f)) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .clip(RoundedCornerShape(6.dp))
                            .background(badgeBg)
                            .padding(horizontal = 7.dp, vertical = 2.dp)
                    ) {
                        Text(
                            text = catLabel,
                            color = badgeFg,
                            fontSize = 9.5.sp,
                            fontWeight = FontWeight.ExtraBold
                        )
                    }
                    if (isUnread) {
                        Box(
                            modifier = Modifier
                                .clip(RoundedCornerShape(5.dp))
                                .background(Color(0xFFE50914))
                                .padding(horizontal = 6.dp, vertical = 1.5.dp)
                        ) {
                            Text(
                                text = "NEW",
                                color = Color.White,
                                fontSize = 9.sp,
                                fontWeight = FontWeight.ExtraBold
                            )
                        }
                    }
                    Text(
                        text = ageText,
                        color = TextSecondary,
                        fontSize = 11.sp
                    )
                }

                Spacer(modifier = Modifier.height(5.dp))

                Text(
                    text = item.title,
                    color = TextPrimary,
                    fontSize = 14.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis
                )
                Spacer(modifier = Modifier.height(2.dp))
                Text(
                    text = item.message,
                    color = TextSecondary,
                    fontSize = 12.sp,
                    lineHeight = 16.sp
                )

                if (media != null && item.mediaId.isNotBlank() && (media.episodes.isNotEmpty() || isRelease)) {
                    Spacer(modifier = Modifier.height(9.dp))
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (media.episodes.isNotEmpty()) {
                            val epIdx = if (item.episodeIndex in media.episodes.indices) item.episodeIndex
                            else media.episodes.lastIndex
                            val isMovieItem = media.type.equals("MOVIE", true) ||
                                media.category.equals("MOVIE", true) ||
                                media.category.equals("MOVIES", true)
                            val epNum = media.episodes.getOrNull(epIdx)?.episodeNumber?.takeIf { it > 0 } ?: (epIdx + 1)
                            val epLabel = when {
                                epIdx < 0 -> "Stream"
                                isMovieItem -> "Play Movie"
                                else -> "Play Ep $epNum"
                            }
                            Surface(
                                onClick = { onPlayEpisode(epIdx) },
                                shape = CircleShape,
                                color = Color(0xFFE50914)
                            ) {
                                Row(
                                    modifier = Modifier.padding(horizontal = 11.dp, vertical = 6.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(4.dp)
                                ) {
                                    Icon(
                                        imageVector = Icons.Default.PlayArrow,
                                        contentDescription = null,
                                        tint = Color.White,
                                        modifier = Modifier.size(14.dp)
                                    )
                                    Text(
                                        text = epLabel,
                                        color = Color.White,
                                        fontSize = 11.sp,
                                        fontWeight = FontWeight.Bold
                                    )
                                }
                            }
                        }

                        Surface(
                            onClick = onOpenDetails,
                            shape = CircleShape,
                            color = Color(0x1CFFFFFF),
                            border = BorderStroke(1.dp, Color(0x28FFFFFF))
                        ) {
                            Text(
                                text = "Details",
                                color = TextPrimary,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.SemiBold,
                                modifier = Modifier.padding(horizontal = 11.dp, vertical = 6.dp)
                            )
                        }
                    }
                }
            }

            Spacer(modifier = Modifier.width(6.dp))

            Box(
                modifier = Modifier
                    .size(28.dp)
                    .clip(CircleShape)
                    .background(Color(0x16FFFFFF))
                    .clickable { onDismiss() },
                contentAlignment = Alignment.Center
            ) {
                Icon(
                    imageVector = Icons.Default.Close,
                    contentDescription = "Dismiss notification",
                    tint = TextSecondary,
                    modifier = Modifier.size(14.dp)
                )
            }
        }
    }
}
