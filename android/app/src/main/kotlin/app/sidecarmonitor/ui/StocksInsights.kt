package app.sidecarmonitor.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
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
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.StAccountInsights
import app.sidecarmonitor.data.StAttribution
import app.sidecarmonitor.data.StContribution
import app.sidecarmonitor.data.StHolding
import app.sidecarmonitor.data.StInsights
import app.sidecarmonitor.data.StLadderRung
import app.sidecarmonitor.data.StConcentration
import app.sidecarmonitor.data.StConcern
import app.sidecarmonitor.data.StConcerns
import app.sidecarmonitor.data.StMaturitySummary
import app.sidecarmonitor.data.StPerfRow
import app.sidecarmonitor.data.StPoint
import app.sidecarmonitor.data.StPortfolio
import app.sidecarmonitor.data.StQuote
import app.sidecarmonitor.data.StStats
import app.sidecarmonitor.data.StWeight
import app.sidecarmonitor.data.StockFormat
import app.sidecarmonitor.data.StocksInfo

// The Stocks Insights tab (a portfolio manager's view from the kiosk's Services/StocksInsights.cs), the tab row, the
// Retirement placeholder, and the account / holding detail panels (allocation, income, vs S&P, CD ladder, key stats,
// an interactive chart). Privacy: only account totals are masked (total(...)); moves, gains and income always show.

/** The tabs at the top of Stocks. Retirement is a placeholder another change fills in. */
enum class StocksTab(val label: String) { Insights("Insights"), Discover("Discover"), Accounts("Accounts"), Retirement("Retirement") }

/** The last tab, remembered for the app session (not saved). */
object StocksTabMemory { var last: StocksTab = StocksTab.Insights }

/** Tabular figures so numbers line up in columns. */
internal val Num = TextStyle(fontFeatureSettings = "tnum")

@Composable
internal fun NumText(text: String, modifier: Modifier = Modifier, color: Color = Color.White, size: TextUnit = 15.sp,
                     weight: FontWeight = FontWeight.Normal, align: TextAlign = TextAlign.End) =
    Text(text, modifier, color = color, fontSize = size, fontWeight = weight, style = Num, textAlign = align, maxLines = 1)

@Composable
fun StocksTabRow(tab: StocksTab, onTab: (StocksTab) -> Unit) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(2.dp)) {
        StocksTab.entries.forEach { t ->
            val selected = t == tab
            Column(Modifier.weight(1f).heightIn(min = 48.dp).clickable { onTab(t) }.semantics { contentDescription = t.label + if (selected) ", selected" else "" },
                horizontalAlignment = Alignment.CenterHorizontally) {
                Text(t.label, Modifier.padding(top = 12.dp, bottom = 8.dp), fontSize = 16.sp,
                    fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal, color = if (selected) Color.White else SideCarColors.Muted)
                Box(Modifier.fillMaxWidth().height(3.dp).background(if (selected) SideCarColors.Cobalt else SideCarColors.PanelBorder))
            }
        }
    }
}

/** Retirement: coming next (its own change fills this in). */
@Composable
fun RetirementTab() {
    Column(Modifier.fillMaxSize().padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("Retirement", fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
            Text("Coming next: retirement planning built on your accounts.", fontSize = 14.sp, color = SideCarColors.Muted)
        }
    }
}

// ---- Insights tab ----

/** A collapsible card; open by default, remembered per key while the screen lives. */
@Composable
internal fun InsightCard(title: String, key: String, modifier: Modifier = Modifier, trailing: String? = null, content: @Composable () -> Unit) {
    var open by rememberSaveable(key) { mutableStateOf(true) }
    Column(modifier.fillMaxWidth().background(SideCarColors.Panel)) {
        Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { open = !open }.padding(horizontal = 14.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Text(title, Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            if (trailing != null) Text(trailing, fontSize = 13.sp, color = SideCarColors.Muted, modifier = Modifier.padding(end = 8.dp))
            Text(if (open) "▾" else "▸", fontSize = 16.sp, color = SideCarColors.Muted)
        }
        if (open) Column(Modifier.fillMaxWidth().padding(start = 14.dp, end = 14.dp, bottom = 14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) { content() }
    }
}

@Composable
private fun Caption(text: String, color: Color = SideCarColors.Muted) = Text(text, fontSize = 12.sp, color = color)

/** Which maturity lines are expanded, remembered for the app session (by key). */
private object MaturityOpenMemory { val open = mutableSetOf<String>() }

/**
 * CD / bond maturities collapsed to one tappable line ("CD/bond maturities: $25K next 7 days · …", amber when one has
 * matured); tap to open the buckets (label + face) and each CD (name or symbol, maturity, rate, face). Per-holding
 * amounts: never masked.
 */
@Composable
internal fun MaturitySummaryLine(s: StMaturitySummary, key: String) {
    if (s.buckets.isEmpty() && s.line.isBlank()) return
    var open by remember(key) { mutableStateOf(key in MaturityOpenMemory.open) }
    val matured = s.buckets.any { it.key == "matured" && it.items.isNotEmpty() }
    Column(Modifier.fillMaxWidth()) {
        Row(Modifier.fillMaxWidth().heightIn(min = 44.dp).clickable {
            open = !open
            if (open) MaturityOpenMemory.open += key else MaturityOpenMemory.open -= key
        }, verticalAlignment = Alignment.CenterVertically) {
            Text((if (matured) "⚠ " else "⏳ ") + "CD/bond maturities: " + s.line, Modifier.weight(1f), fontSize = 14.sp,
                color = if (matured) SideCarColors.Amber else Color.White)
            Text(if (open) "▲" else "▼", fontSize = 13.sp, color = SideCarColors.Muted)
        }
        if (open) s.buckets.forEach { b ->
            Row(Modifier.fillMaxWidth().padding(top = 4.dp)) {
                Text(b.label, Modifier.weight(1f), fontSize = 13.sp, fontWeight = FontWeight.SemiBold,
                    color = if (b.key == "matured") SideCarColors.Amber else SideCarColors.Muted)
                NumText(StockFormat.whole(b.face), size = 13.sp)
            }
            b.items.forEach { i ->
                Caption("   " + listOfNotNull(i.name?.takeIf { it.isNotBlank() } ?: i.symbol, i.maturity?.let { StockFormat.date(it) },
                    i.rate?.let { StockFormat.weight(it, 2) }, StockFormat.whole(i.face) + " face").joinToString(" · "))
            }
        }
    }
}

/** Diversified funds over 50% of an account: a plain note, not a warning. */
@Composable
internal fun LargeFundNotes(funds: List<StConcentration>, ofThisAccount: Boolean) {
    funds.forEach {
        Text("Large fund position: ${it.symbol} is ${StockFormat.weight(it.weight, 0)} of " + (if (ofThisAccount) "this account" else it.portfolio ?: "everything"),
            fontSize = 13.sp, color = SideCarColors.Muted)
    }
}

/** What a concern card can do: send to Workstream (live), dismiss (outbox), ask in chat, open a holding; [note] the last outcome. */
class ConcernActions(
    val send: (String) -> Unit, val dismiss: (String) -> Unit, val ask: (StConcern) -> Unit,
    val open: (symbol: String, portfolioId: String?) -> Unit, val note: String? = null, val sending: Set<String> = emptySet(),
    /** Opens a drill-down document ("See options", Scenarios, the risk view). */
    val drill: (String) -> Unit = {},
    /** Runs a drill-down action from an inline block (the risk card's tolerance choice, Scenarios links). */
    val drillRun: (kotlinx.serialization.json.JsonObject) -> Unit = {},
    /** Sets a cash holding's interest rate (APY %) from the "Set the interest rate" finding (outbox). */
    val setRate: (app.sidecarmonitor.data.StRateTarget, Double) -> Unit = { _, _ -> },
)

/** The chat message an Ask on a concern starts with (same wording as the kiosk's PortfolioConcerns.AskText). */
fun concernAskText(c: StConcern) =
    "About my portfolio: \"${c.title}\". ${c.detail} Your recommendation: ${c.recommendation} Walk me through it: is this the right move for me, what are the trade-offs, and exactly how would I do it?"

private fun severityColor(s: String) = when (s) { "high" -> SideCarColors.Crimson; "medium" -> SideCarColors.Amber; "low" -> SideCarColors.Cobalt; else -> SideCarColors.Steel }

@Composable
private fun SmallChip(text: String, color: Color) =
    Text(text, Modifier.background(color).padding(horizontal = 7.dp, vertical = 2.dp), fontSize = 11.sp, fontWeight = FontWeight.SemiBold, color = Color.White, maxLines = 1)

/** Which concern lists show everything (not just the top 3), for the app session. */
private object ConcernsMemory { var all = false }

/**
 * Concerns & recommended actions (top of Insights): the advisor's verdict and ranked "What I'd change", then the rule
 * findings by severity (top 3, then Show all), each with the recommendation, holdings (tap to open), Send to Workstream
 * (live only), Dismiss (outbox; hidden 30 days unless the numbers move) and Ask (chat with the finding).
 */
@Composable
private fun ConcernsCard(c: StConcerns, storyStatus: String?, actions: ConcernActions) {
    var all by remember { mutableStateOf(ConcernsMemory.all) }
    val counts = listOf("high", "medium", "low", "info").mapNotNull { s -> c.items.count { it.severity == s }.takeIf { it > 0 }?.let { "$it $s" } }
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text("Concerns & recommended actions", fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
        Caption((if (c.items.isEmpty()) "Nothing needs attention right now" else counts.joinToString(" · ")) +
            (if (c.dismissed > 0) " · ${c.dismissed} dismissed" else ""))
        // The same allocation lines as Retirement: the household mix (as the plan counts it) and the plan's three-way target.
        Caption("Now: stocks ${"%.0f".format(c.stockPct)}% · bonds ${"%.0f".format(c.bondPct)}% · cash ${"%.0f".format(c.cashPct)}%" +
            (if (c.mixFromPlan) " (household)" else " (in Stocks)") + " · " + (c.targetLine ?: "Target: stocks ~${"%.0f".format(c.targetStockPct)}%") +
            (c.stocksOnly?.takeIf { c.mixFromPlan }?.let { " · in Stocks alone: stocks ${"%.0f".format(it.stocks)}% · bonds ${"%.0f".format(it.bonds)}% · cash ${"%.0f".format(it.cash)}%" }
                ?: if (c.targetFromPlan) "" else " · set yours in Retirement"))
        c.verdict?.takeIf { it.isNotBlank() }?.let { TickerText(it, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, lineHeight = 23.sp) }
        if (c.changes.isNotEmpty()) {
            Text("What I'd change" + (asOf(c.changesAsOf)?.let { " · ${it.removePrefix("as of ")}" } ?: ""), fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            c.changes.forEachIndexed { i, ch ->
                Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("${i + 1}.", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = SideCarColors.Cobalt)
                        TickerText(ch.title, Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                        SmallChip(ch.confidence, if (ch.confidence == "high") SideCarColors.Cobalt else SideCarColors.PanelBorder)
                    }
                    if (ch.why.isNotBlank()) TickerText(ch.why, fontSize = 14.sp, lineHeight = 19.sp)
                    if (ch.tradeoff.isNotBlank()) Caption("Trade-off: ${ch.tradeoff}")
                    if (ch.changeMyMind.isNotBlank()) Caption("What would change my mind: ${ch.changeMyMind}")
                    c.changeDrills?.getOrNull(i)?.takeIf { it.isNotEmpty() }?.let { links ->
                        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            links.forEach { l -> Chip(l.label) { actions.drill(l.path) } }
                        }
                    }
                }
            }
        } else Caption(if (storyStatus == "writing") "Writing the advisor's view with today's story…" else "The advisor's \"What I'd change\" comes with the next story (or Refresh insights).")
        if (c.items.isNotEmpty()) {
            Text("Findings", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            (if (all) c.items else c.items.take(3)).forEach { ConcernItem(it, c.canSend, actions) }
            if (c.items.size > 3) Chip(if (all) "Show top 3" else "Show all (${c.items.size})") { all = !all; ConcernsMemory.all = all }
        }
        actions.note?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
        Caption("Recommendations from rules and SideCar's analysis; you decide. Cash yield used ~${"%.1f".format(c.cashYield)}%" +
            (if (c.cashYieldMeasured) " (T-bills now)" else " (assumed)") + ". SideCar never trades: Workstream only records your decision.")
    }
}

@Composable
private fun ConcernItem(c: StConcern, canSend: Boolean, actions: ConcernActions) {
    Row(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.45f))) {
        Box(Modifier.width(4.dp).heightIn(min = 48.dp).background(severityColor(c.severity)))
        Column(Modifier.weight(1f).padding(10.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                SmallChip(c.severity.uppercase(), severityColor(c.severity))
                TickerText(c.title, Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            }
            TickerText(c.detail, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
            TickerText("What I'd do: ${c.recommendation}", fontSize = 14.sp, lineHeight = 19.sp)
            Caption(listOfNotNull(c.category, c.confidence.takeIf { it.isNotBlank() }?.let { "$it confidence" }, c.accounts.joinToString(", ").ifBlank { null }).joinToString(" · "))
            val syms = c.holdings.distinctBy { it.symbol }.take(8)
            val rates = c.setRates.orEmpty()
            if (syms.isNotEmpty() && rates.isEmpty()) Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                syms.forEach { h -> Chip(h.symbol) { actions.open(h.symbol, h.portfolioId) } }
            }
            // "Set the interest rate on N cash holdings": a Set rate per holding, right here.
            rates.forEach { t -> SetRateRow(t, actions) }
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                c.drills.orEmpty().forEach { l -> Chip(l.label, color = SideCarColors.Cobalt) { actions.drill(l.path) } }
                if (c.sentAt != null) Chip((c.sentBy?.let { "Already in Workstream from the $it · " } ?: "In Workstream · ") + (asOf(c.sentAt)?.removePrefix("as of ") ?: ""), enabled = false) {}
                else Chip(if (c.id in actions.sending) "Sending…" else "Send to Workstream", color = SideCarColors.Cobalt,
                    enabled = canSend && c.id !in actions.sending) { actions.send(c.id) }
                Chip("Dismiss 30 days") { actions.dismiss(c.id) }
                Chip("Ask") { actions.ask(c) }
            }
        }
    }
}

/** One cash holding with no known rate: name · account, and Set rate (a dialog for the APY %, saved through the outbox). */
@Composable
private fun SetRateRow(t: app.sidecarmonitor.data.StRateTarget, actions: ConcernActions) {
    var open by remember(t.portfolioId, t.symbol) { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Text("${t.name} · ${t.account}" + (t.rate?.let { " · ${StockFormat.weight(it, 2)}" } ?: " · rate unknown"),
            Modifier.weight(1f), fontSize = 13.sp, color = SideCarColors.Muted)
        Chip("Set rate", color = SideCarColors.Cobalt) { open = true }
    }
    if (open) {
        var text by remember { mutableStateOf(t.rate?.let { "%.2f".format(it).trimEnd('0').trimEnd('.') } ?: "") }
        var error by remember { mutableStateOf<String?>(null) }
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { open = false },
            title = { Text("Interest rate for ${t.name}") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("${t.account} · the APY on your statement, in percent (e.g. 4.1)", fontSize = 13.sp, color = SideCarColors.Muted)
                    androidx.compose.material3.OutlinedTextField(text, { text = it; error = null }, singleLine = true, label = { Text("APY %") },
                        keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Decimal))
                    error?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
                }
            },
            confirmButton = {
                androidx.compose.material3.TextButton(onClick = {
                    val rate = text.trim().trimEnd('%').replace(',', '.').toDoubleOrNull()
                    if (rate == null || rate < 0 || rate > 25) error = "Enter the APY in percent, between 0 and 25."
                    else { open = false; actions.setRate(t, rate) }
                }) { Text("Save") }
            },
            dismissButton = { androidx.compose.material3.TextButton(onClick = { open = false }) { Text("Cancel") } },
        )
    }
}

/** "Risk, position by position": the kiosk's risk blocks inline (weight vs share of risk, beta-adjusted exposure, the target band). */
@Composable
private fun RiskCard(blocks: kotlinx.serialization.json.JsonArray, actions: ConcernActions) {
    val inputs = remember { androidx.compose.runtime.mutableStateMapOf<String, String>() }
    val ctx = DrillCtx("/api/stocks/risk", inputs, actions.drillRun, { _, _ -> actions.drill("/api/stocks/risk") })
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text("Risk, position by position", fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
        Caption("The stock/bond % treats every stock alike; this measures what each position really adds (a year of daily returns).")
        blocks.mapNotNull { it as? kotlinx.serialization.json.JsonObject }.forEachIndexed { i, b -> DrillBlock(b, 1000 + i, ctx) }
        Chip("Open the risk view") { actions.drill("/api/stocks/risk") }
    }
}

/**
 * The whole Insights tab: Today's story first (full width), then the narrative cards and Pitches / Options ideas (two
 * columns on tablets), then Concerns & recommended actions and the Risk card at the bottom (full width).
 */
@Composable
fun InsightsTab(info: StocksInfo, refreshNote: String?, onRefreshInsights: () -> Unit, onWorkStream: (() -> Unit)?, concernActions: ConcernActions? = null,
                pitchActions: PitchActions? = null) {
    val ins = info.insights
    val cards = mutableListOf<@Composable () -> Unit>()
    val bottom = mutableListOf<@Composable () -> Unit>()
    val concerns = ins.concerns
    if (concerns != null && concernActions != null) bottom += { ConcernsCard(concerns, ins.story?.status, concernActions) }
    val riskBlocks = ins.riskBlocks
    if (!riskBlocks.isNullOrEmpty() && concernActions != null) bottom += { RiskCard(riskBlocks, concernActions) }
    cards += { StoryCard(info, refreshNote, onRefreshInsights) }
    cards += { TotalsCard(info) }
    if (ins.market != null) cards += { MarketCard(ins) }
    if (!ins.attribution.isNullOrEmpty()) cards += { AttributionCard(ins.attribution) }
    if (ins.exposure != null) cards += { ExposureCard(ins) }
    if (ins.income != null) cards += { IncomeCard(ins) }
    if (ins.calendar != null) cards += { CalendarCard(ins) }
    if (ins.monitor != null) cards += { MonitorCard(ins, onWorkStream, concernActions?.open) }
    if (ins.performance != null) cards += { PerformanceCard(ins) }
    if (ins.market == null) cards += { LegacyMovers(ins) }
    val pitches = ins.pitches
    if (pitches != null && pitchActions != null) cards += { PitchesCard(pitches, pitchActions, onWorkStream) }
    val optionIdeas = ins.optionsIdeas
    if (optionIdeas != null && pitchActions != null) cards += { OptionsIdeasCard(optionIdeas, pitchActions, onWorkStream) }
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        val full = 1 // the story spans the width
        if (isWide() && cards.size > full + 1) {
            cards.take(full).forEach { it() }
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(10.dp)) { cards.drop(full).filterIndexed { i, _ -> i % 2 == 0 }.forEach { it() } }
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(10.dp)) { cards.drop(full).filterIndexed { i, _ -> i % 2 == 1 }.forEach { it() } }
            }
        } else cards.forEach { it() }
        // Concerns & recommended actions and the risk view: at the bottom, full width.
        bottom.forEach { it() }
        val foot = listOfNotNull(ins.source ?: "Tradier market data", asOf(info.asOf), ins.performance?.basis?.takeIf { it.isNotBlank() }).joinToString(" · ")
        Caption(foot)
        if (info.portfolios.isEmpty()) Text("No portfolios yet: open Accounts and tap + to add one.", fontSize = 14.sp, color = SideCarColors.Muted)
        Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
    }
}

// ---- Weekly stock pitch and options ideas (kiosk WeeklyPitch / OptionsIdeas; SideCar never trades) ----

/** What the Pitches and Options ideas cards can do: Pitch now / Build now (live only), Set in Retirement; [note] the last answer. */
class PitchActions(
    val pitchNow: (portfolioId: String) -> Unit, val buildOptions: () -> Unit, val retirement: () -> Unit,
    val note: String? = null, val running: Boolean = false,
    /** Opens a drill-down (a contender's risk vs reward). */
    val drill: ((String) -> Unit)? = null,
    /** Records / corrects / removes a tranche on a pitch (POST /api/stocks/pitches/{id}/fills through the outbox). */
    val fill: ((pitchId: String, body: kotlinx.serialization.json.JsonObject, label: String) -> Unit)? = null,
)

private fun decisionLabel(d: String?) = when (d) {
    "open" -> "Open"; "buy" -> "Bought"; "starter" -> "Starter"; "watch" -> "Watching"; "pass" -> "Passed"; "rejected" -> "Rejected"
    "deferred" -> "Deferred"; "closed" -> "Closed"; "place" -> "Placed"; "adjust" -> "Adjusted"; null, "" -> "Open"; else -> d.replaceFirstChar { it.uppercase() }
}

private fun decisionColor(d: String?) = when (d) {
    "buy", "starter", "place", "adjust" -> SideCarColors.Teal
    "watch" -> SideCarColors.Cobalt
    "open", null, "" -> SideCarColors.Amber
    else -> SideCarColors.Steel
}

/** The chip on a pitch / idea: Writing…, the error, or the decision. */
@Composable
private fun StatusChip(status: String?, decision: String?) = when (status) {
    "writing" -> SmallChip("Writing…", SideCarColors.Amber)
    "error" -> SmallChip("Failed", SideCarColors.Crimson)
    "none" -> SmallChip("No pick", SideCarColors.Steel)
    else -> SmallChip(decisionLabel(decision), decisionColor(decision))
}

@Composable
private fun Labeled(label: String, text: String?) {
    if (text.isNullOrBlank()) return
    Column(verticalArrangement = Arrangement.spacedBy(1.dp)) {
        Text(label, fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
        Text(text, fontSize = 14.sp, lineHeight = 19.sp)
    }
}

private fun us(f: String, vararg a: Any?) = String.format(java.util.Locale.US, f, *a)

/** "+4.20% vs SPY +1.10% (+3.10 pts)" since the pitch; null before it has prices. */
private fun sincePitch(p: app.sidecarmonitor.data.StPitch): String? {
    val r = p.returnPct ?: return null
    return StockFormat.arrowPct(r) + (p.spyPct?.let { " vs SPY " + StockFormat.pct(it) } ?: "") + (p.excessPct?.let { " (" + StockFormat.pts(it) + ")" } ?: "")
}

/**
 * Pitches: one new stock idea a week per eligible account (written on the kiosk, sent to Workstream for a decision).
 * The score since pitching, this week's pitches (tap for the full case), accounts needing a Retirement tag, the history,
 * Pitch now (live) and Open Workstream. Only per-position amounts show; never an account total.
 */
@Composable
private fun PitchesCard(p: app.sidecarmonitor.data.StPitches, actions: PitchActions, onWorkStream: (() -> Unit)?) {
    var picking by remember { mutableStateOf(false) }
    val eligible = p.accounts.filter { it.eligibility == "eligible" }
    InsightCard("Pitches", "pitches", trailing = p.budget?.takeIf { it.max > 0 }?.let { "${it.used} of ${it.max} this week" }) {
        if (!p.enabled) Caption("Weekly pitches are off on the kiosk.")
        val s = p.score
        if (s != null && s.count > 0) {
            val parts = mutableListOf("${s.count} pitch${if (s.count == 1) "" else "es"}")
            if (s.avgReturnPct != null) parts += "avg ${StockFormat.pct(s.avgReturnPct)} since pitch" + (s.avgExcessPct?.let { " (${StockFormat.pts(it)} vs SPY)" } ?: "")
            if (s.hitRatePct != null) parts += "beat SPY ${StockFormat.weight(s.hitRatePct, 0)}"
            Text(parts.joinToString(" · "), fontSize = 14.sp, fontWeight = FontWeight.SemiBold, style = Num, color = upDown(s.avgExcessPct).takeIf { s.avgExcessPct != null } ?: Color.White)
            Caption(listOf("${s.bought} bought", "${s.watched} watching", "${s.passed} passed", "${s.open} open").joinToString(" · ") +
                (if (s.measured < s.count) " · ${s.measured} with prices" else ""))
            s.trades?.takeIf { it.positions > 0 }?.let { t ->
                Text("Your trades: ${t.positions} position${if (t.positions == 1) "" else "s"} (${t.open} open) · ${StockFormat.whole(t.pnl)} on ${StockFormat.whole(t.invested)} put in · ${StockFormat.pct(t.returnPct)}" +
                    (t.spyReturnPct?.let { " vs ${StockFormat.pct(it)} for the same dollars in SPY" } ?: ""),
                    fontSize = 14.sp, style = Num, color = upDown(t.excessPct ?: t.returnPct))
            }
        } else Caption("No pitches yet: one a week for each eligible account, each sent to Workstream for your decision.")
        if (p.writing) Text("Writing a pitch…", fontSize = 14.sp, color = SideCarColors.Amber)
        p.lastError?.takeIf { it.isNotBlank() }?.let { Caption("Last try failed: $it", SideCarColors.Amber) }
        if (p.latest.isNotEmpty()) {
            Text("This week", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            p.latest.forEach { PitchItem(it, actions.drill, actions.fill) }
        } else if (p.enabled) Caption("No pitch this week yet.")
        val needTag = p.accounts.filter { it.eligibility == "needstag" }
        if (needTag.isNotEmpty()) Row(Modifier.fillMaxWidth().heightIn(min = 44.dp).clickable(onClick = actions.retirement), verticalAlignment = Alignment.CenterVertically) {
            Text("Needs tagging: " + needTag.joinToString(", ") { it.name }, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Amber)
            Text("Set in Retirement ›", fontSize = 14.sp, color = SideCarColors.Cobalt, fontWeight = FontWeight.SemiBold)
        }
        val employer = p.accounts.filter { it.eligibility == "employerplan" }
        if (employer.isNotEmpty()) Caption("Skipped (401(k)): " + employer.joinToString(", ") { it.name })
        val latestIds = p.latest.map { it.id }.toSet()
        val history = p.history.filter { it.id !in latestIds }.take(8)
        if (history.isNotEmpty()) {
            Text("Earlier", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            history.forEach { h ->
                var expanded by remember(h.id) { mutableStateOf("pos:" + h.id in PitchOpenMemory.open) }
                val pos = h.position
                val bought = (pos?.buys ?: 0) > 0
                Row(Modifier.fillMaxWidth().heightIn(min = 44.dp).clickable {
                        expanded = !expanded; if (expanded) PitchOpenMemory.open += "pos:" + h.id else PitchOpenMemory.open -= "pos:" + h.id
                    },
                    verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Column(Modifier.weight(1f)) {
                        Text(h.symbol ?: "--", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                        Caption(listOfNotNull(h.account, h.created?.let { StockFormat.date(it) },
                            if (bought) (if (pos?.status == "closed") "closed" else "${StockFormat.weight(pos?.filledPct ?: 0.0, 0)} in") else decisionLabel(h.decision)).joinToString(" · "))
                    }
                    Column(horizontalAlignment = Alignment.End) {
                        NumText("Idea " + (h.returnPct?.let { StockFormat.arrowPct(it) } ?: "--"), size = 14.sp, color = upDown(h.returnPct))
                        if (bought) NumText("You " + (pos?.returnPct?.let { StockFormat.pct(it) } ?: "--"), size = 13.sp, color = upDown(pos?.returnPct))
                        else NumText(h.excessPct?.let { StockFormat.pts(it) + " vs SPY" } ?: "", size = 12.sp, color = upDown(h.excessPct))
                    }
                    Text(if (expanded) "▲" else "▼", fontSize = 13.sp, color = SideCarColors.Muted)
                }
                if (expanded) Column(Modifier.fillMaxWidth().padding(start = 10.dp, bottom = 6.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
                    PitchPositionBlock(h, actions.fill)
                    val rp = h.riskPath
                    if (actions.drill != null && rp != null) Row { Chip("Risk vs reward", color = SideCarColors.Cobalt) { actions.drill.invoke(rp) } }
                }
            }
            Caption("Idea = the stock since the pitch day; You = your own buys and sells. Tap a past pitch for your position.")
        }
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            Chip(if (actions.running) "Asking…" else "Pitch now", color = SideCarColors.Cobalt, enabled = p.enabled && eligible.isNotEmpty() && !actions.running && !p.writing) {
                if (eligible.size == 1) actions.pitchNow(eligible.first().id) else picking = true
            }
            if (onWorkStream != null) Chip("Open Workstream", onClick = onWorkStream)
        }
        if (p.enabled && eligible.isEmpty()) Caption("No account can be pitched right now (tag accounts in Retirement; 401(k)-style and empty accounts are skipped).")
        actions.note?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
        Caption("Ideas to research; you decide. SideCar never trades: Workstream only records your decision.")
    }
    if (picking) androidx.compose.material3.AlertDialog(
        onDismissRequest = { picking = false },
        title = { Text("Pitch for which account?") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                eligible.forEach { a ->
                    Column(Modifier.fillMaxWidth().heightIn(min = 52.dp).background(SideCarColors.PanelBorder).clickable { picking = false; actions.pitchNow(a.id) }
                        .padding(horizontal = 12.dp, vertical = 8.dp)) {
                        Text(a.name, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                        Caption(listOfNotNull(a.taxLabel, a.owner, if (a.pitchedThisWeek) "pitched this week" else null).joinToString(" · "))
                    }
                }
            }
        },
        confirmButton = {},
        dismissButton = { androidx.compose.material3.TextButton(onClick = { picking = false }) { Text("Cancel") } },
        containerColor = SideCarColors.Panel,
    )
}

/** Which pitch / idea cards are open, for the app session. */
private object PitchOpenMemory { val open = mutableSetOf<String>() }

@Composable
private fun PitchItem(p: app.sidecarmonitor.data.StPitch, drill: ((String) -> Unit)? = null,
                      fill: ((String, kotlinx.serialization.json.JsonObject, String) -> Unit)? = null) {
    var open by remember(p.id) { mutableStateOf(p.id in PitchOpenMemory.open) }
    val uri = LocalUriHandler.current
    Column(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.45f)).clickable {
        open = !open; if (open) PitchOpenMemory.open += p.id else PitchOpenMemory.open -= p.id
    }.padding(10.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(listOfNotNull(p.symbol?.takeIf { it.isNotBlank() }, p.name?.takeIf { it.isNotBlank() }).joinToString(" · ").ifBlank { if (p.status == "writing") "Writing…" else "No pick" },
                Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
            StatusChip(p.status, p.decision)
            Text(if (open) "▲" else "▼", fontSize = 13.sp, color = SideCarColors.Muted)
        }
        Caption(listOfNotNull(p.account, p.sector?.takeIf { it.isNotBlank() }, p.confidence?.takeIf { it.isNotBlank() }?.let { "$it confidence" }).joinToString(" · "))
        if (p.status == "error" || p.status == "none") p.error?.takeIf { it.isNotBlank() }?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
        if (p.status == "uncertain") Caption("Workstream was slow to answer; check it there (it won't be sent again).", SideCarColors.Amber)
        p.thesis?.takeIf { it.isNotBlank() }?.let { TickerText(it, fontSize = 14.sp, lineHeight = 19.sp) }
        val size = listOfNotNull(
            p.sizePct?.takeIf { it > 0 }?.let { "Size " + StockFormat.weight(it) + (p.starterPct?.takeIf { s -> s > 0 }?.let { s -> " (starter ${StockFormat.weight(s)})" } ?: "") },
            p.amount?.takeIf { it > 0 }?.let { "≈ " + StockFormat.whole(it) },
        ).joinToString(" · ")
        if (size.isNotBlank()) Text(size, fontSize = 14.sp, style = Num)
        p.funding?.takeIf { it.isNotBlank() }?.let { Caption("Funding: $it") }
        sincePitch(p)?.let { Text("Idea since pitch " + it, fontSize = 13.sp, color = upDown(p.excessPct ?: p.returnPct), style = Num) }
        if (p.position != null) PitchPositionBlock(p, fill)
        val riskPath = p.riskPath
        if (drill != null && riskPath != null) Row { Chip("Risk vs reward", color = SideCarColors.Cobalt) { drill(riskPath) } }
        if (p.contenders.isNotEmpty()) PitchContenders(p.contenders, drill)
        if (open) {
            Labeled("Fit", p.fit)
            if (p.facts.isNotEmpty()) {
                Text("Facts", fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                p.facts.forEach { Text("• $it", fontSize = 14.sp, lineHeight = 19.sp) }
            }
            Labeled("Valuation", p.valuation)
            if (p.catalysts.isNotEmpty()) {
                Text("Catalysts", fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                p.catalysts.forEach { c -> Text("• " + listOfNotNull(c.`when`?.takeIf { it.isNotBlank() }, c.what).joinToString(": "), fontSize = 14.sp) }
            }
            if (p.cases.isNotEmpty()) {
                Text("Bull / base / bear", fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                p.cases.forEach { c ->
                    val color = when (c.name) { "bull" -> SideCarColors.Ok; "bear" -> SideCarColors.Alert; else -> Color.White }
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text((c.name ?: "").replaceFirstChar { it.uppercase() }, Modifier.width(48.dp), fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = color)
                        NumText(StockFormat.money(c.target), Modifier.width(92.dp), size = 14.sp, align = TextAlign.Start)
                        NumText(c.probability?.let { StockFormat.weight(it * 100, 0) } ?: "--", Modifier.width(48.dp), size = 14.sp)
                    }
                    c.thesis?.takeIf { it.isNotBlank() }?.let { Caption("   $it") }
                }
                p.entryPrice?.let { Caption("Price at pitch ${StockFormat.money(it)}" + (p.priceNow?.let { n -> " · now ${StockFormat.money(n)}" } ?: "")) }
            }
            Labeled("Risks", p.risks)
            Labeled("I'm wrong if", p.wrongIf)
            Labeled("Entry plan", p.entryPlan)
            if (p.sources.isNotEmpty()) Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                p.sources.forEach { src -> Chip(src.title.ifBlank { "Source" }) { runCatching { uri.openUri(src.url) } } }
            }
            if (p.rejected.isNotEmpty() && p.contenders.isEmpty()) Caption("Also looked at: " + p.rejected.joinToString("; "))
            if (p.monitorTurnedOn) Caption("Position monitor turned on for ${p.symbol}.")
        }
    }
}

/**
 * "Your position" on a pitch: the tranches (found in the account's holdings or entered here) with Edit / Remove, your
 * return vs the same dollars in SPY, your average buy vs the pitch price, how much of the suggested size is in, and
 * I bought… / I sold… (through the outbox).
 */
@Composable
private fun PitchPositionBlock(p: app.sidecarmonitor.data.StPitch, fill: ((String, kotlinx.serialization.json.JsonObject, String) -> Unit)?) {
    val pos = p.position ?: return
    var editing by remember(p.id) { mutableStateOf<Pair<String, app.sidecarmonitor.data.StPitchFill?>?>(null) }
    var removing by remember(p.id) { mutableStateOf<app.sidecarmonitor.data.StPitchFill?>(null) }
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text("Your position", fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
        if (pos.buys == 0) Caption("Not bought yet. Shares of ${p.symbol} that show up in ${p.account} are added on their own; or tap I bought… for each tranche.")
        else {
            Text(pos.line ?: "", fontSize = 14.sp, color = upDown(pos.excessPct ?: pos.returnPct), style = Num)
            val more = mutableListOf<String>()
            if (pos.shares > 0) more += us("%,.4f", pos.shares).trimEnd('0').trimEnd('.') + " shares now, worth " + StockFormat.whole(pos.value)
            more += StockFormat.whole(pos.pnl) + " on " + StockFormat.whole(pos.invested) + " put in"
            if (pos.realized != 0.0) more += StockFormat.whole(pos.realized) + " realized"
            pos.excessPct?.let { more += StockFormat.pts(it, 1) + " vs SPY" }
            pos.entryVsPitchPct?.let { more += if (it >= 0) "your buys ${us("%.1f", it)}% cheaper than the pitch price" else "your buys ${us("%.1f", -it)}% above the pitch price" }
            val fp = pos.filledPct
            if (pos.status != "closed" && fp != null && fp < 90) more += "~" + StockFormat.whole(maxOf(0.0, (pos.targetAmount ?: 0.0) * (1 - fp / 100))) + " to go for the full size"
            Caption(more.joinToString(" · "))
            pos.fills.forEach { f ->
                val est = listOfNotNull(if (f.priceEstimated) "price estimated" else null, if (f.dateEstimated) "date = when noticed" else null).joinToString(", ")
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Column(Modifier.weight(1f)) {
                        Text((f.date?.let { StockFormat.date(it) } ?: "") + " · " + (if (f.side == "sell") "Sold " else "Bought ") +
                            us("%,.4f", f.shares).trimEnd('0').trimEnd('.') + " @ " + StockFormat.money(f.price), fontSize = 14.sp, style = Num)
                        Caption(listOfNotNull(if (f.source == "auto") "from holdings" else "entered", est.ifBlank { null }, f.note).joinToString(" · "),
                            if (est.isNotBlank()) SideCarColors.Amber else SideCarColors.Muted)
                    }
                    if (fill != null) {
                        Chip("Edit") { editing = f.side to f }
                        Chip("Remove") { removing = f }
                    }
                }
            }
        }
        if (fill != null) Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            Chip("I bought…", color = SideCarColors.Teal) { editing = "buy" to null }
            if (pos.shares > 0) Chip("I sold…") { editing = "sell" to null }
        }
    }
    editing?.let { (side, f) ->
        FillDialog(p.symbol ?: "", side, f, p.priceNow, onDismiss = { editing = null }) { body ->
            editing = null
            fill?.invoke(p.id, body, if (f == null) "Record $side" else "Correct tranche")
        }
    }
    removing?.let { f ->
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { removing = null },
            title = { Text("Remove this tranche?") },
            text = { Text("${if (f.side == "sell") "Sold" else "Bought"} ${us("%,.4f", f.shares).trimEnd('0').trimEnd('.')} ${p.symbol}. It won't be added back from the holdings.") },
            confirmButton = {
                androidx.compose.material3.TextButton(onClick = {
                    removing = null
                    fill?.invoke(p.id, kotlinx.serialization.json.buildJsonObject {
                        put("action", kotlinx.serialization.json.JsonPrimitive("delete")); put("fillId", kotlinx.serialization.json.JsonPrimitive(f.id))
                        put("device", kotlinx.serialization.json.JsonPrimitive("phone"))
                    }, "Remove tranche")
                }) { Text("Remove") }
            },
            dismissButton = { androidx.compose.material3.TextButton(onClick = { removing = null }) { Text("Cancel") } },
            containerColor = SideCarColors.Panel,
        )
    }
}

/** Shares, price per share, date (yyyy-mm-dd, today by default) and a note for one tranche; a new one carries its own id. */
@Composable
private fun FillDialog(symbol: String, side: String, f: app.sidecarmonitor.data.StPitchFill?, priceNow: Double?, onDismiss: () -> Unit,
                       onSave: (kotlinx.serialization.json.JsonObject) -> Unit) {
    var shares by remember { mutableStateOf(f?.shares?.let { us("%.4f", it).trimEnd('0').trimEnd('.') } ?: "") }
    var price by remember { mutableStateOf(f?.price?.let { us("%.4f", it).trimEnd('0').trimEnd('.') } ?: priceNow?.let { us("%.2f", it) } ?: "") }
    var date by remember { mutableStateOf(f?.date ?: java.time.LocalDate.now().toString()) }
    var note by remember { mutableStateOf(f?.note ?: "") }
    var error by remember { mutableStateOf<String?>(null) }
    val num = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Decimal)
    androidx.compose.material3.AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(if (f == null) "${if (side == "sell") "Sold" else "Bought"} $symbol" else "Correct this ${if (side == "sell") "sale" else "buy"} of $symbol") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                androidx.compose.material3.OutlinedTextField(shares, { shares = it }, label = { Text("Shares") }, singleLine = true, keyboardOptions = num)
                androidx.compose.material3.OutlinedTextField(price, { price = it }, label = { Text("Price per share ($)") }, singleLine = true, keyboardOptions = num)
                androidx.compose.material3.OutlinedTextField(date, { date = it }, label = { Text("Date (yyyy-mm-dd)") }, singleLine = true)
                androidx.compose.material3.OutlinedTextField(note, { note = it }, label = { Text("Note (optional)") }, singleLine = true)
                error?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
                Caption("Records what you did; SideCar never trades.")
            }
        },
        confirmButton = {
            androidx.compose.material3.TextButton(onClick = {
                val sh = shares.replace(",", "").trim().toDoubleOrNull()
                val px = price.replace(",", "").replace("$", "").trim().toDoubleOrNull()
                val day = runCatching { java.time.LocalDate.parse(date.trim()) }.getOrNull()
                when {
                    sh == null || sh <= 0 || px == null || px <= 0 -> error = "Enter the shares and the price per share."
                    day == null -> error = "Date as yyyy-mm-dd, e.g. ${java.time.LocalDate.now()}"
                    day.isAfter(java.time.LocalDate.now()) -> error = "That date is in the future."
                    else -> onSave(kotlinx.serialization.json.buildJsonObject {
                        put("action", kotlinx.serialization.json.JsonPrimitive(if (f == null) "add" else "update"))
                        put("fillId", kotlinx.serialization.json.JsonPrimitive(f?.id ?: ("fl_" + java.util.UUID.randomUUID().toString().replace("-", "").take(10))))
                        put("side", kotlinx.serialization.json.JsonPrimitive(side))
                        put("shares", kotlinx.serialization.json.JsonPrimitive(sh)); put("price", kotlinx.serialization.json.JsonPrimitive(px))
                        put("date", kotlinx.serialization.json.JsonPrimitive(day.toString())); put("note", kotlinx.serialization.json.JsonPrimitive(note.trim()))
                        put("device", kotlinx.serialization.json.JsonPrimitive("phone"))
                    })
                }
            }) { Text("Save") }
        },
        dismissButton = { androidx.compose.material3.TextButton(onClick = onDismiss) { Text("Cancel") } },
        containerColor = SideCarColors.Panel,
    )
}

/**
 * "Contenders": every name the agent proposed for a pitch (the pick, the others that passed by fit, the ones that failed
 * a check), each row tappable for its risk vs reward drill-down: rank, symbol and name, sector, fit, why it was proposed
 * (or the failed check), and the "+8% / −24%" hint once its view was built on the kiosk.
 */
@Composable
private fun PitchContenders(list: List<app.sidecarmonitor.data.StPitchContender>, drill: ((String) -> Unit)?) {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text("Contenders (${list.size})" + if (drill != null) " · tap for risk vs reward" else "", fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
        list.forEach { c ->
            val path = c.path
            val tap = if (drill != null && path != null) Modifier.clickable { drill(path) } else Modifier
            Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).background(SideCarColors.Panel.copy(alpha = 0.6f)).then(tap).padding(horizontal = 8.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("${c.rank}.", fontSize = 13.sp, color = SideCarColors.Muted, modifier = Modifier.width(22.dp))
                Column(Modifier.weight(1f)) {
                    Text(listOfNotNull(c.symbol, c.name?.takeIf { it.isNotBlank() }).joinToString(" · "), fontSize = 14.sp,
                        fontWeight = if (c.winner) FontWeight.SemiBold else FontWeight.Normal, color = if (c.winner) SideCarColors.Cobalt else Color.White,
                        maxLines = 1, overflow = TextOverflow.Ellipsis)
                    val line = if (c.passed) c.why else c.problems.firstOrNull()
                    val meta = listOfNotNull(c.sector?.takeIf { it.isNotBlank() }, c.fitScore?.let { "fit ${it.toInt()}" }, line?.takeIf { it.isNotBlank() }).joinToString(" · ")
                    if (meta.isNotBlank()) Text(meta, fontSize = 12.sp, lineHeight = 16.sp, color = if (c.passed) SideCarColors.Muted else SideCarColors.Amber, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
                Column(horizontalAlignment = Alignment.End) {
                    when {
                        c.winner -> SmallChip("The pitch", SideCarColors.Cobalt)
                        c.sentAt != null -> SmallChip("Sent", SideCarColors.Teal)
                        c.passed -> SmallChip("Passed", SideCarColors.Steel)
                        else -> SmallChip("Failed", SideCarColors.Amber)
                    }
                    c.hint?.let { NumText(it, size = 12.sp, color = SideCarColors.Muted) }
                }
                if (drill != null && path != null) Text("›", fontSize = 18.sp, color = SideCarColors.Muted)
            }
        }
    }
}

/**
 * Options ideas: a few option trades a week for accounts with options turned on (Account settings), within each one's
 * approval level. The score, this week's ideas with their numbers (tap for the chain quotes and the management plan),
 * the history with outcomes, Build now (live) and Open Workstream.
 */
@Composable
private fun OptionsIdeasCard(o: app.sidecarmonitor.data.StOptionsIdeas, actions: PitchActions, onWorkStream: (() -> Unit)?) {
    InsightCard("Options ideas", "options-ideas", trailing = o.budget?.takeIf { it.max > 0 }?.let { "${it.used} of ${it.max} this week" }) {
        if (!o.enabled) Caption("Options ideas are off on the kiosk.")
        val s = o.score
        if (s != null && s.count > 0) {
            val parts = mutableListOf("${s.count} idea${if (s.count == 1) "" else "s"}", "${s.settled} settled")
            if (s.winRatePct != null) parts += "won ${StockFormat.weight(s.winRatePct, 0)}"
            if (s.avgReturnPct != null) parts += "avg ${StockFormat.pct(s.avgReturnPct)}"
            Text(parts.joinToString(" · "), fontSize = 14.sp, fontWeight = FontWeight.SemiBold, style = Num)
            Caption(listOfNotNull("${s.placed} placed", "${s.passed} passed", if (s.assigned > 0) "${s.assigned} assigned" else null,
                s.placedPnl?.takeIf { s.placed > 0 }?.let { "placed P/L ${StockFormat.signedWhole(it)}" }).joinToString(" · "))
        } else Caption("No options ideas yet: they come weekly, each sent to Workstream for your decision.")
        if (o.accounts.isEmpty()) Text("Turn on options in an account's … > Account settings.", fontSize = 14.sp, color = SideCarColors.Amber)
        else Caption("Accounts: " + o.accounts.joinToString(", ") { "${it.name} (L${it.level})" })
        if (o.writing) Text("Building options ideas…", fontSize = 14.sp, color = SideCarColors.Amber)
        o.lastError?.takeIf { it.isNotBlank() }?.let { Caption("Last try failed: $it", SideCarColors.Amber) }
        o.lastNote?.takeIf { it.isNotBlank() }?.let { Caption(it) }
        if (o.latest.isNotEmpty()) {
            Text("This week", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            o.latest.forEach { OptionIdeaItem(it) }
        }
        val latestIds = o.latest.map { it.id }.toSet()
        val history = o.history.filter { it.id !in latestIds }.take(8)
        if (history.isNotEmpty()) {
            Text("Earlier", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            history.forEach { h ->
                Row(Modifier.fillMaxWidth().heightIn(min = 36.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Column(Modifier.weight(1f)) {
                        Text(listOfNotNull(h.symbol, h.strategyLabel).joinToString(" · "), fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Caption(listOfNotNull(h.account, h.expiration?.let { "exp " + StockFormat.date(it) }, decisionLabel(h.decision)).joinToString(" · "))
                    }
                    val out = h.outcome
                    Column(horizontalAlignment = Alignment.End) {
                        NumText(out?.pnl?.let { StockFormat.signedWhole(it) } ?: "--", size = 14.sp, color = upDown(out?.pnl))
                        Text(out?.result ?: "Not settled", fontSize = 12.sp, color = SideCarColors.Muted, maxLines = 1)
                    }
                }
            }
        }
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            if (!o.thisWeekDone) Chip(if (actions.running) "Asking…" else "Build now", color = SideCarColors.Cobalt,
                enabled = o.enabled && o.accounts.isNotEmpty() && !actions.running && !o.writing, onClick = actions.buildOptions)
            if (onWorkStream != null) Chip("Open Workstream", onClick = onWorkStream)
        }
        actions.note?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
        Caption("Options can lose more than expected; check each trade at your broker. SideCar never trades.")
    }
}

@Composable
private fun OptionIdeaItem(i: app.sidecarmonitor.data.StOptionIdea) {
    var open by remember(i.id) { mutableStateOf(i.id in PitchOpenMemory.open) }
    Column(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.45f)).clickable {
        open = !open; if (open) PitchOpenMemory.open += i.id else PitchOpenMemory.open -= i.id
    }.padding(10.dp), verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text((i.strategyLabel ?: i.strategy ?: "Idea") + " on " + listOfNotNull(i.symbol, i.account).joinToString(" · "),
                Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 2, overflow = TextOverflow.Ellipsis)
            StatusChip(i.status, i.decision)
            Text(if (open) "▲" else "▼", fontSize = 13.sp, color = SideCarColors.Muted)
        }
        i.trade?.takeIf { it.isNotBlank() }?.let { Text(it, fontSize = 14.sp, style = Num) }
        Caption(listOfNotNull(i.name, i.expiration?.let { "exp ${StockFormat.date(it)} (${i.dte} days)" }, "${i.contracts} contract${if (i.contracts == 1) "" else "s"}", "level ${i.level}").joinToString(" · "))
        i.netPremium?.let { n -> Text((if (n >= 0) "Net credit " else "Net debit ") + StockFormat.money(kotlin.math.abs(n)) + " per share", fontSize = 14.sp, style = Num) }
        Text(listOfNotNull(i.pop?.let { "POP ${StockFormat.weight(it, 0)}" }, i.assignment?.let { "assignment ${StockFormat.weight(it, 0)}" },
            i.yieldPct?.let { "yield ${StockFormat.weight(it, 2)}" }, i.annualizedPct?.let { "annualized ${StockFormat.weight(it, 1)}" }).joinToString(" · "), fontSize = 14.sp, style = Num)
        Text("Max profit " + (i.maxProfit?.let { StockFormat.whole(it) } ?: "unlimited") + " · max loss " + (i.maxLoss?.let { StockFormat.whole(it) } ?: "unlimited"),
            fontSize = 14.sp, style = Num, color = if (i.maxLoss == null) SideCarColors.Amber else Color.White)
        if (i.breakevens.isNotEmpty()) Caption("Breakeven " + i.breakevens.joinToString(", ") { StockFormat.money(it) })
        Caption(listOfNotNull(i.ivNow?.let { "IV ${StockFormat.weight(it, 1)}" },
            if (i.ivRank != null) "IV rank ${us("%.0f", i.ivRank)}" + (i.ivPercentile?.let { " (pctl ${us("%.0f", it)})" } ?: "") else "IV rank building, ${i.ivDays} days",
            i.hv30?.let { "HV30 ${StockFormat.weight(it, 1)}" }).joinToString(" · "))
        i.capital?.takeIf { it > 0 }?.let { Caption("Collateral ${StockFormat.whole(it)}" + (i.collateralPct?.let { c -> " (${StockFormat.weight(c, 1)} of the account)" } ?: "")) }
        Caption(listOfNotNull(i.netDelta?.let { "Δ ${us("%+.2f", it)}" }, i.thetaPerDay?.let { "θ ${StockFormat.signedMoney(it)}/day" },
            i.vegaPerPoint?.let { "vega ${StockFormat.signedMoney(it)}/pt" }).joinToString(" · "))
        i.flags.forEach { Text("⚠ $it", fontSize = 13.sp, color = SideCarColors.Amber) }
        i.rationale?.takeIf { it.isNotBlank() }?.let { TickerText(it, fontSize = 14.sp, lineHeight = 19.sp) }
        val rec = i.recommendation?.takeIf { it.isNotBlank() }
        if (rec != null) Text("Recommendation: " + when (rec) { "place" -> "Place"; "adjust" -> "Adjust"; "pass" -> "Pass"; else -> rec } +
            (i.confidence?.takeIf { it.isNotBlank() }?.let { " · $it confidence" } ?: ""), fontSize = 14.sp, fontWeight = FontWeight.SemiBold,
            color = when (rec) { "pass" -> SideCarColors.Muted; "adjust" -> SideCarColors.Amber; else -> Color.White })
        i.adjust?.takeIf { it.isNotBlank() }?.let { Caption("Adjust: $it") }
        i.outcome?.let { out -> Text("Outcome: " + listOfNotNull(out.result, out.pnl?.let { StockFormat.signedWhole(it) }, out.returnPct?.let { StockFormat.pct(it) },
            out.expiryPrice?.let { "at ${StockFormat.money(it)}" }).joinToString(" · "), fontSize = 13.sp, color = upDown(out.pnl), style = Num) }
        if (open) {
            if (i.quotes.isNotEmpty()) {
                Text("Quotes", fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                Row(Modifier.horizontalScroll(rememberScrollState())) {
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Row {
                            listOf("Contract" to 110, "Bid" to 60, "Ask" to 60, "OI" to 64, "Vol" to 60, "IV" to 56, "Delta" to 56).forEach { (h, w) ->
                                Text(h, Modifier.width(w.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = if (h == "Contract") TextAlign.Start else TextAlign.End)
                            }
                        }
                        i.quotes.forEach { q ->
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                NumText(listOfNotNull(q.strike?.let { us("%.2f", it).trimEnd('0').trimEnd('.') }, q.type?.firstOrNull()?.uppercaseChar()?.toString()).joinToString(""),
                                    Modifier.width(110.dp), size = 13.sp, align = TextAlign.Start)
                                NumText(StockFormat.num(q.bid), Modifier.width(60.dp), size = 13.sp)
                                NumText(StockFormat.num(q.ask), Modifier.width(60.dp), size = 13.sp)
                                NumText(StockFormat.volume(q.openInterest), Modifier.width(64.dp), size = 13.sp)
                                NumText(StockFormat.volume(q.volume), Modifier.width(60.dp), size = 13.sp)
                                NumText(q.iv?.let { StockFormat.weight(if (it <= 5) it * 100 else it, 0) } ?: "--", Modifier.width(56.dp), size = 13.sp)
                                NumText(q.delta?.let { us("%.2f", it) } ?: "--", Modifier.width(56.dp), size = 13.sp)
                            }
                        }
                    }
                }
            }
            Labeled("Fit", i.fit)
            Labeled("Management plan", i.management)
        }
    }
}

/** "Moves to consider" on a big day: each action and size (tickers tappable), why and the risk, in its own amber block. */
@Composable
private fun MovesBlock(moves: List<app.sidecarmonitor.data.StMove>) {
    Row(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.45f))) {
        Box(Modifier.width(4.dp).heightIn(min = 48.dp).background(SideCarColors.Amber))
        Column(Modifier.weight(1f).padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text("Moves to consider today", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = SideCarColors.Amber)
            moves.forEachIndexed { i, m ->
                TickerText("${i + 1}. ${m.action}" + (if (m.size.isNotBlank()) " (${m.size})" else ""), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                if (m.why.isNotBlank()) TickerText(m.why, fontSize = 14.sp, lineHeight = 19.sp)
                if (m.risk.isNotBlank()) TickerText("Risk: ${m.risk}", fontSize = 13.sp, color = SideCarColors.Muted)
            }
            Caption("Ideas for you to decide on; SideCar never trades.")
        }
    }
}

@Composable
private fun StoryCard(info: StocksInfo, refreshNote: String?, onRefresh: () -> Unit) {
    val s = info.insights.story
    val uri = LocalUriHandler.current
    InsightCard("Today's story", "story", trailing = s?.asOf?.let { asOf(it) }) {
        when {
            s == null -> Text("This kiosk doesn't write a story yet (it needs an update).", fontSize = 14.sp, color = SideCarColors.Muted)
            s.status == "writing" -> Text("Writing…", fontSize = 15.sp, color = SideCarColors.Amber)
            s.text.isNullOrBlank() -> Text(if (s.status == "off") "Stories are off on the kiosk." else "No story yet today" + (s.nextSlot?.let { ": the next one is at $it" } ?: "."),
                fontSize = 14.sp, color = SideCarColors.Muted)
        }
        s?.alerts?.takeLast(4)?.forEach { a ->
            TickerText("⚡ ${a.title}" + (if (a.detail.isNotBlank()) " · ${a.detail}" else ""), fontSize = 13.sp, color = SideCarColors.Amber)
        }
        if (!s?.text.isNullOrBlank()) storyBlocks(s!!.text).forEach { b ->
            if (!b.bullet) TickerText(b.text, fontSize = 16.sp, lineHeight = 23.sp)
            else Row(Modifier.padding(start = 6.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("•", fontSize = 16.sp, color = SideCarColors.Cobalt)
                TickerText(b.text, Modifier.weight(1f), fontSize = 16.sp, lineHeight = 23.sp)
            }
        }
        if (s != null && s.moves.isNotEmpty()) MovesBlock(s.moves)
        if (s != null && s.watch.isNotEmpty()) {
            Text("What to watch", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            s.watch.forEach { TickerText("• $it", fontSize = 14.sp) }
        }
        if (s != null && s.sources.isNotEmpty()) Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            s.sources.forEach { src -> Chip(src.title.ifBlank { "Source" }) { runCatching { uri.openUri(src.url) } } }
        }
        s?.error?.let { Text("Last try failed: $it", fontSize = 13.sp, color = SideCarColors.Amber) }
        if (s != null && s.status != "off") Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Chip(if (s.status == "writing") "Writing…" else "Refresh insights", color = SideCarColors.Cobalt, enabled = s.canRefresh && s.status != "writing", onClick = onRefresh)
            Caption("${s.turnsToday} of ${s.dailyTurns} today" + (s.nextSlot?.let { " · next $it" } ?: ""))
        }
        if (s != null && !s.canRefresh && s.refreshProblem != null && s.status != "writing") Caption(s.refreshProblem)
        refreshNote?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
    }
}

@Composable
private fun TotalsCard(info: StocksInfo) {
    val t = info.totals
    InsightCard("All accounts", "totals") {
        Text("Total market value", fontSize = 12.sp, color = SideCarColors.Muted)
        NumText(if (t.priced > 0) total(t.value) else "--", size = 28.sp, weight = FontWeight.SemiBold, align = TextAlign.Start)
        Row(Modifier.fillMaxWidth()) {
            Column(Modifier.weight(1f)) {
                Caption("Day change")
                NumText(if (t.priced > 0) StockFormat.change(t.dayChange, t.dayChangePct) else "--", color = upDown(t.dayChange), align = TextAlign.Start)
            }
            Column(Modifier.weight(1f)) {
                Caption("Unrealized G/L")
                NumText(t.gain?.let { StockFormat.change(it, t.gainPct) } ?: "--", color = upDown(t.gain), align = TextAlign.Start)
            }
        }
        if (t.gain != null && t.costCovered < t.priced) Caption("Unrealized G/L covers ${t.costCovered} of ${t.priced} holdings (the rest have no cost basis).")
        if (!LocalReveal.current.on && t.priced > 0) Caption("Account totals are hidden: tap the eye to show them for 5 minutes.")
        val market = info.market?.let { m -> m.description.ifBlank { m.state } }
        Caption(listOfNotNull(market, asOf(info.asOf), if (t.unpriced > 0) "${t.unpriced} without a price" else null).joinToString(" · "))
    }
}

@Composable
private fun MarketCard(ins: StInsights) {
    val m = ins.market ?: return
    InsightCard("Markets", "market", trailing = asOf(m.asOf)) {
        if (m.items.isEmpty()) Caption("No market quotes yet.")
        m.items.forEach { i ->
            Row(Modifier.fillMaxWidth().heightIn(min = 32.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text(i.label, fontSize = 15.sp)
                    Caption(i.symbol)
                }
                if (i.kind == "yield" && i.value != null) {
                    NumText(StockFormat.weight(i.value, 2), Modifier.width(80.dp))
                    NumText(i.changeBps?.let { (if (it > 0) "▲ " else if (it < 0) "▼ " else "") + StockFormat.bps(it) } ?: "--", Modifier.width(110.dp), color = upDown(i.changeBps))
                } else {
                    NumText(StockFormat.num(i.last), Modifier.width(80.dp))
                    // No change (an index while the market is closed): "—", never a made-up 0.00%.
                    NumText(i.changePct?.let { StockFormat.arrowPct(it) } ?: "—", Modifier.width(110.dp), color = upDown(i.changePct))
                }
            }
        }
        if (m.verdict != null && m.vsSpyPts != null) {
            val word = when (m.verdict) { "beat" -> "Beat"; "lagged" -> "Lagged"; else -> "Matched" }
            val text = if (m.verdict == "matched") "Matched the S&P 500 today (${StockFormat.pct(m.portfolioPct)} vs ${StockFormat.pct(m.spyPct)})"
                else "$word the S&P 500 by ${String.format(java.util.Locale.US, "%.2f", kotlin.math.abs(m.vsSpyPts))} pts (${StockFormat.pct(m.portfolioPct)} vs ${StockFormat.pct(m.spyPct)})"
            Text(text, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = upDown(m.vsSpyPts), style = Num, modifier = Modifier.padding(top = 4.dp))
        }
    }
}

@Composable
private fun AttributionCard(list: List<StAttribution>) {
    var period by rememberSaveable { mutableStateOf(list.first().period) }
    val a = list.firstOrNull { it.period == period } ?: list.first()
    InsightCard("Attribution", "attribution", trailing = a.portfolioPct?.let { "Portfolio " + StockFormat.arrowPct(it) }) {
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            list.forEach { x -> Chip(when (x.period) { "today" -> "Today"; "mtd" -> "MTD"; "ytd" -> "YTD"; else -> x.label }, x.period == a.period) { period = x.period } }
        }
        Row(Modifier.fillMaxWidth().padding(top = 4.dp)) {
            Caption("Holding", ); Spacer(Modifier.weight(1f))
            Text("$", Modifier.width(92.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End)
            Text("Pts", Modifier.width(72.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End)
            Text("Return", Modifier.width(76.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End)
        }
        if (a.contributors.isEmpty() && a.detractors.isEmpty()) Caption("Nothing moved yet.")
        if (a.contributors.isNotEmpty()) { Caption("Top contributors", SideCarColors.Ok); a.contributors.forEach { ContributionRow(it) } }
        if (a.detractors.isNotEmpty()) { Caption("Top detractors", SideCarColors.Alert); a.detractors.forEach { ContributionRow(it) } }
        Caption("Points = share of the portfolio's move (weight × return). Periods use today's holdings at past prices.")
    }
}

@Composable
private fun ContributionRow(c: StContribution) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(c.symbol, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            Text(listOfNotNull(c.name, c.weight?.let { "wt " + StockFormat.weight(it) }).joinToString(" · "), fontSize = 12.sp, color = SideCarColors.Muted,
                maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        NumText(StockFormat.signedWhole(c.dollars), Modifier.width(92.dp), color = upDown(c.dollars))
        NumText((if (c.points > 0) "▲" else if (c.points < 0) "▼" else "") + String.format(java.util.Locale.US, "%+.2f", c.points), Modifier.width(72.dp), color = upDown(c.points))
        NumText(StockFormat.pct(c.changePct).ifBlank { "--" }, Modifier.width(76.dp), color = upDown(c.changePct))
    }
}

/** Horizontal weight bars (sectors, asset classes). */
@Composable
internal fun WeightBars(items: List<StWeight>, max: Int = 10) {
    val top = items.maxOfOrNull { it.weight }?.coerceAtLeast(1.0) ?: 1.0
    items.take(max).forEach { w ->
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(w.name, Modifier.width(150.dp), fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Box(Modifier.weight(1f).height(14.dp).background(SideCarColors.PanelBorder)) {
                Box(Modifier.fillMaxWidth((w.weight / top).toFloat().coerceIn(0.01f, 1f)).height(14.dp).background(SideCarColors.Teal))
            }
            NumText(StockFormat.weight(w.weight), Modifier.width(64.dp), size = 14.sp)
        }
    }
    if (items.size > max) Caption("+ ${items.size - max} more")
}

@Composable
private fun KeyFigure(label: String, value: String, modifier: Modifier, color: Color = Color.White) {
    Column(modifier) {
        Caption(label)
        NumText(value, color = color, size = 16.sp, weight = FontWeight.SemiBold, align = TextAlign.Start)
    }
}

@Composable
private fun ExposureCard(ins: StInsights) {
    val e = ins.exposure ?: return
    InsightCard("Exposure & risk", "exposure") {
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Beta vs S&P", e.beta?.let { String.format(java.util.Locale.US, "%.2f", it) } ?: "--", Modifier.weight(1f))
            KeyFigure("Volatility (1Y)", StockFormat.weight(e.volatility), Modifier.weight(1f))
            KeyFigure("From 52-wk high", e.drawdownPct?.let { if (it < 0) "▼ " + StockFormat.weight(it) else "At high" } ?: "--", Modifier.weight(1f), upDown(e.drawdownPct))
        }
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Top 5 weight", StockFormat.weight(e.top5Weight), Modifier.weight(1f))
            KeyFigure("Cash", StockFormat.weight(e.cashPct), Modifier.weight(1f))
            KeyFigure("Fixed income", StockFormat.weight(e.fixedPct), Modifier.weight(1f))
        }
        if (e.top5.isNotEmpty()) Caption("Top 5: " + e.top5.joinToString(", "))
        if (e.sectors.isNotEmpty()) {
            Text("Sectors", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            WeightBars(e.sectors)
            if (e.sectorsKnown < e.stocks) Caption("Sector known for ${e.sectorsKnown} of ${e.stocks} stocks so far (fundamentals still loading).")
        }
        if (e.clusters.isNotEmpty()) {
            // Exposure, not a risk warning: neutral colours, no ⚠.
            Text("Holdings that move together (exposure)", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            e.clusters.forEach { c ->
                Row(Modifier.fillMaxWidth()) {
                    Column(Modifier.weight(1f)) {
                        Text(c.label, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                        Caption(c.symbols.joinToString(", ") + " · avg correlation " + String.format(java.util.Locale.US, "%.2f", c.correlation))
                    }
                    NumText(StockFormat.weight(c.weight), Modifier.width(64.dp))
                }
            }
        }
        ins.concentration.forEach { Text("⚠ ${it.symbol} is ${StockFormat.weight(it.weight, 0)} of ${it.portfolio ?: "everything"}", fontSize = 14.sp, color = SideCarColors.Amber) }
        LargeFundNotes(ins.largeFunds, ofThisAccount = false)
        if (e.highDate != null && (e.drawdownPct ?: 0.0) < 0) Caption("52-week high on ${StockFormat.date(e.highDate)} (today's holdings at past prices).")
    }
}

@Composable
private fun IncomeCard(ins: StInsights) {
    val i = ins.income ?: return
    InsightCard("Income", "income") {
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Next 30 days", StockFormat.whole(i.next30), Modifier.weight(1f))
            KeyFigure("Next 90 days", StockFormat.whole(i.next90), Modifier.weight(1f))
            KeyFigure("Forward annual", StockFormat.whole(i.forwardAnnual), Modifier.weight(1f))
        }
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("TTM yield", StockFormat.weight(i.ttmYieldPct, 2), Modifier.weight(1f))
            KeyFigure("Forward yield", StockFormat.weight(i.forwardYieldPct, 2), Modifier.weight(1f))
            KeyFigure("Trailing 12 mo", StockFormat.whole(i.trailing12), Modifier.weight(1f))
        }
        val summary = ins.maturitySummary
        if (summary != null) {
            MaturitySummaryLine(summary, "landing")
            if (i.maturingNext90 > 0) Caption("Principal coming back is not counted as income.")
        } else if (i.maturingNext90 > 0) Caption("CD / bond principal maturing in 90 days: ${StockFormat.whole(i.maturingNext90)} (not counted as income).", SideCarColors.Amber)
        // With the collapsed maturities line, the per-CD maturity rows are left out of the payments list.
        val upcoming = if (summary != null) i.upcoming.filter { it.kind != "maturity" } else i.upcoming
        if (upcoming.isNotEmpty()) {
            Text("Upcoming payments", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            upcoming.take(10).forEach { u ->
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    NumText(StockFormat.date(u.date), Modifier.width(76.dp), size = 14.sp, align = TextAlign.Start)
                    Column(Modifier.weight(1f)) {
                        Text(u.symbol + when (u.kind) { "maturity" -> " matures"; "coupon" -> " coupon"; else -> "" }, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                        Caption(listOfNotNull(when (u.kind) {
                                "dividend" -> "${StockFormat.money(u.perShare)}/sh"
                                "coupon" -> "Coupon " + String.format(java.util.Locale.US, "%.3f", u.perShare).trimEnd('0').trimEnd('.') + "% of face"
                                "maturity" -> "principal"
                                else -> u.kind
                            },
                            u.exDate?.let { "ex " + StockFormat.date(it) }, if (u.estimated) "est." else null).joinToString(" · "))
                    }
                    NumText(StockFormat.money(u.amount), Modifier.width(100.dp), size = 14.sp)
                }
            }
        }
        Caption("Dividend data for ${i.covered} of ${i.stocks} stocks / ETFs. Estimates follow each payer's recent pattern.")
    }
}

@Composable
private fun CalendarCard(ins: StInsights) {
    val summary = ins.maturitySummary
    // With the collapsed maturities line (at the top), the per-CD maturity items are left out.
    val cal = (ins.calendar ?: return).let { all -> if (summary != null) all.filter { it.kind != "maturity" } else all }
    InsightCard("Calendar", "calendar", trailing = if (cal.isEmpty()) null else "${cal.size}") {
        if (summary != null) MaturitySummaryLine(summary, "calendar")
        if (cal.isEmpty()) Caption("Nothing in the next 30 days.")
        // The next 7 days show; the rest folds into "See N more" (open / closed remembered for the app session).
        val cutoff = java.time.LocalDate.now().plusDays(7)
        fun near(d: String) = runCatching { !java.time.LocalDate.parse(d.take(10)).isAfter(cutoff) }.getOrDefault(true)
        val soon = cal.filter { near(it.date) }
        val later = cal.filterNot { near(it.date) }
        var more by remember { mutableStateOf(CalendarMemory.more) }
        @Composable
        fun Days(part: List<app.sidecarmonitor.data.StCalendarItem>) = part.groupBy { it.date }.entries.forEach { (date, items) ->
            Text(StockFormat.date(date) + runCatching { " · " + java.time.LocalDate.parse(date.take(10)).dayOfWeek.getDisplayName(java.time.format.TextStyle.SHORT, java.util.Locale.US) }.getOrDefault(""),
                fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            items.forEach { c ->
                val icon = when (c.kind) { "earnings" -> "📊"; "exdiv" -> "💵"; "maturity" -> "⏳"; "holiday" -> "🚫"; "earlyclose" -> "⏰"; else -> "•" }
                Text("$icon ${c.text}" + (c.detail?.let { " · $it" } ?: ""), fontSize = 14.sp,
                    color = if (c.kind == "maturity" && c.text.startsWith("Matured")) SideCarColors.Amber else Color.White)
            }
        }
        if (cal.isNotEmpty() && soon.isEmpty()) Caption("Nothing in the next 7 days.")
        Days(soon)
        if (later.isNotEmpty()) {
            if (more) Days(later.take(60))
            Text(if (more) "See less" else "See ${later.size} more", Modifier.heightIn(min = 44.dp).clickable { more = !more; CalendarMemory.more = more }.padding(vertical = 12.dp),
                fontSize = 14.sp, color = SideCarColors.Cobalt, fontWeight = FontWeight.SemiBold)
        }
    }
}

/** Calendar items after the next 7 days are shown, for the app session. */
private object CalendarMemory { var more = false }

@Composable
private fun MonitorCard(ins: StInsights, onWorkStream: (() -> Unit)?, onOpen: ((String, String?) -> Unit)?) {
    val m = ins.monitor ?: return
    InsightCard("Position monitor", "monitor", trailing = "${m.monitored} monitored") {
        if (!m.enabled) Caption("The monitor is off on the kiosk.")
        else Caption("${m.turnsToday} of ${m.dailyTurns} looks used today" + (m.lastSweep?.let { " · last sweep $it" } ?: ""))
        if (m.monitored == 0) Caption("Turn Monitor on for a holding (its detail page) to have SideCar watch it.")
        // Each monitored holding: symbol (opens it), name / accounts, reviewed, sensitivity, next check, the last look.
        m.monitoredList.forEach { h ->
            Column(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Chip("◉ ${h.symbol}", color = SideCarColors.Cobalt) { onOpen?.invoke(h.symbol, h.portfolioId) }
                    val label = listOfNotNull(h.name?.takeIf { it.isNotBlank() && !it.equals(h.symbol, ignoreCase = true) }, h.accounts.joinToString(", ").ifBlank { null }).joinToString(" · ")
                    if (label.isNotBlank()) Text(label, Modifier.weight(1f), fontSize = 13.sp, color = SideCarColors.Muted)
                }
                Caption(listOfNotNull(
                    h.lastReviewed?.let { "Reviewed " + (asOf(it)?.removePrefix("as of ") ?: it) } ?: if (h.hasFile) "Not reviewed yet" else "Setup pending (no position file yet)",
                    h.sensitivity?.let { "sensitivity " + "%.2f".format(it).trimEnd('0').trimEnd('.') }).joinToString(" · "))
                h.nextCheck?.takeIf { it.isNotBlank() }?.let { TickerText("Next check: $it", fontSize = 13.sp, color = SideCarColors.Muted) }
                h.lastLook?.let { Caption("Last look" + (h.lastLookAt?.let { at -> " " + (asOf(at)?.removePrefix("as of ") ?: "") } ?: "") + ": $it") }
            }
        }
        m.empty?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
        if (m.runs.isNotEmpty()) {
            Text("Recent looks", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            m.runs.take(10).forEach { r ->
                val published = r.card.isNotBlank() && r.card != "none" && !r.card.endsWith("activity")
                val text = listOfNotNull(asOf(r.at)?.removePrefix("as of "), r.symbols.take(4).joinToString(", ") + (if (r.symbols.size > 4) " +${r.symbols.size - 4}" else ""), r.kind,
                    if (r.result == "ok") (if (r.card.isBlank() || r.card == "none") "nothing published" else r.card.replace("→activity", " (in Activity)")) else r.result,
                    r.title.ifBlank { null }).joinToString(" · ")
                Text(text, Modifier.fillMaxWidth().then(if (published && onWorkStream != null) Modifier.heightIn(min = 44.dp).clickable(onClick = onWorkStream) else Modifier).padding(vertical = 4.dp),
                    fontSize = 13.sp, color = when { r.result.startsWith("error") -> SideCarColors.Amber; published -> SideCarColors.Cobalt; else -> SideCarColors.Muted })
            }
        } else if (m.empty == null && m.monitoredList.isEmpty()) {
            if (m.items.isEmpty() && m.monitored > 0) Caption("No findings in the last two weeks.")
            m.items.forEach { f ->
            Column(Modifier.fillMaxWidth().then(if (onWorkStream != null) Modifier.clickable(onClick = onWorkStream) else Modifier).padding(vertical = 4.dp)) {
                TickerText(f.title, fontSize = 14.sp)
                Caption(listOfNotNull(asOf(f.at)?.removePrefix("as of "), f.card.takeIf { it.isNotBlank() && it != "none" }, f.symbols.take(4).joinToString(", ").ifBlank { null }).joinToString(" · "))
            }
            }
        }
        if (onWorkStream != null && (m.items.isNotEmpty() || m.runs.any { it.card.isNotBlank() && it.card != "none" })) Chip("Open Workstream", onClick = onWorkStream)
    }
}

@Composable
private fun PerformanceCard(ins: StInsights) {
    val p = ins.performance ?: return
    InsightCard("Performance", "performance") {
        PerfTable(p.rows + listOfNotNull(p.spy))
        Caption("% only. " + p.basis)
    }
}

/** Rows of Today / MTD / YTD / 1Y / from-high, in %. The last row is the S&P when present. */
@Composable
internal fun PerfTable(rows: List<StPerfRow>) {
    Row(Modifier.horizontalScroll(rememberScrollState())) {
        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Row {
                Text("", Modifier.width(130.dp))
                listOf("Today", "MTD", "YTD", "1Y", "From high").forEach { Text(it, Modifier.width(76.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End) }
            }
            rows.forEach { r ->
                val spy = r.name.contains("S&P")
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(r.name, Modifier.width(130.dp), fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                        color = if (spy) SideCarColors.Muted else Color.White, fontWeight = if (spy) FontWeight.Normal else FontWeight.SemiBold)
                    listOf(r.today, r.mtd, r.ytd, r.y1).forEach { v -> NumText(StockFormat.pct(v).ifBlank { "--" }, Modifier.width(76.dp), color = upDown(v), size = 14.sp) }
                    NumText(r.drawdownPct?.let { StockFormat.weight(it) } ?: "--", Modifier.width(76.dp), color = if ((r.drawdownPct ?: 0.0) < 0) SideCarColors.Alert else SideCarColors.Muted, size = 14.sp)
                }
            }
        }
    }
}

/** An older kiosk without the new panels: the old movers and concentration warnings. */
@Composable
private fun LegacyMovers(ins: StInsights) {
    if (ins.up.isEmpty() && ins.down.isEmpty() && ins.concentration.isEmpty() && ins.maturities.isEmpty()) return
    InsightCard("Movers", "legacy") {
        (ins.up + ins.down).forEach { m ->
            Row(Modifier.fillMaxWidth()) {
                Text(m.symbol, Modifier.width(72.dp), fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
                Text(m.description ?: "", Modifier.weight(1f), fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                NumText(StockFormat.arrowPct(m.changePct), color = upDown(m.changePct))
            }
        }
        ins.concentration.forEach { Text("⚠ ${it.symbol} is ${StockFormat.weight(it.weight, 0)} of ${it.portfolio ?: "everything"}", fontSize = 14.sp, color = SideCarColors.Amber) }
        LargeFundNotes(ins.largeFunds, ofThisAccount = false)
        val summary = ins.maturitySummary
        if (summary != null) MaturitySummaryLine(summary, "legacy")
        else ins.maturities.forEach { Text("⏳ ${it.name ?: it.symbol}: ${it.note ?: ""} (${StockFormat.date(it.date)})", fontSize = 13.sp, color = if (it.days < 0) SideCarColors.Amber else SideCarColors.Muted) }
    }
}

// ---- Account detail ----

/** The one-line strip on a drilled-down account: today vs the S&P plus this account's day and unrealized G/L. */
@Composable
fun AccountStrip(p: StPortfolio, spyPct: Double?) {
    val parts = listOfNotNull(
        "Today " + StockFormat.arrowPct(p.dayChangePct) + (spyPct?.let { " vs S&P " + StockFormat.pct(it) } ?: ""),
        "Day " + StockFormat.signedMoney(p.dayChange),
        p.gain?.let { "G/L " + StockFormat.signedMoney(it) },
    )
    Text(parts.joinToString("  ·  "), Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(horizontal = 12.dp, vertical = 8.dp),
        fontSize = 13.sp, color = upDown(p.dayChange), style = Num, maxLines = 1, overflow = TextOverflow.Ellipsis)
}

/** The account's summary header: market value (masked), day change, unrealized G/L, yield, cash %. */
@Composable
fun AccountSummary(p: StPortfolio) {
    val priced = p.holdings.any { it.value != null }
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Caption("Market value")
        NumText(if (priced) total(p.value) else "--", size = 28.sp, weight = FontWeight.SemiBold, align = TextAlign.Start)
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Day change", if (priced) StockFormat.change(p.dayChange, p.dayChangePct) else "--", Modifier.weight(1f), upDown(p.dayChange))
            KeyFigure("Unrealized G/L", p.gain?.let { StockFormat.change(it, p.gainPct) } ?: "--", Modifier.weight(1f), upDown(p.gain))
        }
        Row(Modifier.fillMaxWidth()) {
            // The account's total cost is masked like its value (value = cost + unrealized G/L would give it away).
            KeyFigure("Cost basis", total(p.cost), Modifier.weight(1f))
            KeyFigure("Yield", StockFormat.weight(p.insights?.income?.yieldPct, 2), Modifier.weight(1f))
            KeyFigure("Cash", StockFormat.weight(p.allocation?.cashPct), Modifier.weight(1f))
        }
        p.insights?.let { a ->
            Caption(listOfNotNull(a.beta?.let { "Beta " + String.format(java.util.Locale.US, "%.2f", it) }, a.volatility?.let { "Volatility " + StockFormat.weight(it) },
                a.income?.annual?.takeIf { it > 0 }?.let { "Annual income " + StockFormat.whole(it) }).joinToString(" · ").ifBlank { " " })
        }
        if (!LocalReveal.current.on && priced) Caption("Market value is hidden: tap the eye to show it for 5 minutes.")
    }
}

/** Allocation (asset class and sector), income by holding, vs the S&P and the CD ladder. */
@Composable
fun AccountPanels(p: StPortfolio, onOpen: (String) -> Unit) {
    val a: StAccountInsights = p.insights ?: return
    if (a.assetClasses.isNotEmpty() || a.sectors.isNotEmpty()) InsightCard("Allocation", "acct-alloc") {
        if (a.assetClasses.isNotEmpty()) { Text("Asset class", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold); WeightBars(a.assetClasses) }
        if (a.sectors.isNotEmpty()) { Text("Sector", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp)); WeightBars(a.sectors) }
    }
    if (a.performance != null) InsightCard("Performance vs S&P 500", "acct-perf") {
        PerfTable(listOfNotNull(a.performance, a.spy))
        Caption("% only · today's holdings at past prices")
    }
    val inc = a.income
    if (inc != null && inc.holdings.any { it.annual != null || it.nextExDate != null }) InsightCard("Income by holding", "acct-income",
        trailing = StockFormat.whole(inc.annual) + "/yr" + (inc.yieldPct?.let { " · " + StockFormat.weight(it, 2) } ?: "")) {
        Row(Modifier.fillMaxWidth()) {
            Caption("Holding"); Spacer(Modifier.weight(1f))
            Text("Annual", Modifier.width(84.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End)
            Text("Yield", Modifier.width(64.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End)
            Text("Next ex", Modifier.width(76.dp), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = TextAlign.End)
        }
        inc.holdings.filter { it.annual != null || it.nextExDate != null }.sortedByDescending { it.annual ?: 0.0 }.forEach { h ->
            Row(Modifier.fillMaxWidth().heightIn(min = 36.dp).clickable { onOpen(h.symbol) }, verticalAlignment = Alignment.CenterVertically) {
                Text(p.holdings.firstOrNull { it.symbol == h.symbol }?.title ?: h.symbol, Modifier.weight(1f), fontSize = 14.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                NumText(StockFormat.whole(h.annual), Modifier.width(84.dp), size = 14.sp)
                NumText(StockFormat.weight(h.yieldPct, 2), Modifier.width(64.dp), size = 14.sp)
                NumText(h.nextExDate?.let { StockFormat.date(it) + if (h.nextExEstimated) "*" else "" } ?: "--", Modifier.width(76.dp), size = 14.sp)
            }
        }
        Caption("Dividends at the current rate; CDs / bonds at their coupon. * estimated ex-date.")
    }
    if (a.ladder.isNotEmpty() || a.maturities != null) InsightCard("CD & bond ladder", "acct-ladder") {
        a.maturities?.let { MaturitySummaryLine(it, "acct") }
        if (a.ladder.isNotEmpty()) Ladder(a.ladder)
    }
}

@Composable
private fun Ladder(rungs: List<StLadderRung>) {
    val max = rungs.maxOf { it.face }.coerceAtLeast(1.0)
    rungs.forEach { r ->
        val label = if (r.bucket.length == 7) runCatching { java.time.YearMonth.parse(r.bucket).format(java.time.format.DateTimeFormatter.ofPattern("MMM yyyy", java.util.Locale.US)) }.getOrDefault(r.bucket) else r.bucket
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(label, Modifier.width(84.dp), fontSize = 14.sp, color = if (r.bucket == "Matured") SideCarColors.Amber else Color.White)
            Box(Modifier.weight(1f).height(18.dp).background(SideCarColors.PanelBorder)) {
                Box(Modifier.fillMaxWidth((r.face / max).toFloat().coerceIn(0.02f, 1f)).height(18.dp).background(if (r.bucket == "Matured") SideCarColors.Amber else SideCarColors.Cobalt))
            }
            NumText(StockFormat.whole(r.face), Modifier.width(92.dp), size = 14.sp)
            NumText(r.averageRate?.let { StockFormat.weight(it, 2) } ?: "--", Modifier.width(60.dp), size = 14.sp)
        }
        r.holdings.forEach { h ->
            Caption("   ${h.name ?: h.symbol} · ${StockFormat.date(h.maturity)} · ${h.rate?.let { StockFormat.weight(it, 2) } ?: "--"} · ${StockFormat.whole(h.face)} face")
        }
    }
    Caption("Face value by maturity; the rate is face-weighted.")
}

// ---- Holding detail ----

/** A 52-week range bar with the current price marked. */
@Composable
internal fun RangeBar(low: Double?, high: Double?, last: Double?) {
    if (low == null || high == null || last == null || high <= low) return
    val f = ((last - low) / (high - low)).toFloat().coerceIn(0f, 1f)
    Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Caption("52-week range")
        Canvas(Modifier.fillMaxWidth().height(16.dp)) {
            val y = size.height / 2
            drawLine(SideCarColors.PanelBorder, Offset(0f, y), Offset(size.width, y), 6.dp.toPx())
            drawLine(SideCarColors.Teal, Offset(0f, y), Offset(size.width * f, y), 6.dp.toPx())
            drawCircle(Color.White, 7.dp.toPx(), Offset(size.width * f, y))
        }
        Row(Modifier.fillMaxWidth()) {
            NumText(StockFormat.money(low), size = 12.sp, color = SideCarColors.Muted, align = TextAlign.Start)
            Spacer(Modifier.weight(1f))
            NumText(StockFormat.money(last) + " · " + String.format(java.util.Locale.US, "%.0f%% of range", f * 100), size = 12.sp)
            Spacer(Modifier.weight(1f))
            NumText(StockFormat.money(high), size = 12.sp, color = SideCarColors.Muted)
        }
    }
}

/** Key stats: market cap, P/E, dividend yield, beta, average volume, next earnings, ex-dividend, sector, 52-week range. */
@Composable
fun KeyStats(stats: StStats?, q: StQuote?) {
    InsightCard("Key stats", "keystats", trailing = stats?.sector) {
        RangeBar(stats?.week52Low ?: q?.week52Low, stats?.week52High ?: q?.week52High, q?.last)
        val rows = listOf(
            "Market cap" to (stats?.marketCap?.takeIf { it > 0 }?.let { StockFormat.cap(it) } ?: "—"),
            "P/E" to (stats?.pe?.let { String.format(java.util.Locale.US, "%.1f", it) } ?: "--"),
            "Dividend yield" to (stats?.dividendYieldPct?.let { StockFormat.weight(it, 2) + (stats.annualDividend?.let { a -> " (${StockFormat.money(a)}/yr)" } ?: "") } ?: "--"),
            "Beta" to (stats?.beta?.let { String.format(java.util.Locale.US, "%.2f", it) } ?: "--"),
            "Avg volume" to StockFormat.volume(stats?.averageVolume ?: q?.averageVolume),
            "Next earnings" to (stats?.nextEarnings?.let { StockFormat.date(it) } ?: "--"),
            "Ex-dividend" to (stats?.nextExDate?.let { StockFormat.date(it) + (stats.nextExAmount?.let { a -> " · ${StockFormat.money(a)}" } ?: "") + if (stats.nextExEstimated) " (est.)" else "" } ?: "--"),
        )
        rows.chunked(2).forEach { pair ->
            Row(Modifier.fillMaxWidth()) { pair.forEach { (l, v) -> KeyFigure(l, v, Modifier.weight(1f)) }; if (pair.size == 1) Spacer(Modifier.weight(1f)) }
        }
        if (stats == null) Caption("Fundamentals aren't available for this symbol (or the kiosk needs an update).")
        else stats.fundamentalsAsOf?.let { Caption("Fundamentals: Tradier · " + (asOf(it) ?: it)) }
    }
}

/** Your position: shares, average cost, market value, unrealized G/L, weight in the account and overall. */
@Composable
fun PositionCard(h: StHolding, weightOverall: Double?) {
    InsightCard("Your position", "position") {
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Shares", StockFormat.shares(h.shares), Modifier.weight(1f))
            KeyFigure("Average cost", h.costPerShare?.let { StockFormat.unitCost(h.kind, it) } ?: "Not set", Modifier.weight(1f))
        }
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Market value", StockFormat.money(h.value), Modifier.weight(1f))
            KeyFigure("Cost basis", h.costBasis?.let { StockFormat.money(it) } ?: "--", Modifier.weight(1f))
        }
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Day change", h.dayChange?.let { StockFormat.change(it, h.changePct) } ?: "--", Modifier.weight(1f), upDown(h.dayChange))
            KeyFigure("Unrealized G/L", h.gain?.let { StockFormat.change(it, h.gainPct) } ?: "--", Modifier.weight(1f), upDown(h.gain))
        }
        Row(Modifier.fillMaxWidth()) {
            KeyFigure("Weight (account)", StockFormat.weight(h.weight), Modifier.weight(1f))
            KeyFigure("Weight (all)", StockFormat.weight(weightOverall), Modifier.weight(1f))
        }
        if (h.acquired != null) Caption("Acquired ${StockFormat.date(h.acquired)}")
        if (!h.note.isNullOrBlank()) Caption(h.note)
    }
}

/**
 * The price chart: the line, yesterday's close (dashed, 1D) and your cost per share (dotted amber); tap or drag to read
 * a point's price and time.
 */
@Composable
fun InteractiveChart(points: List<StPoint>, prevClose: Double?, costPerShare: Double?, range: String, modifier: Modifier) {
    var sel by remember(points) { mutableStateOf<Int?>(null) }
    val values = points.map { it.p }
    if (values.size < 2) return
    val ref = if (range == "1d") prevClose ?: values.first() else values.first()
    val color = if (values.last() >= ref) SideCarColors.Ok else SideCarColors.Alert
    Column(modifier) {
        val i = sel
        val label = if (i != null) {
            val p = points[i]
            val time = p.t.replace('T', ' ').let { if (range == "1d") it.drop(11).take(5) else StockFormat.date(it) }
            "$time · ${StockFormat.money(p.p)} · ${StockFormat.pct((p.p - ref) / ref * 100)}"
        } else "Tap or drag the chart to read a price"
        NumText(label, size = 13.sp, color = if (i != null) Color.White else SideCarColors.Muted, align = TextAlign.Start)
        Canvas(Modifier.fillMaxWidth().weight(1f).padding(vertical = 6.dp)
            .pointerInput(points) { detectTapGestures { o -> sel = ((o.x / size.width) * (values.size - 1)).toInt().coerceIn(0, values.size - 1) } }
            .pointerInput(points) {
                detectDragGestures(onDragEnd = {}) { change, _ ->
                    sel = ((change.position.x / size.width) * (values.size - 1)).toInt().coerceIn(0, values.size - 1)
                }
            }) {
            val extras = listOfNotNull(if (range == "1d") prevClose else null, costPerShare?.takeIf { c -> c in (values.min() * 0.7)..(values.max() * 1.3) })
            val all = values + extras
            val min = all.min()
            val max = all.max()
            val span = if (max - min > 0) max - min else maxOf(1.0, kotlin.math.abs(max) * 0.01)
            fun y(v: Double) = (size.height * (1 - (v - min) / span)).toFloat()
            fun x(k: Int) = size.width * k / (values.size - 1)
            if (range == "1d" && prevClose != null) drawLine(SideCarColors.Muted, Offset(0f, y(prevClose)), Offset(size.width, y(prevClose)), 1.dp.toPx(),
                pathEffect = PathEffect.dashPathEffect(floatArrayOf(10f, 8f)))
            val cost = costPerShare?.takeIf { it in extras }
            if (cost != null) drawLine(SideCarColors.Amber, Offset(0f, y(cost)), Offset(size.width, y(cost)), 1.dp.toPx(),
                pathEffect = PathEffect.dashPathEffect(floatArrayOf(3f, 6f)))
            val path = Path()
            values.forEachIndexed { k, v -> if (k == 0) path.moveTo(x(k), y(v)) else path.lineTo(x(k), y(v)) }
            drawPath(path, color, style = Stroke(width = 2.dp.toPx(), join = StrokeJoin.Round))
            sel?.let { k ->
                drawLine(Color.White.copy(alpha = 0.6f), Offset(x(k), 0f), Offset(x(k), size.height), 1.dp.toPx())
                drawCircle(Color.White, 4.dp.toPx(), Offset(x(k), y(values[k])))
            }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            NumText("Low ${StockFormat.num(values.min())}", size = 12.sp, color = SideCarColors.Muted, align = TextAlign.Start)
            NumText("High ${StockFormat.num(values.max())}", size = 12.sp, color = SideCarColors.Muted, align = TextAlign.Start)
            if (range == "1d" && prevClose != null) Text("- - prev close", fontSize = 12.sp, color = SideCarColors.Muted)
            if (costPerShare != null && costPerShare in (values.min() * 0.7)..(values.max() * 1.3)) Text("··· your cost", fontSize = 12.sp, color = SideCarColors.Amber)
        }
    }
}
