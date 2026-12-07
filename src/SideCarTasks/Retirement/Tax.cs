namespace SideCarTasks.Retirement;

/// <summary>One person's slice of the household's income for Colorado's retirement subtraction and §199A.</summary>
public struct TaxPerson
{
    public int Age;
    /// <summary>Pension, annuity and IRA / 401(k) distributions (incl. RMDs and Roth conversions) that are federally taxable.</summary>
    public double PensionIncome;
    /// <summary>Gross Social Security benefits for the year.</summary>
    public double SocialSecurity;
    /// <summary>Qualified business income: net profit less the deductible half of SE tax and plan contributions.</summary>
    public double Qbi;
    /// <summary>The business is a specified service trade or business.</summary>
    public bool Sstb;
    /// <summary>W-2 wages the business pays (the §199A wage limit).</summary>
    public double W2Wages;
}

/// <summary>A household's income for one year, as the tax calculation sees it.</summary>
public struct TaxInput
{
    public int Year;
    public bool Joint;
    /// <summary>Ordinary income other than Social Security: wages (after pre-tax deferrals), net business income (after the
    /// deductible half of SE tax), pensions, IRA distributions, conversions, interest, non-qualified dividends.</summary>
    public double Ordinary;
    /// <summary>Qualified dividends and long-term capital gains.</summary>
    public double Qualified;
    /// <summary>Gross Social Security benefits (both spouses).</summary>
    public double SocialSecurity;
    /// <summary>Investment income for the 3.8% NIIT: interest, dividends, capital gains (not IRA distributions or wages).</summary>
    public double InvestmentIncome;
    /// <summary>Itemizable deductions other than charity (state and local taxes, mortgage interest...).</summary>
    public double Itemized;
    /// <summary>Cash gifts to charity this year (not QCDs, which never enter income).</summary>
    public double Charitable;
    /// <summary>The gifts go through a donor-advised fund (no non-itemizer deduction).</summary>
    public bool CharityViaDaf;
    public double TaxExemptInterest;
    public TaxPerson P1;
    public TaxPerson P2;
    /// <summary>Second person present on the return (joint).</summary>
    public bool HasP2;
}

public struct TaxResult
{
    public double Agi;
    public double Magi;               // AGI + tax-exempt interest (IRMAA's MAGI)
    public double TaxableSs;
    public double Deduction;          // standard or itemized, plus the senior deduction and the non-itemizer charity deduction
    public bool Itemizing;
    public double SeniorDeduction;
    public double CharityDeduction;
    public double QbiDeduction;
    public double TaxableIncome;
    public double OrdinaryTaxable;
    public double OrdinaryTax;
    public double QualifiedTax;
    public double Niit;
    public double Federal;
    public double MarginalRate;       // ordinary bracket rate of the last dollar
    public double BracketRoom;        // ordinary income that still fits in the current bracket
    public double LtcgRate;           // rate on the last dollar of gains (0, 0.15, 0.20)
    public double Colorado;
    public double ColoradoTaxable;
    public double Total => Federal + Colorado;
}

/// <summary>
/// Federal and Colorado income tax for a year (unit tested against IRS worked examples). Federal: Social Security's
/// taxable part (Pub. 915 worksheet), standard deduction with the 65+ additions and the 2025-2028 senior deduction, or
/// itemized deductions with the OBBBA charity rules (2026+: non-itemizer cash deduction, 0.5%-of-AGI floor, 2/37
/// limitation in the 37% bracket), the §199A QBI deduction (wage limit and SSTB phase-out over the OBBBA range, $400
/// minimum), ordinary brackets with qualified dividends / long-term gains stacked on top at 0/15/20%, and the 3.8% NIIT.
/// Colorado: the flat rate (graduated from 2027) on federal taxable income plus the QBI addback (AGI over $500k / $1M
/// joint, C.R.S. 39-22-104(3)(o), extended by HB25B-1001), less the pension / annuity subtraction (per person 55-64 and
/// 65+) and the Social Security subtraction.
/// </summary>
public static class Tax
{
    /// <summary>Taxable part of Social Security (Pub. 915 Worksheet 1). <paramref name="otherIncome"/> is AGI without
    /// Social Security plus tax-exempt interest.</summary>
    public static double TaxableSocialSecurity(double benefits, double otherIncome, double baseAmount, double adjustedBase)
    {
        if (benefits <= 0) return 0;
        var provisional = otherIncome + 0.5 * benefits;
        if (provisional <= baseAmount) return 0;
        var half = 0.5 * benefits;
        if (provisional <= adjustedBase) return Math.Min(half, 0.5 * (provisional - baseAmount));
        return Math.Min(0.85 * benefits, 0.85 * (provisional - adjustedBase) + Math.Min(half, 0.5 * (adjustedBase - baseAmount)));
    }

    /// <summary>Tax on ordinary taxable income by the brackets; also the marginal rate and the room left in it.</summary>
    public static double Ordinary(double taxable, double[][] brackets, out double marginal, out double room)
    {
        double tax = 0;
        marginal = brackets[0][1];
        room = brackets.Length > 1 ? brackets[1][0] : double.MaxValue;
        if (taxable <= 0) return 0;
        for (var i = 0; i < brackets.Length; i++)
        {
            var lo = brackets[i][0];
            var hi = i + 1 < brackets.Length ? brackets[i + 1][0] : double.MaxValue;
            if (taxable <= lo + 0.005) break; // landing exactly on a threshold stays in the lower bracket
            var slice = Math.Min(taxable, hi) - lo;
            tax += slice * brackets[i][1];
            marginal = brackets[i][1];
            room = hi == double.MaxValue ? double.MaxValue : hi - taxable;
        }
        return tax;
    }

    /// <summary>The top of the ordinary bracket with this rate (taxable income), or +inf for the top bracket.</summary>
    public static double BracketTop(double[][] brackets, double rate)
    {
        for (var i = 0; i < brackets.Length; i++)
            if (Math.Abs(brackets[i][1] - rate) < 1e-9) return i + 1 < brackets.Length ? brackets[i + 1][0] : double.MaxValue;
        return 0;
    }

    /// <summary>Standard deduction incl. the 65+ additions and (2025-2028) the senior deduction phased out by MAGI.</summary>
    public static double StandardDeduction(FederalYear f, bool joint, int count65, double magi)
    {
        var d = (joint ? f.StdMfj : f.StdSingle) + count65 * (joint ? f.Add65Married : f.Add65Unmarried);
        return d + SeniorDeduction(f, joint, count65, magi);
    }

    /// <summary>The One Big Beautiful Bill Act's senior deduction ($6,000 per person 65+, 2025-2028, reduced by 6% of MAGI
    /// over $75,000 / $150,000 joint). Taken on top of standard or itemized.</summary>
    public static double SeniorDeduction(FederalYear f, bool joint, int count65, double magi)
    {
        if (count65 == 0 || f.Year < f.SeniorFirst || f.Year > f.SeniorLast || f.SeniorAmount <= 0) return 0;
        // Schedule 1-A Part V: 6% of MAGI over the threshold comes off each qualifying person's $6,000.
        var over = Math.Max(0, magi - (joint ? f.SeniorPhaseJoint : f.SeniorPhaseSingle));
        return count65 * Math.Max(0, f.SeniorAmount - over * f.SeniorRate);
    }

    /// <summary>
    /// §199A deduction before the overall taxable-income limit, for one business (IRC 199A(b)(2)-(3), (d)(3)):
    /// 20% of QBI; above the threshold the wage limit (50% of W-2 wages; property basis isn't modeled) phases in over the
    /// range, and an SSTB's QBI and wages phase out over the same range (nothing left above it).
    /// </summary>
    public static double QbiComponent(double qbi, double w2, bool sstb, double taxableBeforeQbi, double threshold, double range)
    {
        if (qbi <= 0) return 0;
        var pct = range > 0 ? Math.Clamp((taxableBeforeQbi - threshold) / range, 0, 1) : taxableBeforeQbi > threshold ? 1 : 0;
        if (sstb) { qbi *= 1 - pct; w2 *= 1 - pct; }
        var tentative = 0.2 * qbi;
        var wageLimit = 0.5 * Math.Max(0, w2);
        if (pct <= 0) return tentative;
        if (pct >= 1) return Math.Min(tentative, wageLimit);
        return tentative - pct * Math.Max(0, tentative - wageLimit);
    }

    public static TaxResult Compute(in TaxInput x, FederalYear f, ColoradoYear? co)
    {
        var r = new TaxResult();
        var joint = x.Joint;
        var ss = joint ? f.SsTaxMfj : f.SsTaxSingle;
        var other = Math.Max(0, x.Ordinary + x.Qualified) + x.TaxExemptInterest;
        r.TaxableSs = TaxableSocialSecurity(x.SocialSecurity, other, ss[0], ss[1]);
        r.Agi = x.Ordinary + x.Qualified + r.TaxableSs;
        r.Magi = r.Agi + x.TaxExemptInterest;
        var count65 = (x.P1.Age >= 65 ? 1 : 0) + (x.HasP2 && x.P2.Age >= 65 ? 1 : 0);
        r.SeniorDeduction = SeniorDeduction(f, joint, count65, r.Magi);
        var standard = (joint ? f.StdMfj : f.StdSingle) + count65 * (joint ? f.Add65Married : f.Add65Unmarried);
        var charity = Math.Max(0, x.Charitable);
        // 170(p): a non-itemizer deducts cash gifts to public charities (not a donor-advised fund) up to $1,000 / $2,000.
        var nonItemizerCharity = x.CharityViaDaf ? 0 : Math.Min(charity, joint ? f.NonItemizerCharityJoint : f.NonItemizerCharitySingle);
        var standardPath = standard + nonItemizerCharity;
        double itemizedPath = 0, itemizedCharity = 0;
        if (x.Itemized > 0 || charity > 0)
        {
            // 170(b)(1)(I): only gifts above 0.5% of AGI count; 170(b)(1)(A): cash gifts up to 60% of AGI.
            itemizedCharity = Math.Min(Math.Max(0, charity - f.CharityFloorPct * Math.Max(0, r.Agi)), 0.6 * Math.Max(0, r.Agi));
            itemizedPath = Math.Max(0, x.Itemized) + itemizedCharity;
            // §68 (2026+): reduce by 2/37 of the lesser of the itemized deductions or taxable income (before §68, plus the
            // itemized deductions) over the start of the 37% bracket — itemized deductions are worth at most 35%.
            if (f.ItemizedCapRate > 0)
            {
                var top = f.Ordinary(joint)[^1];
                var topRate = top[1];
                var over = Math.Max(0, r.Agi - r.SeniorDeduction - top[0]);
                itemizedPath -= (topRate - f.ItemizedCapRate) / topRate * Math.Min(itemizedPath, over);
            }
        }
        r.Itemizing = itemizedPath > standardPath;
        r.CharityDeduction = r.Itemizing ? itemizedCharity : nonItemizerCharity;
        r.Deduction = Math.Max(standardPath, itemizedPath) + r.SeniorDeduction;
        var taxableBeforeQbi = Math.Max(0, r.Agi - r.Deduction);

        // §199A: per business, then limited to 20% of taxable income less net capital gain; $400 minimum (2026+) with
        // at least $1,000 of active QBI.
        var totalQbi = x.P1.Qbi + (x.HasP2 ? x.P2.Qbi : 0);
        if (totalQbi > 0 && (f.QbiThresholdSingle > 0 || f.QbiThresholdJoint > 0))
        {
            var thr = joint ? f.QbiThresholdJoint : f.QbiThresholdSingle;
            var range = joint ? f.QbiRangeJoint : f.QbiRangeSingle;
            var comp = QbiComponent(x.P1.Qbi, x.P1.W2Wages, x.P1.Sstb, taxableBeforeQbi, thr, range)
                     + (x.HasP2 ? QbiComponent(x.P2.Qbi, x.P2.W2Wages, x.P2.Sstb, taxableBeforeQbi, thr, range) : 0);
            var limit = 0.2 * Math.Max(0, taxableBeforeQbi - Math.Max(0, x.Qualified));
            var q = Math.Min(comp, limit);
            if (f.QbiMinimum > 0 && totalQbi >= f.QbiMinimumQbi) q = Math.Max(q, f.QbiMinimum);
            r.QbiDeduction = Math.Min(q, taxableBeforeQbi);
        }
        r.TaxableIncome = Math.Max(0, taxableBeforeQbi - r.QbiDeduction);
        var qualified = Math.Min(Math.Max(0, x.Qualified), r.TaxableIncome);
        r.OrdinaryTaxable = r.TaxableIncome - qualified;
        r.OrdinaryTax = Ordinary(r.OrdinaryTaxable, f.Ordinary(joint), out r.MarginalRate, out r.BracketRoom);
        // Qualified income sits on top of ordinary: the part below the 0% top is free, then 15% to the 15% top, then 20%.
        var lt = f.Ltcg(joint);
        var start = r.OrdinaryTaxable;
        var end = r.TaxableIncome;
        var at15 = Math.Max(0, Math.Min(end, lt[1]) - Math.Max(start, lt[0]));
        var at20 = Math.Max(0, end - Math.Max(start, lt[1]));
        r.QualifiedTax = at15 * 0.15 + at20 * 0.20;
        r.LtcgRate = end > lt[1] ? 0.20 : end > lt[0] ? 0.15 : 0;
        var niitThreshold = joint ? f.NiitMfj : f.NiitSingle;
        r.Niit = f.NiitRate * Math.Max(0, Math.Min(Math.Max(0, x.InvestmentIncome), r.Magi - niitThreshold));
        r.Federal = r.OrdinaryTax + r.QualifiedTax + r.Niit;
        if (co is not null) r.Colorado = Colorado(x, r, co, out r.ColoradoTaxable);
        return r;
    }

    /// <summary>Federal + state tax on the next <paramref name="extra"/> of ordinary (wage-like) income ÷ that amount: the
    /// true marginal rate, including Social Security taxation, deduction phase-outs and QBI.</summary>
    public static double MarginalRateOn(in TaxInput x, FederalYear f, ColoradoYear? co, double extra = 1000)
    {
        var a = Compute(x, f, co);
        var y = x; y.Ordinary += extra;
        return (Compute(y, f, co).Total - a.Total) / extra;
    }

    /// <summary>
    /// The largest amount in [0, <paramref name="max"/>] for which <paramref name="over"/>(amount) ≤ 0, for an
    /// increasing function (e.g. "ordinary taxable income − bracket top" after adding a conversion). Regula falsi with the
    /// Illinois fix, so piecewise-linear tax functions converge in a few evaluations; the answer is never on the wrong side.
    /// </summary>
    public static double MaxWithin(Func<double, double> over, double max, double tolerance = 1)
    {
        if (max <= 0) return 0;
        var glo = over(0);
        if (glo > 0) return 0;
        var ghi = over(max);
        if (ghi <= 0) return max;
        double lo = 0, hi = max;
        var side = 0;
        for (var i = 0; i < 60 && hi - lo > tolerance; i++)
        {
            var c = glo == ghi ? (lo + hi) / 2 : lo + (hi - lo) * (-glo) / (ghi - glo);
            if (!(c > lo + tolerance / 4 && c < hi - tolerance / 4)) c = (lo + hi) / 2;
            var gc = over(c);
            if (gc <= 0) { lo = c; glo = gc; if (side == -1) ghi /= 2; side = -1; }
            else { hi = c; ghi = gc; if (side == 1) glo /= 2; side = 1; }
        }
        return lo;
    }

    /// <summary>Colorado: rate × (federal taxable income + QBI addback − retirement subtractions). Each person 55-64 may
    /// subtract pension / annuity / IRA income and taxable Social Security up to $20,000 ($24,000 at 65+); at 65+ all
    /// taxable Social Security is subtracted on top (and from 55 when AGI is under the threshold), and the cap then covers
    /// the rest.</summary>
    public static double Colorado(TaxInput x, TaxResult fed, ColoradoYear co, out double coTaxable)
    {
        var ssShare1 = x.SocialSecurity > 0 ? x.P1.SocialSecurity / x.SocialSecurity : 0;
        double Sub(TaxPerson p, double taxableSs)
        {
            if (p.Age < 55) return 0;
            var cap = p.Age >= 65 ? co.Pension65 : co.Pension55;
            var lowAgi = fed.Agi <= (x.Joint ? co.SsFull55Joint : co.SsFull55Single);
            var ssFull = p.Age >= co.SsFullFrom || (co.SsFull55Single > 0 && lowAgi);
            return ssFull ? taxableSs + Math.Min(cap, p.PensionIncome) : Math.Min(cap, p.PensionIncome + taxableSs);
        }
        var sub = Sub(x.P1, fed.TaxableSs * ssShare1) + (x.HasP2 ? Sub(x.P2, fed.TaxableSs * (1 - ssShare1)) : 0);
        // C.R.S. 39-22-104(3)(o): add back the whole federal QBI deduction above the AGI line (a cliff).
        var addbackAgi = x.Joint ? co.QbiAddbackAgiJoint : co.QbiAddbackAgiSingle;
        var addback = addbackAgi >= 0 && fed.Agi > addbackAgi ? fed.QbiDeduction : 0;
        coTaxable = Math.Max(0, fed.TaxableIncome + addback - sub);
        // From 2027 (Amendment 87) graduated brackets; before, one flat rate.
        return co.Brackets is { Length: > 0 } b ? Ordinary(coTaxable, b, out _, out _) : coTaxable * co.Rate;
    }

    /// <summary>The IRMAA tier (0 = standard) for a MAGI (from two years before).</summary>
    public static int IrmaaTier(FederalYear f, bool joint, double magi)
    {
        var t = f.Irmaa(joint);
        var tier = 0;
        // Tiers 1-4 start above a threshold; the top tier starts at or above it.
        for (var i = 0; i < t.Length; i++)
            if (i == t.Length - 1 ? magi >= t[i] : magi > t[i]) tier = i + 1;
        return tier;
    }

    /// <summary>MAGI that still fits under the next IRMAA tier (∞ in the top tier).</summary>
    public static double IrmaaHeadroom(FederalYear f, bool joint, double magi)
    {
        var t = f.Irmaa(joint);
        var tier = IrmaaTier(f, joint, magi);
        return tier >= t.Length ? double.PositiveInfinity : Math.Max(0, t[tier] - magi);
    }

    /// <summary>Annual Part B + Part D IRMAA-inclusive premium for one person (Part D base premium is in the profile's
    /// supplemental cost; this is the Part B premium plus the Part D surcharge).</summary>
    public static double MedicareAnnual(FederalYear f, int tier) =>
        12 * (f.IrmaaPartB[Math.Min(tier, f.IrmaaPartB.Length - 1)] + f.IrmaaPartD[Math.Min(tier, f.IrmaaPartD.Length - 1)]);

    /// <summary>Employee payroll tax on one person's wages (6.2% Social Security up to the wage base + 1.45% Medicare).
    /// The 0.9% additional Medicare tax is figured on the return: <see cref="AdditionalMedicare"/>.</summary>
    public static double Payroll(FederalYear f, double wages) => Math.Min(Math.Max(0, wages), f.WageBase) * 0.062 + Math.Max(0, wages) * 0.0145;

    /// <summary>Additional Medicare tax (Form 8959): 0.9% of the household's combined wages over $250,000 joint ($200,000
    /// single), plus 0.9% of self-employment earnings (92.35% of net profit) over the threshold reduced by those wages.
    /// Thresholds aren't indexed; the tax isn't deductible.</summary>
    public static double AdditionalMedicare(FederalYear f, double wages, double seEarnings, bool joint)
    {
        var thr = joint ? f.AddlMedicareJoint : f.AddlMedicareSingle;
        wages = Math.Max(0, wages); seEarnings = Math.Max(0, seEarnings);
        return 0.009 * (Math.Max(0, wages - thr) + Math.Max(0, seEarnings - Math.Max(0, thr - wages)));
    }

    /// <summary>Self-employment tax on net business profit (92.35% × 15.3% up to the wage base less wages already
    /// covered, 2.9% above). Half of it is deductible.</summary>
    public static double SelfEmployment(FederalYear f, double netProfit, double wages)
    {
        if (netProfit <= 0) return 0;
        var se = netProfit * 0.9235;
        var ssPart = Math.Max(0, Math.Min(se, f.WageBase - wages)) * 0.124;
        return ssPart + se * 0.029;
    }
}
