package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.ArrowDropDown
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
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

/**
 * The Fluent look (Windows 11 dark) shared by every page except the home tiles, the same tokens as the desk app's
 * Fluent styles: layered dark surfaces, one accent, four text sizes, three button kinds (primary for the page's one
 * main action, secondary, quiet), 44 dp touch targets.
 */
object Fluent {
    val Page = Color(0xFF1C1C1C)
    val Card = Color(0xFF262626)
    val Raised = Color(0xFF303030)
    val Stroke = Color(0x14FFFFFF)
    val StrokeStrong = Color(0x1FFFFFFF)
    val Subtle = Color(0x0FFFFFFF)
    val Selected = Color(0xFF3A3A3A)
    val Text = Color(0xFFF5F5F5)
    val Text2 = Color(0xFFC8C8C8)
    val Caption = Color(0xFFBDBDBD)
    val Disabled = Color(0xFF8A8A8A)
    val Accent = Color(0xFF60CDFF)
    val OnAccent = Color(0xFF00131F)
    val AccentSoft = Color(0x2160CDFF)
    val Good = Color(0xFF6CCB5F)
    val GoodSoft = Color(0x246CCB5F)
    val Caution = Color(0xFFFCE100)
    val Critical = Color(0xFFFF99A4)

    val CardShape = RoundedCornerShape(12.dp)
    val ButtonShape = RoundedCornerShape(8.dp)
}

/** A card: the one surface style. */
@Composable
fun FCard(modifier: Modifier = Modifier, content: @Composable () -> Unit) =
    Box(modifier.clip(Fluent.CardShape).background(Fluent.Card).border(1.dp, Fluent.Stroke, Fluent.CardShape)) { content() }

/** Small all-caps label over a headline ("TODAY'S BRIEFING · READY"). */
@Composable
fun Eyebrow(text: String, color: Color = Fluent.Accent) =
    Text(text.uppercase(), color = color, fontSize = 12.sp, lineHeight = 16.sp, fontWeight = FontWeight.SemiBold, letterSpacing = 0.5.sp)

@Composable
fun PrimaryButton(text: String, modifier: Modifier = Modifier, enabled: Boolean = true, onClick: () -> Unit) =
    Box(modifier.heightIn(min = 44.dp).clip(Fluent.ButtonShape).background(if (enabled) Fluent.Accent else Fluent.Subtle)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 18.dp), contentAlignment = Alignment.Center) {
        Text(text, color = if (enabled) Fluent.OnAccent else Fluent.Disabled, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }

@Composable
fun SecondaryButton(text: String, modifier: Modifier = Modifier, enabled: Boolean = true, onClick: () -> Unit) =
    Box(modifier.heightIn(min = 44.dp).clip(Fluent.ButtonShape).background(Fluent.Subtle).border(1.dp, Fluent.StrokeStrong, Fluent.ButtonShape)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 16.dp), contentAlignment = Alignment.Center) {
        Text(text, color = if (enabled) Fluent.Text else Fluent.Disabled, fontSize = 15.sp, maxLines = 1)
    }

@Composable
fun QuietButton(text: String, modifier: Modifier = Modifier, color: Color = Fluent.Text, onClick: () -> Unit) =
    Box(modifier.heightIn(min = 44.dp).clip(Fluent.ButtonShape).clickable(onClick = onClick).padding(horizontal = 12.dp), contentAlignment = Alignment.Center) {
        Text(text, color = color, fontSize = 15.sp, maxLines = 1)
    }

/** A 44 dp icon button (header actions, the ⋯ menu). */
@Composable
fun FIconButton(icon: ImageVector, label: String, tint: Color = Fluent.Text, enabled: Boolean = true, onClick: () -> Unit) =
    Box(Modifier.size(44.dp).clip(CircleShape).clickable(enabled = enabled, onClick = onClick), contentAlignment = Alignment.Center) {
        Icon(icon, label, tint = if (enabled) tint else Fluent.Disabled)
    }

/** Page header: back, title, actions on the right, and "Kiosk offline · updated 3 hours ago" under it when offline. */
@Composable
fun FluentHeader(title: String, onBack: () -> Unit, actions: @Composable RowScope.() -> Unit = {}) {
    val savedAt by app.sidecarmonitor.data.OfflineCache.staleSince.collectAsState()
    Column(Modifier.fillMaxWidth().padding(start = 4.dp, end = 8.dp, top = 4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            FIconButton(Icons.AutoMirrored.Filled.ArrowBack, "Back", onClick = onBack)
            Text(title, Modifier.weight(1f).padding(start = 4.dp), color = Fluent.Text, fontSize = 22.sp, fontWeight = FontWeight.SemiBold,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
            actions()
            TileSwitcherButton()
        }
        savedAt?.let { at ->
            Row(Modifier.padding(start = 48.dp, bottom = 2.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Box(Modifier.size(7.dp).clip(CircleShape).background(Fluent.Caution))
                Text("Kiosk offline · updated ${ageText(System.currentTimeMillis() - at)}", color = Color(0xFFD6D6D6), fontSize = 13.sp)
            }
        }
    }
}

/** "3 hours ago", "12 min ago", "5 days ago". */
fun ageText(ms: Long): String {
    val minutes = (ms / 60_000).coerceAtLeast(1)
    return when {
        minutes < 60 -> "$minutes min ago"
        minutes < 96 * 60 -> "${minutes / 60} ${if (minutes / 60 == 1L) "hour" else "hours"} ago"
        else -> "${minutes / 1440} days ago"
    }
}

/** Segmented tabs: up to [visible] shown, the rest under "More". Counts in grey. 44 dp tall. */
@Composable
fun Segmented(tabs: List<Pair<String, String>>, selected: String, visible: Int = tabs.size, onSelect: (String) -> Unit) {
    val shown = if (tabs.size <= visible) tabs else tabs.take(visible - 1).let { first ->
        // Keep the selected tab visible even when it lives under More.
        if (tabs.indexOfFirst { it.first == selected } >= visible - 1) first.dropLast(1) + tabs.first { it.first == selected } else first
    }
    val more = tabs.filter { t -> shown.none { it.first == t.first } }
    var open by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Fluent.Subtle).border(1.dp, Fluent.Stroke, RoundedCornerShape(10.dp)).padding(3.dp),
        horizontalArrangement = Arrangement.spacedBy(2.dp)) {
        shown.forEach { (key, label) -> SegmentItem(label, key == selected) { onSelect(key) } }
        if (more.isNotEmpty()) Box(Modifier.weight(1f)) {
            Row(Modifier.fillMaxWidth().height(40.dp).clip(RoundedCornerShape(8.dp)).clickable { open = true },
                horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
                Text("More", color = Color(0xFFD6D6D6), fontSize = 15.sp)
                Icon(Icons.Filled.ArrowDropDown, null, tint = Color(0xFFD6D6D6))
            }
            DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
                more.forEach { (key, label) -> DropdownMenuItem(text = { Text(label, fontSize = 16.sp) }, onClick = { open = false; onSelect(key) }) }
            }
        }
    }
}

@Composable
private fun RowScope.SegmentItem(label: String, selected: Boolean, onClick: () -> Unit) {
    val count = label.substringAfterLast(' ', "").takeIf { it.toIntOrNull() != null }
    val name = if (count != null) label.substringBeforeLast(' ') else label
    Row(Modifier.weight(1f).height(40.dp).clip(RoundedCornerShape(8.dp)).background(if (selected) Fluent.Selected else Color.Transparent).clickable(onClick = onClick),
        horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
        Text(name, color = if (selected) Color.White else Color(0xFFD6D6D6), fontSize = 15.sp, fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal, maxLines = 1)
        if (count != null) Text(" $count", color = if (selected) Fluent.Text2 else Color(0xFFA8A8A8), fontSize = 15.sp, maxLines = 1)
    }
}

/** A small rounded tag (reason a post matters, Promoted, Saved…). */
@Composable
fun FTag(text: String, fg: Color = Color(0xFFE0E0E0), bg: Color = Color(0x14FFFFFF)) =
    Text(text, Modifier.clip(RoundedCornerShape(12.dp)).background(bg).padding(horizontal = 10.dp, vertical = 3.dp), color = fg, fontSize = 13.sp,
        fontWeight = FontWeight.Medium, maxLines = 1)

/** Initials in a circle, coloured from the name so each person keeps their colour. */
@Composable
fun Avatar(name: String, size: Int = 22) {
    val palette = listOf(Color(0xFF0A4A6E) to Color(0xFF99EBFF), Color(0xFF3B2A5C) to Color(0xFFD7C2FF), Color(0xFF14502E) to Color(0xFFA6F0BE),
        Color(0xFF4A3B1F) to Color(0xFFFFD98A), Color(0xFF4A1F2A) to Color(0xFFFFB3BB))
    val (bg, fg) = palette[(name.hashCode() and 0x7fffffff) % palette.size]
    val initials = name.split(' ', '@').filter { it.isNotBlank() }.take(2).joinToString("") { it.first().uppercase() }
    Box(Modifier.size(size.dp).clip(CircleShape).background(bg), contentAlignment = Alignment.Center) {
        Text(initials, color = fg, fontSize = (size * 0.45).sp, fontWeight = FontWeight.SemiBold)
    }
}

/** Space so the last card scrolls clear of the docked player. */
@Composable
fun PlayerClearance() = Box(Modifier.width(1.dp).height(112.dp))
