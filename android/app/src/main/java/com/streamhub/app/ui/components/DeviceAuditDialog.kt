package com.streamhub.app.ui.components

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.streamhub.app.data.*
import com.streamhub.app.ui.theme.TextPrimary
import com.streamhub.app.ui.theme.TextSecondary
import com.streamhub.app.ui.theme.bouncyTouch
import kotlinx.coroutines.launch

private data class PendingBanAction(
    val device: AuditDeviceEntry,
    val alsoIp: Boolean
)

@Composable
fun DeviceAuditDialog(onDismiss: () -> Unit) {
    val scope = rememberCoroutineScope()
    val clipboard = LocalClipboardManager.current
    val currentDeviceId = remember { com.streamhub.app.data.AccessGateManager.getCachedDeviceId() }

    var snapshot by remember { mutableStateOf<DeviceAuditSnapshot?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var selectedFilter by remember { mutableStateOf("ALL") }
    var searchQuery by remember { mutableStateOf("") }
    var vipLimitDraft by remember { mutableIntStateOf(0) }
    var isSavingLimit by remember { mutableStateOf(false) }
    var pendingBan by remember { mutableStateOf<PendingBanAction?>(null) }

    fun reload() {
        scope.launch {
            isLoading = true
            errorMsg = null
            DeviceAuditManager.fetchAuditSnapshot()
                .onSuccess { snap ->
                    snapshot = snap
                    vipLimitDraft = snap.vipMaxDevices
                }
                .onFailure { e -> errorMsg = e.message ?: "Failed to load audit" }
            isLoading = false
        }
    }

    LaunchedEffect(Unit) { reload() }

    pendingBan?.let { ban ->
        val dev = ban.device
        val displayTitle = dev.deviceName.ifBlank { dev.platform }
        val holder = dev.holderName.ifBlank { dev.voucherNote }.ifBlank { dev.accountType }
        AlertDialog(
            onDismissRequest = { pendingBan = null },
            containerColor = MaterialTheme.colorScheme.surfaceContainerHigh,
            title = {
                Text(
                    text = if (ban.alsoIp) "Ban Device & IP?" else "Ban Device?",
                    color = TextPrimary,
                    fontWeight = FontWeight.Black,
                    fontSize = 17.sp
                )
            },
            text = {
                Text(
                    text = if (ban.alsoIp) {
                        "Are you sure you want to ban \"$displayTitle\" ($holder) and block IP ${dev.lastIp}? They will immediately lose access until unbanned."
                    } else {
                        "Are you sure you want to ban \"$displayTitle\" ($holder)? This device will immediately lose access until unbanned."
                    },
                    color = TextSecondary,
                    fontSize = 13.sp,
                    lineHeight = 18.sp
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        val target = ban
                        pendingBan = null
                        scope.launch {
                            DeviceAuditManager.banTarget(
                                deviceId = target.device.deviceId,
                                ip = if (target.alsoIp) target.device.lastIp else null,
                                banDevice = true,
                                banIp = target.alsoIp
                            ).onSuccess {
                                ToastManager.showToast(if (target.alsoIp) "Banned device & IP ${target.device.lastIp}" else "Banned device")
                                reload()
                            }.onFailure { ToastManager.showToast(it.message ?: "Ban failed") }
                        }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFEF4444)),
                    shape = CircleShape
                ) {
                    Text("Confirm Ban", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 12.sp)
                }
            },
            dismissButton = {
                TextButton(onClick = { pendingBan = null }) {
                    Text("Cancel", color = TextSecondary, fontWeight = FontWeight.Bold)
                }
            }
        )
    }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnClickOutside = false)
    ) {
        Card(
            shape = RoundedCornerShape(28.dp),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
            modifier = Modifier.fillMaxWidth(0.95f).fillMaxHeight(0.92f)
        ) {
            Column(modifier = Modifier.fillMaxSize().padding(18.dp)) {
                // Header
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f).padding(end = 10.dp)) {
                        Text("Device & VIP Audit", color = TextPrimary, fontSize = 18.sp, fontWeight = FontWeight.Black)
                        Text("Real device models, voucher holders & dynamic bans", color = TextSecondary, fontSize = 11.sp)
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                        CompactCircleAction(icon = Icons.Default.Refresh, contentDescription = "Refresh", onClick = { reload() })
                        CompactCircleAction(icon = Icons.Default.Close, contentDescription = "Close", tint = TextSecondary, onClick = onDismiss)
                    }
                }

                Spacer(modifier = Modifier.height(14.dp))

                if (isLoading && snapshot == null) {
                    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        CircularProgressIndicator(color = MaterialTheme.colorScheme.primary)
                    }
                } else if (errorMsg != null && snapshot == null) {
                    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.padding(horizontal = 16.dp)) {
                            Icon(Icons.Default.CloudOff, contentDescription = null, tint = Color(0xFFFF6B6B), modifier = Modifier.size(36.dp))
                            Spacer(modifier = Modifier.height(8.dp))
                            Text(errorMsg ?: "Error", color = Color(0xFFFF6B6B), fontSize = 13.sp, fontWeight = FontWeight.SemiBold, textAlign = TextAlign.Center)
                            Spacer(modifier = Modifier.height(12.dp))
                            Button(onClick = { reload() }, shape = CircleShape) { Text("Retry") }
                        }
                    }
                } else {
                    val data = snapshot ?: DeviceAuditSnapshot()
                    val summary = data.summary

                    if (summary.total > 15) {
                        Surface(
                            shape = RoundedCornerShape(12.dp),
                            color = Color(0x22F59E0B),
                            border = BorderStroke(1.dp, Color(0x55F59E0B)),
                            modifier = Modifier.fillMaxWidth().padding(bottom = 10.dp)
                        ) {
                            Row(
                                modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(8.dp)
                            ) {
                                Icon(Icons.Default.Warning, contentDescription = null, tint = Color(0xFFFBBF24), modifier = Modifier.size(16.dp))
                                Text("${summary.total} registered devices — review VIP & Voucher access", color = Color(0xFFFDE68A), fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
                            }
                        }
                    }

                    // Clickable 3x2 Summary Grid (acts directly as filters — no duplicate filter chips)
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                            AuditStatTile("Active 15m", summary.active15m.toString(), Color(0xFF10B981), selectedFilter == "ACTIVE_15M", Modifier.weight(1f)) {
                                selectedFilter = if (selectedFilter == "ACTIVE_15M") "ALL" else "ACTIVE_15M"
                            }
                            AuditStatTile("VIP Users", summary.vipCount.toString(), Color(0xFFF59E0B), selectedFilter == "VIP", Modifier.weight(1f)) {
                                selectedFilter = if (selectedFilter == "VIP") "ALL" else "VIP"
                            }
                            AuditStatTile("Vouchers", summary.voucherCount.toString(), Color(0xFF60A5FA), selectedFilter == "VOUCHER", Modifier.weight(1f)) {
                                selectedFilter = if (selectedFilter == "VOUCHER") "ALL" else "VOUCHER"
                            }
                        }
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                            AuditStatTile("Phones", summary.phones.toString(), Color(0xFF38BDF8), selectedFilter == "ANDROID", Modifier.weight(1f)) {
                                selectedFilter = if (selectedFilter == "ANDROID") "ALL" else "ANDROID"
                            }
                            AuditStatTile("PCs", summary.pcs.toString(), Color(0xFFA855F7), selectedFilter == "WINDOWS", Modifier.weight(1f)) {
                                selectedFilter = if (selectedFilter == "WINDOWS") "ALL" else "WINDOWS"
                            }
                            AuditStatTile("Banned", summary.bannedCount.toString(), Color(0xFFEF4444), selectedFilter == "BANNED", Modifier.weight(1f)) {
                                selectedFilter = if (selectedFilter == "BANNED") "ALL" else "BANNED"
                            }
                        }
                    }

                    Spacer(modifier = Modifier.height(10.dp))

                    // Permanent VIP Device Limit Card (Clean: - | input box | + | Save, no ∞ or Quick set)
                    val isDirty = vipLimitDraft != data.vipMaxDevices
                    Surface(
                        shape = RoundedCornerShape(18.dp),
                        color = MaterialTheme.colorScheme.surfaceContainerLowest,
                        border = BorderStroke(1.dp, Color(0x3DF59E0B)),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 11.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.SpaceBetween
                            ) {
                                Column(modifier = Modifier.weight(1f).padding(end = 8.dp)) {
                                    Text("Permanent VIP Device Limit", color = TextPrimary, fontSize = 12.5.sp, fontWeight = FontWeight.Bold)
                                    Text(
                                        text = if (vipLimitDraft <= 0) "Unlimited devices by default" else "Max $vipLimitDraft VIP devices allowed",
                                        color = if (vipLimitDraft <= 0) TextSecondary else Color(0xFFFBBF24),
                                        fontSize = 11.sp
                                    )
                                }

                                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                    CompactCircleAction(
                                        icon = Icons.Default.Remove,
                                        contentDescription = "Decrease",
                                        sizeDp = 30,
                                        onClick = { if (vipLimitDraft > 0) vipLimitDraft-- }
                                    )
                                    Surface(
                                        shape = RoundedCornerShape(10.dp),
                                        color = MaterialTheme.colorScheme.surfaceContainerHigh,
                                        border = BorderStroke(1.dp, Color(0x38FFFFFF))
                                    ) {
                                        BasicTextField(
                                            value = if (vipLimitDraft <= 0) "" else vipLimitDraft.toString(),
                                            onValueChange = { raw ->
                                                val digits = raw.filter { it.isDigit() }.take(3)
                                                vipLimitDraft = digits.toIntOrNull()?.coerceIn(0, 500) ?: 0
                                            },
                                            singleLine = true,
                                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                                            textStyle = TextStyle(color = TextPrimary, fontSize = 13.5.sp, fontWeight = FontWeight.Black, textAlign = TextAlign.Center),
                                            cursorBrush = SolidColor(Color(0xFFF59E0B)),
                                            decorationBox = { inner ->
                                                Box(contentAlignment = Alignment.Center, modifier = Modifier.width(48.dp).height(30.dp)) {
                                                    if (vipLimitDraft <= 0) {
                                                        Text("0", color = TextSecondary, fontSize = 13.sp, fontWeight = FontWeight.Bold)
                                                    }
                                                    inner()
                                                }
                                            }
                                        )
                                    }
                                    CompactCircleAction(
                                        icon = Icons.Default.Add,
                                        contentDescription = "Increase",
                                        sizeDp = 30,
                                        onClick = { if (vipLimitDraft < 500) vipLimitDraft++ }
                                    )

                                    Surface(
                                        onClick = {
                                            if (!isSavingLimit && isDirty) {
                                                scope.launch {
                                                    isSavingLimit = true
                                                    DeviceAuditManager.setVipMaxDevices(vipLimitDraft)
                                                        .onSuccess {
                                                            ToastManager.showToast(if (it <= 0) "VIP limit set to Unlimited" else "VIP limit saved: $it devices")
                                                            reload()
                                                        }
                                                        .onFailure { ToastManager.showToast(it.message ?: "Save failed") }
                                                    isSavingLimit = false
                                                }
                                            }
                                        },
                                        enabled = !isSavingLimit && isDirty,
                                        shape = CircleShape,
                                        color = if (isDirty) Color(0xFFF59E0B) else Color(0x20FFFFFF),
                                        border = if (isDirty) null else BorderStroke(1.dp, Color(0x2EFFFFFF)),
                                        modifier = Modifier.bouncyTouch()
                                    ) {
                                        Text(
                                            text = if (isSavingLimit) "…" else if (isDirty) "Save" else "Active",
                                            color = if (isDirty) Color.Black else TextSecondary,
                                            fontSize = 11.sp,
                                            fontWeight = FontWeight.Bold,
                                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 7.dp)
                                        )
                                    }
                                }
                            }

                            if (data.vipMaxDevices > 0) {
                                val ratio = (summary.vipCount.toFloat() / data.vipMaxDevices.toFloat()).coerceIn(0f, 1f)
                                val barColor = when {
                                    ratio >= 1f -> Color(0xFFEF4444)
                                    ratio >= 0.8f -> Color(0xFFF59E0B)
                                    else -> Color(0xFF10B981)
                                }
                                LinearProgressIndicator(
                                    progress = { ratio },
                                    color = barColor,
                                    trackColor = Color(0x22FFFFFF),
                                    modifier = Modifier.fillMaxWidth().height(5.dp)
                                )
                            }
                        }
                    }

                    Spacer(modifier = Modifier.height(10.dp))

                    // Search Bar + Show All pill when filtered
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        Surface(
                            shape = RoundedCornerShape(14.dp),
                            color = MaterialTheme.colorScheme.surfaceContainerLowest,
                            border = BorderStroke(1.dp, Color(0x22FFFFFF)),
                            modifier = Modifier.weight(1f)
                        ) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 9.dp)
                            ) {
                                Icon(Icons.Default.Search, contentDescription = null, tint = TextSecondary, modifier = Modifier.size(16.dp))
                                Spacer(modifier = Modifier.width(8.dp))
                                BasicTextField(
                                    value = searchQuery,
                                    onValueChange = { searchQuery = it },
                                    singleLine = true,
                                    textStyle = TextStyle(color = TextPrimary, fontSize = 12.sp),
                                    cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
                                    modifier = Modifier.weight(1f),
                                    decorationBox = { inner ->
                                        if (searchQuery.isEmpty()) {
                                            Text("Search holder, device, SH-code, or IP…", color = TextSecondary, fontSize = 12.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                        }
                                        inner()
                                    }
                                )
                                if (searchQuery.isNotEmpty()) {
                                    Icon(
                                        Icons.Default.Clear,
                                        contentDescription = "Clear",
                                        tint = TextSecondary,
                                        modifier = Modifier.size(16.dp).clickable { searchQuery = "" }
                                    )
                                }
                            }
                        }
                        if (selectedFilter != "ALL" || searchQuery.isNotBlank()) {
                            Button(
                                onClick = { selectedFilter = "ALL"; searchQuery = "" },
                                colors = ButtonDefaults.buttonColors(containerColor = MaterialTheme.colorScheme.primary),
                                shape = RoundedCornerShape(14.dp),
                                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 8.dp),
                                modifier = Modifier.height(36.dp).bouncyTouch()
                            ) {
                                Text("Show All", color = MaterialTheme.colorScheme.onPrimary, fontSize = 11.sp, fontWeight = FontWeight.Bold)
                            }
                        }
                    }

                    Spacer(modifier = Modifier.height(10.dp))

                    val nowMs = System.currentTimeMillis()
                    val bannedIpSet = remember(data.bannedIps) { data.bannedIps.map { it.ip }.toSet() }
                    val filteredDevices = remember(data.devices, selectedFilter, searchQuery, bannedIpSet) {
                        val q = searchQuery.trim().lowercase()
                        data.devices.filter { d ->
                            val isBan = d.isBanned || (d.lastIp.isNotBlank() && bannedIpSet.contains(d.lastIp))
                            val matchesFilter = when (selectedFilter) {
                                "ACTIVE_15M" -> !isBan && (nowMs - d.lastSeen) <= 15 * 60_000L
                                "VIP" -> d.accountType == "VIP"
                                "VOUCHER" -> d.accountType == "VOUCHER"
                                "ANDROID" -> d.platform == "ANDROID"
                                "WINDOWS" -> d.platform == "WINDOWS"
                                "BANNED" -> isBan
                                else -> true
                            }
                            if (!matchesFilter) return@filter false
                            if (q.isEmpty()) return@filter true
                            listOf(d.deviceName, d.holderName, d.voucherNote, d.accountRef, d.lastIp, d.deviceId, d.platform)
                                .any { it.contains(q, ignoreCase = true) }
                        }
                    }

                    val trimmedSearch = searchQuery.trim()
                    if (trimmedSearch.startsWith("SH-", ignoreCase = true)) {
                        Surface(
                            shape = RoundedCornerShape(12.dp),
                            color = MaterialTheme.colorScheme.surfaceContainerLowest,
                            border = BorderStroke(1.dp, Color(0x5538BDF8)),
                            modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp)
                        ) {
                            Row(
                                modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 7.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.SpaceBetween
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.weight(1f)) {
                                    Text("Voucher Filter:", color = Color(0xFF38BDF8), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                                    Text(trimmedSearch.uppercase(), color = TextPrimary, fontSize = 11.sp, fontFamily = FontFamily.Monospace, fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    Text("(${filteredDevices.size})", color = TextSecondary, fontSize = 11.sp)
                                }
                                Text(
                                    text = "Clear",
                                    color = Color(0xFF38BDF8),
                                    fontSize = 11.sp,
                                    fontWeight = FontWeight.Bold,
                                    modifier = Modifier.clickable { searchQuery = "" }.padding(horizontal = 4.dp)
                                )
                            }
                        }
                    }

                    if (filteredDevices.isEmpty() && !(selectedFilter == "BANNED" && data.bannedIps.isNotEmpty())) {
                        Box(modifier = Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
                            Text("No matching devices found.", color = TextSecondary, fontSize = 12.sp)
                        }
                    } else {
                        LazyColumn(
                            modifier = Modifier.weight(1f).fillMaxWidth(),
                            verticalArrangement = Arrangement.spacedBy(8.dp)
                        ) {
                            if (selectedFilter == "BANNED" && data.bannedIps.isNotEmpty()) {
                                items(data.bannedIps, key = { "ip_${it.ip}" }) { ipEntry ->
                                    BannedIpRow(
                                        entry = ipEntry,
                                        onUnbanIp = {
                                            scope.launch {
                                                DeviceAuditManager.unbanTarget(deviceId = null, ip = ipEntry.ip)
                                                    .onSuccess { ToastManager.showToast("Unbanned IP ${ipEntry.ip}"); reload() }
                                                    .onFailure { ToastManager.showToast(it.message ?: "Failed") }
                                            }
                                        }
                                    )
                                }
                            }

                            items(filteredDevices, key = { it.deviceId }) { dev ->
                                val ipIsBanned = dev.lastIp.isNotBlank() && bannedIpSet.contains(dev.lastIp)
                                AuditDeviceCard(
                                    device = dev,
                                    isCurrentDevice = currentDeviceId.isNotBlank() && dev.deviceId == currentDeviceId,
                                    ipIsBanned = ipIsBanned,
                                    isVoucherFiltered = dev.accountType == "VOUCHER" && dev.accountRef.isNotBlank() && searchQuery.trim().equals(dev.accountRef, ignoreCase = true),
                                    onFilterByVoucher = { code ->
                                        if (searchQuery.trim().equals(code, ignoreCase = true)) {
                                            searchQuery = ""
                                        } else {
                                            selectedFilter = "ALL"
                                            searchQuery = code
                                            ToastManager.showToast("Filtered to devices using $code")
                                        }
                                    },
                                    onCopy = { label, value ->
                                        clipboard.setText(AnnotatedString(value))
                                        ToastManager.showToast("Copied $label")
                                    },
                                    onBanDevice = { pendingBan = PendingBanAction(dev, alsoIp = false) },
                                    onBanIp = { pendingBan = PendingBanAction(dev, alsoIp = true) },
                                    onUnban = {
                                        scope.launch {
                                            DeviceAuditManager.unbanTarget(dev.deviceId, if (ipIsBanned) dev.lastIp else null)
                                                .onSuccess { ToastManager.showToast("Unbanned"); reload() }
                                                .onFailure { ToastManager.showToast(it.message ?: "Failed") }
                                        }
                                    },
                                    onRemove = {
                                        scope.launch {
                                            DeviceAuditManager.removeDevice(dev.deviceId)
                                                .onSuccess { ToastManager.showToast("Removed device"); reload() }
                                                .onFailure { ToastManager.showToast(it.message ?: "Failed") }
                                        }
                                    }
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun CompactCircleAction(
    icon: ImageVector,
    contentDescription: String,
    tint: Color = TextPrimary,
    sizeDp: Int = 34,
    onClick: () -> Unit
) {
    Surface(
        onClick = onClick,
        shape = CircleShape,
        color = MaterialTheme.colorScheme.surfaceContainerLowest,
        border = BorderStroke(1.dp, Color(0x22FFFFFF)),
        modifier = Modifier.size(sizeDp.dp).bouncyTouch()
    ) {
        Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize()) {
            Icon(icon, contentDescription = contentDescription, tint = tint, modifier = Modifier.size((sizeDp * 0.5).dp))
        }
    }
}

@Composable
private fun AuditStatTile(
    label: String,
    value: String,
    color: Color,
    isSelected: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    Surface(
        onClick = onClick,
        shape = RoundedCornerShape(14.dp),
        color = if (isSelected) color.copy(alpha = 0.22f) else color.copy(alpha = 0.11f),
        border = BorderStroke(if (isSelected) 1.6.dp else 1.dp, if (isSelected) color else color.copy(alpha = 0.35f)),
        modifier = modifier.bouncyTouch()
    ) {
        Column(modifier = Modifier.padding(horizontal = 10.dp, vertical = 8.dp), horizontalAlignment = Alignment.Start) {
            Text(value, color = color, fontSize = 15.sp, fontWeight = FontWeight.Black)
            Text(label, color = TextPrimary, fontSize = 10.5.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

@Composable
private fun BannedIpRow(entry: AuditBannedIpEntry, onUnbanIp: () -> Unit) {
    Surface(
        shape = RoundedCornerShape(14.dp),
        color = Color(0x22EF4444),
        border = BorderStroke(1.dp, Color(0x66EF4444)),
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.SpaceBetween
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text("BANNED IP: ${entry.ip}", color = Color(0xFFFCA5A5), fontSize = 12.sp, fontWeight = FontWeight.Bold)
                Text(entry.reason, color = TextSecondary, fontSize = 11.sp)
            }
            OutlinedButton(onClick = onUnbanIp, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                Text("Unban IP", fontSize = 11.sp, color = Color(0xFF34D399))
            }
        }
    }
}

@Composable
private fun AuditDeviceCard(
    device: AuditDeviceEntry,
    isCurrentDevice: Boolean,
    ipIsBanned: Boolean,
    isVoucherFiltered: Boolean = false,
    onFilterByVoucher: (String) -> Unit = {},
    onCopy: (String, String) -> Unit,
    onBanDevice: () -> Unit,
    onBanIp: () -> Unit,
    onUnban: () -> Unit,
    onRemove: () -> Unit
) {
    val isOwner = device.accountType == "OWNER"
    val acctColor = when (device.accountType) {
        "OWNER" -> Color(0xFFE50914)
        "VIP" -> Color(0xFFF59E0B)
        else -> Color(0xFF38BDF8)
    }
    val platformIcon = if (device.platform == "WINDOWS") Icons.Default.Computer else Icons.Default.Smartphone
    val badgeText = if (device.accountType == "VOUCHER" && device.accountRef.isNotBlank()) device.accountRef else device.accountType
    val modelText = device.deviceName.ifBlank { device.platform }
    val daysLeft = if (device.expiresAt > System.currentTimeMillis()) {
        ((device.expiresAt - System.currentTimeMillis()) / 86_400_000L).coerceAtLeast(1L)
    } else 0L

    Surface(
        shape = RoundedCornerShape(18.dp),
        color = if (device.isBanned || ipIsBanned) Color(0x1AEF4444) else MaterialTheme.colorScheme.surfaceContainerLowest,
        border = BorderStroke(1.dp, if (device.isBanned || ipIsBanned) Color(0x66EF4444) else Color(0x1FFFFFFF)),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.fillMaxWidth().padding(13.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.SpaceBetween, modifier = Modifier.fillMaxWidth()) {
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.weight(1f).padding(end = 8.dp)) {
                    Icon(platformIcon, contentDescription = null, tint = acctColor, modifier = Modifier.size(20.dp))
                    Spacer(modifier = Modifier.width(8.dp))
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        val isVoucherBadge = device.accountType == "VOUCHER" && device.accountRef.isNotBlank()
                        Surface(
                            shape = RoundedCornerShape(6.dp),
                            color = acctColor.copy(alpha = 0.2f),
                            border = if (isVoucherFiltered) BorderStroke(1.dp, acctColor) else null,
                            modifier = if (isVoucherBadge) Modifier.clickable { onFilterByVoucher(device.accountRef) } else Modifier
                        ) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(3.dp),
                                modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                            ) {
                                Text(badgeText, color = acctColor, fontSize = 10.sp, fontWeight = FontWeight.Black)
                                if (isVoucherBadge) {
                                    Icon(Icons.Default.FilterAlt, contentDescription = "Filter by voucher", tint = acctColor, modifier = Modifier.size(11.dp))
                                }
                            }
                        }
                        Text(modelText, color = TextPrimary, fontSize = 12.5.sp, fontWeight = FontWeight.Bold, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false))
                        if (device.appVersion.isNotBlank()) {
                            Text("v${device.appVersion.removePrefix("v")}", color = TextSecondary, fontSize = 10.5.sp)
                        }
                    }
                }
                Text(formatRelativeAuditTime(device.lastSeen), color = TextSecondary, fontSize = 10.sp)
            }

            if (device.holderName.isNotBlank() || device.voucherNote.isNotBlank() || daysLeft > 0) {
                val infoParts = buildList {
                    if (device.holderName.isNotBlank()) add(device.holderName)
                    if (device.voucherNote.isNotBlank()) add(device.voucherNote)
                    if (daysLeft > 0) add("${daysLeft}d left")
                }
                Text(infoParts.joinToString(" • "), color = TextPrimary, fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold)
            }

            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(
                    text = "IP: ${device.lastIp.ifBlank { "—" }}",
                    color = TextSecondary,
                    fontSize = 11.sp,
                    textDecoration = if (device.lastIp.isNotBlank()) TextDecoration.Underline else TextDecoration.None,
                    modifier = if (device.lastIp.isNotBlank()) Modifier.clickable { onCopy("IP", device.lastIp) } else Modifier
                )
                Text("• First seen ${formatRelativeAuditTime(device.firstSeen)}", color = TextSecondary, fontSize = 11.sp)
                if (device.isBanned || ipIsBanned) {
                    Surface(shape = RoundedCornerShape(6.dp), color = Color(0x33EF4444)) {
                        Text("BANNED", color = Color(0xFFFCA5A5), fontSize = 9.sp, fontWeight = FontWeight.Black, modifier = Modifier.padding(horizontal = 5.dp, vertical = 1.dp))
                    }
                }
            }

            Text(
                text = "ID: ${device.deviceId}",
                color = TextSecondary,
                fontSize = 10.5.sp,
                fontFamily = FontFamily.Monospace,
                textDecoration = TextDecoration.Underline,
                modifier = Modifier.clickable { onCopy("Device ID", device.deviceId) }
            )

            if (!isOwner || !isCurrentDevice) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 2.dp)) {
                    if (!isOwner) {
                        if (device.isBanned || ipIsBanned) {
                            OutlinedButton(onClick = onUnban, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                                Text("Unban", color = Color(0xFF34D399), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                            }
                        } else {
                            OutlinedButton(onClick = onBanDevice, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                                Text("Ban Device", color = Color(0xFFF87171), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                            }
                            if (device.lastIp.isNotBlank() && device.lastIp != "unknown") {
                                OutlinedButton(onClick = onBanIp, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                                    Text("Ban IP", color = Color(0xFFEF4444), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                                }
                            }
                        }
                    }
                    if (!device.isBanned && !ipIsBanned) {
                        OutlinedButton(onClick = onRemove, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                            Text("Remove", color = TextSecondary, fontSize = 11.sp, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }
        }
    }
}

private fun formatRelativeAuditTime(tsMs: Long): String {
    if (tsMs <= 0L) return "—"
    val diffSec = ((System.currentTimeMillis() - tsMs) / 1000L).coerceAtLeast(0L)
    return when {
        diffSec < 60 -> "Just now"
        diffSec < 3600 -> "${diffSec / 60}m ago"
        diffSec < 86400 -> "${diffSec / 3600}h ago"
        else -> "${diffSec / 86400}d ago"
    }
}
