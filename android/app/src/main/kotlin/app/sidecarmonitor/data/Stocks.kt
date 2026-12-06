package app.sidecarmonitor.data

import kotlinx.serialization.Serializable

// Stocks, as served by the kiosk's gateway (Services/Gateway.Stocks.cs). The Tradier token never leaves the kiosk:
// the phone only sees market data and your own portfolios. All figures are worked out on the kiosk (StockMath).

@Serializable
data class StMarket(val state: String = "", val description: String = "", val nextChange: String = "", val nextState: String = "", val date: String = "")

@Serializable
data class StTotals(
    val value: Double = 0.0, val dayChange: Double = 0.0, val dayChangePct: Double? = null,
    val cost: Double? = null, val gain: Double? = null, val gainPct: Double? = null,
    val priced: Int = 0, val unpriced: Int = 0, val costCovered: Int = 0,
)

@Serializable
data class StMover(
    val symbol: String = "", val description: String? = null, val last: Double? = null, val change: Double? = null,
    val changePct: Double? = null, val dayChange: Double? = null, val value: Double? = null,
)

@Serializable
data class StConcentration(val portfolio: String? = null, val symbol: String = "", val weight: Double = 0.0)

/** How much of the value is cash and fixed income (percent, null when nothing is priced). */
@Serializable
data class StAllocation(val cashPct: Double? = null, val fixedPct: Double? = null, val cash: Double? = null, val fixed: Double? = null)

/** A CD / bond maturing within 60 days (or already matured: days < 0). */
@Serializable
data class StMaturity(val symbol: String = "", val name: String? = null, val date: String = "", val days: Int = 0, val value: Double? = null, val note: String? = null)

@Serializable
data class StInsights(val up: List<StMover> = emptyList(), val down: List<StMover> = emptyList(), val concentration: List<StConcentration> = emptyList(),
                      val allocation: StAllocation? = null, val maturities: List<StMaturity> = emptyList())

@Serializable
data class StPortfolioCard(
    val id: String = "", val name: String = "", val value: Double = 0.0, val dayChange: Double = 0.0, val dayChangePct: Double? = null,
    val gain: Double? = null, val gainPct: Double? = null, val sparkline: List<Double?> = emptyList(),
    val topMovers: List<StMover> = emptyList(), val holdingsCount: Int = 0, val priced: Int = 0,
)

@Serializable
data class StocksInfo(
    val available: Boolean = false, val connected: Boolean = false, val hasToken: Boolean = false, val problem: String? = null,
    val asOf: String? = null, val market: StMarket? = null, val totals: StTotals = StTotals(), val insights: StInsights = StInsights(),
    val portfolios: List<StPortfolioCard> = emptyList(),
)

@Serializable
data class StHolding(
    val symbol: String = "", val description: String? = null, val type: String? = null,
    val last: Double? = null, val prevClose: Double? = null, val change: Double? = null, val changePct: Double? = null,
    val dayChange: Double? = null, val value: Double? = null, val gain: Double? = null, val gainPct: Double? = null, val weight: Double? = null,
    val shares: Double = 0.0, val costPerShare: Double? = null, val costBasis: Double? = null, val acquired: String? = null, val note: String? = null,
    // Kinds: "stock" (quoted) or the manual ones "cash" (shares = amount), "fixed" (shares = face value, price = % of par)
    // and "other" (price per share); manual prices are "as of" a date and don't move during the day.
    val kind: String = "stock", val manual: Boolean = false, val name: String? = null, val price: Double? = null, val asOf: String? = null,
    val faceValue: Double? = null, val maturity: String? = null, val rate: Double? = null, val daysToMaturity: Int? = null, val maturityNote: String? = null,
    // Position monitoring: on for this holding, and whether its kind can be (stocks, ETFs, CDs / bonds).
    val monitor: Boolean = false, val canMonitor: Boolean = false,
) {
    /** What to call it: a manual holding's name (or CUSIP / symbol when its key isn't made up). */
    val title: String get() = when {
        !manual -> symbol
        kind == "cash" -> name?.takeIf { it.isNotBlank() && it != "--" } ?: "Cash"
        symbol.startsWith("FI-") || symbol.startsWith("OT-") -> name ?: symbol
        else -> symbol
    }
    val matured: Boolean get() = (daysToMaturity ?: 0) < 0
}

@Serializable
data class StPortfolio(
    val id: String = "", val name: String = "", val asOf: String? = null, val connected: Boolean = false, val problem: String? = null,
    val market: StMarket? = null, val value: Double = 0.0, val dayChange: Double = 0.0, val dayChangePct: Double? = null,
    val cost: Double? = null, val gain: Double? = null, val gainPct: Double? = null, val sparkline: List<Double?> = emptyList(),
    val concentration: List<StConcentration> = emptyList(), val holdings: List<StHolding> = emptyList(), val allocation: StAllocation? = null,
)

@Serializable
data class StQuote(
    val symbol: String = "", val description: String = "", val type: String = "", val exchange: String = "",
    val last: Double? = null, val change: Double? = null, val changePct: Double? = null, val prevClose: Double? = null,
    val open: Double? = null, val high: Double? = null, val low: Double? = null, val volume: Long? = null, val averageVolume: Long? = null,
    val week52High: Double? = null, val week52Low: Double? = null, val bid: Double? = null, val ask: Double? = null, val tradeTime: String? = null,
)

@Serializable
data class StQuoteInfo(val ok: Boolean = false, val quote: StQuote? = null, val problem: String? = null, val error: String? = null)

@Serializable
data class StPoint(val t: String = "", val p: Double = 0.0)

@Serializable
data class StChart(val ok: Boolean = false, val symbol: String = "", val range: String = "", val problem: String? = null,
                   val prevClose: Double? = null, val points: List<StPoint> = emptyList())

@Serializable
data class StSecurity(val symbol: String = "", val description: String = "", val type: String = "", val exchange: String = "")

@Serializable
data class StLookup(val ok: Boolean = false, val error: String? = null, val results: List<StSecurity> = emptyList())

/** An imported row for review (the kiosk parsed it and checked the symbol); include/flag are the kiosk's defaults. */
@Serializable
data class StReviewRow(
    val symbol: String = "", val description: String? = null, val shares: Double? = null, val costPerShare: Double? = null,
    val totalCost: Double? = null, val isCash: Boolean = false, val account: String? = null, val known: Boolean? = null,
    val include: Boolean = false, val flag: String? = null, val picture: Int = 0,
    val kind: String = "stock", val price: Double? = null, val value: Double? = null, val maturity: String? = null, val rate: Double? = null,
)

/** One screenshot's result in a multi-picture import (`error` when it couldn't be read; the rest still count). */
@Serializable
data class StPicture(val attachment: String = "", val picture: Int = 0, val read: Int = 0, val added: Int = 0, val duplicates: Int = 0, val error: String? = null)

/**
 * The kiosk's parsed import for review. `pictures` is only there from a kiosk that merges several screenshots;
 * `offline` (never sent) marks "the kiosk was out of reach" so a multi-picture read can stop and keep the rest.
 */
@Serializable
data class StReview(val ok: Boolean = false, val error: String? = null, val format: String = "", val warnings: List<String> = emptyList(),
                    val checked: Boolean = false, val rows: List<StReviewRow> = emptyList(), val pictures: List<StPicture>? = null,
                    @kotlinx.serialization.Transient val offline: Boolean = false)

/** A monitored symbol's position file (no dollar amounts are ever in it) and the monitor's recent runs on it. */
@Serializable
data class StKeyDate(val date: String = "", val what: String = "")

@Serializable
data class StUserNote(val at: String = "", val text: String = "", val device: String = "")

@Serializable
data class StLogEntry(val at: String = "", val reason: String = "", val summary: String = "", val published: String = "none")

@Serializable
data class StPositionFile(
    val symbol: String = "", val exists: Boolean = false, val monitored: Boolean = false,
    val thesis: String = "", val whatMatters: String = "", val whatWouldChange: String = "", val keyDates: List<StKeyDate> = emptyList(),
    val levels: String = "", val sensitivity: Double = 1.0, val sensitivityWhy: String = "", val lastReviewed: String? = null,
    val reviewed: String = "", val nextCheck: String = "", val userNotes: List<StUserNote> = emptyList(), val log: List<StLogEntry> = emptyList(),
)

@Serializable
data class StTopMover(val symbol: String = "", val changePct: Double? = null)

/** The home tile's numbers, from /api/summary. Privacy: today's change ($ and %), never the account total. */
@Serializable
data class StocksSummary(
    val dayChangePct: Double? = null, val dayChange: Double? = null, val connected: Boolean = false,
    val problem: String? = null, val portfolios: Int = 0, val priced: Int = 0, val asOf: String? = null,
    val market: String? = null, val topMover: StTopMover? = null,
)

object StockFormat {
    private val us = java.util.Locale.US

    /** How an account dollar amount shows until the eye reveals it. */
    const val MASKED = "$•••••"

    private fun arrow(v: Double): String = if (v > 0) "▲" else if (v < 0) "▼" else "–"

    /** The home tile's value: "▲ 0.45%". */
    fun tilePct(p: Double?): String = if (p == null) "--" else arrow(p) + " " + String.format(us, "%.2f%%", kotlin.math.abs(p))

    /** The home tile's detail: the top mover's % and the market state. */
    fun tileDetail(s: StocksSummary): String {
        val mover = s.topMover?.changePct?.let { "${s.topMover.symbol} ${arrow(it)}${String.format(us, "%.1f%%", kotlin.math.abs(it))}" }
        val market = when (s.market) { null -> null; "open" -> "Open"; "premarket" -> "Pre-market"; "postmarket" -> "After hours"; else -> "Closed" }
        return listOfNotNull(mover, market).joinToString(" · ").ifEmpty { "Today" }
    }

    /** A kind's label. */
    fun kindLabel(kind: String): String = when (kind) { "cash" -> "Cash"; "fixed" -> "CD/Bond"; "other" -> "Other"; else -> "Stock" }

    /** "CD/Bond · 4.15% · Matures in 99 days · manual price · as of Dec 6". */
    fun manualLine(h: StHolding): String {
        val parts = mutableListOf(kindLabel(h.kind))
        if (h.kind == "fixed") {
            h.rate?.let { parts += String.format(us, "%s%%", java.math.BigDecimal(it).stripTrailingZeros().toPlainString()) }
            h.maturityNote?.let { parts += it }
        }
        val asOf = h.asOf?.let { runCatching { java.time.LocalDate.parse(it).format(java.time.format.DateTimeFormatter.ofPattern("MMM d", us)) }.getOrNull() }
        parts += "manual price" + (asOf?.let { " · as of $it" } ?: "")
        return parts.joinToString(" · ")
    }

    fun money(v: Double?): String = if (v == null) "--" else "$" + String.format(us, "%,.2f", v)

    /** "$12.3K", "$1.24M" for tiles. */
    fun short(v: Double?): String = when {
        v == null -> "--"
        kotlin.math.abs(v) >= 1_000_000 -> "$" + String.format(us, "%.2fM", v / 1_000_000)
        kotlin.math.abs(v) >= 10_000 -> "$" + String.format(us, "%.1fK", v / 1_000)
        else -> money(v)
    }

    fun signedMoney(v: Double?): String = if (v == null) "--" else (if (v > 0) "+" else if (v < 0) "-" else "") + money(kotlin.math.abs(v))

    fun pct(v: Double?): String = if (v == null) "" else (if (v > 0) "+" else "") + String.format(us, "%.2f%%", v)

    /** "▲ +$120.50 (+1.20%)" */
    fun change(v: Double?, pct: Double?): String {
        if (v == null) return "--"
        val arrow = if (v > 0) "▲ " else if (v < 0) "▼ " else ""
        return arrow + signedMoney(v) + (if (pct != null) " (${pct(pct)})" else "")
    }

    fun shares(v: Double?): String = if (v == null) "" else java.math.BigDecimal(v).setScale(6, java.math.RoundingMode.HALF_UP).stripTrailingZeros().toPlainString()

    fun num(v: Double?): String = if (v == null) "--" else String.format(us, "%,.2f", v)

    fun volume(v: Long?): String = when {
        v == null -> "--"
        v >= 1_000_000 -> String.format(us, "%.1fM", v / 1_000_000.0)
        v >= 1_000 -> String.format(us, "%.0fK", v / 1_000.0)
        else -> v.toString()
    }

    /** A number typed by hand ("1,234.5", "$12") or null. */
    fun parse(s: String): Double? = s.replace("$", "").replace(",", "").trim().toDoubleOrNull()

    /** A new portfolio's id, made on the phone so "new portfolio + its holdings" can wait in the outbox together. */
    fun newPortfolioId(): String = "pf_" + java.util.UUID.randomUUID().toString().replace("-", "").take(12)
}
