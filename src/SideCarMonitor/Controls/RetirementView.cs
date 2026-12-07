using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;
using SideCarTasks.Retirement;
using static SideCarMonitor.Controls.RetirementCharts;

namespace SideCarMonitor.Controls;

/// <summary>
/// The retirement planner on the kiosk (built in code, touch first), hosted by the Stocks page's Retirement tab
/// (see MainWindow.Retirement.cs). Sections, as big chips: Plan (success gauge with its confidence band, "Can I retire
/// at X?", sustainable spending, essential spending covered by guaranteed income, tax buckets, top recommendations),
/// Cash flow (income vs spending stacked bars with the tax line; the Monte Carlo fan chart), Social Security (claiming
/// heat map and break-even curves), Taxes (Roth conversion plan and strategies, RMDs, harvesting, giving, business
/// plans, HSA), Risks (stress tests, guardrails, cash bucket ladder, insurance, estate), Investing (allocation vs glide
/// path, asset location), Actions (recommendations and the 12-month calendar), Report (the advisor's report), What if
/// (sliders; about a second per answer) and Profile (sections). A new plan starts with Quick start (four answers); the
/// Plan section then shows the accuracy meter and the "Improve your plan" checklist (RetirementView.Start.cs).
/// Privacy: totals of wealth (net worth, investable, account-type totals, projected wealth, legacy) show "$•••••"
/// until the host's Stocks eye sets <see cref="Revealed"/>; the fan chart keeps its shape with masked axis labels.
/// Everything else (income, taxes, spending, conversions, deltas, percentages) always shows.
/// </summary>
public sealed partial class RetirementView : UserControl
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double F(string key) => Res<double>(key);
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private const string Masked = "$•••••";

    private RetirementService? _svc;
    private RetirementAdvisor? _advisor;
    private bool _revealed;
    private string _section = "plan";
    private string _profileSection = "household";
    private RetirementProfile? _draft;
    private string? _draftNote;
    private string? _armed;
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    // What-if
    private readonly ScenarioChanges _whatIf = new();
    private ScenarioResult? _whatIfResult;
    private string? _whatIfError;
    private bool _whatIfBusy;
    private readonly DispatcherTimer _whatIfTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private int _whatIfRequest;

    /// <summary>Raised on any touch or scroll, so the host can keep revealed totals visible while you read.</summary>
    public event Action? Interacted;

    public RetirementView()
    {
        var root = new Grid { RowSpacing = Res<double>("Gap") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new ScrollViewer
        {
            Content = _chips, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        _status.FontSize = F("FontCaption");
        _status.Foreground = Res<Brush>("MutedText");
        Grid.SetRow(_status, 1);
        root.Children.Add(_status);
        _scroll = new ScrollViewer { Content = _body, Padding = new Thickness(0, 0, Res<double>("FabSize") + Res<double>("Gap") * 3, 0) };
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);
        root.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => Interacted?.Invoke()), handledEventsToo: true);
        root.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => Interacted?.Invoke()), handledEventsToo: true);
        Content = root;
        _whatIfTimer.Tick += (_, _) => { _whatIfTimer.Stop(); _ = RunWhatIfAsync(); };
        // Re-render on a real width change, after the layout pass (re-rendering inside SizeChanged can cycle layout).
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 40 && _section is not ("profile" or "start"))
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Render);
        };
        Failed = (what, ex) => { try { _status.Text = $"⚠ {what}: {ex.Message}"; } catch { } };
    }

    public void Initialize(RetirementService? svc, RetirementAdvisor? advisor)
    {
        _svc = svc;
        _advisor = advisor;
        Render();
    }

    /// <summary>The host's Stocks eye: totals show while true.</summary>
    public bool Revealed
    {
        get => _revealed;
        set { if (_revealed == value) return; _revealed = value; if (_section is not ("profile" or "start")) Render(); }
    }

    /// <summary>Call when the tab opens. A new plan opens on Quick start (never a half-done wizard step).</summary>
    public void Show()
    {
        if (_svc is { } s && s.State == "needsSetup" && _section is "plan" or "profile" && _focusItem is null && _draft is null) _section = "start";
        Render();
    }

    /// <summary>Redraws after a recompute or a new report (not while someone types into the profile or Quick start).</summary>
    public void Refresh() { if (_section is not ("profile" or "whatif" or "start")) Render(); else RenderStatus(); }

    // ---- Formatting ----

    private static string M(double v) => (v < 0 ? "-$" : "$") + Math.Abs(Math.Round(v)).ToString("N0", Us);
    private static string Signed(double v) => (v > 0 ? "+" : v < 0 ? "-" : "") + "$" + Math.Abs(Math.Round(v)).ToString("N0", Us);
    private string T(double v) => _revealed ? M(v) : Masked;
    private string TAxis(double v) => _revealed ? Short(v) : "$•••";
    private static string P(double v, int d = 0) => (v * 100).ToString(d == 0 ? "0" : "0.0", Us) + "%";
    private static string Pts(double v) => (v >= 0 ? "+" : "") + (v * 100).ToString("0.0", Us) + " pts";

    private static TextBlock Txt(string text, string size = "FontBody", Brush? color = null, bool bold = false, bool wrap = true) => new()
    {
        Text = text, FontSize = F(size), Foreground = color ?? new SolidColorBrush(Microsoft.UI.Colors.White),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
    };

    private static TextBlock Muted(string text, string size = "FontCaption") => Txt(text, size, Res<Brush>("MutedText"));

    private static Border Card(UIElement child, string? accent = null) => new()
    {
        Background = Res<Brush>("PanelBackground"), BorderBrush = accent is null ? Res<Brush>("PanelBorder") : B(accent),
        BorderThickness = new Thickness(accent is null ? 1 : 2), CornerRadius = Res<CornerRadius>("Corner"), Padding = Res<Thickness>("PanelPadding"), Child = child,
    };

    private static StackPanel Stack(params UIElement[] items)
    {
        var s = new StackPanel { Spacing = Res<double>("SmallGap") * 2 };
        foreach (var i in items) s.Children.Add(i);
        return s;
    }

    /// <summary>Where a failing button shows its error (set by the view; a handler must never take the kiosk down).</summary>
    private static Action<string, Exception>? Failed;

    private static Button Btn(string text, string brush, Action onClick, string glyph = "")
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (glyph.Length > 0) content.Children.Add(new FontIcon { Glyph = glyph, FontSize = F("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var b = new Button
        {
            Content = content, FontSize = F("FontBody"), MinHeight = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) =>
        {
            try { onClick(); }
            catch (Exception ex) { Failed?.Invoke(text, ex); }
        };
        return b;
    }

    /// <summary>Two columns when there's room (kiosk landscape), else one.</summary>
    private Grid Columns(params UIElement[] cols)
    {
        var g = new Grid { ColumnSpacing = Res<double>("Gap") * 1.5 };
        var two = ContentWidth > 900;
        for (var i = 0; i < cols.Length; i++)
        {
            if (two) { g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); Grid.SetColumn((FrameworkElement)cols[i], i); }
            else { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); Grid.SetRow((FrameworkElement)cols[i], i); }
            g.Children.Add(cols[i]);
        }
        if (!two) g.RowSpacing = Res<double>("Gap");
        return g;
    }

    private double ContentWidth => Math.Max(600, (_scroll.ActualWidth > 0 ? _scroll.ActualWidth : ActualWidth > 0 ? ActualWidth : 1700) - Res<double>("FabSize") - Res<double>("Gap") * 4);

    private static readonly (string Id, string Label)[] Sections =
    [
        ("plan", "Plan"), ("cashflow", "Cash flow"), ("ss", "Social Security"), ("taxes", "Taxes & Roth"), ("risks", "Risks"),
        ("investing", "Investing"), ("actions", "Actions"), ("report", "Report"), ("whatif", "What if"), ("profile", "Profile"),
    ];

    private void RenderStatus()
    {
        if (_svc is null) { _status.Text = "The retirement planner needs Stocks turned on (stocks.enabled)."; return; }
        var r = _svc.Results;
        var bits = new List<string>();
        if (_svc.Computing) bits.Add("Updating the plan…");
        else if (r is not null) bits.Add($"Plan as of {r.ComputedAt:MMM d, h:mm tt} · {r.Headline.Paths:N0} simulations in {r.Seconds:0.0} s");
        if (_svc.Problem is { } p) bits.Add(p);
        bits.Add(Planner.Disclaimer);
        _status.Text = string.Join("  ·  ", bits);
    }

    private void Render()
    {
        _chips.Children.Clear();
        foreach (var (id, label) in Sections)
        {
            var b = Btn(label, id == _section ? "TileCobalt" : "PanelBorder", () => { _section = id; Render(); _scroll.ChangeView(null, 0, null, true); });
            _chips.Children.Add(b);
        }
        RenderStatus();
        _body.Children.Clear();
        if (_svc is null) return;
        try { RenderBody(); }
        catch (Exception ex)
        {
            _body.Children.Add(Card(Txt("⚠ Couldn't show this part of the plan: " + ex.Message, color: B(Bad))));
        }
    }

    private void RenderBody()
    {
        var r = _svc!.Results;
        if (_section == "profile") { RenderProfile(); return; }
        if (_section == "start") { RenderQuickStart(); return; }
        if (r is null || !r.Ready)
        {
            if (_svc.State == "needsSetup") { RenderQuickStart(); return; }
            _body.Children.Add(Card(Stack(
                Txt(_svc.State == "error" ? "The plan couldn't be computed" : "Working out your plan…", "FontTitle", bold: true),
                Muted(_svc.Problem ?? "5,000 simulated lifetimes with your answers and labelled estimates for the rest. A few seconds.", "FontBody"),
                Btn("Edit the profile", "PanelBorder", () => { _section = "profile"; _focusItem = null; Render(); }, ""))));
            return;
        }
        switch (_section)
        {
            case "plan": RenderPlan(r); break;
            case "cashflow": RenderCashFlow(r); break;
            case "ss": RenderSocialSecurity(r); break;
            case "taxes": RenderTaxes(r); break;
            case "risks": RenderRisks(r); break;
            case "investing": RenderInvesting(r); break;
            case "actions": RenderActions(r); break;
            case "report": RenderReport(); break;
            case "whatif": RenderWhatIf(r); break;
        }
    }

    // ---- Plan ----

    private void RenderPlan(PlanResult r)
    {
        var h = r.Headline;
        var s = RetirementCharts.Scale;
        var gauge = Gauge(h.Success, h.SuccessLow, h.SuccessHigh, 170 * s, h.Verdict);
        var gaugeCard = Card(Stack(
            Txt("Probability of success", "FontTitle", bold: true), gauge,
            Muted($"Range across models {P(h.SuccessLow)}–{P(h.SuccessHigh)} · market model {P(h.ParametricSuccess)} · history 1928–2025 {P(h.HistoricalSuccess)}"
                + (h.SamplingError > 0 ? $" · ±{(h.SamplingError * 100).ToString("0.#", Us)} pts sampling" : "")),
            Muted($"{h.Paths:N0} simulated lifetimes to age {r.Household.People.Select(p => p.LifeExpectancy).DefaultIfEmpty(95).Max()}")), SuccessColor(h.Success));
        var answer = Card(Stack(
            Txt($"Can I retire at {h.RetireAge:0.#}?", "FontTitle", bold: true),
            Txt(h.CanRetireAnswer),
            Muted("Sustainable spending (today's dollars a year)"),
            SpendRow("You plan", h.CurrentSpending, "#E5E7EB"),
            SpendRow("80% confidence", h.SustainableSpending80, SuccessColor(0.8)),
            SpendRow("90% confidence", h.SustainableSpending90, Good),
            Muted($"Guaranteed income (Social Security + pensions) covers {P(Math.Min(h.EssentialCoveredPct, 9.99))} of essential spending incl. healthcare from {h.GuaranteedYear}: {M(h.GuaranteedIncome)} of {M(h.EssentialNeed)} a year."),
            CoverBar(h.EssentialCoveredPct)));
        _body.Children.Add(Columns(gaugeCard, answer));
        // Get on track: the centerpiece right under the gauge (RetirementView.OnTrack.cs).
        _body.Children.Add(OnTrackCard(r));
        // The data-quality warnings are the checklist now (no duplicates); only cross-check warnings stay as warnings.
        _body.Children.Add(AccuracyCard(r));
        if (ThisYearCard(r) is { } thisYear) _body.Children.Add(thisYear);

        var buckets = r.Buckets.Where(b => b.Pct > 0).Select(b => (b.Label, BucketColor(b.Type), b.Pct, T(b.Value))).ToList();
        _body.Children.Add(Columns(
            Card(Stack(Txt("Where the money is", "FontTitle", bold: true),
                Muted($"Net worth {T(h.NetWorth)} · investable {T(h.Investable)}" + (Math.Abs(h.PropertyEquity) >= 1 ? $" · property equity {T(h.PropertyEquity)}" : "") + $" · debts {T(h.Liabilities)}"),
                ShareBar(buckets, 18 * s),
                Muted($"Lifetime taxes {M(h.LifetimeTax)} (effective {P(h.EffectiveTaxRate, 1)}) · Medicare IRMAA surcharges {M(h.LifetimeIrmaa)} · median left at the end {T(h.MedianEndWealth)}"))),
            Card(Stack(new UIElement[] { Txt("Top recommendations", "FontTitle", bold: true) }
                .Concat(r.Recommendations.Take(4).Select(RecRow))
                .Append(Btn("All actions", "PanelBorder", () => { _section = "actions"; Render(); })).ToArray()))));
        if (AssumptionsCard(r) is { } assumed) _body.Children.Add(assumed);
        if (r.Problems.Count > 0) _body.Children.Add(Card(Stack(new UIElement[] { Txt("To make the plan sharper", bold: true) }.Concat(r.Problems.Select(p => Muted("• " + p, "FontBody"))).ToArray())));
    }

    /// <summary>What has to happen by December 31, on the whole year's income (hidden when there's nothing to do).</summary>
    private UIElement? ThisYearCard(PlanResult r)
    {
        var t = r.ThisYear;
        if (t is null || t.Year <= 0) return null;
        var lines = new List<string>();
        if (t.RothConversion >= 0.5) lines.Add($"Roth conversion: {M(t.RothConversion)}, adding about {M(t.ConversionTax)} in tax" + (t.ConversionRate > 0 ? $" ({P(t.ConversionRate, 1)} on it)" : "") + ".");
        if (t.Rmd >= 0.5) lines.Add($"Required minimum distribution for the year: {M(t.Rmd)}" + (t.Qcd >= 0.5 ? $" (QCDs of {M(t.Qcd)} count toward it)" : "") + ".");
        else if (t.Qcd >= 0.5) lines.Add($"Give {M(t.Qcd)} as QCDs straight from the IRA.");
        if (t.GainHarvestRoom >= 0.5) lines.Add($"Long-term gains you can still realize with no added federal tax: {M(t.GainHarvestRoom)}.");
        if (t.MarginalRate > 0) lines.Add($"Marginal rate on the next $1,000: {P(t.MarginalRate, 1)} federal + state" + (t.Bracket > 0 ? $" ({P(t.Bracket)} bracket)." : "."));
        if (t.IrmaaHeadroom is { } ih && double.IsFinite(ih)) lines.Add($"MAGI room before the next Medicare premium tier ({t.Year + 2} premiums): {M(ih)}.");
        lines.AddRange(t.Notes.Where(n => !string.IsNullOrWhiteSpace(n)));
        if (lines.Count == 0) return null;
        var c = Stack(Txt($"This year (by Dec 31, {t.Year})", "FontTitle", bold: true),
            Muted((t.DaysLeft > 0 ? $"{t.DaysLeft} days left. " : "") + "These use the whole year's income" + (t.TaxableIncome >= 0.5 ? $" (taxable income about {M(t.TaxableIncome)}, MAGI {M(t.Magi)})." : ".")));
        foreach (var l in lines) c.Children.Add(Txt("• " + l));
        return Card(c, "#3B82F6");
    }

    private static string BucketColor(string type) => type switch
    {
        TaxTypes.Roth => Roth, TaxTypes.PreTax => PreTax, TaxTypes.Taxable => Taxable, TaxTypes.Hsa => Pension, _ => Cash,
    };

    private static UIElement SpendRow(string label, double v, string color)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Txt(label));
        var t = Txt(M(v), "FontTitle", B(color), bold: true);
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    private static UIElement CoverBar(double pct)
    {
        var g = new Grid { Height = 10 * RetirementCharts.Scale, CornerRadius = new CornerRadius(4 * RetirementCharts.Scale), Background = B("#2A3139") };
        if (!double.IsFinite(pct)) pct = 0; // GridLength(NaN) throws
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(pct, 0.001, 1), GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1 - Math.Min(1, pct)), GridUnitType.Star) });
        g.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Fill = B(pct >= 0.8 ? Good : pct >= 0.5 ? Mid : Bad) });
        return g;
    }

    private UIElement RecRow(Recommendation x)
    {
        var s = Stack(Txt($"{x.Priority}. {x.Title}", bold: true));
        var sub = new List<string>();
        if (x.Impact > 0 && x.ImpactLabel.Length > 0) sub.Add($"{M(x.Impact)} {x.ImpactLabel}");
        if (x.Deadline is { } d && DateOnly.TryParse(d, CultureInfo.InvariantCulture, out var dd)) sub.Add($"by {dd:MMM d}");
        if (sub.Count > 0) s.Children.Add(Muted(string.Join(" · ", sub)));
        return s;
    }

    // ---- Cash flow ----

    private void RenderCashFlow(PlanResult r)
    {
        var ys = r.Years;
        var labels = ys.Select(y => y.Ages.Length > 0 ? $"{y.Ages[0]}" : $"{y.Year}").ToArray();
        double[] V(Func<YearOut, double> f) => ys.Select(f).ToArray();
        var stacks = new List<Series>
        {
            new("Work", Work, V(y => y.Wages + y.Business)), new("SS (you)", SsPrimary, V(y => y.SsPrimary)), new("SS (spouse)", SsSpouse, V(y => y.SsSpouse)),
            new("Pensions", Pension, V(y => y.Pensions)), new("RMDs", Rmd, V(y => y.Rmd + y.Qcd)), new("Taxable", Taxable, V(y => y.WdTaxable)),
            new("Pre-tax", PreTax, V(y => y.WdPretax)), new("Roth", Roth, V(y => y.WdRoth)), new("Cash/HSA", Cash, V(y => y.WdCash + y.WdHsa)),
        }.Where(x => x.Values.Any(v => v > 0)).ToList();
        var lines = new List<Series> { new("Spending + healthcare", Spend, V(y => y.Spending + y.Healthcare + y.Debt)), new("Taxes", RetirementCharts.Tax, V(y => y.Tax)) };
        var detail = new TextBlock { FontSize = F("FontBody"), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        void Tap(int i)
        {
            if (i < 0 || i >= ys.Count) return;
            var y = ys[i];
            detail.Text = $"{y.Year} (age {string.Join("/", y.Ages)}): income — work {M(y.Wages + y.Business)}, Social Security {M(y.SsPrimary + y.SsSpouse)}, pensions {M(y.Pensions)}, RMDs {M(y.Rmd + y.Qcd)}; " +
                          $"withdrawals — taxable {M(y.WdTaxable)}, pre-tax {M(y.WdPretax)}, Roth {M(y.WdRoth)}, cash/HSA {M(y.WdCash + y.WdHsa)}; Roth conversion {M(y.Conversion)}. " +
                          $"Spending {M(y.Spending)}, healthcare {M(y.Healthcare)} (IRMAA {M(y.Irmaa)}), debts {M(y.Debt)}, taxes {M(y.Tax)} ({P(y.Bracket)} bracket). Ends with {T(y.EndTotal)}.";
        }
        Tap(Math.Max(0, ys.FindIndex(y => y.Wages + y.Business == 0)));
        var s = RetirementCharts.Scale;
        _body.Children.Add(Card(Stack(
            Txt("Income and spending by year (today's dollars, by your age)", "FontTitle", bold: true),
            Legend(stacks.Select(x => (x.Name, x.Color)).Concat(lines.Select(l => (l.Name, l.Color)))),
            StackedBars(labels, stacks, lines, 190 * s, Short, Tap),
            detail, Muted("Tap a year for its numbers. Conversions move money from pre-tax to Roth and aren't spending, so they're in the year's details, not the bars."))));
        var f = r.Fan;
        _body.Children.Add(Card(Stack(
            Txt("Investable wealth across 5,000 futures (today's dollars)", "FontTitle", bold: true),
            Legend([("Median", SsPrimary), ("Middle half (25–75%)", "#3A6FB0"), ("Most (10–90%)", "#22364F")]),
            Fan(f.Ages, f.P10, f.P25, f.P50, f.P75, f.P90, ContentWidth - 40 * s, 170 * s, TAxis),
            Muted(_revealed ? "Shaded bands show the range of outcomes; the line is the median." : "Dollar amounts are hidden: tap the eye in the Stocks header to show them."),
            RuinLine(r))));
    }

    private UIElement RuinLine(PlanResult r)
    {
        if (r.RuinAges.Count == 0) return Muted("In none of the simulated futures does the money run out.");
        var share = r.RuinAges.Sum(x => x.Share);
        var median = r.RuinAges.OrderBy(x => x.Age).Aggregate((acc: 0.0, age: 0), (a, x) => a.acc < share / 2 ? (a.acc + x.Share, x.Age) : a).age;
        return Muted($"In the {P(share)} of futures that fall short, money typically runs out around age {median} (earliest {r.RuinAges.Min(x => x.Age)}).");
    }

    // ---- Social Security ----

    private void RenderSsLegacy(PlanResult r)
    {
        var ss = r.SocialSecurity;
        var s = RetirementCharts.Scale;
        var married = r.Household.Married;
        var detail = Txt("");
        var head = Stack(Txt("When to claim Social Security", "FontTitle", bold: true),
            Txt(married ? $"Best: you at {ss.BestPrimary:0}, spouse at {ss.BestSpouse:0} — about {M(ss.BestGain)} more after tax over the plan than claiming at {ss.CurrentPrimary:0.#} and {ss.CurrentSpouse:0.#}."
                        : $"Best: claim at {ss.BestPrimary:0} — about {M(ss.BestGain)} more after tax over the plan than at {ss.CurrentPrimary:0.#}."));
        foreach (var n in ss.Notes) head.Children.Add(Muted("• " + n, "FontBody"));
        if (married && ss.Grid.Count == 81)
        {
            var vals = new double[9, 9];
            foreach (var g in ss.Grid) vals[(int)g.PrimaryAge - 62, (int)g.SpouseAge - 62] = g.LegacyDelta;
            var max = Math.Max(1, ss.Grid.Max(g => Math.Abs(g.LegacyDelta)));
            string Color(double v) => v >= 0 ? (v / max > 0.5 ? "#15803D" : "#166534") : (v / max < -0.5 ? "#B91C1C" : "#7F1D1D");
            var heat = Heat(Enumerable.Range(62, 9).Select(a => $"You {a}").ToArray(), Enumerable.Range(62, 9).Select(a => $"{a}").ToArray(), vals, Color,
                (i, j) => Short(vals[i, j]), 46 * s, (i, j) =>
                {
                    var g = ss.Grid.First(x => (int)x.PrimaryAge == 62 + i && (int)x.SpouseAge == 62 + j);
                    detail.Text = $"You at {62 + i}, spouse at {62 + j}: lifetime benefits {M(g.LifetimeBenefits)}, lifetime tax {M(g.LifetimeTax)}, {Signed(g.LegacyDelta)} after tax vs your current plan.";
                }, ((int)Math.Round(ss.CurrentPrimary) - 62, (int)Math.Round(ss.CurrentSpouse) - 62), ((int)ss.BestPrimary - 62, (int)ss.BestSpouse - 62));
            head.Children.Add(Muted("Spouse's claiming age across, yours down. Each cell: after-tax difference over the plan vs your current choice (outlined). Bold = best."));
            head.Children.Add(new ScrollViewer { Content = heat, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollMode = ScrollMode.Disabled });
            head.Children.Add(detail);
        }
        else if (ss.Grid.Count > 0)
        {
            var labels = ss.Grid.Select(g => $"{g.PrimaryAge:0}").ToArray();
            head.Children.Add(StackedBars(labels, [new("After-tax vs plan", Taxable, ss.Grid.Select(g => Math.Max(0, g.LegacyDelta)).ToArray())], [], 120 * s, Short, barWidth: 30 * s));
        }
        _body.Children.Add(Card(head));
        if (ss.Curves.Count > 0)
        {
            var colors = new[] { Bad, Mid, Good };
            var series = ss.Curves.Select((c, i) => new Series($"Claim {c.Label}: {M(c.Monthly)}/mo", colors[Math.Min(i, 2)], c.Cumulative)).ToList();
            _body.Children.Add(Card(Stack(
                Txt("Your benefits added up by age (break-even view)", "FontTitle", bold: true),
                Legend(series.Select(x => (x.Name, x.Color))),
                Lines(ss.Curves[0].Ages, series, ContentWidth - 40 * s, 160 * s, Short),
                Muted("Before taxes and investment growth, today's dollars. Where a later line crosses an earlier one is the break-even age."))));
        }
        var people = r.Household.People.Select(p => Muted($"{p.Name}: full retirement age {p.FraAge:0.##}, benefit at FRA {M(p.Pia)}/month{(p.PiaEstimated ? " (estimated)" : "")}, planned claim at {p.ClaimAge:0.#}.", "FontBody"));
        _body.Children.Add(Card(Stack(people.ToArray())));
    }

    // ---- Taxes ----

    private void RenderTaxes(PlanResult r)
    {
        var s = RetirementCharts.Scale;
        var roth = r.Roth;
        var strat = Stack(Txt("Roth conversions", "FontTitle", bold: true),
            Txt(roth.Recommended == "none" ? "Converting doesn't pay off enough in your plan." : $"Recommended: {Advisor.RothName(roth.Recommended).ToLowerInvariant()}{(roth.Window.Length > 0 ? $", {roth.Window}" : "")}." +
                (roth.ThisYearAmount > 0 ? $" This year: about {M(roth.ThisYearAmount)} (tax ≈ {M(roth.ThisYearTax)}" + (roth.ThisYearRate > 0 ? $", {P(roth.ThisYearRate, 1)}" : "") + ")." : "")));
        strat.Children.Add(Table(["Strategy", "Converted", "Lifetime tax", "IRMAA", "Heirs' tax", "After-tax vs none", "Success"],
            roth.Strategies.Select(x => new[] { (x.Id == roth.Recommended ? "★ " : "") + x.Name, M(x.TotalConverted), M(x.LifetimeTax), M(x.LifetimeIrmaa), M(x.HeirsTax), Signed(x.LegacyDelta), P(x.Success) })));
        if (roth.Plan.Count > 0)
        {
            strat.Children.Add(Txt("Conversion plan", bold: true));
            strat.Children.Add(Table(["Year", "Age", "Convert", "Bracket", "IRMAA tier", "Tax", "Rate"],
                roth.Plan.Take(14).Select(y => new[] { y.Year.ToString(Us), y.Age.ToString(Us), M(y.Amount), P(y.Bracket), y.IrmaaTier == 0 ? "standard" : $"tier {y.IrmaaTier}", M(y.Tax), y.Rate > 0 ? P(y.Rate, 1) : "–" })));
            strat.Children.Add(Muted("Tax = what the conversion adds (federal + state, incl. Social Security taxation and phase-outs); rate = tax ÷ amount."));
        }
        _body.Children.Add(Card(strat));

        var rmd = Stack(Txt("Required minimum distributions", "FontTitle", bold: true));
        if (r.Rmds.Count == 0) rmd.Children.Add(Muted("No RMDs within the plan (pre-tax money is used or converted first).", "FontBody"));
        else
        {
            rmd.Children.Add(Muted($"From age {r.Rmds[0].Age} ({r.Rmds[0].Year}), today's dollars; QCDs count toward them."));
            rmd.Children.Add(StackedBars(r.Rmds.Select(x => x.Age.ToString(Us)).ToArray(), [new("RMD", Rmd, r.Rmds.Select(x => x.Amount).ToArray()), new("QCD", Pension, r.Rmds.Select(x => x.Qcd).ToArray())], [], 120 * s, Short));
        }
        var wd = Stack(Txt("Withdrawal order", "FontTitle", bold: true),
            Table(["Order", "Success", "Lifetime tax", "After-tax vs first"], r.Withdrawal.Select(x => new[] { (x.Id == r.WithdrawalRecommended ? "★ " : "") + x.Name, P(x.Success), M(x.LifetimeTax), Signed(x.LegacyDelta) })));
        _body.Children.Add(Columns(Card(rmd), Card(wd)));

        var harvest = Stack(Txt("Harvesting", "FontTitle", bold: true));
        if (r.TaxLoss.Count == 0) harvest.Children.Add(Muted("No meaningful losses in taxable accounts right now.", "FontBody"));
        else harvest.Children.Add(Table(["Loss", "Account", "Loss $", "Tax value", ""], r.TaxLoss.Take(8).Select(t => new[] { t.Symbol, t.Account, M(t.Loss), M(t.TaxValue), t.WashSaleRisk ? "wash-sale risk" : "" })));
        if (r.GainHarvest.Count > 0) harvest.Children.Add(Muted("0% capital-gains room: " + string.Join(", ", r.GainHarvest.Take(6).Select(g => $"{g.Year} {Short(g.Room)}")), "FontBody"));
        var giving = Stack(Txt("Giving", "FontTitle", bold: true), Txt(r.Giving.Note));
        _body.Children.Add(Columns(Card(harvest), Card(giving)));

        var biz = Stack(Txt("Business retirement plans", "FontTitle", bold: true));
        if (r.BusinessPlans.Count == 0) biz.Children.Add(Muted("No self-employment income in the profile.", "FontBody"));
        foreach (var b in r.BusinessPlans) biz.Children.Add(Stack(Txt($"{b.Name}: up to {M(b.MaxContribution)} a year, saves about {M(b.TaxSaved)}", bold: true), Muted(b.Notes)));
        var hsa = Stack(Txt("HSA", "FontTitle", bold: true), Txt(r.Hsa.Note));
        foreach (var m in r.Medicare) hsa.Children.Add(Muted($"{m.Person}: Medicare window {Date(m.IepStart)} – {Date(m.IepEnd)}." + (m.HsaStop.Length > 0 ? $" Stop HSA contributions: {Date(m.HsaStop)}." : ""), "FontBody"));
        _body.Children.Add(Columns(Card(biz), Card(hsa)));
    }

    private static string Date(string s) => DateOnly.TryParse(s, CultureInfo.InvariantCulture, out var d) ? d.ToString("MMM d, yyyy", Us) : s;

    private static Grid Table(string[] head, IEnumerable<string[]> rows)
    {
        var g = new Grid { ColumnSpacing = 10 * RetirementCharts.Scale, RowSpacing = 3 * RetirementCharts.Scale };
        foreach (var _ in head) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        var r = 0;
        void Row(string[] cells, bool header)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < cells.Length && c < head.Length; c++)
            {
                var t = header ? Muted(cells[c]) : Txt(cells[c], "FontCaption");
                t.TextWrapping = c == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap;
                Grid.SetRow(t, r); Grid.SetColumn(t, c);
                g.Children.Add(t);
            }
            r++;
        }
        Row(head, true);
        foreach (var row in rows) Row(row, false);
        return g;
    }

    // ---- Risks ----

    private void RenderRisks(PlanResult r)
    {
        var s = RetirementCharts.Scale;
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = Math.Max(220 * s, (ContentWidth - 30 * s) / (ContentWidth > 1500 ? 4 : 3)) };
        foreach (var t in r.Stress)
        {
            var hist = t.Id.StartsWith("hist", StringComparison.Ordinal);
            var color = hist ? (t.Survives ? Good : Bad) : SuccessColor(t.Success);
            var big = hist ? (t.Survives ? "Survives" : $"Runs out at {t.RuinAge}") : P(t.Success);
            var card = Card(Stack(Txt(t.Name, bold: true), Txt(big, "FontTitle", B(color), bold: true),
                Muted(t.Description + (t.SuccessDelta is { } d && !hist ? $" ({Pts(d)} vs plan)" : "") + (!hist && t.RuinAge is { } ra ? $" Typical path runs short at {ra}." : ""))), color);
            card.Margin = new Thickness(0, 0, 6 * s, 6 * s);
            grid.Children.Add(card);
        }
        _body.Children.Add(Card(Stack(Txt("Stress tests", "FontTitle", bold: true), grid)));
        if (r.Rolling is { Periods: > 0 } ro)
        {
            var rc = Stack(Txt("Every historical retirement period", "FontTitle", bold: true),
                Txt($"{ro.Survived} of {ro.Periods} retirements starting {ro.FirstStart}–{ro.LastStart} last ({P(ro.SuccessRate)})."
                    + (ro.HistoryYears > 0 ? $" Each uses {ro.HistoryYears} years of actual history." : "")));
            if (ro.Worst.Count > 0)
                rc.Children.Add(Table(["Starting in", "Outcome", "Left at the end"], ro.Worst.Select(w => new[] { w.StartYear.ToString(Us), w.Survives ? "lasts" : w.RuinAge is { } a ? $"runs out at {a}" : "runs short", T(w.EndWealth) })));
            if (ro.Note.Length > 0) rc.Children.Add(Muted(ro.Note));
            _body.Children.Add(Card(rc));
        }
        var gr = r.Guardrails;
        _body.Children.Add(Columns(
            Card(Stack(Txt("Spending guardrails", "FontTitle", bold: true),
                Txt($"Fixed spending: {P(gr.FixedSuccess)} success. With guardrails: {P(gr.GuardrailsSuccess)}, with a cut of up to {gr.WorstCutPct:0}% to discretionary spending in bad markets (1 in 10)."),
                Muted(gr.Rule))),
            Card(Stack(Txt("Cash bucket", "FontTitle", bold: true),
                Txt($"Cash and CDs cover {r.Bucket.CoveredYears:0.#} years of the spending gap (target {r.Bucket.Years:0.#}: {M(r.Bucket.Target)}). Success with a bucket {P(r.Bucket.SuccessWith)}, without {P(r.Bucket.SuccessWithout)}."),
                Table(["Year", "Need", "Guaranteed", "Gap", "From"], r.Bucket.Ladder.Select(l => new[] { l.Year.ToString(Us), M(l.Need), M(l.Guaranteed), M(l.Gap), l.Source })),
                Muted(r.Bucket.RefillRule)))));
        var ins = Stack(Txt("Insurance and long-term care", "FontTitle", bold: true));
        foreach (var n in r.Insurance.Notes) ins.Children.Add(Txt("• " + n, "FontCaption"));
        var est = Stack(Txt("Estate", "FontTitle", bold: true));
        foreach (var c in r.Estate.Checklist) est.Children.Add(Txt($"{(c.Done ? "✓" : "○")} {c.Item}" + (c.Note.Length > 0 ? $" — {c.Note}" : ""), "FontCaption", c.Done ? B(Good) : null));
        foreach (var n in r.Estate.Notes) est.Children.Add(Muted("• " + n));
        _body.Children.Add(Columns(Card(ins), Card(est)));
    }

    // ---- Investing ----

    private void RenderInvesting(PlanResult r)
    {
        var s = RetirementCharts.Scale;
        var a = r.Allocation;
        var mix = Stack(Txt("Allocation", "FontTitle", bold: true),
            ShareBar([("US stocks", SsPrimary, a.Us, ""), ("International", SsSpouse, a.Intl, ""), ("Bonds", Rmd, a.Bonds, ""), ("Cash", Cash, a.Cash, "")], 18 * s),
            Txt(a.Note));
        // The same lines as Stocks > Insights > Concerns (one shared three-way target, cash = the bucket).
        if (a.TargetLine.Length > 0) mix.Children.Add(Txt(a.CurrentLine + " (household) · " + a.TargetLine, bold: true));
        foreach (var t in a.ByType) mix.Children.Add(Muted($"{TaxTypes.Label(t.Type)}: stocks {t.Us + t.Intl:0}% · bonds {t.Bonds:0}% · cash {t.Cash:0}%", "FontBody"));
        var stocksNow = a.Us + a.Intl;
        var glide = Stack(Txt("Glide path (stock share by age)", "FontTitle", bold: true),
            Lines(a.Glide.Select(g => g.Age).ToArray(), [new("Glide path", Good, a.Glide.Select(g => g.StockPct).ToArray()), new("Today", SsPrimary, a.Glide.Select(_ => stocksNow).ToArray())],
                Math.Min(ContentWidth / 2 - 30 * s, 520 * s), 140 * s, v => $"{v:0}%"),
            Legend([("Glide path", Good), ("Your stocks today", SsPrimary)]));
        _body.Children.Add(Columns(Card(mix), Card(glide)));
        var loc = Stack(Txt("Asset location", "FontTitle", bold: true));
        if (r.Location.AnnualSavings > 0) loc.Children.Add(Txt($"Estimated tax saved: about {M(r.Location.AnnualSavings)} a year.", bold: true));
        foreach (var m in r.Location.Moves) loc.Children.Add(Txt("• " + m, "FontCaption"));
        loc.Children.Add(Muted("Rule of thumb: bonds in pre-tax, highest-growth stocks in Roth, broad index and international funds in taxable."));
        _body.Children.Add(Card(loc));
    }

    // ---- Actions ----

    private void RenderActions(PlanResult r)
    {
        var recs = Stack(Txt("Recommendations", "FontTitle", bold: true));
        foreach (var x in r.Recommendations)
        {
            var c = Stack(RecRow(x), Txt(x.Detail, "FontCaption"));
            recs.Children.Add(Card(c, x.Priority == 1 ? "#3B82F6" : null));
        }
        var cal = Stack(Txt("Next 12 months", "FontTitle", bold: true));
        foreach (var a in r.Actions)
            cal.Children.Add(Stack(Txt($"{Date(a.Date)} — {a.Title}", bold: true), Muted(a.Detail)));
        _body.Children.Add(Columns(Card(recs), Card(cal)));
        _body.Children.Add(Muted(Planner.Disclaimer, "FontBody"));
    }

    // ---- Report ----

    private void RenderReport()
    {
        var rep = _advisor?.Current;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (_advisor is not null)
            buttons.Children.Add(Btn(rep?.Status == "writing" ? "Writing…" : "Write a fresh report", "TileCobalt", () => { _ = _advisor.WriteReportAsync(); Render(); }, ""));
        buttons.Children.Add(Btn("Recompute the plan", "PanelBorder", () => { _svc?.Schedule(TimeSpan.Zero); RenderStatus(); }, ""));
        _body.Children.Add(buttons);
        if (_advisor is null) { _body.Children.Add(Muted("The advisor report needs the assistant set up on the kiosk.", "FontBody")); return; }
        if (rep is null || rep.Markdown.Length == 0)
        {
            _body.Children.Add(Muted(rep?.Status == "writing" ? "SideCar is writing your report (a minute or two)…" : rep?.Error ?? "No report yet.", "FontBody"));
            return;
        }
        if (rep.Error is { } e) _body.Children.Add(Muted(e, "FontBody"));
        _body.Children.Add(Muted($"Written {rep.At:MMM d, h:mm tt}" + (rep.BasedOn is { } b ? $" from the plan of {b:MMM d}" : "")));
        _body.Children.Add(Card(Markdown(rep.Markdown)));
    }

    private static readonly Regex BoldRx = new(@"\*\*(.+?)\*\*", RegexOptions.Compiled);

    /// <summary>Light Markdown: headings, bullets, numbered lists, tables (as aligned rows), bold and italics.</summary>
    internal static StackPanel Markdown(string md)
    {
        var panel = new StackPanel { Spacing = 6 * RetirementCharts.Scale };
        List<string[]>? table = null;
        void Flush()
        {
            if (table is null) return;
            var head = table[0];
            panel.Children.Add(Table(head, table.Skip(1)));
            table = null;
        }
        foreach (var raw in md.Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.StartsWith('|'))
            {
                var cells = line.Trim('|').Split('|').Select(c => c.Trim().Replace("**", "")).ToArray();
                if (cells.All(c => Regex.IsMatch(c, "^:?-{2,}:?$"))) continue;
                (table ??= []).Add(cells);
                continue;
            }
            Flush();
            if (line.Length == 0) continue;
            if (line.StartsWith("---")) { panel.Children.Add(new Border { Height = 1, Background = Res<Brush>("PanelBorder") }); continue; }
            var level = line.TakeWhile(c => c == '#').Count();
            if (level > 0 && line.Length > level && line[level] == ' ')
            {
                panel.Children.Add(Txt(line[(level + 1)..].Replace("**", ""), level == 1 ? "FontBig" : level == 2 ? "FontTitle" : "FontBody", bold: true));
                continue;
            }
            var bullet = Regex.Match(line, @"^(\s*)([-*]|\d+\.)\s+(.*)$");
            var tb = new TextBlock { FontSize = F("FontBody"), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
            var text = bullet.Success ? bullet.Groups[3].Value : line;
            if (bullet.Success) { tb.Margin = new Thickness(bullet.Groups[1].Value.Length * 6 * RetirementCharts.Scale + 10 * RetirementCharts.Scale, 0, 0, 0); tb.Inlines.Add(new Run { Text = (bullet.Groups[2].Value is "-" or "*" ? "•" : bullet.Groups[2].Value) + " " }); }
            var italic = text.StartsWith('_') && text.EndsWith('_') && text.Length > 2;
            if (italic) { text = text[1..^1]; tb.Foreground = Res<Brush>("MutedText"); }
            var last = 0;
            foreach (Match m in BoldRx.Matches(text))
            {
                if (m.Index > last) tb.Inlines.Add(new Run { Text = text[last..m.Index] });
                tb.Inlines.Add(new Run { Text = m.Groups[1].Value, FontWeight = FontWeights.SemiBold });
                last = m.Index + m.Length;
            }
            if (last < text.Length) tb.Inlines.Add(new Run { Text = text[last..] });
            panel.Children.Add(tb);
        }
        Flush();
        return panel;
    }

    // ---- What if ----

    private void RenderWhatIf(PlanResult r)
    {
        var s = RetirementCharts.Scale;
        var p = _svc!.Profile;
        var sliders = Stack(Txt("What if…", "FontTitle", bold: true), Muted("Move a slider; the plan is re-run on the same 2,000 futures so the difference is the change, not luck."));
        sliders.Children.Add(SliderRow("Retire at", _whatIf.RetireAge ?? p.Primary.RetireAge, 50, 75, 1, v => $"{v:0}", v => _whatIf.RetireAge = v));
        sliders.Children.Add(SliderRow("Spending change a year", _whatIf.SpendingDelta ?? 0, -40000, 40000, 2500, v => Signed(v), v => _whatIf.SpendingDelta = v));
        sliders.Children.Add(SliderRow("Claim Social Security at", _whatIf.SsAge ?? p.Primary.SsClaimAge, 62, 70, 1, v => $"{v:0}", v => _whatIf.SsAge = v));
        if (p.Married) sliders.Children.Add(SliderRow("Spouse claims at", _whatIf.SpouseSsAge ?? p.Spouse!.SsClaimAge, 62, 70, 1, v => $"{v:0}", v => _whatIf.SpouseSsAge = v));
        sliders.Children.Add(SliderRow("Returns vs assumptions", (_whatIf.ReturnAdjust ?? 0) * 100, -3, 3, 0.5, v => $"{(v >= 0 ? "+" : "")}{v:0.#} pts", v => _whatIf.ReturnAdjust = v / 100));
        sliders.Children.Add(SliderRow("Convert to Roth this year", _whatIf.ConvertThisYear ?? 0, 0, 200000, 5000, v => M(v), v => _whatIf.ConvertThisYear = v > 0 ? v : null));
        sliders.Children.Add(Btn("Reset", "PanelBorder", () =>
        {
            foreach (var prop in typeof(ScenarioChanges).GetProperties().Where(x => x.CanWrite)) prop.SetValue(_whatIf, null);
            _whatIfResult = null; _whatIfError = null; Render();
        }));
        sliders.Children.Add(WhatIfDisability(p));
        sliders.Children.Add(WhatIfCare(p));

        var res = Stack(Txt("Result", "FontTitle", bold: true));
        if (_whatIfBusy) res.Children.Add(Muted("Working…", "FontBody"));
        if (_whatIfError is { } err) res.Children.Add(Txt(err, color: B(Bad)));
        if (_whatIfResult is { } w)
        {
            res.Children.Add(Muted(w.Description, "FontBody"));
            res.Children.Add(Delta("Probability of success", P(w.Success), w.SuccessDelta, Pts(w.SuccessDelta)));
            res.Children.Add(Delta("Sustainable spending (80%)", M(w.SustainableSpending), w.SustainableDelta, Signed(w.SustainableDelta)));
            res.Children.Add(Delta("Lifetime taxes", M(w.LifetimeTax), -w.LifetimeTaxDelta, Signed(w.LifetimeTaxDelta)));
            res.Children.Add(Delta("After tax for heirs", T(w.Legacy), w.LegacyDelta, Signed(w.LegacyDelta)));
            if (w.MedianEndWealth != 0 || w.MedianEndDelta != 0) res.Children.Add(Delta("Median left at the end", T(w.MedianEndWealth), w.MedianEndDelta, Signed(w.MedianEndDelta)));
            if (w.ThisYearTaxDelta != 0) res.Children.Add(Delta("This year's tax", "", -w.ThisYearTaxDelta, Signed(w.ThisYearTaxDelta)));
            if (w.RuinAge is { } ra) res.Children.Add(Txt($"In the typical path the money runs out at {ra}.", color: B(Bad)));
            WhatIfLifeResults(w, res);
            foreach (var n in w.Notes) res.Children.Add(Muted("• " + n, "FontBody"));
            if (w.FanP50.Length > 1)
            {
                var f = r.Fan;
                var n = Math.Min(f.Ages.Length, w.FanP50.Length);
                res.Children.Add(Fan(f.Ages[..n], w.FanP10[..n], w.FanP10[..n], w.FanP50[..n], w.FanP90[..n], w.FanP90[..n], Math.Min(ContentWidth / 2 - 30 * s, 560 * s), 140 * s, TAxis, f.P50[..n]));
                res.Children.Add(Legend([("What-if median", SsPrimary), ("Current plan median", Conversion)]));
            }
        }
        else if (!_whatIfBusy && _whatIfError is null) res.Children.Add(Muted("Move a slider to see the effect.", "FontBody"));
        _body.Children.Add(Columns(Card(sliders), Card(res)));
    }

    private static UIElement Delta(string label, string value, double goodness, string delta)
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Txt(label));
        var v = Txt(value, bold: true); Grid.SetColumn(v, 1); g.Children.Add(v);
        var d = Txt((goodness > 0 ? "▲ " : goodness < 0 ? "▼ " : "") + delta, color: B(goodness > 0 ? Good : goodness < 0 ? Bad : "#9CA3AF"));
        Grid.SetColumn(d, 2); g.Children.Add(d);
        return g;
    }

    private UIElement SliderRow(string label, double value, double min, double max, double step, Func<double, string> fmt, Action<double> set)
    {
        var valueText = Txt(fmt(value), bold: true);
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, Value = Math.Clamp(value, min, max), MinHeight = Res<double>("TouchTarget"), IsThumbToolTipEnabled = false };
        slider.ValueChanged += (_, e) =>
        {
            valueText.Text = fmt(e.NewValue);
            set(e.NewValue);
            _whatIfTimer.Stop();
            _whatIfTimer.Start();
        };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Txt(label));
        Grid.SetColumn(valueText, 1);
        head.Children.Add(valueText);
        return Stack(head, slider);
    }

    private async Task RunWhatIfAsync()
    {
        if (_svc is null) return;
        var id = ++_whatIfRequest;
        _whatIfBusy = true; _whatIfError = null;
        if (_section == "whatif") Render();
        try
        {
            var copy = new ScenarioChanges();
            foreach (var prop in typeof(ScenarioChanges).GetProperties().Where(x => x.CanWrite)) prop.SetValue(copy, prop.GetValue(_whatIf));
            copy.HomeCare = _whatIf.HomeCare?.Clone(); // the sliders keep editing the original while this runs
            var res = copy.IsEmpty ? null : await _svc.WhatIfAsync(copy);
            if (id != _whatIfRequest) return;
            _whatIfResult = res;
        }
        catch (Exception ex) { if (id == _whatIfRequest) _whatIfError = "Couldn't run that: " + ex.Message; }
        finally
        {
            if (id == _whatIfRequest) { _whatIfBusy = false; if (_section == "whatif") Render(); }
        }
    }
}
