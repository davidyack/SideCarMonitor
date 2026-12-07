namespace SideCarTasks.Retirement;

/// <summary>Changes that aren't part of the profile: stress-test events (deaths, long-term care, shocks).</summary>
public sealed class Overrides
{
    /// <summary>Age at which a person dies (index 0 primary, 1 spouse); null = their life expectancy.</summary>
    public int?[] DeathAge { get; set; } = [null, null];
    /// <summary>Plan everyone to this age instead (longevity test).</summary>
    public int? PlanToAge { get; set; }
    /// <summary>Long-term care: person, start age, years, annual cost today's dollars.</summary>
    public (int Person, int Age, int Years, double Annual)? Ltc { get; set; }
    /// <summary>Healthcare costs multiplied (healthcare shock).</summary>
    public double HealthcareFactor { get; set; } = 1;
    /// <summary>Extra healthcare inflation a year.</summary>
    public double HealthcareInflationAdd { get; set; }
    /// <summary>Fixed conversion amounts by calendar year (today's dollars); used by what-ifs ("convert $50k this year").</summary>
    public Dictionary<int, double> ConversionByYear { get; set; } = [];
    /// <summary>One-time expenses by calendar year (today's dollars).</summary>
    public Dictionary<int, double> ExtraExpense { get; set; } = [];
    /// <summary>Disability what-if: the age (decimal) each person becomes disabled (null = not). See <see cref="ScenarioChanges.DisabledAge"/>.</summary>
    public double?[] DisabledAge { get; set; } = [null, null];
    /// <summary>More care episodes (home care what-if and stress), on top of <see cref="Ltc"/>.</summary>
    public List<CareEpisode> Care { get; set; } = [];
    /// <summary>Overrides the profile's long-term-care policy daily benefit.</summary>
    public double? LtcPolicyDaily { get; set; }
    /// <summary>Notes from applying a what-if (e.g. a disability after retirement changes nothing).</summary>
    public List<string> Notes { get; set; } = [];
}

/// <summary>
/// A profile compiled into flat numbers for the projection (so Monte Carlo runs don't touch the profile). Built once
/// per scenario by <see cref="Compile"/>.
/// </summary>
public sealed class Household
{
    public int StartYear;
    public int Years;
    public bool Married;
    public readonly int[] BirthYear = new int[2];
    public readonly int[] BirthMonth = new int[2];
    public readonly int[] DeathAge = new int[2];
    public readonly double[] RetireAge = new double[2];
    public readonly double[] Wages = new double[2];
    public readonly double[] Business = new double[2];
    public readonly double[] Raise = new double[2];
    public readonly double[] DeferralPre = new double[2];
    public readonly double[] DeferralRoth = new double[2];
    public readonly double[] Match = new double[2];
    public readonly double[] IraPre = new double[2];
    public readonly double[] IraRoth = new double[2];
    public readonly double[] HsaContrib = new double[2];
    public readonly double[] BizPlan = new double[2];
    public readonly double[] TaxableSave = new double[2];
    public readonly double[] Pia = new double[2];
    public readonly double[] ClaimAge = new double[2];
    public readonly int[] RmdAge = new int[2];
    public readonly bool[] HasPerson = new bool[2];
    public readonly bool[] EmployerCoverage = new bool[2];
    /// <summary>Age (decimal) when HSA contributions must stop: 65 when Medicare starts at 65; when Medicare is delayed
    /// past 65 (employer coverage), 6 months before Part A starts (it's backdated up to 6 months, never before 65).</summary>
    public readonly double[] HsaStopAge = new double[2];
    /// <summary>Age (decimal) when Medicare premiums start (65, or retirement when employer coverage continues past 65).</summary>
    public readonly double[] MedicareStartAge = new double[2];
    public readonly bool[] BusinessSstb = new bool[2];
    public readonly double[] BusinessW2 = new double[2];
    /// <summary>The projection's first year is only the rest of this calendar year: this fraction of it (Dec 6 → 26/365).</summary>
    public double FirstYearFraction = 1;
    /// <summary>MAGI as filed for the year before the plan starts [0] and two years before [1] (IRMAA lookback); NaN = unknown.</summary>
    public readonly double[] PriorMagi = [double.NaN, double.NaN];
    public readonly bool[] PriorMagiJoint = new bool[2];

    public double Essential, Discretionary, SurvivorPct, DiscDecline, Giving, OtherItemized;
    public bool UseQcd;
    /// <summary>The year-by-year budget (null = the flat numbers). The projection scales it by <see cref="Essential"/> /
    /// RefE and <see cref="Discretionary"/> / RefD, so what-ifs that change those numbers still work.</summary>
    public BudgetArrays? Budget;
    public double[] GoalEssential = [];      // real $ by plan year
    public double[] GoalDisc = [];
    public double[] Extra = [];
    public double Pre65, MedExtras, HealthInfl, HealthFactor = 1;
    public double Pre65PremiumShare = 0.7, MedigapShare = 0.55;
    public int CobraMonths;
    /// <summary>Long-term-care episodes (stress tests and the home-care what-if), each paid net of the policy.</summary>
    public List<CareEpisode> Care = [];
    public double LtcPolicyAnnual;
    /// <summary>Disability what-if: onset age (decimal) per person, NaN = not disabled. SSDI from 5 months after it at 100%
    /// of the PIA (computed at onset), no earnings test, Medicare 24 months after entitlement.</summary>
    public readonly double[] DisabledAge = [double.NaN, double.NaN];
    public bool Disabled(int p) => !double.IsNaN(DisabledAge[p]);
    /// <summary>Months from disability onset to SSDI entitlement (the 5-full-month waiting period) and to Medicare (24 more).</summary>
    public const double SsdiWaitMonths = 5, MedicareWaitMonths = 24;

    public sealed record Stream(int Owner, double Annual, double StartAge, double EndAge, double Cola, double SurvivorPct, bool Taxable, bool Guaranteed);
    public List<Stream> Streams = [];

    // Starting balances
    public double Taxable, TaxableBasis, Cash, Hsa;
    /// <summary>Taxable (invested) value by owner: primary, spouse, joint (for the step-up at a death).</summary>
    public readonly double[] TaxableByOwner = new double[3];
    public readonly double[] PreTax = new double[2];
    public readonly double[] Roth = new double[2];
    // Asset mixes (us, intl, bonds, cash) per bucket
    public double[] WTaxable = [0.45, 0.15, 0.35, 0.05];
    public double[] WPreTax = [0.45, 0.15, 0.35, 0.05];
    public double[] WRoth = [0.6, 0.2, 0.2, 0];
    public double[] WHsa = [0.6, 0.2, 0.2, 0];
    public double IntlShare = 0.25;
    public double StockAtRetire, StockAt85;   // glide path (0 = off)

    public sealed record Illiquid(string Name, string Type, double Value, double Basis, double Growth, bool Spendable, int SaleYear, string Id = "", bool PrimaryHome = false);
    public List<Illiquid> Illiquids = [];
    /// <summary>A debt; <paramref name="Asset"/> is the index in <see cref="Illiquids"/> of the property it's on (-1 = none):
    /// it counts against that property's equity and is paid off from its sale.</summary>
    public sealed record Debt(string Name, double Balance, double Rate, double Monthly, int Asset = -1);
    public List<Debt> Debts = [];
    /// <summary>A home bought when <paramref name="Sold"/> (an index in <see cref="Illiquids"/>) is sold: the price and loan in
    /// today's dollars (inflated by the path's realized inflation to the sale), the new home's slot in <see cref="Illiquids"/>
    /// (value 0 until bought) and its mortgage's slot in <see cref="Debts"/> (-1 = paid in cash; balance 0 until bought).</summary>
    public sealed record Purchase(int Sold, double Price, double Loan, double Rate, int Months, int Home, int Debt);
    public List<Purchase> Purchases = [];

    /// <summary>Illiquid assets (real estate, business...) net of the loans linked to them: the equity.</summary>
    public double IlliquidEquity() => Illiquids.Sum(i => i.Value) - Debts.Where(d => d.Asset >= 0).Sum(d => d.Balance);

    // Strategy
    public string Withdrawal = "conventional";
    public string Conversion = "none";
    public double ConvBracket = 0.22, ConvAmount;
    public int IrmaaMaxTier;
    public int ConvStartYear, ConvEndYear;
    public Dictionary<int, double> ConvByYear = [];
    public bool Guardrails;
    public double BucketYears;
    public bool SaveSurplus;

    // Market
    public double[] Mean = new double[4];
    public double[] Vol = new double[4];
    public double[] Yield = new double[4];
    public double[][] Corr = [];
    public double InflMean, InflVol, InflPersist;
    public int FatTailDf;
    public bool FatTails;
    public double ReturnAdjust;
    public double HeirsRate;

    // Tables by plan year (indexed at the assumed mean inflation; each Monte Carlo path re-indexes projected years by its
    // own realized inflation, see Projection.)
    public FederalYear[] Fed = [];
    /// <summary>Cumulative mean inflation from the latest published table year to each plan year (1 for published years).</summary>
    public double[] FedFactor = [];
    public ColoradoYear?[] Co = [];

    public int Age(int p, int year) => year - BirthYear[p];
    public int PrimaryRetireYear => (int)Math.Floor(BirthYear[0] + RetireAge[0]);
    public int RetireYear(int p) => (int)Math.Floor(BirthYear[p] + (BirthMonth[p] - 1) / 12.0 + RetireAge[p]);

    /// <summary>Price index at the start of plan year <paramref name="t"/> on the mean-inflation path (today = 1; the
    /// first year is a stub, so year 1 starts <see cref="FirstYearFraction"/> of a year from now). Negative t extrapolates.</summary>
    public double MeanIndex(int t, double rate) => t <= 0 ? Math.Pow(1 + rate, t) : Math.Pow(1 + rate, FirstYearFraction + t - 1);

    /// <summary>The first year nobody in the household works any more.</summary>
    public int LastRetireYear => HasPerson[1] ? Math.Max(PrimaryRetireYear, (int)Math.Floor(BirthYear[1] + RetireAge[1])) : PrimaryRetireYear;

    public static Household Compile(RetirementProfile profile, IReadOnlyList<AccountBalance> accounts, DateOnly today, Overrides? ov = null)
    {
        ov ??= new Overrides();
        var p = profile;
        var h = new Household { StartYear = today.Year, Married = p.Married };
        var daysInYear = DateTime.IsLeapYear(today.Year) ? 366 : 365;
        h.FirstYearFraction = Math.Clamp((daysInYear - today.DayOfYear + 1) / (double)daysInYear, 1.0 / daysInYear, 1);
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        var mkt = Tables.Market;
        for (var i = 0; i < 2; i++)
        {
            var x = people[i];
            if (x is null) continue;
            h.HasPerson[i] = true;
            var bd = x.BirthDate ?? new DateOnly(today.Year - 55, 1, 1);
            h.BirthYear[i] = bd.Year;
            h.BirthMonth[i] = bd.Month;
            h.DeathAge[i] = ov.DeathAge[i] ?? (ov.PlanToAge ?? x.LifeExpectancy);
            h.RetireAge[i] = x.RetireAge;
            h.Wages[i] = x.Wages;
            h.Business[i] = x.BusinessIncome;
            h.Raise[i] = x.RaisePct;
            h.DeferralPre[i] = x.Deferral401k * (1 - x.RothShare);
            h.DeferralRoth[i] = x.Deferral401k * x.RothShare;
            h.Match[i] = x.EmployerMatch;
            h.IraPre[i] = x.IraIsRoth ? 0 : x.IraContribution;
            h.IraRoth[i] = x.IraIsRoth ? x.IraContribution : 0;
            h.HsaContrib[i] = x.HsaContribution;
            h.BizPlan[i] = x.BusinessPlanContribution;
            h.TaxableSave[i] = x.TaxableSavings;
            var fed = Tables.Federal(today.Year);
            h.Pia[i] = SsInputs.Resolve(x, today).Pia;
            h.ClaimAge[i] = x.SsClaimAge;
            h.RmdAge[i] = Tables.RmdStartAge(bd.Year);
            h.EmployerCoverage[i] = x.EmployerCoverage;
            h.BusinessSstb[i] = x.BusinessSstb;
            h.BusinessW2[i] = Math.Min(x.BusinessW2Wages, Math.Max(0, x.BusinessIncome) * 4);
            // Working past 65 on an employer plan, Medicare can wait until work ends; claiming Social Security from 65 starts
            // Part A automatically (which ends HSA eligibility, but not the employer plan, so premiums still wait).
            if (x.EmployerCoverage && x.RetireAge > 65)
            {
                h.MedicareStartAge[i] = x.RetireAge;
                var partA = x.NoSocialSecurity ? x.RetireAge : Math.Min(x.RetireAge, Math.Max(65, x.SsClaimAge));
                h.HsaStopAge[i] = Math.Max(65, partA - 0.5);
            }
            else { h.MedicareStartAge[i] = 65; h.HsaStopAge[i] = 65; }
            // Disability what-if: work stops at onset (ScenarioChanges set the retirement age), SSDI is on a PIA computed at
            // onset, and Medicare starts 24 months after SSDI entitlement (or at 65 / the usual start, if sooner).
            if (ov.DisabledAge[i] is { } da)
            {
                h.DisabledAge[i] = da;
                h.RetireAge[i] = Math.Min(h.RetireAge[i], da);
                h.Pia[i] = SsInputs.DisabilityPia(x, today, da).Pia;
                h.MedicareStartAge[i] = Math.Min(h.MedicareStartAge[i], da + (SsdiWaitMonths + MedicareWaitMonths) / 12.0);
                h.HsaStopAge[i] = Math.Min(h.HsaStopAge[i], h.MedicareStartAge[i]);
            }
        }
        var lastYear = Enumerable.Range(0, 2).Where(i => h.HasPerson[i]).Max(i => h.BirthYear[i] + h.DeathAge[i]);
        h.Years = Math.Clamp(lastYear - h.StartYear + 1, 1, 80);

        h.Essential = p.EssentialSpending;
        h.Discretionary = p.DiscretionarySpending;
        h.SurvivorPct = p.SurvivorSpendingPct;
        h.DiscDecline = p.DiscretionaryDeclineAfter75;
        h.Budget = SideCarTasks.Retirement.Budget.Arrays(p, h.StartYear, h.Years);
        h.Giving = p.Giving.Annual;
        h.UseQcd = p.Giving.UseQcd;
        h.OtherItemized = p.Giving.OtherItemized;
        h.GoalEssential = new double[h.Years];
        h.GoalDisc = new double[h.Years];
        h.Extra = new double[h.Years];
        foreach (var g in p.Goals)
            for (var k = 0; k < g.Repeat; k++)
            {
                var t = g.Year + k * g.Every - h.StartYear;
                if (t < 0 || t >= h.Years) continue;
                if (g.Essential) h.GoalEssential[t] += g.Amount; else h.GoalDisc[t] += g.Amount;
            }
        foreach (var (y, amt) in ov.ExtraExpense) if (y - h.StartYear is var t && t >= 0 && t < h.Years) h.Extra[t] += amt;
        h.Pre65 = p.Healthcare.Pre65PerPerson;
        h.MedExtras = p.Healthcare.MedicareExtrasPerPerson;
        h.HealthInfl = (p.Healthcare.Inflation ?? mkt.HealthcareInflation) + ov.HealthcareInflationAdd;
        h.HealthFactor = ov.HealthcareFactor;
        if (ov.Ltc is { } ltc) h.Care.Add(new CareEpisode(ltc.Person, ltc.Age, ltc.Years, ltc.Annual));
        foreach (var c in ov.Care) if (h.HasPerson[c.Person]) h.Care.Add(c);
        h.LtcPolicyAnnual = (ov.LtcPolicyDaily ?? p.Healthcare.LtcPolicyDaily) * 365;
        h.Pre65PremiumShare = p.Healthcare.Pre65PremiumShare;
        h.MedigapShare = p.Healthcare.MedigapShare;
        h.CobraMonths = p.Healthcare.CobraMonths;
        for (var k = 0; k < 2; k++)
            if (p.PriorMagi.FirstOrDefault(m => m.Year == today.Year - 1 - k) is { } pm)
            {
                h.PriorMagi[k] = pm.Magi;
                h.PriorMagiJoint[k] = pm.Filing == "married";
            }
        foreach (var s in p.Income)
            if (s.Owner == 0 || h.HasPerson[1])
                h.Streams.Add(new Stream(s.Owner, s.Annual, s.StartAge, s.EndAge, s.Cola, s.SurvivorPct, s.Taxable, s.Guaranteed));

        // Balances by tax type; mixes weighted by value.
        var w = new Dictionary<string, double[]> { ["taxable"] = new double[4], ["pretax"] = new double[4], ["roth"] = new double[4], ["hsa"] = new double[4] };
        void AddMix(string type, double v, double us, double intl, double bonds, double cash)
        {
            if (!w.TryGetValue(type, out var m) || v <= 0) return;
            m[0] += v * us; m[1] += v * intl; m[2] += v * bonds; m[3] += v * cash;
        }
        foreach (var a in accounts)
        {
            var towner = AccountOwners.Normalize(a.Owner, a.TaxType, h.HasPerson[1]);
            var owner = towner == AccountOwners.Joint ? 0 : towner;
            var v = Math.Max(0, a.Value);
            switch (a.TaxType)
            {
                case TaxTypes.Roth: h.Roth[owner] += v; AddMix("roth", v, a.Us, a.Intl, a.Bonds, a.Cash); break;
                case TaxTypes.PreTax: h.PreTax[owner] += v; AddMix("pretax", v, a.Us, a.Intl, a.Bonds, a.Cash); break;
                case TaxTypes.Hsa: h.Hsa += v; AddMix("hsa", v, a.Us, a.Intl, a.Bonds, a.Cash); break;
                case TaxTypes.Cash: h.Cash += v; break;
                default:
                    // A taxable account's cash share is held in the cash bucket (it's the first line of the bucket strategy).
                    h.Cash += v * a.Cash;
                    var inv = v * (1 - a.Cash);
                    h.Taxable += inv;
                    h.TaxableBasis += (a.CostBasis ?? v) * (1 - a.Cash);
                    h.TaxableByOwner[towner] += inv;
                    AddMix("taxable", inv, a.Us, a.Intl, a.Bonds, 0);
                    break;
            }
        }
        foreach (var o in p.OutsideAssets)
        {
            var towner = AccountOwners.Normalize(o.Owner, o.Type, h.HasPerson[1]);
            var owner = towner == AccountOwners.Joint ? 0 : towner;
            var v = Math.Max(0, o.Value);
            double us = o.StockPct / 100 * (1 - o.IntlShare), intl = o.StockPct / 100 * o.IntlShare, bonds = o.BondPct / 100, cash = o.CashPct / 100;
            switch (o.Type)
            {
                case TaxTypes.Roth: h.Roth[owner] += v; AddMix("roth", v, us, intl, bonds, cash); break;
                case TaxTypes.PreTax: h.PreTax[owner] += v; AddMix("pretax", v, us, intl, bonds, cash); break;
                case TaxTypes.Hsa: h.Hsa += v; AddMix("hsa", v, us, intl, bonds, cash); break;
                case TaxTypes.Cash: h.Cash += v; break;
                case TaxTypes.Taxable:
                    h.Cash += v * cash; h.Taxable += v * (1 - cash); h.TaxableBasis += (o.CostBasis ?? v) * (1 - cash); h.TaxableByOwner[towner] += v * (1 - cash);
                    AddMix("taxable", v * (1 - cash), us, intl, bonds, 0); break;
                default:
                    h.Illiquids.Add(new Illiquid(o.Name, o.Type, v, o.CostBasis ?? v, o.Growth, o.Spendable, o.SaleYear, o.Id ?? "", Section121.IsPrimary(o, profile.OutsideAssets))); break;
            }
        }
        double[] Norm(double[] m, double[] fallback) { var t = m.Sum(); return t <= 0 ? fallback : m.Select(x => x / t).ToArray(); }
        h.WTaxable = Norm(w["taxable"], [0.6, 0.2, 0.2, 0]);
        h.WPreTax = Norm(w["pretax"], [0.45, 0.15, 0.35, 0.05]);
        h.WRoth = Norm(w["roth"], [0.6, 0.2, 0.2, 0]);
        h.WHsa = Norm(w["hsa"], [0.6, 0.2, 0.2, 0]);
        var allW = new double[4];
        foreach (var m in w.Values) for (var k = 0; k < 4; k++) allW[k] += m[k];
        h.IntlShare = allW[0] + allW[1] > 0 ? allW[1] / (allW[0] + allW[1]) : 0.25;
        foreach (var l in p.Liabilities)
        {
            // Balance, payment and payoff year: any two (with the rate) give the third (Loans.Resolve).
            var terms = Loans.Resolve(l, today);
            if (terms.Balance <= 0) continue;
            var asset = string.IsNullOrEmpty(l.LinkedAssetId) ? -1 : h.Illiquids.FindIndex(i => i.Id == l.LinkedAssetId);
            h.Debts.Add(new Debt(l.Name, terms.Balance, l.Rate, terms.Monthly, asset));
        }
        // The next home after a sale: an empty property (and mortgage) slot the projection fills in the sale year.
        foreach (var o in p.OutsideAssets)
        {
            if (o.Type != "realEstate" || o.SaleYear <= 0 || o.ReplaceWith is not { Price: > 0 } r) continue;
            var sold = h.Illiquids.FindIndex(i => i.Id == (o.Id ?? "") && i.SaleYear == o.SaleYear);
            if (sold < 0 || string.IsNullOrEmpty(o.Id)) continue;
            var name = "Next home" + (string.IsNullOrWhiteSpace(o.Name) ? "" : " (after " + o.Name.Trim() + ")");
            h.Illiquids.Add(new Illiquid(name, "realEstate", 0, 0, r.Growth ?? o.Growth, false, 0, o.Id + "_next", Section121.IsPrimary(o, profile.OutsideAssets)));
            var home = h.Illiquids.Count - 1;
            var loan = Math.Clamp(r.LoanAmount, 0, r.Price);
            var debt = -1;
            if (loan > 0)
            {
                h.Debts.Add(new Debt("Mortgage on the next home", 0, r.LoanRate, 0, home));
                debt = h.Debts.Count - 1;
            }
            h.Purchases.Add(new Purchase(sold, r.Price, loan, r.LoanRate, Math.Clamp(r.LoanYears, 1, 40) * 12, home, debt));
        }

        // Strategy
        var st = p.Strategy;
        h.Withdrawal = st.Withdrawal;
        h.Conversion = st.RothConversion == "auto" ? "none" : st.RothConversion;
        h.ConvBracket = st.ConversionBracket;
        h.ConvAmount = st.ConversionAmount;
        h.IrmaaMaxTier = st.IrmaaMaxTier;
        // Conversions from the first year someone has stopped working, through life expectancy (or, with "rmd", until the
        // year before the first RMDs); the bracket / IRMAA targets and the strategy comparison decide how much is worth it.
        var firstRetire = Enumerable.Range(0, 2).Where(i => h.HasPerson[i]).Min(i => h.RetireYear(i));
        h.ConvStartYear = Math.Max(h.StartYear, firstRetire);
        h.ConvEndYear = st.ConversionEnd == "rmd"
            ? Enumerable.Range(0, 2).Where(i => h.HasPerson[i]).Min(i => h.BirthYear[i] + h.RmdAge[i]) - 1
            : h.StartYear + h.Years - 1;
        h.ConvByYear = ov.ConversionByYear;
        h.Guardrails = st.Guardrails;
        h.BucketYears = st.BucketYears;
        h.SaveSurplus = st.SaveSurplus;

        var a2 = p.Assumptions;
        h.StockAtRetire = a2.StockPctAtRetirement / 100;
        h.StockAt85 = a2.StockPctAt85 / 100;
        for (var k = 0; k < 4; k++)
        {
            var c = mkt.Classes[k];
            var o = a2.Classes.GetValueOrDefault(c.Id);
            h.Mean[k] = (o is { Length: > 0 } ? o[0] : c.Mean) + (k < 3 ? a2.ReturnAdjust : 0);
            h.Vol[k] = o is { Length: > 1 } ? o[1] : c.Vol;
            h.Yield[k] = c.Yield;
        }
        h.Corr = mkt.Correlation;
        h.InflMean = a2.Inflation ?? mkt.InflationMean;
        h.InflVol = mkt.InflationVol;
        h.InflPersist = mkt.InflationPersistence;
        h.FatTailDf = mkt.FatTailDf;
        h.FatTails = a2.FatTails;
        h.ReturnAdjust = a2.ReturnAdjust;
        h.HeirsRate = a2.HeirsTaxRate;

        h.Fed = new FederalYear[h.Years];
        h.FedFactor = new double[h.Years];
        h.Co = new ColoradoYear?[h.Years];
        var latest = Tables.LatestFederalYear;
        var baseFed = Tables.Federal(latest);
        var tl = latest - h.StartYear;
        var ta = Math.Max(latest, FederalYear.IrmaaTopFrozenThrough) - h.StartYear;
        for (var t = 0; t < h.Years; t++)
        {
            var y = h.StartYear + t;
            if (y <= latest) { h.Fed[t] = Tables.Federal(y); h.FedFactor[t] = 1; }
            else
            {
                h.FedFactor[t] = h.MeanIndex(t, h.InflMean) / h.MeanIndex(tl, h.InflMean);
                var top = y > latest + Math.Max(0, ta - tl) ? h.MeanIndex(t, h.InflMean) / h.MeanIndex(ta, h.InflMean) : 1;
                h.Fed[t] = baseFed.Index(y, h.FedFactor[t], top);
            }
            h.Co[t] = p.State == "CO" ? Tables.Colorado(y) : null;
        }
        return h;
    }
}

/// <summary>IRC §121: up to $250,000 of gain on selling your main home ($500,000 married filing jointly) is excluded,
/// if owned and lived in 2 of the last 5 years (assumed). The amounts are fixed in the statute, not indexed.</summary>
public static class Section121
{
    public const double Single = 250_000, Joint = 500_000;

    public static bool IsPrimary(OutsideAsset o, IEnumerable<OutsideAsset> all)
    {
        if (o.Type != "realEstate") return false;
        if (o.PrimaryHome is { } explicitFlag) return explicitFlag;
        var re = all.Where(a => a.Type == "realEstate").ToList();
        if (re.Any(a => a.PrimaryHome == true)) return false;
        return re.Where(a => a.PrimaryHome != false).OrderByDescending(a => a.Value).FirstOrDefault() == o;
    }

    public static double Exclusion(bool jointReturn) => jointReturn ? Joint : Single;
}
