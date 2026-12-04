package com.streamhub.app.ui.screens.profile

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Computer
import androidx.compose.material.icons.filled.PanTool
import androidx.compose.material.icons.filled.PhoneAndroid
import androidx.compose.material.icons.filled.QrCode2
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.streamhub.app.BuildConfig
import com.streamhub.app.data.AccessGateManager
import com.streamhub.app.data.AdminManager
import com.streamhub.app.data.LinkedPcSession
import com.streamhub.app.data.PcPairingManager
import com.streamhub.app.data.VoucherManager
import com.streamhub.app.ui.components.ToastManager
import com.streamhub.app.ui.dialogs.LinkPcDeviceDialog
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

private val DevicesBg = Color(0xFF0E1016)
private val DevicesCard = Color(0xFF171923)
private val DevicesBorder = Color(0xFF252837)
private val DevicesDivider = Color(0xFF252837)
private val DevicesAccent = Color(0xFF38BDF8)
private val DevicesDanger = Color(0xFFEF4444)

/**
 * Full-screen Telegram-style Linked Devices & Active PC Sessions dashboard.
 * Allows adding Windows PCs via QR/Link Code, inspecting active sessions,
 * and terminating single or all linked desktop sessions remotely.
 */
@Composable
fun LinkedDevicesScreen(
    onBackClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val primaryColor = MaterialTheme.colorScheme.primary

    var sessions by remember { mutableStateOf<List<LinkedPcSession>>(emptyList()) }
    var isLoading by remember { mutableStateOf(true) }
    var isBusy by remember { mutableStateOf(false) }
    var errorMessage by remember { mutableStateOf<String?>(null) }
    var showScannerDialog by remember { mutableStateOf(false) }
    var pendingRevokeTarget by remember { mutableStateOf<LinkedPcSession?>(null) }
    var confirmRevokeAll by remember { mutableStateOf(false) }

    val phoneModel = remember { VoucherManager.getDeviceModel() }
    val isOwnerSession by AdminManager.isAdminMode.collectAsState()
    val (unlockType, voucherCode) = remember { AccessGateManager.getStoredUnlockCredential() }

    fun refreshSessions() {
        scope.launch {
            isLoading = true
            errorMessage = null
            PcPairingManager.fetchLinkedPcs(context)
                .onSuccess { list -> sessions = list }
                .onFailure { err -> errorMessage = err.message ?: "Unable to fetch linked devices" }
            isLoading = false
        }
    }

    LaunchedEffect(Unit) {
        refreshSessions()
    }

    fun terminateSession(targetId: String, label: String) {
        if (isBusy) return
        isBusy = true
        errorMessage = null
        scope.launch {
            PcPairingManager.unlinkPcSession(targetId)
                .onSuccess {
                    isBusy = false
                    ToastManager.showToast("Terminated $label", Icons.Default.Computer)
                    refreshSessions()
                }
                .onFailure { err ->
                    isBusy = false
                    errorMessage = err.message ?: "Failed to unlink session"
                }
        }
    }

    Scaffold(
        containerColor = DevicesBg,
        modifier = modifier.fillMaxSize()
    ) { innerPadding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
        ) {
            // Top Bar
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 14.dp, vertical = 12.dp)
            ) {
                Surface(
                    shape = CircleShape,
                    color = Color(0xFF1E212E),
                    modifier = Modifier
                        .size(40.dp)
                        .clip(CircleShape)
                        .clickable { onBackClick() }
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(
                            imageVector = Icons.AutoMirrored.Filled.ArrowBack,
                            contentDescription = "Back",
                            tint = Color.White,
                            modifier = Modifier.size(20.dp)
                        )
                    }
                }

                Spacer(modifier = Modifier.width(14.dp))

                Text(
                    text = "Devices",
                    color = Color.White,
                    fontSize = 20.sp,
                    fontWeight = FontWeight.Bold,
                    modifier = Modifier.weight(1f)
                )

                IconButton(
                    onClick = { refreshSessions() },
                    enabled = !isLoading && !isBusy
                ) {
                    if (isLoading) {
                        CircularProgressIndicator(
                            modifier = Modifier.size(18.dp),
                            strokeWidth = 2.dp,
                            color = DevicesAccent
                        )
                    } else {
                        Icon(
                            imageVector = Icons.Default.Refresh,
                            contentDescription = "Refresh",
                            tint = Color(0xFFA0A8B8)
                        )
                    }
                }
            }

            LazyColumn(
                contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 36.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
                modifier = Modifier.fillMaxSize()
            ) {
                // 1. Add Desktop Device Hero Card
                item {
                    Surface(
                        shape = RoundedCornerShape(20.dp),
                        color = DevicesCard,
                        border = BorderStroke(1.dp, DevicesBorder),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(14.dp),
                            modifier = Modifier.padding(20.dp)
                        ) {
                            Box(
                                contentAlignment = Alignment.Center,
                                modifier = Modifier
                                    .size(72.dp)
                                    .clip(RoundedCornerShape(20.dp))
                                    .background(
                                        Brush.linearGradient(
                                            listOf(Color(0xFF1D4ED8).copy(alpha = 0.28f), Color(0xFF00FF9D).copy(alpha = 0.16f))
                                        )
                                    )
                                    .border(1.dp, Color(0xFF38BDF8).copy(alpha = 0.35f), RoundedCornerShape(20.dp))
                            ) {
                                Icon(
                                    imageVector = Icons.Default.Computer,
                                    contentDescription = null,
                                    tint = Color(0xFF7DD3FC),
                                    modifier = Modifier.size(38.dp)
                                )
                            }

                            Text(
                                text = "Log into StreamHub PC by scanning a QR code or entering a 6-character Link Code.",
                                color = Color(0xFFCBD5E1),
                                fontSize = 13.5.sp,
                                lineHeight = 19.sp,
                                textAlign = TextAlign.Center
                            )

                            Button(
                                onClick = { showScannerDialog = true },
                                enabled = !isBusy,
                                shape = RoundedCornerShape(14.dp),
                                colors = ButtonDefaults.buttonColors(containerColor = primaryColor),
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .height(48.dp)
                            ) {
                                Icon(
                                    imageVector = Icons.Default.QrCode2,
                                    contentDescription = null,
                                    modifier = Modifier.size(20.dp)
                                )
                                Spacer(modifier = Modifier.width(8.dp))
                                Text(
                                    text = "Link Desktop Device",
                                    fontSize = 14.5.sp,
                                    fontWeight = FontWeight.Bold
                                )
                            }
                        }
                    }
                }

                // 2. This Device + Terminate All Other Sessions Card
                item {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Surface(
                            shape = RoundedCornerShape(20.dp),
                            color = DevicesCard,
                            border = BorderStroke(1.dp, DevicesBorder),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Column {
                                Text(
                                    text = "This device",
                                    color = DevicesAccent,
                                    fontSize = 13.5.sp,
                                    fontWeight = FontWeight.Bold,
                                    modifier = Modifier.padding(start = 18.dp, top = 16.dp, end = 18.dp, bottom = 8.dp)
                                )

                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(14.dp),
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(horizontal = 18.dp, vertical = 10.dp)
                                ) {
                                    Box(
                                        contentAlignment = Alignment.Center,
                                        modifier = Modifier
                                            .size(42.dp)
                                            .clip(CircleShape)
                                            .background(Color(0xFF16A34A))
                                    ) {
                                        Icon(
                                            imageVector = Icons.Default.PhoneAndroid,
                                            contentDescription = null,
                                            tint = Color.White,
                                            modifier = Modifier.size(22.dp)
                                        )
                                    }

                                    Column(
                                        modifier = Modifier.weight(1f),
                                        verticalArrangement = Arrangement.spacedBy(2.dp)
                                    ) {
                                        Text(
                                            text = phoneModel,
                                            color = Color.White,
                                            fontSize = 15.5.sp,
                                            fontWeight = FontWeight.SemiBold,
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis
                                        )
                                        val roleLabel = when {
                                            isOwnerSession -> "Owner Admin"
                                            unlockType == AccessGateManager.UNLOCK_TYPE_VOUCHER -> "VIP (${voucherCode.ifBlank { "Active" }})"
                                            else -> "Permanent VIP"
                                        }
                                        Text(
                                            text = "StreamHub Android ${BuildConfig.VERSION_NAME} • $roleLabel",
                                            color = Color(0xFFE2E8F0),
                                            fontSize = 12.5.sp
                                        )
                                        Text(
                                            text = "Cloud Sync Active • online",
                                            color = Color(0xFF4ADE80),
                                            fontSize = 12.sp
                                        )
                                    }
                                }

                                if (sessions.isNotEmpty()) {
                                    HorizontalDivider(
                                        color = DevicesDivider,
                                        modifier = Modifier.padding(start = 74.dp, end = 16.dp, top = 4.dp)
                                    )
                                    Row(
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(16.dp),
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .clickable(enabled = !isBusy) { confirmRevokeAll = true }
                                            .padding(horizontal = 20.dp, vertical = 15.dp)
                                    ) {
                                        Icon(
                                            imageVector = Icons.Default.PanTool,
                                            contentDescription = null,
                                            tint = DevicesDanger,
                                            modifier = Modifier.size(20.dp)
                                        )
                                        Text(
                                            text = "Terminate All Other Sessions",
                                            color = DevicesDanger,
                                            fontSize = 14.5.sp,
                                            fontWeight = FontWeight.SemiBold
                                        )
                                    }
                                }
                            }
                        }

                        if (sessions.isNotEmpty()) {
                            Text(
                                text = "Logs out all linked Windows PCs except for this phone.",
                                color = Color(0xFF94A3B8),
                                fontSize = 12.sp,
                                modifier = Modifier.padding(horizontal = 12.dp)
                            )
                        }
                    }
                }

                // 3. Active PC Sessions Card
                item {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Surface(
                            shape = RoundedCornerShape(20.dp),
                            color = DevicesCard,
                            border = BorderStroke(1.dp, DevicesBorder),
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Column {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(start = 18.dp, top = 16.dp, end = 18.dp, bottom = 8.dp)
                                ) {
                                    Text(
                                        text = if (sessions.isEmpty()) "Active sessions" else "Active sessions (${sessions.size})",
                                        color = DevicesAccent,
                                        fontSize = 13.5.sp,
                                        fontWeight = FontWeight.Bold
                                    )
                                }

                                errorMessage?.let { err ->
                                    Text(
                                        text = err,
                                        color = Color(0xFFFCA5A5),
                                        fontSize = 12.sp,
                                        modifier = Modifier.padding(horizontal = 18.dp, vertical = 6.dp)
                                    )
                                }

                                if (sessions.isEmpty() && !isLoading) {
                                    Text(
                                        text = "No Windows PCs are linked yet. Tap \"Link Desktop Device\" above and scan the QR code shown on your PC.",
                                        color = Color(0xFF94A3B8),
                                        fontSize = 13.sp,
                                        lineHeight = 18.sp,
                                        modifier = Modifier.padding(start = 18.dp, end = 18.dp, top = 4.dp, bottom = 18.dp)
                                    )
                                } else {
                                    sessions.forEachIndexed { idx, pc ->
                                        if (idx > 0) {
                                            HorizontalDivider(
                                                color = DevicesDivider,
                                                modifier = Modifier.padding(start = 74.dp, end = 16.dp)
                                            )
                                        }
                                        ActivePcSessionRow(
                                            session = pc,
                                            enabled = !isBusy,
                                            onTerminateClick = { pendingRevokeTarget = pc }
                                        )
                                    }
                                    Spacer(modifier = Modifier.height(6.dp))
                                }
                            }
                        }

                        Text(
                            text = "Linked Windows PCs share your Profile, My List, and Watch History via Cloudflare Edge.",
                            color = Color(0xFF94A3B8),
                            fontSize = 12.sp,
                            modifier = Modifier.padding(horizontal = 12.dp)
                        )
                    }
                }
            }
        }
    }

    if (showScannerDialog) {
        LinkPcDeviceDialog(
            onDismiss = { showScannerDialog = false },
            onLinkedSuccess = { pcName ->
                showScannerDialog = false
                ToastManager.showToast("Linked $pcName & Synced!", Icons.Default.Computer)
                refreshSessions()
            }
        )
    }

    pendingRevokeTarget?.let { target ->
        AlertDialog(
            onDismissRequest = { pendingRevokeTarget = null },
            title = { Text("Terminate PC Session?") },
            text = {
                Text("\"${target.pcDeviceModel}\" will be signed out and locked on its next session check.")
            },
            confirmButton = {
                TextButton(onClick = {
                    pendingRevokeTarget = null
                    terminateSession(target.pcDeviceId, target.pcDeviceModel)
                }) {
                    Text("Terminate", color = DevicesDanger, fontWeight = FontWeight.Bold)
                }
            },
            dismissButton = {
                TextButton(onClick = { pendingRevokeTarget = null }) {
                    Text("Cancel")
                }
            }
        )
    }

    if (confirmRevokeAll) {
        AlertDialog(
            onDismissRequest = { confirmRevokeAll = false },
            title = { Text("Terminate All Other Sessions?") },
            text = {
                Text("Logs out all ${sessions.size} linked Windows PC session(s). You can link them again anytime via QR.")
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmRevokeAll = false
                    terminateSession("all", "all linked PCs")
                }) {
                    Text("Terminate All", color = DevicesDanger, fontWeight = FontWeight.Bold)
                }
            },
            dismissButton = {
                TextButton(onClick = { confirmRevokeAll = false }) {
                    Text("Cancel")
                }
            }
        )
    }
}

@Composable
private fun ActivePcSessionRow(
    session: LinkedPcSession,
    enabled: Boolean,
    onTerminateClick: () -> Unit
) {
    val roleLabel = when (session.role.uppercase()) {
        "OWNER" -> "Owner Admin"
        "VIP_VOUCHER" -> "VIP Voucher"
        else -> "Permanent VIP"
    }
    val shortId = session.pcDeviceId.take(8).uppercase()
    val linkedText = remember(session.linkedAt) { formatFullDate(session.linkedAt) }
    val activeText = remember(session.lastActiveAt) { formatRelativeTime(session.lastActiveAt) }

    Row(
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(14.dp),
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 18.dp, vertical = 12.dp)
    ) {
        Box(
            contentAlignment = Alignment.Center,
            modifier = Modifier
                .size(42.dp)
                .clip(CircleShape)
                .background(Color(0xFF0284C7))
        ) {
            Icon(
                imageVector = Icons.Default.Computer,
                contentDescription = null,
                tint = Color.White,
                modifier = Modifier.size(21.dp)
            )
        }

        Column(
            modifier = Modifier.weight(1f),
            verticalArrangement = Arrangement.spacedBy(2.dp)
        ) {
            Text(
                text = session.pcDeviceModel.ifBlank { "Desktop" },
                color = Color.White,
                fontSize = 15.sp,
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            Text(
                text = "StreamHub Desktop • $roleLabel • ID $shortId",
                color = Color(0xFFE2E8F0),
                fontSize = 12.sp,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
            Text(
                text = "Linked $linkedText • Active $activeText",
                color = Color(0xFF94A3B8),
                fontSize = 11.5.sp
            )
        }

        IconButton(onClick = onTerminateClick, enabled = enabled) {
            Icon(
                imageVector = Icons.Default.Close,
                contentDescription = "Terminate ${session.pcDeviceModel}",
                tint = DevicesDanger,
                modifier = Modifier.size(20.dp)
            )
        }
    }
}

private fun formatFullDate(epochMs: Long): String {
    if (epochMs <= 0L) return "recently"
    return SimpleDateFormat("MMM d, h:mm a", Locale.getDefault()).format(Date(epochMs))
}

private fun formatRelativeTime(epochMs: Long): String {
    if (epochMs <= 0L) return "recently"
    val diffMs = (System.currentTimeMillis() - epochMs).coerceAtLeast(0L)
    val mins = diffMs / 60_000L
    return when {
        mins < 2 -> "just now"
        mins < 60 -> "${mins}m ago"
        mins < 24 * 60 -> "${mins / 60}h ago"
        else -> SimpleDateFormat("MMM d", Locale.getDefault()).format(Date(epochMs))
    }
}
