package app.sidecarmonitor.ui

import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.FlowRowScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import kotlinx.coroutines.launch

/** Lets a page pause the docked briefing (while you add a note to a Tag) and resume it; [BriefingDock] fills it in. */
class DockControl {
    /** Pauses if playing; true when it was playing (so it should be resumed after). */
    var pause: () -> Boolean = { false }
    var resume: () -> Unit = {}
}

/** A post to tag: its id, and who/what for the dialog. */
data class TagTarget(val id: String, val author: String, val text: String)

/** "Tagged: LinkedIn Followup: …" from the kiosk, said plainly. */
fun tagConfirmation(reply: String): String = when {
    reply.startsWith("Tagged with your note: ") -> "Tagged · added “${reply.removePrefix("Tagged with your note: ")}” to your to-dos, with your note"
    reply.startsWith("Tagged: ") -> "Tagged · added “${reply.removePrefix("Tagged: ")}” to your to-dos"
    else -> reply
}

/**
 * Tag one post: a "LinkedIn/X Followup: …" to-do linked to it (`/api/{feed}/podcast/tag-post`, through the outbox),
 * with an optional note typed or spoken. The briefing pauses while this is open and picks up again after.
 */
@Composable
fun PostTagDialog(vm: AppViewModel, feed: String, target: TagTarget, control: DockControl?, onClose: () -> Unit) {
    val scope = rememberCoroutineScope()
    var note by remember(target.id) { mutableStateOf("") }
    var listening by remember(target.id) { mutableStateOf(false) }
    var saving by remember(target.id) { mutableStateOf(false) }
    var result by remember(target.id) { mutableStateOf<String?>(null) }
    DisposableEffect(target.id) {
        val wasPlaying = control?.pause?.invoke() == true
        onDispose { if (listening) vm.stopDictation(); if (wasPlaying) control?.resume?.invoke() }
    }
    AlertDialog(
        onDismissRequest = { if (!saving) onClose() },
        containerColor = Fluent.Raised,
        title = { Text(if (result == null) "Follow up on this post" else "Saved", color = Fluent.Text, fontSize = 20.sp) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(listOf(target.author, target.text.replace(Regex("\\s+"), " ")).filter { it.isNotBlank() }.joinToString(": "),
                    color = Fluent.Text2, fontSize = 14.sp, lineHeight = 20.sp, maxLines = 3, overflow = TextOverflow.Ellipsis)
                val r = result
                if (r != null) Text(r, color = Fluent.Text, fontSize = 16.sp, lineHeight = 23.sp)
                else {
                    Text("Adds a to-do for today with a link to the post.", color = Fluent.Caption, fontSize = 13.sp)
                    OutlinedTextField(note, { note = it }, Modifier.fillMaxWidth(), placeholder = { Text("Add a note (optional)") }, maxLines = 4, enabled = !saving)
                    SecondaryButton(if (listening) "Listening… tap when done" else "Speak a note", enabled = !saving) {
                        if (listening) { vm.stopDictation(); return@SecondaryButton }
                        listening = true
                        scope.launch {
                            val said = runCatching { vm.dictate() }.getOrDefault("")
                            listening = false
                            if (said.isNotBlank()) note = (note + " " + said).trim()
                        }
                    }
                }
            }
        },
        confirmButton = {
            if (result != null) TextButton(onClick = onClose) { Text("OK", color = Fluent.Accent, fontSize = 16.sp) }
            else TextButton(enabled = !saving && !listening, onClick = {
                saving = true
                scope.launch {
                    val reply = vm.kiosk?.let { k -> runCatching { k.briefingTagPost(feed, target.id, note.trim()) }.getOrElse { "Couldn't save that: ${it.message}" } }
                        ?: "Not connected to the kiosk"
                    result = tagConfirmation(reply); saving = false
                }
            }) { Text(if (saving) "Saving…" else "Save to-do", color = Fluent.Accent, fontSize = 16.sp) }
        },
        dismissButton = { if (result == null) TextButton(enabled = !saving, onClick = onClose) { Text("Cancel", color = Fluent.Text, fontSize = 16.sp) } },
    )
}

/**
 * The post the briefing is talking about right now, pinned at the top while it plays: who, the post with more room,
 * and the actions you'd want mid-briefing (Tag first) as big buttons.
 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun NowDiscussingCard(author: String, detail: String, text: String, extra: @Composable () -> Unit = {}, actions: @Composable FlowRowScope.() -> Unit) {
    var expanded by remember(text) { mutableStateOf(false) }
    FCard(Modifier.fillMaxWidth().border(2.dp, Fluent.Accent, Fluent.CardShape)) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Eyebrow("▶ Now discussing")
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Avatar(author, 32)
                Column(Modifier.weight(1f)) {
                    Text(author, color = Fluent.Text, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (detail.isNotBlank()) Text(detail, color = Fluent.Caption, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            Text(text, Modifier.clickable { expanded = !expanded }, color = Color(0xFFFAFAFA), fontSize = 17.sp, lineHeight = 25.sp,
                fontWeight = FontWeight.Medium, maxLines = if (expanded) Int.MAX_VALUE else 10, overflow = TextOverflow.Ellipsis)
            extra()
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = actions)
        }
    }
}

/** While the briefing is on a part that isn't about a particular post (the intro, a wrap-up). */
@Composable
fun NowDiscussingPlaceholder() {
    FCard(Modifier.fillMaxWidth().border(2.dp, Fluent.Accent, Fluent.CardShape)) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Eyebrow("▶ Briefing playing")
            Text("The post it's talking about shows here, with Tag to make a follow-up to-do.", color = Fluent.Text2, fontSize = 14.sp, lineHeight = 20.sp)
        }
    }
}
