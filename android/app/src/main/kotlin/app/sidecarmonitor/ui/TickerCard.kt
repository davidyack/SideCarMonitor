package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withLink
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.OfflineCache
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.jsonPrimitive

/**
 * Tap-a-ticker on the phone: [TickerLinks] finds tickers; [appendTickers] / [TickerText] draw them as tappable links
 * (LinkAnnotation.Clickable) and [TickerSheet] is the card (name, price and day change, description, sector · market
 * cap · P/E · yield, 52-week range, next earnings, "You hold it") with Open in Stocks, Scenarios and Ask.
 * MainActivity provides [LocalTickers] (the kiosk's /api/stocks/symbols through the read cache, and what a tap does).
 */
/** Where Open in Stocks / Scenarios lands: the symbol in its portfolio (null = the first), optionally a drill-down. A blank
 * [symbol] opens no holding: just [tab] ("insights" / "discover" / "retirement") and/or the drill-down (Workstream's Open in SideCar). */
data class StocksFocus(val symbol: String, val portfolioId: String?, val drill: String? = null, val tab: String? = null)

class TickerHost(val known: Set<String>, val open: (String) -> Unit)

val LocalTickers = compositionLocalOf<TickerHost?> { null }

private val TickerBlue = Color(0xFF8AB4FF)
private val tickerLink = TextLinkStyles(SpanStyle(color = TickerBlue, textDecoration = TextDecoration.Underline))

/** Appends [text] with tickers as tappable links (plain text when [host] is null). */
fun AnnotatedString.Builder.appendTickers(text: String, host: TickerHost?) {
    if (host == null) { append(text); return }
    var at = 0
    for (s in TickerLinks.find(text, host.known)) {
        if (s.start > at) append(text.substring(at, s.start))
        val sym = s.symbol
        withLink(LinkAnnotation.Clickable("ticker:$sym", tickerLink) { host.open(sym) }) { append(text.substring(s.start, s.start + s.length)) }
        at = s.start + s.length
    }
    if (at < text.length) append(text.substring(at))
}

/** A Text whose tickers are tappable. */
@Composable
fun TickerText(
    text: String, modifier: Modifier = Modifier, color: Color = Color.Unspecified, fontSize: TextUnit = TextUnit.Unspecified,
    fontWeight: FontWeight? = null, lineHeight: TextUnit = TextUnit.Unspecified, maxLines: Int = Int.MAX_VALUE, style: TextStyle = TextStyle.Default,
) {
    val host = LocalTickers.current
    val annotated = remember(text, host) { buildAnnotatedString { appendTickers(text, host) } }
    Text(annotated, modifier, color = color, fontSize = fontSize, fontWeight = fontWeight, lineHeight = lineHeight, maxLines = maxLines,
        overflow = if (maxLines == Int.MAX_VALUE) TextOverflow.Clip else TextOverflow.Ellipsis, style = style)
}

private fun JsonObject.s(k: String) = (this[k] as? JsonPrimitive)?.takeIf { it.isString }?.content?.takeIf { it.isNotBlank() }
private fun JsonObject.d(k: String) = (this[k] as? JsonPrimitive)?.doubleOrNull
private fun JsonObject.b(k: String) = (this[k] as? JsonPrimitive)?.booleanOrNull == true

/** The ticker card as a bottom sheet. Loads /api/stocks/brief/{symbol} (read cache: offline shows the saved card). */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TickerSheet(
    symbol: String, kiosk: app.sidecarmonitor.data.SideCarClient?, onDismiss: () -> Unit,
    onOpenStocks: (String, String?) -> Unit, onScenarios: (String, String) -> Unit, onAsk: (String) -> Unit,
    onFullPage: (String) -> Unit = {},
) {
    var brief by remember(symbol) { mutableStateOf<JsonObject?>(null) }
    var error by remember(symbol) { mutableStateOf<String?>(null) }
    var loading by remember(symbol) { mutableStateOf(true) }
    val stale by OfflineCache.staleSince.collectAsState()
    LaunchedEffect(symbol) {
        loading = true
        val k = kiosk
        if (k == null) { error = "Not paired"; loading = false; return@LaunchedEffect }
        val (o, why) = k.stockBrief(symbol)
        brief = o; error = why; loading = false
    }
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = SideCarColors.Background, contentColor = Color.White) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).navigationBarsPadding(),
            verticalArrangement = Arrangement.spacedBy(10.dp)) {
            val b = brief
            if (loading) {
                Text(symbol, fontSize = 22.sp, fontWeight = FontWeight.SemiBold)
                CircularProgressIndicator(Modifier.size(28.dp), strokeWidth = 3.dp)
                Spacer(Modifier.height(24.dp))
                return@Column
            }
            if (b == null || b["ok"]?.jsonPrimitive?.booleanOrNull != true) {
                Text(symbol, fontSize = 22.sp, fontWeight = FontWeight.SemiBold)
                Text(error ?: b?.s("error") ?: "Not found: $symbol.", color = SideCarColors.Muted, fontSize = 16.sp)
                Spacer(Modifier.height(24.dp))
                return@Column
            }
            val name = b.s("name") ?: symbol
            Text(buildAnnotatedString {
                withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append(symbol) }
                if (!name.equals(symbol, ignoreCase = true)) append("  $name")
            }, fontSize = 22.sp)
            b.d("price")?.let { p ->
                val chg = b.d("change"); val pct = b.d("changePct")
                val dir = pct ?: chg ?: 0.0
                Text(buildAnnotatedString {
                    withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append(if (p < 1) "$%.4f".format(p) else "$%,.2f".format(p)) }
                    if (chg != null || pct != null) withStyle(SpanStyle(color = if (dir > 0) SideCarColors.Ok else if (dir < 0) SideCarColors.Alert else SideCarColors.Muted, fontSize = 18.sp)) {
                        append("   ${if (dir > 0) "▲" else if (dir < 0) "▼" else ""} ")
                        if (chg != null) append("%+,.2f".format(chg))
                        if (pct != null) append(" (%+.2f%%)".format(pct))
                    }
                }, fontSize = 26.sp)
            }
            val type = when (b.s("type")) { "etf" -> "ETF"; "fund" -> "Fund"; "index" -> "Index"; else -> "Stock" }
            val market = when (b.s("market")) { "open" -> "Market open"; "premarket" -> "Pre-market"; "postmarket" -> "After hours"; "closed" -> "Market closed"; else -> null }
            Text(listOfNotNull(type, b.s("exchange"), market, if (stale != null) "saved card (kiosk out of reach)" else null).joinToString(" · "),
                color = if (stale != null) SideCarColors.Amber else SideCarColors.Muted, fontSize = 14.sp)
            // The SideCar Rating and why (a kiosk with Discover).
            if (b.s("rating") != null || b.s("ratingWhy") != null) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("SideCar Rating", color = SideCarColors.Muted, fontSize = 14.sp)
                    RatingChip(b.s("rating"))
                }
                b.s("ratingWhy")?.let { Text(it, fontSize = 14.sp, lineHeight = 19.sp, color = SideCarColors.Muted) }
            }
            b.s("description")?.let { Text(it, fontSize = 15.sp, lineHeight = 21.sp) }
            val facts = listOfNotNull(
                b.s("sector")?.let { sec -> b.s("theme")?.takeIf { it != sec }?.let { "$sec ($it)" } ?: sec },
                b.s("marketCapText")?.let { "$it market cap" },
                b.d("pe")?.let { "P/E %.1f".format(it) },
                b.d("dividendYield")?.let { "Yield %.2f%%".format(it) })
            if (facts.isNotEmpty()) Text(facts.joinToString(" · "), color = SideCarColors.Muted, fontSize = 14.sp)
            val lo = b.d("week52Low"); val hi = b.d("week52High")
            if (lo != null && hi != null && hi > lo) {
                val pos = (b.d("rangePos") ?: 0.5).coerceIn(0.0, 1.0).toFloat()
                Text("52-week range", color = SideCarColors.Muted, fontSize = 13.sp)
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text("$%,.2f".format(lo), color = SideCarColors.Muted, fontSize = 13.sp)
                    Box(Modifier.weight(1f).height(12.dp), contentAlignment = Alignment.CenterStart) {
                        Box(Modifier.fillMaxWidth().height(4.dp).clip(RoundedCornerShape(2.dp)).background(SideCarColors.PanelBorder))
                        Row(Modifier.fillMaxWidth()) {
                            if (pos > 0.001f) Spacer(Modifier.weight(pos))
                            Box(Modifier.width(4.dp).height(12.dp).clip(RoundedCornerShape(2.dp)).background(TickerBlue))
                            if (pos < 0.999f) Spacer(Modifier.weight(1f - pos))
                        }
                    }
                    Text("$%,.2f".format(hi), color = SideCarColors.Muted, fontSize = 13.sp)
                }
            }
            val dates = listOfNotNull(b.s("nextEarnings")?.let { "Next earnings ${shortDate(it, true)}" }, b.s("nextExDate")?.let { "Ex-dividend ${shortDate(it, false)}" })
            if (dates.isNotEmpty()) Text(dates.joinToString(" · "), color = SideCarColors.Muted, fontSize = 14.sp)
            val held = b["held"] as? JsonObject
            val pid = held?.s("portfolioId")
            if (held != null) {
                val parts = listOfNotNull(
                    held.d("shares")?.let { sh -> "${trimNum(sh)} shares" + (held.d("inAccounts")?.takeIf { it > 1 }?.let { " in ${it.toInt()} accounts" } ?: "") },
                    held.d("weightPct")?.let { "%.1f%% of everything".format(it) },
                    held.d("gainPct")?.let { "%+.1f%% gain".format(it) })
                Text(buildAnnotatedString {
                    withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append("You hold it: ") }
                    append(parts.joinToString(" · "))
                    if (held.b("monitored")) withStyle(SpanStyle(color = TickerBlue)) { append(" · ◉ monitored") }
                }, fontSize = 15.sp)
            }
            b.s("problem")?.let { Text(it, color = SideCarColors.Amber, fontSize = 13.sp) }
            // Buttons wrap to a second row on a narrow phone rather than scrolling sideways.
            val buttons = buildList<Pair<String, () -> Unit>> {
                add("Open in Stocks" to { onDismiss(); onOpenStocks(symbol, pid) })
                b.s("discoverPath")?.let { path -> add("Full page" to { onDismiss(); onFullPage(path) }) }
                if (pid != null && b.b("canScenarios")) add("Scenarios" to { onDismiss(); onScenarios(symbol, pid) })
                add("Ask" to { onDismiss(); onAsk("Tell me about $symbol") })
            }
            buttons.chunked(2).forEach { row ->
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    row.forEachIndexed { i, (label, click) ->
                        Button(click, Modifier.weight(1f).heightIn(min = 52.dp), shape = RoundedCornerShape(10.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = if (i == 0 && label == "Open in Stocks") SideCarColors.Cobalt else SideCarColors.Steel, contentColor = Color.White)) {
                            Text(label, fontSize = 16.sp)
                        }
                    }
                    if (row.size == 1) Spacer(Modifier.weight(1f))
                }
            }
            Spacer(Modifier.height(16.dp))
        }
    }
}

private fun trimNum(v: Double): String = if (v == Math.floor(v)) "%,.0f".format(v) else "%,.4f".format(v).trimEnd('0').trimEnd('.')

private fun shortDate(iso: String, weekday: Boolean): String = runCatching {
    val d = java.time.LocalDate.parse(iso.take(10))
    d.format(java.time.format.DateTimeFormatter.ofPattern(if (weekday) "EEE MMM d" else "MMM d", java.util.Locale.US))
}.getOrDefault(iso)
