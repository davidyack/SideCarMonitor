namespace SideCarTasks.Retirement;

/// <summary>A sequence of annual returns (us, intl, bonds, cash per year) and inflation for one simulated life.</summary>
public sealed class ReturnPath
{
    public readonly double[] R;        // [year * 4 + class]
    public readonly double[] Inflation;
    public ReturnPath(int years) { R = new double[years * 4]; Inflation = new double[years]; }
    public int Years => Inflation.Length;
}

/// <summary>One year of the base projection (nominal dollars; <see cref="Index"/> deflates to today's). Cash-flow fields
/// are what happens in the plan year (the first year is only the rest of this calendar year); the tax fields
/// (AGI, MAGI, taxable income, bracket, RMD/QCD "Full") are for the whole tax year.</summary>
public sealed class YearRow
{
    public int Year { get; set; }
    public int[] Ages { get; set; } = [];
    public bool[] Alive { get; set; } = [];
    public double Index { get; set; }
    /// <summary>Share of the calendar year the row covers (below 1 only for the first year).</summary>
    public double Fraction { get; set; } = 1;
    public double Wages { get; set; }
    public double Business { get; set; }
    public double SsPrimary { get; set; }
    public double SsSpouse { get; set; }
    /// <summary>Social Security withheld by the earnings test this year (repaid later through the recomputation at FRA).</summary>
    public double SsWithheld { get; set; }
    public double Pensions { get; set; }
    public double Rmd { get; set; }
    public double Qcd { get; set; }
    /// <summary>The whole year's required distribution and QCD (the first year's cash columns hold only the rest of the year).</summary>
    public double RmdFull { get; set; }
    public double QcdFull { get; set; }
    public double WdTaxable { get; set; }
    public double WdPretax { get; set; }
    public double WdRoth { get; set; }
    public double WdHsa { get; set; }
    public double WdCash { get; set; }
    public double Conversion { get; set; }
    /// <summary>Federal + state tax the conversion adds (full tax calculation with and without it).</summary>
    public double ConversionTax { get; set; }
    public double Contributions { get; set; }
    public double Essential { get; set; }
    public double Discretionary { get; set; }
    public double Goals { get; set; }
    public double Giving { get; set; }
    public double Healthcare { get; set; }
    public double Irmaa { get; set; }
    /// <summary>Long-term care paid from the plan (cost less the policy).</summary>
    public double Ltc { get; set; }
    /// <summary>Long-term care before the policy, and what the policy paid (nominal).</summary>
    public double CareCost { get; set; }
    public double CarePolicy { get; set; }
    public double Debt { get; set; }
    /// <summary>A property / business sale: the loan on it paid off from the proceeds (nominal; the rest goes to taxable).</summary>
    public double SaleLoanPayoff { get; set; }
    /// <summary>A property / business sale: net proceeds added to the taxable account (nominal).</summary>
    public double SaleProceeds { get; set; }
    /// <summary>The next home bought with a sale (nominal price), the new mortgage on it, and the part of the down payment the
    /// proceeds didn't cover (drawn from savings like a goal; included in <see cref="Goals"/>).</summary>
    public double HomePurchase { get; set; }
    public double HomeLoan { get; set; }
    public double HomeFromSavings { get; set; }
    public double FederalTax { get; set; }
    public double StateTax { get; set; }
    public double PayrollTax { get; set; }
    public double TotalTax { get; set; }
    public double Agi { get; set; }
    public double Magi { get; set; }
    public double TaxableIncome { get; set; }
    public double Bracket { get; set; }
    public double QbiDeduction { get; set; }
    public int IrmaaTier { get; set; }
    public double GainsRealized { get; set; }
    public double EndTaxable { get; set; }
    /// <summary>Cost basis of the taxable account at year end (nominal).</summary>
    public double EndBasis { get; set; }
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
    /// <summary>The year's full tax input (with the conversion), for the advisor's what-ifs on this year's return.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public TaxInput TaxIn { get; set; }
    /// <summary>The tax tables the year used.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public FederalYear? Fed { get; set; }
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
/// working (with contributions; HSA contributions stop with Medicare), Social Security with claiming, spousal (incl. a
/// spouse with no work record, reduced for the later of the two filings), survivor rules and the earnings test with its
/// recomputation at FRA, pensions, spending (essential, discretionary with the 75+ decline and guardrails, goals, giving,
/// healthcare with Medicare + IRMAA on MAGI from two years before — the profile's last two returns at first, with the
/// filing status of the lookback return —, long-term care, debts), RMDs and QCDs, Roth conversions by strategy (solved on
/// the full tax calculation so the bracket / IRMAA target holds after Social Security taxation and phase-outs),
/// withdrawals by strategy (with the cash bucket after down years; the HSA pays only qualified costs tax-free), and
/// federal + Colorado + payroll taxes solved by fixed-point iteration. Projected years' tax tables are indexed by the
/// path's own inflation. The first year is only the rest of the calendar year (flows prorated, the tax year whole).
/// Cash flows happen at the start of the year, then growth. A death merges the IRAs into the survivor, steps up half the
/// joint taxable basis, switches to single brackets the next year and steps Social Security up to the survivor benefit.
/// </summary>
public static class Projection
{
    private const int Iterations = 4;
    /// <summary>Today's dollars kept below an IRMAA threshold by the IRMAA conversion strategy.</summary>
    public const double IrmaaMargin = 2000;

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
        var debtMo = new double[h.Debts.Count]; // a next home's mortgage gets its payment when it's taken out
        for (var i = 0; i < debt.Length; i++) { debt[i] = h.Debts[i].Balance; debtMo[i] = h.Debts[i].Monthly; }
        var magiHist = new double[h.Years];
        var magiJoint = new bool[h.Years];
        double I = 1, H = 1, discMult = 1, wr0 = 0, p0Real = 0, lastStock = 0, effRate = 0.12, spendTotal = 0;
        int spendYears = 0;
        var dead = new bool[2];
        var survMonthly = new double[2];
        bool[] claimed = [false, false];
        var arf = new int[2];                 // months withheld by the earnings test before FRA (recomputation credit)
        double[] wT = h.WTaxable, wP = h.WPreTax, wR = h.WRoth, wH = h.WHsa;
        var glide = h.StockAtRetire > 0;
        double startStock = h.WPreTax[0] + h.WPreTax[1];
        var weights = new double[4];
        double ssLifetime = 0;

        // Index anchors for re-indexing projected tax tables by this path's inflation.
        var latest = Tables.LatestFederalYear;
        var baseFed = Tables.Federal(latest);
        var tl = latest - h.StartYear;
        var ta = Math.Max(latest, FederalYear.IrmaaTopFrozenThrough) - h.StartYear;
        double IL = tl <= 0 ? h.MeanIndex(tl, h.InflMean) : 1, IA = ta <= 0 ? h.MeanIndex(ta, h.InflMean) : 1;
        double HL = tl <= 0 ? h.MeanIndex(tl, h.HealthInfl) : 1;
        var birthDec = new double[2];
        var claimStart = new double[2];
        for (var p = 0; p < 2; p++)
        {
            birthDec[p] = h.BirthYear[p] + (h.BirthMonth[p] - 1) / 12.0;
            // SSDI: entitlement after the 5-full-month waiting period, at 100% of the PIA (no early reduction, no delayed
            // credits; it becomes the same retirement benefit at full retirement age).
            claimStart[p] = h.Disabled(p) ? birthDec[p] + h.DisabledAge[p] + Household.SsdiWaitMonths / 12.0 : birthDec[p] + h.ClaimAge[p];
        }

        for (var t = 0; t < h.Years; t++)
        {
            var Y = h.StartYear + t;
            if (t == tl) { IL = I; HL = H; }
            if (t == ta) IA = I;
            var fy = t == 0 ? h.FirstYearFraction : 1;
            var aw = 1 / fy;
            FederalYear fed;
            if (Y <= latest) fed = h.Fed[t];
            else
            {
                var factor = I / IL;
                fed = Math.Abs(factor / h.FedFactor[t] - 1) < 1e-9 ? h.Fed[t] : baseFed.Index(Y, factor, Y > latest + Math.Max(0, ta - tl) ? I / IA : 1);
            }
            var co = h.Co[t];
            int a0 = Y - h.BirthYear[0], a1 = Y - h.BirthYear[1];
            bool alive0 = !dead[0], alive1 = h.HasPerson[1] && !dead[1];
            if (!alive0 && !alive1) break;
            var joint = h.Married && alive0 && alive1;
            var infl = path.Inflation[t];
            var rUs = path.R[t * 4]; var rIntl = path.R[t * 4 + 1]; var rBond = path.R[t * 4 + 2]; var rCash = path.R[t * 4 + 3];

            // ---- Work and contributions (full tax year "F", cash in the plan year) ----
            var wagesF = new double[2]; var bizF = new double[2]; var share = new double[2]; var wfA = new double[2];
            var seTaxF = new double[2]; var payrollF = new double[2]; var qbi = new double[2]; var bpF = new double[2]; var w2F = new double[2];
            double dPreF = 0, iraPreF = 0, hsaCF = 0;
            double employeeOut = 0, match = 0, hsaC = 0, save = 0, payroll = 0;
            double pre0Add = 0, pre1Add = 0, roth0Add = 0, roth1Add = 0;
            var anyWorking = false;
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var ageDec = Y - birthDec[p];
                var wf = Math.Clamp(h.RetireAge[p] - ageDec, 0, 1);
                wfA[p] = wf;
                if (wf <= 0) continue;
                var wfs = Math.Clamp(wf - (1 - fy), 0, fy);
                share[p] = wfs / wf;
                if (wfs > 0) anyWorking = true;
                var g = I * Math.Pow(1 + h.Raise[p], t) * wf;
                wagesF[p] = h.Wages[p] * g;
                bizF[p] = h.Business[p] * g;
                var c = I * wf;
                var dp = h.DeferralPre[p] * c; var dr = h.DeferralRoth[p] * c; var m = h.Match[p] * c;
                var ip = h.IraPre[p] * c; var ir = h.IraRoth[p] * c;
                var hf = Math.Min(wf, Math.Clamp(h.HsaStopAge[p] - ageDec, 0, 1));
                var hc = h.HsaContrib[p] * I * hf;
                var hcShare = hf > 0 ? Math.Clamp(hf - (1 - fy), 0, fy) / hf : 0;
                var bp = Math.Min(h.BizPlan[p] * c, bizF[p]); var sv = h.TaxableSave[p] * c;
                bpF[p] = bp;
                dPreF += dp; iraPreF += ip; hsaCF += hc;
                var sh = share[p];
                employeeOut += (dp + dr + ip + ir + bp + sv) * sh + hc * hcShare;
                match += m * sh; hsaC += hc * hcShare; save += sv * sh;
                if (p == 0) { pre0Add += (dp + m + ip + bp) * sh; roth0Add += (dr + ir) * sh; }
                else { pre1Add += (dp + m + ip + bp) * sh; roth1Add += (dr + ir) * sh; }
                payrollF[p] = Tax.Payroll(fed, wagesF[p]);
                seTaxF[p] = Tax.SelfEmployment(fed, bizF[p], wagesF[p]);
                qbi[p] = Math.Max(0, bizF[p] - seTaxF[p] / 2 - bp);
                w2F[p] = h.BusinessW2[p] * g;
                payroll += (payrollF[p] + seTaxF[p]) * sh;
            }
            double wagesFT = wagesF[0] + wagesF[1], bizFT = bizF[0] + bizF[1];
            double wagesC = wagesF[0] * share[0] + wagesF[1] * share[1], bizC = bizF[0] * share[0] + bizF[1] * share[1];
            var addlMed = Tax.AdditionalMedicare(fed, wagesFT, 0.9235 * bizFT, joint);
            if (wagesFT + bizFT > 0) payroll += addlMed * (wagesC + bizC) / (wagesFT + bizFT);
            double seTaxFT = seTaxF[0] + seTaxF[1], bpFT = bpF[0] + bpF[1];

            // ---- Social Security (monthly today's $ → nominal) ----
            var ssF = new double[2];          // full tax year, nominal, after the earnings test
            var ssShare = new double[2];      // share of ssF paid in the plan year
            var ownMo = new double[2]; var spMo = new double[2]; var monthsOwn = new double[2]; var monthsSp = new double[2];
            var postFra = new bool[2];
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var o = 1 - p;
                var fraM = SocialSecurity.FraMonths(h.BirthYear[p]);
                var fraDec = birthDec[p] + fraM / 12.0;
                postFra[p] = Y >= (int)Math.Floor(fraDec) + 1;
                var claimM = h.Disabled(p) ? fraM : (int)Math.Round(h.ClaimAge[p] * 12);
                var effClaim = postFra[p] && claimM < fraM ? Math.Min(fraM, claimM + arf[p]) : claimM;
                monthsOwn[p] = Math.Clamp((Y + 1 - claimStart[p]) * 12, 0, 12);
                if (monthsOwn[p] > 0 && h.Pia[p] > 0) { claimed[p] = true; ownMo[p] = h.Pia[p] * SocialSecurity.OwnFactor(h.BirthYear[p], effClaim); }
                // Spousal: from the later of your own filing and the worker's, reduced for your age then (no delayed credits).
                if (h.Married && h.HasPerson[o] && !dead[o] && h.Pia[o] > 0)
                {
                    // Never before 62 (only reachable when the spouse is on SSDI younger; child-in-care benefits aren't modeled).
                    var spStart = Math.Max(Math.Max(claimStart[p], claimStart[o]), birthDec[p] + 62);
                    monthsSp[p] = Math.Clamp((Y + 1 - spStart) * 12, 0, 12);
                    if (monthsSp[p] > 0)
                    {
                        var startM = (int)Math.Round((spStart - birthDec[p]) * 12);
                        if (postFra[p] && startM < fraM) startM = Math.Min(fraM, startM + arf[p]);
                        spMo[p] = SocialSecurity.SpousalExcess(h.Pia[p], h.BirthYear[p], startM, h.Pia[o]);
                    }
                }
            }
            double ssWithheld = 0;
            {
                var gross = new double[2];
                for (var p = 0; p < 2; p++) gross[p] = (ownMo[p] * monthsOwn[p] + spMo[p] * monthsSp[p]) * I;
                var net = (double[])gross.Clone();
                for (var p = 0; p < 2; p++)
                {
                    // SSDI has no retirement earnings test (the pay in the onset year came before entitlement).
                    if (!h.HasPerson[p] || dead[p] || gross[p] <= 0 || postFra[p] || h.Disabled(p)) continue;
                    var earnings = wagesF[p] + Math.Max(0, bizF[p] * 0.9235);
                    if (earnings <= 0 || fed.EarningsTest.Length < 2) continue;
                    var fraDec = birthDec[p] + SocialSecurity.FraMonths(h.BirthYear[p]) / 12.0;
                    var monthsBeforeFra = (int)Math.Clamp(Math.Round((fraDec - Y) * 12), 0, 12);
                    if (monthsBeforeFra <= 0) continue;
                    var monthsPaid = (int)Math.Round(Math.Max(monthsOwn[p], monthsSp[p]));
                    var monthly = (ownMo[p] + spMo[p]) * I;
                    // The grace year is the first year with benefits: no withholding for months not worked.
                    double? grace = (int)Math.Floor(claimStart[p]) == Y || (h.Pia[p] <= 0 && (int)Math.Floor(Math.Max(claimStart[p], claimStart[1 - p])) == Y)
                        ? Math.Max(0, 12 * wfA[p] - (12 - monthsPaid)) : null;
                    var w = SocialSecurity.EarningsTestWithholding(earnings, monthly, monthsPaid, monthsBeforeFra, monthsBeforeFra < 12,
                        fed.EarningsTest[0], fed.EarningsTest[1], grace);
                    if (w <= 0) continue;
                    // Charged to the whole family benefit on the worker's record (POMS RS 02501.095): own benefits first, then
                    // the spouse's spousal benefit on this record. The spouse's own excess earnings reduce only theirs.
                    var fromOwn = Math.Min(w, net[p]);
                    net[p] -= fromOwn;
                    var o = 1 - p;
                    var spOnRecord = h.HasPerson[o] && !dead[o] ? spMo[o] * monthsSp[o] * I : 0;
                    var fromSpouse = Math.Min(w - fromOwn, Math.Min(spOnRecord, net[o]));
                    net[o] -= fromSpouse;
                    ssWithheld += fromOwn + fromSpouse;
                    if (monthly > 0) arf[p] += Math.Min(monthsBeforeFra, (int)Math.Ceiling(fromOwn / monthly - 1e-9));
                }
                for (var p = 0; p < 2; p++)
                {
                    if (!h.HasPerson[p] || dead[p]) continue;
                    var o = 1 - p;
                    var age = p == 0 ? a0 : a1;
                    var surv = dead[o] && age >= 60 ? survMonthly[p] * 12 * I : 0;
                    var monthsPaid = Math.Max(monthsOwn[p], monthsSp[p]);
                    if (surv > net[p]) { ssF[p] = surv; ssShare[p] = fy; }
                    else { ssF[p] = net[p]; ssShare[p] = monthsPaid > 0 ? Math.Min(monthsPaid, 12 * fy) / monthsPaid : fy; }
                }
            }
            var ss = new double[2];
            for (var p = 0; p < 2; p++) ss[p] = ssF[p] * ssShare[p];
            var ssTotal = ss[0] + ss[1];
            var ssFT = ssF[0] + ssF[1];

            // ---- Pensions and annuities ----
            double pensionsF = 0, pensionsTaxableF = 0, guaranteedF = ssFT;
            var pensF = new double[2];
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
                pensionsF += amt;
                pensF[recipient] += s.Taxable ? amt : 0;
                if (s.Taxable) pensionsTaxableF += amt;
                if (s.Guaranteed) guaranteedF += amt;
            }
            var pensions = pensionsF * fy;

            // ---- Healthcare (annual, then the plan year's share) ----
            double health = 0, irmaa = 0, ltc = 0, hsaQual = 0, careGross = 0, carePolicy = 0;
            var irmaaTierYear = 0;
            var premFed = Y <= latest ? fed : baseFed;
            // After the published years Part B grows with healthcare inflation from the latest table.
            var premAdj = Y <= latest ? 1 : H / HL;
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var age = p == 0 ? a0 : a1;
                var ageDec = Y - birthDec[p];
                // Pre-Medicare coverage runs to 65, or to an earlier Medicare start (24 months after SSDI entitlement).
                var before65 = Math.Clamp(Math.Min(65, h.MedicareStartAge[p]) - ageDec, 0, 1);
                var onMedicare = 1 - Math.Clamp(h.MedicareStartAge[p] - ageDec, 0, 1);
                var pre65Frac = Math.Max(0, before65 - Math.Min(wfA[p], before65));
                if (pre65Frac > 0)
                {
                    var cost = h.Pre65 * H * h.HealthFactor;
                    health += cost * pre65Frac;
                    // HSA: out-of-pocket care always; premiums only for COBRA months (IRC 223(d)(2)(C)).
                    var rt = birthDec[p] + h.RetireAge[p];
                    var cobraEnd = Math.Min(rt + h.CobraMonths / 12.0, birthDec[p] + 65);
                    var cobra = Math.Max(0, Math.Min(Y + 1, cobraEnd) - Math.Max(Y, rt));
                    hsaQual += cost * pre65Frac * (1 - h.Pre65PremiumShare) + cost * h.Pre65PremiumShare * Math.Min(cobra, pre65Frac);
                }
                if (onMedicare > 0)
                {
                    var lookT = t - 2;
                    double lookMagi; bool lookJoint;
                    if (lookT >= 0) { lookMagi = magiHist[lookT]; lookJoint = magiJoint[lookT]; }
                    else
                    {
                        var k = t == 0 ? 1 : 0;
                        lookMagi = h.PriorMagi[k]; lookJoint = h.PriorMagiJoint[k];
                        if (double.IsNaN(lookMagi) && t == 1) { lookMagi = magiHist[0]; lookJoint = magiJoint[0]; }
                    }
                    var tier = double.IsNaN(lookMagi) ? 0 : Tax.IrmaaTier(fed, lookJoint, lookMagi);
                    irmaaTierYear = Math.Max(irmaaTierYear, tier);
                    var prem = Tax.MedicareAnnual(premFed, tier) * premAdj * h.HealthFactor * onMedicare;
                    var basePrem = Tax.MedicareAnnual(premFed, 0) * premAdj * h.HealthFactor * onMedicare;
                    var extras = h.MedExtras * H * h.HealthFactor * onMedicare;
                    irmaa += prem - basePrem;
                    health += prem + extras;
                    // HSA: Part B/D and Advantage premiums and out-of-pocket care, not Medigap (IRC 213(d), 223(d)(2)(C)(iv)).
                    hsaQual += prem + extras * (1 - h.MedigapShare);
                }
                // Long-term care (nursing home or at home): the cost grows with healthcare inflation; the policy pays its
                // daily benefit (CPI-indexed) up to the cost, per person in care.
                foreach (var l in h.Care)
                {
                    if (l.Person != p || age < l.Age || age >= l.Age + l.Years) continue;
                    var gross = l.Annual * H;
                    var paid = Math.Min(gross, h.LtcPolicyAnnual * I);
                    careGross += gross; carePolicy += paid; ltc += gross - paid;
                }
            }
            var healthAnnual = health;
            health *= fy; irmaa *= fy; ltc *= fy; hsaQual *= fy; careGross *= fy; carePolicy *= fy;

            // ---- Spending ----
            var oneLeft = h.Married && !(alive0 && alive1);
            var survF = oneLeft ? h.SurvivorPct : 1;
            var spendAge = alive0 ? a0 : a1;
            double essentialA, discretionary;
            if (h.Budget is { } bud)
            {
                // The budget: each item's own survivor share; health items grow with healthcare inflation (H). A what-if
                // that changed the spending numbers scales it (an empty side gets the number as a flat amount).
                double sE = bud.RefE > 0 ? h.Essential / bud.RefE : 1, sD = bud.RefD > 0 ? h.Discretionary / bud.RefD : 1;
                double aE = bud.RefE > 0 ? 0 : h.Essential, aD = bud.RefD > 0 ? 0 : h.Discretionary;
                essentialA = ((oneLeft ? bud.EcS[t] : bud.Ec[t]) * I + (oneLeft ? bud.EhS[t] : bud.Eh[t]) * H) * sE + aE * I * survF;
                discretionary = (((oneLeft ? bud.DcS[t] : bud.Dc[t]) * I + (oneLeft ? bud.DhS[t] : bud.Dh[t]) * H) * sD + aD * I * survF) * discMult * fy;
            }
            else
            {
                essentialA = h.Essential * I * survF;
                discretionary = h.Discretionary * I * discMult * Math.Pow(1 - h.DiscDecline, Math.Max(0, spendAge - 75)) * survF * fy;
            }
            var essential = essentialA * fy;
            var goalsE = h.GoalEssential[t] * I + h.Extra[t] * I;
            var goalsD = h.GoalDisc[t] * I;
            var givingF = h.Giving * I;
            // Debts amortize month by month (12 payments a year; the first plan year pays its remaining months, e.g. 1
            // from Dec 6). A loan's payment stops once it's paid off; a payment that doesn't cover the interest lets the
            // balance grow.
            double debtPay = 0;
            var payMonths = fy >= 1 ? 12 : (int)Math.Round(12 * fy);
            for (var i = 0; i < debt.Length; i++)
            {
                if (debt[i] <= 0) continue;
                var d = h.Debts[i];
                for (var m = 0; m < payMonths && debt[i] > 0; m++)
                {
                    var interest = debt[i] * d.Rate / 12;
                    var pay = Math.Min(debtMo[i], debt[i] + interest);
                    debt[i] = Math.Max(0, debt[i] + interest - pay);
                    debtPay += pay;
                }
            }

            // ---- RMDs and QCDs (the whole year's, of which the plan year carries its share) ----
            double rmd0F = 0, rmd1F = 0, qcd0F = 0, qcd1F = 0;
            if (alive0 && a0 >= h.RmdAge[0]) rmd0F = pre0 / Tables.RmdDivisor(a0);
            if (alive1 && a1 >= h.RmdAge[1]) rmd1F = pre1 / Tables.RmdDivisor(a1);
            var givingLeftF = givingF;
            if (h.UseQcd && givingF > 0)
            {
                bool Eligible(int p, int age) => age > 70 || (age == 70 && h.BirthMonth[p] <= 6);
                if (alive0 && Eligible(0, a0)) { qcd0F = Math.Min(Math.Min(givingLeftF, fed.QcdLimit), pre0); givingLeftF -= qcd0F; }
                if (alive1 && Eligible(1, a1)) { qcd1F = Math.Min(Math.Min(givingLeftF, fed.QcdLimit), pre1); givingLeftF -= qcd1F; }
                rmd0F = Math.Max(rmd0F, qcd0F); rmd1F = Math.Max(rmd1F, qcd1F);
            }
            double rmd0 = rmd0F * fy, rmd1 = rmd1F * fy, qcd0 = qcd0F * fy, qcd1 = qcd1F * fy;
            var giving = givingF * fy;
            var givingLeft = givingLeftF * fy;
            var rmdCash0 = rmd0 - qcd0; var rmdCash1 = rmd1 - qcd1;
            double rmdCashF0 = rmd0F - qcd0F, rmdCashF1 = rmd1F - qcd1F;
            double p0 = pre0 - rmd0, p1 = pre1 - rmd1; // pre-tax left after RMD

            // ---- Business / property sale ----
            double saleProceeds = 0, saleGain = 0, salePayoff = 0, homeBought = 0, homeLoan = 0, homeOut = 0;
            for (var i = 0; i < illV.Length; i++)
                if (h.Illiquids[i].SaleYear == Y && illV[i] > 0)
                {
                    // The gain is on the price; the loan on the property is paid off from the proceeds first (an
                    // underwater loan keeps its remainder and its payments).
                    var proceeds = illV[i];
                    var gainHere = Math.Max(0, illV[i] - illB[i]);
                    // Main home: the §121 exclusion ($500k on a joint return while both are alive, else $250k).
                    if (h.Illiquids[i].PrimaryHome) gainHere = Math.Max(0, gainHere - Section121.Exclusion(h.Married && alive0 && alive1));
                    saleGain += gainHere; illV[i] = 0;
                    for (var j = 0; j < debt.Length; j++)
                        if (h.Debts[j].Asset == i && debt[j] > 0) { var payoff = Math.Min(debt[j], proceeds); debt[j] -= payoff; proceeds -= payoff; salePayoff += payoff; }
                    // The next home: priced in today's dollars grown by this path's inflation (like a goal), bought with the
                    // new mortgage and the proceeds; what the proceeds don't cover is drawn like a goal. It's a property
                    // from now on (basis = price) and its mortgage amortizes from next year.
                    foreach (var pu in h.Purchases)
                    {
                        if (pu.Sold != i) continue;
                        var price = pu.Price * I;
                        var loan = Math.Min(price, pu.Loan * I);
                        illV[pu.Home] = price; illB[pu.Home] = price;
                        if (pu.Debt >= 0 && loan > 0) { debt[pu.Debt] = loan; debtMo[pu.Debt] = Loans.Payment(loan, pu.Rate, pu.Months); }
                        else loan = 0;
                        var down = price - loan;
                        var fromSale = Math.Min(down, proceeds);
                        proceeds -= fromSale; homeOut += down - fromSale;
                        homeBought += price; homeLoan += loan;
                    }
                    saleProceeds += proceeds;
                }

            // ---- Investment income inside the taxable account (annual rate on today's balance) ----
            var qualYieldF = taxable * (wT[0] * h.Yield[0] + wT[1] * h.Yield[1]);
            var bondIntF = taxable * wT[2] * h.Yield[2];
            var intYieldF = bondIntF + cash * Math.Max(0, rCash);

            var need = essential + goalsE + discretionary + goalsD + givingLeft + health + ltc + debtPay + employeeOut + homeOut;
            var inHand = wagesC + bizC + ssTotal + pensions + rmdCash0 + rmdCash1;
            var retired = !anyWorking;
            var cashTarget = h.BucketYears > 0 && retired ? h.BucketYears * Math.Max(0, essentialA + healthAnnual - guaranteedF) : 0;
            var downYearCash = h.BucketYears > 0 && lastStock < 0;
            var convFixed = 0.0;
            var hasFixed = h.ConvByYear.TryGetValue(Y, out convFixed);
            var convEligible = hasFixed || (h.Conversion != "none" && Y >= h.ConvStartYear && Y <= h.ConvEndYear);

            // ---- Solve taxes ↔ withdrawals ----
            var T = effRate * Math.Max(0, inHand - ssTotal) + payroll;
            double wCash = 0, wTax = 0, wPre0 = 0, wPre1 = 0, wRoth0 = 0, wRoth1 = 0, wHsa = 0, wHsaNq = 0, gain = 0, conv = 0, conv0 = 0, conv1 = 0, shortfall = 0;
            double convTax = 0, fedCash = 0, coCash = 0, penalty = 0;
            TaxResult tr = default;
            TaxInput xf = default;
            var ordBase = 0.0;
            for (var it = 0; it < Iterations; it++)
            {
                var gap = need + T - inHand;
                wCash = wTax = wPre0 = wPre1 = wRoth0 = wRoth1 = wHsa = wHsaNq = 0; shortfall = 0;
                if (gap > 0)
                {
                    var left = gap;
                    double Take(ref double from, double avail, double want) { var x = Math.Min(Math.Max(0, avail), want); from += x; return want - x; }
                    // HSA pays qualified healthcare first (tax-free).
                    var hx = Math.Min(Math.Min(hsa, hsaQual + ltc), left);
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
                            var room = Math.Max(0, top - ordBase) * fy;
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
                    // Last resort: HSA money for non-medical spending is taxable (and 20% penalty before 65).
                    left = Take(ref wHsaNq, hsa - wHsa, left);
                    wHsa += wHsaNq;
                    shortfall = Math.Max(0, left);
                }
                gain = taxable > 0 ? wTax * Math.Max(0, 1 - basis / taxable) : 0;
                var youngest = Math.Min(alive0 ? a0 : 200, alive1 ? a1 : 200);
                penalty = youngest < 65 ? 0.2 * wHsaNq : 0;

                // The whole tax year: regular income at full-year rates, portfolio draws annualized from the plan year,
                // then the one-shot items (a sale, the conversion).
                TaxInput x = default;
                x.Year = Y; x.Joint = joint; x.HasP2 = joint;
                var pensionLike0 = pensF[0] + wPre0 * aw + rmdCashF0;
                var pensionLike1 = pensF[1] + wPre1 * aw + rmdCashF1;
                x.Ordinary = wagesFT - dPreF - hsaCF - iraPreF + bizFT - bpFT - seTaxFT / 2 + pensionsTaxableF + (wPre0 + wPre1) * aw
                             + rmdCashF0 + rmdCashF1 + intYieldF + wHsaNq * aw;
                x.Qualified = qualYieldF + gain * aw;
                x.SocialSecurity = ssFT;
                x.InvestmentIncome = intYieldF + qualYieldF + gain * aw;
                x.Itemized = h.OtherItemized * I;
                x.Charitable = givingLeftF;
                SetPeople(ref x, h, alive0, alive1, a0, a1, pensionLike0, pensionLike1, ssF, qbi, w2F);
                var xb = x;
                var xs = x;
                xs.Qualified += saleGain; xs.InvestmentIncome += saleGain;
                conv = conv0 = conv1 = 0;
                var rS = Tax.Compute(xs, fed, co);
                if (convEligible)
                {
                    var avail = Math.Max(0, p0 - wPre0) + Math.Max(0, p1 - wPre1);
                    var share0 = avail > 0 ? Math.Max(0, p0 - wPre0) / avail : 0;
                    double target;
                    if (hasFixed) target = convFixed * I;
                    else if (h.Conversion == "fixed") target = h.ConvAmount * I;
                    else
                    {
                        // Largest conversion whose final ordinary taxable income stays within the bracket (and, for the IRMAA
                        // strategy, whose MAGI stays under the tier less a margin), on the full calculation: Social Security
                        // taxation, the senior-deduction phase-out and gains stacked on top all move with the conversion.
                        var top = Tax.BracketTop(fed.Ordinary(joint), h.ConvBracket);
                        var limitMagi = double.PositiveInfinity;
                        if (h.Conversion == "irmaa" && Math.Max(alive0 ? a0 : 0, alive1 ? a1 : 0) >= 63)
                        {
                            var thresholds = fed.Irmaa(joint);
                            limitMagi = h.IrmaaMaxTier < thresholds.Length ? thresholds[h.IrmaaMaxTier] - IrmaaMargin * I : double.PositiveInfinity;
                        }
                        var xsLocal = xs;
                        target = Tax.MaxWithin(c =>
                        {
                            var y = WithConversion(xsLocal, c, share0, alive0, alive1);
                            var r = Tax.Compute(y, fed, co);
                            return Math.Max(r.OrdinaryTaxable - top, r.Magi - limitMagi);
                        }, avail, 1);
                    }
                    conv = Math.Min(Math.Max(0, target), avail);
                    if (conv > 0) { conv0 = conv * share0; conv1 = conv - conv0; }
                }
                xf = conv > 0 ? WithConversion(xs, conv, conv > 0 ? conv0 / conv : 0, alive0, alive1) : xs;
                tr = Tax.Compute(xf, fed, co);
                convTax = tr.Total - rS.Total;
                if (fy < 1)
                {
                    var tb = Tax.Compute(xb, fed, co);
                    fedCash = fy * tb.Federal + (tr.Federal - tb.Federal);
                    coCash = fy * tb.Colorado + (tr.Colorado - tb.Colorado);
                }
                else { fedCash = tr.Federal; coCash = tr.Colorado; }
                ordBase = tr.OrdinaryTaxable - (wPre0 + wPre1) * aw - conv;
                T = fedCash + coCash + payroll + penalty;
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

            // ---- Guardrails (Guyton-Klinger on the discretionary part; annual rates) ----
            var portfolioDraw = Math.Max(0, wTax + wPre0 + wPre1 + wRoth0 + wRoth1 + wCash + wHsa) * aw;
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
            if (retired) { spendTotal += (essential + discretionary) * aw / I; spendYears++; }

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
            double G(double[] w) { var g = 1 + w[0] * rUs + w[1] * rIntl + w[2] * rBond + w[3] * rCash; return fy < 1 ? Math.Pow(Math.Max(0, g), fy) : g; }
            taxable *= G(wT); basis += (qualYieldF + bondIntF) * fy; // dividends and interest are reinvested after tax
            basis = Math.Clamp(basis, 0, taxable);
            pre0 *= G(wP); pre1 *= G(wP); roth0 *= G(wR); roth1 *= G(wR); hsa *= G(wH);
            cash *= fy < 1 ? Math.Pow(1 + rCash, fy) : 1 + rCash;
            for (var i = 0; i < illV.Length; i++) illV[i] *= fy < 1 ? Math.Pow(1 + h.Illiquids[i].Growth, fy) : 1 + h.Illiquids[i].Growth;
            lastStock = rUs;
            magiHist[t] = tr.Magi;
            magiJoint[t] = joint;
            var taxEff = wagesC + bizC + pensions + rmdCash0 + rmdCash1 + wPre0 + wPre1 + conv;
            effRate = taxEff > 0 ? Math.Clamp((fedCash + coCash) / taxEff, 0, 0.5) : 0.1;

            res.LifetimeTaxReal += T / I;
            res.LifetimeIrmaaReal += irmaa / I;
            ssLifetime += ssTotal / I;

            if (record)
                res.Rows!.Add(new YearRow
                {
                    Year = Y, Ages = h.HasPerson[1] ? [a0, a1] : [a0], Alive = h.HasPerson[1] ? [alive0, alive1] : [alive0], Index = I, Fraction = fy,
                    Wages = wagesC, Business = bizC, SsPrimary = ss[0], SsSpouse = ss[1], SsWithheld = ssWithheld * fy, Pensions = pensions,
                    Rmd = rmd0 + rmd1, Qcd = qcd0 + qcd1, RmdFull = rmd0F + rmd1F, QcdFull = qcd0F + qcd1F,
                    WdTaxable = wTax, WdPretax = wPre0 + wPre1, WdRoth = wRoth0 + wRoth1, WdHsa = wHsa, WdCash = wCash, Conversion = conv, ConversionTax = convTax,
                    Contributions = employeeOut + match, Essential = essential, Discretionary = discretionary, Goals = goalsE + goalsD + homeOut, Giving = giving,
                    Healthcare = health, Irmaa = irmaa, Ltc = ltc, CareCost = careGross, CarePolicy = carePolicy, Debt = debtPay, SaleLoanPayoff = salePayoff, SaleProceeds = saleProceeds, HomePurchase = homeBought, HomeLoan = homeLoan, HomeFromSavings = homeOut, FederalTax = fedCash, StateTax = coCash, PayrollTax = payroll + penalty,
                    TotalTax = T, Agi = tr.Agi, Magi = tr.Magi, TaxableIncome = tr.TaxableIncome, QbiDeduction = tr.QbiDeduction,
                    Bracket = tr.TaxableIncome > 0 ? tr.MarginalRate : 0, IrmaaTier = irmaaTierYear, GainsRealized = gain + saleGain,
                    EndTaxable = taxable, EndBasis = basis, EndPretax = pre0 + pre1, EndRoth = roth0 + roth1, EndHsa = hsa, EndCash = cash,
                    EndIlliquid = illV.Sum(), EndDebt = debt.Sum(), Shortfall = shortfall, SpendingMultiplier = discMult, StockShare = stockShare,
                    BracketRoomAfter = tr.BracketRoom == double.MaxValue ? 0 : tr.BracketRoom,
                    TaxIn = xf, Fed = fed,
                });

            I *= fy < 1 ? Math.Pow(1 + infl, fy) : 1 + infl;
            var hInfl = 1 + infl + (h.HealthInfl - h.InflMean);
            H *= fy < 1 ? Math.Pow(Math.Max(0.5, hInfl), fy) : hInfl;
            if (keepWealth) res.WealthReal![t] = (float)((taxable + cash + pre0 + pre1 + roth0 + roth1 + hsa) / I);

            // ---- Deaths at the end of the year ----
            var bothAlive = alive0 && alive1;
            for (var p = 0; p < 2; p++)
            {
                if (!h.HasPerson[p] || dead[p]) continue;
                var age = p == 0 ? a0 : a1;
                if (age < h.DeathAge[p]) continue;
                dead[p] = true;
                var o = 1 - p;
                if (h.HasPerson[o] && !dead[o])
                {
                    // Spousal rollover: the survivor treats the IRAs as their own.
                    if (p == 0) { pre1 += pre0; pre0 = 0; roth1 += roth0; roth0 = 0; } else { pre0 += pre1; pre1 = 0; roth0 += roth1; roth1 = 0; }
                    // Step-up in basis (IRC 1014): the decedent's half of joint accounts (2040(b)) and all of the decedent's
                    // own taxable accounts; the survivor's own accounts keep their basis. Shares by owner at the start
                    // (unrealized gains assumed spread in proportion to value). Everything is the survivor's afterwards.
                    if (h.Married && bothAlive)
                    {
                        var own = h.TaxableByOwner;
                        var tot = own[0] + own[1] + own[2];
                        var stepShare = tot > 0 ? (0.5 * own[2] + own[p]) / tot : 0.5;
                        basis += stepShare * Math.Max(0, taxable - basis);
                        for (var i = 0; i < illV.Length; i++) illB[i] += 0.5 * Math.Max(0, illV[i] - illB[i]);
                    }
                    var oAge = o == 0 ? a0 : a1;
                    var fraM = SocialSecurity.FraMonths(h.BirthYear[p]);
                    var claimM = h.Disabled(p) ? fraM : (int)Math.Round(h.ClaimAge[p] * 12);
                    var effClaim = claimM < fraM ? Math.Min(fraM, claimM + arf[p]) : claimM;
                    survMonthly[o] = h.Pia[p] <= 0 ? 0 : SocialSecurity.Survivor(h.Pia[p], h.BirthYear[p], claimed[p], effClaim, age * 12,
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

    /// <summary>A tax input with <paramref name="c"/> converted to Roth (<paramref name="share0"/> of it from the primary's IRA).</summary>
    public static TaxInput WithConversion(TaxInput x, double c, double share0, bool alive0, bool alive1)
    {
        x.Ordinary += c;
        if (alive0 && alive1) { x.P1.PensionIncome += c * share0; x.P2.PensionIncome += c * (1 - share0); }
        else x.P1.PensionIncome += c;
        return x;
    }

    private static void SetPeople(ref TaxInput x, Household h, bool alive0, bool alive1, int a0, int a1, double pen0, double pen1, double[] ss, double[] qbi, double[] w2)
    {
        TaxPerson P(int p, int age, double pen, double s) => new()
        {
            Age = age, PensionIncome = pen, SocialSecurity = s, Qbi = qbi[p], Sstb = h.BusinessSstb[p],
            W2Wages = w2[p],
        };
        if (alive0)
        {
            x.P1 = P(0, a0, pen0, ss[0]);
            if (alive1) x.P2 = P(1, a1, pen1, ss[1]);
        }
        else
        {
            x.P1 = P(1, a1, pen0 + pen1, ss[0] + ss[1]);
            x.P1.Qbi = qbi[0] + qbi[1]; x.P1.W2Wages = w2[0] + w2[1];
        }
    }
}
