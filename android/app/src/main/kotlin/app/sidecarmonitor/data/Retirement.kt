package app.sidecarmonitor.data

import kotlinx.serialization.Serializable
import kotlinx.serialization.Transient
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.intOrNull

// The retirement planner's gateway payloads (docs/retirement-planner.md; source of truth for the field names:
// src/SideCarTasks/Retirement/PlanResult.cs). Fields the C# side marks [Total] are wealth totals: the UI masks them
// "$•••••" until the Stocks eye reveals them (see ui/RetirementScreen.kt).

/** GET /api/retirement. [savedAt] is set when this is the read cache's copy (kiosk out of reach). */
@Serializable
data class RetirementInfo(
    val available: Boolean = true,
    val state: String = "",              // needsSetup, computing, ready, error
    val problem: String? = null,
    val computing: Boolean = false,
    val computedAt: String? = null,
    val profileUpdated: String? = null,
    val setupDone: Boolean = false,
    val disclaimer: String = "",
    val results: RetPlan? = null,
    val report: RetReport? = null,
    @Transient val savedAt: Long? = null,
)

@Serializable
data class RetReport(val status: String = "none", val at: String? = null, val markdown: String? = null, val error: String? = null)

@Serializable
data class RetPlan(
    val computedAt: String? = null,
    val seconds: Double = 0.0,
    val ready: Boolean = false,
    val problems: List<String> = emptyList(),
    val disclaimer: String = "",
    val household: RetHousehold = RetHousehold(),
    val headline: RetHeadline = RetHeadline(),
    val buckets: List<RetBucket> = emptyList(),
    val years: List<RetYear> = emptyList(),
    val fan: RetFan = RetFan(),
    val ruinAges: List<RetRuinBin> = emptyList(),
    val socialSecurity: RetSs = RetSs(),
    val ssDecision: RetSsDecision = RetSsDecision(),
    val roth: RetRoth = RetRoth(),
    val withdrawal: List<RetStrategy> = emptyList(),
    val withdrawalRecommended: String = "",
    val guardrails: RetGuardrails = RetGuardrails(),
    val bucket: RetBucketPlan = RetBucketPlan(),
    val stress: List<RetStress> = emptyList(),
    val rmds: List<RetRmd> = emptyList(),
    val allocation: RetAllocation = RetAllocation(),
    val location: RetLocation = RetLocation(),
    val taxLoss: List<RetTlh> = emptyList(),
    val gainHarvest: List<RetGainRoom> = emptyList(),
    val giving: RetGiving = RetGiving(),
    val businessPlans: List<RetBizPlan> = emptyList(),
    val hsa: RetHsa = RetHsa(),
    val medicare: List<RetMedicare> = emptyList(),
    val insurance: RetInsurance = RetInsurance(),
    val estate: RetEstate = RetEstate(),
    val recommendations: List<RetRecommendation> = emptyList(),
    val actions: List<RetAction> = emptyList(),
    val assumptions: RetAssumptions = RetAssumptions(),
    val thisYear: RetThisYear = RetThisYear(),
    val rolling: RetRolling = RetRolling(),
    val accuracy: RetAccuracy = RetAccuracy(),
    val onTrack: RetOnTrack = RetOnTrack(),
    val budget: RetBudget? = null,
)

/**
 * The year-by-year budget expanded on the kiosk (Budget.cs → PlanResult.budget; null in simple mode): each item's amount by
 * year (today's dollars), its timeline, and the required / discretionary / total rows. Spending, never masked.
 */
@Serializable
data class RetBudget(
    val years: List<Int> = emptyList(), val ages: List<Int> = emptyList(), val items: List<RetBudgetRow> = emptyList(),
    val essential: List<Double> = emptyList(), val discretionary: List<Double> = emptyList(), val total: List<Double> = emptyList(),
    val seeded: Boolean = false, val edited: Boolean = false, val note: String = "", val source: String = "",
)

@Serializable
data class RetBudgetRow(
    val id: String = "", val name: String = "", val category: String = "", val essential: Boolean = false, val inflation: String = "",
    val survivorShare: Double = 0.0, val amounts: List<Double> = emptyList(), val overrideYears: List<Int> = emptyList(),
    val timeline: List<RetBudgetSeg> = emptyList(), val summary: String = "",
)

@Serializable
data class RetBudgetSeg(val fromYear: Int = 0, val toYear: Int = 0, val fromAge: Int = 0, val toAge: Int = 0, val amount: Double = 0.0)

/**
 * "Get on track" (OnTrack.cs): the target success rate, what drives the gap, the estimates to confirm first, each lever
 * alone and the balanced plan. Each lever's [RetLever.changes] is a what-if body (POST /api/retirement/whatif) and what
 * "Make it my plan" adopts (POST /api/retirement/adopt). [RetBalanced.medianEndWealth] is a [Total].
 */
@Serializable
data class RetOnTrack(
    val available: Boolean = false, val target: Double = 0.8, val success: Double = 0.0, val onTrack: Boolean = false,
    val headline: String = "", val whatSuccessMeans: String = "", val targetNote: String = "",
    val diagnosis: List<RetDiagnosis> = emptyList(), val caveat: RetCaveat? = null, val levers: List<RetLever> = emptyList(),
    val balanced: RetBalanced? = null, val paths: Int = 0, val precision: Double = 0.0, val note: String = "", val spendingRoom: Double? = null,
)

@Serializable data class RetDiagnosis(val id: String = "", val title: String = "", val detail: String = "")

@Serializable
data class RetCaveat(val confirmFirst: Boolean = false, val text: String = "", val low: Double = 0.0, val high: Double = 0.0, val items: List<RetCaveatItem> = emptyList())

@Serializable data class RetCaveatItem(val id: String = "", val label: String = "", val section: String = "", val low: Double = 0.0, val high: Double = 0.0)

@Serializable
data class RetLever(
    val id: String = "", val title: String = "", val summary: String = "", val detail: String = "", val reaches: Boolean = false,
    val notEnough: Boolean = false, val success: Double = 0.0, val successDelta: Double = 0.0, val amount: Double? = null, val unit: String = "",
    val pain: Double = 0.0, val changes: JsonObject = JsonObject(emptyMap()), val canAdopt: Boolean = false, val adoptText: String = "",
    val options: List<RetOption> = emptyList(),
)

@Serializable data class RetOption(val label: String = "", val success: Double = 0.0, val chosen: Boolean = false)

@Serializable
data class RetBalanced(
    val steps: List<String> = emptyList(), val description: String = "", val reaches: Boolean = false, val success: Double = 0.0,
    val pain: Double = 0.0, val medianEndWealth: Double = 0.0, val lifetimeTax: Double = 0.0, val lifetimeTaxDelta: Double = 0.0,
    val changes: JsonObject = JsonObject(emptyMap()), val adoptText: String = "",
)

/** How much of the plan rests on real inputs (Accuracy.cs): score, level, the "Improve your plan" checklist, assumed values. */
@Serializable
data class RetAccuracy(
    val score: Int = 0, val level: String = "", val summary: String = "", val items: List<RetImproveItem> = emptyList(),
    val skipped: List<RetImproveItem> = emptyList(), val doneCount: Int = 0, val totalCount: Int = 0,
    val assumptions: List<RetAssumed> = emptyList(), val warnings: List<String> = emptyList(),
)

/** [section]: household, work, ss, spending, healthcare, magi, accounts, outside, income, basis; [link] "stocks" for cost basis. */
@Serializable
data class RetImproveItem(
    val id: String = "", val title: String = "", val detail: String = "", val impact: String = "", val swing: Double? = null,
    val weight: Int = 0, val section: String = "", val action: String = "", val link: String = "", val status: String = "open",
)

@Serializable
data class RetAssumed(val field: String = "", val label: String = "", val value: String = "", val source: String = "", val section: String = "", val item: String? = null)

/** What has to happen by December 31, on the whole year's income. */
@Serializable
data class RetThisYear(
    val year: Int = 0, val daysLeft: Int = 0, val fractionLeft: Double = 0.0, val rothConversion: Double = 0.0, val conversionTax: Double = 0.0,
    val conversionRate: Double = 0.0, val rmd: Double = 0.0, val qcd: Double = 0.0, val gainHarvestRoom: Double = 0.0, val taxableIncome: Double = 0.0,
    val magi: Double = 0.0, val marginalRate: Double = 0.0, val bracket: Double = 0.0, val irmaaHeadroom: Double? = null, val notes: List<String> = emptyList(),
)

/** Every complete historical retirement period. [RetRollingPeriod.endWealth] is a [Total]. */
@Serializable
data class RetRolling(
    val periods: Int = 0, val survived: Int = 0, val successRate: Double = 0.0, val firstStart: Int = 0, val lastStart: Int = 0,
    val historyYears: Int = 0, val worst: List<RetRollingPeriod> = emptyList(), val note: String = "",
)

@Serializable
data class RetRollingPeriod(val startYear: Int = 0, val survives: Boolean = false, val ruinAge: Int? = null, val endWealth: Double = 0.0)

@Serializable
data class RetHousehold(
    val people: List<RetPerson> = emptyList(), val married: Boolean = false, val startYear: Int = 0, val endYear: Int = 0,
    val retireYear: Int = 0, val state: String = "CO",
)

@Serializable
data class RetPerson(
    val name: String = "", val age: Int = 0, val birthYear: Int = 0, val retireAge: Double = 0.0, val claimAge: Double = 0.0,
    val lifeExpectancy: Int = 95, val rmdAge: Int = 0, val fraAge: Double = 67.0, val pia: Double = 0.0, val piaEstimated: Boolean = false,
    /** Still working with pay (the disability what-if applies). */
    val working: Boolean = false,
)

@Serializable
data class RetHeadline(
    val success: Double = 0.0, val successLow: Double = 0.0, val successHigh: Double = 0.0,
    val parametricSuccess: Double = 0.0, val historicalSuccess: Double = 0.0, val paths: Int = 0, val model: String = "parametric",
    val verdict: String = "", val canRetireAnswer: String = "", val retireAge: Double = 0.0, val earliestRetireAge: Double? = null,
    val currentSpending: Double = 0.0, val sustainableSpending80: Double = 0.0, val sustainableSpending90: Double = 0.0,
    val essentialCoveredPct: Double = 0.0, val guaranteedIncome: Double = 0.0, val essentialNeed: Double = 0.0, val guaranteedYear: Int = 0,
    val lifetimeTax: Double = 0.0, val lifetimeIrmaa: Double = 0.0, val effectiveTaxRate: Double = 0.0,
    val samplingError: Double = 0.0, val warnings: List<String> = emptyList(),
    // [Total]
    val netWorth: Double = 0.0, val investable: Double = 0.0, val liabilities: Double = 0.0, val medianEndWealth: Double = 0.0,
    val p10EndWealth: Double = 0.0, val medianLegacy: Double = 0.0, val baseLegacy: Double = 0.0,
    /** Real estate / business net of the loans linked to them. */
    val propertyEquity: Double = 0.0,
)

/** [value] is a [Total]; [pct] always shows. */
@Serializable
data class RetBucket(val type: String = "", val label: String = "", val value: Double = 0.0, val pct: Double = 0.0)

/** One year of the base projection (today's dollars except magi / taxableIncome, nominal). end* are [Total]. */
@Serializable
data class RetYear(
    val year: Int = 0, val ages: List<Int> = emptyList(), val alive: List<Boolean> = emptyList(),
    val wages: Double = 0.0, val business: Double = 0.0, val ssPrimary: Double = 0.0, val ssSpouse: Double = 0.0, val pensions: Double = 0.0,
    val rmd: Double = 0.0, val qcd: Double = 0.0, val wdTaxable: Double = 0.0, val wdPretax: Double = 0.0, val wdRoth: Double = 0.0,
    val wdHsa: Double = 0.0, val wdCash: Double = 0.0, val conversion: Double = 0.0,
    val spending: Double = 0.0, val essential: Double = 0.0, val discretionary: Double = 0.0, val goals: Double = 0.0,
    val healthcare: Double = 0.0, val irmaa: Double = 0.0, val ltc: Double = 0.0, val debt: Double = 0.0,
    val tax: Double = 0.0, val federalTax: Double = 0.0, val stateTax: Double = 0.0, val payrollTax: Double = 0.0,
    val magi: Double = 0.0, val taxableIncome: Double = 0.0, val bracket: Double = 0.0, val irmaaTier: Int = 0,
    val endTaxable: Double = 0.0, val endPretax: Double = 0.0, val endRoth: Double = 0.0, val endHsa: Double = 0.0,
    val endCash: Double = 0.0, val endTotal: Double = 0.0, val shortfall: Double = 0.0, val stockPct: Double = 0.0,
    /** Property value and debts left at year end ([Total]); the next home bought this year with a sale (its price). */
    val endProperty: Double = 0.0, val endDebt: Double = 0.0, val homePurchase: Double = 0.0,
) {
    /** Everything spent except tax: living, goals, giving, healthcare, IRMAA, care, debt. */
    val outflow: Double get() = spending + healthcare + irmaa + ltc + debt
    val ss: Double get() = ssPrimary + ssSpouse
    val work: Double get() = wages + business
}

/** The percentile lines are [Total]s. */
@Serializable
data class RetFan(
    val years: List<Int> = emptyList(), val ages: List<Int> = emptyList(),
    val p10: List<Double> = emptyList(), val p25: List<Double> = emptyList(), val p50: List<Double> = emptyList(),
    val p75: List<Double> = emptyList(), val p90: List<Double> = emptyList(),
)

@Serializable data class RetRuinBin(val age: Int = 0, val share: Double = 0.0)

@Serializable
data class RetSs(
    val currentPrimary: Double = 0.0, val currentSpouse: Double = 0.0, val bestPrimary: Double = 0.0, val bestSpouse: Double = 0.0,
    val bestGain: Double = 0.0, val grid: List<RetSsOption> = emptyList(), val curves: List<RetSsCurve> = emptyList(),
    val notes: List<String> = emptyList(),
)

/** [legacy] is a [Total]; [legacyDelta] (vs your current choice) always shows. */
@Serializable
data class RetSsOption(
    val primaryAge: Double = 0.0, val spouseAge: Double = 0.0, val lifetimeBenefits: Double = 0.0, val lifetimeTax: Double = 0.0,
    val legacy: Double = 0.0, val legacyDelta: Double = 0.0,
)

@Serializable
data class RetSsCurve(val label: String = "", val claimAge: Double = 0.0, val monthly: Double = 0.0, val ages: List<Int> = emptyList(), val cumulative: List<Double> = emptyList())

// ---- The Social Security claiming decision (SsDecision in src/SideCarTasks/Retirement/Claiming.cs) ----

@Serializable
data class RetSsDecision(
    val available: Boolean = false, val headline: String = "", val people: List<RetSsPerson> = emptyList(), val couple: RetSsCouple? = null,
    val planGrid: List<RetSsPlanOption> = emptyList(), val planPaths: Int = 0, val planNote: String = "", val assumptions: RetSsAssumptions = RetSsAssumptions(),
    val notes: List<String> = emptyList(),
)

@Serializable
data class RetSsAssumptions(val discountRate: Double = 0.02, val investReturn: Double = 0.0, val inflation: Double = 0.0, val mortality: String = "", val afterTax: String = "")

@Serializable
data class RetSsPerson(
    val index: Int = 0, val name: String = "", val age: Double = 0.0, val fraAge: Double = 67.0, val pia: Double = 0.0, val piaSource: String = "",
    val piaSourceLabel: String = "", val piaNotes: List<String> = emptyList(), val statementPia: Double? = null, val earningsPia: Double? = null,
    val spousalOnly: Boolean = false, val health: String = "average", val sex: String = "", val medianLifespan: Double = 0.0, val alreadyClaimed: Boolean = false,
    val plannedAge: Double = 0.0, val earliestAge: Double = 62.0, val table: List<RetSsAgeRow> = emptyList(), val curves: List<RetSsCum> = emptyList(),
    val breakevens: List<RetSsBreakeven> = emptyList(), val deathAges: List<Int> = emptyList(), val longevity: List<RetSsLongevity> = emptyList(),
    val waitWinsPast: Double? = null, val chanceLivePastWaitWins: Double = 0.0, val breakevenRealYield: Double? = null,
    val earningsTest: RetSsEarningsTest? = null, val claimAndInvest: RetSsInvest? = null, val recommendation: RetSsRecommendation = RetSsRecommendation(),
    val nowVsWait: RetSsNowVsWait? = null, val dates: List<RetSsDate> = emptyList(),
)

@Serializable data class RetSsDate(val label: String = "", val date: String = "", val age: Double = 0.0)
@Serializable data class RetSsAgeRow(val age: Double = 0.0, val label: String = "", val factor: Double = 0.0, val monthlyToday: Double = 0.0, val monthlyNominal: Double = 0.0,
    val startYear: Int = 0, val past: Boolean = false, val recommended: Boolean = false, val planned: Boolean = false)
@Serializable data class RetSsCum(val label: String = "", val claimAge: Double = 0.0, val monthly: Double = 0.0, val ages: List<Int> = emptyList(), val real: List<Double> = emptyList(),
    val nominal: List<Double> = emptyList(), val afterTax: List<Double> = emptyList(), val discounted: List<Double> = emptyList())
@Serializable data class RetSsBreakeven(val early: String = "", val late: String = "", val earlyAge: Double = 0.0, val lateAge: Double = 0.0, val nominal: Double? = null,
    val real: Double? = null, val afterTax: Double? = null, val discounted: Double? = null, val chancePastReal: Double = 0.0)
@Serializable data class RetSsLongevity(val label: String = "", val claimAge: Double = 0.0, val valueAtDeath: List<Double> = emptyList(), val expected: Double = 0.0, val best: Boolean = false)
@Serializable data class RetSsEarningsTest(val earnings: Double = 0.0, val limit: Double = 0.0, val note: String = "", val rows: List<RetSsEtRow> = emptyList())
@Serializable data class RetSsEtRow(val claimAge: Double = 0.0, val withheldPerYear: Double = 0.0, val monthsWithheld: Int = 0, val factorBefore: Double = 0.0,
    val factorAfterRecompute: Double = 0.0, val monthlyAfterRecompute: Double = 0.0)
@Serializable data class RetSsInvest(val `return`: Double = 0.0, val catchUpAge62To70: Double? = null, val catchUpEarlyToRecommended: Double? = null, val note: String = "")
@Serializable data class RetSsRecommendation(val age: Double = 0.0, val confidence: String = "", val summary: String = "", val reasons: List<String> = emptyList(),
    val changeMyMind: List<String> = emptyList(), val alternatives: List<RetSsAlternative> = emptyList())
@Serializable data class RetSsAlternative(val age: Double = 0.0, val label: String = "", val monthly: Double = 0.0, val success: Double? = null, val successDelta: Double? = null,
    val expectedDelta: Double = 0.0, val recommended: Boolean = false)
@Serializable data class RetSsNowVsWait(val nowAge: Double = 0.0, val waitAge: Double = 0.0, val monthlyNow: Double = 0.0, val monthlyWait: Double = 0.0, val increasePct: Double = 0.0,
    val costOfWaiting: Double = 0.0, val breakeven: Double? = null, val expectedDelta: Double = 0.0, val successNow: Double? = null, val successWait: Double? = null,
    val verdict: String = "", val answer: String = "")
@Serializable data class RetSsCouple(val higherEarner: Int = 0, val survivor: List<RetSsSurvivor> = emptyList(), val spousal: RetSsSpousal? = null,
    val combos: List<RetSsCombo> = emptyList(), val notes: List<String> = emptyList())
@Serializable data class RetSsSurvivor(val higherClaimAge: Double = 0.0, val label: String = "", val widowMonthly: Double = 0.0, val higherMonthly: Double = 0.0, val recommended: Boolean = false)
@Serializable data class RetSsSpousal(val person: Int = 0, val excessAtFra: Double = 0.0, val monthlyAtPlan: Double = 0.0, val startAge: Double = 0.0, val note: String = "")
@Serializable data class RetSsCombo(val primaryAge: Double = 0.0, val spouseAge: Double = 0.0, val expected: Double = 0.0)
/** [medianEndWealth] is a [Total]. */
@Serializable data class RetSsPlanOption(val primaryAge: Double = 0.0, val spouseAge: Double = 0.0, val label: String = "", val success: Double = 0.0, val successDelta: Double = 0.0,
    val medianEndWealth: Double = 0.0, val lifetimeTax: Double = 0.0, val lifetimeIrmaa: Double = 0.0, val irmaaYears: Int = 0, val lifetimeBenefits: Double = 0.0,
    val bridgeWithdrawals: Double = 0.0, val bridgePct: Double = 0.0, val bridgeYears: Int = 0, val bridgeConversions: Double = 0.0, val bridgeRoom: Double = 0.0,
    val survives2000: Boolean = false, val ruinAge2000: Int? = null, val expectedBenefits: Double = 0.0, val legacyDelta: Double = 0.0, val recommended: Boolean = false,
    val planned: Boolean = false)

@Serializable
data class RetRoth(
    val strategies: List<RetRothStrategy> = emptyList(), val recommended: String = "none", val applied: String = "none",
    val plan: List<RetRothYear> = emptyList(), val thisYearAmount: Double = 0.0, val thisYearTax: Double = 0.0, val thisYearRate: Double = 0.0, val window: String = "",
)

@Serializable
data class RetRothStrategy(
    val id: String = "", val name: String = "", val totalConverted: Double = 0.0, val lifetimeTax: Double = 0.0, val lifetimeIrmaa: Double = 0.0,
    val heirsTax: Double = 0.0, val legacy: Double = 0.0, val legacyDelta: Double = 0.0, val success: Double = 0.0,
)

@Serializable
data class RetRothYear(val year: Int = 0, val age: Int = 0, val amount: Double = 0.0, val bracket: Double = 0.0, val irmaaTier: Int = 0, val tax: Double = 0.0, val rate: Double = 0.0, val magi: Double = 0.0)

@Serializable
data class RetStrategy(val id: String = "", val name: String = "", val success: Double = 0.0, val lifetimeTax: Double = 0.0, val legacy: Double = 0.0, val legacyDelta: Double = 0.0)

@Serializable
data class RetGuardrails(
    val fixedSuccess: Double = 0.0, val guardrailsSuccess: Double = 0.0, val worstCutPct: Double = 0.0,
    val medianSpendingFixed: Double = 0.0, val medianSpendingGuardrails: Double = 0.0, val rule: String = "",
)

@Serializable
data class RetLadderYear(val year: Int = 0, val need: Double = 0.0, val guaranteed: Double = 0.0, val gap: Double = 0.0, val covered: Double = 0.0, val source: String = "")

@Serializable data class RetCd(val name: String = "", val date: String? = null, val value: Double = 0.0)

@Serializable
data class RetBucketPlan(
    val years: Double = 0.0, val target: Double = 0.0, val cashNow: Double = 0.0, val coveredYears: Double = 0.0,
    val ladder: List<RetLadderYear> = emptyList(), val maturities: List<RetCd> = emptyList(), val refillRule: String = "",
    val successWith: Double = 0.0, val successWithout: Double = 0.0,
)

/** [endWealth] is a [Total]. */
@Serializable
data class RetStress(
    val id: String = "", val name: String = "", val description: String = "", val success: Double = 0.0, val successDelta: Double? = null,
    val ruinAge: Int? = null, val survives: Boolean = false, val endWealth: Double = 0.0,
)

@Serializable data class RetRmd(val year: Int = 0, val age: Int = 0, val amount: Double = 0.0, val qcd: Double = 0.0)

@Serializable data class RetTypeMix(val type: String = "", val us: Double = 0.0, val intl: Double = 0.0, val bonds: Double = 0.0, val cash: Double = 0.0)
@Serializable data class RetGlide(val age: Int = 0, val stockPct: Double = 0.0)

@Serializable
data class RetAllocation(
    val us: Double = 0.0, val intl: Double = 0.0, val bonds: Double = 0.0, val cash: Double = 0.0,
    val byType: List<RetTypeMix> = emptyList(), val glide: List<RetGlide> = emptyList(), val note: String = "",
    // The shared three-way target (the same numbers as Stocks > Concerns; cash = the cash bucket).
    val stocks: Double = 0.0, val targetStocks: Double = 0.0, val targetBonds: Double = 0.0, val targetCash: Double = 0.0,
    val cashBasis: String = "reserve", val targetLine: String = "", val currentLine: String = "",
)

@Serializable data class RetLocation(val moves: List<String> = emptyList(), val suggested: List<RetTypeMix> = emptyList(), val annualSavings: Double = 0.0)

@Serializable
data class RetTlh(val symbol: String = "", val account: String = "", val loss: Double = 0.0, val value: Double = 0.0, val taxValue: Double = 0.0, val washSaleRisk: Boolean = false, val note: String = "")

@Serializable data class RetGainRoom(val year: Int = 0, val room: Double = 0.0)

@Serializable
data class RetGiving(
    val annual: Double = 0.0, val qcdFromYear: Int? = null, val qcdTaxSaved: Double = 0.0, val standardDeduction: Double = 0.0,
    val itemized: Double = 0.0, val bunchingTaxSaved: Double = 0.0, val bunchYears: Int = 0, val note: String = "",
)

@Serializable data class RetBizPlan(val id: String = "", val name: String = "", val maxContribution: Double = 0.0, val taxSaved: Double = 0.0, val notes: String = "")
@Serializable data class RetHsa(val eligible: Boolean = false, val limit: Double = 0.0, val contributing: Double = 0.0, val note: String = "")

@Serializable
data class RetMedicare(val person: String = "", val turns65: String = "", val iepStart: String = "", val iepEnd: String = "", val hsaStop: String = "", val note: String = "")

@Serializable
data class RetInsurance(
    val lifeNeed: Double = 0.0, val lifeHave: Double = 0.0, val survivor: List<RetStress> = emptyList(), val ltcAnnualCost: Double = 0.0,
    val ltcThreeYearCost: Double = 0.0, val ltcSuccess: Double = 0.0, val selfInsureLtc: Boolean = false, val ltcSource: String = "",
    val notes: List<String> = emptyList(),
)

@Serializable data class RetCheck(val item: String = "", val done: Boolean = false, val note: String = "")

/** [estate] is a [Total]. */
@Serializable
data class RetEstate(
    val exemption: Double = 0.0, val belowExemption: Boolean = true, val estate: Double = 0.0, val inheritedIraTax: Double = 0.0,
    val rothShare: Double = 0.0, val stepUpGains: Double = 0.0, val checklist: List<RetCheck> = emptyList(), val notes: List<String> = emptyList(),
)

@Serializable
data class RetRecommendation(
    val id: String = "", val priority: Int = 3, val category: String = "", val title: String = "", val detail: String = "",
    val impact: Double = 0.0, val impactLabel: String = "", val consult: String? = null, val deadline: String? = null,
)

@Serializable data class RetAction(val date: String = "", val title: String = "", val detail: String = "", val category: String = "", val consult: String? = null)

@Serializable data class RetClass(val id: String = "", val name: String = "", val mean: Double = 0.0, val vol: Double = 0.0)
@Serializable data class RetSource(val name: String = "", val url: String = "")

@Serializable
data class RetAssumptions(
    val inflation: Double = 0.0, val healthcareInflation: Double = 0.0, val classes: List<RetClass> = emptyList(), val returnAdjust: Double = 0.0,
    val heirsTaxRate: Double = 0.0, val tablesYear: Int = 0, val sources: List<RetSource> = emptyList(), val notes: List<String> = emptyList(),
    /** The home-care what-if's default rate an hour (CareScout Colorado median; 0 from an older kiosk). */
    val homeCareHourly: Double = 0.0,
)

/** POST /api/retirement/whatif. [legacy] and the fan lines are [Total]s; every delta always shows. */
@Serializable
data class RetScenario(
    val description: String = "", val success: Double = 0.0, val successDelta: Double = 0.0, val sustainableSpending: Double = 0.0,
    val sustainableDelta: Double = 0.0, val lifetimeTax: Double = 0.0, val lifetimeTaxDelta: Double = 0.0, val lifetimeIrmaaDelta: Double = 0.0,
    val legacyDelta: Double = 0.0, val legacy: Double = 0.0, val ruinAge: Int? = null, val thisYearTaxDelta: Double = 0.0,
    val years: List<RetYear> = emptyList(), val fanP50: List<Double> = emptyList(), val fanP10: List<Double> = emptyList(),
    val fanP90: List<Double> = emptyList(), val notes: List<String> = emptyList(),
    /** [Total]: median wealth left at the end; the delta always shows. */
    val medianEndWealth: Double = 0.0, val medianEndDelta: Double = 0.0,
    val disability: RetDisability? = null, val homeCare: RetHomeCare? = null,
)

/** The disability (SSDI) what-if's figures, today's dollars. */
@Serializable
data class RetDisability(
    val people: List<RetDisabledPerson> = emptyList(), val incomeGap: Double = 0.0, val payLost: Double = 0.0,
    val contributionsLost: Double = 0.0, val lifetimeSsDelta: Double = 0.0, val healthcareDelta: Double = 0.0,
)

@Serializable
data class RetDisabledPerson(
    val name: String = "", val onsetAge: Double = 0.0, val onsetYear: Int = 0, val ssdiStartAge: Double = 0.0, val ssdiStartYear: Int = 0,
    val ssdiMonthly: Double = 0.0, val plannedMonthly: Double = 0.0, val plannedClaimAge: Double = 0.0, val fraAge: Double = 67.0,
    val medicareStartAge: Double = 0.0, val medicareStartYear: Int = 0, val plannedRetireAge: Double = 0.0, val piaNote: String = "",
)

/** The home-care what-if's figures, today's dollars. */
@Serializable
data class RetHomeCare(
    val hourlyRate: Double = 0.0, val defaultRate: Boolean = true, val rateSource: String = "", val hoursPerWeek: Double = 44.0,
    val annualCost: Double = 0.0, val totalCost: Double = 0.0, val policyPaid: Double = 0.0, val outOfPocket: Double = 0.0,
    val homeMods: Double = 0.0, val careYears: Double = 0.0, val yearsCoveredByPolicy: Double = 0.0, val policyDaily: Double = 0.0,
    val worstYear: Double = 0.0, val worstYearYear: Int = 0,
)

/** GET /api/retirement/profile: the profile as raw JSON (edited in place so fields this app doesn't know survive a save). */
@Serializable
data class RetProfileInfo(
    val profile: JsonObject = JsonObject(emptyMap()),
    val portfolios: List<RetPortfolio> = emptyList(),
    val taxTypes: List<JsonElement> = emptyList(),
    val disclaimer: String = "",
    @Transient val savedAt: Long? = null,
)

@Serializable
data class RetPortfolio(
    val id: String = "", val name: String = "", val holdings: JsonElement? = null, val guessedTaxType: String? = null,
    val linked: RetLink? = null, val defaultOwner: Int? = null,
) {
    /** The number of holdings (the kiosk may send a count or the list). */
    val holdingCount: Int get() = when (val h = holdings) {
        is JsonArray -> h.size
        is JsonPrimitive -> h.intOrNull ?: 0
        else -> 0
    }
}

@Serializable data class RetLink(val taxType: String = "taxable", val owner: Int = 0, val include: Boolean = true)

/** The planner's number formats. Money is today's dollars, rounded to whole dollars. */
object RetFormat {
    private val us = java.util.Locale.US
    const val MASKED = StockFormat.MASKED

    fun money(v: Double): String = (if (v < 0) "-$" else "$") + String.format(us, "%,.0f", kotlin.math.abs(v))

    /** "$1.2M", "$450K", "$8,000". */
    fun short(v: Double): String {
        val a = kotlin.math.abs(v); val s = if (v < 0) "-$" else "$"
        return when {
            a >= 1_000_000 -> s + String.format(us, if (a >= 10_000_000) "%.0fM" else "%.1fM", a / 1_000_000)
            a >= 10_000 -> s + String.format(us, "%.0fK", a / 1_000)
            a >= 1_000 -> s + String.format(us, "%.1fK", a / 1_000)
            else -> s + String.format(us, "%.0f", a)
        }
    }

    /** "+$12,800" / "-$4,000" for differences. */
    fun delta(v: Double): String = (if (v > 0) "+" else if (v < 0) "-" else "±") + "$" + String.format(us, "%,.0f", kotlin.math.abs(v))

    /** A 0-1 share as "69%". */
    fun pct(v: Double, digits: Int = 0): String = String.format(us, "%.${digits}f%%", v * 100)

    /** A 0-1 change in points: "+3.1 pts". */
    fun pts(v: Double): String = (if (v > 0) "+" else if (v < 0) "-" else "±") + String.format(us, "%.1f pts", kotlin.math.abs(v) * 100)

    /** "63", "62.5". */
    fun age(v: Double): String = if (v % 1.0 == 0.0) v.toInt().toString() else String.format(us, "%.1f", v)

    /** "Dec 16, 2026" from yyyy-MM-dd (or the text as is). */
    fun date(iso: String?): String {
        if (iso.isNullOrBlank()) return ""
        return runCatching { java.time.LocalDate.parse(iso.take(10)).format(java.time.format.DateTimeFormatter.ofPattern("MMM d, yyyy", us)) }.getOrDefault(iso)
    }
}
