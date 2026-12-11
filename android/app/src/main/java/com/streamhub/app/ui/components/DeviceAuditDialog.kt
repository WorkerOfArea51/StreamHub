package com.streamhub.app.ui.components

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.streamhub.app.data.*
import com.streamhub.app.ui.theme.TextPrimary
import com.streamhub.app.ui.theme.TextSecondary
import kotlinx.coroutines.launch

@Composable
fun DeviceAuditDialog(onDismiss: () -> Unit) {
    val scope = rememberCoroutineScope()
    var snapshot by remember { mutableStateOf<DeviceAuditSnapshot?>(null) }
    var isLoading by remember { mutableStateOf(true) }
    var errorMsg by remember { mutableStateOf<String?>(null) }
    var selectedFilter by remember { mutableStateOf("ALL") }
    var vipLimitDraft by remember { mutableIntStateOf(0) }
    var isSavingLimit by remember { mutableStateOf(false) }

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

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnClickOutside = false)
    ) {
        Card(
            shape = RoundedCornerShape(26.dp),
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
            modifier = Modifier.fillMaxWidth(0.95f).fillMaxHeight(0.90f)
        ) {
            Column(modifier = Modifier.fillMaxSize().padding(18.dp)) {
                // Header
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("Device & VIP Audit", color = TextPrimary, fontSize = 18.sp, fontWeight = FontWeight.Black)
                        Text("Track VIP sharing, phones/PCs & ban devices or IPs", color = TextSecondary, fontSize = 11.sp)
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        IconButton(onClick = { reload() }, modifier = Modifier.size(34.dp).clip(CircleShape).background(MaterialTheme.colorScheme.surfaceContainerLowest)) {
                            Icon(Icons.Default.Refresh, contentDescription = "Refresh", tint = TextPrimary, modifier = Modifier.size(17.dp))
                        }
                        IconButton(onClick = onDismiss, modifier = Modifier.size(34.dp).clip(CircleShape).background(MaterialTheme.colorScheme.surfaceContainerLowest)) {
                            Icon(Icons.Default.Close, contentDescription = "Close", tint = TextSecondary, modifier = Modifier.size(17.dp))
                        }
                    }
                }

                Spacer(modifier = Modifier.height(12.dp))

                if (isLoading && snapshot == null) {
                    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        CircularProgressIndicator(color = Color(0xFFE50914))
                    }
                } else if (errorMsg != null && snapshot == null) {
                    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally) {
                            Text(errorMsg ?: "Error", color = Color(0xFFFF6B6B), fontSize = 13.sp)
                            Spacer(modifier = Modifier.height(10.dp))
                            Button(onClick = { reload() }) { Text("Retry") }
                        }
                    }
                } else {
                    val data = snapshot ?: DeviceAuditSnapshot()
                    val summary = data.summary

                    // Summary Metrics Strip
                    Row(
                        modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        AuditStatPill("Active 15m", summary.active15m.toString(), Color(0xFF10B981))
                        AuditStatPill("VIP", summary.vipCount.toString(), Color(0xFFF59E0B))
                        AuditStatPill("Phones", summary.phones.toString(), Color(0xFF38BDF8))
                        AuditStatPill("PCs", summary.pcs.toString(), Color(0xFFA855F7))
                        AuditStatPill("Vouchers", summary.voucherCount.toString(), Color(0xFF60A5FA))
                        AuditStatPill("Banned", summary.bannedCount.toString(), Color(0xFFEF4444))
                    }

                    Spacer(modifier = Modifier.height(10.dp))

                    // Optional VIP Max Device Limit Control
                    Surface(
                        shape = RoundedCornerShape(16.dp),
                        color = MaterialTheme.colorScheme.surfaceContainerLowest,
                        border = BorderStroke(1.dp, Color(0x33F59E0B)),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Row(
                            modifier = Modifier.fillMaxWidth().padding(12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.SpaceBetween
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text("Permanent VIP Device Limit", color = TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Bold)
                                Text(
                                    text = if (vipLimitDraft <= 0) "Unlimited devices" else "Max $vipLimitDraft devices allowed",
                                    color = if (vipLimitDraft <= 0) TextSecondary else Color(0xFFFBBF24),
                                    fontSize = 11.sp
                                )
                            }
                            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                IconButton(
                                    onClick = { if (vipLimitDraft > 0) vipLimitDraft-- },
                                    modifier = Modifier.size(30.dp).clip(CircleShape).background(Color(0x22FFFFFF))
                                ) {
                                    Icon(Icons.Default.Remove, contentDescription = "Decrease", tint = TextPrimary, modifier = Modifier.size(16.dp))
                                }
                                Text(
                                    text = if (vipLimitDraft <= 0) "∞" else vipLimitDraft.toString(),
                                    color = TextPrimary,
                                    fontSize = 14.sp,
                                    fontWeight = FontWeight.Black,
                                    modifier = Modifier.padding(horizontal = 4.dp)
                                )
                                IconButton(
                                    onClick = { if (vipLimitDraft < 500) vipLimitDraft++ },
                                    modifier = Modifier.size(30.dp).clip(CircleShape).background(Color(0x22FFFFFF))
                                ) {
                                    Icon(Icons.Default.Add, contentDescription = "Increase", tint = TextPrimary, modifier = Modifier.size(16.dp))
                                }
                                Button(
                                    enabled = !isSavingLimit && vipLimitDraft != data.vipMaxDevices,
                                    onClick = {
                                        scope.launch {
                                            isSavingLimit = true
                                            DeviceAuditManager.setVipMaxDevices(vipLimitDraft)
                                                .onSuccess {
                                                    ToastManager.showToast(
                                                        if (it <= 0) "VIP limit set to Unlimited"
                                                        else "VIP limit updated to $it devices"
                                                    )
                                                    reload()
                                                }
                                                .onFailure { ToastManager.showToast(it.message ?: "Save failed") }
                                            isSavingLimit = false
                                        }
                                    },
                                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFFF59E0B)),
                                    shape = CircleShape,
                                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
                                    modifier = Modifier.height(30.dp)
                                ) {
                                    Text("Save", color = Color.Black, fontSize = 11.sp, fontWeight = FontWeight.Bold)
                                }
                            }
                        }
                    }

                    Spacer(modifier = Modifier.height(10.dp))

                    // Filter Chips
                    val filters = listOf("ALL" to "All", "VIP" to "VIP", "VOUCHER" to "Vouchers", "ANDROID" to "Phones", "WINDOWS" to "PCs", "BANNED" to "Banned")
                    Row(
                        modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        filters.forEach { (key, label) ->
                            val selected = selectedFilter == key
                            FilterChip(
                                selected = selected,
                                onClick = { selectedFilter = key },
                                label = { Text(label, fontSize = 11.sp, fontWeight = FontWeight.Bold) }
                            )
                        }
                    }

                    Spacer(modifier = Modifier.height(8.dp))

                    val filteredDevices = remember(data.devices, selectedFilter) {
                        when (selectedFilter) {
                            "VIP" -> data.devices.filter { it.accountType == "VIP" }
                            "VOUCHER" -> data.devices.filter { it.accountType == "VOUCHER" }
                            "ANDROID" -> data.devices.filter { it.platform == "ANDROID" }
                            "WINDOWS" -> data.devices.filter { it.platform == "WINDOWS" }
                            "BANNED" -> data.devices.filter { it.isBanned }
                            else -> data.devices
                        }
                    }

                    val bannedIpSet = remember(data.bannedIps) { data.bannedIps.map { it.ip }.toSet() }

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
                                ipIsBanned = ipIsBanned,
                                onBanDevice = {
                                    scope.launch {
                                        DeviceAuditManager.banTarget(dev.deviceId, null, banDevice = true, banIp = false)
                                            .onSuccess { ToastManager.showToast("Banned device"); reload() }
                                            .onFailure { ToastManager.showToast(it.message ?: "Failed") }
                                    }
                                },
                                onBanIp = {
                                    scope.launch {
                                        DeviceAuditManager.banTarget(dev.deviceId, dev.lastIp, banDevice = true, banIp = true)
                                            .onSuccess { ToastManager.showToast("Banned device & IP ${dev.lastIp}"); reload() }
                                            .onFailure { ToastManager.showToast(it.message ?: "Failed") }
                                    }
                                },
                                onUnban = {
                                    scope.launch {
                                        DeviceAuditManager.unbanTarget(dev.deviceId, if (ipIsBanned) dev.lastIp else null)
                                            .onSuccess { ToastManager.showToast("Unbanned"); reload() }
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

@Composable
private fun AuditStatPill(label: String, value: String, color: Color) {
    Surface(
        shape = RoundedCornerShape(12.dp),
        color = color.copy(alpha = 0.14f),
        border = BorderStroke(1.dp, color.copy(alpha = 0.45f))
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(5.dp)
        ) {
            Text(value, color = color, fontSize = 13.sp, fontWeight = FontWeight.Black)
            Text(label, color = TextPrimary, fontSize = 11.sp, fontWeight = FontWeight.SemiBold)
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
    ipIsBanned: Boolean,
    onBanDevice: () -> Unit,
    onBanIp: () -> Unit,
    onUnban: () -> Unit
) {
    val isOwner = device.accountType == "OWNER"
    val acctColor = when (device.accountType) {
        "OWNER" -> Color(0xFFE50914)
        "VIP" -> Color(0xFFF59E0B)
        else -> Color(0xFF38BDF8)
    }
    val platformIcon = if (device.platform == "WINDOWS") Icons.Default.Computer else Icons.Default.Smartphone

    Surface(
        shape = RoundedCornerShape(16.dp),
        color = if (device.isBanned || ipIsBanned) Color(0x1AEF4444) else MaterialTheme.colorScheme.surfaceContainerLowest,
        border = BorderStroke(1.dp, if (device.isBanned || ipIsBanned) Color(0x66EF4444) else Color(0x1FFFFFFF)),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.fillMaxWidth().padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.SpaceBetween, modifier = Modifier.fillMaxWidth()) {
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.weight(1f)) {
                    Icon(platformIcon, contentDescription = null, tint = acctColor, modifier = Modifier.size(20.dp))
                    Spacer(modifier = Modifier.width(8.dp))
                    Column {
                        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            Surface(shape = RoundedCornerShape(6.dp), color = acctColor.copy(alpha = 0.2f)) {
                                Text(
                                    text = if (device.accountType == "VOUCHER" && device.accountRef.isNotBlank()) device.accountRef else device.accountType,
                                    color = acctColor,
                                    fontSize = 10.sp,
                                    fontWeight = FontWeight.Black,
                                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                )
                            }
                            Text(device.platform, color = TextPrimary, fontSize = 12.sp, fontWeight = FontWeight.Bold)
                            if (device.isBanned || ipIsBanned) {
                                Surface(shape = RoundedCornerShape(6.dp), color = Color(0x33EF4444)) {
                                    Text("BANNED", color = Color(0xFFFCA5A5), fontSize = 9.sp, fontWeight = FontWeight.Black, modifier = Modifier.padding(horizontal = 5.dp, vertical = 1.dp))
                                }
                            }
                        }
                        Text(
                            text = "ID: ${device.deviceId.take(12)}…  •  IP: ${device.lastIp.ifBlank { "—" }}",
                            color = TextSecondary,
                            fontSize = 11.sp,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                }
                Text(formatRelativeAuditTime(device.lastSeen), color = TextSecondary, fontSize = 10.sp)
            }

            if (!isOwner) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (device.isBanned || ipIsBanned) {
                        OutlinedButton(onClick = onUnban, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                            Text("Unban", color = Color(0xFF34D399), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                        }
                    } else {
                        OutlinedButton(onClick = onBanDevice, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                            Text("Kick / Ban Device", color = Color(0xFFF87171), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                        }
                        if (device.lastIp.isNotBlank() && device.lastIp != "unknown") {
                            OutlinedButton(onClick = onBanIp, contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp), modifier = Modifier.height(30.dp)) {
                                Text("Ban IP", color = Color(0xFFEF4444), fontSize = 11.sp, fontWeight = FontWeight.Bold)
                            }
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
