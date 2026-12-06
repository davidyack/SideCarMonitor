package app.sidecarmonitor.ui

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.IdeaInfo
import app.sidecarmonitor.data.IdeaQa
import app.sidecarmonitor.data.IdeasInfo
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** The Ideas tile's screen: one ranked list of PMCollab opportunities and wild ideas. */
@Composable
fun IdeasScreen(vm: AppViewModel, onBack: () -> Unit) {
    androidx.activity.compose.BackHandler(onBack = onBack)
    Column(Modifier.fillMaxSize()) {
        PageHeader("Ideas", onBack)
        IdeasList(vm, showFilters = false)
    }
}

/**
 * The Ideas tab (LinkedIn and X) and the Ideas screen: PMCollab opportunities and wild ideas from your feeds, best first,
 * with the week's trend, the "matured" note, every source post, and Ask / Make to-do / Defer / Not useful / Send to
 * PMCollab. Deferred ideas sit behind a "Deferred (N)" toggle at the bottom, with Undo defer; ideas sent to PMCollab
 * leave the list and sit behind "Sent (N)". Writes go through the outbox (ideaAction); Ask is live (ideaAsk).
 */
@Composable
fun IdeasList(vm: AppViewModel, showFilters: Boolean = false) {
    val scope = rememberCoroutineScope()
    var filter by remember { mutableStateOf("all") }
    var info by remember { mutableStateOf<IdeasInfo?>(null) }
    var showDeferred by remember { mutableStateOf(false) }
    var deferred by remember { mutableStateOf<IdeasInfo?>(null) }
    var showSent by remember { mutableStateOf(false) }
    var sent by remember { mutableStateOf<IdeasInfo?>(null) }
    var asking by remember { mutableStateOf<IdeaInfo?>(null) }
    suspend fun reload() {
        info = runCatching { vm.kiosk?.ideas(filter) }.getOrNull()
        if (showDeferred) deferred = runCatching { vm.kiosk?.ideas("deferred") }.getOrNull()
        if (showSent) sent = runCatching { vm.kiosk?.ideas("sent") }.getOrNull()
    }
    asking?.let { idea -> IdeaAskDialog(vm, idea) { asking = null; scope.launch { reload() } } }
    val ask: (IdeaInfo) -> Unit = { asking = it }
    LaunchedEffect(filter, showDeferred, showSent) { while (true) { reload(); delay(if (info?.busy == true) 15_000 else 120_000) } }
    val act: (String, String) -> Unit = { id, action -> scope.launch { vm.kiosk?.ideaAction(id, action); reload() } }

    LazyColumn(Modifier.padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (showFilters) item {
            Row(Modifier.horizontalScroll(androidx.compose.foundation.rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("all" to "All", "pmcollab" to "PMCollab", "revenue" to "Revenue", "wild" to "Wild ideas").forEach { (k, label) ->
                    Text(label, Modifier.background(if (filter == k) SideCarColors.Cobalt else SideCarColors.Panel).clickable { filter = k }
                        .padding(horizontal = 12.dp, vertical = 9.dp), fontSize = 14.sp)
                }
            }
        }
        item {
            Text(when {
                info == null -> "Loading…"
                info?.available != true -> "The idea radar isn't set up on the kiosk"
                info?.busy == true -> "Reading your feeds for ideas…"
                else -> info?.lastResult.orEmpty()
            }, fontSize = 13.sp, color = SideCarColors.Muted)
        }
        itemsIndexed(info?.ideas.orEmpty(), key = { _, i -> i.id }) { index, idea ->
            IdeaCard(vm, idea, index + 1, info?.pmcollab == true, act, ask) { scope.launch { reload() } }
        }
        val deferredCount = info?.deferredCount ?: 0
        if (deferredCount > 0) item {
            Text(if (showDeferred) "Hide deferred ($deferredCount)" else "Deferred ($deferredCount): still maturing",
                Modifier.fillMaxWidth().background(SideCarColors.Panel).clickable { showDeferred = !showDeferred }.padding(14.dp), fontSize = 14.sp)
        }
        if (showDeferred && deferredCount > 0) {
            item {
                Text("These come back on their own once they've substantially improved (score up 15, or 3 new voices).",
                    fontSize = 12.sp, color = SideCarColors.Muted)
            }
            itemsIndexed(deferred?.ideas.orEmpty(), key = { _, i -> "d-" + i.id }) { _, idea ->
                IdeaCard(vm, idea, 0, info?.pmcollab == true, act, ask) { scope.launch { reload() } }
            }
        }
        val sentCount = info?.sentCount ?: 0
        if (sentCount > 0) item {
            Text(if (showSent) "Hide sent ($sentCount)" else "Sent to PMCollab ($sentCount)",
                Modifier.fillMaxWidth().background(SideCarColors.Panel).clickable { showSent = !showSent }.padding(14.dp), fontSize = 14.sp)
        }
        if (showSent && sentCount > 0) {
            item {
                Text("In your PMCollab Brain: off the list for good (no more re-scoring). You can still ask about them.",
                    fontSize = 12.sp, color = SideCarColors.Muted)
            }
            itemsIndexed(sent?.ideas.orEmpty(), key = { _, i -> "s-" + i.id }) { _, idea ->
                IdeaCard(vm, idea, 0, info?.pmcollab == true, act, ask) { scope.launch { reload() } }
            }
        }
        item { Spacer(Modifier.height(96.dp)) }
    }
}

@Composable
private fun IdeaCard(vm: AppViewModel, idea: IdeaInfo, rank: Int, canSend: Boolean, act: (String, String) -> Unit, ask: (IdeaInfo) -> Unit, reload: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(buildAnnotatedString {
            val revenue = idea.revenue || idea.kind == "pmcollab-revenue"
            // Revenue plays get their own green accent (PMCollab ideas blue, wild ideas amber).
            withStyle(SpanStyle(color = if (revenue) Color(0xFF7FD45B) else if (idea.pmcollab) Color(0xFF6CB4FF) else SideCarColors.Amber)) {
                append((if (rank > 0) "#$rank  " else "") + "${idea.kindLabel}  ·  score ${idea.score}" +
                    (if (idea.effort.isNotBlank()) "  ·  effort ${idea.effort}" else "") +
                    "  ·  ${idea.sources} voice${if (idea.sources == 1) "" else "s"}" + (if (idea.bothFeeds) " (LinkedIn + X)" else "") +
                    (if (idea.status == "todo") "  ·  on your to-do list" else "") +
                    (if (idea.deferred) "  ·  deferred at ${idea.deferScore}" else ""))
            }
            if (idea.trend != 0) withStyle(SpanStyle(color = if (idea.trend > 0) SideCarColors.Ok else SideCarColors.Alert, fontWeight = FontWeight.SemiBold)) {
                append("   ${if (idea.trend > 0) "↑" else "↓"}${kotlin.math.abs(idea.trend)} this week")
            }
        }, fontSize = 12.sp)
        idea.matured?.takeIf { it.isNotBlank() }?.let { Text("✨ $it", fontSize = 13.sp, color = SideCarColors.Ok) }
        Text(idea.title, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
        Text(idea.pitch, fontSize = 14.sp)
        @Composable fun Line(label: String, text: String) {
            if (text.isBlank()) return
            Text(buildAnnotatedString { withStyle(SpanStyle(color = SideCarColors.Muted)) { append("$label: ") }; append(text) }, fontSize = 13.sp)
        }
        Line(idea.whyLabel.ifBlank { if (idea.pmcollab) "The pain" else "Why now" }, idea.why)
        Line("Who'd pay", idea.whoPays)
        Line("Smallest version", idea.smallest)
        Line("Makes money", idea.revenueModel)
        Line("First revenue", idea.firstRevenue)
        Line("Human effort", idea.humanEffort)
        Line("What changed", idea.lastChange)
        Line("Research", idea.research)

        // Source posts: every post backing the idea, newest first; tap one to open it.
        if (idea.evidence.isNotEmpty()) {
            var open by remember(idea.id) { mutableStateOf(false) }
            Text((if (open) "Hide source posts" else "Source posts") + " (${idea.evidence.size})",
                Modifier.fillMaxWidth().padding(top = 4.dp).background(SideCarColors.PanelBorder).clickable { open = !open }
                    .padding(horizontal = 12.dp, vertical = 10.dp), fontSize = 14.sp)
            if (open) idea.evidence.forEach { e ->
                Text("“${e.quote}” — ${e.author} (${if (e.source == "x") "X" else "LinkedIn"}${shortDate(e.at)})" + if (e.link.isNotBlank()) "  ↗" else "",
                    Modifier.fillMaxWidth().clickable(enabled = e.link.isNotBlank()) {
                        runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(e.link))) }
                    }.padding(vertical = 8.dp), fontSize = 13.sp, color = SideCarColors.Muted)
            }
        }

        var sendNote by remember(idea.id) { mutableStateOf("") }
        val sentAt = shortDate(idea.sentAt ?: "").removePrefix(", ")
        when (idea.signal) {
            null -> {}
            "sending" -> Text("Sending to PMCollab…", fontSize = 13.sp, color = Color(0xFF6CB4FF))
            "unknown" -> Text("Sent to PMCollab $sentAt, but not sure it arrived: check your Brain", fontSize = 13.sp, color = SideCarColors.Amber)
            else -> Text("In your PMCollab Brain ✓  sent $sentAt" + (if (idea.signal != "sent") "  ·  signal ${idea.signal}" else ""),
                fontSize = 13.sp, color = Color(0xFF6CB4FF))
        }
        if (sendNote.isNotBlank()) Text(sendNote, fontSize = 13.sp, color = SideCarColors.Amber)
        Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            Chip(if (idea.qa.isEmpty()) "Ask" else "Ask (${idea.qa.size})", SideCarColors.Teal) { ask(idea) }
            if (canSend && idea.signal == null) Chip(if (sendNote == "Sending…") sendNote else "Send to PMCollab", SideCarColors.Cobalt) {
                if (sendNote == "Sending…") return@Chip
                sendNote = "Sending…"
                scope.launch {
                    val error = vm.kiosk?.ideaAction(idea.id, "pmcollab")
                    sendNote = error ?: ""
                    if (error == null) android.widget.Toast.makeText(context, "Sent to your PMCollab Brain; it's under Sent now", android.widget.Toast.LENGTH_SHORT).show()
                    reload()
                }
            }
        }
        Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            if (idea.status != "todo") Chip("Make to-do", SideCarColors.Emerald) { act(idea.id, "todo") }
            if (idea.sent) return@Row
            if (idea.deferred) Chip("Undo defer", SideCarColors.Mauve) { act(idea.id, "undefer") }
            else Chip("Defer", SideCarColors.Mauve) { act(idea.id, "defer") }
            Chip("Not useful", SideCarColors.Steel) { act(idea.id, "dismiss") }
        }
    }
}

/** ", Dec 3" from the kiosk's ISO date, or "" when it can't be read. */
private fun shortDate(iso: String): String = runCatching {
    val d = java.time.LocalDateTime.parse(iso.take(19))
    ", " + d.format(java.time.format.DateTimeFormatter.ofPattern("MMM d", java.util.Locale.getDefault()))
}.getOrDefault("")

@Composable
private fun Chip(text: String, color: Color, onClick: () -> Unit) =
    Text(text, Modifier.background(color).clickable(onClick = onClick).padding(horizontal = 14.dp, vertical = 10.dp), fontSize = 14.sp)

private val AskQuestions = listOf("Who would pay for this?", "What's the smallest test?", "Who else is doing this?")

/**
 * Ask: a per-idea Q&A screen (the idea's earlier questions and answers, quick questions, a box and Send). Each question
 * goes to POST /api/ideas/{id}/ask, a user agent turn with the idea's full context that may research; the answer shows
 * with light markdown and is saved on the idea.
 */
@Composable
private fun IdeaAskDialog(vm: AppViewModel, idea: IdeaInfo, onClose: () -> Unit) {
    val scope = rememberCoroutineScope()
    val thread = remember(idea.id) { androidx.compose.runtime.mutableStateListOf<IdeaQa>().apply { addAll(idea.qa) } }
    var pending by remember(idea.id) { mutableStateOf<String?>(null) }
    var text by remember(idea.id) { mutableStateOf("") }
    var status by remember(idea.id) { mutableStateOf("") }
    val list = androidx.compose.foundation.lazy.rememberLazyListState()
    LaunchedEffect(thread.size, pending) { val n = 1 + thread.size * 2 + (if (pending != null) 1 else 0); list.animateScrollToItem(n - 1) }
    fun send(q: String) {
        val question = q.trim()
        if (question.isEmpty() || pending != null) return
        pending = question; text = ""; status = "SideCar is thinking (it may look things up)…"
        scope.launch {
            val (reply, error) = vm.kiosk?.ideaAsk(idea.id, question) ?: (null to "Not paired with the kiosk")
            if (reply != null) { thread.add(IdeaQa(question = question, answer = reply)); status = "" }
            else { status = error ?: "Something went wrong"; text = question }
            pending = null
        }
    }
    androidx.compose.ui.window.Dialog(onDismissRequest = onClose,
        properties = androidx.compose.ui.window.DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(SideCarColors.Background).padding(12.dp).imePadding(), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Ask about", fontSize = 12.sp, color = SideCarColors.Muted)
                    Text(idea.title, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
                }
                Chip("Close", SideCarColors.Steel, onClose)
            }
            LazyColumn(Modifier.weight(1f).fillMaxWidth(), state = list, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                item {
                    Text(if (thread.isEmpty() && pending == null) idea.pitch + "\n\nAsk anything about this idea: SideCar has its pitch, score history, " +
                        "research and every source post, and can look things up on the web." else idea.pitch, fontSize = 13.sp, color = SideCarColors.Muted)
                }
                thread.forEach { qa ->
                    item { AskBubble(qa.question + shortDate(qa.at).let { if (it.isEmpty()) "" else "   (" + it.removePrefix(", ") + ")" }) }
                    item { Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(10.dp)) { Markdown(qa.answer) } }
                }
                pending?.let { item { AskBubble(it) } }
            }
            if (status.isNotBlank()) Text(status, fontSize = 13.sp, color = if (pending != null) SideCarColors.Muted else SideCarColors.Amber)
            Row(Modifier.horizontalScroll(androidx.compose.foundation.rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                AskQuestions.forEach { q -> Chip(q, SideCarColors.PanelBorder) { send(q) } }
            }
            Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                androidx.compose.material3.OutlinedTextField(text, { text = it }, Modifier.weight(1f), placeholder = { Text("Ask a follow-up") }, maxLines = 4)
                Chip(if (pending != null) "…" else "Send", SideCarColors.Cobalt) { send(text) }
            }
        }
    }
}

@Composable
private fun AskBubble(text: String) =
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
        Text(text, Modifier.background(SideCarColors.Cobalt).padding(horizontal = 12.dp, vertical = 8.dp), fontSize = 15.sp)
    }
