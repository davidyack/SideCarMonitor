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
import app.sidecarmonitor.data.LiPerson
import app.sidecarmonitor.data.LiPodcast
import app.sidecarmonitor.data.LiPost
import app.sidecarmonitor.data.LinkedInInfo
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * LinkedIn, as read and sorted by the kiosk. The top card says what's worth your attention (the digest's topics)
 * and the briefing player is docked at the bottom. Posts lead with what was said; the ⋯ menu has Not useful /
 * Useful (that's how it learns), their profile, Mute and Open. Update (header) asks the kiosk to read the feed again.
 */
@Composable
fun LinkedInScreen(vm: AppViewModel, onBack: () -> Unit) {
    var info by remember { mutableStateOf<LinkedInInfo?>(null) }
    var tab by remember { mutableStateOf("signal") }
    var loaded by remember { mutableStateOf(false) }
    var person by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    var nowIds by remember { mutableStateOf<List<String>>(emptyList()) }
    val listState = androidx.compose.foundation.lazy.rememberLazyListState()

    suspend fun reload() { info = vm.linkedIn(); loaded = true }
    LaunchedEffect(Unit) { while (true) { reload(); delay(if (info?.running == true || info?.podcast?.status == "preparing") 5_000 else 60_000) } }

    // View: the briefing as text, posts one tap away.
    var reading by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    if (reading) info?.let { li ->
        androidx.activity.compose.BackHandler { reading = false }
        BriefingReader("LinkedIn briefing", "linkedin", li.podcast, vm.kiosk, clear = { vm.linkedInPodcastClear() },
            onClose = { reading = false }, onChanged = { scope.launch { reload() } }) { json ->
            vm.kiosk?.liPostFrom(json)?.let { p -> LiCard(p, nowDiscussing = false, onLabel = null, onProfile = null) }
        }
        return
    }

    person?.let { url ->
        BackHandler { person = null }
        PersonView(vm, url) { person = null }
        return
    }
    BackHandler(onBack = onBack)

    val i = info
    val running = i?.running == true
    val tabs = listOf("signal" to "Signal ${i?.signal?.size ?: 0}", "noise" to "Noise ${i?.noise?.size ?: 0}",
        "sources" to "Sources ${i?.sources?.count { !it.suppressed } ?: 0}", "ideas" to "Ideas")
    val wide = isWide()

    Box(Modifier.fillMaxSize().background(Fluent.Page)) {
        Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
            FluentHeader("LinkedIn", onBack) {
                FIconButton(Icons.Filled.Refresh, if (running) "Updating" else "Update", tint = if (running) Fluent.Accent else Fluent.Text, enabled = !running) {
                    scope.launch { vm.linkedInRun(); delay(1500); reload() }
                }
                FIconButton(Icons.Outlined.ChatBubbleOutline, "Chat with SideCar") { vm.openAssistant(startListening = false) }
            }
            val body = Modifier.widthIn(max = 820.dp).fillMaxWidth()
            if (tab == "ideas") {
                Box(body.padding(horizontal = 16.dp, vertical = 8.dp)) { Segmented(tabs, tab, if (wide) 4 else 3) { tab = it } }
                Box(body) { IdeasList(vm) }
                return@Column
            }
            LazyColumn(body, state = listState, contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                if (tab != "sources") item {
                    FeedHero(
                        problem = when {
                            i == null -> if (loaded) "Can't reach the kiosk" else null
                            !i.available -> "LinkedIn isn't set up on the kiosk"
                            i.needsAttention -> "LinkedIn needs a sign-in on the kiosk"
                            else -> null
                        },
                        updating = running, lastChecked = i?.lastRun, lastResult = i?.lastRunResult.orEmpty(),
                        podcast = i?.podcast ?: LiPodcast(), topics = digestTopics(i?.digest.orEmpty()),
                    )
                }
                item { Box(Modifier.padding(top = 4.dp)) { Segmented(tabs, tab, if (wide) 4 else 3) { tab = it } } }
                if (tab == "sources") {
                    item { Text("People whose posts are mostly noise (last 30 days). Muting keeps them out of Signal and every briefing; their posts stay under Noise.",
                        color = Fluent.Text2, fontSize = 14.sp, lineHeight = 20.sp) }
                    items(i?.sources.orEmpty(), key = { it.author }) { s ->
                        FCard(Modifier.fillMaxWidth()) {
                            Row(Modifier.padding(16.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                Avatar(s.author, 36)
                                Column(Modifier.weight(1f)) {
                                    Text(s.author, color = Fluent.Text, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    Text(if (s.suppressed) "Muted" else if (s.posts == 0) "No posts lately" else "${s.signal} of ${s.posts} posts were signal" + if (s.ads > 0) " · ${s.ads} ads" else "",
                                        color = Fluent.Text2, fontSize = 13.sp)
                                }
                                if (s.authorUrl.startsWith("https://")) QuietButton("Profile") {
                                    runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(s.authorUrl))) }
                                }
                                SecondaryButton(if (s.suppressed) "Unmute" else "Mute") { scope.launch { vm.kiosk?.linkedInSuppress(s.author, !s.suppressed); reload() } }
                            }
                        }
                    }
                    if (i?.sources.isNullOrEmpty()) item { Text("No noisy people yet.", color = Fluent.Text2) }
                } else {
                    // While a briefing plays: the post(s) it's talking about right now, pinned at the top.
                    val all = i?.signal.orEmpty() + i?.noise.orEmpty()
                    val now = nowIds.mapNotNull { id -> all.firstOrNull { it.id == id } }
                    items(now, key = { "now-" + it.id }) { p -> LiCard(p, nowDiscussing = true, onLabel = null, onProfile = null) }
                    val posts = if (tab == "signal") i?.signal.orEmpty() else i?.noise.orEmpty()
                    items(posts, key = { it.id }) { p ->
                        LiCard(p, nowDiscussing = false,
                            onLabel = { scope.launch { vm.linkedInLabel(p.id, !p.signal); reload() } },
                            onProfile = if (p.authorUrl.isNotBlank()) ({ person = p.authorUrl }) else null,
                            onMute = if (!p.promoted && p.author.isNotBlank() && i?.sources?.any { it.author == p.author && it.suppressed } != true)
                                ({ scope.launch { vm.kiosk?.linkedInSuppress(p.author, true); reload() } }) else null,
                            analyze = vm.kiosk?.let { k -> { k.linkedInAnalyzePost(p.link, p.id) } })
                    }
                    if (posts.isEmpty() && i != null) item { Text(if (tab == "signal") "Nothing here yet." else "No noise.", color = Fluent.Text2) }
                    if (tab == "signal" && i != null) item { FeedHealth(i.health, i.sources.count { !it.suppressed }) { tab = "sources" } }
                }
                item { PlayerClearance() }
            }
        }
        i?.let { li ->
            BriefingDock(
                podcast = li.podcast, memoryKeyPrefix = "li",
                audio = { vm.linkedInPodcastAudio() }, prepare = { vm.linkedInPodcastPrepare() }, clear = { vm.linkedInPodcastClear() },
                interrupt = { pos, heard -> vm.podcastInterrupt(pos, heard) },
                onView = { reading = true },
                modifier = Modifier.align(Alignment.BottomCenter).widthIn(max = 820.dp).padding(start = 12.dp, end = 12.dp, bottom = 16.dp),
                onNow = { ids -> if (ids != nowIds) { nowIds = ids; if (ids.isNotEmpty()) scope.launch { listState.animateScrollToItem(0) } } },
                onChanged = { scope.launch { reload() } },
            )
        }
    }
}

/** "55% signal, last 14 days" and, when there are noisy people, a way to deal with them. */
@Composable
fun FeedHealth(health: String, noisy: Int, onReview: () -> Unit) {
    val pct = Regex("""(\d+)% signal""").find(health)?.groupValues?.get(1) ?: return
    FCard(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text("Your feed, last 14 days", color = Color(0xFFE0E0E0), fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            Row(verticalAlignment = Alignment.Bottom, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("$pct%", color = Fluent.Text, fontSize = 34.sp, lineHeight = 40.sp, fontWeight = FontWeight.SemiBold)
                Text("signal", Modifier.padding(bottom = 6.dp), color = Color(0xFFE0E0E0), fontSize = 15.sp)
            }
            if (noisy > 0) Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                Column(Modifier.weight(1f)) {
                    Text("$noisy ${if (noisy == 1) "person posts" else "people post"} mostly noise", color = Fluent.Text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                    Text("Mute them to keep Signal and your briefings clean", color = Fluent.Text2, fontSize = 13.sp, lineHeight = 18.sp)
                }
                SecondaryButton("Review", onClick = onReview)
            }
        }
    }
}

/** A post: what was said first, who and when quietly under it, actions behind ⋯. */
@Composable
private fun LiCard(p: LiPost, nowDiscussing: Boolean, onLabel: (() -> Unit)?, onProfile: (() -> Unit)?, onMute: (() -> Unit)? = null,
                   analyze: (suspend () -> Pair<String?, String?>)? = null) {
    val context = LocalContext.current
    var menu by remember { mutableStateOf(false) }
    // Analyze comments (posts with their own link): the kiosk reads the comments and sums them up; kept on the post.
    var analysis by remember(p.id) { mutableStateOf(p.analysis) }
    var analyzing by remember(p.id) { mutableStateOf(false) }
    var analyzeError by remember(p.id) { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    FCard(Modifier.fillMaxWidth().then(if (nowDiscussing) Modifier.border(2.dp, Fluent.Accent, Fluent.CardShape) else Modifier)) {
        Column(Modifier.padding(start = 16.dp, top = 16.dp, end = 4.dp, bottom = 4.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            val tags = listOfNotNull("Now discussing".takeIf { nowDiscussing }, "Shared by you".takeIf { p.shared }, "Promoted".takeIf { p.promoted }, p.context.takeIf { it.isNotBlank() })
            if (tags.isNotEmpty()) Row(Modifier.padding(end = 12.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                tags.forEachIndexed { n, t -> if (n == 0 && nowDiscussing) FTag(t, Color(0xFF8FDCFF), Fluent.AccentSoft) else FTag(t) }
            }
            Text(p.text, Modifier.padding(end = 12.dp), color = Color(0xFFFAFAFA), fontSize = 17.sp, lineHeight = 25.sp, fontWeight = FontWeight.Medium,
                maxLines = if (nowDiscussing) 3 else 6, overflow = TextOverflow.Ellipsis)
            if (!nowDiscussing && analysis.isNotBlank()) Column(Modifier.padding(end = 12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Eyebrow("Post and comments")
                Markdown(analysis)
            }
            if (!nowDiscussing && analysis.isBlank() && p.postLink && analyze != null) Column(Modifier.padding(end = 12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                SecondaryButton(if (analyzing) "Reading the comments…" else "Analyze comments", enabled = !analyzing) {
                    analyzing = true; analyzeError = null
                    scope.launch {
                        val (a, e) = analyze()
                        analyzing = false
                        if (a != null) analysis = a else analyzeError = e
                    }
                }
                analyzeError?.let { Text(it, color = Fluent.Critical, fontSize = 13.sp, lineHeight = 18.sp) }
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Avatar(p.author)
                Text(p.author, color = Color(0xFFE0E0E0), fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f, fill = false))
                if (p.age.isNotBlank()) Text("· ${p.age}", color = Fluent.Caption, fontSize = 13.sp, maxLines = 1)
                Box(Modifier.weight(1f))
                if (onLabel != null || p.link.isNotBlank()) Box {
                    FIconButton(Icons.Filled.MoreHoriz, "Actions", tint = Color(0xFFD6D6D6)) { menu = true }
                    DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                        @Composable fun Item(text: String, action: () -> Unit) = DropdownMenuItem(text = { Text(text, fontSize = 16.sp) }, onClick = { menu = false; action() })
                        onLabel?.let { Item(if (p.signal) "Not useful" else "Useful · move to Signal", it) }
                        onProfile?.let { Item("See their profile", it) }
                        onMute?.let { Item("Mute ${p.author.substringBefore(' ')}", it) }
                        if (p.link.isNotBlank()) Item("Open on LinkedIn") { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(p.link))) } }
                    }
                }
            }
        }
    }
}

@Composable
private fun PersonView(vm: AppViewModel, url: String, onBack: () -> Unit) {
    var p by remember { mutableStateOf<LiPerson?>(null) }
    var note by remember { mutableStateOf("Summarizing…") }
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    LaunchedEffect(url) { p = vm.linkedInPerson(url); note = if (p == null) "Couldn't load this profile" else "" }

    Column(Modifier.fillMaxSize().background(Fluent.Page), horizontalAlignment = Alignment.CenterHorizontally) {
        FluentHeader(p?.name ?: "Profile", onBack)
        LazyColumn(Modifier.widthIn(max = 820.dp).fillMaxWidth(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            item {
                FCard(Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        p?.headline?.takeIf { it.isNotBlank() }?.let { Text(it, color = Fluent.Text2, fontSize = 14.sp) }
                        Text(p?.summary?.takeIf { it.isNotBlank() } ?: note, color = Fluent.Text, fontSize = 16.sp, lineHeight = 24.sp)
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            SecondaryButton("Refresh from LinkedIn") {
                                note = "Reading their recent activity on the kiosk…"; p = p?.copy(summary = "")
                                scope.launch { vm.linkedInRefresh(url); p = vm.linkedInPerson(url) }
                            }
                            QuietButton("Open profile", color = Fluent.Accent) { runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url))) } }
                        }
                    }
                }
            }
            item { Text("Their posts (${p?.posts?.size ?: 0})", color = Fluent.Text, fontSize = 16.sp, fontWeight = FontWeight.SemiBold) }
            items(p?.posts.orEmpty(), key = { it.id }) { post ->
                LiCard(post, nowDiscussing = false, onLabel = null, onProfile = null,
                    analyze = vm.kiosk?.let { k -> { k.linkedInAnalyzePost(post.link, post.id) } })
            }
        }
    }
}
