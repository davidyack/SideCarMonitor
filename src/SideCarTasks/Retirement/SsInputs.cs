namespace SideCarTasks.Retirement;

/// <summary>Where a person's Social Security figure came from.</summary>
public static class PiaSources
{
    /// <summary>Computed from the earnings record (AIME from the top 35 indexed years, bend points), with future earnings
    /// projected to the retirement age.</summary>
    public const string Earnings = "earnings";
    /// <summary>Derived from the statement's projected benefits by claiming age.</summary>
    public const string Statement = "statement";
    /// <summary>The figure at full retirement age typed in directly.</summary>
    public const string Entered = "entered";
    /// <summary>A rough estimate from current wages (no statement).</summary>
    public const string Estimate = "estimate";
    public const string None = "none";

    public static string Label(string s) => s switch
    {
        Earnings => "from your earnings record",
        Statement => "from your Social Security statement",
        Entered => "as entered (statement figure at full retirement age)",
        Estimate => "rough estimate (no statement entered)",
        _ => "no benefit",
    };
}

/// <summary>A person's PIA as the plan uses it, with its source and cross-checks.</summary>
public sealed record PiaResolution(double Pia, string Source, List<string> Notes, double? StatementPia = null, double? EarningsPia = null);

/// <summary>
/// Turns what the user has (statement amounts at 62 / full retirement age / 70 or any age, an earnings record, a typed
/// figure, or nothing) into the PIA the plan uses (unit tested against SSA's formulas). Statement projections assume work
/// continues at current pay until claiming; an earnings record lets the plan stop earnings at the retirement age.
/// Wage history: SSA national average wage index (ssa.gov/oact/cola/AWI.html; 2024 confirmed by the 2026 bend points
/// 180 × AWI₂₀₂₄ / 9,779.44 = 1,286), contribution and benefit base (ssa.gov/oact/cola/cbb.html) and COLAs
/// (ssa.gov/oact/cola/colaseries.html).
/// </summary>
public static class SsInputs
{
    /// <summary>The typical benefit Quick start assumes at full retirement age when nothing else is known (today's dollars a
    /// month; SSA's average retired-worker benefit was about $2,070 in January 2026). Always flagged as an estimate.</summary>
    public const double TypicalPia = 2000;

    /// <summary>National average wage index by year, 1951-2024.</summary>
    public static readonly IReadOnlyDictionary<int, double> Awi = new Dictionary<int, double>
    {
        [1951] = 2799.16, [1952] = 2973.32, [1953] = 3139.44, [1954] = 3155.64, [1955] = 3301.44, [1956] = 3532.36, [1957] = 3641.72,
        [1958] = 3673.80, [1959] = 3855.80, [1960] = 4007.12, [1961] = 4086.76, [1962] = 4291.40, [1963] = 4396.64, [1964] = 4576.32,
        [1965] = 4658.72, [1966] = 4938.36, [1967] = 5213.44, [1968] = 5571.76, [1969] = 5893.76, [1970] = 6186.24, [1971] = 6497.08,
        [1972] = 7133.80, [1973] = 7580.16, [1974] = 8030.76, [1975] = 8630.92, [1976] = 9226.48, [1977] = 9779.44, [1978] = 10556.03,
        [1979] = 11479.46, [1980] = 12513.46, [1981] = 13773.10, [1982] = 14531.34, [1983] = 15239.24, [1984] = 16135.07, [1985] = 16822.51,
        [1986] = 17321.82, [1987] = 18426.51, [1988] = 19334.04, [1989] = 20099.55, [1990] = 21027.98, [1991] = 21811.60, [1992] = 22935.42,
        [1993] = 23132.67, [1994] = 23753.53, [1995] = 24705.66, [1996] = 25913.90, [1997] = 27426.00, [1998] = 28861.44, [1999] = 30469.84,
        [2000] = 32154.82, [2001] = 32921.92, [2002] = 33252.09, [2003] = 34064.95, [2004] = 35648.55, [2005] = 36952.94, [2006] = 38651.41,
        [2007] = 40405.48, [2008] = 41334.97, [2009] = 40711.61, [2010] = 41673.83, [2011] = 42979.61, [2012] = 44321.67, [2013] = 44888.16,
        [2014] = 46481.52, [2015] = 48098.63, [2016] = 48642.15, [2017] = 50321.89, [2018] = 52145.80, [2019] = 54099.99, [2020] = 55628.60,
        [2021] = 60575.07, [2022] = 63795.13, [2023] = 66621.80, [2024] = 69846.57,
    };

    public static int LatestAwiYear => 2024;

    /// <summary>Contribution and benefit base (the taxable maximum) by year.</summary>
    public static double WageBase(int year) => year switch
    {
        <= 1954 => 3600, <= 1958 => 4200, <= 1965 => 4800, <= 1967 => 6600, <= 1971 => 7800, 1972 => 9000, 1973 => 10800, 1974 => 13200,
        1975 => 14100, 1976 => 15300, 1977 => 16500, 1978 => 17700, 1979 => 22900, 1980 => 25900, 1981 => 29700, 1982 => 32400, 1983 => 35700,
        1984 => 37800, 1985 => 39600, 1986 => 42000, 1987 => 43800, 1988 => 45000, 1989 => 48000, 1990 => 51300, 1991 => 53400, 1992 => 55500,
        1993 => 57600, 1994 => 60600, 1995 => 61200, 1996 => 62700, 1997 => 65400, 1998 => 68400, 1999 => 72600, 2000 => 76200, 2001 => 80400,
        2002 => 84900, 2003 => 87000, 2004 => 87900, 2005 => 90000, 2006 => 94200, 2007 => 97500, 2008 => 102000, <= 2011 => 106800,
        2012 => 110100, 2013 => 113700, 2014 => 117000, <= 2016 => 118500, 2017 => 127200, 2018 => 128400, 2019 => 132900, 2020 => 137700,
        2021 => 142800, 2022 => 147000, 2023 => 160200, 2024 => 168600, 2025 => 176100, 2026 => 184500,
        _ => Tables.Federal(year).WageBase,
    };

    /// <summary>The COLA effective December of a year (paid from January of the next), 2010-2026.</summary>
    public static double Cola(int year) => year switch
    {
        2010 => 0, 2011 => 0.036, 2012 => 0.017, 2013 => 0.015, 2014 => 0.017, 2015 => 0, 2016 => 0.003, 2017 => 0.020, 2018 => 0.028,
        2019 => 0.016, 2020 => 0.013, 2021 => 0.059, 2022 => 0.087, 2023 => 0.032, 2024 => 0.025, 2025 => 0.028, 2026 => 0.036,
        _ => 0.025,
    };

    /// <summary>Bend points for a year of first eligibility (from the federal tables when published, else 180 / 1,085 ×
    /// AWI two years earlier / 9,779.44).</summary>
    public static (double B1, double B2) BendPoints(int eligibilityYear)
    {
        var published = Tables.PublishedFederal.FirstOrDefault(f => f.Year == eligibilityYear);
        if (published is { BendPoints.Length: >= 2 }) return (published.BendPoints[0], published.BendPoints[1]);
        var awi = Awi[Math.Min(eligibilityYear - 2, LatestAwiYear)];
        return (Math.Round(180 * awi / 9779.44), Math.Round(1085 * awi / 9779.44));
    }

    /// <summary>The PIA formula: 90% / 32% / 15% of AIME across the bend points, rounded down to the dime.</summary>
    public static double PiaFromAime(double aime, double b1, double b2)
    {
        aime = Math.Floor(Math.Max(0, aime));
        var pia = 0.9 * Math.Min(aime, b1) + 0.32 * Math.Max(0, Math.Min(aime, b2) - b1) + 0.15 * Math.Max(0, aime - b2);
        return Math.Floor(pia * 10 + 1e-9) / 10;
    }

    /// <summary>
    /// AIME from an earnings record: each year's earnings (capped at that year's taxable maximum) indexed by the national
    /// average wage index of the indexing year (the year you turn 60) over that year's AWI; years from the indexing year on
    /// count at face value; the highest 35 years, divided by 420 months, rounded down. When the indexing year is later than
    /// the latest published AWI, earnings are indexed to the latest AWI instead (a today's-dollars estimate, like SSA's
    /// online calculators) and future earnings must be in today's dollars.
    /// </summary>
    public static double Aime(IEnumerable<EarningsYear> earnings, int birthYear, int computationYears = 35, int? eligibilityYear = null)
    {
        // The indexing year is two years before eligibility (62 for retirement; the onset year for disability).
        var indexYear = Math.Min((eligibilityYear ?? birthYear + 62) - 2, LatestAwiYear);
        var awiIndex = Awi[indexYear];
        var indexed = earnings.Where(e => e.Amount > 0 && e.Year >= 1951)
            .Select(e =>
            {
                var capped = Math.Min(e.Amount, WageBase(e.Year));
                return e.Year < indexYear && Awi.TryGetValue(e.Year, out var a) ? capped * awiIndex / a : capped;
            })
            .OrderByDescending(x => x).Take(computationYears).Sum();
        return Math.Floor(indexed / (computationYears * 12.0));
    }

    /// <summary>
    /// PIA (today's dollars) from an earnings record. Born so that 62 falls on or before the latest published year: the
    /// eligibility year's bend points, then the COLAs from that year to last December. Younger: indexed to the latest AWI
    /// with the bend points that AWI sets (today's dollars). Earnings after the record are projected at
    /// <paramref name="futureAnnual"/> (today's dollars, capped) from the year after the last record year through the year
    /// work stops (<paramref name="stopYear"/>, partial: <paramref name="stopFraction"/> of that year).
    /// </summary>
    public static double PiaFromEarnings(IReadOnlyList<EarningsYear> record, int birthYear, DateOnly today, double futureAnnual = 0, int stopYear = 0, double stopFraction = 1,
        int computationYears = 35, int? eligibilityYear = null)
    {
        var all = record.ToList();
        var last = all.Count > 0 ? all.Max(e => e.Year) : today.Year - 1;
        // A record that ends before last year: the missing years up to now are assumed at the current pay too.
        for (var y = last + 1; y <= stopYear && y < birthYear + 70; y++)
            all.Add(new EarningsYear { Year = y, Amount = Math.Min(futureAnnual, WageBase(Math.Min(y, today.Year))) * (y == stopYear ? Math.Clamp(stopFraction, 0, 1) : 1) });
        var elig = eligibilityYear ?? birthYear + 62;
        var latestPublished = Tables.LatestFederalYear;
        if (elig <= Math.Min(today.Year, latestPublished))
        {
            var (b1, b2) = BendPoints(elig);
            var pia = PiaFromAime(Aime(all, birthYear, computationYears, elig), b1, b2);
            for (var y = elig; y < today.Year; y++) pia = Math.Floor(pia * (1 + Cola(y)) * 10 + 1e-9) / 10;
            return pia;
        }
        var awi = Awi[LatestAwiYear];
        return PiaFromAime(Aime(all, birthYear, computationYears, elig), Math.Round(180 * awi / 9779.44), Math.Round(1085 * awi / 9779.44));
    }

    /// <summary>
    /// Disability computation years (20 CFR 404.211; POMS RS 00605.020): the elapsed years after the year you turn 21 and
    /// before the onset year, less one dropout year per 5 elapsed (at most 5), at least 2 and at most 35.
    /// </summary>
    public static int DisabilityComputationYears(int birthYear, int onsetYear)
    {
        var elapsed = Math.Max(0, onsetYear - (birthYear + 22));
        return Math.Clamp(elapsed - Math.Min(5, elapsed / 5), 2, 35);
    }

    /// <summary>
    /// The PIA SSDI pays on, for a disability at <paramref name="onsetAge"/> (decimal). With an earnings record (10+ years)
    /// it's recomputed as SSA does for disability: earnings stop at onset, the disability computation years (fewer dropout
    /// years when young), indexing and bend points for the onset year (future onsets in today's dollars, like the
    /// retirement figure). From a statement, a typed figure or an estimate the PIA is kept as it is (the statement's own
    /// disability figure is usually close to its full-retirement-age one, since disability averages over fewer years);
    /// a note says so. Insured status (20 credits in the last 40 quarters) is assumed.
    /// </summary>
    public static PiaResolution DisabilityPia(PersonProfile x, DateOnly today, double onsetAge)
    {
        var y = new PersonProfile { RetireAge = onsetAge };
        // Only the fields Resolve reads matter; copy them with the onset as the end of work.
        y.BirthDate = x.BirthDate; y.Wages = x.Wages; y.BusinessIncome = x.BusinessIncome; y.SsPia = x.SsPia; y.NoSocialSecurity = x.NoSocialSecurity;
        y.SsStatement = x.SsStatement; y.SsTypical = x.SsTypical;
        var r = Resolve(y, today);
        if (r.Source != PiaSources.Earnings || x.SsStatement is not { Earnings.Count: >= 10 } st)
        {
            if (r.Pia > 0) r.Notes.Add("SSDI here uses the same full-retirement-age benefit (an approximation); add the earnings record for SSA's disability formula.");
            return r;
        }
        var bd = x.BirthDate ?? new DateOnly(today.Year - 55, 1, 1);
        var onsetDec = bd.Year + (bd.Month - 1) / 12.0 + onsetAge;
        var onsetYear = (int)Math.Floor(onsetDec);
        var n = DisabilityComputationYears(bd.Year, onsetYear);
        var pia = PiaFromEarnings(st.Earnings, bd.Year, today, x.Wages + x.BusinessIncome, onsetYear, onsetDec - onsetYear, n, onsetYear);
        r.Notes.Add($"SSDI computed from the earnings record over {n} years (earnings stop at onset).");
        return r with { Pia = pia };
    }

    /// <summary>The PIA implied by a statement amount at a claiming age (whole years; FRA amount = PIA).</summary>
    public static double PiaFromAgeAmount(double monthly, int birthYear, int claimAgeYears) =>
        monthly <= 0 ? 0 : monthly / SocialSecurity.OwnFactor(birthYear, claimAgeYears * 12);

    /// <summary>Every (age, monthly) pair the statement gives (the FRA figure as age 0 = "at full retirement age").</summary>
    public static List<(int Age, double Monthly)> StatementPoints(SsStatement s)
    {
        var pts = new List<(int, double)>();
        if (s.At62 > 0) pts.Add((62, s.At62));
        if (s.At70 > 0) pts.Add((70, s.At70));
        foreach (var (a, v) in s.ByAge.OrderBy(kv => kv.Key)) if (v > 0 && (a != 62 || s.At62 <= 0) && (a != 70 || s.At70 <= 0)) pts.Add((a, v));
        return pts;
    }

    /// <summary>
    /// PIA from a statement: the FRA figure when given, else the median of the PIAs implied by each age's amount. The
    /// figures are cross-checked: amounts that imply PIAs more than 4% apart are flagged (the later ages assume more years
    /// of work, so their implied PIA runs a little higher; a bigger gap is usually a typo or an old statement).
    /// </summary>
    public static (double Pia, List<string> Notes) PiaFromStatement(SsStatement s, int birthYear)
    {
        var notes = new List<string>();
        var implied = StatementPoints(s).Select(p => (p.Age, Pia: PiaFromAgeAmount(p.Monthly, birthYear, p.Age))).ToList();
        if (s.AtFra > 0) implied.Insert(0, (0, s.AtFra));
        if (implied.Count == 0) return (0, notes);
        double pia;
        if (s.AtFra > 0) pia = s.AtFra;
        else
        {
            var sorted = implied.Select(x => x.Pia).OrderBy(x => x).ToList();
            pia = sorted[sorted.Count / 2];
        }
        if (implied.Count > 1)
        {
            var lo = implied.MinBy(x => x.Pia); var hi = implied.MaxBy(x => x.Pia);
            if (hi.Pia > lo.Pia * 1.04)
                notes.Add($"The statement amounts don't quite agree: {Label(lo.Age)} implies a full-retirement-age benefit of ${Math.Round(lo.Pia):N0}, {Label(hi.Age)} ${Math.Round(hi.Pia):N0}. Check for a typo or a newer statement (later ages assume more years of work, so a small gap is normal).");
        }
        if (s.AsOf is { } d && d < DateOnly.FromDateTime(DateTime.Today).AddYears(-2))
            notes.Add($"The statement is from {d:MMM yyyy}; a newer one at ssa.gov/myaccount will reflect your latest earnings.");
        return (Math.Round(pia, 2), notes);

        static string Label(int age) => age == 0 ? "the full-retirement-age figure" : $"the age-{age} figure";
    }

    /// <summary>
    /// The PIA the plan uses, by priority: an earnings record (10+ years; future earnings at current pay until the
    /// retirement age, so "stop working at X" is exact), the statement's amounts, the typed FRA figure, a rough estimate
    /// from current wages. The statement and record are cross-checked when both exist.
    /// </summary>
    public static PiaResolution Resolve(PersonProfile x, DateOnly today)
    {
        var notes = new List<string>();
        if (x.NoSocialSecurity) return new(0, PiaSources.None, notes);
        var by = (x.BirthDate ?? new DateOnly(today.Year - 55, 1, 1)).Year;
        var bm = (x.BirthDate ?? new DateOnly(today.Year - 55, 1, 1)).Month;
        var st = x.SsStatement;
        double? statementPia = null, earningsPia = null;
        if (st is not null)
        {
            var (sp, sn) = PiaFromStatement(st, by);
            if (sp > 0) { statementPia = sp; notes.AddRange(sn); }
        }
        if (st is { Earnings.Count: >= 10 })
        {
            var pay = x.Wages + x.BusinessIncome;
            var stopDec = by + (bm - 1) / 12.0 + x.RetireAge;
            var stopYear = (int)Math.Floor(stopDec);
            var ep = PiaFromEarnings(st.Earnings, by, today, pay, stopYear, stopDec - stopYear);
            earningsPia = ep;
            if (statementPia is { } sp2)
            {
                // The statement assumes work to FRA; compare like with like.
                var fraDec = by + (bm - 1) / 12.0 + SocialSecurity.FraMonths(by) / 12.0;
                var toFra = PiaFromEarnings(st.Earnings, by, today, pay, (int)Math.Floor(fraDec), fraDec - Math.Floor(fraDec));
                if (Math.Abs(toFra - sp2) > sp2 * 0.05)
                    notes.Add($"Your earnings record works out to ${Math.Round(toFra):N0}/month at full retirement age (working until then) vs ${Math.Round(sp2):N0} on the statement; the record is used. A gap usually means missing years in the record or a different pay assumption.");
            }
            if (ep > 0) return new(ep, PiaSources.Earnings, notes, statementPia, earningsPia);
        }
        if (statementPia is { } s3)
        {
            if (x.RetireAge + 0.01 < SocialSecurity.FraMonths(by) / 12.0 && (x.Wages + x.BusinessIncome) > 0)
                notes.Add("Your statement's figures assume you keep working at your current pay until you claim; stopping earlier lowers them a little. Add the earnings record for an exact figure.");
            return new(s3, PiaSources.Statement, notes, statementPia, earningsPia);
        }
        if (x.SsPia > 0) return new(x.SsPia, PiaSources.Entered, notes);
        var fed = Tables.Federal(today.Year);
        var est = SocialSecurity.EstimatePia(x.Wages + x.BusinessIncome, fed);
        if (est <= 0 && x.SsTypical)
        {
            notes.Add($"No statement or pay entered: a typical benefit of ${TypicalPia:N0}/month at full retirement age is assumed.");
            return new(TypicalPia, PiaSources.Estimate, notes);
        }
        return new(est, est > 0 ? PiaSources.Estimate : PiaSources.None, notes);
    }
}
