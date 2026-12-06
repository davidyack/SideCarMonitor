package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.BriefingPlayer
import app.sidecarmonitor.data.LiPodcast
import app.sidecarmonitor.data.PlaybackMemory
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * The briefing player docked at the bottom of LinkedIn and X (thumb reach). At rest: "Today's briefing · 4 min"
 * and a round Play (a fresh episode is made first when there's news). Playing: the time, Tag, Done and Pause, with
 * a thin seek bar. Tag pauses, saves a follow-up to-do linked to the post being discussed, records your note and
 * resumes. Done clears the episode's posts from the feed. Hidden when there's nothing to hear.
 * [memoryKeyPrefix] keeps each feed's resume position apart ("li", "x").
 */
@Composable
fun BriefingDock(
    podcast: LiPodcast,
    memoryKeyPrefix: String,
    audio: suspend () -> ByteArray?,
    prepare: suspend () -> Unit,
    clear: suspend () -> Unit,
    interrupt: suspend (Double, (String) -> Unit) -> String,
    modifier: Modifier = Modifier,
    /** View: read the briefing instead (the dock shows a View button beside Play). */
    onView: (() -> Unit)? = null,
    onNow: (List<String>) -> Unit = {},
    /** True while an episode is under way (playing, or paused partway); false at rest, after it ends and after Done. */
    onActive: (Boolean) -> Unit = {},
    /** Lets the page pause the briefing (e.g. while you speak a note for a post's Tag) and resume it after. */
    control: DockControl? = null,
    onChanged: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var player by remember { mutableStateOf<BriefingPlayer?>(null) }
    var loadedFor by remember { mutableStateOf<String?>(null) }
    var playing by remember { mutableStateOf(false) }
    var position by remember { mutableStateOf(0) }
    var duration by remember { mutableStateOf(0) }
    var note by remember { mutableStateOf("") }
    var listening by remember { mutableStateOf(false) }
    var waiting by remember { mutableStateOf(false) }
    var finished by remember { mutableStateOf(false) }
    DisposableEffect(Unit) { onDispose { player?.release(); player = null; onNow(emptyList()); onActive(false) } }
    val memoryKey = "$memoryKeyPrefix:${podcast.at}"
    LaunchedEffect(playing) {
        if (playing) finished = false
        var n = 0
        while (playing) { position = player?.currentPosition ?: 0; if (++n % 6 == 0) PlaybackMemory.save(context, memoryKey, position); delay(500) }
    }
    val ready = podcast.status == "ready" && !podcast.cleared
    val underWay = player != null && loadedFor == podcast.at && ready && !finished
    LaunchedEffect(underWay) { onActive(underWay) }
    // Follow the briefing: which post(s) it's talking about now (also when paused or after a seek).
    LaunchedEffect(position, underWay) { onNow(if (underWay) podcast.postsAt(position / 1000.0) else emptyList()) }
    control?.let { c ->
        c.pause = { val mp = player; if (mp != null && playing) { mp.pause(); playing = false; PlaybackMemory.save(context, memoryKey, mp.currentPosition); true } else false }
        c.resume = { val mp = player; if (mp != null && !playing && !finished) { mp.start(); playing = true } }
    }

    suspend fun load(): BriefingPlayer? {
        if (player != null && loadedFor == podcast.at) return player
        note = "Downloading…"
        val bytes = runCatching { audio() }.getOrNull() ?: run { note = "Couldn't download the briefing"; return null }
        val file = java.io.File(context.cacheDir, "briefing-$memoryKeyPrefix.wav").apply { writeBytes(bytes) }
        player?.release(); player = null
        val mp = runCatching { BriefingPlayer.open(context, file) }.getOrElse { note = "Couldn't play the briefing"; return null }
        mp.setOnCompletionListener { playing = false; finished = true; PlaybackMemory.forget(context, memoryKey) }
        player = mp; loadedFor = podcast.at; duration = mp.duration; note = ""
        val from = PlaybackMemory.resume(context, memoryKey, mp)
        if (from > 0) { position = from; note = "Picking up at ${PlaybackMemory.format(from)}" }
        return mp
    }
    LaunchedEffect(podcast.status, podcast.at) { if (waiting && ready) { waiting = false; load()?.let { it.start(); playing = true } } }

    fun play() = scope.launch {
        // An episode you were partway through is finished before a new one is made.
        val midway = context.getSharedPreferences("playback", android.content.Context.MODE_PRIVATE).contains(memoryKey)
        if (ready && (!podcast.hasNews || midway)) load()?.let { it.start(); playing = true }
        else if (podcast.candidates > 0) { waiting = true; prepare(); delay(1500); onChanged() }
        else if (ready) load()?.let { it.start(); playing = true }
    }

    val active = player != null && loadedFor == podcast.at && ready
    val preparing = podcast.status == "preparing" || waiting
    val failed = podcast.status.startsWith("failed")
    if (!active && !preparing && !failed && !ready && !(podcast.text && !podcast.cleared) && podcast.candidates == 0) return // nothing to hear or read (a finished briefing's text doesn't count)

    fun clock(ms: Int) = "${ms / 60000}:${"%02d".format(ms / 1000 % 60)}"
    val minutes = (podcast.seconds / 60).toInt().coerceAtLeast(1)
    val (title, subtitle) = when {
        active -> (if (playing) "Playing" else "Paused") to "${clock(position)} of ${clock(duration)}"
        preparing -> "Making your briefing…" to "Ready in about a minute"
        failed -> "The briefing didn't finish" to "Tap to try again"
        ready && !podcast.hasNews -> "Today's briefing" to "$minutes min · ${podcast.posts} posts"
        else -> "Today's briefing" to "${podcast.candidates} new posts · made when you press Play"
    }

    Column(modifier.fillMaxWidth().shadow(16.dp, RoundedCornerShape(16.dp)).clip(RoundedCornerShape(16.dp)).background(Fluent.Raised)
        .border(1.dp, Fluent.StrokeStrong, RoundedCornerShape(16.dp))) {
        if (active && duration > 0) Slider(value = position.toFloat(), valueRange = 0f..duration.toFloat(), modifier = Modifier.fillMaxWidth().height(20.dp).padding(horizontal = 8.dp),
            onValueChange = { position = it.toInt() }, onValueChangeFinished = { player?.seekTo(position) },
            colors = SliderDefaults.colors(thumbColor = Fluent.Accent, activeTrackColor = Fluent.Accent, inactiveTrackColor = Fluent.Subtle))
        Row(Modifier.heightIn(min = 72.dp).padding(start = 18.dp, end = 10.dp), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(4.dp)) {
            Column(Modifier.weight(1f)) {
                Text(title, color = Fluent.Text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                Text(note.ifBlank { subtitle }, color = Fluent.Text2, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            if (!preparing && onView != null) ViewBriefingButton(onView)
            if (active) {
                QuietButton(if (listening) "Listening…" else "Tag") {
                    if (listening) return@QuietButton
                    scope.launch {
                        val mp = player ?: return@launch
                        mp.pause(); playing = false; listening = true
                        note = "Tagged · say a note, or stay quiet"
                        note = interrupt(mp.currentPosition / 1000.0) { heard -> note = "“$heard” · saving" }
                        listening = false; mp.start(); playing = true
                    }
                }
                QuietButton("Done") {
                    player?.pause(); playing = false; player?.release(); player = null; PlaybackMemory.forget(context, memoryKey)
                    scope.launch { clear(); note = ""; onChanged() }
                }
            }
            Box(Modifier.size(52.dp).clip(CircleShape).background(if (preparing) Fluent.Subtle else Fluent.Accent)
                .clickable(enabled = !preparing) {
                    val mp = player
                    when {
                        active && mp != null && playing -> { mp.pause(); playing = false; PlaybackMemory.save(context, memoryKey, mp.currentPosition) }
                        active && mp != null -> { mp.start(); playing = true }
                        else -> play()
                    }
                }, contentAlignment = Alignment.Center) {
                when {
                    preparing -> CircularProgressIndicator(Modifier.size(24.dp), color = Fluent.Accent, strokeWidth = 2.5.dp)
                    failed && !active -> Icon(Icons.Filled.Refresh, "Try again", tint = Fluent.OnAccent)
                    active && playing -> Icon(Icons.Filled.Pause, "Pause", tint = Fluent.OnAccent)
                    else -> Icon(Icons.Filled.PlayArrow, "Play", tint = Fluent.OnAccent, modifier = Modifier.size(28.dp))
                }
            }
        }
    }
}
