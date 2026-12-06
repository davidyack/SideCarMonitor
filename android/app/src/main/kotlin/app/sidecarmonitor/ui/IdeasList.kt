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
 * with the week's trend, the "matured" note, every source post, and Make to-do / Defer / Not useful. Deferred ideas sit
 * behind a "Deferred (N)" toggle at the bottom, with Undo defer. Writes go through the outbox (ideaAction).
 */
@Composable
fun IdeasList(vm: AppViewModel, showFilters: Boolean = false) {
    val scope = rememberCoroutineScope()
    var filter by remember { mutableStateOf("all") }
    var info by remember { mutableStateOf<IdeasInfo?>(null) }
    var showDeferred by remember { mutableStateOf(false) }
    var deferred by remember { mutableStateOf<IdeasInfo?>(null) }
    suspend fun reload() {
        info = runCatching { vm.kiosk?.ideas(filter) }.getOrNull()
        if (showDeferred) deferred = runCatching { vm.kiosk?.ideas("deferred") }.getOrNull()
    }
    LaunchedEffect(filter, showDeferred) { while (true) { reload(); delay(if (info?.busy == true) 15_000 else 120_000) } }
    val act: (String, String) -> Unit = { id, action -> scope.launch { vm.kiosk?.ideaAction(id, action); reload() } }

    LazyColumn(Modifier.padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (showFilters) item {
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("all" to "All", "pmcollab" to "PMCollab", "wild" to "Wild ideas").forEach { (k, label) ->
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
            IdeaCard(vm, idea, index + 1, info?.pmcollab == true, act) { scope.launch { reload() } }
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
                IdeaCard(vm, idea, 0, info?.pmcollab == true, act) { scope.launch { reload() } }
            }
        }
        item { Spacer(Modifier.height(96.dp)) }
    }
}

@Composable
private fun IdeaCard(vm: AppViewModel, idea: IdeaInfo, rank: Int, canSend: Boolean, act: (String, String) -> Unit, reload: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(buildAnnotatedString {
            withStyle(SpanStyle(color = if (idea.pmcollab) Color(0xFF6CB4FF) else SideCarColors.Amber)) {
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
        Line(if (idea.pmcollab) "The pain" else "Why now", idea.why)
        Line("Who'd pay", idea.whoPays)
        Line("Smallest version", idea.smallest)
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
        when (idea.signal) {
            null -> {}
            "unknown" -> Text("PMCollab: not sure it arrived; check your Brain", fontSize = 13.sp, color = SideCarColors.Amber)
            else -> Text("In your PMCollab Brain ✓", fontSize = 13.sp, color = Color(0xFF6CB4FF))
        }
        if (sendNote.isNotBlank()) Text(sendNote, fontSize = 13.sp, color = SideCarColors.Amber)
        if (canSend && idea.signal == null) Row(Modifier.padding(top = 6.dp)) {
            Chip(if (sendNote == "Sending…") sendNote else "Send to PMCollab", SideCarColors.Cobalt) {
                if (sendNote == "Sending…") return@Chip
                sendNote = "Sending…"
                scope.launch { sendNote = vm.kiosk?.ideaAction(idea.id, "pmcollab") ?: ""; reload() }
            }
        }
        Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            if (idea.status != "todo") Chip("Make to-do", SideCarColors.Emerald) { act(idea.id, "todo") }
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
