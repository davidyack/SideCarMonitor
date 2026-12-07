namespace SideCarTasks.Retirement;

/// <summary>
/// Survival probabilities for the Social Security claiming analysis: a Gompertz-Makeham law,
/// μ(x) = 0.0004 + B·e^(B(x − M)), fitted to the SSA period life table's remaining life expectancy at 62, 65, 70 and 80
/// (2022 period table, 2025 Trustees Report, ssa.gov/oact/STATS/table4c6.html): men M = 84.9, B = 0.105 (e62 19.9, e65 17.5,
/// e70 13.9, e80 7.9 years); women M = 88.3, B = 0.114 (22.7, 20.1, 16.1, 9.3). Within about 0.1 year of those figures; it
/// smooths the published one-year death probabilities rather than reproducing each one. Health shifts the hazard:
/// below average ×1.6 (about 3 years less at 65), above average ×0.65 (about 3 years more). Each person's table follows
/// their Sex field; when it's blank the primary is treated as male and the spouse as female (<see cref="IsMale"/>).
/// </summary>
public static class Mortality
{
    private const double Makeham = 0.0004;

    public static double HealthFactor(string? health) => health switch { "below" => 1.6, "above" => 0.65, _ => 1.0 };

    private static (double M, double B) Params(bool male) => male ? (84.9, 0.105) : (88.3, 0.114);

    /// <summary>Force of mortality at an exact age.</summary>
    public static double Hazard(double age, bool male, double healthFactor = 1)
    {
        var (m, b) = Params(male);
        return healthFactor * (Makeham + b * Math.Exp(b * (age - m)));
    }

    /// <summary>Probability of living from <paramref name="fromAge"/> to <paramref name="toAge"/> (closed-form integral).</summary>
    public static double Survival(double fromAge, double toAge, bool male, double healthFactor = 1)
    {
        if (toAge <= fromAge) return 1;
        if (toAge >= 120) return 0;
        var (m, b) = Params(male);
        var integral = Makeham * (toAge - fromAge) + (Math.Exp(b * (toAge - m)) - Math.Exp(b * (fromAge - m)));
        return Math.Exp(-healthFactor * integral);
    }

    /// <summary>Remaining life expectancy (years) at an age.</summary>
    public static double LifeExpectancy(double age, bool male, double healthFactor = 1)
    {
        double e = 0;
        for (var t = 0.0; age + t < 120; t += 1.0 / 12) e += Survival(age, age + t + 1.0 / 24, male, healthFactor) / 12;
        return e;
    }

    /// <summary>The age by which half of people now <paramref name="age"/> have died.</summary>
    public static double MedianAgeAtDeath(double age, bool male, double healthFactor = 1)
    {
        double lo = age, hi = 120;
        for (var i = 0; i < 40; i++) { var mid = (lo + hi) / 2; if (Survival(age, mid, male, healthFactor) > 0.5) lo = mid; else hi = mid; }
        return lo;
    }

    /// <summary>The table for a person: their Sex field, else primary male and spouse female.</summary>
    public static bool IsMale(PersonProfile? x, int person) => x?.Sex switch { "male" => true, "female" => false, _ => person == 0 };

    public const string Source = "Gompertz-Makeham fit to the SSA period life table (2022 period, 2025 Trustees Report): remaining life expectancy at 62/65/70/80 within ~0.1 year. Health: below average ×1.6 hazard, above average ×0.65.";
}
