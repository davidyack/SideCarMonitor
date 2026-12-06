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
    /// <summary>Sale year for a business / property (proceeds go to taxable after capital-gains tax); 0 = never.</summary>
    public int SaleYear { get; set; }
}

public sealed class Liability
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "mortgage";
    public double Balance { get; set; }
    public double Rate { get; set; }
    public double MonthlyPayment { get; set; }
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
    public int Version { get; set; } = 1;
    public DateTime? Updated { get; set; }
    public string? UpdatedBy { get; set; }
    /// <summary>Finished the first-run wizard.</summary>
    public bool SetupDone { get; set; }
    /// <summary>married or single.</summary>
    public string Filing { get; set; } = "married";
    public string State { get; set; } = "CO";
    public PersonProfile Primary { get; set; } = new() { Name = "You" };
    public PersonProfile? Spouse { get; set; } = new() { Name = "Spouse" };
    public double EssentialSpending { get; set; } = 60000;
    public double DiscretionarySpending { get; set; } = 30000;
    /// <summary>Spending of the survivor as a share of the couple's (0.8 default).</summary>
    public double SurvivorSpendingPct { get; set; } = 0.8;
    /// <summary>Discretionary falls by this share a year from 75 ("retirement spending smile"); 0 = flat.</summary>
    public double DiscretionaryDeclineAfter75 { get; set; } = 0.01;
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
        Assumptions.Model = Assumptions.Model is "historical" ? "historical" : "parametric";
        foreach (var a in Accounts) { a.TaxType = TaxTypes.Normalize(a.TaxType); a.Owner = Math.Clamp(a.Owner, 0, 1); }
        foreach (var a in OutsideAssets)
        {
            if (string.IsNullOrEmpty(a.Id)) a.Id = "oa_" + Guid.NewGuid().ToString("N")[..10];
            a.Owner = Math.Clamp(a.Owner, 0, 1);
            var sum = a.StockPct + a.BondPct + a.CashPct;
            if (sum > 0 && Math.Abs(sum - 100) > 0.5) { a.StockPct *= 100 / sum; a.BondPct *= 100 / sum; a.CashPct *= 100 / sum; }
            a.IntlShare = Math.Clamp(a.IntlShare, 0, 1);
        }
        foreach (var g in Goals) { if (string.IsNullOrEmpty(g.Id)) g.Id = "g_" + Guid.NewGuid().ToString("N")[..10]; g.Repeat = Math.Clamp(g.Repeat, 1, 60); g.Every = Math.Clamp(g.Every, 1, 30); }
        foreach (var i in Income) { if (string.IsNullOrEmpty(i.Id)) i.Id = "in_" + Guid.NewGuid().ToString("N")[..10]; i.Owner = Math.Clamp(i.Owner, 0, 1); i.SurvivorPct = Math.Clamp(i.SurvivorPct, 0, 1); }
        foreach (var l in Liabilities) if (string.IsNullOrEmpty(l.Id)) l.Id = "li_" + Guid.NewGuid().ToString("N")[..10];
        return problems;
    }

    /// <summary>A starting profile for the first-run wizard: married, Colorado, ages from nothing (asked first),
    /// retire at 65, claim at 67, 95 life expectancy, $60k essential + $30k discretionary, 2 years in the cash bucket.</summary>
    public static RetirementProfile Default() => new();
}
