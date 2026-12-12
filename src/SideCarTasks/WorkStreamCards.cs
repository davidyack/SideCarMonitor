using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>Where "Open in SideCar" goes for a card SideCar published: <see cref="Kind"/> drill (a Stocks drill-down,
/// <see cref="Value"/> = its GET path), concern (Stocks Insights, the concern id), retirement (the Retirement tab, a
/// section), holding (a symbol in Stocks) or stocks (the Stocks Insights tab); <see cref="Label"/> is the button text.</summary>
public sealed record SideCarTarget(string Kind, string Value, string Label);

/// <summary>
/// The "Open in SideCar" marker on Workstream cards SideCar publishes (unit tested). CoWorkStream sources must be
/// http(s), so the target rides as the last line of the card's text: <c>Open in SideCar: sidecar:drill/api/stocks/taxharvest</c>
/// (also <c>sidecar:concern/&lt;id&gt;</c>, <c>sidecar:retirement/&lt;section&gt;</c>, <c>sidecar:holding/&lt;SYMBOL&gt;</c>,
/// <c>sidecar:stocks/insights</c>). <see cref="Split"/> takes it off the text and returns the target, so the kiosk, phone
/// and desk show an Open in SideCar button instead of the raw line (the gateway sends it as <c>sidecarTarget</c>).
/// </summary>
public static partial class CardLinks
{
    public static string Drill(string path) => Line("drill/" + path.TrimStart('/'));
    public static string Concern(string id) => Line("concern/" + id);
    public static string Retirement(string section) => Line("retirement/" + section);
    public static string Holding(string symbol) => Line("holding/" + StockMath.NormalizeSymbol(symbol));
    public static string Insights() => Line("stocks/insights");

    private static string Line(string target) => "Open in SideCar: sidecar:" + target;

    [GeneratedRegex(@"^[ \t>_*]*(?:Open in SideCar:\s*)?sidecar:(drill|concern|retirement|holding|stocks)/([A-Za-z0-9._~:/?=&%^\-]+?)[ \t_*]*$",
        RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Marker();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]{1,120}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9.\-/^]{1,15}$")]
    private static partial Regex SymbolPattern();

    [GeneratedRegex(@"^/api/stocks/(taxharvest|risk|basis|ladder|scenarios/[A-Za-z0-9.\-^%]{1,20}|discover/[A-Za-z0-9.\-^%]{1,20})(\?[A-Za-z0-9._=&%\-]{0,200})?$")]
    private static partial Regex DrillPattern();

    /// <summary>The card text without its marker line (and without a "---" rule left dangling at the end), and the target.</summary>
    public static (string Body, SideCarTarget? Target) Split(string? body)
    {
        if (string.IsNullOrEmpty(body)) return ("", null);
        SideCarTarget? target = null;
        var text = Marker().Replace(body, m =>
        {
            target ??= Parse(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value);
            return "";
        });
        if (text == body) return (body, null);
        text = Regex.Replace(text, @"\n{3,}", "\n\n").TrimEnd();
        if (text.EndsWith("---")) text = text[..^3].TrimEnd();
        return (text, target);
    }

    /// <summary>A checked target (null when the value doesn't fit its kind, so a stray line can't open anything odd).</summary>
    public static SideCarTarget? Parse(string kind, string value)
    {
        switch (kind)
        {
            case "drill":
                var path = "/" + value.TrimStart('/');
                if (!DrillPattern().IsMatch(path)) return null;
                return new("drill", path, DrillLabel(path));
            case "concern":
                return IdPattern().IsMatch(value) ? new("concern", value, "Open in Stocks Insights") : null;
            case "retirement":
                return IdPattern().IsMatch(value) ? new("retirement", value, value switch
                {
                    "ontrack" => "Open Get on track",
                    "social-security" => "Open the Social Security decision",
                    _ => "Open the retirement plan",
                }) : null;
            case "holding":
                var sym = StockMath.NormalizeSymbol(value);
                return SymbolPattern().IsMatch(sym) ? new("holding", sym, $"Open {sym} in Stocks") : null;
            case "stocks":
                return value == "insights" ? new("stocks", "insights", "Open Stocks Insights") : null;
            default:
                return null;
        }
    }

    private static string DrillLabel(string path)
    {
        var p = path.Split('?')[0];
        if (p.StartsWith("/api/stocks/scenarios/", StringComparison.Ordinal)) return "Open Scenarios: " + Uri.UnescapeDataString(p["/api/stocks/scenarios/".Length..]).ToUpperInvariant();
        if (p.StartsWith("/api/stocks/discover/", StringComparison.Ordinal)) return "Open " + Uri.UnescapeDataString(p["/api/stocks/discover/".Length..]).ToUpperInvariant() + " in Discover";
        return p switch
        {
            "/api/stocks/taxharvest" => "Open the year-end tax plan",
            "/api/stocks/ladder" => "Open CD ladder options",
            "/api/stocks/risk" => "Open risk by position",
            "/api/stocks/basis" => "Open missing cost basis",
            _ => "Open in SideCar",
        };
    }
}

/// <summary>
/// The inline rules the light-markdown renderers share (kiosk, desk; the phone mirrors the pattern): **bold**,
/// `code`, [links](https://…), bare links, and *italic* / _italic_ that never fire inside snake_case words, URLs or
/// around spaces. Groups: 1 bold, 2 code, 3 link label, 4 link url, 5 bare url, 6 *italic*, 7 _italic_.
/// </summary>
public static partial class LightMarkdown
{
    public const string InlinePattern =
        @"\*\*(.+?)\*\*|`([^`]+)`|\[([^\]]+)\]\((https?://[^)\s]+)\)|(https?://[^\s)]+)" +
        @"|(?<![\w*])\*(?![\s*])([^*\n]+?)(?<![\s*])\*(?![\w*])|(?<![\w_])_(?![\s_])([^_\n]+?)(?<![\s_])_(?![\w_])";

    [GeneratedRegex(InlinePattern)]
    public static partial Regex Inline();

    [GeneratedRegex(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$")]
    private static partial Regex RulePattern();

    /// <summary>A line that is only "---" (or *** / ___): drawn as a divider.</summary>
    public static bool IsRule(string line) => RulePattern().IsMatch(line);

    /// <summary>The text with the inline markup taken off (bold, italics, code, links → their labels).</summary>
    public static string Plain(string line) => Inline().Replace(line, m =>
        m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value
        : m.Groups[5].Success ? m.Groups[5].Value : m.Groups[6].Success ? m.Groups[6].Value : m.Groups[7].Value);
}

/// <summary>A decision card's text: the summary (title), the body (markdown), the options with the recommended one and urgency.</summary>
public sealed record DecisionCardText(string Summary, string Body, IReadOnlyList<ConcernOption> Options, string Recommended, string Urgency);

/// <summary>
/// The year-end tax Workstream card, built from <see cref="TaxHarvest"/> (the one source the year-end view, the
/// concern and this card share) and the plan's year-end facts (unit tested). It is a to-do list the user can act on
/// without opening SideCar: each sale (shares, account, lots, loss, term, tax saved), the replacement to buy the same
/// day, the buy-back date and the wash-sale traps by name; the plan's totals; then only the checklist items that apply,
/// with the plan's numbers and deadlines. Options are the harvest plans (recommended one marked). Per-position dollars
/// only, never an account total; SideCar never trades.
/// </summary>
public static class YearEndCard
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static DecisionCardText Build(HarvestResult r, DateOnly today)
    {
        var days = r.DaysLeft;
        var y = today.Year;
        var urgency = days <= 14 ? "high" : "medium";
        var b = new StringBuilder();
        if (r.NeedsTagging)
        {
            b.AppendLine($"**Tag your accounts first ({days} days left).** SideCar can't tell which accounts are taxable, so it can't say which losses count (never IRAs, Roth or HSA).");
            b.AppendLine().AppendLine("1. Open Stocks > Retirement > Profile > Accounts and set each account's tax type (taxable / pre-tax / Roth / HSA / cash).");
            b.AppendLine("2. SideCar then lists exactly what to sell, what to buy instead and the buy-back dates here.");
            AppendAlso(b, r, today);
            b.AppendLine().Append(CardLinks.Drill("/api/stocks/taxharvest"));
            return new($"Year-end tax: tag your accounts first ({days} days left)", b.ToString().Trim(),
                [new("tag", "I'll tag them now (recommended)", "Then the year-end plan lists the sales"), new("none", "Skip harvesting this year", "")], "tag", urgency);
        }

        var all = r.Plans.First(p => p.Id == "all");
        var recId = r.Recommended;
        var rec = r.Plans.FirstOrDefault(p => p.Id == recId) ?? all;
        // The sales listed: the recommended plan's, or every candidate under "If you harvest" when the advice is to skip.
        var listed = rec.Id == "none" ? all : rec;
        var shortOnly = listed.Id == "short";
        var sales = r.Candidates.Where(c => listed.Symbols.Contains(c.Symbol) && (!shortOnly || c.ShortLoss > 0)).ToList();

        b.AppendLine($"**{r.Headline}.** {r.Why}");
        if (sales.Count > 0)
        {
            b.AppendLine().AppendLine(rec.Id == "none"
                ? $"**If you harvest anyway (by Dec 31, {days} days; trade date counts)**"
                : $"**Do this by Dec 31 ({days} days left; trade date counts)**");
            var n = 0;
            foreach (var c in sales)
            {
                n++;
                var lots = c.Lots.Where(l => !shortOnly || l.Term == "short").ToList();
                var shares = lots.Sum(l => l.Shares);
                var loss = shortOnly ? c.ShortLoss : c.Loss;
                var term = shortOnly ? "short-term" : c.Term switch { "short" => "short-term", "long" => "long-term", "mixed" => "short + long-term", _ => "term unknown, counted long-term" };
                var lotText = c.TermFromLots && lots.Any(l => l.Acquired is not null)
                    ? $" (the lots bought {Join(lots.Where(l => l.Acquired is not null).Select(l => l.Acquired!.Value.ToString("MMM d, yyyy", Us)))}; pick them by specific-lot ID)"
                    : "";
                var saved = shortOnly ? "" : $", worth ~{M(c.TaxSaved)} at your rates before netting";
                b.AppendLine($"{n}. **Sell {Sh(shares)} shares of {c.Symbol}** in {c.Account}{lotText}: {M(loss)} loss, {term}{saved}.");
                b.AppendLine($"   - Same day, buy **{c.Replacement}** to stay invested ({c.TrackingRisk} tracking risk): {c.ReplacementNote}");
                b.AppendLine($"   - Don't buy {c.Symbol} back in any account (IRAs and Roth included) and turn its dividend reinvestment off until **{c.BuyBackOn.ToString("MMM d, yyyy", Us)}** if sold today (31 days after the sale).");
                foreach (var w in c.WashFlags) b.AppendLine($"   - ⚠ Wash sale: {w}");
            }
            var other = r.Candidates.Where(c => !sales.Contains(c)).ToList();
            if (other.Count > 0)
                b.AppendLine().AppendLine($"Not in this plan: {Join(other.Select(c => $"{c.Symbol} ({M(c.Loss)} {c.Term}-term in {c.Account})"))}.");
            b.AppendLine().AppendLine(rec.Id == "none"
                ? $"**Result if you harvest all:** {M(all.LossesUsed)} of losses used · ~{M(all.TaxSaved)} less tax for {y}" + (all.Carryforward > 0 ? $" · {M(all.Carryforward)} carried into {y + 1}" : "") + "."
                : $"**Result:** {M(rec.LossesUsed)} of losses used · ~{M(rec.TaxSaved)} less tax for {y}" + (rec.Carryforward > 0 ? $" · {M(rec.Carryforward)} carried into {y + 1}" : "") + $". {rec.NextYear}");
            b.AppendLine("Buy-back reminders: Open in SideCar, then \"Remind me to buy back\" on each sale.");
        }
        AppendAlso(b, r, today);
        b.AppendLine().AppendLine("_Rates: " + r.RatesNote + "._");
        b.AppendLine().Append(CardLinks.Drill("/api/stocks/taxharvest"));

        var options = new List<ConcernOption>();
        string Mark(string id) => id == rec.Id ? " (recommended)" : "";
        var count = (HarvestPlan p) => p.Symbols.Count;
        if (all.Symbols.Count > 0)
            options.Add(new("all", $"Harvest all {count(all)} (~{M(all.TaxSaved)} saved){Mark("all")}", $"Sell {Join(all.Symbols)}; {all.Trades} trades; tracking risk {all.TrackingRisk}" + (all.Carryforward > 0 ? $"; {M(all.Carryforward)} carried forward" : "")));
        var sh = r.Plans.FirstOrDefault(p => p.Id == "short");
        if (sh is { Symbols.Count: > 0 } && (sh.TaxSaved != all.TaxSaved || sh.Symbols.Count != all.Symbols.Count))
            options.Add(new("short", $"Short-term only: {count(sh)} (~{M(sh.TaxSaved)} saved){Mark("short")}", $"Sell the short-term lots of {Join(sh.Symbols)}; {sh.Trades} trades"));
        var off = r.Plans.FirstOrDefault(p => p.Id == "offset");
        if (off is { Symbols.Count: > 0 })
            options.Add(new("offset", $"Offset realized gains only: {count(off)} (~{M(off.TaxSaved)} saved){Mark("offset")}", $"Sell {Join(off.Symbols)}; {off.Trades} trades"));
        options.Add(new("none", "Do nothing this year" + Mark("none"), r.Candidates.Count == 0 ? "Nothing in taxable accounts is down enough" : "Keep the positions as they are"));
        var recommended = options.Any(o => o.Id == rec.Id) ? rec.Id : options[0].Id;
        if (recommended != rec.Id) options = options.Select(o => o.Id == recommended ? o with { Label = o.Label + " (recommended)" } : o).ToList();

        var summary = rec.Id == "none"
            ? $"Year-end tax: {r.Headline} ({days} days left)"
            : $"Year-end tax: sell {Join(sales.Select(c => c.Symbol).Distinct().Take(4))}{(sales.Count > 4 ? " +" + (sales.Count - 4) : "")} for ~{M(rec.TaxSaved)} saved ({days} days left)";
        return new(summary, b.ToString().Trim(), options, recommended, urgency);
    }

    /// <summary>The checklist items that actually apply, with the plan's numbers and deadlines.</summary>
    private static void AppendAlso(StringBuilder b, HarvestResult r, DateOnly today)
    {
        var f = r.Facts;
        var y = today.Year;
        var pretax = f.PretaxAccounts.Count > 0 ? Join(f.PretaxAccounts) : "your traditional IRA / 401(k)";
        var roth = f.RothAccounts.Count > 0 ? Join(f.RothAccounts) : "a Roth IRA";
        var dec = new List<string>();
        if (f.RothConversion >= 500)
            dec.Add($"**Roth conversion:** convert about {M((decimal)f.RothConversion)} from {pretax} to {roth}" +
                    (f.RothStrategy is { Length: > 0 } rs ? $" ({rs.ToLowerInvariant()})" : "") +
                    $"; adds ~{M((decimal)f.ConversionTax)} of federal + Colorado tax (~{f.ConversionRate * 100:0}% of it). Pay the tax from taxable money; set the final amount once your income is known." +
                    (f.IrmaaHeadroom is { } h and > 0 ? $" Keep this year's MAGI under the next IRMAA tier: {M((decimal)h)} of room." : ""));
        if (f.Rmd > 0)
            dec.Add($"**RMD:** take about {M((decimal)f.Rmd)} from {pretax}" + (f.Qcd > 0 ? $"; send up to {M((decimal)f.Qcd)} of it straight to charity as a QCD (counts toward the RMD, stays out of income; the charity must receive it by Dec 31)." : "."));
        else if (f.Qcd > 0)
            dec.Add($"**QCD:** give up to {M((decimal)f.Qcd)} straight from {pretax} to charity (70½+): excluded from income; the charity must receive it by Dec 31.");
        foreach (var g in r.Gains.Take(4))
            dec.Add($"**0% gains:** sell {g.Symbol} in {g.Account} to realize about {M(g.Realize)} of long-term gain and buy it straight back (no wash-sale rule for gains): resets the basis higher at 0% federal tax.");
        if (f.BunchingSaved > 0)
            dec.Add($"**Bunch giving:** put {f.BunchYears} years of gifts into a donor-advised fund this year (appreciated shares, not cash) and itemize: saves about {M((decimal)f.BunchingSaved)}.");
        foreach (var (name, max) in f.BusinessPlans.Where(p => p.Max > 0))
            dec.Add($"**{name}:** up to {M((decimal)max)} of room; employee deferrals must be elected by Dec 31 (the plan must exist by then); the employer part can wait until you file.");
        if (dec.Count > 0)
        {
            b.AppendLine().AppendLine("**Also by Dec 31 (from your plan)**");
            foreach (var d in dec) b.AppendLine("- " + d);
        }
        var later = new List<string>();
        if (f.HsaEligible && f.HsaLimit > f.HsaContributing + 100)
            later.Add($"**HSA:** {M((decimal)(f.HsaLimit - f.HsaContributing))} of room left for {y}; by Apr 15, {y + 1}.");
        if (f.RothConversion >= 500 || r.Gains.Count > 0)
            later.Add($"**Q4 estimated tax:** due Jan 15, {y + 1}; the conversion / gains above add tax, so check the safe harbor (100% of last year's tax, 110% over $150k AGI).");
        if (later.Count > 0)
        {
            b.AppendLine().AppendLine("**After Dec 31**");
            foreach (var d in later) b.AppendLine("- " + d);
        }
    }

    private static string M(decimal v) => TaxHarvest.Money(v);
    private static string Sh(decimal v) => v.ToString("#,0.####", Us);
    private static string Join(IEnumerable<string> items)
    {
        var l = items.ToList();
        return l.Count switch { 0 => "", 1 => l[0], 2 => $"{l[0]} and {l[1]}", _ => string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1] };
    }
}

/// <summary>
/// A Stocks concern's Workstream card text (unit tested): the numbers, what I'd do, the positions involved with their
/// share counts and price per share (a trim option's "Sell about N% of the position" becomes shares to sell), every
/// option with the recommended one marked, and the Open in SideCar marker. Never a holding's dollar value next to its
/// weight, never an account total.
/// </summary>
public static partial class ConcernCard
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    [GeneratedRegex(@"Sell about ([0-9]+(?:\.[0-9]+)?)% of the position", RegexOptions.IgnoreCase)]
    private static partial Regex SellShare();

    public static string Body(Concern c, IReadOnlyList<ConcernAccount> accounts, string? drillPath)
    {
        var b = new StringBuilder();
        b.AppendLine(c.Detail);
        b.AppendLine().AppendLine("**What I'd do:** " + c.Recommendation);
        var rec = c.Options.FirstOrDefault(o => o.Id == c.Recommended);
        var sellPct = rec is null ? null : SellShare().Match(rec.Description) is { Success: true } m ? decimal.Parse(m.Groups[1].Value, Us) : (decimal?)null;
        var lines = new List<string>();
        foreach (var r in c.Holdings.Take(10))
        {
            foreach (var a in accounts.Where(a => r.PortfolioId is null || a.Id == r.PortfolioId))
            {
                var h = a.Holdings.FirstOrDefault(x => StockMath.NormalizeSymbol(x.Symbol) == StockMath.NormalizeSymbol(r.Symbol));
                if (h is null) continue;
                var name = h.Name is { Length: > 0 } nm && !nm.Equals(h.Symbol, StringComparison.OrdinalIgnoreCase) ? $" ({nm})" : "";
                string what = h.Kind switch
                {
                    HoldingKinds.Fixed => $"face {TaxHarvest.Money(h.Shares)}" + (h.Rate is { } rt ? $" at {rt.ToString("0.##", Us)}%" : "") + (h.Maturity is { } mt ? $", matures {mt.ToString("MMM d, yyyy", Us)}" : ""),
                    HoldingKinds.Cash => h.Value is { } v ? TaxHarvest.Money(v) : "cash",
                    _ => $"{h.Shares.ToString("#,0.####", Us)} shares" + (h.Price is { } p ? $" at {Px(p)}" : ""),
                };
                var sell = sellPct is { } sp && h.Kind is HoldingKinds.Stock or HoldingKinds.Other && h.Shares > 0
                    ? $" → sell about {Math.Round(h.Shares * sp / 100m, h.Shares >= 10 ? 0 : 2).ToString("#,0.##", Us)} shares"
                    : "";
                lines.Add($"- {r.Symbol}{name} in {a.Name}: {what}{sell}");
            }
        }
        if (lines.Count > 0)
        {
            b.AppendLine().AppendLine("**Positions involved**");
            foreach (var l in lines.Distinct().Take(12)) b.AppendLine(l);
        }
        if (c.Options.Count > 0)
        {
            b.AppendLine().AppendLine("**Your options**");
            foreach (var o in c.Options)
                b.AppendLine($"- {(o.Id == c.Recommended ? "★ " : "")}{o.Label}{(o.Description.Length > 0 ? ": " + o.Description : "")}{(o.Id == c.Recommended ? " (recommended)" : "")}");
        }
        b.AppendLine().Append(drillPath is { Length: > 0 } dp ? CardLinks.Drill(dp) : CardLinks.Concern(c.Id));
        return b.ToString();
    }

    private static string Px(decimal v) => "$" + v.ToString(v >= 100 ? "#,0.00" : "0.00", Us);
}
