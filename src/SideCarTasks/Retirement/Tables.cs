using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SideCarTasks.Retirement;

/// <summary>One tax year's federal figures (from RetirementTables/federal-YYYY.json, or projected from the latest
/// published year by inflation when <see cref="Projected"/>).</summary>
public sealed class FederalYear
{
    public int Year { get; init; }
    public bool Projected { get; init; }
    public required double[][] OrdinarySingle { get; init; }   // [threshold, rate]
    public required double[][] OrdinaryMfj { get; init; }
    public double StdSingle { get; init; }
    public double StdMfj { get; init; }
    public double Add65Married { get; init; }
    public double Add65Unmarried { get; init; }
    public double SeniorAmount { get; init; }
    public double SeniorPhaseSingle { get; init; }
    public double SeniorPhaseJoint { get; init; }
    public double SeniorRate { get; init; }
    public int SeniorFirst { get; init; }
    public int SeniorLast { get; init; }
    public double[] LtcgSingle { get; init; } = [];             // [0% top, 15% top]
    public double[] LtcgMfj { get; init; } = [];
    public double NiitRate { get; init; }
    public double NiitSingle { get; init; }
    public double NiitMfj { get; init; }
    public double[] SsTaxSingle { get; init; } = [];            // base, adjusted base
    public double[] SsTaxMfj { get; init; } = [];
    public double Cola { get; init; }
    public double WageBase { get; init; }
    public double[] EarningsTest { get; init; } = [];
    public double[] BendPoints { get; init; } = [];
    public double PartB { get; init; }
    public double PartBDeductible { get; init; }
    public double[] IrmaaSingle { get; init; } = [];
    public double[] IrmaaMfj { get; init; } = [];
    public double[] IrmaaPartB { get; init; } = [];             // total monthly Part B premium per tier (6)
    public double[] IrmaaPartD { get; init; } = [];             // monthly Part D add-on per tier (6)
    public Dictionary<string, double> Limits { get; init; } = [];
    public double QcdLimit { get; init; }
    public double QcdAge { get; init; } = 70.5;
    public double EstateExclusion { get; init; }
    public double GiftExclusion { get; init; }
    public double EstateTopRate { get; init; } = 0.4;
    public Dictionary<string, string> Sources { get; init; } = [];

    public double Limit(string key) => Limits.GetValueOrDefault(key);
    public double[][] Ordinary(bool joint) => joint ? OrdinaryMfj : OrdinarySingle;
    public double[] Ltcg(bool joint) => joint ? LtcgMfj : LtcgSingle;
    public double[] Irmaa(bool joint) => joint ? IrmaaMfj : IrmaaSingle;

    /// <summary>Additional 0.9% Medicare tax thresholds (wages + self-employment earnings; not indexed by law).</summary>
    public double AddlMedicareSingle { get; init; } = 200000;
    public double AddlMedicareJoint { get; init; } = 250000;
    /// <summary>§199A: taxable-income threshold where the wage limit and the SSTB phase-out begin (indexed), the width of
    /// the phase-in range (OBBBA: $75,000 / $150,000), and the minimum deduction for at least $1,000 of active QBI.</summary>
    public double QbiThresholdSingle { get; init; }
    public double QbiThresholdJoint { get; init; }
    public double QbiRangeSingle { get; init; }
    public double QbiRangeJoint { get; init; }
    public double QbiMinimum { get; init; }
    public double QbiMinimumQbi { get; init; }
    /// <summary>OBBBA charitable rules (2026+): non-itemizer cash deduction (not indexed), 0.5% of AGI floor for
    /// itemizers, and itemized deductions worth at most 35% in the 37% bracket. Zero = rule not in effect.</summary>
    public double NonItemizerCharitySingle { get; init; }
    public double NonItemizerCharityJoint { get; init; }
    public double CharityFloorPct { get; init; }
    public double ItemizedCapRate { get; init; }

    /// <summary>The top IRMAA tier ($500k / $750k) is frozen through 2027 and indexed to CPI-U from 2028
    /// (42 U.S.C. 1395r(i)(3)(C)).</summary>
    public const int IrmaaTopFrozenThrough = 2027;

    /// <summary>This year's figures carried forward <paramref name="years"/> years at <paramref name="inflation"/> a
    /// year (the mean-inflation projection; see <see cref="Index"/>).</summary>
    public FederalYear Inflate(int years, double inflation)
    {
        if (years == 0) return this;
        var target = Year + years;
        var top = Math.Pow(1 + inflation, Math.Max(0, target - Math.Max(Year, IrmaaTopFrozenThrough)));
        return Index(target, Math.Pow(1 + inflation, years), top);
    }

    /// <summary>
    /// This year's figures indexed by <paramref name="factor"/> (the cumulative CPI from this table's year to
    /// <paramref name="year"/>; each Monte Carlo path passes its own realized inflation). Indexed: brackets, standard
    /// deduction, 65+ additions, capital-gains breakpoints, IRMAA tiers 1-4, Medicare premiums, wage base, earnings test,
    /// bend points, contribution limits, QCD limit, §199A threshold and minimum, estate exclusion and the gift exclusion
    /// (down to $1,000). Not indexed by law: NIIT and the additional Medicare tax thresholds, Social Security taxation
    /// thresholds, the senior deduction, the §199A phase-in width, the non-itemizer charity amounts; the top IRMAA tier
    /// uses <paramref name="topTierFactor"/> (indexed only from 2028). The IRS rounds to $50; projections don't bother.
    /// </summary>
    public FederalYear Index(int year, double factor, double topTierFactor)
    {
        if (year == Year && Math.Abs(factor - 1) < 1e-12) return this;
        var f = double.IsFinite(factor) && factor > 0 ? factor : 1;
        var ft = double.IsFinite(topTierFactor) && topTierFactor > 0 ? topTierFactor : 1;
        double[][] Br(double[][] b) => b.Select(r => new[] { r[0] * f, r[1] }).ToArray();
        double[] M(double[] a) => a.Select(x => x * f).ToArray();
        var irmaaS = IrmaaSingle.Select((x, i) => i == IrmaaSingle.Length - 1 ? x * ft : x * f).ToArray();
        var irmaaJ = IrmaaMfj.Select((x, i) => i == IrmaaMfj.Length - 1 ? x * ft : x * f).ToArray();
        return new FederalYear
        {
            Year = year, Projected = true,
            OrdinarySingle = Br(OrdinarySingle), OrdinaryMfj = Br(OrdinaryMfj),
            StdSingle = StdSingle * f, StdMfj = StdMfj * f, Add65Married = Add65Married * f, Add65Unmarried = Add65Unmarried * f,
            SeniorAmount = SeniorAmount, SeniorPhaseSingle = SeniorPhaseSingle, SeniorPhaseJoint = SeniorPhaseJoint, SeniorRate = SeniorRate,
            SeniorFirst = SeniorFirst, SeniorLast = SeniorLast,
            LtcgSingle = M(LtcgSingle), LtcgMfj = M(LtcgMfj),
            NiitRate = NiitRate, NiitSingle = NiitSingle, NiitMfj = NiitMfj, SsTaxSingle = SsTaxSingle, SsTaxMfj = SsTaxMfj,
            Cola = Cola, WageBase = WageBase * f, EarningsTest = M(EarningsTest), BendPoints = M(BendPoints),
            PartB = PartB * f, PartBDeductible = PartBDeductible * f,
            IrmaaSingle = irmaaS, IrmaaMfj = irmaaJ, IrmaaPartB = M(IrmaaPartB), IrmaaPartD = M(IrmaaPartD),
            Limits = Limits.ToDictionary(kv => kv.Key, kv => kv.Key.EndsWith("Rate", StringComparison.Ordinal) ? kv.Value : kv.Value * f),
            QcdLimit = QcdLimit * f, QcdAge = QcdAge, EstateExclusion = EstateExclusion * f,
            GiftExclusion = Math.Max(GiftExclusion, Math.Floor(GiftExclusion * f / 1000) * 1000), EstateTopRate = EstateTopRate,
            AddlMedicareSingle = AddlMedicareSingle, AddlMedicareJoint = AddlMedicareJoint,
            QbiThresholdSingle = QbiThresholdSingle * f, QbiThresholdJoint = QbiThresholdJoint * f, QbiRangeSingle = QbiRangeSingle, QbiRangeJoint = QbiRangeJoint,
            QbiMinimum = QbiMinimum * f, QbiMinimumQbi = QbiMinimumQbi,
            NonItemizerCharitySingle = NonItemizerCharitySingle, NonItemizerCharityJoint = NonItemizerCharityJoint,
            CharityFloorPct = CharityFloorPct, ItemizedCapRate = ItemizedCapRate,
            Sources = Sources,
        };
    }
}

/// <summary>Colorado's figures for a year. QbiAddbackAgiSingle / QbiAddbackAgiJoint: the federal §199A deduction is added
/// back when federal AGI is at least this much (negative = no addback).</summary>
public sealed record ColoradoYear(int Year, double Rate, double Pension55, double Pension65, int SsFullFrom, double SsFull55Single, double SsFull55Joint,
    double[][]? Brackets = null, double QbiAddbackAgiSingle = -1, double QbiAddbackAgiJoint = -1);

/// <summary>Colorado long-term-care cost medians (CareScout / Genworth survey), annual.</summary>
public sealed record LtcCosts(int Year, double InHome, double AssistedLiving, double NursingSemiPrivate, double NursingPrivate, string Source);

public sealed record AssetClassAssumption(string Id, string Name, double Mean, double Vol, double Yield);

/// <summary>Default capital-market assumptions (RetirementTables/capital-markets.json).</summary>
public sealed record MarketAssumptions(
    IReadOnlyList<AssetClassAssumption> Classes, double[][] Correlation,
    double InflationMean, double InflationVol, double InflationPersistence, double HealthcareInflation, int FatTailDf);

/// <summary>One historical year (Damodaran 1928-2025): S&P 500 total return, 3-month T-bill, 10-year Treasury,
/// Baa corporate, CPI-U Dec/Dec.</summary>
public readonly record struct HistoryYear(int Year, double Stocks, double Bills, double Bonds, double Baa, double Cpi);

/// <summary>
/// The retirement planner's reference tables, embedded from src/SideCarTasks/RetirementTables (one file per subject,
/// each with its year and official source URLs; see docs/retirement-planner.md for the yearly update). Years after the
/// latest published file are projected by inflation; years before the earliest use the earliest.
/// </summary>
public static class Tables
{
    private static readonly Lazy<IReadOnlyList<FederalYear>> FederalYears = new(LoadFederal);
    private static readonly Lazy<IReadOnlyList<ColoradoYear>> ColoradoYears = new(LoadColorado);
    private static readonly Lazy<(Dictionary<int, double> Uniform, (int BornThrough, int Age)[] Start)> RmdData = new(LoadRmd);
    private static readonly Lazy<MarketAssumptions> MarketData = new(LoadMarket);
    private static readonly Lazy<IReadOnlyList<HistoryYear>> HistoryData = new(LoadHistory);

    public static IReadOnlyList<FederalYear> PublishedFederal => FederalYears.Value;
    public static int LatestFederalYear => FederalYears.Value[^1].Year;
    public static MarketAssumptions Market => MarketData.Value;
    public static IReadOnlyList<HistoryYear> History => HistoryData.Value;
    public static IReadOnlyDictionary<int, double> UniformLifetime => RmdData.Value.Uniform;

    /// <summary>The federal figures for <paramref name="year"/>: the published file, else the latest projected forward at
    /// <paramref name="inflation"/>.</summary>
    public static FederalYear Federal(int year, double inflation = 0.025)
    {
        var all = FederalYears.Value;
        var exact = all.FirstOrDefault(f => f.Year == year);
        if (exact is not null) return exact;
        if (year < all[0].Year) return all[0];
        var latest = all[^1];
        return latest.Inflate(year - latest.Year, inflation);
    }

    private static readonly Lazy<LtcCosts> LtcData = new(() =>
    {
        var l = Json("colorado.json")["longTermCare"]!;
        return new LtcCosts((int)D(l["year"]), D(l["inHomeCare"]), D(l["assistedLiving"]), D(l["nursingHomeSemiPrivate"]), D(l["nursingHomePrivate"]), l["source"]?.ToString() ?? "");
    });

    private static readonly Lazy<JsonNode> BudgetTemplateData = new(() => Json("budget-template.json"));

    /// <summary>The typical retiree budget template (BLS Consumer Expenditure Survey shares, 65+; see <see cref="Budget.Seed"/>).</summary>
    public static JsonNode BudgetTemplate => BudgetTemplateData.Value;

    /// <summary>Colorado long-term-care costs (survey year's dollars).</summary>
    public static LtcCosts ColoradoLtc => LtcData.Value;

    public static ColoradoYear Colorado(int year)
    {
        var all = ColoradoYears.Value;
        return all.LastOrDefault(c => c.Year <= year) ?? all[0];
    }

    /// <summary>RMD start age by birth year (SECURE 2.0: 73 for 1951-1959, 75 for 1960 and later).</summary>
    public static int RmdStartAge(int birthYear) => RmdData.Value.Start.First(s => birthYear <= s.BornThrough).Age;

    /// <summary>Uniform Lifetime Table distribution period (Pub. 590-B Table III); 0 below 72.</summary>
    public static double RmdDivisor(int age)
    {
        var t = RmdData.Value.Uniform;
        if (age < 72) return 0;
        return t.TryGetValue(Math.Min(age, 120), out var d) ? d : 2.0;
    }

    // ---- Loading ----

    private static Stream Resource(string name) =>
        typeof(Tables).Assembly.GetManifestResourceStream("RetirementTables." + name)
        ?? throw new InvalidOperationException($"Retirement table {name} is missing from the build");

    private static IEnumerable<string> ResourceNames(string prefix) =>
        typeof(Tables).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("RetirementTables." + prefix, StringComparison.Ordinal))
            .Select(n => n["RetirementTables.".Length..]);

    private static JsonNode Json(string name)
    {
        using var s = Resource(name);
        return JsonNode.Parse(s, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })!;
    }

    private static double D(JsonNode? n) => n?.GetValue<double>() ?? 0;
    private static double[] A(JsonNode? n) => n is JsonArray a ? a.Select(D).ToArray() : [];
    private static double[][] Br(JsonNode? n) => n is JsonArray a ? a.Select(r => A(r)).ToArray() : [];

    internal static FederalYear ParseFederal(JsonNode j) => new()
    {
        Year = j["year"]!.GetValue<int>(),
        OrdinarySingle = Br(j["ordinary"]?["single"]), OrdinaryMfj = Br(j["ordinary"]?["mfj"]),
        StdSingle = D(j["standardDeduction"]?["single"]), StdMfj = D(j["standardDeduction"]?["mfj"]),
        Add65Married = D(j["additional65"]?["married"]), Add65Unmarried = D(j["additional65"]?["unmarried"]),
        SeniorAmount = D(j["seniorDeduction"]?["amount"]), SeniorPhaseSingle = D(j["seniorDeduction"]?["phaseoutSingle"]),
        SeniorPhaseJoint = D(j["seniorDeduction"]?["phaseoutJoint"]), SeniorRate = D(j["seniorDeduction"]?["rate"]),
        SeniorFirst = (int)D(j["seniorDeduction"]?["firstYear"]), SeniorLast = (int)D(j["seniorDeduction"]?["lastYear"]),
        LtcgSingle = A(j["ltcg"]?["single"]), LtcgMfj = A(j["ltcg"]?["mfj"]),
        NiitRate = D(j["niit"]?["rate"]), NiitSingle = D(j["niit"]?["single"]), NiitMfj = D(j["niit"]?["mfj"]),
        SsTaxSingle = A(j["ssTaxation"]?["single"]), SsTaxMfj = A(j["ssTaxation"]?["mfj"]),
        Cola = D(j["socialSecurity"]?["cola"]), WageBase = D(j["socialSecurity"]?["wageBase"]),
        EarningsTest = A(j["socialSecurity"]?["earningsTest"]), BendPoints = A(j["socialSecurity"]?["bendPoints"]),
        PartB = D(j["medicare"]?["partB"]), PartBDeductible = D(j["medicare"]?["partBDeductible"]),
        IrmaaSingle = A(j["medicare"]?["irmaa"]?["single"]), IrmaaMfj = A(j["medicare"]?["irmaa"]?["mfj"]),
        IrmaaPartB = A(j["medicare"]?["irmaa"]?["partB"]), IrmaaPartD = A(j["medicare"]?["irmaa"]?["partD"]),
        Limits = (j["limits"] as JsonObject ?? []).Where(kv => kv.Value is JsonValue).ToDictionary(kv => kv.Key, kv => D(kv.Value)),
        QcdLimit = D(j["qcd"]?["limit"]), QcdAge = j["qcd"]?["age"] is { } qa ? D(qa) : 70.5,
        EstateExclusion = D(j["estate"]?["exclusion"]), GiftExclusion = D(j["estate"]?["annualGiftExclusion"]),
        EstateTopRate = j["estate"]?["topRate"] is { } tr ? D(tr) : 0.4,
        Sources = (j["sources"] as JsonObject ?? []).ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? ""),
        AddlMedicareSingle = j["payroll"]?["additionalMedicareSingle"] is { } ams ? D(ams) : 200000,
        AddlMedicareJoint = j["payroll"]?["additionalMedicareJoint"] is { } amj ? D(amj) : 250000,
        QbiThresholdSingle = D(j["qbi"]?["thresholdSingle"]), QbiThresholdJoint = D(j["qbi"]?["thresholdJoint"]),
        QbiRangeSingle = D(j["qbi"]?["phaseInSingle"]), QbiRangeJoint = D(j["qbi"]?["phaseInJoint"]),
        QbiMinimum = D(j["qbi"]?["minimumDeduction"]), QbiMinimumQbi = D(j["qbi"]?["minimumActiveQbi"]),
        NonItemizerCharitySingle = D(j["charitable"]?["nonItemizerSingle"]), NonItemizerCharityJoint = D(j["charitable"]?["nonItemizerJoint"]),
        CharityFloorPct = D(j["charitable"]?["itemizerFloorPctOfAgi"]), ItemizedCapRate = D(j["charitable"]?["itemizedBenefitCapRate"]),
    };

    private static IReadOnlyList<FederalYear> LoadFederal() =>
        ResourceNames("federal-").Select(n => ParseFederal(Json(n))).OrderBy(f => f.Year).ToList();

    private static IReadOnlyList<ColoradoYear> LoadColorado() =>
        (Json("colorado.json")["years"] as JsonArray ?? []).Select(y => new ColoradoYear(
            y!["year"]!.GetValue<int>(), D(y["rate"]), D(y["pensionSubtraction"]?["age55to64"]), D(y["pensionSubtraction"]?["age65plus"]),
            (int)D(y["socialSecurity"]?["fullFrom"]), D(y["socialSecurity"]?["fullFrom55IfAgiUnderSingle"]), D(y["socialSecurity"]?["fullFrom55IfAgiUnderJoint"]),
            y["brackets"] is JsonArray ? Br(y["brackets"]) : null,
            y["qbiAddback"]?["agiSingle"] is { } qs ? D(qs) : -1, y["qbiAddback"]?["agiJoint"] is { } qj ? D(qj) : -1))
        .OrderBy(c => c.Year).ToList();

    private static (Dictionary<int, double>, (int, int)[]) LoadRmd()
    {
        var j = Json("rmd.json");
        var uniform = (j["uniformLifetime"] as JsonObject ?? []).ToDictionary(kv => int.Parse(kv.Key, CultureInfo.InvariantCulture), kv => D(kv.Value));
        var start = (j["startAge"] as JsonArray ?? []).Select(s => ((int)D(s!["bornThrough"]), (int)D(s["age"]))).OrderBy(s => s.Item1).ToArray();
        return (uniform, start);
    }

    private static MarketAssumptions LoadMarket()
    {
        var j = Json("capital-markets.json");
        var yields = j["yields"] as JsonObject ?? [];
        var classes = (j["classes"] as JsonArray ?? []).Select(c => new AssetClassAssumption(
            c!["id"]!.GetValue<string>(), c["name"]!.GetValue<string>(), D(c["mean"]), D(c["vol"]), D(yields[c["id"]!.GetValue<string>()]))).ToList();
        return new MarketAssumptions(classes, Br(j["correlation"]), D(j["inflation"]?["mean"]), D(j["inflation"]?["vol"]),
            D(j["inflation"]?["persistence"]), D(j["healthcareInflation"]), (int)D(j["fatTailsDegreesOfFreedom"]));
    }

    private static IReadOnlyList<HistoryYear> LoadHistory()
    {
        using var s = Resource("history-returns.csv");
        using var r = new StreamReader(s);
        var list = new List<HistoryYear>();
        r.ReadLine();
        while (r.ReadLine() is { } line)
        {
            var p = line.Split(',');
            if (p.Length < 6 || !int.TryParse(p[0], out var y)) continue;
            double F(string x) => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            list.Add(new HistoryYear(y, F(p[1]), F(p[2]), F(p[3]), F(p[4]), F(p[5])));
        }
        return list;
    }
}
