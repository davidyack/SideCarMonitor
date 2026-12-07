using System.Globalization;

namespace SideCarTasks.Retirement;

/// <summary>
/// The planner's specialist analyses and its own prioritized recommendations and 12-month action calendar (all
/// deterministic, so the advisor report written by the agent is grounded in numbers it can't invent): cash bucket /
/// CD ladder, allocation and glide path, asset location, tax-loss and 0% gain harvesting, QCDs and bunching / DAF,
/// business retirement plans for self-employment income, HSA, Medicare timing, insurance and long-term care,
/// and an estate snapshot. Recommendation impacts are line items (tax saved, a conversion amount), never wealth totals.
/// </summary>
public static class Advisor
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    public static string M(double v) => (v < 0 ? "-$" : "$") + Math.Abs(Math.Round(v)).ToString("N0", Us);

    public static void Analyze(PlanResult res, RetirementProfile raw, RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today,
        Household h, PathResult baseRun, int paths, ulong seed)
    {
        var rows = baseRun.Rows!;
        var fed = Tables.Federal(today.Year);
        var thisRow = rows.FirstOrDefault(r => r.Year == today.Year) ?? rows[0];
        // True marginal rate (federal + state on the next $1,000 of ordinary income, incl. Social Security taxation,
        // phase-outs and QBI), not just the bracket.
        var marginal = thisRow.Fed is { } tf ? Math.Clamp(Tax.MarginalRateOn(thisRow.TaxIn, tf, h.Co[0]), 0, 0.6) : thisRow.Bracket + (h.Co[0]?.Rate ?? 0);

        res.Bucket = BucketPlanFor(p, accounts, today, h, rows, paths, seed);
        res.Allocation = AllocationFor(p, accounts, h, res.Bucket, today);
        res.Location = LocationFor(accounts, h, marginal);
        res.TaxLoss = TaxLossFor(accounts, today, TaxRates.FromMarginal(marginal, thisRow.Bracket, h.Co[0]?.Rate ?? 0));
        res.GainHarvest = rows.Where(r => r.Year >= today.Year && r.Year < today.Year + 15 && r.Alive.Any(a => a) && r.Fed is not null).Select(r =>
        {
            var room = GainHarvestRoom(r.TaxIn, r.Fed!, h.Co[r.Year - h.StartYear]);
            return new GainRoom { Year = r.Year, Room = Money.Round(room / r.Index, -2) };
        }).Where(g => g.Room >= 1000).ToList();
        res.Giving = GivingFor(p, h, rows, fed, thisRow, marginal);
        res.BusinessPlans = BusinessPlansFor(p, today, fed, marginal);
        res.Hsa = HsaFor(p, today, fed);
        res.Medicare = MedicareFor(p, today);
        res.Insurance = InsuranceFor(p, res, h);
        res.Estate = EstateFor(p, raw, h, baseRun, fed, accounts, today);
        res.Recommendations = RecommendationsFor(res, p, raw, h, rows, today, fed, marginal);
        res.Actions = ActionsFor(res, p, raw, today, h);
    }

    /// <summary>
    /// Long-term gains that can be added to a year's return with no added federal tax, solved on the full calculation:
    /// gains raise AGI, which can make more Social Security taxable, shrink the senior deduction, trigger NIIT or push
    /// part of the gain past the 0% breakpoint — all of which cost tax even when "taxable income" looks below it.
    /// </summary>
    public static double GainHarvestRoom(in TaxInput x, FederalYear f, ColoradoYear? co)
    {
        var baseFed = Tax.Compute(x, f, null).Federal;
        var xl = x;
        return Tax.MaxWithin(g =>
        {
            var y = xl; y.Qualified += g; y.InvestmentIncome += g;
            return Tax.Compute(y, f, null).Federal - baseFed - 1;   // $1 of slack for rounding
        }, 2_000_000, 10);
    }

    // ---- Cash bucket / CD ladder ----

    private static BucketPlan BucketPlanFor(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, Household h, List<YearRow> rows, int paths, ulong seed)
    {
        // What the bucket holds: cash (cash accounts, outside cash, taxable accounts' cash) plus the T-bill funds and CDs /
        // bonds maturing within 5 years in taxable accounts (AllocationTargets.Counts, the rule Stocks Concerns use).
        var held = h.Cash + ShortTermInTaxable(accounts, today);
        var b = new BucketPlan { Years = p.Strategy.BucketYears, CashNow = Math.Round(held) };
        var retireYear = Math.Max(today.Year, h.LastRetireYear);
        var cashLeft = held;
        foreach (var r in rows.Where(r => r.Year >= retireYear).Take(Math.Max(3, (int)Math.Ceiling(p.Strategy.BucketYears) + 3)))
        {
            var need = (r.Essential + r.Healthcare + r.Debt) / r.Index;
            var guaranteed = (r.SsPrimary + r.SsSpouse + r.Pensions) / r.Index;
            var gap = Math.Max(0, need - guaranteed);
            var covered = Math.Min(gap, cashLeft);
            cashLeft -= covered;
            b.Ladder.Add(new LadderYear
            {
                Year = r.Year, Need = Math.Round(need), Guaranteed = Math.Round(guaranteed), Gap = Math.Round(gap), Covered = Math.Round(covered),
                Source = covered >= gap - 1 ? "Cash / CDs" : covered > 0 ? "Partly cash" : "Portfolio",
            });
        }
        var firstGap = b.Ladder.FirstOrDefault()?.Gap ?? 0;
        b.Target = Math.Round(p.Strategy.BucketYears * firstGap);
        b.CoveredYears = firstGap > 0 ? Math.Round(held / firstGap, 1) : 0;
        b.Active = h.LastRetireYear - today.Year <= AllocationTargets.BucketLeadYears;
        b.StartYear = Math.Max(today.Year, h.LastRetireYear - AllocationTargets.BucketLeadYears);
        foreach (var a in accounts)
            foreach (var l in a.Holdings.Where(l => HoldingKinds.Normalize(l.Kind) == HoldingKinds.Fixed))
                b.Maturities.Add(new CdOut { Name = l.Name ?? l.Symbol, Value = Math.Round(l.Value) });
        if (a0(accounts) is { } md) b.Maturities.Insert(0, new CdOut { Name = "Earliest maturity", Date = md.ToString("yyyy-MM-dd"), Value = 0 });
        b.RefillRule = $"Keep {p.Strategy.BucketYears:0.#} years of the essential-spending gap (spending not covered by Social Security and pensions) in cash and a CD / Treasury ladder. Spend from it after a down year for stocks; after an up year, spend from the portfolio and top the bucket back up.";
        var with = p.Clone(); var without = p.Clone(); without.Strategy.BucketYears = 0;
        if (with.Strategy.BucketYears <= 0) with.Strategy.BucketYears = 2;
        b.SuccessWith = Math.Round(MonteCarlo.SuccessRate(Household.Compile(with, accounts, today), paths, false, seed), 3);
        b.SuccessWithout = Math.Round(MonteCarlo.SuccessRate(Household.Compile(without, accounts, today), paths, false, seed), 3);
        return b;
        static DateOnly? a0(IReadOnlyList<AccountBalance> acc) => acc.Select(a => a.EarliestMaturity).Where(d => d is not null).Min();
    }

    /// <summary>Short-term holdings the bucket counts beyond what the household already holds as cash: T-bill funds and
    /// CDs / bonds maturing within 5 years in taxable accounts (their cash-class holdings are already in <c>h.Cash</c>,
    /// and a cash-type account is cash in full).</summary>
    public static double ShortTermInTaxable(IReadOnlyList<AccountBalance> accounts, DateOnly today) =>
        accounts.Where(a => a.TaxType == TaxTypes.Taxable)
            .SelectMany(a => a.Holdings)
            .Where(l => l.AssetClass != "cash" && AllocationTargets.Counts(l.Kind, l.Symbol, l.Name, l.Maturity, TaxTypes.Taxable, today))
            .Sum(l => Math.Max(0, l.Value));

    // ---- Allocation / glide path / location ----

    /// <summary>
    /// The current mix and the three-way target, on the household's investable money (taxable, IRAs, Roth, HSA, cash;
    /// outside accounts included). Cash is counted as the bucket counts it: T-bill funds and short CDs in taxable
    /// accounts move from their asset class into cash. Stocks Concerns read these numbers as they are.
    /// </summary>
    public static AllocationOut AllocationFor(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, Household h, BucketPlan bucket, DateOnly today)
    {
        var a = new AllocationOut();
        double us = 0, intl = 0, bonds = 0, cash = 0;
        void Add(double v, double[] w) { us += v * w[0]; intl += v * w[1]; bonds += v * w[2]; cash += v * w[3]; }
        Add(h.Taxable, h.WTaxable); Add(h.PreTax[0] + h.PreTax[1], h.WPreTax); Add(h.Roth[0] + h.Roth[1], h.WRoth); Add(h.Hsa, h.WHsa); cash += h.Cash;
        // Short-term holdings in taxable accounts are the bucket's: take them out of the class they were mixed into.
        foreach (var l in accounts.Where(x => x.TaxType == TaxTypes.Taxable).SelectMany(x => x.Holdings)
                     .Where(l => l.AssetClass != "cash" && AllocationTargets.Counts(l.Kind, l.Symbol, l.Name, l.Maturity, TaxTypes.Taxable, today)))
        {
            var v = Math.Max(0, l.Value);
            switch (l.AssetClass)
            {
                case "intl": var di = Math.Min(v, intl); intl -= di; cash += di; break;
                case "bonds": var db = Math.Min(v, bonds); bonds -= db; cash += db; break;
                default: var du = Math.Min(v, us); us -= du; cash += du; break;
            }
        }
        var t = us + intl + bonds + cash;
        if (t > 0) { a.Us = Math.Round(us / t * 100, 1); a.Intl = Math.Round(intl / t * 100, 1); a.Bonds = Math.Round(bonds / t * 100, 1); a.Cash = Math.Round(cash / t * 100, 1); }
        TypeMix Mix(string type, double[] w) => new() { Type = type, Us = Math.Round(w[0] * 100, 1), Intl = Math.Round(w[1] * 100, 1), Bonds = Math.Round(w[2] * 100, 1), Cash = Math.Round(w[3] * 100, 1) };
        if (h.Taxable > 0) a.ByType.Add(Mix(TaxTypes.Taxable, h.WTaxable));
        if (h.PreTax[0] + h.PreTax[1] > 0) a.ByType.Add(Mix(TaxTypes.PreTax, h.WPreTax));
        if (h.Roth[0] + h.Roth[1] > 0) a.ByType.Add(Mix(TaxTypes.Roth, h.WRoth));
        if (h.Hsa > 0) a.ByType.Add(Mix(TaxTypes.Hsa, h.WHsa));
        // Suggested glide path: the profile's, else a conventional one (stocks = 110 − age, within 30-70% in retirement).
        var age0 = h.StartYear - h.BirthYear[0];
        for (var age = Math.Max(age0, 40); age <= 95; age += 5)
        {
            double s;
            if (p.Assumptions.StockPctAtRetirement > 0)
            {
                var ra = p.Primary.RetireAge;
                var at85 = p.Assumptions.StockPctAt85 > 0 ? p.Assumptions.StockPctAt85 : p.Assumptions.StockPctAtRetirement;
                s = age <= ra ? p.Assumptions.StockPctAtRetirement : age >= 85 ? at85 : p.Assumptions.StockPctAtRetirement + (at85 - p.Assumptions.StockPctAtRetirement) * (age - ra) / (85 - ra);
            }
            else s = Math.Clamp(110 - age, 30, 80);
            a.Glide.Add(new GlidePoint { Age = age, StockPct = Math.Round(s, 1) });
        }
        var stocksNow = Math.Round(a.Us + a.Intl, 1);
        a.Stocks = stocksNow;
        var glide = a.Glide.FirstOrDefault()?.StockPct ?? stocksNow;
        var bucketPct = t > 0 && bucket.Years > 0 ? bucket.Target / t * 100 : 0;
        var useBucket = bucket.Active && bucket.Years > 0 && bucket.Target > 0;
        var target = AllocationTargets.TargetFor(glide, bucketPct, useBucket);
        a.TargetStocks = target.Stocks; a.TargetBonds = target.Bonds; a.TargetCash = target.Cash;
        a.CashBasis = useBucket ? "bucket" : "reserve";
        a.ReservedShare = Math.Round(AllocationTargets.ReservedShare(bucket.Target, bucket.CashNow, useBucket), 3);
        a.TargetLine = "Target: " + AllocationTargets.Line(target) +
                       (useBucket ? $" (cash = your {bucket.Years:0.#}-year bucket)" : bucket.Years > 0 && bucket.StartYear > today.Year ? $" (5% cash reserve until the bucket starts in {bucket.StartYear})" : " (5% cash reserve)");
        a.CurrentLine = "Now: " + AllocationTargets.Line(new AllocationMix(stocksNow, a.Bonds, a.Cash));
        var target0 = target.Stocks;
        a.Note = Math.Abs(stocksNow - target0) >= 10
            ? $"Stocks are {stocksNow:0}% of your investments vs about {target0:0}% on the glide path; rebalance over time (inside IRAs first to avoid capital-gains tax)."
            : $"Stocks are {stocksNow:0}% of your investments, close to the glide path ({target0:0}%).";
        return a;
    }

    private static LocationOut LocationFor(IReadOnlyList<AccountBalance> accounts, Household h, double marginal)
    {
        var l = new LocationOut();
        var taxableBonds = h.Taxable * h.WTaxable[2];
        var preStocks = (h.PreTax[0] + h.PreTax[1]) * (h.WPreTax[0] + h.WPreTax[1]);
        var rothBonds = (h.Roth[0] + h.Roth[1]) * h.WRoth[2];
        if (taxableBonds > 5000 && preStocks > 5000)
        {
            var swap = Math.Min(taxableBonds, preStocks);
            // Bond interest taxed at the marginal rate vs stock dividends at ~15%: the yield difference times the rate gap.
            l.AnnualSavings += swap * (h.Yield[2] * marginal - h.Yield[0] * 0.15);
            l.Moves.Add($"Hold bonds in pre-tax IRAs and stocks in the taxable account: swapping about {M(swap)} saves roughly {M(swap * (h.Yield[2] * marginal - h.Yield[0] * 0.15))} a year in tax on interest (sell bonds and buy stocks inside the IRA, and the reverse in taxable, to avoid selling at a gain).");
        }
        if (rothBonds > 5000)
            l.Moves.Add($"Your Roth holds about {M(rothBonds)} in bonds. Roth money grows tax-free forever and is the best place for the highest-growth assets; move bonds to pre-tax and stocks to Roth.");
        if (h.Taxable > 0 && h.WTaxable[1] > 0.05)
            l.Moves.Add("International stock funds belong in taxable: the foreign tax credit only works there.");
        if (l.Moves.Count == 0) l.Moves.Add("Asset location already looks sensible: bonds in pre-tax, growth in Roth, tax-efficient index funds in taxable.");
        l.Suggested =
        [
            new TypeMix { Type = TaxTypes.PreTax, Us = 30, Intl = 0, Bonds = 70, Cash = 0 },
            new TypeMix { Type = TaxTypes.Roth, Us = 75, Intl = 20, Bonds = 5, Cash = 0 },
            new TypeMix { Type = TaxTypes.Taxable, Us = 70, Intl = 25, Bonds = 0, Cash = 5 },
        ];
        l.AnnualSavings = Money.Round(Math.Max(0, l.AnnualSavings), -1);
        return l;
    }

    // ---- Tax-loss harvesting ----

    /// <summary>The plan's accounts as tax-harvest positions (every account: tax-advantaged buys matter for wash sales).</summary>
    public static List<HarvestPosition> HarvestPositions(IReadOnlyList<AccountBalance> accounts) =>
        accounts.SelectMany(a => a.Holdings.Select(x =>
        {
            var shares = x.Shares is > 0 ? (decimal)x.Shares.Value : 1m;
            return new HarvestPosition
            {
                Symbol = x.Symbol, Name = x.Name, AccountId = a.Id, Account = a.Name, TaxType = a.TaxType, Kind = HoldingKinds.Normalize(x.Kind),
                Class = SectorMap.ConcentrationOf(x.Symbol, HoldingKinds.Normalize(x.Kind)), Sector = SectorMap.SectorFor(x.Symbol, HoldingKinds.Normalize(x.Kind), null, x.Name),
                Shares = shares, Price = x.Value > 0 ? (decimal)x.Value / shares : 0, Cost = x.Cost is { } c ? (decimal)c : null,
                Acquired = x.Acquired, Lots = x.Lots ?? [],
            };
        })).ToList();

    /// <summary>Tax-loss candidates from the same rules as the Stocks page's year-end view and its concern
    /// (<see cref="TaxHarvest.Candidates"/>, worth raising per <see cref="TaxHarvest.WorthRaising"/>), at the plan's rates.</summary>
    public static List<TlhOut> TaxLossFor(IReadOnlyList<AccountBalance> accounts, DateOnly today, TaxRates rates) =>
        TaxHarvest.Candidates(HarvestPositions(accounts), today, rates).Where(TaxHarvest.WorthRaising).Take(15).Select(c => new TlhOut
        {
            Symbol = c.Symbol, Account = c.Account, Loss = (double)c.Loss, Value = (double)c.Value, TaxValue = (double)c.TaxSaved, WashSaleRisk = c.WashFlags.Count > 0,
            Note = string.Join(" ", c.WashFlags) + (c.WashFlags.Count > 0 ? " " : "") +
                   $"Sell, then buy {c.Replacement} ({c.TrackingRisk} tracking risk) or wait 31 days. Losses beyond gains offset $3,000 of income a year and carry forward.",
        }).ToList();

    // ---- Giving: QCDs, bunching, donor-advised fund ----

    private static GivingOut GivingFor(RetirementProfile p, Household h, List<YearRow> rows, FederalYear fed, YearRow thisRow, double marginal)
    {
        var g = new GivingOut { Annual = p.Giving.Annual };
        var joint = thisRow.TaxIn.Joint;
        var count65 = (thisRow.TaxIn.P1.Age >= 65 ? 1 : 0) + (thisRow.TaxIn.HasP2 && thisRow.TaxIn.P2.Age >= 65 ? 1 : 0);
        var f = thisRow.Fed ?? fed;
        // Standard deduction incl. the 65+ additions and the senior deduction (both itemizers and non-itemizers get it,
        // so it doesn't change the itemize decision, but it's what the household actually deducts).
        g.StandardDeduction = Math.Round(Tax.StandardDeduction(f, joint, count65, thisRow.Magi));
        g.Itemized = Math.Round(p.Giving.Annual + p.Giving.OtherItemized);
        var qcdRow = rows.FirstOrDefault(r => r.QcdFull > 0);
        if (qcdRow is not null)
        {
            g.QcdFromYear = qcdRow.Year;
            // A QCD keeps the gift out of income entirely; compare with giving cash from the same IRA money.
            if (qcdRow.Fed is { } qf)
            {
                var co = h.Co[Math.Min(h.Co.Length - 1, qcdRow.Year - h.StartYear)];
                var with = Tax.Compute(qcdRow.TaxIn, qf, co).Total;
                var y = qcdRow.TaxIn; y.Ordinary += qcdRow.QcdFull; y.P1.PensionIncome += qcdRow.QcdFull; y.Charitable += qcdRow.QcdFull;
                g.QcdTaxSaved = Math.Round(Math.Max(0, Tax.Compute(y, qf, co).Total - with) / qcdRow.Index);
            }
        }
        if (p.Giving.Annual > 0 && thisRow.Fed is { } tf)
        {
            // Bunch N years of giving into one year through a donor-advised fund, nothing in between, on the full 2026+
            // rules (0.5%-of-AGI floor, the non-itemizer deduction you'd give up in off years — DAF gifts don't qualify —,
            // the 35% cap in the 37% bracket), against giving the same amount directly every year.
            var co = h.Co[0];
            var x = thisRow.TaxIn;
            var gift = p.Giving.Annual * thisRow.Index;
            double TaxWith(double charity, bool daf) { var y = x; y.Charitable = charity; y.CharityViaDaf = daf; return Tax.Compute(y, tf, co).Total; }
            var annualTax = TaxWith(gift, false);
            double best = 0; var bestN = 0;
            for (var n = 2; n <= 5; n++)
            {
                var bunched = (TaxWith(gift * n, true) + (n - 1) * TaxWith(0, false)) / n;
                var saved = annualTax - bunched;
                if (saved > best) { best = saved; bestN = n; }
            }
            g.BunchingTaxSaved = Math.Round(best / thisRow.Index);
            g.BunchYears = best >= 100 ? bestN : 0;
        }
        g.Note = p.Giving.Annual <= 0 ? "No charitable giving entered." :
            qcdRow is not null ? $"From {qcdRow.Year} give from your IRA as Qualified Charitable Distributions (up to {M(fed.QcdLimit)} a year, indexed): they count toward RMDs and never show up in income, which also helps with IRMAA and Social Security taxation."
            : g.BunchYears > 0 ? $"Bunching {g.BunchYears} years of giving into one year through a donor-advised fund (itemizing that year, standard deduction in between) saves about {M(g.BunchingTaxSaved)} a year on the 2026 rules (gifts count only above 0.5% of AGI; non-itemizers deduct up to {M(joint ? 2000 : 1000)} of direct cash gifts, which DAF gifts don't get)."
            : "Bunching doesn't beat giving every year here: with the standard deduction, the senior deduction and the non-itemizer charity deduction, give directly each year and keep receipts.";
        return g;
    }

    // ---- Business retirement plans (self-employment income) ----

    private static List<BizPlanOut> BusinessPlansFor(RetirementProfile p, DateOnly today, FederalYear fed, double marginal)
    {
        var list = new List<BizPlanOut>();
        foreach (var x in new[] { p.Primary, p.Married ? p.Spouse : null }.OfType<PersonProfile>())
        {
            if (x.BusinessIncome <= 0) continue;
            var age = x.BirthDate is { } bd ? today.Year - bd.Year : 50;
            var net = x.BusinessIncome;
            var seTax = Tax.SelfEmployment(fed, net, x.Wages);
            var earned = Math.Min(fed.Limit("compensation401a17"), Math.Max(0, net - seTax / 2));
            var employer = 0.20 * earned;                                  // 25% of compensation = 20% of net SE earnings
            var deferral = fed.Limit("deferral401k");
            var catchUp = age >= 60 && age <= 63 ? fed.Limit("catchUp60to63") : age >= 50 ? fed.Limit("catchUp50") : 0;
            var deferralLeft = Math.Max(0, deferral - x.Deferral401k);     // a W-2 401(k) shares the employee deferral limit
            var solo = Math.Min(fed.Limit("annualAdditions415c") + catchUp, Math.Min(earned, employer + deferralLeft + catchUp));
            var sep = Math.Min(fed.Limit("annualAdditions415c"), employer);
            var name = string.IsNullOrWhiteSpace(x.Name) ? "you" : x.Name;
            list.Add(new BizPlanOut
            {
                Id = "solo401k", Name = $"Solo 401(k) ({name})", MaxContribution = Money.Round(solo, -2), TaxSaved = Money.Round(solo * marginal, -2),
                Notes = "Employee deferral (shared with any W-2 401(k)) plus a 20%-of-net-earnings employer contribution, with catch-ups; allows Roth deferrals. Open by Dec 31 for employee deferrals this year; the employer part can be made until the tax-filing deadline. Over $200k in plan assets needs Form 5500-EZ.",
            });
            list.Add(new BizPlanOut
            {
                Id = "sep", Name = $"SEP-IRA ({name})", MaxContribution = Money.Round(sep, -2), TaxSaved = Money.Round(sep * marginal, -2),
                Notes = "Simplest: employer contribution only, about 20% of net self-employment earnings, can be opened and funded up to the filing deadline (with extensions). Must cover eligible employees at the same rate. Pre-tax balances complicate backdoor Roth IRAs.",
            });
            // Cash-balance plan: rough age-based ceiling for a 415(b)-limited benefit; needs an actuary.
            var cb = CashBalanceEstimate(age, fed.Limit("definedBenefit415b"));
            var cbCap = Math.Max(0, Math.Min(cb, earned * 0.8 - solo)); // leave some income to live on and pay tax
            if (net > 150_000 && cbCap > 10_000)
                list.Add(new BizPlanOut
                {
                    Id = "cashBalance", Name = $"Cash-balance plan + Solo 401(k) ({name})", MaxContribution = Money.Round(solo + cbCap, -3), TaxSaved = Money.Round((solo + cbCap) * marginal, -3),
                    Notes = $"A defined-benefit plan layered on a 401(k) can shelter roughly {M(cb)} more a year at {age} (the older you are, the more). Requires an actuary, annual funding commitments for 3-5+ years and ~$2-4k a year in administration. Get a design study from a third-party administrator before committing.",
                });
        }
        return list;
    }

    /// <summary>Rough annual cash-balance contribution ceiling by age (to fund a 415(b) benefit at 62; illustrative).</summary>
    public static double CashBalanceEstimate(int age, double benefit415b)
    {
        var years = Math.Max(3, 62 - age);
        // Lump sum for the max benefit at 62 ≈ benefit × annuity factor ~12.5 (5% interest, unisex), capped by the
        // lifetime limit; spread over the remaining years with 5% credits.
        var lumpSum = benefit415b * 12.5 * 0.85;
        var annual = lumpSum * 0.05 / (Math.Pow(1.05, years) - 1);
        return Math.Clamp(annual, 20_000, 400_000);
    }

    private static HsaOut HsaFor(RetirementProfile p, DateOnly today, FederalYear fed)
    {
        var people = new[] { p.Primary, p.Married ? p.Spouse : null }.OfType<PersonProfile>().ToList();
        var eligible = people.Any(x => x.HsaEligible && x.RetireAge > (x.BirthDate is { } bd ? today.Year - bd.Year : 0));
        var family = p.Married;
        var limit = family ? fed.Limit("hsaFamily") : fed.Limit("hsaSelf");
        limit += people.Count(x => x.BirthDate is { } bd && today.Year - bd.Year >= 55 && x.HsaEligible) * fed.Limit("hsaCatchUp55");
        var contributing = people.Sum(x => x.HsaContribution);
        return new HsaOut
        {
            Eligible = eligible, Limit = Math.Round(limit), Contributing = Math.Round(contributing),
            Note = !eligible ? "Not HSA-eligible (needs a high-deductible health plan and no Medicare). If you'll have an HDHP before Medicare, max it out: it's the only account that's tax-free in, while growing, and out for medical costs."
                : contributing < limit ? $"You can put {M(limit - contributing)} more into the HSA this year (until the filing deadline). Invest it, pay medical bills out of pocket if you can, and keep receipts to reimburse yourself tax-free later."
                : "You're maxing the HSA. Invest it for growth and keep receipts. Contributions end when Medicare starts: at 65, stop with the month before you turn 65; if you work past 65 on an employer HDHP and delay Medicare, stop 6 months before you enroll (Part A is backdated up to 6 months, never before 65). Claiming Social Security from 65 starts Part A automatically.",
        };
    }

    private static List<MedicareOut> MedicareFor(RetirementProfile p, DateOnly today)
    {
        var list = new List<MedicareOut>();
        foreach (var x in new[] { p.Primary, p.Married ? p.Spouse : null }.OfType<PersonProfile>())
        {
            if (x.BirthDate is not { } bd) continue;
            var turns = bd.AddYears(65);
            var month = new DateOnly(turns.Year, turns.Month, 1);
            var iepStart = month.AddMonths(-3);
            var iepEnd = month.AddMonths(4).AddDays(-1);
            var working = x.RetireAge > 65 && x.EmployerCoverage;
            list.Add(new MedicareOut
            {
                Person = string.IsNullOrWhiteSpace(x.Name) ? "You" : x.Name, Turns65 = turns.ToString("yyyy-MM-dd"),
                IepStart = iepStart.ToString("yyyy-MM-dd"), IepEnd = iepEnd.ToString("yyyy-MM-dd"),
                // Medicare at 65: the last eligible month is the one before you turn 65. Delayed past 65: 6 months before Part A.
                HsaStop = x.HsaEligible ? (working ? "6 months before you enroll in Part A (or start Social Security)" : month.AddDays(-1).ToString("yyyy-MM-dd")) : "",
                Note = working ? "Still working with employer coverage (20+ employees): you can delay Part B without penalty and enroll within 8 months of coverage ending; consider Part A at 65 unless you contribute to an HSA."
                    : "Enroll during the 7-month Initial Enrollment Period (3 months before the month you turn 65 to 3 months after) to avoid the lifelong Part B penalty (10% for each 12 months late). Signing up in the first 3 months means coverage starts the month you turn 65.",
            });
        }
        return list;
    }

    private static InsuranceOut InsuranceFor(RetirementProfile p, PlanResult res, Household h)
    {
        var ins = new InsuranceOut { LifeHave = p.Estate.LifeInsurance };
        var ltc = Tables.ColoradoLtc;
        ins.LtcAnnualCost = Money.Round(ltc.NursingPrivate * Math.Pow(1.03, Math.Max(0, h.StartYear - ltc.Year)), -2);
        ins.LtcThreeYearCost = Money.Round(ins.LtcAnnualCost * 3, -3);
        ins.LtcSource = ltc.Source;
        var ltcStress = res.Stress.FirstOrDefault(s => s.Id == "ltc");
        ins.LtcSuccess = ltcStress?.Success ?? 0;
        ins.SelfInsureLtc = ins.LtcSuccess >= 0.80;
        ins.Survivor = res.Stress.Where(s => s.Id.StartsWith("death", StringComparison.Ordinal)).ToList();
        // Life insurance need: the shortfall a survivor would face (the deepest survivor scenario's success gap),
        // approximated as the extra savings that would restore the base success: years of spending × the gap.
        var worst = ins.Survivor.OrderBy(s => s.Success).FirstOrDefault();
        if (worst is not null && worst.Success < res.Headline.Success - 0.05)
        {
            var gap = res.Headline.Success - worst.Success;
            var yearsLeft = Math.Max(5, h.Years - Math.Max(0, h.PrimaryRetireYear - h.StartYear));
            ins.LifeNeed = Money.Round(gap * yearsLeft * (p.EssentialSpending + p.DiscretionarySpending) * 0.5, -4);
        }
        ins.Notes.Add(ins.SelfInsureLtc
            ? $"Your plan absorbs three years of Colorado nursing-home care ({M(ins.LtcThreeYearCost)} in today's dollars) and still succeeds {ins.LtcSuccess:P0} of the time: self-insuring is reasonable; a hybrid life/LTC policy is optional."
            : $"Three years of Colorado nursing-home care ({M(ins.LtcThreeYearCost)} in today's dollars) drops success to {ins.LtcSuccess:P0}: get quotes for long-term-care coverage (traditional or hybrid) while you're healthy, ideally in your 50s or early 60s.");
        if (ins.LifeNeed > ins.LifeHave + 50_000)
            ins.Notes.Add($"If one of you died early, the survivor's plan weakens noticeably. Term life coverage of roughly {M(ins.LifeNeed - ins.LifeHave)} more until retirement would close most of that gap.");
        else if (h.Married) ins.Notes.Add("The survivor scenarios hold up without additional life insurance.");
        ins.Notes.Add("Assumptions: LTC cost from the CareScout/Genworth 2025 Colorado median for a private nursing-home room, growing 3% a year; life-insurance need is a rough estimate, not an underwriting analysis.");
        return ins;
    }

    private static EstateOut EstateFor(RetirementProfile p, RetirementProfile raw, Household h, PathResult baseRun, FederalYear fed, IReadOnlyList<AccountBalance> accounts, DateOnly today)
    {
        var e = new EstateOut { Exemption = fed.EstateExclusion * (h.Married ? 2 : 1) };
        // Property counts at its equity (value less the loan on it); other debts come off the total.
        var estateNow = h.Taxable + h.Cash + h.PreTax[0] + h.PreTax[1] + h.Roth[0] + h.Roth[1] + h.Hsa + h.IlliquidEquity() + p.Estate.LifeInsurance
            - h.Debts.Where(d => d.Asset < 0).Sum(d => d.Balance);
        e.Estate = Math.Round(Math.Max(estateNow, baseRun.EndNetWorthReal));
        e.BelowExemption = e.Estate < e.Exemption;
        var end = baseRun.Rows![^1];
        var preEnd = end.EndPretax / end.Index;
        e.InheritedIraTax = Math.Round(preEnd * h.HeirsRate);
        var liquidEnd = end.EndLiquid / end.Index;
        e.RothShare = liquidEnd > 0 ? Math.Round(end.EndRoth / end.Index / liquidEnd, 3) : 0;
        e.StepUpGains = Math.Round(accounts.Where(a => a.TaxType == TaxTypes.Taxable).Sum(a => Math.Max(0, a.Value - (a.CostBasis ?? a.Value))));
        var reviewed = raw.Estate.BeneficiariesReviewed;
        e.Checklist =
        [
            new() { Item = "Beneficiaries on every IRA, 401(k), HSA and insurance policy", Done = reviewed is { } r && r > today.AddYears(-1), Note = reviewed is { } rv ? $"Last reviewed {rv:MMM yyyy}" : "Review yearly and after any life event; beneficiary forms override the will." },
            new() { Item = "Will (and pour-over will if you have a trust)", Done = raw.Estate.WillReviewed is { } w && w > today.AddYears(-5), Note = raw.Estate.WillReviewed is { } wr ? $"Last reviewed {wr:MMM yyyy}" : "Review every 3-5 years and after any life event." },
            new() { Item = "Revocable living trust (avoids probate, privacy)", Done = raw.Estate.HasTrust, Note = "Retitle taxable accounts and real estate into it." },
            new() { Item = "Durable financial power of attorney", Done = raw.Estate.HasPoa, Note = "" },
            new() { Item = "Healthcare directive / medical power of attorney", Done = raw.Estate.HasHealthcareDirective, Note = "" },
            new() { Item = "Transfer-on-death / payable-on-death on bank and brokerage accounts", Done = raw.Estate.HasTrust, Note = "" },
        ];
        // Beneficiary forms per owner: each person's own retirement accounts (and, at the second death, the joint ones).
        var owned = accounts.Select(a => (a.Name, a.TaxType, Owner: AccountOwners.Normalize(a.Owner, a.TaxType, h.Married)))
            .Concat(p.OutsideAssets.Select(o => (o.Name, TaxType: o.Type, Owner: AccountOwners.Normalize(o.Owner, o.Type, h.Married)))).ToList();
        var bOk = reviewed is { } rr && rr > today.AddYears(-1);
        var personCount = h.Married ? 2 : 1;
        for (var who = 0; who < personCount; who++)
        {
            var mine = owned.Where(x => x.Owner == who && x.TaxType is TaxTypes.PreTax or TaxTypes.Roth or TaxTypes.Hsa).Select(x => x.Name).ToList();
            if (mine.Count == 0) continue;
            e.Checklist.Insert(1 + who, new()
            {
                Item = $"{AccountOwners.Label(who, p)}'s beneficiaries: {string.Join(", ", mine.Take(6))}{(mine.Count > 6 ? $" and {mine.Count - 6} more" : "")}",
                Done = bOk,
                Note = h.Married ? "Usually the spouse as primary (a spouse can roll it into their own IRA) and children or a trust as contingent." : "Primary and contingent on each.",
            });
        }
        var joint = owned.Where(x => x.Owner == AccountOwners.Joint).Select(x => x.Name).ToList();
        if (joint.Count > 0)
            e.Checklist.Add(new() { Item = $"Joint accounts ({string.Join(", ", joint.Take(5))}): transfer-on-death for the second death", Done = raw.Estate.HasTrust, Note = "Joint with right of survivorship passes to the survivor without probate; TOD (or the trust) covers what happens after." });
        e.Notes.Add(e.BelowExemption
            ? $"Below the federal estate-tax exemption ({M(fed.EstateExclusion)} per person in {fed.Year}, made permanent and indexed by the 2025 tax law); Colorado has no estate tax."
            : "Above the federal estate-tax exemption: lifetime gifting, trusts and portability are the levers to work through.");
        if (preEnd > 0) e.Notes.Add($"Heirs who inherit pre-tax IRAs must empty them within 10 years and pay income tax on them (about {M(e.InheritedIraTax)} at a {h.HeirsRate:P0} rate in today's dollars); Roth money passes tax-free, which is why conversions can make sense even when they don't lower your own taxes.");
        if (e.StepUpGains > 0) e.Notes.Add($"Taxable holdings with gains (about {M(e.StepUpGains)} unrealized) get a step-up in basis at death: hold appreciated shares for heirs and spend or give from other money first.");
        if (h.Married) e.Notes.Add("A surviving spouse can roll an inherited IRA into their own and elect portability of the unused estate exemption by filing an estate-tax return.");
        return e;
    }

    // ---- Recommendations and the 12-month calendar ----

    private static List<Recommendation> RecommendationsFor(PlanResult res, RetirementProfile p, RetirementProfile raw, Household h, List<YearRow> rows, DateOnly today, FederalYear fed, double marginal)
    {
        var list = new List<Recommendation>();
        var hl = res.Headline;
        var yearEnd = new DateOnly(today.Year, 12, 31).ToString("yyyy-MM-dd");

        if (hl.Success < 0.85)
        {
            var spendCut = Math.Max(0, hl.CurrentSpending - hl.SustainableSpending80);
            list.Add(new Recommendation
            {
                Id = "success", Priority = 1, Category = "spending", Title = hl.Success < 0.7 ? "Shore up the plan" : "Firm up the plan",
                Detail = $"Success is {hl.Success:P0}. Levers, most effective first: " +
                         (hl.EarliestRetireAge is { } ea && ea > p.Primary.RetireAge ? $"retire at {ea:0} instead of {p.Primary.RetireAge:0.#}; " : "") +
                         (spendCut > 0 ? $"spend about {M(spendCut)} less a year (sustainable at 80% confidence: {M(hl.SustainableSpending80)}); " : "") +
                         (res.Guardrails.GuardrailsSuccess > res.Guardrails.FixedSuccess + 0.03 ? $"adopt spending guardrails (success {res.Guardrails.GuardrailsSuccess:P0}); " : "") +
                         "delay Social Security.",
                Impact = spendCut, ImpactLabel = spendCut > 0 ? "a year less spending" : "",
            });
        }
        if (res.Roth.ThisYearAmount > 1000)
            list.Add(new Recommendation
            {
                Id = "roth-this-year", Priority = 1, Category = "tax", Title = $"Convert about {M(res.Roth.ThisYearAmount)} to Roth by Dec 31",
                Detail = $"{RothName(res.Roth.Recommended)} this year costs about {M(res.Roth.ThisYearTax)} in federal and state tax now ({res.Roth.ThisYearRate:P0} of the amount, counting Social Security taxation and phase-outs); over the plan the strategy leaves heirs about {M(res.Roth.Strategies.FirstOrDefault(s => s.Id == res.Roth.Recommended)?.LegacyDelta ?? 0)} more after tax than not converting. Pay the tax from taxable money, not the IRA. Conversions can't be undone, so set the final amount once year-end income is known.",
                Impact = res.Roth.ThisYearAmount, ImpactLabel = "convert", Deadline = yearEnd,
            });
        else if (res.Roth.Recommended != "none" && res.Roth.Plan.Count > 0)
            list.Add(new Recommendation
            {
                Id = "roth-window", Priority = 2, Category = "tax", Title = $"Plan Roth conversions {res.Roth.Window}",
                Detail = $"{RothName(res.Roth.Recommended)} (starting {res.Roth.Plan[0].Year}, about {M(res.Roth.Plan[0].Amount)} that year for about {M(res.Roth.Plan[0].Tax)} of tax, {res.Roth.Plan[0].Rate:P0}).",
                Impact = res.Roth.Strategies.FirstOrDefault(s => s.Id == res.Roth.Recommended)?.LegacyDelta ?? 0, ImpactLabel = "more for heirs after tax",
            });
        var ss = res.SocialSecurity;
        if (ss.BestGain > 10_000 && (Math.Abs(ss.BestPrimary - ss.CurrentPrimary) >= 1 || (h.Married && Math.Abs(ss.BestSpouse - ss.CurrentSpouse) >= 1)))
            list.Add(new Recommendation
            {
                Id = "ss-claim", Priority = 2, Category = "income",
                Title = h.Married ? $"Claim Social Security at {ss.BestPrimary:0} and {ss.BestSpouse:0}" : $"Claim Social Security at {ss.BestPrimary:0}",
                Detail = $"Versus your current plan ({ss.CurrentPrimary:0.#}{(h.Married ? $" and {ss.CurrentSpouse:0.#}" : "")}), this leaves about {M(ss.BestGain)} more after tax by the end of the plan. " + (h.Married ? "Delaying the higher earner also raises the survivor benefit." : ""),
                Impact = ss.BestGain, ImpactLabel = "more after tax over the plan",
            });
        if (res.Withdrawal.Count > 0 && res.WithdrawalRecommended != p.Strategy.Withdrawal)
        {
            var best = res.Withdrawal.First(w => w.Id == res.WithdrawalRecommended);
            var cur = res.Withdrawal.FirstOrDefault(w => w.Id == p.Strategy.Withdrawal) ?? res.Withdrawal[0];
            if (best.Legacy - cur.Legacy > 10_000)
                list.Add(new Recommendation
                {
                    Id = "withdrawal", Priority = 3, Category = "tax", Title = $"Withdraw: {best.Name.ToLowerInvariant()}",
                    Detail = $"Changes the order you draw accounts in retirement; leaves about {M(best.Legacy - cur.Legacy)} more after tax over the plan with similar success.",
                    Impact = best.Legacy - cur.Legacy, ImpactLabel = "more after tax over the plan",
                });
        }
        foreach (var bp in res.BusinessPlans.Where(b => b.Id == "solo401k").Take(1))
            if (p.Primary.BusinessPlanContribution + (p.Spouse?.BusinessPlanContribution ?? 0) < bp.MaxContribution * 0.5)
                list.Add(new Recommendation
                {
                    Id = "biz-plan", Priority = 1, Category = "tax", Title = $"Shelter business income: {bp.Name}",
                    Detail = $"Up to {M(bp.MaxContribution)} a year, saving about {M(bp.TaxSaved)} in federal and Colorado tax at your marginal rate. " + bp.Notes,
                    Impact = bp.TaxSaved, ImpactLabel = "tax saved a year", Deadline = yearEnd,
                });
        if (res.Hsa.Eligible && res.Hsa.Contributing < res.Hsa.Limit)
            list.Add(new Recommendation
            {
                Id = "hsa", Priority = 3, Category = "tax", Title = $"Add {M(res.Hsa.Limit - res.Hsa.Contributing)} to your HSA",
                Detail = res.Hsa.Note, Impact = Math.Round((res.Hsa.Limit - res.Hsa.Contributing) * marginal), ImpactLabel = "tax saved",
                Deadline = new DateOnly(today.Year + 1, 4, 15).ToString("yyyy-MM-dd"),
            });
        var tlhTotal = res.TaxLoss.Sum(t => t.TaxValue);
        if (tlhTotal > 200)
            list.Add(new Recommendation
            {
                Id = "tlh", Priority = 2, Category = "tax", Title = $"Harvest losses in {string.Join(", ", res.TaxLoss.Take(3).Select(t => t.Symbol))}",
                Detail = $"Unrealized losses of {M(res.TaxLoss.Sum(t => t.Loss))} in taxable accounts are worth about {M(tlhTotal)} in tax. Mind the 30-day wash-sale rule (including IRA purchases and dividend reinvestment).",
                Impact = tlhTotal, ImpactLabel = "tax value", Deadline = yearEnd,
            });
        var gainThisYear = res.GainHarvest.FirstOrDefault(g => g.Year == today.Year);
        if (gainThisYear is { Room: >= 5000 } && h.Taxable > 0 && h.TaxableBasis < h.Taxable * 0.9)
            list.Add(new Recommendation
            {
                Id = "gain-harvest", Priority = 3, Category = "tax", Title = $"Realize up to {M(gainThisYear.Room)} of gains at 0%",
                Detail = "Your taxable income leaves room in the 0% long-term capital-gains bracket this year: sell appreciated shares and buy them back right away (no wash-sale rule for gains) to raise your basis tax-free federally (Colorado still taxes it at its rate).",
                Impact = Math.Round(gainThisYear.Room * 0.15), ImpactLabel = "future federal tax avoided", Deadline = yearEnd,
            });
        if (res.Giving.QcdFromYear is { } qy && qy <= today.Year + 1 && p.Giving.Annual > 0)
            list.Add(new Recommendation
            {
                Id = "qcd", Priority = 2, Category = "tax", Title = "Give through QCDs from your IRA",
                Detail = res.Giving.Note, Impact = res.Giving.QcdTaxSaved, ImpactLabel = "tax saved a year",
            });
        else if (res.Giving.BunchYears > 0 && res.Giving.BunchingTaxSaved > 300)
            list.Add(new Recommendation
            {
                Id = "bunching", Priority = 3, Category = "tax", Title = $"Bunch {res.Giving.BunchYears} years of giving (donor-advised fund)",
                Detail = res.Giving.Note, Impact = res.Giving.BunchingTaxSaved, ImpactLabel = "tax saved a year",
            });
        if (res.Location.AnnualSavings > 300)
            list.Add(new Recommendation
            {
                Id = "location", Priority = 3, Category = "investing", Title = "Improve asset location",
                Detail = string.Join(" ", res.Location.Moves), Impact = res.Location.AnnualSavings, ImpactLabel = "tax saved a year",
            });
        if (res.Bucket.Years > 0 && res.Bucket.Target > 0 && res.Bucket.CashNow < res.Bucket.Target * 0.75 && h.LastRetireYear - today.Year <= 3)
            list.Add(new Recommendation
            {
                Id = "bucket", Priority = 2, Category = "investing", Title = $"Build the cash bucket to {M(res.Bucket.Target)}",
                Detail = res.Bucket.RefillRule + $" You have about {res.Bucket.CoveredYears:0.#} years covered now.",
                Impact = res.Bucket.Target - res.Bucket.CashNow, ImpactLabel = "to move into cash / CDs",
            });
        if (!res.Insurance.SelfInsureLtc)
            list.Add(new Recommendation { Id = "ltc", Priority = 3, Category = "insurance", Title = "Get long-term-care quotes", Detail = res.Insurance.Notes[0] });
        if (res.Insurance.LifeNeed > res.Insurance.LifeHave + 50_000)
            list.Add(new Recommendation { Id = "life", Priority = 2, Category = "insurance", Title = "Review life insurance for the survivor", Detail = res.Insurance.Notes[1], Impact = res.Insurance.LifeNeed - res.Insurance.LifeHave, ImpactLabel = "more coverage" });
        foreach (var m in res.Medicare)
            if (DateOnly.Parse(m.IepStart, CultureInfo.InvariantCulture) is var s && s <= today.AddMonths(15) && DateOnly.Parse(m.IepEnd, CultureInfo.InvariantCulture) >= today)
                list.Add(new Recommendation { Id = "medicare-" + m.Person, Priority = 1, Category = "healthcare", Title = $"{m.Person}: Medicare enrollment window opens {s:MMM d, yyyy}", Detail = m.Note, Deadline = m.IepEnd });
        if (!res.Estate.Checklist[0].Done)
            list.Add(new Recommendation { Id = "beneficiaries", Priority = 2, Category = "estate", Title = "Review beneficiary designations", Detail = "Check primary and contingent beneficiaries on every IRA, 401(k), HSA, annuity and life policy; they override your will. Mark it reviewed in the profile." });
        if (res.Estate.Checklist.Skip(1).Any(c => !c.Done))
            list.Add(new Recommendation { Id = "estate-docs", Priority = 3, Category = "estate", Title = "Complete your estate documents", Detail = "Missing or stale: " + string.Join(", ", res.Estate.Checklist.Skip(1).Where(c => !c.Done).Select(c => c.Item.Split(" (")[0].ToLowerInvariant())) + "." });
        var pre65Gap = rows.Where(r => r.Ages.Any(a => a < 65) && r.Wages + r.Business == 0 && r.Healthcare > 0).Take(1).ToList();
        if (pre65Gap.Count > 0)
            list.Add(new Recommendation { Id = "aca", Priority = 3, Category = "healthcare", Title = "Plan pre-Medicare health coverage", Detail = $"From {pre65Gap[0].Year} you'll need individual coverage until 65 (Connect for Health Colorado). ACA premium credits depend on income, which competes with Roth conversions in those years: model both before choosing." });
        return list.OrderBy(r => r.Priority).ThenByDescending(r => r.Impact).ToList();
    }

    public static string RothName(string id) => id switch
    {
        "bracket12" => "Filling the 12% bracket", "bracket22" => "Filling the 22% bracket", "bracket24" => "Filling the 24% bracket",
        "irmaa0" => "Converting up to the 22% bracket while staying under IRMAA", "irmaa1" => "Converting up to the 24% bracket, up to IRMAA tier 1",
        "bracket22rmd" => "Filling the 22% bracket until RMDs start", "bracket24rmd" => "Filling the 24% bracket until RMDs start", _ => "Not converting",
    };

    private static List<ActionItem> ActionsFor(PlanResult res, RetirementProfile p, RetirementProfile raw, DateOnly today, Household h)
    {
        var list = new List<ActionItem>();
        void Add(DateOnly d, string title, string detail, string cat)
        {
            if (d < today || d > today.AddMonths(12)) return;
            list.Add(new ActionItem { Date = d.ToString("yyyy-MM-dd"), Title = title, Detail = detail, Category = cat });
        }
        var dec31 = new DateOnly(today.Year, 12, 31);
        if (dec31 < today.AddDays(1)) dec31 = new DateOnly(today.Year + 1, 12, 31);
        var nextDec = new DateOnly(today.Year + 1, 12, 31);
        if (res.Roth.ThisYearAmount > 0) Add(dec31, $"Roth conversion (~{M(res.Roth.ThisYearAmount)})", "Complete before Dec 31; set the final amount once year-end income is known.", "tax");
        if (res.TaxLoss.Count > 0) Add(dec31.AddDays(-10), "Harvest tax losses", $"Candidates: {string.Join(", ", res.TaxLoss.Take(5).Select(t => t.Symbol))}. Settle by Dec 31; avoid buying the same fund for 30 days.", "tax");
        foreach (var bp in res.BusinessPlans.Where(b => b.Id == "solo401k").Take(1)) Add(dec31.AddDays(-15), "Open / fund a Solo 401(k) for this year", "Employee deferrals must be elected by Dec 31; the employer part can wait until you file.", "tax");
        var rmdThisYear = res.Rmds.FirstOrDefault(r => r.Year == today.Year);
        if (rmdThisYear is not null) Add(dec31.AddDays(-14), $"Take this year's RMD (~{M(rmdThisYear.Amount + rmdThisYear.Qcd)})", "Missing it costs a 25% excise tax (10% if fixed quickly). QCDs count toward it.", "tax");
        if (res.Giving.QcdFromYear is { } qy && qy <= today.Year) Add(dec31.AddDays(-20), "Send this year's charitable gifts as QCDs", "Directly from the IRA to the charity; get the charity's acknowledgment.", "tax");
        var apr15 = new DateOnly(today.Year + (today.Month > 4 ? 1 : 0), 4, 15);
        Add(apr15, "IRA and HSA contributions for last year due", $"IRA up to {M(Tables.Federal(apr15.Year - 1).Limit("ira"))} (+ catch-up at 50); HSA up to its limit if eligible. Also the deadline for SEP / Solo 401(k) employer contributions (later with extension).", "tax");
        Add(new DateOnly(today.Year + (today.Month > 1 ? 1 : 0), 1, 15), "Q4 estimated tax payment", "If conversions, gains or business income aren't covered by withholding, pay the Q4 estimate to avoid an underpayment penalty.", "tax");
        foreach (var q in new[] { (4, 15), (6, 15), (9, 15) })
        {
            var d = new DateOnly(today.Year + (today.Month > q.Item1 || (today.Month == q.Item1 && today.Day > 15) ? 1 : 0), q.Item1, q.Item2);
            if (h.Business.Any(b => b > 0)) Add(d, "Quarterly estimated tax", "Self-employment income: federal (1040-ES) and Colorado (DR 0104EP).", "tax");
        }
        foreach (var m in res.Medicare)
        {
            var s = DateOnly.Parse(m.IepStart, CultureInfo.InvariantCulture);
            Add(s, $"{m.Person}: Medicare enrollment window opens", m.Note, "healthcare");
            if (DateOnly.TryParse(m.HsaStop, CultureInfo.InvariantCulture, out var hs)) Add(hs.AddMonths(-1), $"{m.Person}: last HSA contributions", $"Medicare starts the month you turn 65, so HSA contributions stop after {hs:MMMM yyyy}; the year's limit is prorated by eligible months.", "healthcare");
        }
        foreach (var (person, i) in new[] { (p.Primary, 0), (p.Married ? p.Spouse : null, 1) })
        {
            if (person?.BirthDate is not { } bd) continue;
            var claim = bd.AddMonths((int)Math.Round(person.SsClaimAge * 12));
            Add(claim.AddMonths(-4), $"{(string.IsNullOrWhiteSpace(person.Name) ? "You" : person.Name)}: apply for Social Security", $"Benefits are planned from age {person.SsClaimAge:0.#}; apply up to 4 months ahead at ssa.gov.", "income");
            var retire = bd.AddMonths((int)Math.Round(person.RetireAge * 12));
            Add(retire.AddMonths(-6), $"{(string.IsNullOrWhiteSpace(person.Name) ? "You" : person.Name)}: retirement in 6 months", "Line up health coverage, the cash bucket, and the first year's withdrawals; review the plan.", "planning");
        }
        var bReview = raw.Estate.BeneficiariesReviewed is { } br ? br.AddYears(1) : today.AddMonths(1);
        Add(bReview < today ? today.AddDays(14) : bReview, "Annual beneficiary review", "Every IRA, 401(k), HSA, annuity and life policy: primary and contingent.", "estate");
        Add(new DateOnly(today.Year + (today.Month >= 11 ? 1 : 0), 11, 1), "Year-end tax planning check", "Estimate this year's income; set the Roth conversion, gains/loss harvesting, giving and contributions before December.", "tax");
        Add(new DateOnly(today.Year + (today.Month > 10 || (today.Month == 10 && today.Day > 15) ? 1 : 0), 10, 15), "Medicare open enrollment (Oct 15 - Dec 7)", "Compare Part D and Advantage/Medigap plans if either of you is on Medicare.", "healthcare");
        Add(today.AddMonths(1).AddDays(1 - today.AddMonths(1).Day), "Rebalance check", res.Allocation.Note, "investing");
        return list.OrderBy(a => a.Date, StringComparer.Ordinal).ToList();
    }
}
