package app.sidecarmonitor.data

import kotlinx.serialization.Serializable
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody.Companion.toRequestBody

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

/** One CD / bond in a maturity bucket (per-holding amounts: never masked). */
@Serializable
data class StMaturityItem(val symbol: String = "", val name: String? = null, val maturity: String? = null, val rate: Double? = null, val face: Double = 0.0)

/** A maturity bucket: key matured | 7d | 30d | 90d | later. */
@Serializable
data class StMaturityBucket(val key: String = "", val label: String = "", val face: Double = 0.0, val items: List<StMaturityItem> = emptyList())

/** CD / bond maturities collapsed into one line ("$25K next 7 days · …") with the buckets behind it. */
@Serializable
data class StMaturitySummary(val line: String = "", val face: Double = 0.0, val buckets: List<StMaturityBucket> = emptyList())

@Serializable
data class StInsights(val up: List<StMover> = emptyList(), val down: List<StMover> = emptyList(), val concentration: List<StConcentration> = emptyList(),
                      val allocation: StAllocation? = null, val maturities: List<StMaturity> = emptyList(),
                      // Diversified funds over 50% (a note, not a warning) and the collapsed maturities; null / empty from an older kiosk.
                      val largeFunds: List<StConcentration> = emptyList(), val maturitySummary: StMaturitySummary? = null,
                      // The portfolio-manager view (kiosk Services/StocksInsights.cs); all null from an older kiosk.
                      val story: StStory? = null, val market: StMarketStrip? = null, val attribution: List<StAttribution>? = null,
                      val exposure: StExposure? = null, val income: StIncome? = null, val calendar: List<StCalendarItem>? = null,
                      val monitor: StMonitorView? = null, val performance: StPerformance? = null, val source: String? = null, val builtAt: String? = null,
                      // Concerns & recommended actions (kiosk PortfolioConcerns + the advisor's verdict); null from an older kiosk.
                      val concerns: StConcerns? = null,
                      // Risk, position by position: the panel as drill-down blocks (rendered by ui/StocksDrill.kt); null from an older kiosk.
                      val riskBlocks: kotlinx.serialization.json.JsonArray? = null,
                      // The weekly stock pitch and options ideas (kiosk WeeklyPitch / OptionsIdeas, history capped at 8); null from an older kiosk.
                      val pitches: StPitches? = null, val optionsIdeas: StOptionsIdeas? = null)

// ---- Account settings (options trading) and the retirement profile's tags, read-only here ----

/** One account's settings: options on / approval level (1-4), and from Retirement its owner and tax type (tagged false = not set there). */
@Serializable
data class StAccountSettings(
    val optionsEnabled: Boolean = false, val optionsLevel: Int = 1, val tagged: Boolean = false, val taxType: String? = null,
    val taxLabel: String? = null, val owner: String? = null, val employerPlan: Boolean = false,
)

// ---- Weekly stock pitch (nullable strings: the kiosk sends nulls and this decoder doesn't coerce them) ----

@Serializable
data class StBudget(val week: String? = null, val used: Int = 0, val max: Int = 0, val ideasPerWeek: Int? = null)

/** An account as weekly pitches see it: eligibility eligible | employerplan | needstag | empty. */
@Serializable
data class StPitchAccount(
    val id: String = "", val name: String = "", val taxType: String? = null, val taxLabel: String? = null, val owner: String? = null,
    val tagged: Boolean = false, val eligibility: String = "", val pitchedThisWeek: Boolean = false,
)

@Serializable
data class StPitchCatalyst(val `when`: String? = null, val what: String? = null)

/** bull | base | bear with a price target and probability (0-1). */
@Serializable
data class StPitchCase(val name: String? = null, val target: Double? = null, val probability: Double? = null, val thesis: String? = null)

/** One name the agent proposed for a pitch: the winner, the others that passed (by fit) and the ones that failed a
 *  check; [path] opens its risk vs reward drill-down, [hint] is "+8% / −24%" (median / 1-in-10 bad year) once built. */
@Serializable
data class StPitchContender(
    val symbol: String = "", val name: String? = null, val sector: String? = null, val why: String? = null, val fitScore: Double? = null,
    val rank: Int = 0, val passed: Boolean = false, val winner: Boolean = false, val problems: List<String> = emptyList(), val price: Double? = null,
    val sentAt: String? = null, val decision: String? = null, val hint: String? = null, val path: String? = null,
)

@Serializable
data class StPitch(
    val id: String = "", val portfolioId: String? = null, val account: String? = null, val taxType: String? = null, val week: String? = null,
    val created: String? = null, val symbol: String? = null, val name: String? = null, val sector: String? = null,
    /** writing | sent | uncertain | activity | none | error */
    val status: String? = null, val error: String? = null,
    /** open | buy | starter | watch | pass | rejected | deferred | closed */
    val decision: String? = null, val decidedAt: String? = null,
    val thesis: String? = null, val fit: String? = null, val valuation: String? = null, val catalysts: List<StPitchCatalyst> = emptyList(),
    val cases: List<StPitchCase> = emptyList(), val risks: String? = null, val wrongIf: String? = null, val sizePct: Double? = null,
    val starterPct: Double? = null, val amount: Double? = null, val entryPlan: String? = null, val funding: String? = null,
    val confidence: String? = null, val facts: List<String> = emptyList(), val rejected: List<String> = emptyList(),
    val sources: List<StSource> = emptyList(), val entryPrice: Double? = null, val priceNow: Double? = null, val returnPct: Double? = null,
    val spyPct: Double? = null, val excessPct: Double? = null, val monitorTurnedOn: Boolean = false,
    val contenders: List<StPitchContender> = emptyList(),
    /** The pitch's own risk vs reward drill-down (null from an older kiosk or without a pick). */
    val riskPath: String? = null,
    /** Your buys / sells of it in that account and how they did (null from an older kiosk or before a pick). */
    val position: StPitchPosition? = null,
)

/** One tranche: found in the account's holdings (source auto, maybe with an estimated price / date) or entered by you. */
@Serializable
data class StPitchFill(
    val id: String = "", val date: String? = null, val side: String = "buy", val shares: Double = 0.0, val price: Double = 0.0, val amount: Double? = null,
    val source: String? = null, val priceEstimated: Boolean = false, val dateEstimated: Boolean = false, val note: String? = null,
)

/** Your position on a pitch: status none | building | full | trimmed | closed; return vs the same dollars in SPY. */
@Serializable
data class StPitchPosition(
    val status: String = "none", val line: String? = null, val buys: Int = 0, val sells: Int = 0, val shares: Double = 0.0, val avgCost: Double? = null,
    val invested: Double = 0.0, val proceeds: Double = 0.0, val value: Double? = null, val pnl: Double? = null, val realized: Double = 0.0,
    val returnPct: Double? = null, val spyReturnPct: Double? = null, val excessPct: Double? = null, val entryVsPitchPct: Double? = null,
    val filledPct: Double? = null, val targetAmount: Double? = null, val tracked: Boolean = false, val fills: List<StPitchFill> = emptyList(),
)

/** Your trades across pitches, dollar-weighted. */
@Serializable
data class StPitchTrades(
    val positions: Int = 0, val open: Int = 0, val closed: Int = 0, val invested: Double = 0.0, val pnl: Double = 0.0,
    val returnPct: Double? = null, val spyReturnPct: Double? = null, val excessPct: Double? = null, val beatSpy: Int = 0, val measured: Int = 0,
)

@Serializable
data class StPitchScore(
    val count: Int = 0, val measured: Int = 0, val avgReturnPct: Double? = null, val avgExcessPct: Double? = null, val hitRatePct: Double? = null,
    val bought: Int = 0, val passed: Int = 0, val watched: Int = 0, val open: Int = 0,
    val trades: StPitchTrades? = null,
)

@Serializable
data class StPitches(
    val enabled: Boolean = false, val writing: Boolean = false, val lastError: String? = null, val budget: StBudget? = null,
    val accounts: List<StPitchAccount> = emptyList(), val latest: List<StPitch> = emptyList(), val history: List<StPitch> = emptyList(),
    val score: StPitchScore? = null,
)

// ---- Weekly options ideas ----

@Serializable
data class StOptionLeg(val type: String? = null, val strike: Double? = null, val quantity: Int = 0, val premium: Double? = null)

@Serializable
data class StOptionQuote(
    val symbol: String? = null, val type: String? = null, val strike: Double? = null, val bid: Double? = null, val ask: Double? = null,
    val mid: Double? = null, val openInterest: Long? = null, val volume: Long? = null, val iv: Double? = null, val delta: Double? = null,
)

@Serializable
data class StOptionOutcome(val result: String? = null, val pnl: Double? = null, val returnPct: Double? = null, val expiryPrice: Double? = null)

@Serializable
data class StOptionIdea(
    val id: String = "", val week: String? = null, val created: String? = null, val portfolioId: String? = null, val account: String? = null,
    val taxType: String? = null, val level: Int = 1, val strategy: String? = null, val strategyLabel: String? = null, val symbol: String? = null,
    val name: String? = null, val expiration: String? = null, val dte: Int = 0, val contracts: Int = 0, val trade: String? = null,
    val legs: List<StOptionLeg> = emptyList(), val quotes: List<StOptionQuote> = emptyList(),
    /** Per share; > 0 is a credit. */
    val netPremium: Double? = null,
    /** null = unlimited. */
    val maxProfit: Double? = null, val maxLoss: Double? = null, val breakevens: List<Double> = emptyList(),
    val pop: Double? = null, val assignment: Double? = null, val capital: Double? = null, val collateralPct: Double? = null,
    val yieldPct: Double? = null, val annualizedPct: Double? = null, val netDelta: Double? = null, val thetaPerDay: Double? = null,
    val vegaPerPoint: Double? = null, val ivNow: Double? = null, val ivRank: Double? = null, val ivPercentile: Double? = null, val ivDays: Int = 0,
    val hv30: Double? = null, val flags: List<String> = emptyList(), val fit: String? = null, val management: String? = null,
    val rationale: String? = null, val recommendation: String? = null, val confidence: String? = null, val adjust: String? = null,
    val status: String? = null, val decision: String? = null, val decidedAt: String? = null, val outcome: StOptionOutcome? = null,
)

@Serializable
data class StOptionsAccount(val id: String = "", val name: String = "", val level: Int = 1, val taxType: String? = null)

@Serializable
data class StOptionsScore(
    val count: Int = 0, val settled: Int = 0, val won: Int = 0, val winRatePct: Double? = null, val avgReturnPct: Double? = null,
    val assigned: Int = 0, val placed: Int = 0, val passed: Int = 0, val placedPnl: Double? = null,
)

@Serializable
data class StOptionsIdeas(
    val enabled: Boolean = false, val writing: Boolean = false, val lastError: String? = null, val lastNote: String? = null,
    val thisWeekDone: Boolean = false, val budget: StBudget? = null, val accounts: List<StOptionsAccount> = emptyList(),
    val latest: List<StOptionIdea> = emptyList(), val history: List<StOptionIdea> = emptyList(), val score: StOptionsScore? = null,
)

// ---- Concerns & recommended actions ----

@Serializable
data class StConcernRef(val symbol: String = "", val portfolioId: String? = null)

@Serializable
data class StConcernOption(val id: String = "", val label: String = "", val description: String = "")

/** One rule finding (severity high | medium | low | info); [sentAt] when it's already in Workstream. */
@Serializable
data class StConcern(
    val id: String = "", val severity: String = "info", val category: String = "", val title: String = "", val detail: String = "",
    val recommendation: String = "", val holdings: List<StConcernRef> = emptyList(), val accounts: List<String> = emptyList(),
    val confidence: String = "", val options: List<StConcernOption> = emptyList(), val recommended: String = "", val sentAt: String? = null, val sentBy: String? = null,
    // "See options" / "Scenarios: X": drill-down documents this concern opens (path = GET on the kiosk).
    val drills: List<StDrillLink>? = null,
    // "Set the interest rate on N cash holdings": the holdings to set a rate on inline.
    val setRates: List<StRateTarget>? = null,
)

/** A cash holding with no known interest rate (post {rate} to its holding update). */
@Serializable
data class StRateTarget(val symbol: String = "", val portfolioId: String = "", val name: String = "", val account: String = "", val rate: Double? = null)

/** A drill-down a concern or "What I'd change" item opens. */
@Serializable
data class StDrillLink(val label: String = "", val path: String = "")

/** One "What I'd change" recommendation from the advisor (in priority order). */
@Serializable
data class StChange(val title: String = "", val why: String = "", val tradeoff: String = "",
                    val confidence: String = "medium", val changeMyMind: String = "")

@Serializable
data class StConcerns(
    val items: List<StConcern> = emptyList(), val dismissed: Int = 0, val verdict: String? = null, val changes: List<StChange> = emptyList(),
    val changesAsOf: String? = null, val stockPct: Double = 0.0, val bondPct: Double = 0.0, val cashPct: Double = 0.0,
    val targetStockPct: Double = 60.0, val targetFromPlan: Boolean = false, val age: Int? = null, val cashYield: Double = 0.0,
    val cashYieldMeasured: Boolean = false, val canSend: Boolean = false,
    val changeDrills: List<List<StDrillLink>>? = null,
    // The plan's three-way target and whether the mix above is the household's (as the plan counts it) or Stocks only.
    val targetBondPct: Double = 0.0, val targetCashPct: Double = 0.0, val targetLine: String? = null, val mixFromPlan: Boolean = false,
    val stocksOnly: StMix? = null, val bucketYears: Double? = null,
)

/** A stocks / bonds / cash split in percent. */
@Serializable
data class StMix(val stocks: Double = 0.0, val bonds: Double = 0.0, val cash: Double = 0.0)

// ---- Insights (percentages for account totals; $ only for moves, gains and income) ----

@Serializable
data class StSource(val title: String = "", val url: String = "")

/** "Today's story": written by the kiosk's assistant after the open, midday and after the close (status ok|writing|none|off). */
@Serializable
data class StStory(
    val status: String = "none", val text: String? = null, val watch: List<String> = emptyList(), val sources: List<StSource> = emptyList(),
    val asOf: String? = null, val error: String? = null, val canRefresh: Boolean = false, val refreshProblem: String? = null,
    val turnsToday: Int = 0, val dailyTurns: Int = 0, val nextSlot: String? = null,
    // On a big move day: "Moves to consider" and today's market move alerts.
    val moves: List<StMove> = emptyList(), val alerts: List<StMarketAlert> = emptyList(),
)

/** One "Moves to consider" item (action with the name, size as share of a position or % of an account, why, risk). */
@Serializable
data class StMove(val action: String = "", val symbol: String? = null, val size: String = "", val why: String = "", val risk: String = "")

/** A big market move alerted today (percentages only). */
@Serializable
data class StMarketAlert(val id: String = "", val kind: String = "", val title: String = "", val detail: String = "")

/** One market-strip entry; for the 10-year yield (kind "yield") [value] is the yield in % and [changeBps] its change. */
@Serializable
data class StMarketItem(val symbol: String = "", val label: String = "", val last: Double? = null, val changePct: Double? = null,
                        val value: Double? = null, val kind: String = "", val changeBps: Double? = null)

@Serializable
data class StMarketStrip(val asOf: String? = null, val items: List<StMarketItem> = emptyList(), val portfolioPct: Double? = null,
                         val spyPct: Double? = null, val vsSpyPts: Double? = null, val verdict: String? = null)

@Serializable
data class StContribution(val symbol: String = "", val name: String? = null, val dollars: Double = 0.0, val points: Double = 0.0,
                          val changePct: Double? = null, val weight: Double? = null)

@Serializable
data class StAttribution(val period: String = "", val label: String = "", val portfolioPct: Double? = null,
                         val contributors: List<StContribution> = emptyList(), val detractors: List<StContribution> = emptyList())

@Serializable
data class StWeight(val name: String = "", val weight: Double = 0.0)

@Serializable
data class StCluster(val label: String = "", val symbols: List<String> = emptyList(), val weight: Double = 0.0, val correlation: Double = 0.0)

@Serializable
data class StExposure(
    val sectors: List<StWeight> = emptyList(), val top5Weight: Double? = null, val top5: List<String> = emptyList(), val holdings: Int = 0,
    val beta: Double? = null, val volatility: Double? = null, val drawdownPct: Double? = null, val highDate: String? = null,
    val clusters: List<StCluster> = emptyList(), val cashPct: Double? = null, val fixedPct: Double? = null, val sectorsKnown: Int = 0, val stocks: Int = 0,
)

@Serializable
data class StIncomeItem(val symbol: String = "", val name: String? = null, val kind: String = "", val date: String = "", val exDate: String? = null,
                        val perShare: Double = 0.0, val amount: Double = 0.0, val estimated: Boolean = false)

@Serializable
data class StIncome(
    val next30: Double = 0.0, val next90: Double = 0.0, val trailing12: Double = 0.0, val forwardAnnual: Double = 0.0,
    val ttmYieldPct: Double? = null, val forwardYieldPct: Double? = null, val maturingNext90: Double = 0.0,
    val upcoming: List<StIncomeItem> = emptyList(), val covered: Int = 0, val stocks: Int = 0,
)

@Serializable
data class StCalendarItem(val date: String = "", val kind: String = "", val symbol: String? = null, val text: String = "", val detail: String? = null)

@Serializable
data class StMonitorItem(val at: String = "", val title: String = "", val card: String = "", val symbols: List<String> = emptyList())

@Serializable
data class StMonitorView(val enabled: Boolean = false, val monitored: Int = 0, val turnsToday: Int = 0, val dailyTurns: Int = 0,
                         val items: List<StMonitorItem> = emptyList(),
                         val monitoredList: List<StMonitored> = emptyList(), val runs: List<StMonitorRun> = emptyList(),
                         val lastSweep: String? = null, val empty: String? = null)

/** A monitored holding: its position file's headline fields and the last look ("setup · nothing to publish"). */
@Serializable
data class StMonitored(val symbol: String = "", val name: String? = null, val portfolioId: String = "", val accounts: List<String> = emptyList(),
                       val kind: String = "", val lastReviewed: String? = null, val nextCheck: String? = null, val sensitivity: Double? = null,
                       val lastLookAt: String? = null, val lastLook: String? = null, val hasFile: Boolean = false)

/** One monitor run: when, kind, symbols, ok / error, card kind (none | signal | decision | prepared | …→activity), masked title. */
@Serializable
data class StMonitorRun(val at: String = "", val kind: String = "", val symbols: List<String> = emptyList(), val result: String = "",
                        val card: String = "none", val title: String = "")

@Serializable
data class StPerfRow(val id: String? = null, val name: String = "", val today: Double? = null, val mtd: Double? = null, val ytd: Double? = null,
                     val y1: Double? = null, val drawdownPct: Double? = null)

@Serializable
data class StPerformance(val rows: List<StPerfRow> = emptyList(), val spy: StPerfRow? = null, val basis: String = "")

// ---- One account's extras (detail page) ----

@Serializable
data class StHoldingIncome(val symbol: String = "", val annual: Double? = null, val yieldPct: Double? = null, val nextExDate: String? = null,
                           val nextExAmount: Double? = null, val nextExEstimated: Boolean = false, val sector: String = "")

@Serializable
data class StAccountIncome(val annual: Double = 0.0, val yieldPct: Double? = null, val holdings: List<StHoldingIncome> = emptyList())

@Serializable
data class StLadderItem(val symbol: String = "", val name: String? = null, val maturity: String? = null, val rate: Double? = null, val face: Double = 0.0)

@Serializable
data class StLadderRung(val bucket: String = "", val start: String = "", val face: Double = 0.0, val averageRate: Double? = null,
                        val holdings: List<StLadderItem> = emptyList())

@Serializable
data class StAccountInsights(
    val assetClasses: List<StWeight> = emptyList(), val sectors: List<StWeight> = emptyList(), val income: StAccountIncome? = null,
    val performance: StPerfRow? = null, val spy: StPerfRow? = null, val ladder: List<StLadderRung> = emptyList(),
    val todayPct: Double? = null, val spyPct: Double? = null, val beta: Double? = null, val volatility: Double? = null,
    val maturities: StMaturitySummary? = null,
)

/** Key stats for a holding page (/api/stocks/stats). */
@Serializable
data class StStats(
    val symbol: String = "", val sector: String? = null, val marketCap: Double? = null, val pe: Double? = null, val dividendYieldPct: Double? = null,
    val annualDividend: Double? = null, val beta: Double? = null, val nextEarnings: String? = null, val nextEarningsWhat: String? = null,
    val lastEarnings: String? = null, val nextExDate: String? = null, val nextExAmount: Double? = null, val nextExEstimated: Boolean = false,
    val week52Low: Double? = null, val week52High: Double? = null, val averageVolume: Long? = null, val fundamentalsAsOf: String? = null,
)

@Serializable
data class StPortfolioCard(
    val id: String = "", val name: String = "", val value: Double = 0.0, val dayChange: Double = 0.0, val dayChangePct: Double? = null,
    val gain: Double? = null, val gainPct: Double? = null, val sparkline: List<Double?> = emptyList(),
    val topMovers: List<StMover> = emptyList(), val holdingsCount: Int = 0, val priced: Int = 0,
    // Options settings and the retirement tags (null from an older kiosk).
    val account: StAccountSettings? = null,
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
    // Share of the portfolio's risk (%), coupon frequency (fixed; null = by term) and what it pays as shown, lots count.
    val riskShare: Double? = null, val couponFrequency: String? = null, val pays: String? = null, val lots: Int? = null,
    // Cash: when its interest rate (rate, APY %) was set, and where its yield comes from as the kiosk judges it
    // ("4.1% stated", "money-market fund", "0.5% assumed" for a sweep, "rate unknown").
    val rateAsOf: String? = null, val rateNote: String? = null,
    // The SideCar Rating (null from an older kiosk or before it's rated).
    val rating: StRating? = null,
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
    val insights: StAccountInsights? = null, val largeFunds: List<StConcentration> = emptyList(),
    val account: StAccountSettings? = null,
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
    // From a cost-basis export: the earliest acquired date and the lots (kept as JSON and sent back on save).
    val acquired: String? = null, val lots: kotlinx.serialization.json.JsonArray? = null,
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

/** A holding of the target portfolio that a replace-mode import leaves out ("Not in this import — remove?"). */
@Serializable
data class StMissing(val symbol: String = "", val name: String? = null, val kind: String = "stock", val shares: Double = 0.0, val value: Double? = null)

@Serializable
data class StMissingReply(val ok: Boolean = false, val missing: List<StMissing> = emptyList())

private val missingJson = kotlinx.serialization.json.Json { ignoreUnknownKeys = true; coerceInputValues = true }

/**
 * Before a replace-mode save: the portfolio's holdings this import leaves out (`POST /api/stocks/portfolios/{id}/import/missing`
 * with the rows as for holdings/bulk). Live only, never the outbox; null when it can't be asked (offline, an older kiosk).
 */
suspend fun SideCarClient.stocksImportMissing(portfolioId: String, rows: List<kotlinx.serialization.json.JsonObject>): List<StMissing>? =
    kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
        runCatching {
            val body = kotlinx.serialization.json.buildJsonObject { put("rows", kotlinx.serialization.json.JsonArray(rows)) }.toString()
            val path = "/api/stocks/portfolios/" + java.net.URLEncoder.encode(portfolioId, "UTF-8") + "/import/missing"
            val (code, text) = live("POST", path, body.toRequestBody("application/json".toMediaType()))
            if (code !in 200..299) null else missingJson.decodeFromString<StMissingReply>(text).takeIf { it.ok }?.missing
        }.getOrNull()
    }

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
        if (h.kind == "cash") parts += apy(h.rate) ?: "rate not set"
        val asOf = h.asOf?.let { runCatching { java.time.LocalDate.parse(it).format(java.time.format.DateTimeFormatter.ofPattern("MMM d", us)) }.getOrNull() }
        parts += "manual price" + (asOf?.let { " · as of $it" } ?: "")
        return parts.joinToString(" · ")
    }

    fun money(v: Double?): String = if (v == null) "--" else "$" + String.format(us, "%,.2f", v)

    /** A cash holding's interest rate: "4.10% APY"; null without one. */
    fun apy(rate: Double?): String? = rate?.let { String.format(us, "%.2f%% APY", it) }

    /** A CD / bond price, already % of par: "99.85% of par". */
    fun par(pct: Double?): String = if (pct == null) "--" else String.format(us, "%.2f%% of par", pct)

    /** A CD / bond average cost: stored per $1 of face, shown as % of par ("99.50% of par"). */
    fun parCost(perDollar: Double?): String = par(perDollar?.let { it * 100 })

    /** A unit price for a holding of this kind: % of par for CDs / bonds, dollars otherwise. */
    fun unitPrice(kind: String, v: Double?): String = if (kind == "fixed") par(v) else money(v)

    /** An average cost for a holding of this kind: % of par for CDs / bonds (cost is per $1 of face), dollars otherwise. */
    fun unitCost(kind: String, v: Double?): String = if (kind == "fixed") parCost(v) else money(v)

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

    /** "+0.45%" with an arrow: "▲ +0.45%" (colour is never the only cue). */
    fun arrowPct(v: Double?): String = if (v == null) "--" else arrow(v) + " " + pct(v)

    /** Percentage points: "+0.40 pts". */
    fun pts(v: Double?, decimals: Int = 2): String = if (v == null) "--" else (if (v > 0) "+" else "") + String.format(us, "%.${decimals}f pts", v)

    /** Basis points: "+12 bps". */
    fun bps(v: Double?): String = if (v == null) "--" else (if (v > 0) "+" else "") + String.format(us, "%.0f bps", v)

    /** A plain percent without sign: "24.5%". */
    fun weight(v: Double?, decimals: Int = 1): String = if (v == null) "--" else String.format(us, "%.${decimals}f%%", v)

    /** Whole dollars with sign: "+$1,234" / "-$56". */
    fun signedWhole(v: Double?): String = if (v == null) "--" else (if (v > 0) "+" else if (v < 0) "-" else "") + "$" + String.format(us, "%,.0f", kotlin.math.abs(v))

    /** Whole dollars: "$1,234". */
    fun whole(v: Double?): String = if (v == null) "--" else "$" + String.format(us, "%,.0f", v)

    /** Market cap: "$2.41T", "$812.3B", "$4.1M". */
    fun cap(v: Double?): String = when {
        v == null -> "--"
        kotlin.math.abs(v) >= 1e12 -> "$" + String.format(us, "%.2fT", v / 1e12)
        kotlin.math.abs(v) >= 1e9 -> "$" + String.format(us, "%.1fB", v / 1e9)
        kotlin.math.abs(v) >= 1e6 -> "$" + String.format(us, "%.1fM", v / 1e6)
        else -> whole(v)
    }

    /** "2026-12-15" → "Dec 15" (or "Dec 15, 2027" in another year). */
    fun date(iso: String?): String {
        val d = iso?.take(10)?.let { runCatching { java.time.LocalDate.parse(it) }.getOrNull() } ?: return iso ?: "--"
        val f = if (d.year == java.time.LocalDate.now().year) "MMM d" else "MMM d, yyyy"
        return d.format(java.time.format.DateTimeFormatter.ofPattern(f, us))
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

/** A holding's SideCar Rating: Strong Buy … Strong Sell or "Not rated", its score, why, and the last change. */
@Serializable
data class StRating(
    val rating: String? = null, val score: Double? = null, val why: String? = null, val previous: String? = null,
    val changedOn: String? = null, val grades: kotlinx.serialization.json.JsonElement? = null,
) {
    /** "(was Hold)" when the rating changed within the last 7 days. */
    val wasNote: String? get() {
        val prev = previous?.takeIf { it.isNotBlank() && it != rating } ?: return null
        val on = changedOn?.let { runCatching { java.time.LocalDate.parse(it.take(10)) }.getOrNull() } ?: return null
        return if (!on.isBefore(java.time.LocalDate.now().minusDays(7))) "(was $prev)" else null
    }
}

/** One name on Discover (Worth a look, your watchlist, recently viewed): rating, fit and why; [path] opens its page. */
@Serializable
data class StDiscoverItem(
    val symbol: String = "", val name: String? = null, val sector: String? = null, val source: String? = null, val why: String? = null,
    val last: Double? = null, val changePct: Double? = null,
    val rating: String? = null, val score: Double? = null, val ratingWhy: String? = null, val ratingAsOf: String? = null,
    val grades: kotlinx.serialization.json.JsonElement? = null,
    val fit: String? = null, val fitWhy: String? = null, val held: Boolean = false, val watched: Boolean = false, val path: String? = null,
)

/** GET /api/stocks/discover. [error] is set when Discover is off on the kiosk or it needs an update. */
@Serializable
data class StDiscover(
    val worth: List<StDiscoverItem> = emptyList(), val watch: List<StDiscoverItem> = emptyList(), val recent: List<StDiscoverItem> = emptyList(),
    val picksAt: String? = null, val writing: Boolean = false, val canRefresh: Boolean = false, val refreshNote: String? = null,
    val about: String? = null, val ok: Boolean = true, val error: String? = null,
)
