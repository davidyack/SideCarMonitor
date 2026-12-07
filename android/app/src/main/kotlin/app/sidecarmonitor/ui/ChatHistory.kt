package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Delete
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.ChatSummary
import app.sidecarmonitor.data.ChatsInfo
import app.sidecarmonitor.data.LocalModelInfo
import kotlinx.coroutines.launch

/** The small "Local" tag on a bubble or a History row: written by the kiosk's local model. */
@Composable
internal fun LocalBadge() {
    Text("Local", Modifier.clip(RoundedCornerShape(8.dp)).background(SideCarColors.Teal.copy(alpha = 0.25f))
        .padding(horizontal = 7.dp, vertical = 2.dp), fontSize = 11.sp, color = Color(0xFF7FE3E1))
}

/** Where a chat started outside the chat screen ("Car" / "Watch"), shown on its History row. */
@Composable
internal fun SourceBadge(source: String) {
    Text(source.replaceFirstChar { it.uppercase() }, Modifier.clip(RoundedCornerShape(8.dp)).background(SideCarColors.Amber.copy(alpha = 0.22f))
        .padding(horizontal = 7.dp, vertical = 2.dp), fontSize = 11.sp, color = Color(0xFFFFD27F))
}

/**
 * Cloud | Local for this chat. Local is the kiosk's own model; when it isn't available the switch is disabled and
 * says why (e.g. "no model downloaded").
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ModelToggle(local: Boolean, info: LocalModelInfo?, onLocal: (Boolean) -> Unit, modifier: Modifier = Modifier) {
    val available = info?.available == true
    Column(modifier) {
        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
            SegmentedButton(selected = !local, onClick = { onLocal(false) }, shape = SegmentedButtonDefaults.itemShape(0, 2),
                modifier = Modifier.heightIn(min = 48.dp)) { Text("Cloud", fontSize = 15.sp) }
            SegmentedButton(selected = local, onClick = { onLocal(true) }, shape = SegmentedButtonDefaults.itemShape(1, 2),
                enabled = available || local, modifier = Modifier.heightIn(min = 48.dp)) { Text("Local", fontSize = 15.sp) }
        }
        val note = when {
            info == null -> null
            !available -> "Local isn't available: ${info.name.ifBlank { "not set up" }}"
            local && info.name.isNotBlank() -> info.name + if (info.running) "" else " · starts on your next message"
            else -> null
        }
        if (note != null) Text(note, Modifier.padding(top = 4.dp, start = 4.dp), fontSize = 12.sp, color = SideCarColors.Muted, maxLines = 2)
    }
}

/**
 * History: the saved chats on the kiosk, newest first (title, when, a preview, Local). Tap one to continue it; the
 * trash icon deletes it for good after a confirm. When the kiosk is out of reach it shows the saved list (from the
 * read cache) with deleting turned off.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ChatHistorySheet(
    current: String,
    load: suspend () -> Result<ChatsInfo?>,
    open: suspend (String) -> String?,
    delete: suspend (String) -> String?,
    onDismiss: () -> Unit,
) {
    val scope = rememberCoroutineScope()
    var info by remember { mutableStateOf<ChatsInfo?>(null) }
    var loading by remember { mutableStateOf(true) }
    var message by remember { mutableStateOf<String?>(null) }
    var confirm by remember { mutableStateOf<ChatSummary?>(null) }
    var busy by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) {
        load().onSuccess { i ->
            info = i
            if (i == null) message = "The kiosk doesn't keep chats yet (it needs an update)."
        }.onFailure { message = "Can't reach the kiosk, and there's no saved list yet." }
        loading = false
    }
    val offline = info?.savedAt != null

    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = SideCarColors.Background, contentColor = Color.White) {
        Column(Modifier.fillMaxWidth().padding(horizontal = 12.dp).navigationBarsPadding(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Chats", fontSize = 20.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(start = 4.dp))
            if (offline) Text("Kiosk out of reach · showing the saved list from ${clockTime(info!!.savedAt!!)}. Deleting needs the kiosk.",
                fontSize = 13.sp, color = SideCarColors.Amber, modifier = Modifier.padding(start = 4.dp))
            message?.let { Text(it, fontSize = 14.sp, color = Color(0xFFFF9AA2), modifier = Modifier.padding(start = 4.dp)) }
            when {
                loading -> Box(Modifier.fillMaxWidth().padding(32.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                info != null && info!!.chats.isEmpty() -> Text("No saved chats yet.", fontSize = 15.sp, color = SideCarColors.Muted,
                    modifier = Modifier.padding(start = 4.dp, top = 8.dp, bottom = 24.dp))
                info != null -> LazyColumn(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    items(info!!.chats, key = { it.id }) { c ->
                        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp))
                            .background(if (c.id == current) SideCarColors.Cobalt.copy(alpha = 0.22f) else SideCarColors.Panel)
                            .clickable(enabled = !busy) {
                                busy = true
                                scope.launch {
                                    val error = open(c.id)
                                    busy = false
                                    if (error == null) onDismiss() else message = error
                                }
                            }
                            .heightIn(min = 64.dp).padding(start = 14.dp, top = 10.dp, bottom = 10.dp),
                            verticalAlignment = Alignment.CenterVertically) {
                            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    Text(c.title.ifBlank { "Chat" }, Modifier.weight(1f, fill = false), fontSize = 16.sp,
                                        fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    c.source?.takeIf { it.isNotBlank() }?.let { SourceBadge(it) }
                                    if (c.local) LocalBadge()
                                }
                                Text(relativeTime(c.updated ?: c.created) + if (c.count > 0) " · ${c.count} messages" else "",
                                    fontSize = 12.sp, color = SideCarColors.Muted)
                                if (c.preview.isNotBlank()) Text(c.preview, fontSize = 14.sp, color = Color(0xFFC9D1D9), maxLines = 2,
                                    overflow = TextOverflow.Ellipsis)
                            }
                            IconButton(onClick = { confirm = c }, enabled = !offline && !busy, modifier = Modifier.size(56.dp)) {
                                Icon(Icons.Outlined.Delete, "Delete chat", Modifier.size(24.dp),
                                    tint = if (offline) SideCarColors.Muted.copy(alpha = 0.4f) else SideCarColors.Muted)
                            }
                        }
                    }
                    item { Box(Modifier.padding(bottom = 16.dp)) }
                }
            }
        }
    }

    confirm?.let { c ->
        AlertDialog(onDismissRequest = { confirm = null },
            title = { Text("Delete chat") },
            text = { Text("Delete this chat for good? It can't be undone.") },
            confirmButton = {
                TextButton(enabled = !busy, onClick = {
                    busy = true
                    scope.launch {
                        val error = delete(c.id)
                        busy = false
                        confirm = null
                        if (error == null) info = info?.copy(chats = info!!.chats.filter { it.id != c.id }) else message = error
                    }
                }) { Text("Delete", color = Color(0xFFFF9AA2)) }
            },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("Cancel") } })
    }
}

private fun parseWhen(s: String?): java.time.ZonedDateTime? {
    if (s.isNullOrBlank()) return null
    return runCatching { java.time.OffsetDateTime.parse(s).atZoneSameInstant(java.time.ZoneId.systemDefault()) }.getOrNull()
        ?: runCatching { java.time.LocalDateTime.parse(s).atZone(java.time.ZoneId.systemDefault()) }.getOrNull()
}

/** "just now", "12 min ago", "3:40 PM", "Yesterday", "Tue", "Nov 12". */
private fun relativeTime(s: String?): String {
    val t = parseWhen(s) ?: return ""
    val now = java.time.ZonedDateTime.now()
    val minutes = java.time.Duration.between(t, now).toMinutes()
    val days = java.time.temporal.ChronoUnit.DAYS.between(t.toLocalDate(), now.toLocalDate())
    return when {
        minutes < 1 -> "just now"
        minutes < 60 -> "$minutes min ago"
        days == 0L -> t.format(java.time.format.DateTimeFormatter.ofPattern("h:mm a"))
        days == 1L -> "Yesterday"
        days < 7 -> t.format(java.time.format.DateTimeFormatter.ofPattern("EEE"))
        t.year == now.year -> t.format(java.time.format.DateTimeFormatter.ofPattern("MMM d"))
        else -> t.format(java.time.format.DateTimeFormatter.ofPattern("MMM d, yyyy"))
    }
}

private fun clockTime(millis: Long): String =
    java.time.Instant.ofEpochMilli(millis).atZone(java.time.ZoneId.systemDefault()).format(java.time.format.DateTimeFormatter.ofPattern("h:mm a"))
