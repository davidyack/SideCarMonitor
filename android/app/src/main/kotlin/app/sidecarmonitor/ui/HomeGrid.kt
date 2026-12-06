package app.sidecarmonitor.ui

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.core.animateIntOffsetAsState
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.LayoutCoordinates
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.zIndex
import kotlinx.coroutines.delay
import kotlin.math.roundToInt

/** Settings → Edit home tiles sets this; the home screen opens in edit mode and clears it. */
var homeEditRequested by mutableStateOf(false)

/** The size of the home tile being drawn (null outside the home grid), so [Tile] can let bigger tiles show more. */
val LocalHomeTileSize = compositionLocalOf<TileSize?> { null }

/** Saved home layouts in SharedPreferences "home-layout", one per form factor and orientation. */
object HomeLayoutStore {
    private fun prefs(context: Context) = context.getSharedPreferences("home-layout", Context.MODE_PRIVATE)
    fun load(context: Context, key: String): List<TileSpec>? = HomeLayout.decode(prefs(context).getString(key, null))
    fun save(context: Context, key: String, full: List<TileSpec>) { prefs(context).edit().putString(key, HomeLayout.encode(full)).apply() }
    fun reset(context: Context, key: String) { prefs(context).edit().remove(key).apply() }
}

/** Columns: phone 3; tablet (or anything 600dp+) portrait 4, landscape 6. */
@Composable
fun homeColumns(): Int {
    val c = LocalConfiguration.current
    return when {
        c.screenWidthDp < 600 -> 3
        c.screenWidthDp > c.screenHeightDp -> 6
        else -> 4
    }
}

/** "phone-portrait", "tablet-landscape", …: tablets (smallest width 600dp+) keep one layout per orientation. */
@Composable
fun homeLayoutKey(): String {
    val c = LocalConfiguration.current
    return (if (c.smallestScreenWidthDp >= 600) "tablet" else "phone") +
        (if (c.screenWidthDp > c.screenHeightDp) "-landscape" else "-portrait")
}

/** The home tiles in this device's order with hidden ones left out (for the tile switcher). */
@Composable
fun homeTileOrder(): List<String> {
    val context = LocalContext.current
    val key = homeLayoutKey()
    val columns = homeColumns()
    return remember(key, columns) {
        HomeLayout.merge(HomeLayoutStore.load(context, key), HomeLayout.defaultFor(columns)).filter { !it.hidden }.map { it.id }
    }
}

/**
 * The home tiles in a packed grid ([HomeLayout.pack]) that the user can arrange: long-press a tile to enter edit
 * mode (tiles jiggle), hold and drag to move, the size button cycles 1×1 / 2×1 / 1×2 / 2×2, the eye hides it,
 * hidden tiles wait in a tray below; Done or Back leaves, Reset goes back to this screen size's default.
 * Phone: one scrolling column. Tablet: the rows share the screen height like the kiosk (scrolls only if it must).
 * [tiles] are (tile id, content) pairs; a tile that's off right now is simply left out.
 */
@Composable
fun HomeGrid(tiles: List<Pair<String, @Composable (Modifier) -> Unit>>, banners: @Composable () -> Unit) {
    val context = LocalContext.current
    val haptics = LocalHapticFeedback.current
    val density = LocalDensity.current
    val columns = homeColumns()
    val layoutKey = homeLayoutKey()
    val wide = isWide()
    var full by remember(layoutKey, columns) {
        mutableStateOf(HomeLayout.merge(HomeLayoutStore.load(context, layoutKey), HomeLayout.defaultFor(columns)))
    }
    var editing by remember { mutableStateOf(false) }
    LaunchedEffect(homeEditRequested) { if (homeEditRequested) { editing = true; homeEditRequested = false } }
    BackHandler(enabled = editing) { editing = false }

    val content = tiles.toMap()
    val visible = HomeLayout.visible(full, content.keys)
    val placements = HomeLayout.pack(visible, columns)
    val rows = HomeLayout.rows(placements)
    fun commit(next: List<TileSpec>) { full = next; HomeLayoutStore.save(context, layoutKey, next) }

    // Drag state: the tile being dragged, the finger in grid coordinates, and where in the tile it was grabbed.
    var dragId by remember { mutableStateOf<String?>(null) }
    var pointer by remember { mutableStateOf(Offset.Zero) }
    var grab by remember { mutableStateOf(Offset.Zero) }
    var lastTarget by remember { mutableStateOf<String?>(null) }

    val gap = if (wide) 10.dp else 8.dp
    val scroll = rememberScrollState()
    var viewport by remember { mutableStateOf<LayoutCoordinates?>(null) }
    var gridCoords by remember { mutableStateOf<LayoutCoordinates?>(null) }

    @Composable
    fun grid(width: Dp, cellH: Dp) {
        val cellW = (width - gap * (columns - 1)) / columns
        val stepX = with(density) { (cellW + gap).toPx() }
        val stepY = with(density) { (cellH + gap).toPx() }
        val current = rememberUpdatedState(placements)
        // Cell steps can change mid-drag (tablet rows share the height), so the gesture reads them fresh.
        val steps = rememberUpdatedState(Offset(stepX, stepY))
        val isEditing = rememberUpdatedState(editing)
        // Finger moved: drop the dragged tile onto the tile under the finger (or after the last one).
        fun hover() {
            val id = dragId ?: return
            val col = (pointer.x / steps.value.x).toInt().coerceIn(0, columns - 1)
            val row = (pointer.y / steps.value.y).toInt()
            val p = current.value
            val target = if (pointer.y < 0) null else HomeLayout.at(p, col, row)
            when {
                target == null && row >= HomeLayout.rows(p) && lastTarget != END -> {
                    if (p.lastOrNull()?.id != id) { commit(HomeLayout.moveToEnd(full, id)); haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove) }
                    lastTarget = END
                }
                target == null -> {}
                target.id == id -> lastTarget = null
                target.id != lastTarget -> {
                    commit(HomeLayout.move(full, id, target.id))
                    lastTarget = target.id
                    haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                }
            }
        }
        // Near the top or bottom edge while dragging: scroll the page along.
        LaunchedEffect(dragId != null) {
            if (dragId == null) return@LaunchedEffect
            val edge = with(density) { 72.dp.toPx() }
            while (dragId != null) {
                val vp = viewport; val g = gridCoords
                if (vp != null && g != null && vp.isAttached && g.isAttached) {
                    val y = vp.localPositionOf(g, pointer).y
                    val step = when {
                        y < edge -> -((edge - y) / edge * 24f).coerceAtMost(24f)
                        y > vp.size.height - edge -> ((y - (vp.size.height - edge)) / edge * 24f).coerceAtMost(24f)
                        else -> 0f
                    }
                    if (step != 0f) {
                        val moved = scroll.scrollBy(step)
                        if (moved != 0f) { pointer = pointer.copy(y = pointer.y + moved); hover() }
                    }
                }
                withFrameNanos { }
            }
        }
        // Only runs in edit mode; read in the draw phase so the tiles don't recompose every frame.
        val jiggle = if (editing) rememberInfiniteTransition(label = "jiggle")
            .animateFloat(-1f, 1f, infiniteRepeatable(tween(140), RepeatMode.Reverse), label = "angle") else null
        Box(
            Modifier
                .width(width)
                .height(cellH * rows + gap * (rows - 1).coerceAtLeast(0))
                .onGloballyPositioned { gridCoords = it }
                .pointerInput(columns) {
                    // Watches before the tiles do (Initial pass) so a long press works on top of their clicks: it enters
                    // edit mode and the same press drags. A tap or a scroll is left alone.
                    awaitEachGesture {
                        val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                        val hit = HomeLayout.at(current.value, (down.position.x / steps.value.x).toInt().coerceIn(0, columns - 1), (down.position.y / steps.value.y).toInt())
                            ?: return@awaitEachGesture
                        // Null when the timeout passed with the finger still down and still: a long press.
                        val endedEarly = withTimeoutOrNull(viewConfiguration.longPressTimeoutMillis) {
                            var ended = false
                            while (!ended) {
                                val c = awaitPointerEvent(PointerEventPass.Initial).changes.firstOrNull { it.id == down.id }
                                ended = c == null || !c.pressed || c.isConsumed ||
                                    (c.position - down.position).getDistance() > viewConfiguration.touchSlop
                            }
                            true
                        }
                        if (endedEarly != null) return@awaitEachGesture
                        haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                        if (!isEditing.value) editing = true
                        dragId = hit.id
                        lastTarget = null
                        grab = down.position - Offset(hit.col * steps.value.x, hit.row * steps.value.y)
                        pointer = down.position
                        try { while (true) {
                            val ev = awaitPointerEvent(PointerEventPass.Initial)
                            val c = ev.changes.firstOrNull { it.id == down.id } ?: break
                            ev.changes.forEach { it.consume() }
                            if (!c.pressed) break
                            pointer = c.position
                            hover()
                        } } finally {
                            dragId = null
                            lastTarget = null
                        }
                    }
                },
        ) {
            placements.forEachIndexed { index, p ->
                key(p.id) {
                    val dragging = p.id == dragId
                    val home = IntOffset((p.col * stepX).roundToInt(), (p.row * stepY).roundToInt())
                    val animated by animateIntOffsetAsState(home, spring(stiffness = 600f), label = "tile")
                    val at = if (dragging) IntOffset((pointer.x - grab.x).roundToInt(), (pointer.y - grab.y).roundToInt()) else animated
                    val w = cellW * p.w + gap * (p.w - 1)
                    val h = cellH * p.h + gap * (p.h - 1)
                    val size = visible.first { it.id == p.id }.size
                    // TalkBack can't hold and drag: the same arranging as custom actions (swipe up/down on the tile).
                    val label = switchTiles.firstOrNull { it.id == p.id }?.label ?: p.id
                    val a11yActions = buildList {
                        placements.getOrNull(index - 1)?.let { before -> add(CustomAccessibilityAction("Move $label earlier") {
                            commit(HomeLayout.move(full, p.id, before.id)); true }) }
                        placements.getOrNull(index + 1)?.let { after -> add(CustomAccessibilityAction("Move $label later") {
                            commit(HomeLayout.move(full, p.id, after.id)); true }) }
                        add(CustomAccessibilityAction("Resize $label (now ${size.label})") {
                            commit(HomeLayout.update(full, p.id) { it.copy(size = it.size.next()) }); true })
                        add(CustomAccessibilityAction("Hide $label") { commit(HomeLayout.update(full, p.id) { it.copy(hidden = true) }); true })
                        if (!editing) add(CustomAccessibilityAction("Edit tiles") { editing = true; true })
                    }
                    Box(
                        Modifier
                            .offset { at }
                            .size(w, h)
                            .zIndex(if (dragging) 1f else 0f)
                            .graphicsLayer {
                                if (dragging) { scaleX = 1.05f; scaleY = 1.05f }
                                else if (jiggle != null) rotationZ = jiggle.value * (if (index % 2 == 0) 0.8f else -0.8f)
                            }
                            .then(if (dragging) Modifier.shadow(12.dp) else Modifier),
                    ) {
                        CompositionLocalProvider(LocalHomeTileSize provides size) {
                            content[p.id]?.invoke(Modifier.fillMaxSize().semantics { customActions = a11yActions })
                        }
                        if (editing) {
                            // Covers the tile so a tap doesn't open its page while arranging.
                            Box(Modifier.fillMaxSize().border(2.dp, Color.White.copy(alpha = 0.8f))
                                .clickable(remember { MutableInteractionSource() }, indication = null) {}
                                .semantics { contentDescription = "$label tile, size ${size.label}"; customActions = a11yActions })
                            EditButton(Modifier.align(Alignment.BottomStart), "Size ${size.label}, tap to change", onClick = {
                                commit(HomeLayout.update(full, p.id) { it.copy(size = it.size.next()) })
                                haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                            }) { Text(size.label, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = Color.White) }
                            EditButton(Modifier.align(Alignment.TopEnd), "Hide tile", onClick = {
                                commit(HomeLayout.update(full, p.id) { it.copy(hidden = true) })
                            }) { Icon(Icons.Filled.VisibilityOff, null, Modifier.size(22.dp), tint = Color.White) }
                        }
                    }
                }
            }
        }
    }

    @Composable
    fun editBar() {
        var confirmReset by remember { mutableStateOf(false) }
        LaunchedEffect(confirmReset) { if (confirmReset) { delay(3000); confirmReset = false } }
        Row(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(8.dp), verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Column(Modifier.weight(1f).padding(start = 4.dp)) {
                Text("Edit tiles", fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
                Text("Hold and drag to move", fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            Text(if (confirmReset) "Tap again to reset" else "Reset to default",
                Modifier.heightIn(min = 48.dp).background(if (confirmReset) SideCarColors.Crimson else SideCarColors.Steel)
                    .clickable {
                        if (!confirmReset) confirmReset = true
                        else { confirmReset = false; HomeLayoutStore.reset(context, layoutKey); full = HomeLayout.defaultFor(columns) }
                    }.padding(horizontal = 14.dp, vertical = 14.dp), fontSize = 14.sp)
            Text("Done", Modifier.heightIn(min = 48.dp).background(SideCarColors.Cobalt).clickable { editing = false }
                .padding(horizontal = 20.dp, vertical = 14.dp), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
    }

    @OptIn(ExperimentalLayoutApi::class)
    @Composable
    fun hiddenTray() {
        val hidden = full.filter { it.hidden && it.id in content.keys }
        Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Hidden tiles", fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
            if (hidden.isEmpty()) Text("Tap the eye on a tile to hide it.", fontSize = 13.sp, color = SideCarColors.Muted)
            else FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                hidden.forEach { t ->
                    val info = switchTiles.firstOrNull { it.id == t.id }
                    Row(Modifier.heightIn(min = 48.dp).clip(RoundedCornerShape(4.dp)).background(info?.color ?: SideCarColors.Steel)
                        .clickable { commit(HomeLayout.update(full, t.id) { it.copy(hidden = false) }) }
                        .padding(horizontal = 12.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (info?.icon != null) Icon(info.icon, null, Modifier.size(20.dp), tint = Color.White)
                        Text(info?.label ?: t.id, fontSize = 15.sp, color = Color.White)
                        Icon(Icons.Filled.Add, "Show", Modifier.size(20.dp), tint = Color.White)
                    }
                }
            }
        }
    }

    if (wide) {
        // Tablet: like the kiosk, the rows share the screen height (at least 110dp each; scrolls only past that).
        Column(Modifier.fillMaxSize().padding(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (editing) editBar()
            else Column(Modifier.heightIn(max = 360.dp).verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(8.dp)) { banners() }
            BoxWithConstraints(Modifier.weight(1f).fillMaxWidth().onGloballyPositioned { viewport = it }) {
                val fit = if (rows == 0) maxHeight else (maxHeight - gap * (rows - 1)) / rows
                val cellH = if (fit < 110.dp) 110.dp else fit
                val width = maxWidth
                Box(Modifier.fillMaxSize().verticalScroll(scroll)) { grid(width, cellH) }
            }
            if (editing) hiddenTray()
        }
        return
    }

    // Phone: one scrolling column; square-ish cells.
    Column(Modifier.fillMaxSize().onGloballyPositioned { viewport = it }.verticalScroll(scroll).padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (editing) editBar() else banners()
        BoxWithConstraints(Modifier.fillMaxWidth()) {
            val cellW = (maxWidth - gap * (columns - 1)) / columns
            val cellH = cellW.coerceIn(96.dp, 140.dp)
            grid(maxWidth, cellH)
        }
        if (editing) { hiddenTray(); Spacer(Modifier.height(96.dp)) }
    }
}

private const val END = "\u0000end"

/** A round dark badge on a tile corner in edit mode, with a 48dp touch target. */
@Composable
private fun EditButton(modifier: Modifier, description: String, onClick: () -> Unit, icon: @Composable () -> Unit) {
    Box(modifier.size(48.dp).clickable(onClick = onClick).semantics { contentDescription = description }, contentAlignment = Alignment.Center) {
        Box(Modifier.size(36.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.6f)), contentAlignment = Alignment.Center) { icon() }
    }
}
