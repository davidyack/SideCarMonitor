namespace SideCarTasks.Retirement;

/// <summary>A loan worked out from what was entered: the balance and monthly payment the plan uses and when it's paid off.</summary>
public readonly record struct LoanTerms(double Balance, double Monthly, int? PayoffYear, int? Months, string Derived)
{
    /// <summary>True when the payment doesn't cover the interest (the balance would never come down).</summary>
    public bool NeverPaidOff => Balance > 0 && Months is null;
}

/// <summary>
/// Loans on a property (unit tested in RetirementTests): standard monthly amortization, and the inline "Loan on this
/// property" on a real-estate / business asset, which is a <see cref="Liability"/> with <see cref="Liability.LinkedAssetId"/>
/// set. Months count from the current month (this month's payment is the first), the way the projection pays them.
/// </summary>
public static class Loans
{
    /// <summary>Asset types that can carry a loan in their card.</summary>
    public static bool CanHaveLoan(string type) => type is "realEstate" or "business";

    /// <summary>The liability kind the asset's loan gets: mortgage on real estate, loan on a business.</summary>
    public static string KindFor(string type) => type == "realEstate" ? "mortgage" : "loan";

    /// <summary>Monthly principal + interest that pays <paramref name="balance"/> off in <paramref name="months"/> payments.</summary>
    public static double Payment(double balance, double rate, int months)
    {
        if (balance <= 0 || months <= 0) return 0;
        var i = rate / 12;
        return i <= 0 ? balance / months : balance * i / (1 - Math.Pow(1 + i, -months));
    }

    /// <summary>Payments left at <paramref name="monthly"/> (the last one may be partial); null when it never pays off.</summary>
    public static int? MonthsToPayoff(double balance, double rate, double monthly)
    {
        if (balance <= 0) return 0;
        if (monthly <= 0) return null;
        var i = rate / 12;
        if (i <= 0) return (int)Math.Ceiling(balance / monthly - 0.01);
        if (monthly <= balance * i + 1e-9) return null;
        return (int)Math.Ceiling(-Math.Log(1 - balance * i / monthly) / Math.Log(1 + i) - 0.01); // a cents-sized last payment isn't a month
    }

    /// <summary>The balance that <paramref name="months"/> payments of <paramref name="monthly"/> pay off.</summary>
    public static double Balance(double monthly, double rate, int months)
    {
        if (monthly <= 0 || months <= 0) return 0;
        var i = rate / 12;
        return i <= 0 ? monthly * months : monthly * (1 - Math.Pow(1 + i, -months)) / i;
    }

    /// <summary>Payments from this month through December of <paramref name="year"/>.</summary>
    public static int MonthsUntil(int year, DateOnly today) => Math.Max(1, (year - today.Year) * 12 + 13 - today.Month);

    /// <summary>The calendar year the <paramref name="months"/>-th payment (this month = 1) falls in.</summary>
    public static int YearOfPayment(int months, DateOnly today) => today.Year + (today.Month - 1 + Math.Max(1, months) - 1) / 12;

    /// <summary>
    /// The terms the plan uses. Balance, payment and payoff year: any two (with the rate) give the third. A payment
    /// entered wins over the payoff year; with neither, the payment is 0 and the balance just accrues interest.
    /// </summary>
    public static LoanTerms Resolve(Liability l, DateOnly today)
    {
        double bal = Math.Max(0, l.Balance), pay = Math.Max(0, l.MonthlyPayment), rate = Math.Max(0, l.Rate);
        var derived = "";
        var payoffGiven = l.PayoffYear >= today.Year;
        if (bal > 0 && pay <= 0 && payoffGiven) { pay = Payment(bal, rate, MonthsUntil(l.PayoffYear, today)); derived = "payment"; }
        else if (bal <= 0 && pay > 0 && payoffGiven) { bal = Balance(pay, rate, MonthsUntil(l.PayoffYear, today)); derived = "balance"; }
        var months = MonthsToPayoff(bal, rate, pay);
        int? year = months is int m && bal > 0 ? YearOfPayment(m, today) : null;
        if (derived.Length == 0 && bal > 0 && year is not null) derived = "payoff";
        return new LoanTerms(bal, pay, year, months, derived);
    }

    /// <summary>The loan on this asset, if any.</summary>
    public static Liability? For(RetirementProfile p, OutsideAsset a) =>
        string.IsNullOrEmpty(a.Id) ? null : p.Liabilities.FirstOrDefault(l => l.LinkedAssetId == a.Id);

    /// <summary>The loan on this asset, created (named after it, owed by its owner) when there's none yet.</summary>
    public static Liability Ensure(RetirementProfile p, OutsideAsset a)
    {
        if (string.IsNullOrEmpty(a.Id)) a.Id = "oa_" + Guid.NewGuid().ToString("N")[..10];
        if (For(p, a) is { } l) return l;
        l = new Liability
        {
            Id = "li_" + Guid.NewGuid().ToString("N")[..10], LinkedAssetId = a.Id, Kind = KindFor(a.Type),
            Name = (a.Type == "realEstate" ? "Mortgage on " : "Loan on ") + (string.IsNullOrWhiteSpace(a.Name) ? (a.Type == "realEstate" ? "the property" : "the business") : a.Name.Trim()),
            Owner = p.Married ? (a.Owner is >= 0 and <= 2 ? a.Owner : AccountOwners.Joint) : 0, Rate = 0.065,
        };
        p.Liabilities.Add(l);
        a.NoLoan = false;
        return l;
    }

    /// <summary>Removes the loan on this asset (with the asset, or "No loan").</summary>
    public static void Remove(RetirementProfile p, OutsideAsset a)
    {
        if (!string.IsNullOrEmpty(a.Id)) p.Liabilities.RemoveAll(l => l.LinkedAssetId == a.Id);
    }

    /// <summary>The asset a loan is on (for "on Home" in the debts list), if any.</summary>
    public static OutsideAsset? AssetOf(RetirementProfile p, Liability l) =>
        string.IsNullOrEmpty(l.LinkedAssetId) ? null : p.OutsideAssets.FirstOrDefault(a => a.Id == l.LinkedAssetId);

    private static string M(double v) => "$" + Math.Round(v).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A short line under the loan fields: what was worked out ("Pays off in 2041 · 178 payments").</summary>
    public static string Describe(Liability l, DateOnly today)
    {
        var t = Resolve(l, today);
        if (t.Balance <= 0) return l.MonthlyPayment > 0 ? "Add the balance, or the year it's paid off to work it out." : "";
        if (t.Monthly <= 0) return "Add the monthly payment (principal + interest) or the year it's paid off.";
        if (t.NeverPaidOff) return "That payment doesn't cover the interest, so the balance never comes down.";
        var s = t.Derived switch
        {
            "payment" => $"Payment works out to {M(t.Monthly)} a month (principal + interest).",
            "balance" => $"Balance works out to {M(t.Balance)}.",
            _ => "",
        };
        var when = $"Paid off in {t.PayoffYear} ({t.Months} payment{(t.Months == 1 ? "" : "s")} left).";
        return s.Length == 0 ? when : s + " " + when;
    }
}
