package app.sidecarmonitor.ui

import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import android.graphics.BitmapFactory
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.Chat
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.Checklist
import androidx.compose.material.icons.filled.Groups
import androidx.compose.material.icons.filled.Email
import androidx.compose.material.icons.filled.Lightbulb
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.automirrored.filled.ShowChart
import androidx.compose.material.icons.filled.EditNote
import androidx.compose.material.icons.filled.DirectionsCar
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Schedule
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material.icons.filled.Thermostat
import androidx.compose.material.icons.filled.Videocam
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.FloatingActionButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.paint
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AssistantState
import app.sidecarmonitor.UiState
import kotlinx.coroutines.delay
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonPrimitive
import java.time.LocalTime
import java.time.format.DateTimeFormatter

enum class Screen { Home, Cameras, Weather, Activity, Tasks, Week, House, LinkedIn, X, Day, Ideas, Mail, Car, Notes, Settings, WorkStream, Stocks }

private fun JsonObject?.str(key: String): String? =
    this?.get(key)?.let { runCatching { it.jsonPrimitive.content }.getOrNull() }?.takeIf { it != "null" }

/**
 * The Cameras tile's event picture, decoded off the main thread and only as large as a tile needs: the
 * power-of-two step that keeps the shorter side at least ~600 px (a full camera picture is several MB as a bitmap).
 */
private suspend fun decodeTilePicture(bytes: ByteArray, target: Int = 600): android.graphics.Bitmap? =
    kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        val shorter = minOf(bounds.outWidth, bounds.outHeight)
        var sample = 1
        while (shorter > 0 && shorter / (sample * 2) >= target) sample *= 2
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, BitmapFactory.Options().apply { inSampleSize = sample })
    }

// ---- Home: Windows Phone style tiles --------------------------------------------------------

@Composable
fun HomeScreen(state: UiState, vm: app.sidecarmonitor.AppViewModel, onOpen: (Screen) -> Unit, onTalk: () -> Unit) {
    val now by produceState(LocalTime.now()) { while (true) { value = LocalTime.now(); delay(1000) } }
    val weather = state.status?.weather
    val cams = state.status?.cameras.orEmpty()
    val activity = state.status?.activity.orEmpty()
    val activeNow = activity.firstOrNull { it.active && it.worth }
    // Next meeting (both calendars) for the clock tile: amber from 15 minutes before.
    var meetings by remember { mutableStateOf<List<app.sidecarmonitor.data.MeetingInfo>>(emptyList()) }
    LaunchedEffect(state.connected) {
        while (true) {
            runCatching { vm.kiosk?.meetings() }.getOrNull()?.let { meetings = it.meetings }
            delay(120_000)
        }
    }
    val nowInstant = java.time.OffsetDateTime.now()
    val next = meetings.mapNotNull { m -> runCatching { Triple(m, java.time.OffsetDateTime.parse(m.start), java.time.OffsetDateTime.parse(m.end)) }.getOrNull() }
        .filter { (m, _, end) -> end.isAfter(nowInstant) && !m.subject.lowercase().startsWith("hold") }
        .minByOrNull { it.second }
    val untilMin = next?.let { java.time.Duration.between(nowInstant, it.second).toMinutes() }
    val meetingSoon = untilMin != null && untilMin <= 15 && untilMin > -5
    // X, LinkedIn and House tiles: real numbers (unread signal and the newest post; lights on and any unlocked doors).
    var summary by remember { mutableStateOf<app.sidecarmonitor.data.HomeSummary?>(null) }
    LaunchedEffect(state.connected) { while (true) { runCatching { vm.kiosk?.summary() }.getOrNull()?.let { summary = it }; delay(120_000) } }
    // Ideas tile: count of new ideas and the best one's title.
    var ideas by remember { mutableStateOf<app.sidecarmonitor.data.IdeasInfo?>(null) }
    LaunchedEffect(state.connected) { while (true) { runCatching { vm.kiosk?.ideas("all") }.getOrNull()?.let { ideas = it }; delay(300_000) } }
    // Mail tile: messages in digests you haven't archived.
    var mail by remember { mutableStateOf<app.sidecarmonitor.data.MailInfo?>(null) }
    LaunchedEffect(state.connected) { while (true) { runCatching { vm.kiosk?.mail() }.getOrNull()?.let { mail = it }; delay(300_000) } }

    // The tiles, placed by the phone layout (a scrolling column) or the tablet one (a grid filling the screen).
    val clockTile: @Composable (Modifier) -> Unit = { m ->
        Tile(if (meetingSoon) SideCarColors.Amber else SideCarColors.Panel, m, onClick = { onOpen(Screen.Day) }) {
            Column(Modifier.fillMaxSize(), verticalArrangement = Arrangement.SpaceBetween) {
                Text(now.format(DateTimeFormatter.ofPattern("h:mm")), fontSize = if (isWide()) 64.sp else 44.sp, fontWeight = FontWeight.Light)
                if (next != null && untilMin != null) Column {
                    Text(when {
                        untilMin <= 0 -> "Now · ${next.first.calendar}"
                        untilMin <= 60 -> "In $untilMin min · ${next.first.calendar}"
                        else -> "${next.second.atZoneSameInstant(java.time.ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("h:mm a"))} · ${next.first.calendar}"
                    }, fontSize = 12.sp, color = if (meetingSoon) Color.White else SideCarColors.Muted)
                    Text(next.first.subject, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
                // Answers served from the saved copy mean the kiosk isn't really answering, whatever the last connect said.
                val stale by app.sidecarmonitor.data.OfflineCache.staleSince.collectAsState()
                val live = state.connected && stale == null
                Text(
                    if (live) "Kiosk ${state.connectionLabel}" else if (state.connected) "Kiosk out of reach" else (state.lastError ?: "Connecting…"),
                    color = if (live) SideCarColors.Ok else SideCarColors.Muted, fontSize = 13.sp,
                    maxLines = 2, overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
    val weatherTile: @Composable (Modifier) -> Unit = { m ->
        Tile(SideCarColors.Amber, m, onClick = { onOpen(Screen.Weather) },
            icon = Icons.Filled.Thermostat, value = weather.str("temperature") ?: "--",
            detail = summary?.weatherNext ?: weather.str("condition") ?: "", label = "Weather")
    }
    // The latest camera event while it started under 10 minutes ago (same rules as the kiosk's SideCarTasks.CameraTileRules);
    // `now` ticks every second, so it leaves on time.
    val recentCam = remember(activity, now.minute, now.second / 30) { RecentCameraEvent.pick(activity) }
    val camPicture by produceState<androidx.compose.ui.graphics.ImageBitmap?>(null, recentCam?.id, recentCam?.snapshots?.maxOrNull()) {
        val ev = recentCam
        val n = ev?.snapshots?.maxOrNull()
        value = if (ev == null || n == null || ev.id.isBlank()) null
            else runCatching { vm.eventSnapshot(ev.id, n)?.let { decodeTilePicture(it) }?.asImageBitmap() }.getOrNull()
    }
    val camerasTile: @Composable (Modifier) -> Unit = { m ->
        val camValue = if (cams.isEmpty()) "--" else "${cams.count { it.live }}/${cams.size}"
        val ev = recentCam
        if (ev == null) Tile(SideCarColors.Cobalt, m, onClick = { onOpen(Screen.Cameras) },
            icon = Icons.Filled.Videocam, value = camValue, detail = "live", label = "Cameras")
        else Tile(SideCarColors.Cobalt, m, onClick = { onOpen(Screen.Cameras) },
            backdrop = if (ev.id.isNotBlank()) camPicture else null, accent = if (ev.worth) SideCarColors.Amber else null) {
            val wide = isWide()
            Box(Modifier.fillMaxSize()) {
                Icon(Icons.Filled.Videocam, null, Modifier.size(if (wide) 52.dp else 40.dp).align(Alignment.TopStart), tint = Color.White)
                Text(camValue, Modifier.align(Alignment.TopEnd), fontSize = if (wide) 40.sp else 28.sp, color = Color.White)
                Column(Modifier.align(Alignment.BottomStart)) {
                    Text(RecentCameraEvent.what(ev), fontSize = if (wide) 15.sp else 13.sp, fontWeight = FontWeight.SemiBold,
                        color = Color.White, maxLines = if (wide) 2 else 1, overflow = TextOverflow.Ellipsis)
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text("Cameras", fontSize = if (wide) 22.sp else 18.sp, color = Color.White)
                        Text("  ${ev.camera} · ${RecentCameraEvent.ago(ev)}", fontSize = if (wide) 14.sp else 12.sp,
                            color = Color.White.copy(alpha = 0.85f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
    }
    val houseTile: @Composable (Modifier) -> Unit = { m ->
        Tile(SideCarColors.Teal, m, onClick = { onOpen(Screen.House) },
            icon = Icons.Filled.Home, value = summary?.house?.lightsOn?.toString() ?: "",
            detail = summary?.house?.let { h ->
                when {
                    h.paused != null -> "Home control paused"
                    h.unlocked.isNotEmpty() -> "Unlocked: ${h.unlocked.joinToString()}"
                    else -> "${h.lightsOn} of ${h.lights} lights on" + if (h.locks > 0) " · all locked" else ""
                }
            } ?: "Lights, scripts", label = "House")
    }
    val activityTile: @Composable (Modifier) -> Unit = { m ->
        Tile(if (activeNow != null) SideCarColors.Alert else SideCarColors.Crimson, m,
            onClick = { onOpen(Screen.Activity) }, icon = Icons.Filled.Notifications,
            // Cleared items stay in History but don't count here.
            value = activity.count { !it.cleared && it.worth }.toString(),
            detail = activeNow?.let { "${it.kind} at ${it.camera}" } ?: activity.firstOrNull { !it.cleared && it.worth }?.let { "Last: ${it.kind}" } ?: "Nothing new",
            label = "Activity")
    }
    val xTile: @Composable (Modifier) -> Unit = { m ->
        Tile(Color(0xFF2F3640), m, onClick = { onOpen(Screen.X) },
            icon = null, value = summary?.x?.signal?.toString() ?: "𝕏",
            detail = summary?.x?.newest ?: "Signal", label = "X")
    }
    val carTile: @Composable (Modifier) -> Unit = { m ->
        Tile(Color(0xFF1B5E20), m, onClick = { onOpen(Screen.Car) },
            icon = Icons.Filled.DirectionsCar, value = "", detail = "Hands-free briefings", label = "Car")
    }
    val todo = state.tasks?.views
    val needs = todo?.needsMe.orEmpty()
    val todoTile: @Composable (Modifier) -> Unit = { m ->
        Tile(if (needs.isNotEmpty()) SideCarColors.Crimson else SideCarColors.Emerald, m,
            onClick = { onOpen(Screen.Week) }, icon = Icons.Filled.Checklist,
            value = (todo?.today?.size ?: 0).toString(),
            detail = if (needs.isNotEmpty()) "${needs.size} need${if (needs.size == 1) "s" else ""} you"
                     else todo?.today?.firstOrNull()?.title ?: "Nothing for today",
            label = "To-do")
    }
    val linkedInTile: @Composable (Modifier) -> Unit = { m ->
        Tile(Color(0xFF0A66C2), m, onClick = { onOpen(Screen.LinkedIn) },
            icon = Icons.Filled.Groups, value = summary?.linkedin?.signal?.toString() ?: "",
            detail = summary?.linkedin?.newest ?: "Signal", label = "LinkedIn")
    }
    val settingsTile: @Composable (Modifier) -> Unit = { m ->
        Tile(SideCarColors.Steel, m, onClick = { onOpen(Screen.Settings) },
            icon = Icons.Filled.Settings, value = "", detail = "", label = "Settings")
    }
    val mailTile: (@Composable (Modifier) -> Unit)? = if (mail?.available != true) null else { m ->
        val open = mail?.digests.orEmpty()
        Tile(SideCarColors.Cobalt, m, onClick = { onOpen(Screen.Mail) },
            icon = androidx.compose.material.icons.Icons.Filled.Email, value = open.sumOf { it.sorted }.toString(),
            detail = if (open.isEmpty()) "All caught up" else "${open.size} digest${if (open.size == 1) "" else "s"} to hear",
            label = "Mail")
    }
    val ideasTile: (@Composable (Modifier) -> Unit)? = if (ideas?.available != true) null else { m ->
        Tile(SideCarColors.Mauve, m, onClick = { onOpen(Screen.Ideas) },
            icon = androidx.compose.material.icons.Icons.Filled.Lightbulb, value = (ideas?.ideas?.count { it.status == "new" } ?: 0).toString(),
            detail = ideas?.ideas?.firstOrNull()?.title ?: "Reading your feeds", label = "Ideas")
    }
    // Workstream (CoWorkStream on the kiosk PC): cards waiting, red while a decision or incident waits. Hidden when it's off on the kiosk.
    val ws = summary?.workstream
    val workStreamTile: (@Composable (Modifier) -> Unit)? = if (ws == null) null else { m ->
        Tile(if (ws.alert) SideCarColors.Alert else SideCarColors.Crimson, m, onClick = { onOpen(Screen.WorkStream) },
            icon = androidx.compose.material.icons.Icons.Filled.Inbox, value = ws.waiting.toString(),
            detail = when {
                !ws.connected && ws.waiting == 0 -> ws.problem ?: "Offline"
                ws.top != null -> (if (ws.connected) "" else "Offline · ") + (if (ws.needsYou > 0) "${ws.needsYou} need you · " else "") + ws.top
                else -> if (ws.connected) "All clear" else "Offline"
            }, label = "Workstream")
    }
    // Stocks: today's change in percent (green up, red down, ▲/▼) and the top mover / market. Privacy: never a dollar
    // amount (the kiosk's summary doesn't send any). Hidden when it's off on the kiosk.
    val st = summary?.stocks
    val stocksTile: (@Composable (Modifier) -> Unit)? = if (st == null) null else { m ->
        val priced = st.priced > 0 && st.dayChangePct != null
        val up = (st.dayChangePct ?: 0.0)
        Tile(if (!priced || up == 0.0) SideCarColors.Steel else if (up > 0) SideCarColors.Emerald else SideCarColors.Crimson, m,
            onClick = { onOpen(Screen.Stocks) }, icon = androidx.compose.material.icons.Icons.AutoMirrored.Filled.ShowChart,
            value = if (priced) app.sidecarmonitor.data.StockFormat.tilePct(st.dayChangePct) else "--",
            detail = when {
                priced -> app.sidecarmonitor.data.StockFormat.tileDetail(st)
                st.portfolios == 0 -> "Add a portfolio"
                !st.connected -> st.problem ?: "No market data"
                else -> "Waiting"
            }, label = "Stocks")
    }
    // Notes are on this device (until the kiosk keeps them): how many, and the last one edited.
    val context = androidx.compose.ui.platform.LocalContext.current
    val notes = remember(state.connected, now.minute) { runCatching { app.sidecarmonitor.data.NoteStore(context).let { it.allNotes() } }.getOrDefault(emptyList()) }
    val notesTile: @Composable (Modifier) -> Unit = { m ->
        Tile(Color(0xFF6A00FF), m, onClick = { onOpen(Screen.Notes) },
            icon = Icons.Filled.EditNote, value = notes.size.toString(),
            detail = notes.maxByOrNull { it.file.lastModified() }?.name ?: "No notes yet", label = "Notes")
    }
    val banners: @Composable () -> Unit = {
        // Short outage: say the data is a saved copy (and from when), instead of going blank.
        val savedAt by app.sidecarmonitor.data.OfflineCache.staleSince.collectAsState()
        savedAt?.let { at ->
            val minutes = remember(at, now.minute) { ((System.currentTimeMillis() - at) / 60_000).coerceAtLeast(1) }
            val old = when {
                minutes < 60 -> "$minutes min old"
                minutes < 96 * 60 -> "${minutes / 60} ${if (minutes / 60 == 1L) "hour" else "hours"} old"
                else -> "${minutes / 1440} days old"
            }
            Text("Kiosk offline · $old", Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp),
                fontSize = 14.sp, color = SideCarColors.Amber)
        }
        OutboxBanner(state.outbox, onRetry = vm::flushOutbox, onApprove = vm::approveOutbox, onDiscard = vm::discardOutbox)
        BriefCard(vm)
    }

    // The tile switcher leaves out the tiles that are off here (only what's loaded counts; unknown stays as it was).
    LaunchedEffect(summary, mail, ideas) {
        val known = buildMap {
            if (summary != null) { put("workstream", summary?.workstream == null); put("stocks", summary?.stocks == null) }
            if (mail != null) put("mail", mail?.available != true)
            if (ideas != null) put("ideas", ideas?.available != true)
        }
        offHomeTiles = (offHomeTiles - known.keys) + known.filterValues { it }.keys
    }

    // Placed by the arrangeable grid (HomeGrid.kt): order, size and hidden per tile, saved per device and orientation.
    // Tiles that are off right now (null) are left out without losing their saved spot.
    HomeGrid(
        listOfNotNull(
            "clock" to clockTile, "weather" to weatherTile, "cameras" to camerasTile, "house" to houseTile,
            "activity" to activityTile, "todo" to todoTile, "x" to xTile, "linkedin" to linkedInTile, "car" to carTile,
            workStreamTile?.let { "workstream" to it }, stocksTile?.let { "stocks" to it },
            mailTile?.let { "mail" to it }, ideasTile?.let { "ideas" to it }, "notes" to notesTile, "settings" to settingsTile,
        ),
        banners,
    )
}

@Composable
fun Tile(
    color: Color,
    modifier: Modifier,
    onClick: (() -> Unit)?,
    icon: ImageVector? = null,
    value: String = "",
    detail: String = "",
    label: String = "",
    /** A faint picture behind the tile (the Cameras tile's recent event). */
    backdrop: androidx.compose.ui.graphics.ImageBitmap? = null,
    /** An edge in this colour (the Cameras tile's recent event worth a look). */
    accent: Color? = null,
    content: (@Composable () -> Unit)? = null,
) {
    Box(
        modifier
            .background(color)
            .then(if (backdrop != null) Modifier.clipToBounds().paint(
                androidx.compose.ui.graphics.painter.BitmapPainter(backdrop), sizeToIntrinsics = false,
                contentScale = ContentScale.Crop) else Modifier)
            // The picture shows at full strength; a dark gradient keeps the text at the top and bottom readable.
            .then(if (backdrop != null) Modifier.background(androidx.compose.ui.graphics.Brush.verticalGradient(
                0f to Color.Black.copy(alpha = 0.45f), 0.35f to Color.Transparent, 0.55f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.75f))) else Modifier)
            .then(if (accent != null) Modifier.border(3.dp, accent) else Modifier)
            .then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
            .padding(14.dp),
    ) {
        if (content != null) { content(); return@Box }
        val wide = isWide()
        // On the home grid a bigger tile shows more: larger value, more detail lines (LocalHomeTileSize, HomeGrid.kt).
        val size = LocalHomeTileSize.current
        val large = size == TileSize.Large
        val roomy = size == TileSize.Wide || size == TileSize.Tall || large
        val smallPhone = size == TileSize.Small && !wide
        val iconSize = when { large -> if (wide) 68.dp else 56.dp; wide -> 52.dp; else -> 40.dp }
        val valueSize = when { large -> if (wide) 60.sp else 48.sp; roomy -> if (wide) 48.sp else 36.sp; wide -> 40.sp; else -> 28.sp }
        val detailLines = when (size) { TileSize.Large, TileSize.Tall -> 4; TileSize.Wide -> 2; else -> if (wide) 2 else 1 }
        if (icon != null) Icon(icon, null, Modifier.size(iconSize).align(Alignment.TopStart), tint = Color.White)
        // Longer values (e.g. "▼1.1%") shrink so they don't run under the icon on small tiles.
        val fitted = if (value.length > 3 && !roomy) valueSize * (3.6f / value.length).coerceIn(0.55f, 1f) else valueSize
        if (value.isNotEmpty()) Text(value, Modifier.align(Alignment.TopEnd), fontSize = fitted, color = Color.White, maxLines = 1, softWrap = false)
        Column(Modifier.align(Alignment.BottomStart)) {
            if (detail.isNotEmpty()) Text(detail, fontSize = if (large) (if (wide) 18.sp else 16.sp) else if (wide) 15.sp else 13.sp,
                color = Color.White.copy(alpha = 0.85f), maxLines = detailLines, overflow = TextOverflow.Ellipsis)
            Text(label, fontSize = if (large && wide) 26.sp else if (wide) 22.sp else if (smallPhone) 16.sp else 18.sp, color = Color.White,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}

// ---- Detail screens ---------------------------------------------------------------------------

@Composable
fun PageHeader(title: String, onBack: () -> Unit) {
    Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = onBack, modifier = Modifier.size(56.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
        Text(title, Modifier.weight(1f), fontSize = 24.sp, fontWeight = FontWeight.SemiBold,
            maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
        TileSwitcherButton()
    }
}

@Composable
fun ActivityScreen(state: UiState, snapshot: suspend (Int) -> ByteArray?, eventSnapshot: suspend (String, Int) -> ByteArray?,
                   onClear: () -> Unit, onBack: () -> Unit) {
    var history by remember { mutableStateOf(false) }
    var filter by remember { mutableStateOf("all") }
    // Tapping an event opens its details; Back returns to the list.
    var selected by remember { mutableStateOf<app.sidecarmonitor.data.ActivityItem?>(null) }
    // The opened event as the kiosk last sent it (its label and description can arrive after it was tapped).
    val fresh = selected?.let { s -> state.status?.activity?.firstOrNull { s.id.isNotBlank() && it.id == s.id } ?: s }
    val twoPane = isTwoPane()
    if (!twoPane) fresh?.let { a ->
        androidx.activity.compose.BackHandler { selected = null }
        ActivityDetail(state, a, snapshot, eventSnapshot) { selected = null }
        return
    }
    if (twoPane) Row(Modifier.fillMaxSize()) {
        // Tablet: the list on the left, the opened event on the right.
        Box(Modifier.weight(1f)) {
            ActivityList(state, eventSnapshot, onClear, onBack, history, { history = it }, filter, { filter = it }, selected?.id) { selected = it }
        }
        Box(Modifier.weight(1f).fillMaxHeight().background(SideCarColors.Panel)) {
            val a = fresh
            if (a != null) ActivityDetail(state, a, snapshot, eventSnapshot) { selected = null }
            else Text("Tap an event to see it here.", Modifier.padding(24.dp), color = SideCarColors.Muted)
        }
    } else ActivityList(state, eventSnapshot, onClear, onBack, history, { history = it }, filter, { filter = it }, null) { selected = it }
}

@Composable
private fun ActivityList(state: UiState, eventSnapshot: suspend (String, Int) -> ByteArray?, onClear: () -> Unit, onBack: () -> Unit,
                         history: Boolean, setHistory: (Boolean) -> Unit, filter: String, setFilter: (String) -> Unit,
                         selectedId: String?, onSelect: (app.sidecarmonitor.data.ActivityItem) -> Unit) {
    Column(Modifier.fillMaxSize()) {
        PageHeader("Activity", onBack)
        val all = state.status?.activity.orEmpty()
        // By default only what's worth a look (the kiosk decides: "worth"); routine events behind Show all, remembered on this phone.
        val context = androidx.compose.ui.platform.LocalContext.current
        val prefs = remember { context.getSharedPreferences("activity", android.content.Context.MODE_PRIVATE) }
        var showAll by remember { mutableStateOf(prefs.getBoolean("showAll", false)) }
        val filtered = (if (history) all else all.filter { !it.cleared }).filter {
            when (filter) { "camera" -> it.source == "camera"; "door" -> it.source == "door"; "house" -> it.source in listOf("house", "sidecar"); "weather" -> it.source == "weather"; "stocks" -> it.source == "stocks"; "system" -> it.source in listOf("system", "sidecar"); else -> true }
        }
        val routine = filtered.count { !it.worth }
        val items = if (showAll) filtered else filtered.filter { it.worth }
        Row(Modifier.padding(horizontal = 12.dp).horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            listOf("all" to "All", "camera" to "Cameras", "door" to "Doors", "house" to "House", "weather" to "Weather", "stocks" to "Stocks", "system" to "System").forEach { (k, label) ->
                Text(label, Modifier.background(if (filter == k) SideCarColors.Cobalt else SideCarColors.Panel).clickable { setFilter(k) }
                    .padding(horizontal = 10.dp, vertical = 8.dp), fontSize = 13.sp)
            }
        }
        Row(Modifier.padding(horizontal = 12.dp, vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Clear", Modifier.background(SideCarColors.Crimson).clickable { setHistory(false); onClear() }
                .padding(horizontal = 16.dp, vertical = 10.dp), fontSize = 15.sp)
            Text(if (history) "History: on" else "History", Modifier.background(if (history) SideCarColors.Amber else SideCarColors.Panel)
                .clickable { setHistory(!history) }.padding(horizontal = 16.dp, vertical = 10.dp), fontSize = 15.sp)
            if (routine > 0 || showAll) Text(if (showAll) "Hide routine ($routine)" else "Show all ($routine)",
                Modifier.background(if (showAll) SideCarColors.Amber else SideCarColors.Panel)
                    .clickable { showAll = !showAll; prefs.edit().putBoolean("showAll", showAll).apply() }
                    .padding(horizontal = 16.dp, vertical = 10.dp), fontSize = 15.sp)
            val hidden = all.count { it.cleared }
            if (hidden > 0) Text("$hidden cleared", Modifier.padding(top = 10.dp), color = SideCarColors.Muted, fontSize = 13.sp)
        }
        if (items.isEmpty()) Text(if (all.isEmpty()) "No activity yet" else if (routine > 0 && !showAll) "Nothing worth a look" else "All clear",
            Modifier.padding(16.dp), color = SideCarColors.Muted)
        LazyColumn(Modifier.padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            items(items, key = { it.id.ifBlank { it.start + it.camera } }) { a ->
                Row(Modifier.fillMaxWidth().background(if (a.active || a.alert) SideCarColors.Crimson else if (a.id == selectedId) SideCarColors.PanelBorder else SideCarColors.Panel)
                    .clickable { onSelect(a) }.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("${a.kind} \u00B7 ${a.camera}", fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
                        Text("${eventTime(a.start)} \u00B7 ${a.duration}", color = Color.White.copy(alpha = 0.75f), fontSize = 14.sp)
                        if (a.ai.isNotBlank()) Text(a.ai, color = Color(0xFF6CB4FF), fontSize = 14.sp)
                        if (!a.description.isNullOrBlank()) Text(a.description, color = Color.White.copy(alpha = 0.85f), fontSize = 14.sp, maxLines = 2, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                    }
                    a.snapshots.lastOrNull()?.let { n ->
                        EventPicture(a.id, n, eventSnapshot, Modifier.width(96.dp).aspectRatio(16f / 9f).clip(RoundedCornerShape(4.dp)), ContentScale.Crop)
                    }
                }
            }
        }
    }
}

/** "Mon 1:42 PM" from the kiosk's ISO timestamp. */
private fun eventTime(iso: String): String = runCatching {
    java.time.OffsetDateTime.parse(iso).format(DateTimeFormatter.ofPattern("EEE h:mm a"))
}.getOrElse { runCatching {
    java.time.LocalDateTime.parse(iso).format(DateTimeFormatter.ofPattern("EEE h:mm a"))
}.getOrElse { iso.substringAfter('T').take(5) } }

@Composable
private fun EventPicture(id: String, n: Int, eventSnapshot: suspend (String, Int) -> ByteArray?, modifier: Modifier, scale: ContentScale = ContentScale.Fit) {
    val image by produceState<androidx.compose.ui.graphics.ImageBitmap?>(null, id, n) {
        value = eventSnapshot(id, n)?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }?.asImageBitmap()
    }
    Box(modifier.background(Color.Black), contentAlignment = Alignment.Center) {
        image?.let { Image(it, null, Modifier.fillMaxSize(), contentScale = scale) }
    }
}

@Composable
private fun ActivityDetail(state: UiState, a: app.sidecarmonitor.data.ActivityItem, snapshot: suspend (Int) -> ByteArray?,
                           eventSnapshot: suspend (String, Int) -> ByteArray?, onBack: () -> Unit) {
    val camera = state.status?.cameras?.firstOrNull { it.name == a.camera }
    // Live view of that camera, refreshed every 3 seconds.
    val live by produceState<androidx.compose.ui.graphics.ImageBitmap?>(null, camera?.index) {
        val index = camera?.index ?: return@produceState
        while (true) {
            snapshot(index)?.let { BitmapFactory.decodeByteArray(it, 0, it.size) }?.let { value = it.asImageBitmap() }
            delay(3000)
        }
    }
    val pictureModifier = Modifier.fillMaxWidth().aspectRatio(16f / 9f).clip(RoundedCornerShape(8.dp))
    Column(Modifier.fillMaxSize()) {
        PageHeader("${a.kind} \u00B7 ${a.camera}", onBack)
        LazyColumn(Modifier.padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (a.active) item { Text("Happening now", Modifier.fillMaxWidth().background(SideCarColors.Crimson).padding(12.dp), fontSize = 18.sp) }
            if (a.source == "camera") items(a.snapshots) { n ->
                EventPicture(a.id, n, eventSnapshot, pictureModifier)
                Text(if (n == 1) "When it started" else "When it was seen as a ${a.kind.lowercase()}",
                    Modifier.padding(top = 4.dp), color = SideCarColors.Muted, fontSize = 13.sp)
            }
            if (a.source == "camera" && a.snapshots.isEmpty()) item { Text("No picture was saved for this event", color = SideCarColors.Muted, fontSize = 13.sp) }
            if (a.source == "weather") { if (a.detail.isNotBlank()) item { DetailRow("Details", a.detail) } }
            else if (a.ai.isNotBlank()) item { DetailRow("AI says", a.ai) }
            if (a.source == "camera" && !a.description.isNullOrBlank()) item { DetailRow("In the picture", a.description) }
            item { DetailRow(if (a.source == "camera") "Camera saw" else "What", a.kind) }
            item { DetailRow(if (a.source == "camera") "Camera" else "Where", a.camera) }
            item { DetailRow("Started", eventTime(a.start)) }
            if (a.source == "camera") item { DetailRow("Lasted", a.duration) }
            if (a.source == "camera") item {
                Box(pictureModifier.background(Color.Black), contentAlignment = Alignment.Center) {
                    live?.let { Image(it, a.camera, Modifier.fillMaxSize(), contentScale = ContentScale.Fit) }
                        ?: Text(if (camera == null) "Camera not found" else "Loading\u2026", color = SideCarColors.Muted)
                }
                Text("Live now", Modifier.padding(top = 4.dp, bottom = 16.dp), color = SideCarColors.Muted, fontSize = 13.sp)
            }
        }
    }
}

@Composable
private fun DetailRow(label: String, value: String) {
    Row(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp)) {
        Text(label, Modifier.width(96.dp), color = SideCarColors.Muted, fontSize = 16.sp)
        TickerText(value, fontSize = 17.sp)
    }
}

@Composable
fun SettingsScreen(state: UiState, vm: app.sidecarmonitor.AppViewModel, onScan: () -> Unit, onUnpair: () -> Unit,
                   onOpenNote: (app.sidecarmonitor.data.NoteFocus) -> Unit = {}, onBack: () -> Unit) {
    var showScheduled by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(false) }
    if (showScheduled) { ScheduledScreen(vm, onOpenNote = { showScheduled = false; onOpenNote(it) }) { showScheduled = false }; return }
    Column(Modifier.fillMaxSize()) {
        PageHeader("Settings", onBack)
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            // Same as long-pressing a home tile: Home opens in edit mode (this device and orientation only).
            BigButton("Edit home tiles", Icons.Filled.Home, SideCarColors.Teal) { homeEditRequested = true; onBack() }
            // Work SideCar scheduled for itself on the kiosk ("check the weather Sunday afternoon"), with Cancel.
            BigButton("Scheduled jobs", Icons.Filled.Schedule, SideCarColors.Mauve) { showScheduled = true }
            Text(if (state.connected) "Connected to the kiosk ${state.connectionLabel}" else "Not connected", fontSize = 16.sp)
            BigButton("Pair again (scan QR)", Icons.Filled.QrCodeScanner, SideCarColors.Cobalt, onScan)
            BigButton("Unpair this phone", Icons.Filled.Close, SideCarColors.Steel, onUnpair)
        }
    }
}

@Composable
fun PairScreen(error: String?, onScan: () -> Unit) {
    Column(Modifier.fillMaxSize().padding(24.dp), verticalArrangement = Arrangement.Center) {
        Text("SideCar", fontSize = 40.sp, fontWeight = FontWeight.Light)
        Spacer(Modifier.height(12.dp))
        Text("On the kiosk, open Settings → Pair phone, then scan the QR code.", fontSize = 18.sp, color = SideCarColors.Muted)
        Spacer(Modifier.height(24.dp))
        BigButton("Scan pairing code", Icons.Filled.QrCodeScanner, SideCarColors.Cobalt, onScan)
        if (error != null) { Spacer(Modifier.height(12.dp)); Text(error, color = SideCarColors.Alert) }
    }
}

@Composable
fun BigButton(text: String, icon: ImageVector, color: Color, onClick: () -> Unit) {
    Button(onClick = onClick, Modifier.fillMaxWidth().height(64.dp), shape = RoundedCornerShape(6.dp),
        colors = ButtonDefaults.buttonColors(containerColor = color, contentColor = Color.White)) {
        Icon(icon, null, Modifier.size(26.dp)); Spacer(Modifier.width(12.dp)); Text(text, fontSize = 18.sp)
    }
}

// ---- Outbox: what's waiting to reach the kiosk -------------------------------------------------

/** "2 waiting to send" with Retry now; a message over an hour old asks Send / Discard; refused items show why. */
@Composable
fun OutboxBanner(items: List<app.sidecarmonitor.data.Outbox.Item>, onRetry: () -> Unit, onApprove: (String) -> Unit, onDiscard: (String) -> Unit) {
    if (items.isEmpty()) return
    val waiting = items.filter { it.status == "waiting" || it.status == "approved" }
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        var open by remember { mutableStateOf(false) }
        if (waiting.isNotEmpty()) Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("⏱ ${waiting.size} waiting to send", Modifier.weight(1f).clickable { open = !open }, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
            Text(if (open) "Hide" else "Details", Modifier.background(SideCarColors.Steel).clickable { open = !open }.padding(horizontal = 12.dp, vertical = 10.dp), fontSize = 14.sp)
            Text("Retry now", Modifier.background(SideCarColors.Cobalt).clickable(onClick = onRetry).padding(horizontal = 14.dp, vertical = 10.dp), fontSize = 14.sp)
        }
        if (waiting.isNotEmpty() && !open) Text(waiting.take(3).joinToString(" · ") { it.label } + if (waiting.size > 3) " …" else "",
            Modifier.clickable { open = true }, fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 2)
        // Each waiting item: what it is, how long it has waited, the last error, and Discard (nothing should be stuck forever).
        if (waiting.isNotEmpty() && open) {
            waiting.forEach { item ->
                val mins = ((System.currentTimeMillis() - item.createdAt) / 60_000).coerceAtLeast(0)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Column(Modifier.weight(1f)) {
                        Text(item.label, fontSize = 14.sp, maxLines = 1)
                        Text((if (mins < 60) "$mins min" else "${mins / 60} h") + " waiting" + (if (item.attempts > 0) " · ${item.attempts} tries" else "") +
                            (item.error?.let { " · $it" } ?: ""), fontSize = 12.sp, color = SideCarColors.Muted, maxLines = 2)
                    }
                    Text("Discard", Modifier.heightIn(min = 48.dp).background(SideCarColors.Steel).clickable { onDiscard(item.id) }.padding(horizontal = 12.dp, vertical = 12.dp), fontSize = 13.sp)
                }
            }
            if (waiting.size > 1) Text("Discard all", Modifier.background(SideCarColors.Alert).clickable { waiting.forEach { onDiscard(it.id) } }
                .padding(horizontal = 14.dp, vertical = 10.dp), fontSize = 14.sp)
        }
        items.filter { it.status == "confirm" || it.status == "failed" }.forEach { item ->
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(if (item.status == "confirm") "${item.label} \u00B7 written over an hour ago" else "Couldn't send ${item.label}: ${item.error}",
                    Modifier.weight(1f), fontSize = 13.sp, color = if (item.status == "failed") SideCarColors.Alert else SideCarColors.Amber, maxLines = 2)
                if (item.status == "confirm") Text("Send", Modifier.background(SideCarColors.Cobalt).clickable { onApprove(item.id) }.padding(horizontal = 12.dp, vertical = 8.dp), fontSize = 13.sp)
                Text("Discard", Modifier.background(SideCarColors.Steel).clickable { onDiscard(item.id) }.padding(horizontal = 12.dp, vertical = 8.dp), fontSize = 13.sp)
            }
        }
    }
}

// ---- Floating mic + assistant panel -----------------------------------------------------------

@Composable
fun MicFab(onClick: () -> Unit, modifier: Modifier = Modifier) {
    FloatingActionButton(onClick = onClick, modifier = modifier.size(72.dp), shape = CircleShape,
        containerColor = SideCarColors.Cobalt, contentColor = Color.White) {
        Icon(Icons.AutoMirrored.Filled.Chat, "Chat with SideCar", Modifier.size(34.dp))
    }
}

@Composable
fun AssistantPanel(
    state: UiState,
    onTalk: () -> Unit,
    onSend: (String) -> Unit,
    onStop: () -> Unit,
    onClose: () -> Unit,
) {
    var input by remember { mutableStateOf("") }
    val listState = rememberLazyListState()
    LaunchedEffect(state.lines.size, state.lines.lastOrNull()?.text) {
        if (state.lines.isNotEmpty()) listState.animateScrollToItem(state.lines.size - 1)
    }
    Column(Modifier.fillMaxSize().background(SideCarColors.Background).safeDrawingPadding().imePadding().padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Filled.Mic, null, Modifier.size(28.dp))
            Spacer(Modifier.width(8.dp))
            Text(state.assistantNote, Modifier.weight(1f), fontSize = 20.sp, fontWeight = FontWeight.SemiBold, maxLines = 2)
            IconButton(onClick = onClose, Modifier.size(56.dp)) { Icon(Icons.Filled.Close, "Close", Modifier.size(30.dp)) }
        }
        AnimatedVisibility(state.assistant == AssistantState.Listening) {
            LinearProgressIndicator(progress = { state.micLevel }, Modifier.fillMaxWidth().height(6.dp))
        }
        LazyColumn(Modifier.weight(1f), state = listState, verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(state.lines) { line ->
                Box(Modifier.fillMaxWidth(), contentAlignment = if (line.fromUser) Alignment.CenterEnd else Alignment.CenterStart) {
                    Text(line.text, Modifier.clip(RoundedCornerShape(10.dp))
                        .background(if (line.fromUser) SideCarColors.Cobalt else SideCarColors.PanelBorder).padding(12.dp), fontSize = 17.sp)
                }
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(value = input, onValueChange = { input = it }, Modifier.weight(1f),
                placeholder = { Text("Or type here") }, singleLine = true)
            IconButton(onClick = { onSend(input); input = "" }, Modifier.size(56.dp)) {
                Icon(Icons.AutoMirrored.Filled.Send, "Send", Modifier.size(28.dp))
            }
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Button(onClick = onTalk, Modifier.weight(2f).height(64.dp), shape = RoundedCornerShape(6.dp),
                colors = ButtonDefaults.buttonColors(containerColor = SideCarColors.Cobalt, contentColor = Color.White)) {
                Icon(Icons.Filled.Mic, null, Modifier.size(28.dp)); Spacer(Modifier.width(8.dp))
                Text(if (state.assistant == AssistantState.Listening) "Done" else "Talk", fontSize = 20.sp)
            }
            Button(onClick = onStop, Modifier.weight(1f).height(64.dp), shape = RoundedCornerShape(6.dp),
                enabled = state.assistant != AssistantState.Idle,
                colors = ButtonDefaults.buttonColors(containerColor = SideCarColors.Panel, contentColor = Color.White)) {
                Icon(Icons.Filled.Stop, null, Modifier.size(28.dp)); Spacer(Modifier.width(6.dp)); Text("Stop", fontSize = 18.sp)
            }
        }
    }
}
