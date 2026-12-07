using System.Text.Json;
using System.Text.Json.Serialization;

namespace SideCarTasks.Retirement;

/// <summary>Tax treatment of an account.</summary>
public static class TaxTypes
{
    public const string Roth = "roth";
    public const string PreTax = "pretax";       // Traditional IRA, 401(k), 403(b), SEP, Solo 401(k) pre-tax
    public const string Taxable = "taxable";     // brokerage, joint, trust
    public const string Hsa = "hsa";
    public const string Cash = "cash";           // checking, savings, CDs held outside a brokerage
    public static readonly string[] All = [Roth, PreTax, Taxable, Hsa, Cash];

    public static string Normalize(string? t) => (t ?? "").Trim().ToLowerInvariant() switch
    {
        "roth" or "roth ira" or "roth 401k" => Roth,
        "pretax" or "pre-tax" or "traditional" or "ira" or "401k" or "403b" or "sep" => PreTax,
        "hsa" => Hsa,
        "cash" => Cash,
        _ => Taxable,
    };

    /// <summary>Guesses the tax type from an account's name ("Roth Contributory IRA" → roth, "Rollover IRA" → pretax,
    /// "HSA" → hsa, "Joint brokerage" → taxable). Null when the name says nothing.</summary>
    public static string? Guess(string? name)
    {
        var n = (name ?? "").ToLowerInvariant();
        if (n.Length == 0) return null;
        if (n.Contains("roth")) return Roth;
        if (n.Contains("hsa") || n.Contains("health savings")) return Hsa;
        if (n.Contains("ira") || n.Contains("401") || n.Contains("403") || n.Contains("457") || n.Contains("sep") || n.Contains("rollover") || n.Contains("traditional") || n.Contains("pension"))
            return PreTax;
        if (n.Contains("brokerage") || n.Contains("individual") || n.Contains("joint") || n.Contains("taxable") || n.Contains("trust")) return Taxable;
        if (n.Contains("savings") || n.Contains("checking") || n.Contains("money market")) return Cash;
        return null;
    }

    public static string Label(string t) => t switch
    {
        Roth => "Roth", PreTax => "Pre-tax", Taxable => "Taxable", Hsa => "HSA", Cash => "Cash", _ => t,
    };
}

public sealed class PersonProfile
{
    public string Name { get; set; } = "";
    public DateOnly? BirthDate { get; set; }
    /// <summary>Plan to this age (default 95; the longevity stress test runs to 100).</summary>
    public int LifeExpectancy { get; set; } = 95;
    /// <summary>Age you stop working (decimal: 62.5 = half way through the year you turn 62).</summary>
    public double RetireAge { get; set; } = 65;
    /// <summary>W-2 wages a year, today's dollars.</summary>
    public double Wages { get; set; }
    /// <summary>Net self-employment / business profit a year (Schedule C or K-1), today's dollars.</summary>
    public double BusinessIncome { get; set; }
    /// <summary>Real raise per year (above inflation).</summary>
    public double RaisePct { get; set; }
    /// <summary>Elective 401(k)/403(b) deferral a year.</summary>
    public double Deferral401k { get; set; }
    /// <summary>Share of the deferral that goes to Roth 401(k) (0-1).</summary>
    public double RothShare { get; set; }
    public double EmployerMatch { get; set; }
    public double IraContribution { get; set; }
    public bool IraIsRoth { get; set; } = true;
    public double HsaContribution { get; set; }
    /// <summary>Business retirement plan contribution a year (Solo 401(k) employer part / SEP / cash balance), pre-tax.</summary>
    public double BusinessPlanContribution { get; set; }
    public double TaxableSavings { get; set; }
    /// <summary>Monthly benefit at full retirement age from the SSA statement (today's dollars). 0 = estimate from earnings.</summary>
    public double SsPia { get; set; }
    /// <summary>Age to claim Social Security (62-70, may be fractional).</summary>
    public double SsClaimAge { get; set; } = 67;
    /// <summary>Not covered by Social Security (or no benefit).</summary>
    public bool NoSocialSecurity { get; set; }
    /// <summary>Covered by an HDHP (HSA-eligible) while working.</summary>
    public bool HsaEligible { get; set; }
    /// <summary>Employer health coverage while working (Medicare can wait without penalty).</summary>
    public bool EmployerCoverage { get; set; }
    /// <summary>The business is a specified service trade or business (consulting, health, law, accounting, financial
    /// services, performing arts, athletics...): its §199A deduction phases out completely above the income range.</summary>
    public bool BusinessSstb { get; set; }
    /// <summary>W-2 wages the business pays (incl. an S-corp owner's own salary), for the §199A wage limit.</summary>
    public double BusinessW2Wages { get; set; }
    /// <summary>What the my Social Security statement shows (projected monthly benefits by claiming age, the statement
    /// date, and the earnings record). The PIA the plan uses is derived from it (<see cref="SsInputs.Resolve"/>).</summary>
    public SsStatement? SsStatement { get; set; }
    /// <summary>Health compared with others of the same age and sex: below, average or above. Shifts the life table the
    /// Social Security claiming analysis weighs outcomes with (not the plan's life expectancy).</summary>
    public string Health { get; set; } = "average";
    /// <summary>male or female, for the life table (blank: primary male, spouse female).</summary>
    public string Sex { get; set; } = "";
    /// <summary>Set by Quick start: with no statement, typed figure or pay to estimate from, assume a typical benefit
    /// (<see cref="SsInputs.TypicalPia"/> a month at full retirement age, flagged as an estimate) instead of none.</summary>
    public bool SsTypical { get; set; }
}

/// <summary>The figures from a my Social Security statement (ssa.gov/myaccount). Monthly amounts are what the statement
/// projects at each claiming age, in today's dollars; they assume you keep working at about your current pay until you
/// claim. Any one of them is enough; several are cross-checked.</summary>
public sealed class SsStatement
{
    /// <summary>The statement's date (projections change as earnings are added).</summary>
    public DateOnly? AsOf { get; set; }
    public double At62 { get; set; }
    /// <summary>At full retirement age (the PIA if you keep working until then).</summary>
    public double AtFra { get; set; }
    public double At70 { get; set; }
    /// <summary>Every age the statement lists (62-70), when it shows the full table.</summary>
    public Dictionary<int, double> ByAge { get; set; } = [];
    /// <summary>The earnings record (taxed Social Security earnings by year), from the statement or a CSV.</summary>
    public List<EarningsYear> Earnings { get; set; } = [];
    /// <summary>manual, import or csv.</summary>
    public string Source { get; set; } = "manual";
}

public sealed class EarningsYear
{
    public int Year { get; set; }
    public double Amount { get; set; }
}

/// <summary>One past year's modified AGI as filed (IRMAA looks back two years at the return filed for that year).</summary>
public sealed class MagiYear
{
    public int Year { get; set; }
    /// <summary>AGI + tax-exempt interest from that year's return (Form 1040 line 11 + line 2a).</summary>
    public double Magi { get; set; }
    /// <summary>Filing status of that return: married (jointly) or single.</summary>
    public string Filing { get; set; } = "married";
}

public sealed class IncomeStream
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>pension, annuity, rental, other.</summary>
    public string Kind { get; set; } = "pension";
    /// <summary>0 = primary, 1 = spouse.</summary>
    public int Owner { get; set; }
    public double Annual { get; set; }
    public double StartAge { get; set; } = 65;
    public double EndAge { get; set; }
    /// <summary>Yearly increase (0 = flat nominal).</summary>
    public double Cola { get; set; }
    /// <summary>Share that continues to the surviving spouse (0-1).</summary>
    public double SurvivorPct { get; set; }
    public bool Taxable { get; set; } = true;
    /// <summary>Counts as guaranteed income (pensions, annuities).</summary>
    public bool Guaranteed { get; set; } = true;
}

public sealed class Goal
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>travel, home, car, gift, ltc, other.</summary>
    public string Kind { get; set; } = "other";
    /// <summary>Today's dollars per occurrence.</summary>
    public double Amount { get; set; }
    public int Year { get; set; }
    /// <summary>Occurrences (1 = once).</summary>
    public int Repeat { get; set; } = 1;
    /// <summary>Years between occurrences.</summary>
    public int Every { get; set; } = 1;
    public bool Essential { get; set; }
}

/// <summary>A Stocks portfolio linked into the plan, with its tax type and owner.</summary>
public sealed class AccountLink
{
    public string PortfolioId { get; set; } = "";
    public string TaxType { get; set; } = TaxTypes.Taxable;
    /// <summary>0 = primary, 1 = spouse, 2 = joint (taxable / cash only; see AccountOwners).</summary>
    public int Owner { get; set; }
    public bool Include { get; set; } = true;
}

/// <summary>Something not in Stocks: a 401(k), HSA, home equity, business, cash, insurance cash value.</summary>
public sealed class OutsideAsset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>roth, pretax, taxable, hsa, cash, realEstate, business, insurance, other.</summary>
    public string Type { get; set; } = TaxTypes.PreTax;
    public int Owner { get; set; }
    public double Value { get; set; }
    public double? CostBasis { get; set; }
    /// <summary>Stocks / bonds / cash mix (percent, should total 100) for invested accounts.</summary>
    public double StockPct { get; set; } = 60;
    public double BondPct { get; set; } = 35;
    public double CashPct { get; set; } = 5;
    public double IntlShare { get; set; } = 0.25;
    /// <summary>Real estate / business: growth a year (nominal).</summary>
    public double Growth { get; set; } = 0.03;
    /// <summary>Counted toward spending money (home equity is off by default: it's shelter, unless you'd downsize).</summary>
    public bool Spendable { get; set; } = true;
    /// <summary>Sale year for a business / property (proceeds go to taxable after capital-gains tax, after paying off the
    /// loan linked to it); 0 = never.</summary>
    public int SaleYear { get; set; }
    /// <summary>Real estate / business: the user said there's no loan on it (closes the "Any mortgage?" checklist item).</summary>
    public bool NoLoan { get; set; }
    /// <summary>Real estate: your main home, so a sale gets the IRC §121 exclusion ($250k single / $500k married filing
    /// jointly of gain). Null = the largest real-estate asset is taken as the main home.</summary>
    public bool? PrimaryHome { get; set; }
    /// <summary>Real estate sold in <see cref="SaleYear"/>: the next home bought that year (null = sell and rent). It becomes
    /// a property of its own from then on (counts in net worth and the estate), with its own mortgage when one is given.</summary>
    public HomePurchase? ReplaceWith { get; set; }
}

/// <summary>The home bought when a property is sold ("sell the house and buy a less expensive one"). Price and loan are in
/// today's dollars and grow with inflation to the sale year, like a goal; the payment comes from <see cref="Loans.Payment"/>.</summary>
public sealed class HomePurchase
{
    /// <summary>Price in today's dollars (inflated by each path's realized inflation to the sale year).</summary>
    public double Price { get; set; }
    /// <summary>Growth a year (nominal); null = the sold property's growth.</summary>
    public double? Growth { get; set; }
    /// <summary>New mortgage in today's dollars (0 = paid in cash from the sale proceeds, then savings).</summary>
    public double LoanAmount { get; set; }
    public double LoanRate { get; set; } = 0.065;
    public int LoanYears { get; set; } = 30;

    /// <summary>Monthly principal + interest on the new mortgage, in today's dollars.</summary>
    [JsonIgnore] public double MonthlyPayment => Loans.Payment(LoanAmount, LoanRate, LoanYears * 12);
}

public sealed class Liability
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "mortgage";
    public double Balance { get; set; }
    public double Rate { get; set; }
    public double MonthlyPayment { get; set; }
    /// <summary>Who owes it: 0 = primary, 1 = spouse, 2 = joint (shown in the editors and the estate notes).</summary>
    public int Owner { get; set; } = 2;
    /// <summary>The outside asset (real estate / business) this loan is on, or empty. A linked loan is edited from the
    /// asset's card too, counts against that asset's equity and is paid off from its sale (see <see cref="Loans"/>).</summary>
    public string LinkedAssetId { get; set; } = "";
    /// <summary>The year it's paid off (0 = not given). With the balance and rate, it sets the payment when no payment is
    /// entered, or the balance when only the payment and this are (see <see cref="Loans.Resolve"/>).</summary>
    public int PayoffYear { get; set; }
}

public sealed class HealthcareProfile
{
    /// <summary>Pre-65 coverage after leaving work (premium + typical out-of-pocket) per person per year, today's dollars.</summary>
    public double Pre65PerPerson { get; set; } = 12000;
    /// <summary>From 65: Medigap / Advantage + Part D base premium + out-of-pocket per person per year (Part B and IRMAA are added from the tables).</summary>
    public double MedicareExtrasPerPerson { get; set; } = 4500;
    /// <summary>Healthcare inflation (null = the table default).</summary>
    public double? Inflation { get; set; }
    /// <summary>Long-term-care insurance daily benefit (0 = none).</summary>
    public double LtcPolicyDaily { get; set; }
    /// <summary>Share of the pre-65 cost that is insurance premium (an HSA can't pay individual-market premiums; the rest
    /// is out-of-pocket care it can pay).</summary>
    public double Pre65PremiumShare { get; set; } = 0.7;
    /// <summary>Months of COBRA right after leaving work (an HSA can pay COBRA premiums).</summary>
    public int CobraMonths { get; set; }
    /// <summary>Share of the Medicare extras that is a Medigap premium (an HSA can't pay Medigap; it can pay Part B, Part D,
    /// Medicare Advantage premiums and out-of-pocket care).</summary>
    public double MedigapShare { get; set; } = 0.55;
}

public sealed class StrategyProfile
{
    /// <summary>conventional (taxable → pre-tax → Roth), proportional or bracket (fill the target bracket from pre-tax first).</summary>
    public string Withdrawal { get; set; } = "conventional";
    /// <summary>none, bracket, irmaa, fixed or auto (the optimizer's pick).</summary>
    public string RothConversion { get; set; } = "auto";
    public double ConversionBracket { get; set; } = 0.22;
    public double ConversionAmount { get; set; }
    /// <summary>Highest IRMAA tier conversions may reach (0 = stay at the standard premium).</summary>
    public int IrmaaMaxTier { get; set; }
    public bool Guardrails { get; set; }
    /// <summary>Years of essential spending gap held in cash / CDs (0 = no bucket strategy).</summary>
    public double BucketYears { get; set; } = 2;
    /// <summary>Save leftover pay to taxable while working (off = assume it's spent).</summary>
    public bool SaveSurplus { get; set; }
    /// <summary>Last year conversions may happen: life (through life expectancy, the default) or rmd (stop the year before
    /// the older spouse's RMDs start).</summary>
    public string ConversionEnd { get; set; } = "life";
}

public sealed class AssumptionsProfile
{
    public double? Inflation { get; set; }
    /// <summary>Added to every asset class's expected return (what-if slider; -0.02 = 2 points lower).</summary>
    public double ReturnAdjust { get; set; }
    /// <summary>Overrides by class id (us, intl, bonds, cash): expected return and volatility.</summary>
    public Dictionary<string, double[]> Classes { get; set; } = [];
    /// <summary>Heirs' tax rate on inherited pre-tax money.</summary>
    public double HeirsTaxRate { get; set; } = 0.24;
    /// <summary>Glide path: stock share at retirement and at 85 (0 = keep each account's own mix).</summary>
    public double StockPctAtRetirement { get; set; }
    public double StockPctAt85 { get; set; }
    /// <summary>Monte Carlo paths (5,000 default).</summary>
    public int Paths { get; set; } = 5000;
    public bool FatTails { get; set; } = true;
    /// <summary>parametric or historical (bootstrap) for the headline; both are always computed.</summary>
    public string Model { get; set; } = "parametric";
    /// <summary>Real discount rate for the Social Security break-even and lifetime values (about the 10-year TIPS real
    /// yield; 0.02 = 2%).</summary>
    public double SsDiscountRate { get; set; } = 0.02;
    /// <summary>Real return assumed for "claim early and invest the checks" (0 = the plan's expected real portfolio return).</summary>
    public double SsInvestReturn { get; set; }
}

public sealed class GivingProfile
{
    /// <summary>Charitable giving a year, today's dollars.</summary>
    public double Annual { get; set; }
    public bool UseQcd { get; set; } = true;
    /// <summary>State and local taxes + mortgage interest + other itemizable a year (for the bunching / DAF analysis).</summary>
    public double OtherItemized { get; set; }
}

public sealed class EstateProfile
{
    public DateOnly? BeneficiariesReviewed { get; set; }
    public DateOnly? WillReviewed { get; set; }
    public bool HasTrust { get; set; }
    public bool HasPoa { get; set; }
    public bool HasHealthcareDirective { get; set; }
    public double LifeInsurance { get; set; }
    public double LegacyGoal { get; set; }
}

/// <summary>
/// The household's retirement profile (kiosk: %APPDATA%\SideCarMonitor\retirement-profile.json, never committed).
/// Amounts are today's dollars a year unless named otherwise.
/// </summary>
public sealed class RetirementProfile
{
    /// <summary>2: account owners include joint (older files: married taxable / cash accounts owned by "you" become joint).
    /// 3: progressive setup (Quick start, the accuracy checklist); a profile finished with the old full wizard counts its
    /// spending, healthcare, other assets, pensions and work as entered.</summary>
    public int Version { get; set; } = 3;
    public DateTime? Updated { get; set; }
    public string? UpdatedBy { get; set; }
    /// <summary>Set up (Quick start or the full editor): the plan can run.</summary>
    public bool SetupDone { get; set; }
    /// <summary>quick (Quick start) or full (the editor / the old wizard); blank on older files.</summary>
    public string SetupMode { get; set; } = "";
    /// <summary>Quick start used a typical spending figure (no number typed); cleared once spending is confirmed.</summary>
    public bool SpendingTypical { get; set; }
    /// <summary>Accuracy checklist items whose section the user has saved (their values are real even when they equal a
    /// default): spending, healthcare, outside, income, work, magi... (see <see cref="Accuracy"/>).</summary>
    public List<string> Confirmed { get; set; } = [];
    /// <summary>Accuracy checklist items the user chose to skip ("use the estimate"): hidden from the list, not counted as done.</summary>
    public List<string> Skipped { get; set; } = [];
    /// <summary>married or single.</summary>
    public string Filing { get; set; } = "married";
    public string State { get; set; } = "CO";
    public PersonProfile Primary { get; set; } = new() { Name = "You" };
    public PersonProfile? Spouse { get; set; } = new() { Name = "Spouse" };
    public double EssentialSpending { get; set; } = 60000;
    public double DiscretionarySpending { get; set; } = 30000;
    /// <summary>Spending of the survivor as a share of the couple's (0.8 default).</summary>
    public double SurvivorSpendingPct { get; set; } = 0.8;
    /// <summary>Discretionary falls by this share a year from 75 ("retirement spending smile"); 0 = flat. Not used with a budget.</summary>
    public double DiscretionaryDeclineAfter75 { get; set; } = 0.01;
    /// <summary>The year-by-year budget (null = the simple essential + discretionary numbers). With a budget, the two numbers
    /// above are kept equal to its first year (<see cref="SideCarTasks.Retirement.Budget.Sync"/>).</summary>
    public BudgetProfile? Budget { get; set; }
    public List<Goal> Goals { get; set; } = [];
    public HealthcareProfile Healthcare { get; set; } = new();
    public List<IncomeStream> Income { get; set; } = [];
    public List<AccountLink> Accounts { get; set; } = [];
    public List<OutsideAsset> OutsideAssets { get; set; } = [];
    public List<Liability> Liabilities { get; set; } = [];
    public StrategyProfile Strategy { get; set; } = new();
    public AssumptionsProfile Assumptions { get; set; } = new();
    public GivingProfile Giving { get; set; } = new();
    public EstateProfile Estate { get; set; } = new();
    /// <summary>Modified AGI of the last two tax years as filed (Medicare IRMAA for this year and next looks back at them).</summary>
    public List<MagiYear> PriorMagi { get; set; } = [];
    /// <summary>The success rate "Get on track" aims for (0.80 default; the apps offer 70 / 80 / 90% or any level from 50 to
    /// 95%). With flexible (guardrail) spending, 75-85% is a common professional target (see <see cref="OnTrack"/>).</summary>
    public double TargetSuccess { get; set; } = OnTrack.DefaultTarget;

    [JsonIgnore] public bool Married => Filing == "married" && Spouse is not null;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public RetirementProfile Clone() => JsonSerializer.Deserialize<RetirementProfile>(JsonSerializer.Serialize(this, Json), Json)!;

    /// <summary>Clamps fields to sane ranges and fills ids, so a bad edit can't break the engine. Returns problems to show.</summary>
    public List<string> Normalize()
    {
        var problems = new List<string>();
        // A partial or hand-edited file can carry nulls (e.g. "primary": null); fill them so nothing downstream throws.
        Primary ??= new PersonProfile { Name = "You" };
        Goals ??= []; Income ??= []; Accounts ??= []; OutsideAssets ??= []; Liabilities ??= []; PriorMagi ??= [];
        Confirmed ??= []; Skipped ??= []; SetupMode ??= "";
        Healthcare ??= new(); Strategy ??= new(); Assumptions ??= new(); Giving ??= new(); Estate ??= new();
        Assumptions.Classes ??= [];
        Goals.RemoveAll(g => g is null); Income.RemoveAll(i => i is null); Accounts.RemoveAll(a => a is null);
        OutsideAssets.RemoveAll(a => a is null); Liabilities.RemoveAll(l => l is null);
        ScrubNumbers(this);
        Filing = Filing is "single" ? "single" : "married";
        if (Filing == "married") Spouse ??= new PersonProfile { Name = "Spouse" };
        State = string.IsNullOrWhiteSpace(State) ? "CO" : State.Trim().ToUpperInvariant();
        if (State != "CO") problems.Add($"Only Colorado state tax is modeled; {State} is treated as no state income tax.");
        foreach (var p in new[] { Primary, Spouse }.OfType<PersonProfile>())
        {
            p.LifeExpectancy = Math.Clamp(p.LifeExpectancy, 70, 105);
            p.RetireAge = Math.Clamp(p.RetireAge, 40, 80);
            p.SsClaimAge = Math.Clamp(p.SsClaimAge, 62, 70);
            p.RothShare = Math.Clamp(p.RothShare, 0, 1);
            p.Wages = Math.Max(0, p.Wages); p.BusinessIncome = Math.Max(0, p.BusinessIncome); p.SsPia = Math.Max(0, p.SsPia);
            p.Health = p.Health is "below" or "above" ? p.Health : "average";
            p.Sex = p.Sex is "male" or "female" ? p.Sex : "";
            if (p.SsStatement is { } st)
            {
                st.At62 = Math.Max(0, st.At62); st.AtFra = Math.Max(0, st.AtFra); st.At70 = Math.Max(0, st.At70);
                st.ByAge = (st.ByAge ?? []).Where(kv => kv.Key is >= 62 and <= 70 && double.IsFinite(kv.Value) && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                st.Earnings = (st.Earnings ?? []).Where(e => e is not null && e.Year is >= 1951 and <= 2100 && double.IsFinite(e.Amount) && e.Amount >= 0)
                    .GroupBy(e => e.Year).Select(g => g.Last()).OrderBy(e => e.Year).ToList();
                st.Source = st.Source is "import" or "csv" ? st.Source : "manual";
            }
            if (p.BirthDate is null) problems.Add($"{(p == Primary ? "Your" : (p.Name is { Length: > 0 } n ? n + "'s" : "Spouse's"))} birth date is missing.");
        }
        EssentialSpending = Math.Max(0, EssentialSpending);
        DiscretionarySpending = Math.Max(0, DiscretionarySpending);
        SurvivorSpendingPct = Math.Clamp(SurvivorSpendingPct, 0.4, 1);
        DiscretionaryDeclineAfter75 = Math.Clamp(DiscretionaryDeclineAfter75, 0, 0.05);
        Strategy.Withdrawal = Strategy.Withdrawal is "proportional" or "bracket" ? Strategy.Withdrawal : "conventional";
        Strategy.RothConversion = Strategy.RothConversion is "none" or "bracket" or "irmaa" or "fixed" ? Strategy.RothConversion : "auto";
        Strategy.ConversionBracket = Math.Clamp(Strategy.ConversionBracket, 0.10, 0.35);
        Strategy.BucketYears = Math.Clamp(Strategy.BucketYears, 0, 10);
        Strategy.IrmaaMaxTier = Math.Clamp(Strategy.IrmaaMaxTier, 0, 5);
        Assumptions.Paths = Math.Clamp(Assumptions.Paths, 500, 20000);
        Assumptions.ReturnAdjust = Math.Clamp(Assumptions.ReturnAdjust, -0.05, 0.05);
        Assumptions.HeirsTaxRate = Math.Clamp(Assumptions.HeirsTaxRate, 0, 0.5);
        Assumptions.SsDiscountRate = Math.Clamp(Assumptions.SsDiscountRate, -0.01, 0.06);
        Assumptions.SsInvestReturn = Math.Clamp(Assumptions.SsInvestReturn, 0, 0.10);
        Assumptions.Model = Assumptions.Model is "historical" ? "historical" : "parametric";
        TargetSuccess = TargetSuccess <= 0 ? OnTrack.DefaultTarget : Math.Clamp(TargetSuccess > 1 ? TargetSuccess / 100 : TargetSuccess, 0.5, 0.95);
        if (Version < 2)
        {
            // Before joint ownership existed, a married couple's brokerage and bank accounts were filed under the primary.
            if (Married)
            {
                foreach (var a in Accounts) if (a.Owner == 0 && AccountOwners.AllowsJoint(TaxTypes.Normalize(a.TaxType))) a.Owner = AccountOwners.Joint;
                foreach (var a in OutsideAssets) if (a.Owner == 0 && a.Type is TaxTypes.Taxable or TaxTypes.Cash) a.Owner = AccountOwners.Joint;
            }
            Version = 2;
        }
        if (Version < 3)
        {
            // The old seven-step wizard walked through these sections, so a finished profile has them entered.
            if (SetupDone) foreach (var id in Accuracy.WizardSections) if (!Confirmed.Contains(id)) Confirmed.Add(id);
            if (SetupDone && SetupMode.Length == 0) SetupMode = "full";
            Version = 3;
        }
        Confirmed = Confirmed.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct().ToList();
        Skipped = Skipped.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct().Where(c => !Confirmed.Contains(c)).ToList();
        if (Confirmed.Contains(Accuracy.Spending)) SpendingTypical = false;
        SetupMode = SetupMode is "quick" or "full" ? SetupMode : "";
        foreach (var a in Accounts) { a.TaxType = TaxTypes.Normalize(a.TaxType); a.Owner = AccountOwners.Normalize(a.Owner, a.TaxType, Married); }
        foreach (var a in OutsideAssets)
        {
            if (string.IsNullOrEmpty(a.Id)) a.Id = "oa_" + Guid.NewGuid().ToString("N")[..10];
            a.Owner = AccountOwners.Normalize(a.Owner, a.Type, Married);
            var sum = a.StockPct + a.BondPct + a.CashPct;
            if (sum > 0 && Math.Abs(sum - 100) > 0.5) { a.StockPct *= 100 / sum; a.BondPct *= 100 / sum; a.CashPct *= 100 / sum; }
            a.IntlShare = Math.Clamp(a.IntlShare, 0, 1);
            // The next home: real estate only; a blank price means sell and rent.
            if (a.ReplaceWith is { } r)
            {
                if (a.Type != "realEstate" || !(r.Price > 0)) a.ReplaceWith = null;
                else
                {
                    r.LoanAmount = Math.Clamp(r.LoanAmount, 0, r.Price);
                    r.LoanRate = Math.Clamp(r.LoanRate, 0, 0.5);
                    r.LoanYears = Math.Clamp(r.LoanYears, 1, 40);
                    if (r.Growth is { } g) r.Growth = Math.Clamp(g, -0.1, 0.2);
                }
            }
        }
        foreach (var g in Goals) { if (string.IsNullOrEmpty(g.Id)) g.Id = "g_" + Guid.NewGuid().ToString("N")[..10]; g.Repeat = Math.Clamp(g.Repeat, 1, 60); g.Every = Math.Clamp(g.Every, 1, 30); }
        foreach (var i in Income) { if (string.IsNullOrEmpty(i.Id)) i.Id = "in_" + Guid.NewGuid().ToString("N")[..10]; i.Owner = Math.Clamp(i.Owner, 0, 1); i.SurvivorPct = Math.Clamp(i.SurvivorPct, 0, 1); }
        foreach (var l in Liabilities) { if (string.IsNullOrEmpty(l.Id)) l.Id = "li_" + Guid.NewGuid().ToString("N")[..10]; l.Owner = Married ? Math.Clamp(l.Owner, 0, 2) : 0; }
        // Loans on a property: a link to an asset that's gone becomes a plain debt (nothing vanishes silently), one loan
        // per asset, and an asset with a loan isn't "no loan".
        var assetIds = OutsideAssets.Select(a => a.Id).ToHashSet();
        var linked = new HashSet<string>();
        foreach (var l in Liabilities)
        {
            l.LinkedAssetId = (l.LinkedAssetId ?? "").Trim();
            if (l.LinkedAssetId.Length > 0 && (!assetIds.Contains(l.LinkedAssetId) || !linked.Add(l.LinkedAssetId))) l.LinkedAssetId = "";
            l.Balance = Math.Max(0, l.Balance); l.Rate = Math.Clamp(l.Rate, 0, 0.5); l.MonthlyPayment = Math.Max(0, l.MonthlyPayment);
            l.PayoffYear = l.PayoffYear is >= 1950 and <= 2150 ? l.PayoffYear : 0;
        }
        foreach (var a in OutsideAssets) if (linked.Contains(a.Id)) a.NoLoan = false;
        foreach (var p in new[] { Primary, Spouse }.OfType<PersonProfile>()) p.BusinessW2Wages = Math.Max(0, p.BusinessW2Wages);
        Healthcare.Pre65PremiumShare = Math.Clamp(Healthcare.Pre65PremiumShare, 0, 1);
        Healthcare.MedigapShare = Math.Clamp(Healthcare.MedigapShare, 0, 1);
        Healthcare.CobraMonths = Math.Clamp(Healthcare.CobraMonths, 0, 36);
        Strategy.ConversionEnd = Strategy.ConversionEnd is "rmd" ? "rmd" : "life";
        if (Budget is { } budget)
        {
            SideCarTasks.Retirement.Budget.Clean(budget);
            if (budget.Items.Count == 0) Budget = null;
            else SideCarTasks.Retirement.Budget.Sync(this, DateTime.Today.Year);
        }
        // One entry per year, newest first; a blank or negative MAGI isn't an entry.
        PriorMagi = (PriorMagi ?? []).Where(m => m is not null && m.Year > 1990 && m.Magi > 0)
            .GroupBy(m => m.Year).Select(g => g.Last()).OrderByDescending(m => m.Year).ToList();
        foreach (var m in PriorMagi) m.Filing = m.Filing is "single" ? "single" : "married";
        return problems;
    }

    /// <summary>Replaces NaN / infinity (the JSON options accept "NaN") in every number of the profile with 0 (or null),
    /// so a bad value from an editor can't poison the whole projection.</summary>
    private static void ScrubNumbers(object? o, int depth = 0)
    {
        if (o is null || depth > 4) return;
        if (o is System.Collections.IEnumerable list and not string)
        {
            foreach (var item in list) ScrubNumbers(item, depth + 1);
            return;
        }
        if (o.GetType().Namespace != typeof(RetirementProfile).Namespace) return;
        foreach (var prop in o.GetType().GetProperties())
        {
            if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0) continue;
            if (prop.PropertyType == typeof(double)) { if (!double.IsFinite((double)prop.GetValue(o)!)) prop.SetValue(o, 0.0); }
            else if (prop.PropertyType == typeof(double?)) { if (prop.GetValue(o) is double d && !double.IsFinite(d)) prop.SetValue(o, null); }
            else if (!prop.PropertyType.IsValueType && prop.PropertyType != typeof(string)) ScrubNumbers(prop.GetValue(o), depth + 1);
        }
    }

    /// <summary>A starting profile: married, Colorado, ages from nothing (asked first), retire at 65, claim at 67, 95 life
    /// expectancy, $60k essential + $30k discretionary, 2 years in the cash bucket. With only birth dates added it gives a
    /// complete plan (<see cref="QuickStart"/> fills the rest; <see cref="Accuracy"/> lists what's assumed).</summary>
    public static RetirementProfile Default() => new();
}
