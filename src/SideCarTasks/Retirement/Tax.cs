namespace SideCarTasks.Retirement;

/// <summary>One person's slice of the household's income for Colorado's retirement subtraction.</summary>
public struct TaxPerson
{
    public int Age;
    /// <summary>Pension, annuity and IRA / 401(k) distributions (incl. RMDs and Roth conversions) that are federally taxable.</summary>
    public double PensionIncome;
    /// <summary>Gross Social Security benefits for the year.</summary>
    public double SocialSecurity;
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
    /// <summary>Itemized deductions (0 = take the standard deduction).</summary>
    public double Itemized;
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
    public double Deduction;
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
/// taxable part (Pub. 915 worksheet), standard deduction with the 65+ additions and the 2025-2028 senior deduction
/// (or itemized), ordinary brackets with qualified dividends / long-term gains stacked on top at 0/15/20%, and the
/// 3.8% NIIT. Colorado: the flat rate (graduated from 2027) on federal taxable income less the pension / annuity subtraction (per person
/// 55-64 and 65+) and the Social Security subtraction.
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
        var standard = StandardDeduction(f, joint, count65, r.Magi);
        var itemized = x.Itemized > 0 ? x.Itemized + SeniorDeduction(f, joint, count65, r.Magi) : 0;
        r.Deduction = Math.Max(standard, itemized);
        r.TaxableIncome = Math.Max(0, r.Agi - r.Deduction);
        var qualified = Math.Min(Math.Max(0, x.Qualified), r.TaxableIncome);
        r.OrdinaryTaxable = r.TaxableIncome - qualified;
        r.OrdinaryTax = Ordinary(r.OrdinaryTaxable, f.Ordinary(joint), out r.MarginalRate, out r.BracketRoom);
        // Qualified income sits on top of ordinary: the part below the 0% top is free, then 15% to the 15% top, then 20%.
        var lt = f.Ltcg(joint);
        var start = r.OrdinaryTaxable;
        var end = r.TaxableIncome;
        var at0 = Math.Max(0, Math.Min(end, lt[0]) - start);
        var at15 = Math.Max(0, Math.Min(end, lt[1]) - Math.Max(start, lt[0]));
        var at20 = Math.Max(0, end - Math.Max(start, lt[1]));
        r.QualifiedTax = at15 * 0.15 + at20 * 0.20;
        r.LtcgRate = end > lt[1] ? 0.20 : end > lt[0] ? 0.15 : 0;
        _ = at0;
        var niitThreshold = joint ? f.NiitMfj : f.NiitSingle;
        r.Niit = f.NiitRate * Math.Max(0, Math.Min(Math.Max(0, x.InvestmentIncome), r.Magi - niitThreshold));
        r.Federal = r.OrdinaryTax + r.QualifiedTax + r.Niit;
        if (co is not null) r.Colorado = Colorado(x, r, co, out r.ColoradoTaxable);
        return r;
    }

    /// <summary>Colorado: flat rate × (federal taxable income − retirement subtractions). Each person 55-64 may subtract
    /// pension / annuity / IRA income and taxable Social Security up to $20,000 ($24,000 at 65+); at 65+ all taxable
    /// Social Security is subtracted on top (and from 55 when AGI is under the threshold), and the cap then covers the rest.</summary>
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
        coTaxable = Math.Max(0, fed.TaxableIncome - sub);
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

    /// <summary>Annual Part B + Part D IRMAA-inclusive premium for one person (Part D base premium is in the profile's
    /// supplemental cost; this is the Part B premium plus the Part D surcharge).</summary>
    public static double MedicareAnnual(FederalYear f, int tier) =>
        12 * (f.IrmaaPartB[Math.Min(tier, f.IrmaaPartB.Length - 1)] + f.IrmaaPartD[Math.Min(tier, f.IrmaaPartD.Length - 1)]);

    /// <summary>Employee payroll tax on wages (Social Security up to the wage base, Medicare, additional Medicare).</summary>
    public static double Payroll(FederalYear f, double wages, bool joint)
    {
        var ss = Math.Min(wages, f.WageBase) * 0.062;
        var med = wages * 0.0145 + Math.Max(0, wages - (joint ? 250000 : 200000)) * 0.009;
        return ss + med;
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
