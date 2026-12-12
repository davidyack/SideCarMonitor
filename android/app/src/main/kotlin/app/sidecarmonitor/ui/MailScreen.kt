package app.sidecarmonitor.ui

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.MailDigest
import app.sidecarmonitor.data.MailInfo
import app.sidecarmonitor.data.MailItem
import app.sidecarmonitor.data.MailItemActions
import app.sidecarmonitor.data.MailThread
import app.sidecarmonitor.data.Outbox
import app.sidecarmonitor.data.PlaybackMemory
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter

private const val STAR = "★"
private const val GITHUB_PRS = "GitHub PRs"

/**
 * Mail: digests of about 50 triaged messages from the hourly runs (CTC → "#  SideCar"). Each digest reads as text, plays as audio, and is archived
 * as a whole set (Archive is repeated at the bottom of a long set). GitHub PRs are folded by default; each mailing list is its own section with
 * ★ highlights. Each tagged line has an Actions menu for the messages it covers: Open, Unsubscribe, Summarize the whole thread, Back to Inbox, Make a to-do.
 */
@Composable
fun MailScreen(vm: AppViewModel, onBack: () -> Unit) {
    androidx.activity.compose.BackHandler(onBack = onBack)
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var info by remember { mutableStateOf<MailInfo?>(null) }
    var note by remember { mutableStateOf("") }
    var undoId by remember { mutableStateOf<String?>(null) }
    // Tap a digest's header to fold or open it, remembered per digest on this phone. Without a choice the newest is open, the rest folded.
    // GitHub PRs sections are folded by default; the ones you open are remembered too ("digestId|GitHub PRs").
    val prefs = remember { context.getSharedPreferences("mail", android.content.Context.MODE_PRIVATE) }
    val folded = remember { mutableStateListOf<String>().apply { addAll(prefs.getStringSet("folded", emptySet()).orEmpty()) } }
    val expanded = remember { mutableStateListOf<String>().apply { addAll(prefs.getStringSet("expanded", emptySet()).orEmpty()) } }
    val openSections = remember { mutableStateListOf<String>().apply { addAll(prefs.getStringSet("sections", emptySet()).orEmpty()) } }
    fun saveView() {
        prefs.edit().putStringSet("folded", folded.toSet()).putStringSet("expanded", expanded.toSet()).putStringSet("sections", openSections.toSet()).apply()
    }
    fun toggle(id: String, isOpen: Boolean) {
        if (isOpen) { expanded.remove(id); folded.add(id) } else { folded.remove(id); expanded.add(id) }
        saveView()
    }
    fun toggleSection(key: String) { if (!openSections.remove(key)) openSections.add(key); saveView() }
    val archived = remember { mutableStateListOf<String>() }
    // Lines made into a to-do in this visit ("digest|line text"): their menu says Added.
    val todoAdded = remember { mutableStateListOf<String>() }
    var player by remember { mutableStateOf<app.sidecarmonitor.data.BriefingPlayer?>(null) }
    var playingId by remember { mutableStateOf<String?>(null) }
    var playing by remember { mutableStateOf(false) }
    var position by remember { mutableStateOf(0) }
    var loadingId by remember { mutableStateOf<String?>(null) }
    var threadFor by remember { mutableStateOf<Pair<String, MailItem>?>(null) }

    suspend fun reload() {
        runCatching { vm.kiosk?.mail() }.getOrNull()?.let { m ->
            info = m
            if (m.available) { // forget digests that are gone
                val live = m.digests.map { it.id }.toSet()
                if (folded.removeAll { it !in live } or expanded.removeAll { it !in live } or openSections.removeAll { it.substringBefore('|') !in live }) saveView()
            }
        }
    }
    LaunchedEffect(Unit) {
        while (true) {
            reload()
            delay(if (info?.busy == true || info?.digests?.any { it.status == "writing" } == true) 3_000 else 60_000)
        }
    }
    LaunchedEffect(playingId) { while (playingId != null) { player?.let { position = it.currentPosition; playing = it.isPlaying }; delay(500) } }

    fun stop() {
        player?.let { p -> playingId?.let { PlaybackMemory.save(context, "mail:$it", p.currentPosition) }; runCatching { p.release() } }
        player = null; playingId = null; playing = false
    }
    DisposableEffect(Unit) { onDispose { stop() } }

    fun play(d: MailDigest) {
        if (playingId == d.id) { player?.let { if (it.isPlaying) it.pause() else it.start() }; return }
        stop()
        loadingId = d.id
        scope.launch {
            val bytes = runCatching { vm.kiosk?.mailDigestAudio(d.id) }.getOrNull()
            loadingId = null
            if (bytes == null) { note = "Couldn't download the digest audio"; return@launch }
            val file = java.io.File(context.cacheDir, "mail-digest.wav").apply { writeBytes(bytes) }
            val mp = runCatching { app.sidecarmonitor.data.BriefingPlayer.open(context, file) }
                .getOrElse { note = "Couldn't play the digest: ${it.message}"; return@launch }
            mp.setOnCompletionListener { PlaybackMemory.forget(context, "mail:${d.id}"); stop() }
            val at = PlaybackMemory.resume(context, "mail:${d.id}", mp)
            if (at > 0) note = "Picking up where you left off (${PlaybackMemory.format(at)})"
            mp.start()
            player = mp; playingId = d.id; playing = true
        }
    }

    fun archive(d: MailDigest) {
        if (playingId == d.id) stop()
        archived.add(d.id); undoId = d.id; note = "Archived the ${time(d.at, "h:mm a")} digest."
        scope.launch { vm.kiosk?.mailArchive(d.id, true) }
    }

    fun open(url: String) { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) } }
    // A mailto: unsubscribe opens a draft in the phone's mail app; nothing is sent for you.
    fun draft(mailto: String) { runCatching { context.startActivity(Intent(Intent.ACTION_SENDTO, Uri.parse(mailto))) } }

    fun addTodo(digestId: String, items: List<MailItem>, text: String, details: String? = null, key: String = "$digestId|$text") {
        todoAdded.add(key)
        scope.launch {
            val c = vm.kiosk ?: run { todoAdded.remove(key); note = "Not connected"; return@launch }
            note = when (val r = c.mailTodo(digestId, items.map { it.id }, text, details)) {
                is Outbox.Result.Sent -> {
                    val title = runCatching {
                        kotlinx.serialization.json.Json.parseToJsonElement(r.body).let { it as kotlinx.serialization.json.JsonObject }["title"]
                            ?.let { (it as kotlinx.serialization.json.JsonPrimitive).content }
                    }.getOrNull()
                    if (title.isNullOrBlank()) "Added to today's to-dos." else "Added to today's to-dos: $title"
                }
                is Outbox.Result.Offline -> "Saved. The to-do goes to the kiosk as soon as it's back in reach."
                is Outbox.Result.Refused -> { todoAdded.remove(key); "Couldn't add the to-do: ${r.reason}" }
            }
            undoId = null
        }
    }

    val lineActions = LineActionHandlers(
        load = { id -> vm.kiosk?.mailItemActions(id) },
        open = ::open, draft = ::draft,
        toInbox = { item ->
            scope.launch {
                val c = vm.kiosk ?: run { note = "Not connected"; return@launch }
                val refused = c.mailToInbox(item.id)
                note = refused?.let { "Couldn't move it back: $it" } ?: "Moving it back to the Inbox."
                undoId = null
                delay(2_000); reload()
            }
        },
        todo = { digestId, items, text -> addTodo(digestId, items, text) },
        thread = { digestId, item -> threadFor = digestId to item },
        added = todoAdded,
    )

    threadFor?.let { (digestId, item) ->
        ThreadDialog(vm, item, onTodo = { t -> addTodo(digestId, listOf(item), "Thread: ${t.subject.ifBlank { item.subject }}", t.summary, key = "$digestId|thread|${item.id}") },
            added = "$digestId|thread|${item.id}" in todoAdded, onOpen = { if (item.link.isNotEmpty()) open(item.link) }) { threadFor = null }
    }

    Column(Modifier.fillMaxSize()) {
        PageHeader("Mail", onBack)
        val i = info
        LazyColumn(Modifier.padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item {
                Text(
                    when {
                        i == null -> "Loading…"
                        !i.available -> "Mail isn't set up on the kiosk."
                        else -> (if (i.trial) "TRIAL: nothing is moved yet · " else "") + (if (i.busy) i.progress.ifEmpty { "Triaging new mail…" } else i.lastResult) + " · hourly · " + i.catchUp
                    }, fontSize = 13.sp, color = SideCarColors.Muted)
                Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (i?.catchingUp == true) Chip("Stop", SideCarColors.Alert) { scope.launch { vm.kiosk?.mailStop(); note = "Stopping the catch-up…" } }
                    Chip(if (i?.busy == true) i.progress.ifEmpty { "Triaging…" } else "Run now", SideCarColors.PanelBorder) {
                        scope.launch { vm.kiosk?.mailRun(); note = "Checking for new mail…"; delay(3_000); reload() }
                    }
                    if ((i?.smallDigests ?: 0) > 1 && i?.busy != true) Chip("Combine (${i?.smallDigests})", SideCarColors.PanelBorder) {
                        stop()
                        scope.launch { vm.kiosk?.mailCombine(); note = "Combining small digests into sets of about 50…"; delay(3_000); reload() }
                    }
                }
                if (note.isNotEmpty()) Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(note, fontSize = 14.sp, color = Color(0xFF6CB4FF), modifier = Modifier.weight(1f))
                    undoId?.let { id ->
                        Chip("Undo", SideCarColors.PanelBorder) {
                            archived.remove(id); undoId = null; note = ""
                            scope.launch { vm.kiosk?.mailArchive(id, false); reload() }
                        }
                    }
                }
            }
            val digests = i?.digests.orEmpty().filter { it.id !in archived }
            if (i?.available == true && digests.isEmpty()) item {
                Text("All caught up: no digests waiting.", fontSize = 15.sp, color = SideCarColors.Muted, modifier = Modifier.padding(vertical = 12.dp))
            }
            items(digests, key = { it.id }) { d ->
                Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(12.dp)).background(SideCarColors.Panel).padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    val isOpen = d.id in expanded || (d.id !in folded && d.id == digests.firstOrNull()?.id)
                    Row(Modifier.fillMaxWidth().heightIn(min = 44.dp).clip(RoundedCornerShape(8.dp)).clickable { toggle(d.id, isOpen) },
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(if (isOpen) "▾" else "▸", fontSize = 20.sp, color = SideCarColors.Muted)
                        Text((if (d.title.isNotEmpty()) "${d.title} · " else "") + "${time(d.at, "EEE h:mm a")} · ${d.sorted} triaged",
                            fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        when {
                            d.status == "writing" -> Text("Writing the digest…", fontSize = 14.sp, color = SideCarColors.Muted)
                            loadingId == d.id -> Chip("Loading…", SideCarColors.Cobalt) {}
                            playingId == d.id -> Chip(if (playing) "⏸ Pause  ${PlaybackMemory.format(position)}" else "▶ Play  ${PlaybackMemory.format(position)}", SideCarColors.Cobalt) { play(d) }
                            d.audio -> Chip("▶ Play", SideCarColors.Cobalt) { play(d) }
                        }
                        Chip("Archive", SideCarColors.Emerald) { archive(d) }
                    }
                    if (!isOpen) Text(d.counts, fontSize = 13.sp, color = SideCarColors.Muted)
                    if (isOpen) {
                        val sections = remember(d.text, d.order, d.items) { parseSections(d) }
                        // Text in a shape the sections don't recognize still shows (never an open digest with nothing in it).
                        if (sections.isEmpty() && d.text.isNotBlank()) Text(d.text, fontSize = 15.sp)
                        else DigestSections(d, sections, openSections, ::toggleSection, lineActions)
                        // A long set gets a second Archive at the bottom, so there's no scrolling back up to its header.
                        if (sections.sumOf { it.points.size } > 8)
                            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) { Chip("Archive", SideCarColors.Emerald) { archive(d) } }
                    }
                }
            }
            item { androidx.compose.foundation.layout.Spacer(Modifier.padding(40.dp)) }
        }
    }
}

/** What a line's Actions menu can do (wired up by MailScreen). */
private class LineActionHandlers(
    val load: suspend (String) -> MailItemActions?,
    val open: (String) -> Unit,
    val draft: (String) -> Unit,
    val toInbox: (MailItem) -> Unit,
    val todo: (String, List<MailItem>, String) -> Unit,
    val thread: (String, MailItem) -> Unit,
    val added: List<String>,
)

private class Section(val heading: String, val titled: Boolean, val points: List<Pair<String, List<MailItem>>>)

private val sectionHead = Regex("^(Kept for you|Dev|GitHub PRs|GitHub|Lists|Newsletters|Updates|Invites|Orders(?: & Receipts| and receipts)?|Notifications|Sales|Suspicious)\\s*[.:]\\s*", RegexOption.IGNORE_CASE)
/** "Newsletter: The Batch." and "List: MVP Discussion.": each newsletter and each mailing list is its own section. */
private val namedHead = Regex("^(Newsletter|List):\\s*(.+?)\\.?$", RegexOption.IGNORE_CASE)
private val lineTag = Regex("^\\[([^\\]]*)\\]\\s*")

/** The digest text as sections of points; each tagged point carries the messages it covers ("Kept for you" parts are skipped: still in the Inbox). */
private fun parseSections(d: MailDigest): List<Section> {
    var heading = "Kept for you"
    val byId = d.items.associateBy { it.id }
    val result = mutableListOf<Section>()
    d.text.split("\n\n").map { it.trim() }.filter { it.isNotEmpty() }.forEach { block ->
        val lines = block.split("\n").map { it.trim() }.filter { it.isNotEmpty() }.toMutableList()
        val named = namedHead.find(lines[0])
        val m = named ?: sectionHead.find(lines[0])
        if (named != null) { heading = (if (named.groupValues[1].equals("List", true)) "List" else "Newsletter") + " · " + named.groupValues[2]; lines[0] = "" }
        else if (m != null) { heading = m.groupValues[1]; lines[0] = lines[0].substring(m.value.length) }
        if (heading.equals("Kept for you", ignoreCase = true)) return@forEach
        val points = lines.filter { it.isNotEmpty() }.flatMap { line ->
            val tag = lineTag.find(line)
            if (tag != null) listOf(line.substring(tag.value.length) to Regex("M?(\\d+)").findAll(tag.groupValues[1])
                .mapNotNull { d.order.getOrNull(it.groupValues[1].toInt() - 1)?.let(byId::get) }.toList())
            else line.split(Regex("(?<=[.!?])\\s+(?=[A-Z0-9\"])")).filter { it.isNotBlank() }.map { it.trim() to emptyList<MailItem>() }
        }
        if (points.isNotEmpty()) result.add(Section(heading, m != null, points))
    }
    return result
}

private fun sectionColor(h: String) = when (h.lowercase()) {
    "kept for you" -> SideCarColors.Amber
    "dev" -> SideCarColors.Cobalt
    "lists" -> SideCarColors.Teal
    "newsletters" -> SideCarColors.Mauve
    "invites" -> SideCarColors.Emerald
    "notifications" -> Color(0xFF0A66C2)
    "sales" -> SideCarColors.Crimson
    "suspicious" -> SideCarColors.Alert
    else -> when {
        h.lowercase().startsWith("orders") -> SideCarColors.Emerald
        h.lowercase().startsWith("newsletter") -> SideCarColors.Mauve
        h.lowercase().startsWith("list") -> SideCarColors.Teal
        else -> SideCarColors.Steel
    }
}

/** The digest as section cards: colored stripe and heading per section, one point per line with its Actions menu; ★ lines highlighted. */
@Composable
private fun DigestSections(d: MailDigest, sections: List<Section>, openSections: List<String>, toggleSection: (String) -> Unit, actions: LineActionHandlers) {
    sections.forEach { s ->
        val color = sectionColor(s.heading)
        val stars = s.points.count { it.first.trimStart().startsWith(STAR) }
        val isPrs = s.heading.equals(GITHUB_PRS, ignoreCase = true)
        val key = "${d.id}|$GITHUB_PRS"
        val sectionFolded = isPrs && key !in openSections
        Row(Modifier.fillMaxWidth().height(androidx.compose.foundation.layout.IntrinsicSize.Min).clip(RoundedCornerShape(10.dp)).background(SideCarColors.Background)) {
            Box(Modifier.width(5.dp).fillMaxHeight().background(color))
            Column(Modifier.padding(start = 10.dp, top = 10.dp, end = 4.dp, bottom = 10.dp), verticalArrangement = Arrangement.spacedBy(7.dp)) {
                if (isPrs) {
                    // GitHub PRs: folded to its heading by default; tap to open (remembered per digest on this phone).
                    val count = s.points.flatMap { it.second }.map { it.id }.distinct().size.let { if (it > 0) it else s.points.size }
                    Row(Modifier.fillMaxWidth().heightIn(min = 44.dp).clip(RoundedCornerShape(6.dp)).clickable { toggleSection(key) },
                        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(if (sectionFolded) "▸" else "▾", fontSize = 16.sp, color = color)
                        Text("GITHUB PRS · $count ${if (count == 1) "message" else "messages"}", fontSize = 12.sp, fontWeight = FontWeight.Bold, color = color, letterSpacing = 1.sp)
                    }
                } else if (s.titled) Text(s.heading.uppercase() + if (stars > 0) " · $stars highlighted" else "", fontSize = 12.sp, fontWeight = FontWeight.Bold, color = color, letterSpacing = 1.sp)
                if (!sectionFolded) s.points.forEach { (text, items) ->
                    val star = text.trimStart().startsWith(STAR)
                    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(6.dp)).background(if (star) Color(0x24FFC400) else Color.Transparent)
                        .padding(horizontal = 4.dp, vertical = 2.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        val pad = if (items.isNotEmpty()) 12.dp else 0.dp
                        Text(if (star) STAR else "•", fontSize = 14.sp, color = if (star) SideCarColors.Amber else color, modifier = Modifier.padding(top = pad))
                        Text((if (star) text.trimStart().removePrefix(STAR).trimStart() else text) + if (items.size > 1) "  (${items.size})" else "",
                            fontSize = 14.sp, lineHeight = 21.sp, color = Color(0xFFE6E9ED), fontWeight = if (star) FontWeight.SemiBold else FontWeight.Normal,
                            modifier = Modifier.weight(1f).padding(vertical = pad))
                        if (items.isNotEmpty()) LineActions(d.id, text, items, actions)
                    }
                }
            }
        }
    }
}

/**
 * A tagged line's Actions: a 48dp button whose menu covers each message of the line (grouped "From — Subject" when several): Open, Unsubscribe
 * (opens the List-Unsubscribe page, where some senders unsubscribe at once, or a mail draft for a mailto: one; never sent for you), Summarize the whole thread (when the
 * conversation has more than one message), Back to Inbox; then Make a to-do for the line. Unsubscribe links and thread sizes load on tap.
 */
@Composable
private fun LineActions(digestId: String, text: String, items: List<MailItem>, h: LineActionHandlers) {
    val scope = rememberCoroutineScope()
    var open by remember { mutableStateOf(false) }
    var loading by remember { mutableStateOf(false) }
    var acts by remember { mutableStateOf<List<MailItemActions?>>(emptyList()) }
    Box {
        IconButton(onClick = {
            if (loading) return@IconButton
            loading = true
            scope.launch {
                acts = items.map { async { runCatching { h.load(it.id) }.getOrNull() } }.awaitAll()
                loading = false; open = true
            }
        }, modifier = Modifier.size(48.dp)) {
            if (loading) Text("…", fontSize = 18.sp, color = SideCarColors.Muted)
            else Icon(Icons.Filled.MoreVert, "Actions", Modifier.size(22.dp), tint = SideCarColors.Muted)
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            @Composable
            fun Entry(label: String, enabled: Boolean = true, onClick: () -> Unit) =
                DropdownMenuItem(text = { Text(label, fontSize = 15.sp) }, enabled = enabled, onClick = { open = false; onClick() },
                    modifier = Modifier.heightIn(min = 48.dp))
            items.forEachIndexed { n, item ->
                val a = acts.getOrNull(n)
                if (items.size > 1) {
                    if (n > 0) HorizontalDivider()
                    Text("${item.from} — ${item.subject}", fontSize = 12.sp, color = SideCarColors.Muted, maxLines = 2, overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp).width(260.dp))
                }
                val link = a?.link?.ifEmpty { null } ?: item.link
                if (link.isNotEmpty()) Entry("Open") { h.open(link) }
                when {
                    !a?.unsubscribeUrl.isNullOrEmpty() -> Entry("Opens the unsubscribe page (some unsubscribe immediately)") { h.open(a!!.unsubscribeUrl) }
                    !a?.unsubscribeMailto.isNullOrEmpty() -> Entry("Unsubscribe by email (opens a draft)") { h.draft(a!!.unsubscribeMailto) }
                }
                if ((a?.threadCount ?: 0) > 1) Entry("Summarize the whole thread (${a!!.threadCount})") { h.thread(digestId, item) }
                if (item.canReturn) Entry("Back to Inbox") { h.toInbox(item) }
                if (a == null) Text("Unsubscribe and thread options need the kiosk", fontSize = 12.sp, color = SideCarColors.Muted,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp).width(260.dp))
                else a.error?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Amber, modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp).width(260.dp)) }
            }
            HorizontalDivider()
            val done = "$digestId|$text" in h.added
            Entry(if (done) "Added to today's to-dos" else "Make a to-do", enabled = !done) { h.todo(digestId, items, text) }
        }
    }
}

/** Summarize the whole thread: live from the kiosk (never queued), light markdown, with Make a to-do (the summary as details) and Open. */
@Composable
private fun ThreadDialog(vm: AppViewModel, item: MailItem, onTodo: (MailThread) -> Unit, added: Boolean, onOpen: () -> Unit, onClose: () -> Unit) {
    var result by remember(item.id) { mutableStateOf<MailThread?>(null) }
    var error by remember(item.id) { mutableStateOf<String?>(null) }
    LaunchedEffect(item.id) {
        val c = vm.kiosk
        if (c == null) { error = "Summarizing a thread needs the kiosk, and it isn't connected."; return@LaunchedEffect }
        val (t, e) = c.mailThread(item.id)
        result = t; error = e
    }
    androidx.compose.ui.window.Dialog(onDismissRequest = onClose, properties = androidx.compose.ui.window.DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(SideCarColors.Background).padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Thread" + (result?.let { " · ${it.count} messages" } ?: ""), fontSize = 12.sp, color = SideCarColors.Muted)
                    Text(result?.subject?.ifBlank { null } ?: item.subject, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
                }
                Chip("Close", SideCarColors.Steel, onClose)
            }
            Column(Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState())) {
                when {
                    error != null -> Text(error!!, fontSize = 14.sp, color = SideCarColors.Amber)
                    result == null -> Text("Reading the thread and writing the summary… (up to a few minutes the first time)", fontSize = 14.sp, color = SideCarColors.Muted)
                    else -> Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(10.dp)) { Markdown(result!!.summary) }
                }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                result?.let { t -> Chip(if (added) "Added to to-dos" else "Make a to-do", if (added) SideCarColors.PanelBorder else SideCarColors.Emerald) { if (!added) onTodo(t) } }
                if (item.link.isNotEmpty()) Chip("Open", SideCarColors.Cobalt, onOpen)
            }
        }
    }
}

@Composable
private fun Chip(text: String, color: Color, onClick: () -> Unit) =
    Text(text, Modifier.clip(RoundedCornerShape(8.dp)).background(color).clickable(onClick = onClick).padding(horizontal = 14.dp, vertical = 10.dp),
        fontSize = 15.sp, color = Color.White)

private fun time(iso: String, pattern: String): String =
    runCatching { OffsetDateTime.parse(iso).atZoneSameInstant(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern(pattern)) }.getOrDefault("")
