namespace SideCarTasks.Retirement;

// The planner's output, serialized camelCase to the phone and desk by GET /api/retirement (see docs/retirement-planner.md).
// Privacy: fields marked [Total] are totals of wealth (net worth, account-type totals, projected wealth, legacy) and are
// masked "$•••••" by every app until the Stocks eye is tapped; everything else (income lines, taxes, spending,
// conversion amounts, percentages) may show. Amounts are today's dollars unless a field says nominal.

/// <summary>Marks a total of wealth that the apps mask until revealed.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class TotalAttribute : Attribute;

public sealed class PlanResult
{
    public int Version { get; set; } = 1;
    public DateTime ComputedAt { get; set; }
    public DateTime? ProfileUpdated { get; set; }
    public double Seconds { get; set; }
    public bool Ready { get; set; }
    public List<string> Problems { get; set; } = [];
    public string Disclaimer { get; set; } = Planner.Disclaimer;
    public HouseholdInfo Household { get; set; } = new();
    public Headline Headline { get; set; } = new();
    public List<BucketTotal> Buckets { get; set; } = [];
    public List<YearOut> Years { get; set; } = [];
    public Fan Fan { get; set; } = new();
    public List<RuinBin> RuinAges { get; set; } = [];
    public SsAnalysis SocialSecurity { get; set; } = new();
    /// <summary>The Social Security claiming decision (Claiming.Analyze).</summary>
    public SsDecision SsDecision { get; set; } = new();
    public RothAnalysis Roth { get; set; } = new();
    public List<StrategyOut> Withdrawal { get; set; } = [];
    public string WithdrawalRecommended { get; set; } = "";
    public GuardrailsOut Guardrails { get; set; } = new();
    public BucketPlan Bucket { get; set; } = new();
    public List<StressOut> Stress { get; set; } = [];
    public List<RmdOut> Rmds { get; set; } = [];
    public AllocationOut Allocation { get; set; } = new();
    public LocationOut Location { get; set; } = new();
    public List<TlhOut> TaxLoss { get; set; } = [];
    public List<GainRoom> GainHarvest { get; set; } = [];
    public GivingOut Giving { get; set; } = new();
    public List<BizPlanOut> BusinessPlans { get; set; } = [];
    public HsaOut Hsa { get; set; } = new();
    public List<MedicareOut> Medicare { get; set; } = [];
    public InsuranceOut Insurance { get; set; } = new();
    public EstateOut Estate { get; set; } = new();
    public List<Recommendation> Recommendations { get; set; } = [];
    public List<ActionItem> Actions { get; set; } = [];
    public AssumptionsOut Assumptions { get; set; } = new();
    /// <summary>What has to happen by December 31 this year, on the full year's income.</summary>
    public ThisYearOut ThisYear { get; set; } = new();
    /// <summary>Every complete historical retirement period (rolling start years), as a stress view beside the bootstrap.</summary>
    public RollingOut Rolling { get; set; } = new();
    /// <summary>How much of the plan rests on real inputs vs assumptions: the score, the "Improve your plan" checklist and
    /// every assumed value (Accuracy.Compute).</summary>
    public AccuracyOut Accuracy { get; set; } = new();
    /// <summary>"Get on track": the target success rate, what drives the gap, each lever alone and the balanced plan
    /// (OnTrack.Solve; not computed in quick runs).</summary>
    public OnTrackOut OnTrack { get; set; } = new();
    /// <summary>Seconds the on-track solver took (part of <see cref="Seconds"/>).</summary>
    public double OnTrackSeconds { get; set; }
    /// <summary>The year-by-year budget expanded (items × years, totals, timelines); null in simple mode. Spending, not
    /// wealth: never masked.</summary>
    public BudgetYearsOut? Budget { get; set; }
}

/// <summary>This calendar year's decisions (the projection's first year is only the rest of the year, but the tax year is
/// the whole year: these figures use the full year's income).</summary>
public sealed class ThisYearOut
{
    public int Year { get; set; }
    public int DaysLeft { get; set; }
    public double FractionLeft { get; set; }
    public double RothConversion { get; set; }
    /// <summary>Federal + Colorado tax the conversion adds (with Social Security taxation and deduction phase-outs).</summary>
    public double ConversionTax { get; set; }
    public double ConversionRate { get; set; }
    /// <summary>The year's whole RMD (whatever part is already taken counts toward it).</summary>
    public double Rmd { get; set; }
    public double Qcd { get; set; }
    /// <summary>Long-term gains that can still be realized this year with no added federal tax.</summary>
    public double GainHarvestRoom { get; set; }
    public double TaxableIncome { get; set; }
    public double Magi { get; set; }
    /// <summary>Federal + state tax on the next $1,000 of ordinary income (true marginal rate, incl. phase-ins).</summary>
    public double MarginalRate { get; set; }
    public double Bracket { get; set; }
    /// <summary>MAGI that still fits under the next IRMAA tier (premiums two years from now); null when no one will be on Medicare then.</summary>
    public double? IrmaaHeadroom { get; set; }
    public List<string> Notes { get; set; } = [];
}

public sealed class RollingPeriod
{
    public int StartYear { get; set; }
    public bool Survives { get; set; }
    public int? RuinAge { get; set; }
    [Total] public double EndWealth { get; set; }
}

public sealed class RollingOut
{
    public int Periods { get; set; }
    public int Survived { get; set; }
    public double SuccessRate { get; set; }
    public int FirstStart { get; set; }
    public int LastStart { get; set; }
    /// <summary>Plan years covered by actual history in every period (later years use the base-case returns).</summary>
    public int HistoryYears { get; set; }
    public List<RollingPeriod> Worst { get; set; } = [];
    public string Note { get; set; } = "";
}

public sealed class HouseholdInfo
{
    public List<PersonInfo> People { get; set; } = [];
    public bool Married { get; set; }
    public int StartYear { get; set; }
    public int EndYear { get; set; }
    public int RetireYear { get; set; }
    public string State { get; set; } = "CO";
}

public sealed class PersonInfo
{
    public string Name { get; set; } = "";
    public int Age { get; set; }
    public int BirthYear { get; set; }
    public double RetireAge { get; set; }
    public double ClaimAge { get; set; }
    public int LifeExpectancy { get; set; }
    public int RmdAge { get; set; }
    public double FraAge { get; set; }
    public double Pia { get; set; }
    public bool PiaEstimated { get; set; }
    /// <summary>Still working with pay (before the retirement age): the disability what-if applies.</summary>
    public bool Working { get; set; }
}

public sealed class Headline
{
    public double Success { get; set; }
    /// <summary>Range of the success rate across the two return models (parametric and historical block bootstrap),
    /// widened by the sampling error. Not a confidence interval.</summary>
    public double SuccessLow { get; set; }
    public double SuccessHigh { get; set; }
    public double ParametricSuccess { get; set; }
    public double HistoricalSuccess { get; set; }
    public int Paths { get; set; }
    public string Model { get; set; } = "parametric";
    public string Verdict { get; set; } = "";            // "On track", "Borderline", "At risk"
    public string CanRetireAnswer { get; set; } = "";
    public double RetireAge { get; set; }
    public double? EarliestRetireAge { get; set; }        // primary's age with ≥ 85% success
    public double CurrentSpending { get; set; }
    public double SustainableSpending80 { get; set; }
    public double SustainableSpending90 { get; set; }
    public double EssentialCoveredPct { get; set; }       // guaranteed income ÷ essential spending incl. healthcare
    public double GuaranteedIncome { get; set; }
    public double EssentialNeed { get; set; }
    public int GuaranteedYear { get; set; }
    public double LifetimeTax { get; set; }
    public double LifetimeIrmaa { get; set; }
    public double EffectiveTaxRate { get; set; }
    /// <summary>± half-width of the 95% sampling interval of the headline success rate (Monte Carlo noise only).</summary>
    public double SamplingError { get; set; }
    /// <summary>Gaps in the inputs that the plan filled with assumptions (shown with the headline).</summary>
    public List<string> Warnings { get; set; } = [];
    [Total] public double NetWorth { get; set; }
    [Total] public double Investable { get; set; }
    [Total] public double Liabilities { get; set; }
    /// <summary>Real estate, business and other illiquid assets net of the loans linked to them (equity, not full value).</summary>
    [Total] public double PropertyEquity { get; set; }
    [Total] public double MedianEndWealth { get; set; }
    [Total] public double P10EndWealth { get; set; }
    [Total] public double MedianLegacy { get; set; }
    [Total] public double BaseLegacy { get; set; }
}

public sealed class BucketTotal
{
    public string Type { get; set; } = "";
    public string Label { get; set; } = "";
    [Total] public double Value { get; set; }
    public double Pct { get; set; }
}

/// <summary>One year of the base projection in today's dollars (nominal × 1/index).</summary>
public sealed class YearOut
{
    public int Year { get; set; }
    public int[] Ages { get; set; } = [];
    public bool[] Alive { get; set; } = [];
    public double Wages { get; set; }
    public double Business { get; set; }
    public double SsPrimary { get; set; }
    public double SsSpouse { get; set; }
    public double Pensions { get; set; }
    public double Rmd { get; set; }
    public double Qcd { get; set; }
    public double WdTaxable { get; set; }
    public double WdPretax { get; set; }
    public double WdRoth { get; set; }
    public double WdHsa { get; set; }
    public double WdCash { get; set; }
    public double Conversion { get; set; }
    public double Spending { get; set; }       // essential + discretionary + goals + giving
    public double Essential { get; set; }
    public double Discretionary { get; set; }
    public double Goals { get; set; }
    public double Healthcare { get; set; }
    public double Irmaa { get; set; }
    public double Ltc { get; set; }
    public double Debt { get; set; }
    public double Tax { get; set; }
    public double FederalTax { get; set; }
    public double StateTax { get; set; }
    public double PayrollTax { get; set; }
    public double Magi { get; set; }            // nominal (IRMAA thresholds are nominal)
    public double TaxableIncome { get; set; }   // nominal
    public double Bracket { get; set; }
    public int IrmaaTier { get; set; }
    [Total] public double EndTaxable { get; set; }
    [Total] public double EndPretax { get; set; }
    [Total] public double EndRoth { get; set; }
    [Total] public double EndHsa { get; set; }
    [Total] public double EndCash { get; set; }
    [Total] public double EndTotal { get; set; }
    /// <summary>Real estate / business value and the debts left at year end (a next home bought with a sale counts from then).</summary>
    [Total] public double EndProperty { get; set; }
    [Total] public double EndDebt { get; set; }
    /// <summary>The next home bought this year with a sale (its price; one asset, not a total).</summary>
    public double HomePurchase { get; set; }
    public double Shortfall { get; set; }
    public double StockPct { get; set; }
}

public sealed class Fan
{
    public int[] Years { get; set; } = [];
    public int[] Ages { get; set; } = [];
    [Total] public double[] P10 { get; set; } = [];
    [Total] public double[] P25 { get; set; } = [];
    [Total] public double[] P50 { get; set; } = [];
    [Total] public double[] P75 { get; set; } = [];
    [Total] public double[] P90 { get; set; } = [];
}

public sealed class RuinBin { public int Age { get; set; } public double Share { get; set; } }

public sealed class SsOption
{
    public double PrimaryAge { get; set; }
    public double SpouseAge { get; set; }
    public double LifetimeBenefits { get; set; }
    public double LifetimeTax { get; set; }
    [Total] public double Legacy { get; set; }
    public double LegacyDelta { get; set; }       // vs your current choice (a difference, not a total)
}

public sealed class SsCurve { public string Label { get; set; } = ""; public double ClaimAge { get; set; } public double Monthly { get; set; } public int[] Ages { get; set; } = []; public double[] Cumulative { get; set; } = []; }

public sealed class SsAnalysis
{
    public double CurrentPrimary { get; set; }
    public double CurrentSpouse { get; set; }
    public double BestPrimary { get; set; }
    public double BestSpouse { get; set; }
    public double BestGain { get; set; }          // after-tax lifetime advantage of the best pair over the current one
    public List<SsOption> Grid { get; set; } = [];
    public List<SsCurve> Curves { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class RothStrategyOut
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double TotalConverted { get; set; }
    public double LifetimeTax { get; set; }
    public double LifetimeIrmaa { get; set; }
    public double HeirsTax { get; set; }
    [Total] public double Legacy { get; set; }
    public double LegacyDelta { get; set; }
    public double Success { get; set; }
}

public sealed class RothYear
{
    public int Year { get; set; }
    public int Age { get; set; }
    public double Amount { get; set; }
    public double Bracket { get; set; }
    public int IrmaaTier { get; set; }
    /// <summary>Federal + state tax the conversion adds (today's dollars), from the full tax calculation.</summary>
    public double Tax { get; set; }
    /// <summary>Tax ÷ amount: the conversion's true marginal rate.</summary>
    public double Rate { get; set; }
    public double Magi { get; set; }
}

public sealed class RothAnalysis
{
    public List<RothStrategyOut> Strategies { get; set; } = [];
    public string Recommended { get; set; } = "none";
    public string Applied { get; set; } = "none";
    public List<RothYear> Plan { get; set; } = [];
    public double ThisYearAmount { get; set; }
    public double ThisYearTax { get; set; }
    public double ThisYearRate { get; set; }
    public string Window { get; set; } = "";
}

public sealed class StrategyOut
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double Success { get; set; }
    public double LifetimeTax { get; set; }
    [Total] public double Legacy { get; set; }
    public double LegacyDelta { get; set; }
}

public sealed class GuardrailsOut
{
    public double FixedSuccess { get; set; }
    public double GuardrailsSuccess { get; set; }
    public double WorstCutPct { get; set; }       // 10th percentile of the deepest discretionary cut
    public double MedianSpendingFixed { get; set; }
    public double MedianSpendingGuardrails { get; set; }
    public string Rule { get; set; } = "";
}

public sealed class LadderYear { public int Year { get; set; } public double Need { get; set; } public double Guaranteed { get; set; } public double Gap { get; set; } public double Covered { get; set; } public string Source { get; set; } = ""; }

public sealed class BucketPlan
{
    public double Years { get; set; }
    public double Target { get; set; }
    public double CashNow { get; set; }
    public double CoveredYears { get; set; }
    public List<LadderYear> Ladder { get; set; } = [];
    public List<CdOut> Maturities { get; set; } = [];
    public string RefillRule { get; set; } = "";
    public double SuccessWith { get; set; }
    public double SuccessWithout { get; set; }
    /// <summary>Retired or retiring within 3 years: the bucket applies now (before that the cash target is a 5% reserve).</summary>
    public bool Active { get; set; }
    /// <summary>The year the bucket starts applying.</summary>
    public int StartYear { get; set; }
}

public sealed class CdOut { public string Name { get; set; } = ""; public string? Date { get; set; } public double Value { get; set; } }

public sealed class StressOut
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public double Success { get; set; }
    public double? SuccessDelta { get; set; }
    public int? RuinAge { get; set; }
    public bool Survives { get; set; }
    [Total] public double EndWealth { get; set; }
}

public sealed class RmdOut { public int Year { get; set; } public int Age { get; set; } public double Amount { get; set; } public double Qcd { get; set; } }

public sealed class AllocationOut
{
    public double Us { get; set; }
    public double Intl { get; set; }
    public double Bonds { get; set; }
    public double Cash { get; set; }
    public List<TypeMix> ByType { get; set; } = [];
    public List<GlidePoint> Glide { get; set; } = [];
    public string Note { get; set; } = "";
    /// <summary>Stocks now (Us + Intl), percent of investable money; Bonds and Cash above are on the same base, with cash
    /// counted as the bucket counts it (cash plus T-bill funds and short CDs in taxable accounts).</summary>
    public double Stocks { get; set; }
    /// <summary>The three-way target (AllocationTargets.TargetFor): stocks from the glide path, cash = the bucket's target
    /// as a share of investable money while it applies (else a 5% reserve), bonds the rest. Stocks Concerns use exactly these.</summary>
    public double TargetStocks { get; set; }
    public double TargetBonds { get; set; }
    public double TargetCash { get; set; }
    /// <summary>"bucket" or "reserve".</summary>
    public string CashBasis { get; set; } = "reserve";
    /// <summary>Share (0-1) of the bucket-eligible money the plan keeps for the bucket.</summary>
    public double ReservedShare { get; set; }
    /// <summary>"Target: stocks 55% · bonds 30% · cash 15%" (the same line on Stocks and Retirement).</summary>
    public string TargetLine { get; set; } = "";
    /// <summary>"Now: stocks 62% · bonds 25% · cash 13%".</summary>
    public string CurrentLine { get; set; } = "";
}

public sealed class TypeMix { public string Type { get; set; } = ""; public double Us { get; set; } public double Intl { get; set; } public double Bonds { get; set; } public double Cash { get; set; } }
public sealed class GlidePoint { public int Age { get; set; } public double StockPct { get; set; } }

public sealed class LocationOut
{
    public List<string> Moves { get; set; } = [];
    public List<TypeMix> Suggested { get; set; } = [];
    public double AnnualSavings { get; set; }
}

public sealed class TlhOut
{
    public string Symbol { get; set; } = "";
    public string Account { get; set; } = "";
    public double Loss { get; set; }
    public double Value { get; set; }
    public double TaxValue { get; set; }
    public bool WashSaleRisk { get; set; }
    public string Note { get; set; } = "";
}

public sealed class GainRoom { public int Year { get; set; } public double Room { get; set; } }

public sealed class GivingOut
{
    public double Annual { get; set; }
    public int? QcdFromYear { get; set; }
    public double QcdTaxSaved { get; set; }
    public double StandardDeduction { get; set; }
    public double Itemized { get; set; }
    public double BunchingTaxSaved { get; set; }
    public int BunchYears { get; set; }
    public string Note { get; set; } = "";
}

public sealed class BizPlanOut
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public double MaxContribution { get; set; }
    public double TaxSaved { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class HsaOut
{
    public bool Eligible { get; set; }
    public double Limit { get; set; }
    public double Contributing { get; set; }
    public string Note { get; set; } = "";
}

public sealed class MedicareOut
{
    public string Person { get; set; } = "";
    public string Turns65 { get; set; } = "";
    public string IepStart { get; set; } = "";
    public string IepEnd { get; set; } = "";
    public string HsaStop { get; set; } = "";
    public string Note { get; set; } = "";
}

public sealed class InsuranceOut
{
    public double LifeNeed { get; set; }
    public double LifeHave { get; set; }
    public List<StressOut> Survivor { get; set; } = [];
    public double LtcAnnualCost { get; set; }
    public double LtcThreeYearCost { get; set; }
    public double LtcSuccess { get; set; }
    public bool SelfInsureLtc { get; set; }
    public string LtcSource { get; set; } = "";
    public List<string> Notes { get; set; } = [];
}

public sealed class ChecklistItem { public string Item { get; set; } = ""; public bool Done { get; set; } public string Note { get; set; } = ""; }

public sealed class EstateOut
{
    public double Exemption { get; set; }
    public bool BelowExemption { get; set; }
    [Total] public double Estate { get; set; }
    public double InheritedIraTax { get; set; }
    public double RothShare { get; set; }
    public double StepUpGains { get; set; }
    public List<ChecklistItem> Checklist { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class Recommendation
{
    public string Id { get; set; } = "";
    public int Priority { get; set; }             // 1 = do first
    public string Category { get; set; } = "";    // tax, income, investing, insurance, estate, healthcare, spending
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public double Impact { get; set; }            // dollars (a line item, never a wealth total)
    public string ImpactLabel { get; set; } = "";
    /// <summary>No longer set (the user is the advisor); kept so older cached results still read.</summary>
    public string? Consult { get; set; }
    public string? Deadline { get; set; }
}

public sealed class ActionItem
{
    public string Date { get; set; } = "";        // yyyy-MM-dd
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Category { get; set; } = "";
    public string? Consult { get; set; }
}

public sealed class AssumptionsOut
{
    public double Inflation { get; set; }
    public double HealthcareInflation { get; set; }
    public List<ClassOut> Classes { get; set; } = [];
    public double ReturnAdjust { get; set; }
    public double HeirsTaxRate { get; set; }
    public int TablesYear { get; set; }
    /// <summary>The home-care what-if's default rate an hour (CareScout Colorado home health aide, today's dollars).</summary>
    public double HomeCareHourly { get; set; }
    public List<SourceOut> Sources { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class ClassOut { public string Id { get; set; } = ""; public string Name { get; set; } = ""; public double Mean { get; set; } public double Vol { get; set; } }
public sealed class SourceOut { public string Name { get; set; } = ""; public string Url { get; set; } = ""; }

/// <summary>A what-if: the changed plan's key figures and the deltas against the current plan.</summary>
public sealed class ScenarioResult
{
    public string Description { get; set; } = "";
    public double Success { get; set; }
    public double SuccessDelta { get; set; }
    public double SustainableSpending { get; set; }
    public double SustainableDelta { get; set; }
    public double LifetimeTax { get; set; }
    public double LifetimeTaxDelta { get; set; }
    public double LifetimeIrmaaDelta { get; set; }
    public double LegacyDelta { get; set; }
    [Total] public double Legacy { get; set; }
    public int? RuinAge { get; set; }
    public double ThisYearTaxDelta { get; set; }
    public List<YearOut> Years { get; set; } = [];
    [Total] public double[] FanP50 { get; set; } = [];
    [Total] public double[] FanP10 { get; set; } = [];
    [Total] public double[] FanP90 { get; set; } = [];
    /// <summary>Median liquid wealth at the end of the plan (changed plan) and its change.</summary>
    [Total] public double MedianEndWealth { get; set; }
    public double MedianEndDelta { get; set; }
    /// <summary>Set when the what-if has a disability (SSDI) for someone still working.</summary>
    public DisabilityOut? Disability { get; set; }
    /// <summary>Set when the what-if has home care.</summary>
    public HomeCareOut? HomeCare { get; set; }
    public List<string> Notes { get; set; } = [];
}

/// <summary>The disability what-if's figures (today's dollars, from the expected path).</summary>
public sealed class DisabilityOut
{
    public List<DisabledPersonOut> People { get; set; } = [];
    /// <summary>Household income (pay, Social Security, pensions / disability insurance) lost from the first onset to the
    /// last planned retirement year, net of SSDI and any disability insurance.</summary>
    public double IncomeGap { get; set; }
    /// <summary>Pay (wages + business) that stops, and the savings (401(k), IRA, HSA, match) that stop with it.</summary>
    public double PayLost { get; set; }
    public double ContributionsLost { get; set; }
    /// <summary>Lifetime Social Security change (SSDI early, but no delayed credits and fewer earning years).</summary>
    public double LifetimeSsDelta { get; set; }
    /// <summary>Lifetime healthcare change (pre-Medicare cover from onset, then Medicare and IRMAA early).</summary>
    public double HealthcareDelta { get; set; }
}

public sealed class DisabledPersonOut
{
    public string Name { get; set; } = "";
    public double OnsetAge { get; set; }
    public int OnsetYear { get; set; }
    public double SsdiStartAge { get; set; }
    public int SsdiStartYear { get; set; }
    /// <summary>SSDI a month in today's dollars (100% of the PIA at onset); the same amount continues as retirement at FRA.</summary>
    public double SsdiMonthly { get; set; }
    public double PlannedMonthly { get; set; }
    public double PlannedClaimAge { get; set; }
    public double FraAge { get; set; }
    public double MedicareStartAge { get; set; }
    public int MedicareStartYear { get; set; }
    public double PlannedRetireAge { get; set; }
    public string PiaNote { get; set; } = "";
}

/// <summary>The home-care what-if's figures (today's dollars, from the expected path).</summary>
public sealed class HomeCareOut
{
    public double HourlyRate { get; set; }
    public bool DefaultRate { get; set; }
    public string RateSource { get; set; } = "";
    public double HoursPerWeek { get; set; }
    /// <summary>The first year's cost (hours × 52 × rate), today's dollars.</summary>
    public double AnnualCost { get; set; }
    /// <summary>Care cost over the episode(s) before the policy, what the policy paid and what the plan paid.</summary>
    public double TotalCost { get; set; }
    public double PolicyPaid { get; set; }
    public double OutOfPocket { get; set; }
    public double HomeMods { get; set; }
    /// <summary>Years of care actually received (deaths can cut it short) and the share of them the policy covered, in years.</summary>
    public double CareYears { get; set; }
    public double YearsCoveredByPolicy { get; set; }
    public double PolicyDaily { get; set; }
    /// <summary>The costliest year for the plan (care after the policy), today's dollars, and its calendar year.</summary>
    public double WorstYear { get; set; }
    public int WorstYearYear { get; set; }
}
