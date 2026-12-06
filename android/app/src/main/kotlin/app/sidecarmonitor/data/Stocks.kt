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

@Serializable
data class StInsights(val up: List<StMover> = emptyList(), val down: List<StMover> = emptyList(), val concentration: List<StConcentration> = emptyList())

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
)

@Serializable
data class StPortfolio(
    val id: String = "", val name: String = "", val asOf: String? = null, val connected: Boolean = false, val problem: String? = null,
    val market: StMarket? = null, val value: Double = 0.0, val dayChange: Double = 0.0, val dayChangePct: Double? = null,
    val cost: Double? = null, val gain: Double? = null, val gainPct: Double? = null, val sparkline: List<Double?> = emptyList(),
    val concentration: List<StConcentration> = emptyList(), val holdings: List<StHolding> = emptyList(),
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

/** The home tile's numbers, from /api/summary. */
@Serializable
data class StocksSummary(
    val value: Double? = null, val dayChange: Double? = null, val dayChangePct: Double? = null, val connected: Boolean = false,
    val problem: String? = null, val portfolios: Int = 0, val priced: Int = 0, val asOf: String? = null,
)

object StockFormat {
    private val us = java.util.Locale.US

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
