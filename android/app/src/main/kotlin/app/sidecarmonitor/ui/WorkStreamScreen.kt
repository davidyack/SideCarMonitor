package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.filled.Sensors
import androidx.compose.material.icons.filled.TaskAlt
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.OfflineCache
import app.sidecarmonitor.data.WorkStreamInfo
import app.sidecarmonitor.data.WsCard
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * Workstream: the cards waiting in CoWorkStream Personal on the kiosk PC, filtered All / Needs you / Review / Watch as
 * the kiosk groups them, and the opened card with its text, a decision's options (one Approve per option, the
 * recommended one starred), sources and verbs. Approve, Reject, Resolved, Escalate and Approve all ask first. Actions
 * go to the kiosk live, never through the outbox: out of reach, the card stays and it says to try again.
 * Tablets (two panes): the list on the left, the card on the right.
 */
@Composable
fun WorkStreamScreen(vm: AppViewModel, focusId: String? = null, onFocused: () -> Unit = {}, onOpenTarget: (app.sidecarmonitor.data.WsTarget) -> Unit = {}, onBack: () -> Unit) {
    var info by remember { mutableStateOf<WorkStreamInfo?>(null) }
    var loadError by remember { mutableStateOf<String?>(null) }
    var filter by rememberSaveable { mutableStateOf("all") }
    var selectedId by rememberSaveable { mutableStateOf<String?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    var reload by remember { mutableStateOf(0) }
    val scope = rememberCoroutineScope()
    val stale by OfflineCache.staleSince.collectAsState()
    val context = LocalContext.current
    // Opened from a notification: show that card (or say it's gone once the list is in).
    var pendingFocus by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(focusId) {
        if (focusId != null) { filter = "all"; selectedId = focusId; message = null; pendingFocus = focusId; onFocused() }
    }
    LaunchedEffect(info, pendingFocus) {
        val id = pendingFocus ?: return@LaunchedEffect
        val i = info ?: return@LaunchedEffect
        if (i.items.none { it.id == id }) { message = "That card is no longer waiting."; if (selectedId == id) selectedId = null }
        pendingFocus = null
    }

    LaunchedEffect(reload) {
        while (true) {
            val k = vm.kiosk
            if (k == null) loadError = "Not paired" else runCatching { k.workStream() }
                .onSuccess { info = it; loadError = null }
                .onFailure { loadError = "Can't reach the kiosk" }
            delay(30_000)
        }
    }

    fun act(card: WsCard, action: String, label: String, option: String?) {
        if (busy) return
        scope.launch {
            busy = true
            // workStreamAction returns null on success, so "not paired" must be checked separately.
            val k = vm.kiosk
            val error = if (k == null) "Not paired" else k.workStreamAction(card.id, action, option)
            busy = false
            if (error == null) {
                message = "$label: ${card.title}"
                app.sidecarmonitor.reminders.WorkStreamAlerts.cancel(context, card.id)
                info = info?.let { i -> i.copy(items = i.items.filter { it.id != card.id }) }
                if (selectedId == card.id) selectedId = null
                reload++
            } else message = "Couldn't do that: $error"
        }
    }

    val all = info?.items.orEmpty()
    val cards = all.filter { filter == "all" || it.group == filter }
    val selected = all.firstOrNull { it.id == selectedId }
    // Verbs are off only when the kiosk answers but CoWorkStream itself is down (taps can't work then).
    val canAct = info?.connected == true || stale != null

    val list: @Composable () -> Unit = {
        WorkStreamList(info, loadError, stale != null, all, cards, filter, { filter = it; selectedId = null }, message, selectedId,
            onRefresh = { reload++ }, onBack = onBack) { selectedId = it.id; message = null }
    }
    val detail: @Composable (WsCard) -> Unit = { c ->
        WorkStreamDetail(c, enabled = canAct && !busy, busy = busy, onOpenTarget = onOpenTarget) { action, label, option -> act(c, action, label, option) }
    }

    if (isTwoPane()) Row(Modifier.fillMaxSize()) {
        Box(Modifier.weight(1f)) { list() }
        Box(Modifier.weight(1.2f).fillMaxHeight().background(SideCarColors.Panel)) {
            if (selected != null) detail(selected)
            else Text(if (all.isEmpty()) "Nothing waiting." else "Tap a card to open it here.", Modifier.padding(24.dp), color = SideCarColors.Muted)
        }
    } else if (selected != null) {
        androidx.activity.compose.BackHandler { selectedId = null }
        Column(Modifier.fillMaxSize()) {
            PageHeader(selected.categoryLabel.ifBlank { "Card" }) { selectedId = null }
            if (message != null) Text(message!!, Modifier.padding(horizontal = 16.dp), color = SideCarColors.Amber, fontSize = 14.sp)
            detail(selected)
        }
    } else list()
}

@Composable
private fun WorkStreamList(
    info: WorkStreamInfo?, loadError: String?, savedCopy: Boolean, all: List<WsCard>, cards: List<WsCard>,
    filter: String, setFilter: (String) -> Unit, message: String?, selectedId: String?,
    onRefresh: () -> Unit, onBack: () -> Unit, onOpen: (WsCard) -> Unit,
) {
    Column(Modifier.fillMaxSize()) {
        PageHeader("Workstream", onBack)
        // Why the list may be old: the kiosk is out of reach (saved copy), or CoWorkStream on the kiosk is down.
        val why = when {
            info == null -> loadError ?: "Loading…"
            !info.available -> info.problem ?: "Workstream is turned off on the kiosk"
            savedCopy -> "Kiosk out of reach · showing the saved list"
            !info.connected -> (info.problem ?: "CoWorkStream isn't answering") + (if (all.isNotEmpty()) " · showing the last list" else "")
            else -> null
        }
        val counts = if (all.isEmpty()) "Nothing waiting" else "${all.size} waiting · ${all.count { it.group == "needs-you" }} need you"
        Text(listOfNotNull(why, if (info != null) counts else null).joinToString(" · "), Modifier.padding(horizontal = 16.dp),
            color = if (why != null) SideCarColors.Amber else SideCarColors.Muted, fontSize = 14.sp)
        Row(Modifier.padding(horizontal = 12.dp, vertical = 8.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            listOf("all" to "All", "needs-you" to "Needs you", "review" to "Review", "watch" to "Watch").forEach { (k, label) ->
                val n = all.count { k == "all" || it.group == k }
                Text(if (n > 0) "$label ($n)" else label, Modifier.background(if (filter == k) SideCarColors.Cobalt else SideCarColors.Panel)
                    .clickable { setFilter(k) }.padding(horizontal = 14.dp, vertical = 12.dp), fontSize = 15.sp)
            }
            Text("Refresh", Modifier.background(SideCarColors.Panel).clickable(onClick = onRefresh)
                .padding(horizontal = 14.dp, vertical = 12.dp), fontSize = 15.sp)
        }
        if (message != null) Text(message, Modifier.padding(horizontal = 16.dp, vertical = 4.dp), color = SideCarColors.Amber, fontSize = 14.sp)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (info != null && cards.isEmpty())
                Text(if (all.isEmpty()) "All clear: no agent is waiting on you." else "Nothing in this filter.",
                    Modifier.padding(8.dp), color = SideCarColors.Muted)
            cards.forEach { c ->
                Row(Modifier.fillMaxWidth().heightIn(min = 64.dp)
                    .background(if (c.id == selectedId) SideCarColors.Cobalt else SideCarColors.Panel)
                    .clickable { onOpen(c) }.padding(12.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Icon(glyph(c.category), null, Modifier.size(28.dp), tint = if (c.alert) SideCarColors.Alert else Color.White)
                    Column(Modifier.weight(1f)) {
                        Text(c.title, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Text(meta(c), fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
            androidx.compose.foundation.layout.Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
        }
    }
}

/** Approve, Reject, Resolved, Escalate and Approve all ask first, whatever the kiosk's flag says. */
private val confirmActions = setOf("approve", "reject", "resolve", "escalate", "approve-bundle")

@Composable
private fun WorkStreamDetail(c: WsCard, enabled: Boolean, busy: Boolean, onOpenTarget: (app.sidecarmonitor.data.WsTarget) -> Unit = {}, onAct: (action: String, label: String, option: String?) -> Unit) {
    // The verb waiting for its confirm: (action, label, option).
    var confirm by remember(c.id) { mutableStateOf<Triple<String, String, String?>?>(null) }
    val uri = LocalUriHandler.current

    @Composable
    fun verbButton(action: String, label: String, color: Color, option: String? = null, needsConfirm: Boolean = false) {
        Text(label, Modifier.fillMaxWidth().heightIn(min = 52.dp)
            .background(if (enabled) color else SideCarColors.PanelBorder)
            .clickable(enabled = enabled) { if (needsConfirm || action in confirmActions) confirm = Triple(action, label, option) else onAct(action, label, option) }
            .padding(horizontal = 16.dp, vertical = 14.dp), fontSize = 16.sp, color = if (enabled) Color.White else SideCarColors.Muted)
    }

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        TickerText(c.title, fontSize = 22.sp, fontWeight = FontWeight.SemiBold)
        val extra = listOfNotNull(c.target.takeIf { it.isNotBlank() }?.let { "to $it" })
        Text((listOf(meta(c)) + extra).joinToString(" · "), fontSize = 13.sp, color = SideCarColors.Muted)
        if (busy) Text("Sending…", color = SideCarColors.Amber, fontSize = 14.sp)

        // A decision: one Approve per option, the recommended one first and starred.
        if (c.category == "decision" && c.options.isNotEmpty()) {
            c.options.sortedByDescending { it.id == c.recommended }.forEach { o ->
                val rec = o.id == c.recommended
                verbButton("approve", (if (rec) "★ " else "") + "Approve: " + o.label.ifBlank { o.id },
                    if (rec) SideCarColors.Emerald else SideCarColors.Steel, option = o.id, needsConfirm = true)
                if (o.description.isNotBlank()) Text(o.description, fontSize = 13.sp, color = SideCarColors.Muted)
            }
        }
        // A card SideCar published: open its source (the year-end tax plan, a concern, the retirement plan, a holding).
        c.sidecarTarget?.takeIf { it.kind.isNotBlank() }?.let { t ->
            Text("↗ " + t.label.ifBlank { "Open in SideCar" }, Modifier.fillMaxWidth().background(SideCarColors.Cobalt)
                .clickable { onOpenTarget(t) }.padding(horizontal = 14.dp, vertical = 12.dp), fontSize = 15.sp, color = Color.White)
        }
        if (c.body.isNotBlank()) Markdown(c.body)
        if (c.suggestedRecovery.isNotBlank()) {
            Text("Suggested recovery", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = SideCarColors.Muted)
            Markdown(c.suggestedRecovery)
        }
        c.sources.filter { it.url.startsWith("http://") || it.url.startsWith("https://") }.forEach { s ->
            Text("↗ " + s.title.ifBlank { s.url }, Modifier.fillMaxWidth().background(SideCarColors.PanelBorder)
                .clickable { runCatching { uri.openUri(s.url) } }.padding(horizontal = 14.dp, vertical = 12.dp), fontSize = 15.sp)
        }
        c.verbs.forEach { v ->
            val color = when (v.action) {
                "reject", "escalate" -> SideCarColors.Alert
                "approve", "approve-bundle", "resolve" -> SideCarColors.Emerald
                else -> SideCarColors.Cobalt
            }
            verbButton(v.action, v.label.ifBlank { v.action }, color, needsConfirm = v.confirm)
        }
        androidx.compose.foundation.layout.Spacer(Modifier.heightIn(min = 96.dp))
    }

    confirm?.let { (action, label, option) ->
        AlertDialog(
            onDismissRequest = { confirm = null },
            title = { Text(label.removePrefix("★ ")) },
            text = { Text(c.title) },
            confirmButton = { TextButton(onClick = { confirm = null; onAct(action, label.removePrefix("★ "), option) }) { Text(label.removePrefix("★ ")) } },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("Cancel") } },
            containerColor = SideCarColors.Panel,
        )
    }
}

private fun glyph(category: String): ImageVector = when (category) {
    "decision" -> Icons.Filled.TaskAlt
    "prepared" -> Icons.Filled.Description
    "signal" -> Icons.Filled.Sensors
    "draft" -> Icons.Filled.Edit
    "incident" -> Icons.Filled.Warning
    else -> Icons.Filled.Inbox
}

private fun meta(c: WsCard): String = listOf(
    c.categoryLabel + (if (c.level.isNotBlank() && c.level != "medium" && c.level != "info") " (${c.level})" else ""),
    ago(c.created), c.attribution,
).filter { it.isNotBlank() }.joinToString(" · ")

private fun ago(iso: String): String {
    val at = runCatching { java.time.OffsetDateTime.parse(iso).toInstant() }
        .recoverCatching { java.time.LocalDateTime.parse(iso).atZone(java.time.ZoneId.systemDefault()).toInstant() }.getOrNull() ?: return ""
    val min = java.time.Duration.between(at, java.time.Instant.now()).toMinutes()
    return when {
        min < 1 -> "just now"
        min < 60 -> "$min min ago"
        min < 24 * 60 -> "${min / 60} h ago"
        else -> at.atZone(java.time.ZoneId.systemDefault()).format(java.time.format.DateTimeFormatter.ofPattern("EEE MMM d"))
    }
}
