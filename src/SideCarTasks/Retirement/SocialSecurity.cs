namespace SideCarTasks.Retirement;

/// <summary>
/// Social Security rules (unit tested; ssa.gov): full retirement age by birth year, the early-claiming reduction
/// (5/9 of 1% a month for the first 36 months, 5/12 of 1% beyond), delayed retirement credits (2/3 of 1% a month,
/// 8% a year, to 70), spousal benefits (up to 50% of the worker's PIA, reduced 25/36 of 1% a month for 36 months and
/// 5/12 beyond, no delayed credits, only once the worker has filed) and survivor benefits (the deceased's benefit, at
/// least 82.5% of PIA if they claimed early, reduced for the survivor's own early age down to 71.5% at 60).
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

    /// <summary>Monthly benefit of a living person: own benefit plus any spousal excess once the other spouse has filed.</summary>
    public static double Benefit(double pia, int birthYear, int claimMonths, double otherPia, int otherFiledFlag)
    {
        var own = pia * OwnFactor(birthYear, claimMonths);
        if (otherFiledFlag == 0 || otherPia <= 0) return own;
        // Spousal excess: half the other's PIA less your own PIA, reduced for your age when it starts (claim age).
        var excessPia = 0.5 * otherPia - pia;
        if (excessPia <= 0) return own;
        var reduced = excessPia * (SpousalFactor(birthYear, claimMonths) / 0.5);
        return own + reduced;
    }

    /// <summary>
    /// The survivor benefit (monthly, today's $) from a deceased spouse. <paramref name="deceasedClaimed"/>: they had
    /// claimed at <paramref name="deceasedClaimMonths"/>; otherwise they died at <paramref name="deceasedDeathMonths"/>
    /// before claiming (delayed credits earned up to death, or 100% of PIA if before their FRA). Reduced if the survivor
    /// takes it before their survivor FRA (to 71.5% at 60).
    /// </summary>
    public static double Survivor(double deceasedPia, int deceasedBirthYear, bool deceasedClaimed, int deceasedClaimMonths, int deceasedDeathMonths,
        int survivorBirthYear, int survivorAgeMonths)
    {
        double basis;
        if (deceasedClaimed)
        {
            var actual = deceasedPia * OwnFactor(deceasedBirthYear, deceasedClaimMonths);
            basis = Math.Max(actual, 0.825 * deceasedPia); // RIB-LIM widow(er)'s limit
            if (actual >= deceasedPia) basis = actual;
        }
        else
        {
            var fra = FraMonths(deceasedBirthYear);
            basis = deceasedDeathMonths <= fra ? deceasedPia : deceasedPia * OwnFactor(deceasedBirthYear, Math.Min(deceasedDeathMonths, 70 * 12));
        }
        if (survivorAgeMonths < 60 * 12) return 0;
        var sfra = SurvivorFraMonths(survivorBirthYear);
        if (survivorAgeMonths >= sfra) return basis;
        // Linear reduction from 100% at survivor FRA to 71.5% at 60.
        var span = sfra - 60 * 12;
        var early = sfra - survivorAgeMonths;
        var factor = 1 - 0.285 * early / span;
        return basis * factor;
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
