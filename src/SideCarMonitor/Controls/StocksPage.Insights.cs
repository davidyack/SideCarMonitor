using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SideCarMonitor.Services;
using SideCarTasks;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Stocks landing's tabs: Insights (the default: a portfolio manager's dashboard from <see cref="StocksInsights"/>,
/// Today's story first), Accounts (the portfolio cards and +) and Retirement (a placeholder another milestone fills).
/// The last tab is remembered while the kiosk runs. Opening an account from Accounts shows its detail with a one-line
/// insights strip; Back returns to Accounts. Privacy as everywhere on Stocks: only account totals are masked.
/// </summary>
public sealed partial class StocksPage
{
    private enum Tab { Insights, Discover, Accounts, Retirement }
    private Tab _tab = Tab.Insights;
    private string _attrPeriod = "today";
    private string? _insightNote;

    private UIElement TabBar()
    {
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Res<double>("Gap") };
        foreach (var (tab, glyph, label) in new[] { (Tab.Insights, "", "Insights"), (Tab.Discover, "\uE721", "Discover"), (Tab.Accounts, "", "Accounts"), (Tab.Retirement, "", "Retirement") })
        {
            var b = Btn(glyph, label, _tab == tab ? "TileCobalt" : "PanelBorder", () => { _tab = tab; Render(top: true); });
            AutomationProperties.SetName(b, label + (_tab == tab ? " (selected)" : ""));
            bar.Children.Add(b);
        }
        return HScroll(bar);
    }

    /// <summary>The retirement planner (MainWindow.RetirementPanel), hosted in the Retirement tab; null when Stocks is off.</summary>
    public RetirementView? Retirement { get; set; }
    private bool _retirementHooked;

    /// <summary>Retirement: the planner view, following the Stocks eye (its totals are masked until revealed).</summary>
    private void RenderRetirementTab()
    {
        if (Retirement is not { } r)
        {
            var p = new StackPanel { Spacing = 8 };
            p.Children.Add(PanelTitle("Retirement"));
            p.Children.Add(Caption("The retirement planner needs Stocks to be on.", "MutedText"));
            _body.Children.Add(Panel(p));
            return;
        }
        if (!_retirementHooked) { r.Interacted += KeepRevealed; _retirementHooked = true; }
        if (r.Parent is Panel old) old.Children.Remove(r);
        r.Revealed = _revealed;
        _body.Children.Add(r);
        r.Show();
    }

    /// <summary>Accounts: the totals line and one card per portfolio (the + to add one is in the header).</summary>
    private void RenderAccountsTab(StocksService.StocksSnapshot snap)
    {
        _body.Children.Add(SummaryPanel(snap));
        var grid = new Grid { ColumnSpacing = Res<double>("Gap"), RowSpacing = Res<double>("Gap") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cards = snap.Portfolios.Select(PortfolioCard).ToList();
        for (var i = 0; i < cards.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(cards[i], i / 2);
            Grid.SetColumn(cards[i], i % 2);
            grid.Children.Add(cards[i]);
        }
        _body.Children.Add(grid);
    }

    // ---- Insights ---------------------------------------------------------------------------------

    private void RenderInsightsTab(StocksService.StocksSnapshot snap)
    {
        if (snap.Portfolios.Count == 0)
        {
            _body.Children.Add(Panel(Caption("No portfolios yet. Open Accounts and tap + to enter holdings, import a CSV from your broker or read a screenshot.", "MutedText")));
            return;
        }
        if (Insights is not { } ins)
        {
            _body.Children.Add(SummaryPanel(snap));
            return;
        }
        var v = ins.Build();
        // Today's story first; the Concerns and Risk panels sit at the bottom (the user's layout).
        _body.Children.Add(StoryPanel(v.Story));
        _body.Children.Add(HeadlinePanel(snap, v));
        _body.Children.Add(MarketPanel(v.Market));

        var cols = new Grid { ColumnSpacing = Res<double>("Gap") };
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Spacing = Res<double>("Gap") };
        var right = new StackPanel { Spacing = Res<double>("Gap") };
        left.Children.Add(AttributionPanel(v, snap));
        left.Children.Add(ExposurePanel(v.Exposure));
        left.Children.Add(CalendarPanel(v.Calendar, v.Maturities));
        right.Children.Add(PerformancePanel(v.Performance));
        right.Children.Add(IncomePanel(v.Income, v.Maturities));
        right.Children.Add(MonitorInsightPanel(v.Monitor, snap));
        Grid.SetColumn(right, 1);
        cols.Children.Add(left);
        cols.Children.Add(right);
        _body.Children.Add(cols);
        if (Pitches is { } wp) _body.Children.Add(PitchesPanel(wp));
        if (OptionIdeas is { } oi) _body.Children.Add(OptionIdeasPanel(oi));
        if (v.Concerns is { } concerns) _body.Children.Add(ConcernsPanel(snap, concerns, v.Story));
        if (Drilldowns is { } dd) _body.Children.Add(RiskPanel(dd));
        _body.Children.Add(Caption($"Source: {v.Source}{(snap.AsOf is { } at ? " · prices as of " + at.ToString(at.Date == DateTime.Today ? "h:mm tt" : "ddd MMM d h:mm tt", Us) : "")}. " +
                                   "Periods use today's holdings at past closing prices (no deposits, withdrawals or trades). SideCar never trades.", "MutedText"));
    }

    private static TextBlock PanelTitle(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = Font("FontCaption"), FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("AccentText"),
        CharacterSpacing = 60,
    };

    /// <summary>Right-aligned figures with tabular digits so columns line up.</summary>
    private static TextBlock Fig(string text, string font = "FontCaption", Brush? brush = null, bool bold = false)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = Font(font), Foreground = brush ?? new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    private static string Pts(decimal p) => (p > 0 ? "+" : p < 0 ? "−" : "") + Math.Abs(p).ToString(Math.Abs(p) < 0.1m ? "0.000" : "0.00", Us) + " pts";

    private static string PctSigned(decimal? p) => p is { } v ? $"{Arrow(v)} {(v > 0 ? "+" : v < 0 ? "−" : "")}{Math.Abs(v).ToString("0.00", Us)}%" : "--";

    private static string PctPlain(decimal? p, string fmt = "0.0") => p is { } v ? v.ToString(fmt, Us) + "%" : "--";

    /// <summary>A grid row of cells: the first left-aligned (stretch), the rest right-aligned figures.</summary>
    private static Grid Row(double[] widths, params FrameworkElement[] cells)
    {
        var g = new Grid { ColumnSpacing = Res<double>("Gap") * 1.5 };
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        for (var i = 0; i < cells.Length; i++) { Grid.SetColumn(cells[i], i); g.Children.Add(cells[i]); }
        return g;
    }

    private static TextBlock Head(string text, bool right = true) => new()
    {
        Text = text, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"),
        HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static TextBlock Cell(string text, bool bold = false, string font = "FontCaption", string? sub = null) => new()
    {
        Text = text, FontSize = Font(font), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A labelled horizontal bar (weight of <paramref name="max"/>), value on the right.</summary>
    private static Grid Bar(string label, decimal pct, decimal max, string brush = "TileCobalt")
    {
        var g = new Grid { ColumnSpacing = Res<double>("Gap") };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        g.Children.Add(Cell(label));
        var track = new Grid { Height = Font("FontCaption") * 0.6, VerticalAlignment = VerticalAlignment.Center, Background = Res<Brush>("PanelBorder"), CornerRadius = new CornerRadius(3) };
        var frac = max > 0 ? (double)Math.Clamp(pct / max, 0m, 1m) : 0;
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.001), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.001), GridUnitType.Star) });
        track.Children.Add(new Border { Background = Res<Brush>(brush), CornerRadius = new CornerRadius(3) });
        Grid.SetColumn(track, 1);
        g.Children.Add(track);
        var val = Fig(PctPlain(pct));
        Grid.SetColumn(val, 2);
        g.Children.Add(val);
        return g;
    }

    // ---- Concerns & recommended actions ----

    private bool _concernsAll;
    private string? _concernNote;
    private readonly HashSet<string> _concernSending = [];

    /// <summary>Opens chat with a finding (Ask).</summary>
    public Action<string>? AskRequested { get; set; }

    private static string SeverityBrush(string severity) => severity switch
    {
        "high" => "TileCrimson", "medium" => "TileAmber", "low" => "TileCobalt", _ => "PanelBorder",
    };

    private static Border Chip(string text, string brush) => new()
    {
        Background = Res<Brush>(brush), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = Font("FontCaption"), FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
    };

    /// <summary>
    /// The top of Insights: the advisor's one-line verdict and ranked "What I'd change" (from the story turn), then the
    /// rule findings by severity (top 3, then Show all), each with its recommendation, the holdings it touches (tap to
    /// open), Send to Workstream (a decision card; never resent for the same numbers), Dismiss (two taps; hidden 30 days
    /// unless the numbers move) and Ask (opens chat with the finding). Recommendations only: SideCar never trades.
    /// </summary>
    private UIElement ConcernsPanel(StocksService.StocksSnapshot snap, ConcernsView c, StoryView story)
    {
        var p = new StackPanel { Spacing = 10 };
        var head = new StackPanel { Spacing = 2 };
        head.Children.Add(PanelTitle("Concerns & recommended actions"));
        var counts = PortfolioConcerns.Severities.Select(s => (s, n: c.Items.Count(i => i.Severity == s))).Where(x => x.n > 0).Select(x => $"{x.n} {x.s}");
        head.Children.Add(Caption(
            (c.Items.Count == 0 ? "Nothing needs attention right now." : string.Join(" · ", counts)) +
            (c.Dismissed > 0 ? $" · {c.Dismissed} dismissed" : ""), "MutedText"));
        // The same allocation lines as Retirement: the household mix (as the plan counts it) and the plan's three-way target.
        head.Children.Add(Caption($"Now: {AllocationTargets.Line(new AllocationMix((double)c.StockPct, (double)c.BondPct, (double)c.CashPct))}" +
            (c.MixFromPlan ? " (household)" : " (in Stocks)") + " · " + (c.TargetLine ?? $"Target: stocks ~{c.TargetStockPct:0}%") +
            (c.MixFromPlan && c.StocksOnly is { } so ? $" · in Stocks alone: {AllocationTargets.Line(so)}" : c.TargetFromPlan ? "" : " · set yours in Retirement"), "MutedText"));
        p.Children.Add(head);

        if (c.Verdict is { Length: > 0 } verdict)
            p.Children.Add(Tick(new TextBlock { Text = verdict, FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }));
        if (c.Changes.Count > 0)
        {
            p.Children.Add(Label("What I'd change" + (c.ChangesAsOf is { } at ? " · " + at.ToString(at.Date == DateTime.Today ? "h:mm tt" : "ddd MMM d", Us) : "")));
            var n = 0;
            foreach (var ch in c.Changes)
            {
                n++;
                var row = new StackPanel { Spacing = 4 };
                var num = new TextBlock { Text = $"{n}.", FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("AccentText"), VerticalAlignment = VerticalAlignment.Top };
                var title = Tick(new TextBlock { Text = ch.Title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
                var tg = new Grid { ColumnSpacing = 10 };
                tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                tg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tg.Children.Add(num);
                Grid.SetColumn(title, 1);
                tg.Children.Add(title);
                var chip = Chip(ch.Confidence + " confidence", ch.Confidence == "high" ? "TileCobalt" : "PanelBorder");
                Grid.SetColumn(chip, 2);
                tg.Children.Add(chip);
                row.Children.Add(tg);
                if (ch.Why.Length > 0) row.Children.Add(TText(ch.Why, "FontCaption", "MutedText"));
                if (ch.Tradeoff.Length > 0) row.Children.Add(Caption("Trade-off: " + ch.Tradeoff, "MutedText"));
                if (ch.ChangeMyMind.Length > 0) row.Children.Add(Caption("What would change my mind: " + ch.ChangeMyMind, "MutedText"));
                if (Drilldowns is not null && c.ChangeDrills is { } cds && cds.Count >= n && cds[n - 1].Count > 0)
                {
                    var dr = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    foreach (var link in cds[n - 1]) dr.Children.Add(Btn("", link.Label, "PanelBorder", () => OpenDrill(link.Path)));
                    row.Children.Add(HScroll(dr));
                }
                p.Children.Add(row);
            }
        }
        else if (story.Status is not "off")
            p.Children.Add(Caption(story.Status == "writing" ? "Writing the advisor's view with today's story…" : "The advisor's \"What I'd change\" comes with the next story (or tap Refresh insights below).", "MutedText"));

        if (c.Items.Count > 0)
        {
            p.Children.Add(Label("Findings"));
            var shown = _concernsAll ? c.Items : c.Items.Take(3).ToList();
            foreach (var item in shown) p.Children.Add(ConcernCard(snap, item, c.CanSend));
            if (c.Items.Count > 3)
                p.Children.Add(Btn(_concernsAll ? "" : "", _concernsAll ? "Show top 3" : $"Show all ({c.Items.Count})", "PanelBorder", () => { _concernsAll = !_concernsAll; Render(top: false); }));
        }
        if (_concernNote is { } note) { p.Children.Add(Caption(note, "AccentText")); _concernNote = null; }
        p.Children.Add(Caption($"Recommendations from rules and SideCar's analysis; you decide. Cash yield used: ~{c.CashYield:0.0}%{(c.CashYieldMeasured ? " (T-bills now)" : " (assumed)")}. SideCar never trades: Workstream only records your decision.", "MutedText"));
        var panel = Panel(p);
        panel.BorderBrush = Res<Brush>("AccentText");
        panel.BorderThickness = new Thickness(2);
        return panel;
    }

    private UIElement ConcernCard(StocksService.StocksSnapshot snap, ConcernView c, bool canSend)
    {
        var s = new StackPanel { Spacing = 6, Padding = new Thickness(12, 10, 12, 10) };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(Chip(c.Severity.ToUpperInvariant(), SeverityBrush(c.Severity)));
        var title = Tick(new TextBlock { Text = c.Title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        s.Children.Add(head);
        s.Children.Add(TText(c.Detail, "FontCaption", "MutedText"));
        var rec = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Font("FontCaption"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        rec.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "What I'd do: ", FontWeight = FontWeights.SemiBold });
        TickerText.AddText(rec, rec.Inlines, c.Recommendation);
        s.Children.Add(rec);
        var meta = $"{c.Category} · {c.Confidence} confidence" + (c.Accounts.Count > 0 ? " · " + string.Join(", ", c.Accounts) : "");
        s.Children.Add(Caption(meta, "MutedText"));
        var syms = c.Holdings.GroupBy(h => h.Symbol).Select(g => g.First()).Where(h => snap.Portfolios.Any(v => v.Portfolio.Holdings.Any(x => x.Symbol == h.Symbol))).Take(8).ToList();
        if (syms.Count > 0)
        {
            var hp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var h in syms) hp.Children.Add(Btn("", h.Symbol, "PanelBorder", () => OpenHoldingIn(snap, h.Symbol, h.PortfolioId)));
            if (c.SetRates is not { Count: > 0 }) s.Children.Add(HScroll(hp));
        }
        // "Set the interest rate on N cash holdings": each one gets its own Set rate right here.
        foreach (var t in c.SetRates ?? [])
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = Text($"{t.Name} · {t.Account}" + (t.Rate is { } r ? $" · {r.ToString("0.##", Us)}%" : " · rate unknown"), "FontCaption", "MutedText");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(label);
            Button? set = null;
            set = Btn("", "Set rate", "TileCobalt", () => ShowSetRate(set!, t));
            Grid.SetColumn(set, 1);
            row.Children.Add(set);
            s.Children.Add(row);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (c.SentAt is { } sent)
            actions.Children.Add(Btn("", (c.SentBy is { } by ? $"Already in Workstream from the {by} · " : "In Workstream · ") + sent.ToString(sent.Date == DateTime.Today ? "h:mm tt" : "MMM d", Us), "PanelBorder", () => WorkStreamRequested?.Invoke()));
        else
        {
            var sending = _concernSending.Contains(c.Id);
            var send = Btn("", sending ? "Sending…" : "Send to Workstream", canSend ? "TileCobalt" : "PanelBorder", async () =>
            {
                if (Insights is not { } ins || !_concernSending.Add(c.Id)) return;
                Render(top: false);
                try
                {
                    var r = await ins.SendConcernAsync(c.Id);
                    _concernNote = r.Error is { } err ? "Workstream: " + err
                        : r.AlreadySent ? "Already in Workstream."
                        : r.Uncertain ? "Workstream was slow to answer; check it there (it won't be sent again)." : "Sent to Workstream as a decision.";
                }
                finally { _concernSending.Remove(c.Id); Render(top: false); }
            });
            send.IsEnabled = canSend && !sending;
            if (!canSend) ToolTipService.SetToolTip(send, "Workstream is turned off on the kiosk");
            actions.Children.Add(send);
        }
        actions.Children.Add(Confirm("dismiss|" + c.Id, "", "Dismiss 30 days", "PanelBorder", () =>
        {
            _concernNote = Insights?.DismissConcern(c.Id) is { } why ? why : "Dismissed for 30 days (it comes back sooner if the numbers change).";
            Render(top: false);
        }));
        if (AskRequested is { } ask) actions.Children.Add(Btn("", "Ask", "PanelBorder", () => ask(PortfolioConcerns.AskText(c.Title, c.Detail, c.Recommendation))));
        if (Drilldowns is not null)
            foreach (var link in c.Drills ?? [])
                actions.Children.Insert(0, Btn("", link.Label, "TileCobalt", () => OpenDrill(link.Path)));
        s.Children.Add(HScroll(actions));
        return new Border
        {
            Child = s, BorderBrush = Res<Brush>(SeverityBrush(c.Severity)), BorderThickness = new Thickness(4, 0, 0, 0), Background = Res<Brush>("PanelBorder") is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = 0.35 } : null,
            CornerRadius = new CornerRadius(4),
        };
    }

    /// <summary>A small touch flyout to set a cash holding's interest rate (APY %): saves the holding with the rate as of
    /// today, and Insights redraws (the finding shrinks or goes).</summary>
    private void ShowSetRate(FrameworkElement anchor, RateTarget t)
    {
        var body = new StackPanel { Spacing = 10, Width = Res<double>("TouchTarget") * 7 };
        body.Children.Add(Text($"Interest rate for {t.Name}", "FontBody", "MutedText", bold: true));
        body.Children.Add(Caption($"{t.Account} · the APY on your statement, in percent (e.g. 4.1)", "MutedText"));
        var box = Box("APY %", t.Rate?.ToString("0.##", Us) ?? "", number: true);
        FocusLater(box);
        body.Children.Add(box);
        var note = Caption("", "TileAmber");
        body.Children.Add(note);
        var flyout = new Flyout { Content = body, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Auto };
        void Save()
        {
            if (!decimal.TryParse(box.Text.Trim().TrimEnd('%'), System.Globalization.NumberStyles.Number, Us, out var rate) || rate < 0 || rate > 25)
            {
                note.Text = "Enter the APY in percent, between 0 and 25.";
                return;
            }
            if (_svc?.Find(t.PortfolioId)?.Holdings.FirstOrDefault(h => h.Symbol.Equals(t.Symbol, StringComparison.OrdinalIgnoreCase)) is not { } held)
            {
                note.Text = "That holding is gone.";
                return;
            }
            var copy = held.Copy();
            copy.Rate = rate;
            copy.RateAsOf = DateOnly.FromDateTime(DateTime.Today);
            _svc.UpdateHolding(t.PortfolioId, held.Symbol, copy);
            _concernNote = $"Saved: {t.Name} pays {rate.ToString("0.##", Us)}%.";
            flyout.Hide();
            Render(top: false);
        }
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) Save(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("", "Save", "TileCobalt", Save));
        buttons.Children.Add(Btn("", "Cancel", "PanelBorder", () => flyout.Hide()));
        body.Children.Add(buttons);
        flyout.ShowAt(anchor);
    }

    /// <summary>"Risk, position by position": the risk drill-down's blocks inline, with the full view one tap away.</summary>
    private UIElement RiskPanel(StocksDrilldowns dd)
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(PanelTitle("Risk, position by position"));
        p.Children.Add(Caption("The stock/bond % treats every stock alike; this measures what each position really adds (a year of daily returns).", "MutedText"));
        var i = 0;
        foreach (var b in dd.RiskBlocks().OfType<System.Text.Json.Nodes.JsonObject>()) p.Children.Add(DrillBlock(b, 1000 + i++, "/api/stocks/risk"));
        p.Children.Add(Btn("", "Open the risk view", "PanelBorder", () => OpenDrill("/api/stocks/risk")));
        return Panel(p);
    }

    /// <summary>Opens a holding in the given account (or the account holding most of it).</summary>
    private void OpenHoldingIn(StocksService.StocksSnapshot snap, string symbol, string? pid)
    {
        if (pid is not null && snap.Portfolios.FirstOrDefault(v => v.Portfolio.Id == pid && v.Portfolio.Holdings.Any(x => x.Symbol == symbol)) is { } p)
        {
            _tab = Tab.Accounts;
            _pid = p.Portfolio.Id;
            _symbol = symbol;
            _range = "1M";
            Go(View.Holding);
            return;
        }
        OpenHolding(snap, symbol);
    }

    /// <summary>The story as paragraphs and bullets (<see cref="InsightStory.Blocks"/>), tickers tappable.</summary>
    private static UIElement StoryText(string text)
    {
        var sp = new StackPanel { Spacing = 6 };
        foreach (var b in InsightStory.Blocks(text))
        {
            var tb = Tick(new TextBlock { Text = b.Text, FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), LineHeight = Font("FontBody") * 1.35 });
            if (!b.Bullet) { sp.Children.Add(tb); continue; }
            var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(8, 0, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = "•", FontSize = Font("FontBody"), Foreground = Res<Brush>("AccentText") });
            Grid.SetColumn(tb, 1);
            g.Children.Add(tb);
            sp.Children.Add(g);
        }
        return sp;
    }

    /// <summary>"Moves to consider" on a big day: each action (ticker tappable), size, why and the risk, in its own block.</summary>
    private static UIElement MovesBlock(IReadOnlyList<InsightMove> moves)
    {
        var sp = new StackPanel { Spacing = 8, Padding = new Thickness(14, 10, 14, 12) };
        sp.Children.Add(Text("Moves to consider today", "FontBody", "TileAmber", bold: true));
        var n = 0;
        foreach (var m in moves)
        {
            n++;
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(Tick(new TextBlock { Text = $"{n}. {m.Action}" + (m.Size.Length > 0 ? $" ({m.Size})" : ""), FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }));
            if (m.Why.Length > 0) row.Children.Add(TText(m.Why, "FontCaption", "MutedText"));
            if (m.Risk.Length > 0) row.Children.Add(TText("Risk: " + m.Risk, "FontCaption", "MutedText"));
            sp.Children.Add(row);
        }
        sp.Children.Add(Caption("Ideas for you to decide on; SideCar never trades.", "MutedText"));
        return new Border
        {
            Child = sp, BorderBrush = Res<Brush>("TileAmber"), BorderThickness = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(4),
            Background = Res<Brush>("PanelBorder") is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = 0.35 } : null,
        };
    }

    private UIElement StoryPanel(StoryView s)
    {
        var p = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnSpacing = Res<double>("Gap") };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(PanelTitle("Today's story"));
        var asOf = s.Status == "writing" ? "Writing…" : s.AsOf is { } at ? "Written " + at.ToString(at.Date == DateTime.Today ? "h:mm tt" : "ddd MMM d h:mm tt", Us) : "";
        if (s.NextSlot is { } ns && s.Status != "writing") asOf += (asOf.Length > 0 ? " · " : "") + "next " + ns;
        if (asOf.Length > 0) titles.Children.Add(Caption(asOf, "MutedText"));
        head.Children.Add(titles);
        if (s.Status != "off")
        {
            var refresh = Btn("", s.Status == "writing" ? "Writing…" : "Refresh insights", s.CanRefresh ? "TileCobalt" : "PanelBorder", () =>
            {
                _insightNote = Insights?.RequestRefresh() ?? null;
                if (_insightNote is null) _insightNote = "Writing a fresh story: it takes a minute or two.";
                Render(top: false);
            });
            refresh.IsEnabled = s.Status != "writing";
            Grid.SetColumn(refresh, 1);
            head.Children.Add(refresh);
        }
        p.Children.Add(head);
        if (s.Alerts is { Count: > 0 } alerts)
            foreach (var a in alerts.TakeLast(4))
                p.Children.Add(TText("⚡ " + a.Title + (a.Detail.Length > 0 ? " · " + a.Detail : ""), "FontCaption", "TileAmber"));
        if (s.Text is { Length: > 0 } text)
            p.Children.Add(StoryText(text));
        else
            p.Children.Add(Caption(s.Status switch
            {
                "writing" => "Writing today's story: what moved the portfolio and why.",
                "off" => s.RefreshProblem ?? "Today's story needs the assistant.",
                _ => "No story yet. It's written after the open, at midday and after the close on trading days, or tap Refresh insights.",
            }, "MutedText"));
        if (s.Moves is { Count: > 0 } moves) p.Children.Add(MovesBlock(moves));
        if (s.Watch.Count > 0)
        {
            p.Children.Add(Label("Watch next"));
            foreach (var w in s.Watch) p.Children.Add(TText("• " + w, "FontCaption", "MutedText"));
        }
        if (s.Sources.Count > 0)
        {
            var src = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            foreach (var x in s.Sources.Take(4)) src.Children.Add(Caption("↗ " + x.Title, "AccentText"));
            p.Children.Add(HScroll(src));
        }
        if (s.Error is { } err) p.Children.Add(Caption($"Last try failed ({err}); showing the previous story.", "TileAmber"));
        if (_insightNote is { } note) { p.Children.Add(Caption(note, "AccentText")); _insightNote = null; }
        if (s.Status != "off") p.Children.Add(Caption($"{s.TurnsToday} of {s.DailyTurns} story refreshes used today.", "MutedText"));
        return Panel(p);
    }

    /// <summary>The headline numbers: account total (masked), day change, unrealized G/L, against the S&P, market status.</summary>
    private UIElement HeadlinePanel(StocksService.StocksSnapshot snap, InsightsView v)
    {
        var t = snap.Total;
        var g = new Grid { ColumnSpacing = Res<double>("Gap") * 3 };
        for (var i = 0; i < 4; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        StackPanel Stat(string label, string value, decimal? sign, string? sub = null, string font = "FontTitle")
        {
            var s = new StackPanel();
            s.Children.Add(Caption(label, "MutedText"));
            s.Children.Add(new TextBlock { Text = value, FontSize = Font(font), FontWeight = FontWeights.SemiBold, Foreground = sign is null ? new SolidColorBrush(Microsoft.UI.Colors.White) : ChangeBrush(sign), TextTrimming = TextTrimming.CharacterEllipsis });
            if (sub is not null) s.Children.Add(Caption(sub, "MutedText"));
            return s;
        }
        var cells = new UIElement[]
        {
            Stat("Total market value", t.Priced > 0 ? Total(t.Value) : "--", null, _revealed ? "Hides again 5 min after your last touch" : "Tap the eye to show for 5 minutes", "FontTileValue"),
            Stat("Day change", t.Priced > 0 ? $"{Arrow(t.DayChange)} {Money(t.DayChange, signed: true)}" : "--", t.DayChange, t.DayChangePercent is { } dp ? PctSigned(dp) : null),
            Stat("Unrealized gain/loss", t.Gain is { } gn ? $"{Arrow(gn)} {Money(gn, signed: true)}" : "--", t.Gain,
                (t.GainPercent is { } gp ? PctSigned(gp) : "") + (t.Gain is not null && t.CostCovered < t.Priced ? $" · {t.CostCovered} of {t.Priced} have cost basis" : "")),
            Stat("vs S&P 500", v.Market.VsSpyPts is { } pts ? $"{(pts > 0 ? "+" : pts < 0 ? "−" : "")}{Math.Abs(pts):0.00} pts" : "--", v.Market.VsSpyPts,
                v.Market.Verdict is { } vd ? $"{(vd == "beat" ? "Beat" : vd == "lagged" ? "Lagged" : "Matched")} the S&P (SPY {PctSigned(v.Market.SpyPct)})" : MarketStatus(snap.Clock)),
        };
        for (var i = 0; i < cells.Length; i++) { Grid.SetColumn((FrameworkElement)cells[i], i); g.Children.Add(cells[i]); }
        return Panel(g);
    }

    private UIElement MarketPanel(MarketStrip m)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Markets" + (m.AsOf is { } at ? " · " + at.ToString(at.Date == DateTime.Today ? "h:mm tt" : "ddd h:mm tt", Us) : "")));
        if (m.Items.Count == 0) { p.Children.Add(Caption("Market data loads with the Tradier token.", "MutedText")); return Panel(p); }
        var row = new Grid { ColumnSpacing = Res<double>("Gap") * 2 };
        for (var i = 0; i < m.Items.Count; i++)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var it = m.Items[i];
            var s = new StackPanel();
            s.Children.Add(Caption(it.Label, "MutedText"));
            var main = it.Kind == "yield" && it.Value is { } y ? y.ToString("0.00", Us) + "%" : it.Kind == "index" ? it.Last?.ToString("0.00", Us) ?? "--" : it.Last is { } l ? Money(l) : "--";
            s.Children.Add(new TextBlock { Text = main, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
            var chg = it.Kind == "yield" && it.ChangeBps is { } bps ? $"{Arrow(bps)} {(bps > 0 ? "+" : bps < 0 ? "−" : "")}{Math.Abs(bps):0.#} bps" : PctSigned(it.ChangePct);
            // A rising VIX is bad news: colour it the other way round.
            var sign = it.Symbol == "VIX" ? -(it.ChangePct ?? 0) : it.Kind == "yield" ? it.ChangeBps : it.ChangePct;
            s.Children.Add(new TextBlock { Text = chg, FontSize = Font("FontCaption"), Foreground = ChangeBrush(sign) });
            s.Children.Add(Caption(it.Symbol, "MutedText"));
            Grid.SetColumn(s, i);
            row.Children.Add(s);
        }
        p.Children.Add(row);
        return Panel(p);
    }

    private void OpenHolding(StocksService.StocksSnapshot snap, string symbol)
    {
        var p = snap.Portfolios.Where(v => v.Portfolio.Holdings.Any(x => x.Symbol == symbol))
            .OrderByDescending(v => v.Figures.Holdings.FirstOrDefault(h => h.Symbol == symbol)?.Value ?? 0).FirstOrDefault();
        if (p is null) return;
        _tab = Tab.Accounts;
        _pid = p.Portfolio.Id;
        _symbol = symbol;
        _range = "1M";
        Go(View.Holding);
    }

    private UIElement AttributionPanel(InsightsView v, StocksService.StocksSnapshot snap)
    {
        var p = new StackPanel { Spacing = 6 };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PanelTitle("What moved the portfolio"));
        var seg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var a in v.Attribution)
        {
            var key = a.Period;
            var b = Btn("", key switch { "mtd" => "MTD", "ytd" => "YTD", _ => "Today" }, _attrPeriod == key ? "TileCobalt" : "PanelBorder", () => { _attrPeriod = key; Render(top: false); });
            seg.Children.Add(b);
        }
        Grid.SetColumn(seg, 1);
        head.Children.Add(seg);
        p.Children.Add(head);
        var at = v.Attribution.FirstOrDefault(a => a.Period == _attrPeriod) ?? v.Attribution.FirstOrDefault();
        if (at is null) return Panel(p);
        p.Children.Add(Text($"Portfolio {PctSigned(at.PortfolioPct)} {at.Label.ToLowerInvariant()}", "FontBody", Brush(at.PortfolioPct), bold: true));
        double[] w = [2.6, 1.6, 1.4, 1.2];
        void List(string title, IReadOnlyList<ContributionView> items)
        {
            p.Children.Add(Row(w, Head(title, right: false), Head("$"), Head("Pts"), Head("Return")));
            if (items.Count == 0) p.Children.Add(Caption("None", "MutedText"));
            foreach (var c in items)
            {
                var name = new StackPanel();
                name.Children.Add(Cell(c.Symbol, bold: true));
                if (c.Name is { Length: > 0 } n) name.Children.Add(new TextBlock { Text = n, FontSize = Font("FontCaption") * 0.85, Foreground = Res<Brush>("MutedText"), TextTrimming = TextTrimming.CharacterEllipsis });
                var row = Row(w, name, Fig(Money(c.Dollars, signed: true), brush: ChangeBrush(c.Dollars)), Fig(Pts(c.Points), brush: ChangeBrush(c.Points)), Fig(Pct(c.ChangePct), brush: ChangeBrush(c.ChangePct)));
                var sym = c.Symbol;
                var b = CardButton(row, () => OpenHolding(snap, sym));
                b.Padding = new Thickness(6, 2, 6, 2);
                b.MinHeight = Res<double>("TouchTarget") * 0.9;
                AutomationProperties.SetName(b, $"{c.Symbol} {Money(c.Dollars, signed: true)}");
                p.Children.Add(b);
            }
        }
        List("▲ Contributors", at.Contributors);
        List("▼ Detractors", at.Detractors);
        p.Children.Add(Caption("Pts = percentage points of the whole portfolio's move (weight × return).", "MutedText"));
        return Panel(p);
    }

    private UIElement PerformancePanel(PerformanceView perf)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Performance"));
        double[] w = [2.6, 1.1, 1.1, 1.1, 1.1, 1.2];
        p.Children.Add(Row(w, Head("Account", right: false), Head("Today"), Head("MTD"), Head("YTD"), Head("1Y"), Head("From high")));
        void Add(PerformanceRow r, bool bench)
        {
            var name = new TextBlock { Text = r.Name, FontSize = Font("FontCaption"), FontWeight = bench ? FontWeights.Normal : FontWeights.SemiBold, Foreground = bench ? Res<Brush>("MutedText") : new SolidColorBrush(Microsoft.UI.Colors.White), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement F(decimal? x) => Fig(Pct(x), brush: ChangeBrush(x));
            p.Children.Add(Row(w, name, F(r.Today), F(r.Mtd), F(r.Ytd), F(r.Y1), Fig(r.DrawdownPct is { } d ? d.ToString("0.0", Us) + "%" : "--", brush: Res<Brush>("MutedText"))));
        }
        foreach (var r in perf.Rows) Add(r, false);
        if (perf.Spy is { } spy) Add(spy, true);
        p.Children.Add(Caption(perf.Basis + ". From high = below the 52-week high.", "MutedText"));
        return Panel(p);
    }

    private UIElement ExposurePanel(ExposureView e)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Exposure & risk"));
        var stats = new Grid { ColumnSpacing = Res<double>("Gap") * 2 };
        var items = new (string Label, string Value, string Sub)[]
        {
            ("Top 5 weight", PctPlain(e.Top5Weight), string.Join(", ", e.Top5.Take(5))),
            ("Beta vs S&P", e.Beta is { } b ? b.ToString("0.00", Us) : "--", "1 year, daily"),
            ("Volatility", e.Volatility is { } vo ? vo.ToString("0.0", Us) + "%" : "--", "annualized, 1 year"),
            ("From 52w high", e.DrawdownPct is { } dd ? dd.ToString("0.0", Us) + "%" : "--", e.HighDate is { } hd ? "high " + hd.ToString("MMM d", Us) : ""),
        };
        for (var i = 0; i < items.Length; i++)
        {
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var s = new StackPanel();
            s.Children.Add(Caption(items[i].Label, "MutedText"));
            s.Children.Add(new TextBlock { Text = items[i].Value, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
            s.Children.Add(new TextBlock { Text = items[i].Sub, FontSize = Font("FontCaption") * 0.85, Foreground = Res<Brush>("MutedText"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(s, i);
            stats.Children.Add(s);
        }
        p.Children.Add(stats);
        if (e.Sectors.Count > 0)
        {
            p.Children.Add(Label("By sector / asset class"));
            var max = e.Sectors.Max(x => x.Weight);
            foreach (var s in e.Sectors.Take(9)) p.Children.Add(Bar(s.Name, s.Weight, max, s.Name is SectorMap.Cash or SectorMap.FixedIncome or SectorMap.Bonds ? "TileTeal" : "TileCobalt"));
            if (e.Sectors.Count > 9) p.Children.Add(Caption($"+{e.Sectors.Count - 9} more under {e.Sectors.Skip(9).Sum(x => x.Weight):0.0}%", "MutedText"));
        }
        if (e.Clusters.Count > 0)
        {
            // Exposure, not a risk warning: these holdings tend to move together.
            p.Children.Add(Label("Exposure: holdings that move together (correlated over 6 months)"));
            foreach (var c in e.Clusters.Take(5))
                p.Children.Add(Text($"{c.Label}: {string.Join(", ", c.Symbols.Take(6))}{(c.Symbols.Count > 6 ? $" +{c.Symbols.Count - 6}" : "")} = {c.Weight:0.0}% (corr {c.Correlation:0.00})", "FontCaption", "MutedText"));
        }
        p.Children.Add(Caption($"Cash {PctPlain(e.CashPct)} · Fixed income (CDs, bonds) {PctPlain(e.FixedPct)}" +
                               (e.SectorsKnown < e.Stocks ? $" · sector known for {e.SectorsKnown} of {e.Stocks}" : ""), "MutedText"));
        return Panel(p);
    }

    private UIElement IncomePanel(IncomeView inc, MaturitySummary? maturities)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Income"));
        var stats = new Grid { ColumnSpacing = Res<double>("Gap") * 2 };
        var items = new (string, string)[]
        {
            ("Next 30 days", Money(inc.Next30)), ("Next 90 days", Money(inc.Next90)),
            ("Yield (TTM)", PctPlain(inc.TtmYieldPct, "0.00")), ("Forward yield", PctPlain(inc.ForwardYieldPct, "0.00")),
        };
        for (var i = 0; i < items.Length; i++)
        {
            stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var s = new StackPanel();
            s.Children.Add(Caption(items[i].Item1, "MutedText"));
            s.Children.Add(new TextBlock { Text = items[i].Item2, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
            Grid.SetColumn(s, i);
            stats.Children.Add(s);
        }
        p.Children.Add(stats);
        p.Children.Add(Caption($"Forward annual income {Money(inc.ForwardAnnual)} (dividends at the current rate + CD/bond coupons) · trailing 12 months {Money(inc.Trailing12)}", "MutedText"));
        var upcoming = inc.Upcoming.Where(i => i.Kind is "dividend" or "coupon").Take(8).ToList();
        if (upcoming.Count > 0)
        {
            double[] w = [1.4, 1.4, 1.4, 1.6];
            p.Children.Add(Row(w, Head("Pay date", right: false), Head("Holding", right: false), Head("Per share"), Head("Amount")));
            foreach (var i in upcoming)
                p.Children.Add(Row(w, Cell(i.Date.ToString("ddd MMM d", Us)), Cell(i.Kind == "coupon" ? $"{i.Name ?? i.Symbol} (coupon)" : i.Symbol, bold: true),
                    Fig(i.Kind == "coupon" ? i.PerShare.ToString("0.###", Us) + "% of face" : i.PerShare.ToString("$0.00##", Us)),
                    Fig(Money(i.Amount) + (i.Estimated ? " est." : ""), brush: i.Estimated ? Res<Brush>("MutedText") : null)));
        }
        if (maturities is not null) p.Children.Add(MaturitiesLine(maturities));
        else if (inc.MaturingNext90 > 0) p.Children.Add(Text($"⏳ {Money(inc.MaturingNext90)} of CD/bond principal matures in the next 90 days.", "FontCaption", "TileAmber"));
        p.Children.Add(Caption($"Dividend history for {inc.Covered} of {inc.Stocks} securities (Tradier fundamentals). est. = projected from the payment pattern; CD/bond coupons are estimated semiannually to maturity; special dividends don't count toward the forward rate.", "MutedText"));
        return Panel(p);
    }

    private UIElement CalendarPanel(IReadOnlyList<CalendarItem> items, MaturitySummary? maturities = null)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(PanelTitle("Calendar"));
        // CD / bond maturities as one line that expands, instead of one calendar entry per CD.
        if (maturities is not null)
        {
            p.Children.Add(MaturitiesLine(maturities));
            items = items.Where(i => i.Kind != "maturity").ToList();
        }
        if (items.Count == 0) { p.Children.Add(Caption("Nothing in the next 30 days.", "MutedText")); return Panel(p); }
        // Holidays, earnings and maturities; estimated ex-dates are left to Income. The next 7 days show; the rest
        // folds into "See N more" (open / closed remembered while the app runs).
        var list = items.Where(i => i.Kind != "exdiv" || !i.Text.EndsWith("(est.)", StringComparison.Ordinal)).ToList();
        var restEst = items.Count(i => i.Kind == "exdiv" && i.Text.EndsWith("(est.)", StringComparison.Ordinal));
        var today = DateOnly.FromDateTime(DateTime.Today);
        var near = list.Where(i => i.Date <= today.AddDays(7)).ToList();
        var later = list.Where(i => i.Date > today.AddDays(7)).ToList();
        void Days(IEnumerable<CalendarItem> part)
        {
            foreach (var day in part.GroupBy(i => i.Date))
            {
                p.Children.Add(Text(day.Key == today ? "Today" : day.Key.ToString("ddd MMM d", Us), "FontCaption", "AccentText", bold: true));
                foreach (var i in day)
                {
                    var glyph = i.Kind switch { "earnings" => "◆", "exdiv" => "$", "maturity" => "⏳", "holiday" => "⛔", "earlyclose" => "◐", _ => "•" };
                    var brush = i.Kind is "holiday" or "earlyclose" or "maturity" ? "TileAmber" : "MutedText";
                    p.Children.Add(Text($"  {glyph} {i.Text}" + (i.Detail is { Length: > 0 } d && i.Kind == "maturity" ? $" · {d}" : ""), "FontCaption", brush));
                }
            }
        }
        if (near.Count == 0) p.Children.Add(Caption("Nothing in the next 7 days.", "MutedText"));
        Days(near);
        if (later.Count > 0)
        {
            if (_calendarMore) Days(later.Take(40));
            p.Children.Add(Btn("", _calendarMore ? "See less" : $"See {later.Count} more", "PanelBorder", () => { _calendarMore = !_calendarMore; Render(top: false); }));
        }
        if (restEst > 0) p.Children.Add(Caption($"+{restEst} projected ex-dividend dates (see Income).", "MutedText"));
        return Panel(p);
    }

    /// <summary>Calendar items after the next 7 days are shown (remembered while the app runs).</summary>
    private bool _calendarMore;

    /// <summary>
    /// "Position monitor": each monitored holding (tap the symbol for the holding: name, last reviewed, next check,
    /// sensitivity, the last look's reason and outcome), then the recent runs (time, symbols, reason, result, card kind;
    /// a card-producing one opens Workstream), or why there are none yet.
    /// </summary>
    private UIElement MonitorInsightPanel(MonitorView m, StocksService.StocksSnapshot snap)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Position monitor"));
        p.Children.Add(Text(m.Monitored == 0 ? "No positions monitored yet" : $"{m.Monitored} position{(m.Monitored == 1 ? "" : "s")} monitored", "FontBody", "MutedText", bold: true));
        if (m.Enabled) p.Children.Add(Caption($"{m.TurnsToday} of {m.DailyTurns} monitor looks used today" + (m.LastSweep is { } ls ? $" · last sweep {ls}" : "") + ".", "MutedText"));
        if (m.Monitored == 0)
            p.Children.Add(Caption("Turn Monitor on for a holding (open it from Accounts) and SideCar watches it like a portfolio manager.", "MutedText"));
        string When(DateTime t) => t.ToString(t.Date == DateTime.Today ? "h:mm tt" : "MMM d h:mm tt", Us);
        foreach (var h in m.MonitoredList ?? [])
        {
            var row = new StackPanel { Spacing = 2, Padding = new Thickness(0, 4, 0, 4) };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            head.Children.Add(Btn("", "◉ " + h.Symbol, "TileCobalt", () => OpenHoldingIn(snap, h.Symbol, h.PortfolioId)));
            var name = h.Name is { Length: > 0 } n && !n.Equals(h.Symbol, StringComparison.OrdinalIgnoreCase) ? n : null;
            var line = string.Join(" · ", new[] { name, string.Join(", ", h.Accounts) }.Where(x => x is { Length: > 0 }));
            if (line.Length > 0) { var t = Caption(line, "MutedText"); t.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(t); }
            row.Children.Add(HScroll(head));
            var facts = new List<string> { h.LastReviewed is { } lr ? "Reviewed " + When(lr) : h.HasFile ? "Not reviewed yet" : "Setup pending (no position file yet)" };
            if (h.Sensitivity is { } s) facts.Add($"sensitivity {s.ToString("0.##", Us)}");
            row.Children.Add(Caption(string.Join(" · ", facts), "MutedText"));
            if (h.NextCheck is { Length: > 0 } nc) row.Children.Add(TText("Next check: " + nc, "FontCaption", "MutedText"));
            if (h.LastLook is { } look) row.Children.Add(Caption($"Last look{(h.LastLookAt is { } la ? " " + When(la) : "")}: {look}", "MutedText"));
            p.Children.Add(row);
        }
        var runs = m.Runs ?? [];
        if (m.Empty is { } why) p.Children.Add(Caption(why, "TileAmber"));
        if (runs.Count > 0)
        {
            p.Children.Add(Label("Recent looks"));
            foreach (var r in runs.Take(10))
            {
                var card = r.Card is "" or "none" ? "nothing published" : r.Card;
                var text = $"{When(r.At)} · {string.Join(", ", r.Symbols.Take(4))}{(r.Symbols.Count > 4 ? $" +{r.Symbols.Count - 4}" : "")} · {r.Kind} · {(r.Result == "ok" ? card : r.Result)}"
                           + (r.Title.Length > 0 ? " · " + r.Title : "");
                var published = r.Card is not ("" or "none") && !r.Card.EndsWith("activity", StringComparison.Ordinal);
                if (published && WorkStreamRequested is { } open)
                {
                    var b = new Button
                    {
                        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = Font("FontCaption"), Foreground = Res<Brush>(r.Card.StartsWith("decision", StringComparison.Ordinal) ? "TileAmber" : "AccentText") },
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                        MinHeight = Res<double>("TouchTarget"), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0),
                    };
                    b.Click += (_, _) => open();
                    p.Children.Add(b);
                }
                else p.Children.Add(TText(text, "FontCaption", r.Result.StartsWith("error", StringComparison.Ordinal) ? "TileAmber" : "MutedText"));
            }
        }
        else if (m.Items.Count == 0 && m.Monitored > 0 && m.Empty is null)
            p.Children.Add(Caption("No findings in the last two weeks: nothing needed your attention.", "MutedText"));
        if (runs.Any(r => r.Card is not ("" or "none")) && WorkStreamRequested is { } ws) p.Children.Add(Btn("", "Open Workstream", "PanelBorder", ws));
        return Panel(p);
    }

    // ---- Account detail: the compact strip and the professional extras ------------------------------

    /// <summary>The one-line insights strip on an account: today vs the S&P, the account's day and unrealized G/L.</summary>
    private UIElement AccountStrip(StocksService.PortfolioView v, AccountInsights? a)
    {
        var f = v.Figures;
        var parts = new List<(string, decimal?)>
        {
            ($"Today {PctSigned(f.DayChangePercent)}", f.DayChangePercent),
            (a?.SpyPct is { } sp ? $"S&P {PctSigned(sp)}" : "", null),
            ($"Day {Money(f.DayChange, signed: true)}", f.DayChange),
            (f.Gain is { } g ? $"Unrealized {Money(g, signed: true)} ({Pct(f.GainPercent)})" : "", f.Gain),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        foreach (var (text, sign) in parts.Where(x => x.Item1.Length > 0))
            row.Children.Add(new TextBlock { Text = text, FontSize = Font("FontCaption"), Foreground = sign is null ? Res<Brush>("MutedText") : ChangeBrush(sign) });
        return HScroll(row);
    }

    private UIElement AllocationPanel(AccountInsights a)
    {
        var g = new Grid { ColumnSpacing = Res<double>("Gap") * 3 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        StackPanel Bars(string title, IReadOnlyList<SectorView> list)
        {
            var s = new StackPanel { Spacing = 4 };
            s.Children.Add(PanelTitle(title));
            if (list.Count == 0) s.Children.Add(Caption("Nothing priced yet.", "MutedText"));
            var max = list.Count > 0 ? list.Max(x => x.Weight) : 1;
            foreach (var x in list.Take(8)) s.Children.Add(Bar(x.Name, x.Weight, max, x.Name is "Cash" or "CDs & bonds" or "Bond funds" or SectorMap.Cash or SectorMap.FixedIncome or SectorMap.Bonds ? "TileTeal" : "TileCobalt"));
            if (list.Count > 8) s.Children.Add(Caption($"+{list.Count - 8} more", "MutedText"));
            return s;
        }
        var left = Bars("Asset allocation", a.AssetClasses);
        var right = Bars("Sectors", a.Sectors);
        Grid.SetColumn(right, 1);
        g.Children.Add(left);
        g.Children.Add(right);
        return Panel(g);
    }

    private UIElement AccountPerformancePanel(AccountInsights a)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Performance vs S&P 500"));
        double[] w = [2.4, 1.1, 1.1, 1.1, 1.1, 1.2];
        p.Children.Add(Row(w, Head("", right: false), Head("Today"), Head("MTD"), Head("YTD"), Head("1Y"), Head("From high")));
        foreach (var (r, bench) in new[] { (a.Performance, false), (a.Spy, true) })
        {
            FrameworkElement F(decimal? x) => Fig(Pct(x), brush: ChangeBrush(x));
            var name = new TextBlock { Text = bench ? r.Name : "This account", FontSize = Font("FontCaption"), Foreground = bench ? Res<Brush>("MutedText") : new SolidColorBrush(Microsoft.UI.Colors.White), FontWeight = bench ? FontWeights.Normal : FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(Row(w, name, F(r.Today), F(r.Mtd), F(r.Ytd), F(r.Y1), Fig(r.DrawdownPct is { } d ? d.ToString("0.0", Us) + "%" : "--", brush: Res<Brush>("MutedText"))));
        }
        p.Children.Add(Caption($"Beta {(a.Beta is { } b ? b.ToString("0.00", Us) : "--")} · volatility {(a.Volatility is { } v ? v.ToString("0.0", Us) + "%" : "--")} (1 year) · today's holdings at past prices.", "MutedText"));
        return Panel(p);
    }

    private UIElement IncomeByHoldingPanel(AccountInsights a, StocksService.PortfolioView v)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("Income by holding"));
        p.Children.Add(Text($"{Money(a.Income.Annual)} a year · yield {PctPlain(a.Income.YieldPct, "0.00")}", "FontBody", "MutedText", bold: true));
        var rows = a.Income.Holdings.Where(h => h.Annual is > 0).OrderByDescending(h => h.Annual).Take(12).ToList();
        if (rows.Count == 0) { p.Children.Add(Caption("No dividends, distributions or coupons found yet (fundamentals load over a few minutes).", "MutedText")); return Panel(p); }
        double[] w = [2.2, 1.5, 1.0, 1.9];
        p.Children.Add(Row(w, Head("Holding", right: false), Head("Annual"), Head("Yield"), Head("Next ex-date")));
        foreach (var h in rows)
        {
            var stored = v.Portfolio.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol);
            var title = stored?.IsManual == true ? KindTitle(stored) : h.Symbol;
            p.Children.Add(Row(w, Cell(title, bold: true), Fig(Money(h.Annual!.Value)), Fig(PctPlain(h.YieldPct, "0.00")),
                Fig(h.NextExDate is { } d ? d.ToString("MMM d", Us) + (h.NextExAmount is { } amt ? $" · {amt.ToString("$0.00##", Us)}" : "") + (h.NextExEstimated ? " est." : "") : stored?.KindOrStock == HoldingKinds.Fixed ? "coupon" : "--",
                    brush: h.NextExEstimated ? Res<Brush>("MutedText") : null)));
        }
        if (a.Income.Holdings.Count(h => h.Annual is > 0) > rows.Count) p.Children.Add(Caption($"+{a.Income.Holdings.Count(h => h.Annual is > 0) - rows.Count} more paying holdings", "MutedText"));
        return Panel(p);
    }

    private UIElement LadderPanel(AccountInsights a)
    {
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(PanelTitle("CD & bond ladder"));
        if (a.Maturities is { } ms) p.Children.Add(MaturitiesLine(ms));
        var max = a.Ladder.Max(r => r.Face);
        double[] w = [1.3, 4, 1.6, 1.0];
        p.Children.Add(Row(w, Head("Matures", right: false), Head("", right: false), Head("Face"), Head("Avg rate")));
        foreach (var r in a.Ladder)
        {
            var track = new Grid { Height = Font("FontCaption") * 0.7, VerticalAlignment = VerticalAlignment.Center, Background = Res<Brush>("PanelBorder"), CornerRadius = new CornerRadius(3) };
            var frac = max > 0 ? (double)(r.Face / max) : 0;
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.001), GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.001), GridUnitType.Star) });
            track.Children.Add(new Border { Background = Res<Brush>(r.Bucket == "Matured" ? "TileAmber" : "TileTeal"), CornerRadius = new CornerRadius(3) });
            var label = r.Bucket == "Matured" ? "Matured" : r.Bucket.Length == 7 ? r.Start.ToString("MMM yyyy", Us) : r.Bucket;
            p.Children.Add(Row(w, Cell(label, bold: true), track, Fig(Money(r.Face)), Fig(r.AverageRate is { } ar ? ar.ToString("0.00", Us) + "%" : "--")));
            foreach (var h in r.Holdings)
                p.Children.Add(Caption($"    {h.Name ?? h.Symbol} · {(h.Maturity is { } m ? m.ToString("MMM d, yyyy", Us) : "")} · {(h.Rate is { } rt ? rt.ToString("0.00", Us) + "%" : "rate --")} · {Money(h.Face)} face", "MutedText"));
        }
        return Panel(p);
    }

    // Whether the maturities line is expanded (for this session; every copy of the line follows it).
    private bool _maturitiesOpen;

    /// <summary>
    /// Upcoming CD / bond maturities as one tappable line ("⏳ CD/bond maturities: $25K next 7 days · $32K in 8–30 days ·
    /// $40K later") that expands in place to each window and its CDs (name, maturity date, rate, face). Per-holding
    /// amounts: never masked.
    /// </summary>
    private UIElement MaturitiesLine(MaturitySummary m)
    {
        var matured = m.Buckets.Any(b => b.Key == "matured");
        var details = new StackPanel { Spacing = 2, Visibility = _maturitiesOpen ? Visibility.Visible : Visibility.Collapsed, Margin = new Thickness(Font("FontCaption"), 0, 0, 0) };
        foreach (var b in m.Buckets)
        {
            details.Children.Add(Text($"{char.ToUpper(b.Label[0], Us)}{b.Label[1..]} · {Money(b.Face)}", "FontCaption", b.Key == "matured" ? "TileAmber" : "AccentText", bold: true));
            foreach (var h in b.Items)
                details.Children.Add(Caption($"   {h.Name ?? h.Symbol} · {(h.Maturity is { } d ? d.ToString("MMM d, yyyy", Us) : "")} · {(h.Rate is { } r ? r.ToString("0.00", Us) + "%" : "rate --")} · {Money(h.Face)} face", "MutedText"));
        }
        var text = new TextBlock
        {
            Text = $"{(_maturitiesOpen ? "▾" : "▸")} ⏳ CD/bond maturities: {m.Line}", FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap,
            Foreground = Res<Brush>(matured ? "TileAmber" : "AccentText"),
        };
        var head = new Button
        {
            Content = text, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0),
            MinHeight = Res<double>("TouchTarget"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(head, "CD and bond maturities: " + m.Line + (_maturitiesOpen ? ". Tap to collapse" : ". Tap to expand"));
        head.Click += (_, _) =>
        {
            _maturitiesOpen = !_maturitiesOpen;
            details.Visibility = _maturitiesOpen ? Visibility.Visible : Visibility.Collapsed;
            text.Text = $"{(_maturitiesOpen ? "▾" : "▸")} ⏳ CD/bond maturities: {m.Line}";
        };
        var wrap = new StackPanel { Spacing = 2 };
        wrap.Children.Add(head);
        wrap.Children.Add(details);
        return wrap;
    }

    /// <summary>A 52-week range bar with the current price marker.</summary>
    private static UIElement RangeBar(decimal lo, decimal hi, decimal now)
    {
        var s = new StackPanel { Spacing = 2 };
        var frac = hi > lo ? (double)Math.Clamp((now - lo) / (hi - lo), 0m, 1m) : 0.5;
        var track = new Grid { Height = Font("FontCaption") * 0.9 };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.001), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.001), GridUnitType.Star) });
        var line = new Border { Height = 4, Background = Res<Brush>("PanelBorder"), VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(2) };
        Grid.SetColumnSpan(line, 3);
        track.Children.Add(line);
        var marker = new Border { Width = 8, Background = Res<Brush>("AccentText"), CornerRadius = new CornerRadius(3) };
        Grid.SetColumn(marker, 1);
        track.Children.Add(marker);
        s.Children.Add(track);
        var labels = new Grid();
        labels.Children.Add(new TextBlock { Text = Money(lo), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText") });
        labels.Children.Add(new TextBlock { Text = $"{frac * 100:0}% of range", FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), HorizontalAlignment = HorizontalAlignment.Center });
        labels.Children.Add(new TextBlock { Text = Money(hi), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), HorizontalAlignment = HorizontalAlignment.Right });
        s.Children.Add(labels);
        return s;
    }

    private static string Cap(decimal? v) => v switch
    {
        null => "--",
        >= 1_000_000_000_000 => $"${v / 1e12m:0.00}T",
        >= 1_000_000_000 => $"${v / 1e9m:0.0}B",
        >= 1_000_000 => $"${v / 1e6m:0}M",
        _ => Money(v.Value),
    };

    /// <summary>Key stats (market cap, P/E, yield, beta, 52-week range, avg volume, next earnings, ex-div) loaded from fundamentals.</summary>
    private async Task LoadStatsAsync(string symbol, StackPanel host, Tradier.Quote? q)
    {
        if (Insights is not { } ins) return;
        HoldingStats st;
        try { st = await Task.Run(() => ins.StatsAsync(symbol)); }
        catch (Exception) { host.Children.Clear(); host.Children.Add(Caption("Key stats aren't available right now.", "MutedText")); return; }
        if (_view != View.Holding || _symbol != symbol) return;
        host.Children.Clear();
        host.Children.Add(PanelTitle("Key stats"));
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 8 };
        for (var c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var items = new (string, string)[]
        {
            ("Market cap", Cap(st.MarketCap)), ("P/E (ttm)", st.Pe is { } pe ? pe.ToString("0.0", Us) : "--"),
            ("Dividend yield", st.DividendYieldPct is { } y ? y.ToString("0.00", Us) + "%" : "--"), ("Beta", st.Beta is { } b ? b.ToString("0.00", Us) : "--"),
            ("Annual dividend", st.AnnualDividend is { } ad ? ad.ToString("$0.00##", Us) : "--"), ("Avg volume", Big(st.AverageVolume ?? q?.AverageVolume)),
            ("Next earnings", st.NextEarnings is { } ne ? ne.ToString("ddd MMM d", Us) : "--"),
            ("Ex-dividend", st.NextExDate is { } ex ? ex.ToString("MMM d", Us) + (st.NextExAmount is { } amt ? $" · {amt.ToString("$0.00##", Us)}" : "") + (st.NextExEstimated ? " est." : "") : "--"),
        };
        for (var i = 0; i < items.Length; i++)
        {
            if (i % 4 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cell = new StackPanel();
            cell.Children.Add(Caption(items[i].Item1, "MutedText"));
            cell.Children.Add(new TextBlock { Text = items[i].Item2, FontSize = Font("FontBody"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetRow(cell, i / 4);
            Grid.SetColumn(cell, i % 4);
            grid.Children.Add(cell);
        }
        host.Children.Add(grid);
        var lo = st.Week52Low ?? q?.Week52Low;
        var hi = st.Week52High ?? q?.Week52High;
        if (lo is { } l && hi is { } h && q?.Last is { } last)
        {
            host.Children.Add(Label("52-week range"));
            host.Children.Add(RangeBar(l, h, last));
        }
        host.Children.Add(Caption($"Sector: {st.Sector}" + (st.FundamentalsAsOf is { } fa ? $" · fundamentals as of {fa.ToString("MMM d", Us)} (Tradier / Morningstar)" : ""), "MutedText"));
    }
}

public sealed partial class StocksPage
{
    /// <summary>
    /// A price chart drawn to its real width (redrawn on resize): the line, a dashed previous-close line (1D), a dotted
    /// cost-basis line for your position, the price scale, and tap / drag to read a point (time and price).
    /// </summary>
    /// <param name="touched">Told true when a finger / pen / mouse goes down on the chart (and on each read), false when
    /// it lifts or the pointer is lost, so the page can hold its periodic redraw while the chart is in use.</param>
    private static FrameworkElement InteractiveChart(IReadOnlyList<(DateTime Time, decimal Price)> points, double height, Brush stroke,
        decimal? prevClose, decimal? cost, string timeFormat, Action<bool>? touched = null)
    {
        var values = points.Select(p => p.Price).ToList();
        var lo = values.Min();
        var hi = values.Max();
        var refs = new List<(decimal Value, Brush Brush, string Label, bool Dotted)>();
        if (prevClose is { } pc) refs.Add((pc, Res<Brush>("MutedText"), "Prev close " + Money(pc), false));
        // A cost far outside the range would squash the line: only drawn when within 40% of the range's span.
        if (cost is { } c && c > 0 && c >= lo - (hi - lo) * 0.4m && c <= hi + (hi - lo) * 0.4m) refs.Add((c, Res<Brush>("TileAmber"), "Your cost " + Money(c), true));
        var min = refs.Count > 0 ? Math.Min(lo, refs.Min(r => r.Value)) : lo;
        var max = refs.Count > 0 ? Math.Max(hi, refs.Max(r => r.Value)) : hi;
        var span = max - min;
        if (span == 0) span = Math.Max(0.01m, Math.Abs(max) * 0.01m);
        var canvas = new Canvas { Height = height, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var readout = new TextBlock { FontSize = Font("FontCaption"), Foreground = Res<Brush>("AccentText"), Text = "Tap the chart to read a price", TextWrapping = TextWrapping.Wrap };
        var thickness = Math.Max(2, Font("FontCaption") / 9);
        double Y(decimal v) => (double)((max - v) / span) * (height - 4) + 2;
        void Draw()
        {
            canvas.Children.Clear();
            var w = canvas.ActualWidth;
            if (w <= 0) return;
            foreach (var r in refs)
            {
                var dash = new DoubleCollection();
                foreach (var d in r.Dotted ? new double[] { 1, 3 } : new double[] { 6, 4 }) dash.Add(d);
                canvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = Y(r.Value), Y2 = Y(r.Value), Stroke = r.Brush, StrokeThickness = 1.5, StrokeDashArray = dash });
                var label = new TextBlock { Text = r.Label, FontSize = Font("FontCaption") * 0.8, Foreground = r.Brush };
                Canvas.SetLeft(label, 4);
                Canvas.SetTop(label, Math.Max(0, Y(r.Value) - Font("FontCaption") * 1.05));
                canvas.Children.Add(label);
            }
            var poly = new Polyline { Stroke = stroke, StrokeThickness = thickness, StrokeLineJoin = PenLineJoin.Round };
            for (var i = 0; i < values.Count; i++) poly.Points.Add(new Windows.Foundation.Point(values.Count == 1 ? 0 : i * w / (values.Count - 1), Y(values[i])));
            canvas.Children.Add(poly);
        }
        void Read(Windows.Foundation.Point at)
        {
            var w = canvas.ActualWidth;
            if (w <= 0 || values.Count == 0) return;
            var i = (int)Math.Round(Math.Clamp(at.X / w, 0, 1) * (values.Count - 1));
            Draw();
            var x = values.Count == 1 ? 0 : i * w / (values.Count - 1);
            canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = height, Stroke = Res<Brush>("AccentText"), StrokeThickness = 1.5 });
            var dot = new Ellipse { Width = thickness * 4, Height = thickness * 4, Fill = Res<Brush>("AccentText") };
            Canvas.SetLeft(dot, x - thickness * 2);
            Canvas.SetTop(dot, Y(values[i]) - thickness * 2);
            canvas.Children.Add(dot);
            readout.Text = $"{points[i].Time.ToString(timeFormat, Us)} · {Money(values[i])} · {Pct(StockMath.PercentChange(prevClose ?? values[0], values[i]))} vs {(prevClose is null ? "start" : "prev close")}" +
                           (cost is { } cc && cc > 0 ? $" · {Pct(StockMath.PercentChange(cc, values[i]))} vs your cost" : "");
        }
        canvas.SizeChanged += (_, _) => Draw();
        canvas.PointerPressed += (_, e) => { canvas.CapturePointer(e.Pointer); touched?.Invoke(true); Read(e.GetCurrentPoint(canvas).Position); };
        canvas.PointerMoved += (_, e) =>
        {
            if (!e.Pointer.IsInContact && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
            touched?.Invoke(e.Pointer.IsInContact);
            Read(e.GetCurrentPoint(canvas).Position);
        };
        canvas.PointerReleased += (_, e) => { canvas.ReleasePointerCapture(e.Pointer); touched?.Invoke(false); };
        canvas.PointerCaptureLost += (_, _) => touched?.Invoke(false);
        canvas.PointerCanceled += (_, _) => touched?.Invoke(false);
        var chart = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.Children.Add(canvas);
        var scale = new Grid();
        scale.Children.Add(new TextBlock { Text = Money(max), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), VerticalAlignment = VerticalAlignment.Top });
        scale.Children.Add(new TextBlock { Text = Money(min), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), VerticalAlignment = VerticalAlignment.Bottom });
        Grid.SetColumn(scale, 1);
        chart.Children.Add(scale);
        var axis = new Grid();
        axis.Children.Add(new TextBlock { Text = points[0].Time.ToString(timeFormat, Us), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText") });
        axis.Children.Add(new TextBlock { Text = points[^1].Time.ToString(timeFormat, Us), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetRow(axis, 1);
        chart.Children.Add(axis);
        Grid.SetRow(readout, 2);
        Grid.SetColumnSpan(readout, 2);
        chart.Children.Add(readout);
        return chart;
    }
}
