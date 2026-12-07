namespace SideCarTasks.Retirement;

/// <summary>
/// Social Security rules (unit tested; ssa.gov): full retirement age by birth year, the early-claiming reduction
/// (5/9 of 1% a month for the first 36 months, 5/12 of 1% beyond), delayed retirement credits (2/3 of 1% a month,
/// 8% a year, to 70), spousal benefits (up to 50% of the worker's PIA, reduced 25/36 of 1% a month for 36 months and
/// 5/12 beyond, no delayed credits, only once the worker has filed), survivor benefits (100% of PIA plus delayed credits,
/// reduced for the survivor's early age down to 71.5% at 60, then capped by the widow(er)'s limit) and the earnings test.
/// Benefits here are monthly in today's dollars; the projection adds COLAs.
/// </summary>
public static class SocialSecurity
{
    /// <summary>Full retirement age in months (66 = 792) for a birth year (SSA: born 1960 or later → 67).</summary>
    public static int FraMonths(int birthYear) => birthYear switch
    {
        <= 1937 => 65 * 12,
        <= 1942 => 65 * 12 + (birthYear - 1937) * 2,
        <= 1954 => 66 * 12,
        <= 1959 => 66 * 12 + (birthYear - 1954) * 2,
        _ => 67 * 12,
    };

    /// <summary>Survivor full retirement age in months (one year earlier birth-year schedule; 67 for born 1962+).</summary>
    public static int SurvivorFraMonths(int birthYear) => FraMonths(birthYear - 2);

    /// <summary>Own retirement benefit as a fraction of PIA when claimed at <paramref name="claimMonths"/> (age in months).</summary>
    public static double OwnFactor(int birthYear, int claimMonths)
    {
        var fra = FraMonths(birthYear);
        claimMonths = Math.Clamp(claimMonths, 62 * 12, 70 * 12);
        if (claimMonths >= fra) return 1 + (claimMonths - fra) * (2.0 / 3.0 / 100.0);
        var early = fra - claimMonths;
        return 1 - Math.Min(early, 36) * (5.0 / 9.0 / 100.0) - Math.Max(0, early - 36) * (5.0 / 12.0 / 100.0);
    }

    /// <summary>Spousal benefit as a fraction of the worker's PIA when the spouse starts it at <paramref name="startMonths"/>
    /// (0.5 at full retirement age or later; no delayed credits).</summary>
    public static double SpousalFactor(int birthYear, int startMonths)
    {
        var fra = FraMonths(birthYear);
        startMonths = Math.Clamp(startMonths, 62 * 12, 70 * 12);
        if (startMonths >= fra) return 0.5;
        var early = fra - startMonths;
        return 0.5 * (1 - Math.Min(early, 36) * (25.0 / 36.0 / 100.0) - Math.Max(0, early - 36) * (5.0 / 12.0 / 100.0));
    }

    /// <summary>Monthly benefit of a living person: own benefit plus any spousal excess once the other spouse has filed.
    /// The spousal part is reduced for the age at which it starts: the later of your own filing and the worker's
    /// (<paramref name="spousalStartMonths"/>; defaults to your claim age). A person with no work record (PIA 0) gets the
    /// spousal benefit alone.</summary>
    public static double Benefit(double pia, int birthYear, int claimMonths, double otherPia, int otherFiledFlag, int? spousalStartMonths = null)
    {
        var own = pia > 0 ? pia * OwnFactor(birthYear, claimMonths) : 0;
        if (otherFiledFlag == 0) return own;
        return own + SpousalExcess(pia, birthYear, spousalStartMonths ?? claimMonths, otherPia);
    }

    /// <summary>The spousal excess (monthly, today's $): half the worker's PIA less your own PIA, reduced for your age in
    /// months when it starts (POMS RS 00615.201 / .202: 25/36 of 1% a month for 36 months, 5/12 of 1% beyond; no delayed
    /// credits).</summary>
    public static double SpousalExcess(double pia, int birthYear, int startMonths, double otherPia)
    {
        var excessPia = 0.5 * otherPia - Math.Max(0, pia);
        if (otherPia <= 0 || excessPia <= 0) return 0;
        return excessPia * (SpousalFactor(birthYear, startMonths) / 0.5);
    }

    /// <summary>
    /// The survivor benefit (monthly, today's $) from a deceased spouse (POMS RS 00615.300-.320). The widow(er)'s
    /// benefit starts from 100% of the deceased's PIA, plus delayed credits if they claimed after full retirement age (or
    /// died after it without claiming: credits earned to death). It's reduced for the survivor's own age if taken before
    /// their survivor FRA (to 71.5% at 60). Then, if the deceased had claimed early, the widow(er)'s limit (RIB-LIM, RS
    /// 00615.320) caps it at the larger of the deceased's actual reduced benefit and 82.5% of PIA — the cap applies after
    /// the age reduction, never on top of it.
    /// </summary>
    public static double Survivor(double deceasedPia, int deceasedBirthYear, bool deceasedClaimed, int deceasedClaimMonths, int deceasedDeathMonths,
        int survivorBirthYear, int survivorAgeMonths)
    {
        if (deceasedPia <= 0 || survivorAgeMonths < 60 * 12) return 0;
        var fra = FraMonths(deceasedBirthYear);
        double full, limit = double.PositiveInfinity;
        if (deceasedClaimed)
        {
            var actual = deceasedPia * OwnFactor(deceasedBirthYear, deceasedClaimMonths);
            if (actual >= deceasedPia) full = actual;               // claimed at or after FRA: PIA + delayed credits
            else { full = deceasedPia; limit = Math.Max(actual, 0.825 * deceasedPia); }
        }
        else full = deceasedDeathMonths <= fra ? deceasedPia : deceasedPia * OwnFactor(deceasedBirthYear, Math.Min(deceasedDeathMonths, 70 * 12));
        var sfra = SurvivorFraMonths(survivorBirthYear);
        var factor = 1.0;
        if (survivorAgeMonths < sfra)
        {
            // Linear reduction from 100% at survivor FRA to 71.5% at 60.
            var span = sfra - 60 * 12;
            factor = 1 - 0.285 * (sfra - survivorAgeMonths) / span;
        }
        return Math.Min(full * factor, limit);
    }

    /// <summary>
    /// Social Security earnings test (20 CFR 404.415-.435; POMS RS 02501): benefits withheld for a year before full
    /// retirement age. Years before the FRA year: $1 for every $2 of earnings over the lower limit. The year you reach
    /// FRA: $1 for every $3 over the higher limit, counting only earnings before the FRA month, and only those months'
    /// benefits can be withheld. In the grace year (the first year with a non-service month) nothing is withheld for
    /// months you don't work. Returns the amount withheld (≤ the benefits it can come from).
    /// </summary>
    /// <param name="earnings">Wages + net self-employment earnings for the whole year.</param>
    /// <param name="monthlyBenefit">The monthly benefit subject to withholding.</param>
    /// <param name="monthsPaid">Months of the year with a benefit (claimed months).</param>
    /// <param name="monthsBeforeFra">Months of the year before the FRA month (12 if FRA is in a later year, 0 after it).</param>
    /// <param name="fraYear">This is the year FRA is reached.</param>
    /// <param name="graceServiceMonths">Grace year: claimed months before FRA in which you work (null = not the grace year).</param>
    public static double EarningsTestWithholding(double earnings, double monthlyBenefit, int monthsPaid, int monthsBeforeFra, bool fraYear,
        double lowerLimit, double fraYearLimit, double? graceServiceMonths = null)
    {
        if (monthlyBenefit <= 0 || monthsPaid <= 0 || monthsBeforeFra <= 0 || earnings <= 0) return 0;
        // Benefits paid in months before FRA (the claimed months are the last months of the year).
        var monthsSubject = Math.Max(0, Math.Min(monthsPaid, monthsBeforeFra - (12 - monthsPaid)));
        if (monthsSubject <= 0) return 0;
        double excess;
        if (fraYear) excess = Math.Max(0, earnings * monthsBeforeFra / 12.0 - fraYearLimit) / 3;
        else excess = Math.Max(0, earnings - lowerLimit) / 2;
        var cap = monthlyBenefit * monthsSubject;
        if (graceServiceMonths is { } gm) cap = Math.Min(cap, monthlyBenefit * Math.Clamp(gm, 0, monthsSubject));
        return Math.Min(excess, cap);
    }

    /// <summary>PIA estimate from steady current earnings (when the statement isn't entered): AIME = capped earnings / 12
    /// (assumes a career at about today's real earnings for 35 years), then the bend-point formula 90/32/15%.</summary>
    public static double EstimatePia(double annualEarnings, FederalYear f, double careerFraction = 1.0)
    {
        var aime = Math.Min(annualEarnings, f.WageBase) / 12 * Math.Clamp(careerFraction, 0, 1);
        var b1 = f.BendPoints.Length > 0 ? f.BendPoints[0] : 1286;
        var b2 = f.BendPoints.Length > 1 ? f.BendPoints[1] : 7749;
        return 0.9 * Math.Min(aime, b1) + 0.32 * Math.Max(0, Math.Min(aime, b2) - b1) + 0.15 * Math.Max(0, aime - b2);
    }
}
