namespace SideCarTasks.Retirement;

/// <summary>A sequence of annual returns (us, intl, bonds, cash per year) and inflation for one simulated life.</summary>
public sealed class ReturnPath
{
    public readonly double[] R;        // [year * 4 + class]
    public readonly double[] Inflation;
    public ReturnPath(int years) { R = new double[years * 4]; Inflation = new double[years]; }
    public int Years => Inflation.Length;
}

/// <summary>One year of the base projection (nominal dollars; <see cref="Index"/> deflates to today's).</summary>
public sealed class YearRow
{
    public int Year { get; set; }
    public int[] Ages { get; set; } = [];
    public bool[] Alive { get; set; } = [];
    public double Index { get; set; }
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
    public double Contributions { get; set; }
    public double Essential { get; set; }
    public double Discretionary { get; set; }
    public double Goals { get; set; }
    public double Giving { get; set; }
    public double Healthcare { get; set; }
    public double Irmaa { get; set; }
    public double Ltc { get; set; }
    public double Debt { get; set; }
    public double FederalTax { get; set; }
    public double StateTax { get; set; }
    public double PayrollTax { get; set; }
    public double TotalTax { get; set; }
    public double Agi { get; set; }
    public double Magi { get; set; }
    public double TaxableIncome { get; set; }
    public double Bracket { get; set; }
    public int IrmaaTier { get; set; }
    public double GainsRealized { get; set; }
    public double EndTaxable { get; set; }
    public double EndPretax { get; set; }
    public double EndRoth { get; set; }
    public double EndHsa { get; set; }
    public double EndCash { get; set; }
    public double EndIlliquid { get; set; }
    public double EndDebt { get; set; }
    public double EndLiquid => EndTaxable + EndPretax + EndRoth + EndHsa + EndCash;
    public double Shortfall { get; set; }
    public double SpendingMultiplier { get; set; } = 1;
    public double StockShare { get; set; }
    public double BracketRoomAfter { get; set; }
}

public sealed class PathResult
{
    public bool Success;
    /// <summary>Plan year index of the first shortfall, or -1.</summary>
    public int RuinYear = -1;
    public int RuinAge;
    public double EndLiquidReal;
    public double EndNetWorthReal;
    /// <summary>What heirs keep (pre-tax and HSA after the heirs' tax rate), today's dollars.</summary>
    public double LegacyAfterTaxReal;
    public double LifetimeTaxReal;
    public double LifetimeIrmaaReal;
    public double HeirsTaxReal;
    public double ShortfallReal;
    public double LifetimeSsReal;
    /// <summary>Lowest discretionary multiplier (guardrails) and the average real spending.</summary>
    public double MinSpendingMultiplier = 1;
    public double AvgSpendingReal;
    public float[]? WealthReal;
    public List<YearRow>? Rows;
}

/// <summary>
/// The year-by-year cash-flow projection (pure; one call = one life). Each year: wages and business income while
/// working (with contributions), Social Security with claiming, spousal and survivor rules, pensions, spending
/// (essential, discretionary with the 75+ decline and guardrails, goals, giving, healthcare with Medicare + IRMAA on
/// MAGI from two years before, long-term care, debts), RMDs and QCDs, Roth conversions by strategy, withdrawals by
/// strategy (with the cash bucket after down years), and federal + Colorado + payroll taxes solved by fixed-point
/// iteration (taxes depend on withdrawals and vice versa). Cash flows happen at the start of the year, then growth.
/// A death merges the IRAs into the survivor, switches to single brackets the next year and steps Social Security
/// up to the survivor benefit.
/// </summary>
public static class Projection
{
    private const int Iterations = 4;

    public static PathResult Run(Household h, ReturnPath path, bool record = false, bool keepWealth = false)
    {
        var res = new PathResult();
        if (record) res.Rows = new List<YearRow>(h.Years);
        if (keepWealth) res.WealthReal = new float[h.Years];
        double taxable = h.Taxable, basis = h.TaxableBasis, cash = h.Cash, hsa = h.Hsa;
        double pre0 = h.PreTax[0], pre1 = h.PreTax[1], roth0 = h.Roth[0], roth1 = h.Roth[1];
        var illV = new double[h.Illiquids.Count];
        var illB = new double[h.Illiquids.Count];
        for (var i = 0; i < illV.Length; i++) { illV[i] = h.Illiquids[i].Value; illB[i] = h.Illiquids[i].Basis; }
        var debt = new double[h.Debts.Count];
        for (var i = 0; i < debt.Length; i++) debt[i] = h.Debts[i].Balance;
        var magiHist = new double[h.Years];
        double I = 1, H = 1, discMult = 1, wr0 = 0, p0Real = 0, lastStock = 0, effRate = 0.12, spendTotal = 0;
        int spendYears = 0;
        var dead = new bool[2];
        var deathYear = new[] { int.MaxValue, int.MaxValue };
        var survMonthly = new double[2];
        bool[] claimed = [false, false];
        double[] wT = h.WTaxable, wP = h.WPreTax, wR = h.WRoth, wH = h.WHsa;
        var glide = h.StockAtRetire > 0;
        double startStock = h.WPreTax[0] + h.WPreTax[1];
        var weights = new double[4];
        int latestTableYear = Tables.LatestFederalYear;
        double ssLifetime = 0;

        for (var t = 0; t < h.Years; t++)
        {
            var Y = h.StartYear + t;
            var fed = h.Fed[t];
            var co = h.Co[t];
            int a0 = Y - h.BirthYear[0], a1 = Y - h.BirthYear[1];
            bool alive0 = !dead[0], alive1 = h.HasPerson[1] && !dead[1];
            if (!alive0 && !alive1) break;
            var joint = h.Married && alive0 && alive1;
            var infl = path.Inflation[t];
            var rUs = path.R[t * 4]; var rIntl = path.R[t * 4 + 1]; var rBond = path.R[t * 4 + 2]; var rCash = path.R[t * 4 + 3];

            // ---- Work and contributions ----
            double wages = 0, biz = 0, dPre = 0, dRoth = 0, match = 0, iraPre = 0, iraRoth = 0, hsaC = 0, bizPlan = 0, save = 0, payroll = 0, seTax = 0;
            double pre0Add = 0, pre1Add = 0, roth0Add = 0, roth1Add = 0;
            double wages0 = 0, wages1 = 0;
            var anyWorking = false;
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var age = p == 0 ? a0 : a1;
                var wf = Math.Clamp(h.RetireAge[p] - age + (h.BirthMonth[p] - 1) / 12.0, 0, 1);
                if (wf <= 0) continue;
                anyWorking = true;
                var g = I * Math.Pow(1 + h.Raise[p], t) * wf;
                var wg = h.Wages[p] * g;
                var bz = h.Business[p] * g;
                var c = I * wf;
                var dp = h.DeferralPre[p] * c; var dr = h.DeferralRoth[p] * c; var m = h.Match[p] * c;
                var ip = h.IraPre[p] * c; var ir = h.IraRoth[p] * c; var hc = age < 65 ? h.HsaContrib[p] * c : 0;
                var bp = Math.Min(h.BizPlan[p] * c, bz); var sv = h.TaxableSave[p] * c;
                wages += wg; biz += bz; dPre += dp; dRoth += dr; match += m; iraPre += ip; iraRoth += ir; hsaC += hc; bizPlan += bp; save += sv;
                if (p == 0) { pre0Add += dp + m + ip + bp; roth0Add += dr + ir; wages0 = wg; } else { pre1Add += dp + m + ip + bp; roth1Add += dr + ir; wages1 = wg; }
                payroll += Tax.Payroll(fed, wg, joint);
                seTax += Tax.SelfEmployment(fed, bz, wg);
            }
            var employeeOut = dPre + dRoth + iraPre + iraRoth + hsaC + bizPlan + save;

            // ---- Social Security ----
            var ss = new double[2];
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var age = p == 0 ? a0 : a1;
                var o = 1 - p;
                var claimStart = h.BirthYear[p] + (h.BirthMonth[p] - 1) / 12.0 + h.ClaimAge[p];
                var months = Math.Clamp((Y + 1 - claimStart) * 12, 0, 12);
                double own = 0;
                if (months > 0 && h.Pia[p] > 0)
                {
                    claimed[p] = true;
                    var otherFiled = h.HasPerson[o] && !dead[o] && Y + 1 > h.BirthYear[o] + (h.BirthMonth[o] - 1) / 12.0 + h.ClaimAge[o] ? 1 : 0;
                    own = SocialSecurity.Benefit(h.Pia[p], h.BirthYear[p], (int)Math.Round(h.ClaimAge[p] * 12), h.Married ? h.Pia[o] : 0, otherFiled) * months;
                }
                var surv = dead[o] && age >= 60 ? survMonthly[p] * 12 : 0;
                ss[p] = Math.Max(own, surv) * I;
            }
            var ssTotal = ss[0] + ss[1];

            // ---- Pensions and annuities ----
            double pensions = 0, pensionsTaxable = 0, guaranteed = ssTotal;
            var pens = new double[2];
            foreach (var s in h.Streams)
            {
                var ownerAge = s.Owner == 0 ? a0 : a1;
                if (ownerAge < s.StartAge || (s.EndAge > 0 && ownerAge > s.EndAge)) continue;
                var amt = s.Annual * Math.Pow(1 + s.Cola, Math.Max(0, ownerAge - Math.Ceiling(s.StartAge)));
                int recipient;
                if (!dead[s.Owner] && h.HasPerson[s.Owner]) recipient = s.Owner;
                else if (h.HasPerson[1 - s.Owner] && !dead[1 - s.Owner]) { amt *= s.SurvivorPct; recipient = 1 - s.Owner; }
                else continue;
                if (amt <= 0) continue;
                pensions += amt;
                pens[recipient] += s.Taxable ? amt : 0;
                if (s.Taxable) pensionsTaxable += amt;
                if (s.Guaranteed) guaranteed += amt;
            }

            // ---- Healthcare ----
            double health = 0, irmaa = 0, ltc = 0;
            // Published Part B premiums for table years; after that the table grows at general inflation, so lift it to
            // healthcare inflation.
            var healthAdj = Y > latestTableYear ? H / Math.Pow(1 + h.InflMean, t) : 1;
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var age = p == 0 ? a0 : a1;
                if (age >= 65)
                {
                    var lookMagi = t >= 2 ? magiHist[t - 2] : (t == 1 ? magiHist[0] : 0);
                    var tier = t == 0 ? 0 : Tax.IrmaaTier(fed, joint, lookMagi);
                    var prem = Tax.MedicareAnnual(fed, tier) * healthAdj * h.HealthFactor;
                    var basePrem = Tax.MedicareAnnual(fed, 0) * healthAdj * h.HealthFactor;
                    irmaa += prem - basePrem;
                    health += prem + h.MedExtras * H * h.HealthFactor;
                }
                else
                {
                    var wf = Math.Clamp(h.RetireAge[p] - age + (h.BirthMonth[p] - 1) / 12.0, 0, 1);
                    health += h.Pre65 * H * (1 - wf) * h.HealthFactor;
                }
                if (h.Ltc is { } l && l.Person == p && age >= l.Age && age < l.Age + l.Years)
                    ltc += Math.Max(0, l.Annual * H - h.LtcPolicyAnnual * I);
            }

            // ---- Spending ----
            var oneLeft = h.Married && !(alive0 && alive1);
            var survF = oneLeft ? h.SurvivorPct : 1;
            var spendAge = alive0 ? a0 : a1;
            var essential = h.Essential * I * survF;
            var goalsE = h.GoalEssential[t] * I + h.Extra[t] * I;
            var discretionary = h.Discretionary * I * discMult * Math.Pow(1 - h.DiscDecline, Math.Max(0, spendAge - 75)) * survF;
            var goalsD = h.GoalDisc[t] * I;
            var giving = h.Giving * I;
            double debtPay = 0;
            for (var i = 0; i < debt.Length; i++)
            {
                if (debt[i] <= 0) continue;
                var d = h.Debts[i];
                var interest = debt[i] * d.Rate;
                var pay = Math.Min(d.Monthly * 12, debt[i] + interest);
                debt[i] = Math.Max(0, debt[i] + interest - pay);
                debtPay += pay;
            }

            // ---- RMDs and QCDs ----
            double rmd0 = 0, rmd1 = 0, qcd0 = 0, qcd1 = 0;
            if (alive0 && a0 >= h.RmdAge[0]) rmd0 = pre0 / Tables.RmdDivisor(a0);
            if (alive1 && a1 >= h.RmdAge[1]) rmd1 = pre1 / Tables.RmdDivisor(a1);
            var givingLeft = giving;
            if (h.UseQcd && giving > 0)
            {
                bool Eligible(int p, int age) => age > 70 || (age == 70 && h.BirthMonth[p] <= 6);
                if (alive0 && Eligible(0, a0)) { qcd0 = Math.Min(Math.Min(givingLeft, fed.QcdLimit), pre0); givingLeft -= qcd0; }
                if (alive1 && Eligible(1, a1)) { qcd1 = Math.Min(Math.Min(givingLeft, fed.QcdLimit), pre1); givingLeft -= qcd1; }
                rmd0 = Math.Max(rmd0, qcd0); rmd1 = Math.Max(rmd1, qcd1);
            }
            var rmdCash0 = rmd0 - qcd0; var rmdCash1 = rmd1 - qcd1;
            double p0 = pre0 - rmd0, p1 = pre1 - rmd1; // pre-tax left after RMD

            // ---- Business / property sale ----
            double saleProceeds = 0, saleGain = 0;
            for (var i = 0; i < illV.Length; i++)
                if (h.Illiquids[i].SaleYear == Y && illV[i] > 0) { saleProceeds += illV[i]; saleGain += Math.Max(0, illV[i] - illB[i]); illV[i] = 0; }

            // ---- Investment income inside the taxable account ----
            var qualYield = taxable * (wT[0] * h.Yield[0] + wT[1] * h.Yield[1]);
            var bondInt = taxable * wT[2] * h.Yield[2];
            var intYield = bondInt + cash * Math.Max(0, rCash);

            var need = essential + goalsE + discretionary + goalsD + givingLeft + health + ltc + debtPay + employeeOut;
            var inHand = wages + biz + ssTotal + pensions + rmdCash0 + rmdCash1;
            var retired = !anyWorking;
            var cashTarget = h.BucketYears > 0 && retired ? h.BucketYears * Math.Max(0, essential + health - guaranteed) : 0;
            var downYearCash = h.BucketYears > 0 && lastStock < 0;
            var convEligible = h.ConvByYear.TryGetValue(Y, out var convFixed) || (h.Conversion != "none" && Y >= h.ConvStartYear && Y <= h.ConvEndYear);

            // ---- Solve taxes ↔ withdrawals ----
            var T = effRate * Math.Max(0, wages + biz + pensions + rmdCash0 + rmdCash1) + payroll + seTax;
            double wCash = 0, wTax = 0, wPre0 = 0, wPre1 = 0, wRoth0 = 0, wRoth1 = 0, wHsa = 0, gain = 0, conv = 0, conv0 = 0, conv1 = 0, shortfall = 0;
            TaxResult tr = default;
            var ordBase = 0.0;
            for (var it = 0; it < Iterations; it++)
            {
                var gap = need + T - inHand;
                wCash = wTax = wPre0 = wPre1 = wRoth0 = wRoth1 = wHsa = 0; shortfall = 0;
                if (gap > 0)
                {
                    var left = gap;
                    double Take(ref double from, double avail, double want) { var x = Math.Min(Math.Max(0, avail), want); from += x; return want - x; }
                    // HSA pays healthcare first (tax-free qualified medical).
                    var hx = Math.Min(Math.Min(hsa, health + ltc), left);
                    wHsa += hx; left -= hx;
                    var cashFree = Math.Max(0, cash - cashTarget);
                    if (downYearCash) left = Take(ref wCash, cash, left);
                    else left = Take(ref wCash, cashFree, left);
                    double PreFill(double want)
                    {
                        var tot = Math.Max(0, p0) + Math.Max(0, p1);
                        if (tot <= 0 || want <= 0) return want;
                        var x = Math.Min(tot, want);
                        wPre0 += x * Math.Max(0, p0) / tot; wPre1 += x * Math.Max(0, p1) / tot;
                        return want - x;
                    }
                    double RothFill(double want)
                    {
                        var tot = roth0 + roth1;
                        if (tot <= 0 || want <= 0) return want;
                        var x = Math.Min(tot, want);
                        wRoth0 += x * roth0 / tot; wRoth1 += x * roth1 / tot;
                        return want - x;
                    }
                    switch (h.Withdrawal)
                    {
                        case "bracket":
                        {
                            var top = Tax.BracketTop(fed.Ordinary(joint), h.ConvBracket);
                            var room = Math.Max(0, top - ordBase);
                            var first = Math.Min(left, room);
                            left = left - first + PreFill(first);
                            left = Take(ref wTax, taxable, left);
                            left = PreFill(left);
                            left = RothFill(left);
                            break;
                        }
                        case "proportional":
                        {
                            var pt = Math.Max(0, p0) + Math.Max(0, p1);
                            var rt = roth0 + roth1;
                            var tot = taxable + pt + rt;
                            if (tot > 0)
                            {
                                var want = left;
                                left = Take(ref wTax, taxable, want * taxable / tot) + PreFill(want * pt / tot) + RothFill(want * rt / tot);
                            }
                            left = Take(ref wTax, taxable - wTax, left);
                            left = PreFill(left);
                            left = RothFill(left);
                            break;
                        }
                        default:
                            left = Take(ref wTax, taxable, left);
                            left = PreFill(left);
                            left = RothFill(left);
                            break;
                    }
                    left = Take(ref wCash, cash - wCash, left);
                    left = Take(ref wHsa, hsa - wHsa, left);
                    shortfall = Math.Max(0, left);
                }
                gain = taxable > 0 ? wTax * Math.Max(0, 1 - basis / taxable) : 0;

                // Taxable income without a conversion, then the conversion that fills the target.
                TaxInput x = default;
                x.Year = Y; x.Joint = joint; x.HasP2 = joint;
                var pensionLike0 = pens[0] + wPre0 + rmdCash0;
                var pensionLike1 = pens[1] + wPre1 + rmdCash1;
                x.Ordinary = wages - dPre - hsaC - iraPre + biz - bizPlan - seTax / 2 + pensionsTaxable + wPre0 + wPre1 + rmdCash0 + rmdCash1 + intYield;
                x.Qualified = qualYield + gain + saleGain;
                x.SocialSecurity = ssTotal;
                x.InvestmentIncome = intYield + qualYield + gain + saleGain;
                var itemized = givingLeft + h.OtherItemized * I;
                x.Itemized = itemized;
                SetPeople(ref x, alive0, alive1, a0, a1, pensionLike0, pensionLike1, ss);
                conv = conv0 = conv1 = 0;
                if (convEligible)
                {
                    var r0 = Tax.Compute(x, fed, co);
                    double target;
                    if (h.ConvByYear.ContainsKey(Y)) target = convFixed * I;
                    else if (h.Conversion == "fixed") target = h.ConvAmount * I;
                    else
                    {
                        var top = Tax.BracketTop(fed.Ordinary(joint), h.ConvBracket);
                        target = Math.Max(0, top - r0.OrdinaryTaxable);
                        if (h.Conversion == "irmaa")
                        {
                            var thresholds = fed.Irmaa(joint);
                            var limit = h.IrmaaMaxTier < thresholds.Length ? thresholds[h.IrmaaMaxTier] : double.MaxValue;
                            // IRMAA looks back two years: it matters for conversions from 63.
                            if (Math.Max(alive0 ? a0 : 0, alive1 ? a1 : 0) >= 63) target = Math.Min(target, Math.Max(0, limit - r0.Magi - 2000 * I));
                        }
                    }
                    var avail = Math.Max(0, p0 - wPre0) + Math.Max(0, p1 - wPre1);
                    conv = Math.Min(Math.Max(0, target), avail);
                    if (conv > 0 && avail > 0)
                    {
                        conv0 = conv * Math.Max(0, p0 - wPre0) / avail; conv1 = conv - conv0;
                        x.Ordinary += conv;
                        SetPeople(ref x, alive0, alive1, a0, a1, pensionLike0 + conv0, pensionLike1 + conv1, ss);
                    }
                }
                tr = Tax.Compute(x, fed, co);
                ordBase = tr.OrdinaryTaxable - wPre0 - wPre1 - conv;
                T = tr.Federal + tr.Colorado + payroll + seTax;
            }

            // ---- Apply the year's flows ----
            pre0 = p0 - wPre0 - conv0 + pre0Add; pre1 = p1 - wPre1 - conv1 + pre1Add;
            roth0 = roth0 - wRoth0 + conv0 + roth0Add; roth1 = roth1 - wRoth1 + conv1 + roth1Add;
            if (taxable > 0 && wTax > 0) { basis -= basis * Math.Min(1, wTax / taxable); }
            taxable -= wTax; cash -= wCash; hsa = hsa - wHsa + hsaC;
            taxable += save; basis += save;
            var surplus = inHand + wCash + wTax + wPre0 + wPre1 + wRoth0 + wRoth1 + wHsa - need - T;
            if (surplus > 0.5)
            {
                // Leftover pay is assumed spent unless saveSurplus; RMD money that isn't needed is reinvested.
                var keep = anyWorking && !h.SaveSurplus ? Math.Min(surplus, rmdCash0 + rmdCash1) : surplus;
                var toCash = Math.Max(0, Math.Min(keep, cashTarget - cash));
                cash += toCash;
                taxable += keep - toCash; basis += keep - toCash;
            }
            if (saleProceeds > 0) { taxable += saleProceeds; basis += saleProceeds; }
            // Bucket refill after an up year: top the cash bucket back up from the taxable account.
            if (h.BucketYears > 0 && retired && lastStock >= 0 && cash < cashTarget && taxable > 0)
            {
                var refill = Math.Min(cashTarget - cash, taxable);
                basis -= basis * refill / taxable; taxable -= refill; cash += refill;
            }
            taxable = Math.Max(0, taxable); basis = Math.Clamp(basis, 0, taxable); cash = Math.Max(0, cash); hsa = Math.Max(0, hsa);
            pre0 = Math.Max(0, pre0); pre1 = Math.Max(0, pre1); roth0 = Math.Max(0, roth0); roth1 = Math.Max(0, roth1);

            if (shortfall > Math.Max(1, need * 0.001))
            {
                res.ShortfallReal += shortfall / I;
                if (res.RuinYear < 0) { res.RuinYear = t; res.RuinAge = alive0 ? a0 : a1; }
            }
            var liquidStart = taxable + cash + pre0 + pre1 + roth0 + roth1 + hsa;

            // ---- Guardrails (Guyton-Klinger on the discretionary part) ----
            var portfolioDraw = Math.Max(0, wTax + wPre0 + wPre1 + wRoth0 + wRoth1 + wCash + wHsa);
            if (retired && h.Guardrails && liquidStart > 0)
            {
                var wr = portfolioDraw / (liquidStart + portfolioDraw);
                if (wr0 <= 0) { wr0 = Math.Max(0.02, wr); p0Real = (liquidStart + portfolioDraw) / I; }
                else
                {
                    var yearsLeft = h.Years - t;
                    if (wr > wr0 * 1.2 && yearsLeft > 15) discMult *= 0.9;
                    // Raises only when the portfolio is also above where it started in real terms: the withdrawal rate
                    // falls on its own when Social Security starts, which isn't a reason to spend more.
                    else if (wr < wr0 * 0.8 && liquidStart / I > p0Real) discMult *= 1.1;
                    if (lastStock < 0 && wr > wr0) discMult /= 1 + infl;
                    discMult = Math.Clamp(discMult, 0.4, 1.25);
                }
                res.MinSpendingMultiplier = Math.Min(res.MinSpendingMultiplier, discMult);
            }
            if (retired) { spendTotal += (essential + discretionary) / I; spendYears++; }

            // ---- Growth ----
            double stockShare = 0;
            if (glide)
            {
                var retireYear = h.PrimaryRetireYear;
                double s;
                if (Y <= retireYear) s = startStock + (h.StockAtRetire - startStock) * Math.Clamp((double)(Y - h.StartYear) / Math.Max(1, retireYear - h.StartYear), 0, 1);
                else { var age85 = h.BirthYear[0] + 85; s = h.StockAtRetire + ((h.StockAt85 > 0 ? h.StockAt85 : h.StockAtRetire) - h.StockAtRetire) * Math.Clamp((double)(Y - retireYear) / Math.Max(1, age85 - retireYear), 0, 1); }
                weights[0] = s * (1 - h.IntlShare); weights[1] = s * h.IntlShare; weights[2] = 1 - s; weights[3] = 0;
                wT = wP = wR = wH = weights;
                stockShare = s;
            }
            else stockShare = (wP[0] + wP[1]) * (pre0 + pre1) + (wT[0] + wT[1]) * taxable + (wR[0] + wR[1]) * (roth0 + roth1) + (wH[0] + wH[1]) * hsa;
            if (!glide) stockShare = liquidStart > 0 ? stockShare / liquidStart : 0;
            double G(double[] w) => 1 + w[0] * rUs + w[1] * rIntl + w[2] * rBond + w[3] * rCash;
            taxable *= G(wT); basis += qualYield + bondInt; // dividends and interest are reinvested after tax
            basis = Math.Clamp(basis, 0, taxable);
            pre0 *= G(wP); pre1 *= G(wP); roth0 *= G(wR); roth1 *= G(wR); hsa *= G(wH);
            cash *= 1 + rCash;
            for (var i = 0; i < illV.Length; i++) illV[i] *= 1 + h.Illiquids[i].Growth;
            lastStock = rUs;
            magiHist[t] = tr.Magi;
            var irmaaTier = 0;
            if (Math.Max(alive0 ? a0 : 0, alive1 ? a1 : 0) >= 65 && t >= 2) irmaaTier = Tax.IrmaaTier(fed, joint, magiHist[t - 2]);
            var taxEff = wages + biz + pensions + rmdCash0 + rmdCash1 + wPre0 + wPre1 + conv;
            effRate = taxEff > 0 ? Math.Clamp((tr.Federal + tr.Colorado) / taxEff, 0, 0.5) : 0.1;

            res.LifetimeTaxReal += (tr.Federal + tr.Colorado + payroll + seTax) / I;
            res.LifetimeIrmaaReal += irmaa / I;
            ssLifetime += ssTotal / I;

            if (record)
                res.Rows!.Add(new YearRow
                {
                    Year = Y, Ages = h.HasPerson[1] ? [a0, a1] : [a0], Alive = h.HasPerson[1] ? [alive0, alive1] : [alive0], Index = I,
                    Wages = wages, Business = biz, SsPrimary = ss[0], SsSpouse = ss[1], Pensions = pensions, Rmd = rmd0 + rmd1, Qcd = qcd0 + qcd1,
                    WdTaxable = wTax, WdPretax = wPre0 + wPre1, WdRoth = wRoth0 + wRoth1, WdHsa = wHsa, WdCash = wCash, Conversion = conv,
                    Contributions = employeeOut + match, Essential = essential, Discretionary = discretionary, Goals = goalsE + goalsD, Giving = giving,
                    Healthcare = health, Irmaa = irmaa, Ltc = ltc, Debt = debtPay, FederalTax = tr.Federal, StateTax = tr.Colorado, PayrollTax = payroll + seTax,
                    TotalTax = tr.Federal + tr.Colorado + payroll + seTax, Agi = tr.Agi, Magi = tr.Magi, TaxableIncome = tr.TaxableIncome,
                    Bracket = tr.TaxableIncome > 0 ? tr.MarginalRate : 0, IrmaaTier = irmaaTier, GainsRealized = gain + saleGain,
                    EndTaxable = taxable, EndPretax = pre0 + pre1, EndRoth = roth0 + roth1, EndHsa = hsa, EndCash = cash,
                    EndIlliquid = illV.Sum(), EndDebt = debt.Sum(), Shortfall = shortfall, SpendingMultiplier = discMult, StockShare = stockShare,
                    BracketRoomAfter = tr.BracketRoom == double.MaxValue ? 0 : tr.BracketRoom,
                });

            I *= 1 + infl;
            H *= 1 + infl + (h.HealthInfl - h.InflMean);
            if (keepWealth) res.WealthReal![t] = (float)((taxable + cash + pre0 + pre1 + roth0 + roth1 + hsa) / I);

            // ---- Deaths at the end of the year ----
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var age = p == 0 ? a0 : a1;
                if (age < h.DeathAge[p]) continue;
                dead[p] = true; deathYear[p] = Y;
                var o = 1 - p;
                if (h.HasPerson[o] && !dead[o])
                {
                    // Spousal rollover: the survivor treats the IRAs as their own.
                    if (p == 0) { pre1 += pre0; pre0 = 0; roth1 += roth0; roth0 = 0; } else { pre0 += pre1; pre1 = 0; roth0 += roth1; roth1 = 0; }
                    var oAge = o == 0 ? a0 : a1;
                    survMonthly[o] = h.Pia[p] <= 0 ? 0 : SocialSecurity.Survivor(h.Pia[p], h.BirthYear[p], claimed[p], (int)Math.Round(h.ClaimAge[p] * 12), age * 12,
                        h.BirthYear[o], Math.Max(oAge + 1, 60) * 12);
                }
            }
        }

        var liquid = taxable + cash + pre0 + pre1 + roth0 + roth1 + hsa;
        res.Success = res.RuinYear < 0;
        res.EndLiquidReal = liquid / I;
        res.EndNetWorthReal = (liquid + illV.Sum() - debt.Sum()) / I;
        res.HeirsTaxReal = (pre0 + pre1 + hsa) * h.HeirsRate / I;
        res.LegacyAfterTaxReal = res.EndNetWorthReal - res.HeirsTaxReal;
        res.LifetimeSsReal = ssLifetime;
        res.AvgSpendingReal = spendYears > 0 ? spendTotal / spendYears : 0;
        return res;
    }

    private static void SetPeople(ref TaxInput x, bool alive0, bool alive1, int a0, int a1, double pen0, double pen1, double[] ss)
    {
        if (alive0)
        {
            x.P1 = new TaxPerson { Age = a0, PensionIncome = pen0, SocialSecurity = ss[0] };
            if (alive1) x.P2 = new TaxPerson { Age = a1, PensionIncome = pen1, SocialSecurity = ss[1] };
        }
        else x.P1 = new TaxPerson { Age = a1, PensionIncome = pen0 + pen1, SocialSecurity = ss[0] + ss[1] };
    }
}
