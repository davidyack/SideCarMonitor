package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Apps
import androidx.compose.material.icons.filled.CalendarMonth
import androidx.compose.material.icons.filled.Checklist
import androidx.compose.material.icons.filled.DirectionsCar
import androidx.compose.material.icons.filled.EditNote
import androidx.compose.material.icons.filled.Email
import androidx.compose.material.icons.filled.GridView
import androidx.compose.material.icons.filled.Groups
import androidx.compose.material.icons.filled.History
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.Inbox
import androidx.compose.material.icons.automirrored.filled.ShowChart
import androidx.compose.material.icons.filled.Lightbulb
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Thermostat
import androidx.compose.material.icons.filled.Videocam
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/**
 * Tile switcher: a grid button in the page headers opens a bottom sheet with every home tile (the same icons and
 * colours), the 3 most recent pages first; a tap goes straight there. MainActivity provides [LocalTileSwitcher];
 * where it isn't provided (e.g. the share screen) the button doesn't show.
 */
val LocalTileSwitcher = staticCompositionLocalOf<(() -> Unit)?> { null }

/**
 * Home tiles that are off right now (Workstream, Stocks, Mail or Ideas turned off or unavailable on the kiosk), as the
 * home screen last found them, so the switcher lists what the home grid shows. Unknown (not loaded yet) counts as on.
 */
internal var offHomeTiles by mutableStateOf<Set<String>>(emptySet())

/** The header button; nothing when no switcher is provided. [beforeOpen] runs first (e.g. the note editor saves). */
@Composable
fun TileSwitcherButton(beforeOpen: () -> Unit = {}) {
    val open = LocalTileSwitcher.current ?: return
    IconButton(onClick = { beforeOpen(); open() }, modifier = Modifier.size(56.dp)) { Icon(Icons.Filled.GridView, "Switch tiles") }
}

/** A page in the switcher; [id] is its home tile id (`HomeLayout`), null for Home itself. */
internal data class SwitchTile(val screen: Screen, val label: String, val icon: ImageVector?, val color: Color, val id: String? = null)

// Home first; the tiles are shown in the order the user arranged them on this device (hidden ones left out).
internal val switchTiles = listOf(
    SwitchTile(Screen.Home, "Home", Icons.Filled.Apps, SideCarColors.Steel),
    SwitchTile(Screen.Day, "Day", Icons.Filled.CalendarMonth, SideCarColors.Panel, "clock"),
    SwitchTile(Screen.Weather, "Weather", Icons.Filled.Thermostat, SideCarColors.Amber, "weather"),
    SwitchTile(Screen.Cameras, "Cameras", Icons.Filled.Videocam, SideCarColors.Cobalt, "cameras"),
    SwitchTile(Screen.House, "House", Icons.Filled.Home, SideCarColors.Teal, "house"),
    SwitchTile(Screen.Activity, "Activity", Icons.Filled.Notifications, SideCarColors.Crimson, "activity"),
    SwitchTile(Screen.X, "X", null, Color(0xFF2F3640), "x"),
    SwitchTile(Screen.Car, "Car", Icons.Filled.DirectionsCar, Color(0xFF1B5E20), "car"),
    SwitchTile(Screen.Week, "To-do", Icons.Filled.Checklist, SideCarColors.Emerald, "todo"),
    SwitchTile(Screen.LinkedIn, "LinkedIn", Icons.Filled.Groups, Color(0xFF0A66C2), "linkedin"),
    SwitchTile(Screen.Stocks, "Stocks", Icons.AutoMirrored.Filled.ShowChart, SideCarColors.Emerald, "stocks"),
    SwitchTile(Screen.Mail, "Mail", Icons.Filled.Email, SideCarColors.Cobalt, "mail"),
    SwitchTile(Screen.Ideas, "Ideas", Icons.Filled.Lightbulb, SideCarColors.Mauve, "ideas"),
    SwitchTile(Screen.WorkStream, "Workstream", Icons.Filled.Inbox, SideCarColors.Crimson, "workstream"),
    SwitchTile(Screen.Notes, "Notes", Icons.Filled.EditNote, Color(0xFF6A00FF), "notes"),
    SwitchTile(Screen.Settings, "Settings", Icons.Filled.Settings, SideCarColors.Steel, "settings"),
)

/** The page a screen belongs to in the switcher (the to-do lists live under To-do). */
fun switcherPage(screen: Screen): Screen = if (screen == Screen.Tasks) Screen.Week else screen

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TileSwitcherSheet(current: Screen, recent: List<Screen>, off: Set<String> = offHomeTiles, onDismiss: () -> Unit, onPick: (Screen) -> Unit) {
    val here = switcherPage(current)
    // The user's home order for this screen size, hidden tiles and tiles that are off right now ([off]) left out.
    val order = homeTileOrder().filter { it !in off }
    val shown = switchTiles.filter { it.id in order }.map { it.screen }.toSet()
    val recents = recent.map(::switcherPage).filter { it != here && it in shown }.distinct().take(3)
    val inOrder = switchTiles.filter { it.id == null } + order.mapNotNull { id -> switchTiles.firstOrNull { it.id == id } }
    val ordered = recents.mapNotNull { r -> switchTiles.firstOrNull { it.screen == r } } +
        inOrder.filter { it.screen !in recents }
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = SideCarColors.Background, contentColor = Color.White) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp).navigationBarsPadding(),
            verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Go to", fontSize = 18.sp, modifier = Modifier.padding(start = 4.dp, bottom = 4.dp))
            ordered.chunked(4).forEachIndexed { row, tiles ->
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    tiles.forEachIndexed { col, t ->
                        val isRecent = row * 4 + col < recents.size
                        SwitchTileView(t, isCurrent = t.screen == here, isRecent = isRecent, Modifier.weight(1f)) { onPick(t.screen) }
                    }
                    repeat(4 - tiles.size) { Spacer(Modifier.weight(1f)) }
                }
            }
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
private fun SwitchTileView(t: SwitchTile, isCurrent: Boolean, isRecent: Boolean, modifier: Modifier, onClick: () -> Unit) {
    val shape = RoundedCornerShape(4.dp)
    Box(modifier.height(88.dp).clip(shape).background(t.color)
        .then(if (isCurrent) Modifier.border(3.dp, Color.White, shape) else Modifier)
        .clickable(onClick = onClick).padding(10.dp)) {
        if (t.icon != null) Icon(t.icon, null, Modifier.size(28.dp).align(Alignment.TopStart))
        else Text("𝕏", fontSize = 24.sp, modifier = Modifier.align(Alignment.TopStart))
        if (isRecent) Icon(Icons.Filled.History, "Recent", Modifier.size(16.dp).align(Alignment.TopEnd), tint = Color.White.copy(alpha = 0.8f))
        Text(t.label, Modifier.align(Alignment.BottomStart), fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}
