package app.sidecarmonitor.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.LiPodcast
import kotlinx.coroutines.delay
import java.time.LocalDate
import java.time.OffsetDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter

/** One thing worth your attention: what it is, and who said it. */
data class FeedTopic(val title: String, val who: String = "")

/**
 * The top of LinkedIn and X (same states and words as the desk app's FeedParts.Hero): it answers "what should I do
 * now?". Updating with a thin progress bar; "N things worth your attention" with the topics when there's something
 * to hear (Play is in the docked player); "All caught up" otherwise. "Done · 12 new, 4 signal" shows for a minute
 * after an update you watched finish.
 */
@Composable
fun FeedHero(problem: String?, updating: Boolean, lastChecked: String?, lastResult: String, podcast: LiPodcast, topics: List<FeedTopic>) {
    var wasUpdating by remember { mutableStateOf(updating) }
    var justDone by remember { mutableStateOf(false) }
    LaunchedEffect(updating) {
        if (wasUpdating && !updating) { justDone = true; wasUpdating = false; delay(60_000); justDone = false }
        if (updating) { wasUpdating = true; justDone = false }
    }
    val ready = podcast.status == "ready" && !podcast.cleared
    val worth = topics.isNotEmpty() && (ready || podcast.candidates > 0 || podcast.status == "preparing")
    val result = lastResultText(lastResult)
    val checked = checkedText(lastChecked)

    val (eyebrow, eyebrowColor) = when {
        problem != null -> "Needs attention" to Fluent.Critical
        updating -> "Updating" to Fluent.Accent
        justDone -> "Done · ${result.ifBlank { "updated" }}" to Fluent.Good
        podcast.status == "preparing" -> "Making your briefing" to Fluent.Accent
        worth && ready && !podcast.hasNews -> "Today's briefing · ready" to Fluent.Accent
        worth -> "New since your last briefing" to Fluent.Accent
        else -> "All caught up" to Fluent.Good
    }
    val headline = when {
        problem != null -> problem
        updating -> "Reading new posts…"
        worth -> "${topics.size} ${if (topics.size == 1) "thing" else "things"} worth your attention"
        else -> "Nothing new since your last briefing"
    }
    val footer = when {
        problem != null -> ""
        updating -> "This usually takes about a minute."
        else -> listOfNotNull(checked, result.takeIf { it.isNotBlank() && !justDone }).joinToString(" · ")
    }

    FCard(Modifier.fillMaxWidth()) {
        Column {
            if (updating || podcast.status == "preparing") LinearProgressIndicator(Modifier.fillMaxWidth(), color = Fluent.Accent, trackColor = Fluent.AccentSoft)
            Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Eyebrow(eyebrow, eyebrowColor)
                    Text(headline, color = Fluent.Text, fontSize = 24.sp, lineHeight = 30.sp, fontWeight = FontWeight.SemiBold)
                }
                if (worth && problem == null && !updating) Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    topics.forEachIndexed { i, t ->
                        Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                            Text("${i + 1}", Modifier.width(16.dp), color = Fluent.Accent, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                            Column {
                                Text(t.title, color = Fluent.Text, fontSize = 16.sp, lineHeight = 23.sp, fontWeight = FontWeight.Medium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                if (t.who.isNotBlank()) Text(t.who, color = Fluent.Caption, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                        }
                    }
                }
                if (footer.isNotBlank()) Text(footer, color = Fluent.Caption, fontSize = 13.sp, lineHeight = 18.sp)
            }
        }
    }
}

/**
 * The kiosk's last-update line, short: "nothing new" or "12 new, 4 signal". LinkedIn says "Read 30 posts: 12 new,
 * 4 signal", X "Read 12 new posts, 4 signal"; anything else (an error) is shown as is.
 */
internal fun lastResultText(result: String): String {
    val li = Regex("""^Read \d+ posts: (\d+) new, (\d+) signal""").find(result)
    val x = Regex("""^Read (\d+) new posts, (\d+) signal""").find(result)
    val (fresh, signal) = (li ?: x)?.destructured ?: return result
    return if (fresh == "0") "nothing new" else "$fresh new, $signal signal"
}

/** "Checked 10:42 AM", "Checked yesterday 7:01 AM", "Checked Tue 7:01 AM". */
private fun checkedText(iso: String?): String? {
    val at = iso?.let { runCatching { OffsetDateTime.parse(it).atZoneSameInstant(ZoneId.systemDefault()) }.getOrNull() } ?: return null
    val time = at.format(DateTimeFormatter.ofPattern("h:mm a"))
    return when (at.toLocalDate()) {
        LocalDate.now() -> "Checked $time"
        LocalDate.now().minusDays(1) -> "Checked yesterday $time"
        else -> "Checked ${at.format(DateTimeFormatter.ofPattern("EEE"))} $time"
    }
}

/** LinkedIn's digest lines ("- Name (Org): what they said") as topics, best first. */
fun digestTopics(digest: String, max: Int = 3): List<FeedTopic> =
    digest.lines().map { it.trim().removePrefix("-").removePrefix("•").trim() }.filter { it.isNotBlank() }.take(max).map { line ->
        val colon = line.indexOf(": ")
        if (colon in 1..80) FeedTopic(line.substring(colon + 2).replaceFirstChar { it.uppercase() }, line.substring(0, colon)) else FeedTopic(line)
    }
