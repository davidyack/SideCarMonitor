package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.StDiscover
import app.sidecarmonitor.data.StDiscoverItem
import app.sidecarmonitor.data.StSecurity
import app.sidecarmonitor.data.StockFormat
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

// Stocks > Discover on the phone and tablet: look up any stock (the Add holding lookup) and open its Discover page
// (/api/stocks/discover/SYM, drawn by DrillScreen), plus Worth a look (the kiosk's AI picks and the pitches' runners-up),
// your watchlist and recently viewed, each with the SideCar Rating and how it fits you. Reads go through the read cache;
// Refresh ideas is live only (never the outbox).

/** A ticker typed on its own (the keyboard's search action opens it without picking a result). */
private val PLAUSIBLE_TICKER = Regex("^[A-Za-z][A-Za-z0-9]{0,5}([.\\-][A-Za-z])?$")

/** The path of a symbol's Discover page. */
internal fun discoverPath(symbol: String): String = "/api/stocks/discover/" + java.net.URLEncoder.encode(symbol, "UTF-8").replace("+", "%20")

/** The SideCar Rating as a chip: green for Buy / Strong Buy, red for Sell / Strong Sell, neutral otherwise; "Not rated yet" when null. */
@Composable
internal fun RatingChip(rating: String?, modifier: Modifier = Modifier, small: Boolean = false) {
    val r = rating?.takeIf { it.isNotBlank() }
    val tone = when (r) {
        "Strong Buy", "Buy" -> SideCarColors.Ok
        "Strong Sell", "Sell" -> SideCarColors.Alert
        else -> null
    }
    Text(when (r) { null, "Not rated" -> "Not rated yet"; else -> r },
        modifier.background(tone?.copy(alpha = 0.22f) ?: SideCarColors.PanelBorder)
            .padding(horizontal = if (small) 6.dp else 10.dp, vertical = if (small) 2.dp else 5.dp),
        fontSize = if (small) 11.sp else 13.sp, fontWeight = FontWeight.SemiBold, color = tone ?: if (r == null || r == "Not rated") SideCarColors.Muted else Color.White,
        maxLines = 1)
}

@Composable
fun DiscoverTab(vm: AppViewModel, onOpen: (String) -> Unit) {
    var info by remember { mutableStateOf<StDiscover?>(null) }
    var reload by remember { mutableStateOf(0) }
    var note by remember { mutableStateOf<String?>(null) }
    var refreshing by remember { mutableStateOf(false) }
    var query by rememberSaveable { mutableStateOf("") }
    var results by remember { mutableStateOf<List<StSecurity>>(emptyList()) }
    var lookupNote by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()
    val keyboard = LocalSoftwareKeyboardController.current

    LaunchedEffect(reload) {
        while (true) {
            val k = vm.kiosk ?: run { info = StDiscover(ok = false, error = "Not paired"); return@LaunchedEffect }
            val d = k.stocksDiscover()
            // A failed read keeps what's showing (the read cache already covers an outage).
            if (d.ok || info == null) info = d
            // While the kiosk looks for ideas, look again every 20 s.
            delay(if (d.writing) 20_000 else 120_000)
        }
    }
    LaunchedEffect(query) {
        val q = query.trim()
        if (q.isEmpty()) { results = emptyList(); lookupNote = null; return@LaunchedEffect }
        delay(350)
        val r = vm.kiosk?.stocksLookup(q)
        results = r?.results.orEmpty().take(8); lookupNote = r?.error
    }
    fun open(symbol: String) { keyboard?.hide(); results = emptyList(); onOpen(discoverPath(symbol.uppercase())) }
    fun search() {
        val q = query.trim()
        when {
            q.isEmpty() -> {}
            PLAUSIBLE_TICKER.matches(q) -> open(q)
            results.isNotEmpty() -> open(results.first().symbol)
            else -> lookupNote = "No match for \"$q\""
        }
    }
    fun refresh() {
        val k = vm.kiosk ?: run { note = "Not paired"; return }
        if (refreshing) return
        scope.launch {
            refreshing = true; note = "Asking the kiosk…"
            note = k.stocksDiscoverRefresh()
            refreshing = false
            delay(3_000); reload++
        }
    }

    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        OutlinedTextField(query, { query = it.take(40) }, Modifier.fillMaxWidth(), singleLine = true,
            label = { Text("Look up a stock or ETF") }, placeholder = { Text("Symbol or company, e.g. NVDA or Costco", color = SideCarColors.Muted) },
            keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Characters, imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = { search() }))
        Note(lookupNote)
        results.forEach { s ->
            Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).background(SideCarColors.PanelBorder).clickable { open(s.symbol) }.padding(horizontal = 12.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(s.symbol, Modifier.width(80.dp), fontWeight = FontWeight.SemiBold, fontSize = 16.sp)
                Text(listOf(s.description, s.type).filter { it.isNotBlank() }.joinToString(" · "), Modifier.weight(1f), fontSize = 13.sp,
                    color = SideCarColors.Muted, maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
        }

        val d = info
        when {
            d == null -> Text("Loading…", color = SideCarColors.Muted)
            !d.ok -> Text(d.error ?: "Discover isn't available", color = SideCarColors.Amber, fontSize = 14.sp)
            else -> {
                InsightCard("Worth a look", "discover-worth", trailing = d.worth.size.takeIf { it > 0 }?.toString()) {
                    d.about?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp) }
                    val picked = asOf(d.picksAt)?.let { "Ideas $it" }
                    val line = listOfNotNull(picked, d.refreshNote).joinToString(" · ")
                    if (line.isNotEmpty()) Text(line, fontSize = 13.sp, color = if (d.writing) SideCarColors.Amber else SideCarColors.Muted)
                    note?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
                    if (d.canRefresh) Chip(if (refreshing) "Asking…" else "Refresh ideas", color = SideCarColors.Cobalt, enabled = !refreshing) { refresh() }
                    if (d.worth.isEmpty()) Text(if (d.writing) "Looking for ideas…" else "No ideas yet.", fontSize = 14.sp, color = SideCarColors.Muted)
                    d.worth.forEach { DiscoverRow(it, onOpen) }
                }
                InsightCard("Your watchlist", "discover-watch", trailing = d.watch.size.takeIf { it > 0 }?.toString()) {
                    if (d.watch.isEmpty()) Text("Add names from a stock's page (Add to watchlist). They also feed the cash-secured put ideas.",
                        fontSize = 14.sp, color = SideCarColors.Muted, lineHeight = 19.sp)
                    d.watch.forEach { DiscoverRow(it, onOpen) }
                }
                if (d.recent.isNotEmpty()) InsightCard("Recently viewed", "discover-recent") {
                    d.recent.forEach { DiscoverRow(it, onOpen) }
                }
            }
        }
        Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
    }
}

/** A name: symbol + name, the rating chip and today's %; then source · sector · fit · you hold it; then why. */
@Composable
private fun DiscoverRow(item: StDiscoverItem, onOpen: (String) -> Unit) {
    Column(Modifier.fillMaxWidth().heightIn(min = 64.dp).background(SideCarColors.PanelBorder.copy(alpha = 0.45f))
        .clickable { onOpen(item.path ?: discoverPath(item.symbol)) }.padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(item.symbol, fontSize = 16.sp, fontWeight = FontWeight.Bold)
            Text(item.name ?: "", Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
            RatingChip(item.rating)
            if (item.changePct != null) NumText(StockFormat.pct(item.changePct), size = 14.sp, color = upDown(item.changePct))
        }
        val fit = item.fit?.let { f -> "Fit: $f" + (item.fitWhy?.takeIf { it.isNotBlank() }?.let { " — $it" } ?: "") }
        val line = listOfNotNull(item.source?.takeIf { it.isNotBlank() }, item.sector?.takeIf { it.isNotBlank() }, fit,
            if (item.held) "you hold it" else null).joinToString(" · ")
        if (line.isNotEmpty()) Text(line, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
        item.why?.takeIf { it.isNotBlank() }?.let { TickerText(it, fontSize = 14.sp, lineHeight = 19.sp, color = Color.White) }
    }
}
