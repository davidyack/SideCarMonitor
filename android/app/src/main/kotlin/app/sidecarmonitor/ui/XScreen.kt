package app.sidecarmonitor.ui

import android.content.Intent
import android.net.Uri
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreHoriz
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.outlined.ChatBubbleOutline
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.LiPodcast
import app.sidecarmonitor.data.XInfo
import app.sidecarmonitor.data.XPost
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * X, read and sorted by the kiosk (same layout as LinkedIn): what's worth your attention on top, the briefing player
 * docked at the bottom, posts with their actions behind ⋯. Update (header) pulls up to 100 new posts (about $0.50).
 */
@Composable
fun XScreen(vm: AppViewModel, onBack: () -> Unit) {
    var info by remember { mutableStateOf<XInfo?>(null) }
    var tab by remember { mutableStateOf("signal") }
    var loaded by remember { mutableStateOf(false) }
    var analysisFor by remember { mutableStateOf<XPost?>(null) }
    val scope = rememberCoroutineScope()
    var nowIds by remember { mutableStateOf<List<String>>(emptyList()) }
    // While a briefing is under way the top card gives way to the post it's discussing (with Tag).
    var briefingActive by remember { mutableStateOf(false) }
    val dock = remember { DockControl() }
    var tagging by remember { mutableStateOf<TagTarget?>(null) }
    var briefingPosts by remember { mutableStateOf<Map<String, XPost>>(emptyMap()) }
    val listState = androidx.compose.foundation.lazy.rememberLazyListState()

    suspend fun reload() { info = runCatching { vm.kiosk?.x() }.getOrNull(); loaded = true }
    // A discussed post that isn't in the lists any more: look it up in the written briefing once.
    var lookedUp by remember { mutableStateOf<Set<String>>(emptySet()) }
    LaunchedEffect(nowIds) {
        val known = info?.let { it.signal + it.noise + it.saved }.orEmpty().map { it.id }.toSet() + briefingPosts.keys
        // Ids already looked up aren't fetched again (one missing from the written text too would otherwise
        // refetch it on every paragraph).
        val missing = nowIds.filter { it !in known && it !in lookedUp }
        if (missing.isNotEmpty()) vm.kiosk?.let { k ->
            val text = k.briefingText("x") ?: return@let // not reached: tried again on the next paragraph
            lookedUp = lookedUp + missing
            text.posts.forEach { (id, e) -> k.xPostFrom(e)?.let { briefingPosts = briefingPosts + (id to it) } }
        }
    }
    LaunchedEffect(Unit) { while (true) { reload(); delay(if (info?.busy == true || info?.podcast?.status == "preparing") 4_000 else 60_000) } }

    // View: the briefing as text, posts one tap away.
    var reading by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    if (reading) info?.let { x ->
        androidx.activity.compose.BackHandler { reading = false }
        BriefingReader("X briefing", "x", x.podcast, vm.kiosk, clear = { vm.kiosk?.xPodcastClear() },
            onClose = { reading = false }, onChanged = { scope.launch { reload() } }) { json ->
            vm.kiosk?.xPostFrom(json)?.let { p -> XCard(vm, p, nowDiscussing = false, onAnalyze = { analysisFor = p }) { scope.launch { reload() } } }
        }
        return
    }

    analysisFor?.let { p ->
        BackHandler { analysisFor = null }
        AnalysisView(vm, p) { analysisFor = null; scope.launch { reload() } }
        return
    }
    BackHandler(onBack = onBack)

    val i = info
    val busy = i?.busy == true
    val tabs = listOf("signal" to "Signal ${i?.signal?.size ?: 0}", "noise" to "Noise ${i?.noise?.size ?: 0}", "saved" to "Saved ${i?.saved?.size ?: 0}",
        "sources" to "Sources ${i?.noisy?.size ?: 0}", "ideas" to "Ideas")
    val wide = isWide()

    Box(Modifier.fillMaxSize().background(Fluent.Page)) {
        Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
            FluentHeader("X", onBack) {
                FIconButton(Icons.Filled.Refresh, if (busy) "Updating" else "Update", tint = if (busy) Fluent.Accent else Fluent.Text, enabled = !busy) {
                    scope.launch { vm.kiosk?.xUpdate(); delay(2000); reload() }
                }
                FIconButton(Icons.Outlined.ChatBubbleOutline, "Chat with SideCar") { vm.openAssistant(startListening = false) }
            }
            val body = Modifier.widthIn(max = 820.dp).fillMaxWidth()
            if (tab == "ideas") {
                Box(body.padding(horizontal = 16.dp, vertical = 8.dp)) { Segmented(tabs, tab, if (wide) 5 else 3) { tab = it } }
                Box(body) { IdeasList(vm) }
                return@Column
            }
            LazyColumn(body, state = listState, contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                if (briefingActive) {
                    // The post(s) the briefing is talking about right now, pinned at the top with Tag.
                    val all = i?.signal.orEmpty() + i?.noise.orEmpty() + i?.saved.orEmpty()
                    val now = nowIds.mapNotNull { id -> all.firstOrNull { it.id == id } ?: briefingPosts[id] }
                    if (now.isEmpty()) item(key = "now-none") { NowDiscussingPlaceholder() }
                    items(now, key = { "now-" + it.id }) { p ->
                        XNowCard(vm, p, onTag = { tagging = TagTarget(p.id, p.author, p.text) }, onAnalyze = { analysisFor = p }) { scope.launch { reload() } }
                    }
                }
                if (tab != "sources" && !briefingActive) item {
                    FeedHero(
                        problem = when {
                            i == null -> if (loaded) "Can't reach the kiosk" else null
                            !i.available -> "X isn't set up on the kiosk"
                            else -> null
                        },
                        updating = busy, lastChecked = i?.lastUpdate, lastResult = i?.lastResult.orEmpty(),
                        podcast = i?.podcast ?: LiPodcast(),
                        topics = i?.signal.orEmpty().take(3).map { FeedTopic(firstSentence(it.text), it.author) },
                    )
                }
                item { Box(Modifier.padding(top = 4.dp)) { Segmented(tabs, tab, if (wide) 5 else 3) { tab = it } } }
                if (tab == "sources") {
                    item { Text("Accounts that fill your timeline without signal. Unfollow asks you to confirm.", color = Fluent.Text2, fontSize = 14.sp, lineHeight = 20.sp) }
                    items(i?.noisy.orEmpty(), key = { it.id }) { a -> NoisyRow(vm, a) { scope.launch { reload() } } }
                    if (i?.noisy.isNullOrEmpty()) item { Text("No noisy accounts yet.", color = Fluent.Text2) }
                } else {
                    val posts = when (tab) { "noise" -> i?.noise; "saved" -> i?.saved; else -> i?.signal }.orEmpty()
                    items(posts, key = { it.id }) { p ->
                        XCard(vm, p, nowDiscussing = false, onAnalyze = { analysisFor = p }, onTag = { tagging = TagTarget(p.id, p.author, p.text) }) { scope.launch { reload() } }
                    }
                    if (posts.isEmpty() && i != null) item { Text(if (tab == "saved") "Nothing saved yet." else "Nothing here. Press Update to pull new posts.", color = Fluent.Text2) }
                    if (tab == "signal" && i != null) item { FeedHealth(i.health, i.noisy.size) { tab = "sources" } }
                }
                item { PlayerClearance() }
            }
        }
        i?.let { x ->
            BriefingDock(
                podcast = x.podcast, memoryKeyPrefix = "x",
                audio = { vm.kiosk?.xPodcastAudio() }, prepare = { vm.kiosk?.xPodcastPrepare() }, clear = { vm.kiosk?.xPodcastClear() },
                interrupt = { pos, heard -> vm.xInterrupt(pos, heard) },
                onView = { reading = true },
                modifier = Modifier.align(Alignment.BottomCenter).widthIn(max = 820.dp).padding(start = 12.dp, end = 12.dp, bottom = 16.dp),
                onNow = { ids -> if (ids != nowIds) { nowIds = ids; if (ids.isNotEmpty()) scope.launch { listState.animateScrollToItem(0) } } },
                onActive = { on -> if (on != briefingActive) { briefingActive = on; scope.launch { listState.animateScrollToItem(0) } } },
                control = dock,
                onChanged = { scope.launch { reload() } },
            )
        }
    }
    tagging?.let { t -> PostTagDialog(vm, "x", t, dock) { tagging = null } }
}

/** The post the briefing is on: Tag (follow-up to-do), Open post, Save, Replies analysis. */
@Composable
private fun XNowCard(vm: AppViewModel, p: XPost, onTag: () -> Unit, onAnalyze: () -> Unit, onChanged: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var status by remember(p.id) { mutableStateOf("") }
    NowDiscussingCard(p.author, listOf("@${p.username}".takeIf { p.username.isNotBlank() }, "${p.likes} likes · ${p.replies} replies").filterNotNull().joinToString(" · "), p.text,
        extra = { if (status.isNotBlank()) Text(status, color = Fluent.Text2, fontSize = 13.sp) }) {
        PrimaryButton("Tag · follow-up to-do", onClick = onTag)
        if (p.link.isNotBlank()) SecondaryButton("Open post") { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(p.link))) } }
        if (!p.saved) SecondaryButton("Save") { scope.launch { status = vm.kiosk?.xSave(p.id)?.let { "Couldn't save: $it" } ?: "Saved"; onChanged() } }
        SecondaryButton(if (p.analysis.isNotBlank()) "Replies analysis" else "Analyze replies (${p.replies})", onClick = onAnalyze)
    }
}

/** The first sentence of a post (for the top card), without links. */
private fun firstSentence(text: String): String {
    val clean = text.replace(Regex("""https?://\S+"""), "").replace(Regex("""^RT @\w+:\s*"""), "").trim()
    val end = Regex("""[.!?](\s|$)""").find(clean)?.range?.first
    return (if (end != null && end in 20..160) clean.substring(0, end + 1) else clean).trim()
}

/** A post: what was said first, who and engagement quietly under it, actions behind ⋯ (Unfollow asks first). */
@Composable
private fun XCard(vm: AppViewModel, p: XPost, nowDiscussing: Boolean, onAnalyze: () -> Unit, onTag: (() -> Unit)? = null, onChanged: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var menu by remember { mutableStateOf(false) }
    var confirmUnfollow by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf("") }
    fun open(url: String) = runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) }

    FCard(Modifier.fillMaxWidth().then(if (nowDiscussing) Modifier.border(2.dp, Fluent.Accent, Fluent.CardShape) else Modifier)) {
        Column(Modifier.padding(start = 16.dp, top = 16.dp, end = 4.dp, bottom = 4.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            val tags = listOfNotNull("Now discussing".takeIf { nowDiscussing }, "Repost".takeIf { p.repost }, "Saved".takeIf { p.saved },
                "Replies analyzed".takeIf { p.analysis.isNotBlank() })
            if (tags.isNotEmpty()) Row(Modifier.padding(end = 12.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                tags.forEachIndexed { n, t -> if (n == 0 && nowDiscussing) FTag(t, Color(0xFF8FDCFF), Fluent.AccentSoft) else FTag(t) }
            }
            Text(p.text, Modifier.padding(end = 12.dp), color = Color(0xFFFAFAFA), fontSize = 17.sp, lineHeight = 25.sp, fontWeight = FontWeight.Medium,
                maxLines = if (nowDiscussing) 3 else 6, overflow = TextOverflow.Ellipsis)
            if (confirmUnfollow) Row(Modifier.padding(end = 12.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Unfollow @${p.username}?", Modifier.weight(1f), color = Fluent.Text, fontSize = 15.sp)
                QuietButton("Cancel") { confirmUnfollow = false }
                SecondaryButton("Unfollow") {
                    confirmUnfollow = false
                    scope.launch { status = vm.kiosk?.xUnfollow(p.authorId)?.let { "Couldn't: $it" } ?: "Unfollowed"; onChanged() }
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Avatar(p.author)
                Text(p.author, color = Color(0xFFE0E0E0), fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false))
                Text(status.ifBlank { "· ${p.likes} likes · ${p.replies} replies" }, color = Fluent.Caption, fontSize = 13.sp, maxLines = 1)
                Box(Modifier.weight(1f))
                Box {
                    FIconButton(Icons.Filled.MoreHoriz, "Actions", tint = Color(0xFFD6D6D6)) { menu = true }
                    DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                        @Composable fun Item(text: String, action: () -> Unit) = DropdownMenuItem(text = { Text(text, fontSize = 16.sp) }, onClick = { menu = false; action() })
                        onTag?.let { Item("Tag · follow-up to-do", it) }
                        Item(if (p.signal) "Not useful" else "Useful · move to Signal") { scope.launch { vm.kiosk?.xLabel(p.id, !p.signal); onChanged() } }
                        Item(if (p.analysis.isNotBlank()) "Read the replies analysis" else "Analyze the replies (${p.replies})", onAnalyze)
                        Item("Ask Grok") {
                            open("https://x.com/i/grok?text=" + Uri.encode("Read this X post AND its replies: ${p.link} . Be brief, at most 6 bullets of under 20 words each: the gist; credibility; how the replies reacted and the main pushback; the best insight from the replies (with @handle); why it matters; one suggested action if any."))
                        }
                        if (!p.saved) Item("Save") { scope.launch { status = vm.kiosk?.xSave(p.id)?.let { "Couldn't save: $it" } ?: "Saved"; onChanged() } }
                        Item("Unfollow @${p.username}") { confirmUnfollow = true }
                        Item("Open on X") { open(p.link) }
                    }
                }
            }
        }
    }
}

/** One noisy account: how much of your timeline it takes, with Unfollow (confirm first). */
@Composable
private fun NoisyRow(vm: AppViewModel, a: app.sidecarmonitor.data.XAccountInfo, onChanged: () -> Unit) {
    val scope = rememberCoroutineScope()
    var confirm by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf("") }
    val context = LocalContext.current
    FCard(Modifier.fillMaxWidth()) {
        Row(Modifier.padding(16.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Avatar(a.name, 36)
            Column(Modifier.weight(1f)) {
                Text(a.name, color = Fluent.Text, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(status.ifBlank { "@${a.username} · ${a.noise} of ${a.seen} posts were noise" }, color = Fluent.Text2, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            if (confirm) {
                QuietButton("Cancel") { confirm = false }
                SecondaryButton("Unfollow") {
                    confirm = false
                    scope.launch { status = vm.kiosk?.xUnfollow(a.id)?.let { "Couldn't: $it" } ?: "Unfollowed"; onChanged() }
                }
            } else {
                // Their page on X (the X app if installed); no API call.
                if (a.username.isNotBlank()) QuietButton("Profile") {
                    runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://x.com/" + Uri.encode(a.username.removePrefix("@"))))) }
                }
                if (status.isBlank()) SecondaryButton("Unfollow") { confirm = true }
            }
        }
    }
}

/** Post + replies analysis (about $0.25 when not done yet), as labeled lines. */
@Composable
private fun AnalysisView(vm: AppViewModel, p: XPost, onBack: () -> Unit) {
    var text by remember { mutableStateOf(p.analysis) }
    LaunchedEffect(p.id) {
        if (text.isBlank()) {
            text = "Reading the post and up to 50 replies (about \$0.25)…"
            text = runCatching { vm.kiosk?.xAnalyze(p.id) ?: "Not connected" }.getOrElse { "Couldn't analyze: ${it.message}" }
        }
    }
    Column(Modifier.fillMaxSize().background(Fluent.Page), horizontalAlignment = Alignment.CenterHorizontally) {
        FluentHeader("Replies · @${p.username}", onBack)
        LazyColumn(Modifier.widthIn(max = 820.dp).fillMaxWidth(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
            item { Text(p.text, color = Fluent.Text2, fontSize = 14.sp, lineHeight = 20.sp, maxLines = 3, overflow = TextOverflow.Ellipsis) }
            items(text.split('\n').filter { it.isNotBlank() }) { line ->
                val colon = line.indexOf(':')
                if (colon in 1..15) Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Eyebrow(line.substring(0, colon))
                    Text(line.substring(colon + 1).trim(), color = Fluent.Text, fontSize = 16.sp, lineHeight = 24.sp)
                } else Text(line, color = Fluent.Text, fontSize = 16.sp, lineHeight = 24.sp)
            }
        }
    }
}
