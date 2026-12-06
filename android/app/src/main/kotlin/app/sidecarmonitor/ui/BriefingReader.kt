package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.InlineTextContent
import androidx.compose.foundation.text.appendInlineContent
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Description
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import androidx.compose.ui.text.Placeholder
import androidx.compose.ui.text.PlaceholderVerticalAlign
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.BriefingTextInfo
import app.sidecarmonitor.data.LiPodcast
import app.sidecarmonitor.data.SideCarClient
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonElement

/**
 * View: a LinkedIn or X briefing to read instead of hear. Writes the text first when there's no current one (no
 * audio, about a minute). The text has a small numbered post icon wherever a paragraph refers to a post; tap one for
 * that post's card (the same one shown while it plays) with Tag (a follow-up to-do). Done marks the briefing's posts
 * read, like finishing the audio. [feed] is "x" or "linkedin"; [card] draws a post from its JSON.
 */
@Composable
fun BriefingReader(
    title: String, feed: String, podcast: LiPodcast, kiosk: SideCarClient?,
    clear: suspend () -> Unit, onClose: () -> Unit, onChanged: () -> Unit,
    card: @Composable (JsonElement) -> Unit,
) {
    val scope = rememberCoroutineScope()
    var info by remember { mutableStateOf<BriefingTextInfo?>(null) }
    var status by remember { mutableStateOf<String?>("Loading…") }
    var working by remember { mutableStateOf(true) }
    var open by remember { mutableStateOf<String?>(null) }
    var tagResult by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(Unit) {
        val k = kiosk ?: run { status = "Not connected to the kiosk."; working = false; return@LaunchedEffect }
        val current = podcast.text && !podcast.cleared && !podcast.hasNews
        if (!current) {
            if (podcast.candidates == 0 && !podcast.text) { status = "All caught up: no new signal posts to brief."; working = false; return@LaunchedEffect }
            status = "Writing your briefing… (about a minute, no audio)"
            k.briefingTextPrepare(feed)
            repeat(90) {
                delay(2000)
                val t = k.briefingText(feed)
                if (t != null && t.available && !t.cleared && !t.hasNews) { info = t; status = null; working = false; onChanged(); return@LaunchedEffect }
            }
            status = "The briefing is taking longer than usual. Try View again in a minute."
            working = false
        } else {
            info = k.briefingText(feed)
            status = if (info?.available == true) null else "There's no written briefing yet."
            working = false
        }
    }

    Column(Modifier.fillMaxSize().background(Fluent.Page)) {
        Row(Modifier.fillMaxWidth().padding(4.dp), verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = onClose, Modifier.size(52.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back", tint = Fluent.Text) }
            Column(Modifier.weight(1f)) {
                Text(title, color = Fluent.Text, fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
                Text("Tap a 📄 to see the post · Done when you've read it", color = Fluent.Text2, fontSize = 13.sp)
            }
        }
        val i = info
        if (status != null || i == null) {
            Column(Modifier.fillMaxWidth().padding(32.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(16.dp)) {
                if (working) CircularProgressIndicator(color = Fluent.Accent)
                Text(status ?: "", color = Fluent.Text2, fontSize = 16.sp)
            }
            return@Column
        }
        // Each post's number, in the order the briefing first mentions it.
        val numbers = remember(i) { i.paragraphs.flatten().mapNotNull { it.p }.distinct().withIndex().associate { (n, id) -> id to n + 1 } }
        LazyColumn(Modifier.weight(1f).fillMaxWidth().padding(horizontal = 18.dp), verticalArrangement = Arrangement.spacedBy(16.dp)) {
            items(i.paragraphs) { para ->
                val inline = mutableMapOf<String, InlineTextContent>()
                val text = buildAnnotatedString {
                    para.forEach { part ->
                        part.t?.let { append(it) }
                        part.p?.let { id ->
                            val key = "post-$id"
                            appendInlineContent(key, "[post]")
                            inline[key] = InlineTextContent(Placeholder(2.4.em, 1.3.em, PlaceholderVerticalAlign.TextCenter)) {
                                Box(Modifier.fillMaxSize().padding(horizontal = 2.dp).clip(RoundedCornerShape(6.dp)).background(Fluent.Accent)
                                    .clickable { open = id; tagResult = null }, contentAlignment = Alignment.Center) {
                                    Text("📄${numbers[id] ?: ""}", color = Fluent.OnAccent, fontSize = 12.sp)
                                }
                            }
                        }
                    }
                }
                Text(text, inlineContent = inline, color = Fluent.Text, fontSize = 17.sp, lineHeight = 26.sp)
            }
            item {
                Spacer(Modifier.height(8.dp))
                PrimaryButton("Done · I've read it") { scope.launch { clear(); onChanged(); onClose() } }
                Spacer(Modifier.height(32.dp))
            }
        }
    }

    open?.let { id ->
        val post = info?.posts?.get(id)
        AlertDialog(
            onDismissRequest = { open = null },
            title = { Text("Post ${numbers(info)[id] ?: ""}") },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState()).widthIn(max = 640.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    if (post != null) card(post) else Text("That post isn't here any more.", color = Fluent.Text2)
                    tagResult?.let { Text(it, color = Fluent.Text2, fontSize = 14.sp) }
                }
            },
            confirmButton = {
                TextButton(onClick = { tagResult = "Saving a follow-up to-do…"; scope.launch { tagResult = kiosk?.briefingTagPost(feed, id) ?: "Not connected." } },
                    enabled = tagResult == null) { Text("Tag") }
            },
            dismissButton = { TextButton(onClick = { open = null }) { Text("Close") } },
        )
    }
}

private fun numbers(info: BriefingTextInfo?): Map<String, Int> =
    info?.paragraphs?.flatten()?.mapNotNull { it.p }?.distinct()?.withIndex()?.associate { (n, id) -> id to n + 1 }.orEmpty()

/** The View button beside Play in the briefing dock: a document icon and "View". */
@Composable
fun ViewBriefingButton(onClick: () -> Unit) {
    Row(Modifier.height(44.dp).clip(RoundedCornerShape(8.dp)).clickable(onClick = onClick).padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        Icon(Icons.Filled.Description, null, tint = Fluent.Text, modifier = Modifier.size(20.dp))
        Text("View", color = Fluent.Text, fontSize = 15.sp)
    }
}
