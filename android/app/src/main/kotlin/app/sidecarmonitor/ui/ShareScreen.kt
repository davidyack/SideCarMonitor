package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Chat
import androidx.compose.material.icons.automirrored.filled.NoteAdd
import androidx.compose.material.icons.filled.Alarm
import androidx.compose.material.icons.filled.CheckBox
import androidx.compose.material.icons.filled.Event
import androidx.compose.material.icons.filled.Forum
import androidx.compose.material.icons.filled.Lightbulb
import androidx.compose.material.icons.filled.RocketLaunch
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.ShareUi

private data class ShareAction(val key: String, val label: String, val hint: String, val icon: ImageVector)

private val actions = listOf(
    ShareAction("ask", "Ask SideCar", "Open the chat with this, ask anything", Icons.AutoMirrored.Filled.Chat),
    ShareAction("note", "Save to Notes", "A note in your Inbox folder", Icons.AutoMirrored.Filled.NoteAdd),
    ShareAction("todo", "Make a to-do", "Added to your to-do list", Icons.Filled.CheckBox),
    ShareAction("remind", "Remind me", "Pick when", Icons.Filled.Alarm),
    ShareAction("calendar", "Add to calendar", "An appointment from this", Icons.Filled.Event),
    ShareAction("idea", "Idea evidence", "Feeds the idea radar", Icons.Filled.Lightbulb),
    ShareAction("pmcollab", "Send to PMCollab", "A signal in your Brain", Icons.Filled.RocketLaunch),
)

private val analyzeAction = ShareAction("analyze-linkedin", "Analyze post and comments",
    "The gist, agreement, pushback and people worth following up", Icons.Filled.Forum)

private val kindLabels = mapOf(
    "article" to "Article", "x-post" to "X post", "linkedin-post" to "LinkedIn post", "travel" to "Travel", "invite" to "Invite",
    "receipt" to "Receipt", "image" to "Picture", "company" to "Company", "video" to "Video", "text" to "Text", "other" to "Something else",
)

/**
 * The share sheet: what was shared (link, text, pictures), what the kiosk thinks it is, and the actions with the
 * suggested ones first (highlighted). Every action is available while the kiosk is still working it out.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun ShareScreen(state: ShareUi, onAction: (String, String?) -> Unit, onClose: () -> Unit, onAsk: () -> Unit, onAnalyzePost: () -> Unit = {}) {
    var asking by rememberSaveable { mutableStateOf<String?>(null) } // "remind" / "calendar" while picking when
    var whenText by rememberSaveable { mutableStateOf("") }
    val suggested = state.analysis?.suggested.orEmpty().filter { k -> actions.any { it.key == k } }
    // Before the kiosk answers, Ask SideCar is the default; after, its suggestions lead (Ask SideCar stays next).
    val ordered = (suggested.ifEmpty { listOf("ask") } + actions.map { it.key }).distinct().map { k -> actions.first { it.key == k } }
    val highlighted = suggested.ifEmpty { listOf("ask") }.toSet()

    Column(Modifier.fillMaxSize().background(Fluent.Page).safeDrawingPadding().imePadding()) {
        FluentHeader("Share to SideCar", onBack = onClose)
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)) {
            // What was shared
            FCard(Modifier.fillMaxWidth()) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    state.analysis?.kind?.let { Eyebrow(kindLabels[it] ?: it) }
                    Text(state.title, color = Fluent.Text, fontSize = 20.sp, fontWeight = FontWeight.SemiBold, lineHeight = 26.sp,
                        maxLines = 3, overflow = TextOverflow.Ellipsis)
                    state.linkUrl?.let { Text(it, color = Fluent.Accent, fontSize = 14.sp, maxLines = 2, overflow = TextOverflow.Ellipsis) }
                    val shownText = state.text.takeIf { it.isNotBlank() && it.trim() != state.linkUrl && it.trim() != state.title }
                    if (shownText != null && state.analysis?.summary.isNullOrBlank())
                        Text(shownText, color = Fluent.Text2, fontSize = 15.sp, lineHeight = 21.sp, maxLines = 6, overflow = TextOverflow.Ellipsis)
                    if (state.images.isNotEmpty()) FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        state.images.forEach { ImageThumb(it, if (state.images.size == 1) 200.dp else 96.dp) }
                    }
                    if (state.preparing) Text("Getting the pictures ready…", color = Fluent.Caption, fontSize = 14.sp)
                    if (state.droppedImages > 0) Text("Only the first 4 pictures are used.", color = Fluent.Caption, fontSize = 13.sp)
                    // What the kiosk made of it
                    when {
                        state.analyzing -> Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                            CircularProgressIndicator(Modifier.size(20.dp), color = Fluent.Accent, strokeWidth = 2.dp)
                            Text("Working out what this is…", color = Fluent.Caption, fontSize = 15.sp)
                        }
                        !state.analysis?.summary.isNullOrBlank() ->
                            Text(state.analysis!!.summary, color = Fluent.Text2, fontSize = 15.sp, lineHeight = 21.sp)
                        state.note != null -> Text(state.note, color = Fluent.Caption, fontSize = 14.sp, lineHeight = 19.sp)
                    }
                }
            }

            // The result of an action
            state.result?.let { msg ->
                Text(msg, Modifier.fillMaxWidth().clip(Fluent.CardShape).background(if (state.resultOk) Fluent.GoodSoft else Color(0x33FF99A4))
                    .padding(14.dp), color = if (state.resultOk) Fluent.Good else Fluent.Critical, fontSize = 16.sp)
            }

            // LinkedIn post: Analyze post and comments first (live on the kiosk), then its result with Save / To-do.
            if (state.isLinkedInPost) {
                val analysis = state.postAnalysis
                if (analysis == null)
                    ActionRow(analyzeAction, highlighted = true, working = state.postAnalyzing,
                        enabled = !state.postAnalyzing && state.working == null && !state.preparing,
                        hint = if (state.postAnalyzing) "Reading the comments on the kiosk… (a minute or two)" else analyzeAction.hint) { onAnalyzePost() }
                else FCard(Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Eyebrow("Post and comments")
                        Markdown(analysis)
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            PrimaryButton("Save to Notes", enabled = state.working == null) { onAction("note", null) }
                            PrimaryButton("Make a to-do", enabled = state.working == null) { onAction("todo", null) }
                        }
                    }
                }
                state.postAnalysisError?.let { Text(it, color = Fluent.Critical, fontSize = 14.sp, lineHeight = 19.sp) }
            }

            // Actions
            ordered.forEach { a ->
                ActionRow(a, highlighted = a.key in highlighted, working = state.working == a.key, enabled = state.working == null && !state.preparing) {
                    when (a.key) {
                        "ask" -> onAsk()
                        "remind", "calendar" -> { asking = if (asking == a.key) null else a.key; whenText = "" }
                        else -> onAction(a.key, null)
                    }
                }
                if (asking == a.key) WhenPicker(a.key, whenText, onChange = { whenText = it }) { w ->
                    asking = null
                    onAction(a.key, w)
                }
            }
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
private fun ActionRow(a: ShareAction, highlighted: Boolean, working: Boolean, enabled: Boolean, hint: String? = null, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 64.dp).clip(Fluent.CardShape)
        .background(if (highlighted) Fluent.AccentSoft else Fluent.Card)
        .border(1.dp, if (highlighted) Fluent.Accent else Fluent.Stroke, Fluent.CardShape)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(14.dp)) {
        Box(Modifier.size(28.dp), contentAlignment = Alignment.Center) {
            if (working) CircularProgressIndicator(Modifier.size(24.dp), color = Fluent.Accent, strokeWidth = 2.dp)
            else Icon(a.icon, null, Modifier.size(26.dp), tint = if (highlighted) Fluent.Accent else Fluent.Text2)
        }
        Column(Modifier.weight(1f)) {
            Text(a.label, color = if (enabled || working) Fluent.Text else Fluent.Disabled, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
            Text(hint ?: if (highlighted && a.key != "ask") "Suggested · ${a.hint}" else a.hint, color = Fluent.Caption, fontSize = 13.sp)
        }
    }
}

/** When to remind (or when the appointment is): quick chips, or type it ("Friday 3pm"). */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun WhenPicker(action: String, value: String, onChange: (String) -> Unit, onDone: (String?) -> Unit) {
    FCard(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text(if (action == "remind") "When should I remind you?" else "When? (leave empty and SideCar works it out)",
                color = Fluent.Text2, fontSize = 15.sp)
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                listOf("In 1 hour", "Tonight", "Tomorrow 9am", "This weekend", "Next week").forEach { chip ->
                    Text(chip, Modifier.heightIn(min = 44.dp).clip(RoundedCornerShape(22.dp)).background(Fluent.Raised)
                        .clickable { onDone(chip.lowercase()) }.padding(horizontal = 16.dp, vertical = 12.dp), color = Fluent.Text, fontSize = 15.sp)
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                TextField(value, onChange, Modifier.weight(1f).widthIn(min = 120.dp), singleLine = true,
                    placeholder = { Text("e.g. Friday 3pm") },
                    colors = TextFieldDefaults.colors(focusedContainerColor = Fluent.Raised, unfocusedContainerColor = Fluent.Raised))
                PrimaryButton(if (action == "remind") "Remind me" else "Add", enabled = value.isNotBlank() || action == "calendar") {
                    onDone(value.takeIf { it.isNotBlank() })
                }
            }
        }
    }
}

