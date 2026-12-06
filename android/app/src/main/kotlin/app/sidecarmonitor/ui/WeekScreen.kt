package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGesturesAfterLongPress
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.CheckBox
import androidx.compose.material.icons.filled.CheckBoxOutlineBlank
import androidx.compose.material.icons.filled.ChevronLeft
import androidx.compose.material.icons.filled.ChevronRight
import androidx.compose.material.icons.filled.DragIndicator
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import app.sidecarmonitor.data.TaskRow
import app.sidecarmonitor.data.WeekPlan
import kotlinx.coroutines.delay

/** Where a dragged task can be dropped: a day (yyyy-MM-dd) or "" for "No day yet". */
private data class DropZone(val key: String, val accepts: Boolean)

/**
 * Weekly plan: press and hold a task and drag. While you drag, every day collapses to its header so you can
 * reach any day quickly; hold over a day for a moment and it opens so you can drop the task exactly where it
 * should go in that day's order (a blue line shows the spot). Dropping on a collapsed day puts it last.
 * Moving to another day sets a flexible target there (a manual reschedule). Hard deadlines can be reordered
 * within their day but don't move; past days don't take drops.
 */
@Composable
fun WeekScreen(
    liveWeek: WeekPlan?,
    message: String?,
    onOrder: (date: String?, ids: List<String>) -> Unit,
    onToggleDone: (TaskRow) -> Unit,
    onOpen: (String) -> Unit,
    onWeek: (Int) -> Unit,
    needsMe: Int = 0,
    onList: (String) -> Unit = {},
    onAdd: (String) -> Unit = {},
    // Tablet: the right-hand pane (the open to-do). While dragging it turns into one big drop target per day.
    detail: (@Composable () -> Unit)? = null,
    onBack: () -> Unit,
) {
    val haptics = LocalHapticFeedback.current
    var newTitle by remember { mutableStateOf("") }
    val scroll = rememberScrollState()
    val zones = remember { mutableStateMapOf<DropZone, Rect>() }
    val rows = remember { mutableStateMapOf<String, Rect>() }      // each task row's bounds in root
    var dragging by remember { mutableStateOf<TaskRow?>(null) }
    var finger by remember { mutableStateOf(Offset.Zero) }      // the finger, in screen (root) coordinates
    var touchInRow by remember { mutableStateOf(Offset.Zero) }  // where on the row you grabbed it
    var expanded by remember { mutableStateOf<String?>(null) }    // the day opened while dragging
    var expandedAt by remember { mutableStateOf(Offset.Zero) }  // where the finger was when a day last opened (or the drag began)
    var heldTop by remember { mutableStateOf<Float?>(null) }    // the held row's top on screen when the drag began
    var refused by remember { mutableStateOf<String?>(null) }   // why the last drop didn't move anything
    var startScroll by remember { mutableStateOf(0) }           // where the list was scrolled when the drag began
    var returnTo by remember { mutableStateOf<Int?>(null) }     // after a drop: scroll back there (to the day you dragged from)
    LaunchedEffect(returnTo) { returnTo?.let { delay(50); scroll.animateScrollTo(it); returnTo = null } }
    LaunchedEffect(refused) { if (refused != null) { delay(6_000); refused = null } }
    // The plan as it was when the drag started: a refresh landing mid-drag would move rows and cancel the drag.
    var frozen by remember { mutableStateOf<WeekPlan?>(null) }
    val week = if (dragging != null) frozen ?: liveWeek else liveWeek
    // Tracked directly in screen coordinates on every move, so it stays under the finger while days collapse and open.
    val pointer = finger
    val sideZones = remember { mutableStateMapOf<DropZone, Rect>() }  // the tablet's day targets on the right
    var sourceKey by remember { mutableStateOf<String?>(null) }       // the day the dragged task came from
    val onlySource = detail != null && dragging != null               // tablet drag: the left shows just that day
    val listZones = if (onlySource) zones.filterKeys { it.key == sourceKey } else zones
    val onSide = dragging != null && sideZones.values.any { it.contains(pointer) }
    val hovered = dragging?.let {
        sideZones.entries.firstOrNull { it.value.contains(pointer) }?.key
            ?: listZones.entries.firstOrNull { it.value.contains(pointer) }?.key
            // In the gap between two days: the nearest one, so a drop there still lands somewhere.
            ?: listZones.entries.filter { it.value.height > 0f && pointer.x in it.value.left..it.value.right }
                .minByOrNull { minOf(kotlin.math.abs(it.value.top - pointer.y), kotlin.math.abs(it.value.bottom - pointer.y)) }
                ?.takeIf { minOf(kotlin.math.abs(it.value.top - pointer.y), kotlin.math.abs(it.value.bottom - pointer.y)) < 48f }?.key
    }

    // Hold over a day for a moment: open it so you can pick the exact spot. Opening one day closes the last, which
    // moves the days under a still finger; only a real move switches days again (otherwise it flips back and forth).
    LaunchedEffect(hovered, dragging, (finger.y / 40f).toInt()) {
        if (dragging != null && hovered != null && hovered.accepts && hovered.key != expanded && !onSide) {
            if (kotlin.math.abs(finger.y - expandedAt.y) < 40f) return@LaunchedEffect
            delay(350)
            val before = zones[hovered]?.top
            expanded = hovered.key; expandedAt = finger
            haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove)
            // Keep the opened day's header where it was, under the finger.
            delay(32)
            val after = zones[hovered]?.top
            if (before != null && after != null && after != before) scroll.scrollBy(after - before)
        }
    }

    // Scroll while dragging near the top or bottom edge.
    var viewport by remember { mutableStateOf(Rect.Zero) }
    LaunchedEffect(dragging) {
        // When the drag begins every day folds up, so a task from further down (Wednesday, say) would jump far up
        // the screen, or the list would snap to the top. Scroll so the held row stays under the finger first.
        val id = dragging?.id
        val before = heldTop
        if (id != null && before != null) {
            delay(32)
            rows[id]?.top?.let { after -> if (after != before) scroll.scrollBy(after - before) }
        }
        while (dragging != null) {
            val edge = 160f
            // finger (the state), not pointer: this loop must see every move, not the spot where the drag began.
            val step = when {
                finger.x > viewport.right -> 0f // over the day targets on the right, not the list
                finger.y < viewport.top + edge -> -24f
                finger.y > viewport.bottom - edge -> 24f
                else -> 0f
            }
            if (step != 0f) scroll.scrollBy(step)
            delay(16)
        }
    }

    fun tasksOf(key: String): List<TaskRow> = when (key) {
        "" -> week?.noDay.orEmpty()
        "earlier" -> week?.earlier.orEmpty()
        else -> week?.days?.firstOrNull { it.date == key }?.tasks.orEmpty()
    }
    /** Where the dragged task would land in an open day: before the first row whose middle is below the finger. */
    fun insertIndex(key: String): Int {
        val others = tasksOf(key).filter { it.id != dragging?.id }
        if (expanded != key || onSide) return others.size // a collapsed day or a day target: last in that day
        return others.count { (rows[it.id]?.center?.y ?: Float.MAX_VALUE) < pointer.y }
    }

    val startDrag: (TaskRow, Offset, Offset) -> Unit = { row, rootTouch, touch ->
        heldTop = rows[row.id]?.top
        sourceKey = when {
            liveWeek?.noDay.orEmpty().any { it.id == row.id } -> ""
            liveWeek?.earlier.orEmpty().any { it.id == row.id } -> "earlier"
            else -> liveWeek?.days?.firstOrNull { d -> d.tasks.any { it.id == row.id } }?.date
        }
        startScroll = scroll.value; refused = null; frozen = liveWeek; dragging = row; finger = rootTouch; touchInRow = touch
        expandedAt = rootTouch
        // Tablet: the source day stays open on the left so it can be reordered; the other days are on the right.
        expanded = if (detail != null) sourceKey else null
        haptics.performHapticFeedback(HapticFeedbackType.LongPress)
    }
    // Cancelled (the system took the gesture): put it back where it was rather than drop it somewhere unintended.
    val cancelDrag: () -> Unit = { dragging = null; expanded = null; returnTo = startScroll }
    val endDrag: () -> Unit = {
        val r = dragging
        val z = hovered
        // Back on its own day without opening it: leave it where it was (not moved to the end).
        val home = r != null && z != null && expanded != z.key && tasksOf(z.key).any { it.id == r.id }
        // A day that's already gone (or the overdue list) doesn't take drops: say so instead of silently doing nothing.
        if (r != null && z != null && !z.accepts && !home)
            refused = if (z.key == "earlier") "Overdue to-dos can't be dropped onto. Pick today or a later day."
                      else "That day has passed. Drop on today or a later day (› for next week)."
        if (r != null && z != null && z.accepts && !home) {
            val others = tasksOf(z.key).filter { it.id != r.id }.map { it.id }.toMutableList()
            others.add(insertIndex(z.key).coerceIn(0, others.size), r.id)
            val before = tasksOf(z.key).map { it.id }
            if (others != before) onOrder(z.key.ifEmpty { null }, others)
        }
        // Back to the day you dragged from, so you can carry on there without scrolling back.
        dragging = null; expanded = null; returnTo = startScroll
    }

    @Composable
    fun DayTasks(zone: DropZone, tasks: List<TaskRow>, emptyText: String) {
        val open = dragging == null || expanded == zone.key
        // Collapsed while dragging: just a count. Every row is drawn from this one loop either way, so the row
        // you're holding stays the same element as days collapse and open (otherwise the drag would be cancelled).
        if (!open) Text(if (tasks.isEmpty()) "Empty" else "${tasks.size} task${if (tasks.size == 1) "" else "s"}",
            fontSize = 13.sp, color = SideCarColors.Muted, modifier = Modifier.padding(top = 2.dp))
        else if (tasks.isEmpty()) Text(emptyText, color = SideCarColors.Muted, fontSize = 14.sp, modifier = Modifier.padding(vertical = 8.dp))
        val dropAt = if (open && dragging != null && hovered == zone && zone.accepts && !onSide) insertIndex(zone.key) else -1
        var shown = 0
        tasks.forEach { t ->
            val held = t.id == dragging?.id
            if (!held && shown == dropAt) DropLine()
            key(t.id) {
                if (open || held) TaskLine(t, dragging, onToggleDone, onOpen, startDrag, { finger = it }, endDrag, cancelDrag) { id, b -> rows[id] = b }
            }
            if (!held) shown++
        }
        if (dropAt >= 0 && dropAt == shown) DropLine()
    }

    /** Tablet, while dragging: every day as a big target on the right, so a far day needs no scrolling. */
    @Composable
    fun DayTargets() {
        androidx.compose.runtime.DisposableEffect(Unit) { onDispose { sideZones.clear() } }
        val days = week?.days.orEmpty().filter { !it.isPast }
        val targets = days.map { d -> Triple(DropZone(d.date, true), if (d.isToday) "Today · ${d.label}" else d.label, d) } +
            Triple(DropZone("", true), "No day yet", null)
        Column(Modifier.fillMaxSize().padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Drop on a day (it goes last in that day)", color = SideCarColors.Muted, fontSize = 14.sp)
            targets.forEach { (zone, title, day) ->
                val over = onSide && hovered == zone
                Row(Modifier.weight(1f).fillMaxWidth()
                    .onGloballyPositioned { sideZones[zone] = it.boundsInRoot() }
                    .clip(RoundedCornerShape(8.dp))
                    .background(if (over) SideCarColors.Cobalt else SideCarColors.Background)
                    .border(if (over) 3.dp else 1.dp, if (over) SideCarColors.Ok else if (day?.isToday == true) SideCarColors.Emerald else SideCarColors.PanelBorder, RoundedCornerShape(8.dp))
                    .padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(title, Modifier.weight(1f), fontSize = 20.sp, fontWeight = FontWeight.SemiBold,
                        color = if (day?.isToday == true && !over) SideCarColors.Emerald else Color.White)
                    val n = day?.tasks?.size ?: week?.noDay?.size ?: 0
                    Text(listOfNotNull(day?.shortLabel, "$n task${if (n == 1) "" else "s"}").joinToString(" · "), color = SideCarColors.Muted, fontSize = 14.sp)
                }
            }
        }
    }

    @Composable
    fun Plan() = Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = onBack, modifier = Modifier.size(56.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
            Column(Modifier.weight(1f)) {
                Text("Week", fontSize = 24.sp, fontWeight = FontWeight.SemiBold)
                Text(week?.weekLabel ?: "", color = SideCarColors.Muted, fontSize = 14.sp)
            }
            IconButton(onClick = { onWeek(-1) }, modifier = Modifier.size(56.dp)) { Icon(Icons.Filled.ChevronLeft, "Previous week", Modifier.size(32.dp)) }
            IconButton(onClick = { onWeek(1) }, modifier = Modifier.size(56.dp)) { Icon(Icons.Filled.ChevronRight, "Next week", Modifier.size(32.dp)) }
            TileSwitcherButton()
        }
        run {
            // Needs me / Done one tap away, and a quick add (to today). Stays put while dragging so nothing jumps.
            Row(Modifier.padding(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Needs me $needsMe", Modifier.clip(RoundedCornerShape(6.dp)).background(if (needsMe > 0) SideCarColors.Crimson else SideCarColors.Panel)
                    .clickable { onList("needsMe") }.padding(horizontal = 14.dp, vertical = 10.dp), fontSize = 15.sp)
                Text("Done", Modifier.clip(RoundedCornerShape(6.dp)).background(SideCarColors.Panel)
                    .clickable { onList("done") }.padding(horizontal = 14.dp, vertical = 10.dp), fontSize = 15.sp)
                Text("All lists", Modifier.clip(RoundedCornerShape(6.dp)).background(SideCarColors.Panel)
                    .clickable { onList("upcoming") }.padding(horizontal = 14.dp, vertical = 10.dp), fontSize = 15.sp)
            }
            Row(Modifier.padding(horizontal = 12.dp, vertical = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                androidx.compose.material3.OutlinedTextField(newTitle, { newTitle = it }, Modifier.weight(1f),
                    placeholder = { Text("Add a to-do for today") }, singleLine = true)
                Box(Modifier.size(56.dp).clip(RoundedCornerShape(6.dp)).background(SideCarColors.Emerald)
                    .clickable { if (newTitle.isNotBlank()) { onAdd(newTitle.trim()); newTitle = "" } }, contentAlignment = Alignment.Center) {
                    Text("+", fontSize = 28.sp)
                }
            }
        }
        Text(if (dragging == null) "Press and hold a task to drag it. Unfinished to-dos roll to the next day at midnight."
             else if (onlySource) "Drop on a day on the right, or here to reorder this day."
             else "Hold over a day to open it, then drop where it belongs.",
            Modifier.padding(horizontal = 16.dp), color = SideCarColors.Muted, fontSize = 13.sp)
        (refused ?: message)?.let { Text(it, Modifier.padding(horizontal = 16.dp), color = SideCarColors.Alert, fontSize = 14.sp) }

        Box(Modifier.weight(1f).onGloballyPositioned { viewport = it.boundsInRoot() }) {
            Column(Modifier.verticalScroll(scroll, enabled = dragging == null).padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(if (dragging != null) 6.dp else 10.dp)) {
                if (week == null) Text("Loading\u2026", color = SideCarColors.Muted)
                // Today first, then overdue, the rest of the week, no day, and the days already past.
                val days = week?.days.orEmpty()
                val ahead = days.filter { !it.isPast }
                val past = days.filter { it.isPast }
                @Composable fun DaySection(day: app.sidecarmonitor.data.WeekDay) {
                    val zone = DropZone(day.date, !day.isPast)
                    Section(day.label, day.shortLabel, zone, hovered, zones, highlight = if (day.isToday) SideCarColors.Emerald else null) {
                        DayTasks(zone, day.tasks, if (day.isPast) "" else "Drop a task here")
                    }
                }
                // Tablet, while dragging: only the day it came from stays on the left (to reorder it); every other
                // day is a target on the right. Hidden inside each call so the held row stays the same element.
                fun shown(key: String) = !onlySource || key == sourceKey
                ahead.firstOrNull { it.isToday }?.let { if (shown(it.date)) DaySection(it) }
                week?.earlier?.takeIf { it.isNotEmpty() }?.let { earlier ->
                    val zone = DropZone("earlier", false)
                    if (shown("earlier")) Section("Earlier (overdue)", null, zone, hovered, zones, highlight = SideCarColors.Crimson) { DayTasks(zone, earlier, "") }
                }
                ahead.filter { !it.isToday }.forEach { if (shown(it.date)) DaySection(it) }
                week?.let { w ->
                    val zone = DropZone("", true)
                    if (shown("")) Section("No day yet", null, zone, hovered, zones, highlight = null) { DayTasks(zone, w.noDay, "Drop here to clear a task's day") }
                }
                if (past.isNotEmpty()) {
                    Text("Earlier this week", Modifier.padding(top = 8.dp), color = SideCarColors.Muted, fontSize = 14.sp)
                    past.forEach { DaySection(it) }
                }
                // While dragging, room below the last day so the folded list can stay scrolled where your finger is.
                Spacer(Modifier.height(if (dragging != null) with(androidx.compose.ui.platform.LocalDensity.current) { viewport.height.toDp() } else 96.dp))
            }

            // The task being dragged floats under your finger.
            dragging?.let { row ->
                val top = pointer.y - viewport.top - touchInRow.y
                // Tablet: it follows the finger sideways too, over the day targets on the right.
                val left = if (detail != null) pointer.x - viewport.left - minOf(touchInRow.x, 200f) else 0f
                Box(Modifier.zIndex(10f).then(if (detail != null) Modifier.width(460.dp) else Modifier.fillMaxWidth()).padding(horizontal = 12.dp)
                    .graphicsLayer { translationY = top; translationX = left; shadowElevation = 24f; alpha = 0.95f }) {
                    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(6.dp)).background(SideCarColors.Cobalt).padding(14.dp),
                        verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Filled.DragIndicator, null, tint = Color.White)
                        Spacer(Modifier.width(8.dp))
                        Text(row.title, fontSize = 17.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
    }

    if (detail != null) {
        Row(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1.1f).zIndex(1f)) { Plan() } // above the right pane, so the dragged card shows over it
            Box(Modifier.weight(1f).fillMaxSize().background(SideCarColors.Panel)) { if (dragging != null) DayTargets() else detail() }
        }
    } else Plan()
}

/** Where the dragged task will land. */
@Composable
private fun DropLine() =
    Box(Modifier.fillMaxWidth().padding(vertical = 2.dp).height(4.dp).clip(RoundedCornerShape(2.dp)).background(SideCarColors.Cobalt))

@Composable
private fun Section(
    title: String,
    subtitle: String?,
    zone: DropZone,
    hovered: DropZone?,
    zones: MutableMap<DropZone, Rect>,
    highlight: Color?,
    content: @Composable () -> Unit,
) {
    val isTarget = hovered == zone
    val borderColor = when {
        isTarget && zone.accepts -> SideCarColors.Ok
        isTarget -> SideCarColors.Alert
        highlight != null -> highlight
        else -> SideCarColors.PanelBorder
    }
    Column(
        Modifier.fillMaxWidth()
            .onGloballyPositioned { zones[zone] = it.boundsInRoot() }
            .clip(RoundedCornerShape(8.dp))
            .background(if (isTarget && zone.accepts) SideCarColors.Panel.copy(alpha = 0.6f) else SideCarColors.Panel)
            .border(if (isTarget) 3.dp else 1.dp, borderColor, RoundedCornerShape(8.dp))
            .padding(10.dp),
    ) {
        Row(verticalAlignment = Alignment.Bottom) {
            Text(title, fontSize = 19.sp, fontWeight = FontWeight.SemiBold, color = highlight ?: Color.White)
            subtitle?.let { Spacer(Modifier.width(8.dp)); Text(it, fontSize = 14.sp, color = SideCarColors.Muted) }
        }
        content()
    }
}

@Composable
private fun TaskLine(
    t: TaskRow,
    dragging: TaskRow?,
    onToggleDone: (TaskRow) -> Unit,
    onOpen: (String) -> Unit,
    onDragStart: (TaskRow, Offset, Offset) -> Unit,
    onDrag: (Offset) -> Unit,
    onDragEnd: () -> Unit,
    onDragCancel: () -> Unit,
    onBounds: (String, Rect) -> Unit,
) {
    var coords by remember { mutableStateOf<androidx.compose.ui.layout.LayoutCoordinates?>(null) }
    // The drag handler below is set up once per task; these always hand it the latest callbacks
    // (otherwise the drop would see the hover target from when the row was first drawn: none).
    val startNow by rememberUpdatedState(onDragStart)
    val dragNow by rememberUpdatedState(onDrag)
    val endNow by rememberUpdatedState(onDragEnd)
    val cancelNow by rememberUpdatedState(onDragCancel)
    val done = t.status == "Done"
    val locked = done // hard deadlines can still be reordered within their day (the kiosk refuses a day change)
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp)
            // Unclipped (not boundsInRoot): a row scrolled out of view still reports where it really is.
            .onGloballyPositioned { coords = it; onBounds(t.id, Rect(it.positionInRoot(), androidx.compose.ui.geometry.Size(it.size.width.toFloat(), it.size.height.toFloat()))) }
            .graphicsLayer { alpha = if (dragging?.id == t.id) 0.3f else 1f }
            .then(if (locked) Modifier else Modifier.pointerInput(t.id) {
                detectDragGesturesAfterLongPress(
                    onDragStart = { touch -> startNow(t, coords?.localToRoot(touch) ?: touch, touch) },
                    onDrag = { change, _ -> change.consume(); coords?.takeIf { it.isAttached }?.let { dragNow(it.localToRoot(change.position)) } },
                    onDragEnd = { endNow() },
                    onDragCancel = { cancelNow() },
                )
            })
            .clickable { onOpen(t.id) },
        verticalAlignment = Alignment.CenterVertically,
    ) {
        IconButton(onClick = { onToggleDone(t) }, Modifier.size(48.dp)) {
            Icon(if (done) Icons.Filled.CheckBox else Icons.Filled.CheckBoxOutlineBlank, if (done) "Reopen" else "Mark done",
                tint = if (done) SideCarColors.Ok else Color.White, modifier = Modifier.size(28.dp))
        }
        Box(Modifier.width(4.dp).height(28.dp).background(when (t.priority) { "High" -> SideCarColors.Crimson; "Medium" -> SideCarColors.Amber; else -> SideCarColors.Steel }))
        Spacer(Modifier.width(10.dp))
        Column(Modifier.weight(1f)) {
            Text(t.title, fontSize = 17.sp, maxLines = 2, overflow = TextOverflow.Ellipsis,
                color = if (done) SideCarColors.Muted else if (t.missedDeadline != null) SideCarColors.Alert else Color.White,
                textDecoration = if (done) TextDecoration.LineThrough else null)
            val note = listOfNotNull(t.missedDeadline?.let { "Missed deadline $it" },
                t.rolledDays.takeIf { it > 0 }?.let { "rolled $it day${if (it == 1) "" else "s"}" }).joinToString(" \u00B7 ")
            if (note.isNotEmpty()) Text(note, fontSize = 12.sp, color = if (t.missedDeadline != null || t.rolledDays >= 7) SideCarColors.Alert else SideCarColors.Muted)
        }
        if (t.hard) Icon(Icons.Filled.Lock, "Hard deadline (reorder only)", tint = SideCarColors.Alert, modifier = Modifier.size(22.dp))
        else if (!done) Icon(Icons.Filled.DragIndicator, "Hold to drag", tint = SideCarColors.Muted, modifier = Modifier.size(22.dp))
    }
}
