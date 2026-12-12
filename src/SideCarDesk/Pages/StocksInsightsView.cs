using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Stocks page's tabs (Insights | Discover | Accounts | Retirement) and the portfolio-manager views: the Insights dashboard
/// (Today's story, market strip, attribution, performance, exposure and risk, income, calendar, monitor highlights),
/// the account detail's extras (allocation, income by holding, performance vs the S&amp;P 500, CD ladder) and shared
/// table / bar / figure helpers. Privacy: only account totals are masked (see <see cref="StocksPage.Total"/>); totals
/// elsewhere are percentages.
/// </summary>
public sealed partial class StocksPage
{
    private enum StocksTab { Insights, Discover, Accounts, Retirement }

    /// <summary>The last tab, for this run of the app (not saved).</summary>
    private static StocksTab s_lastTab = StocksTab.Insights;
    private StocksTab _tab = s_lastTab;
    private string _attrPeriod = "today";
    private bool _sortDesc = true;
    private bool _visible;
    private bool _polling;

    private readonly StackPanel _insights = new() { Spacing = 12 };
    private readonly StackPanel _retirement = new() { Spacing = 12 };

    private void SetTab(StocksTab tab)
    {
        _tab = tab;
        s_lastTab = tab;
        Draw();
    }

    /// <summary>Opens a portfolio (Accounts tab, detail).</summary>
    private void OpenPortfolio(string? id)
    {
        _pid = id;
        _symbol = null;
        if (id is not null) { _tab = StocksTab.Accounts; s_lastTab = _tab; }
    }

    // ---- Formatting ----

    private static string PctA(double? v) => v is { } d ? (d > 0 ? "▲ " : d < 0 ? "▼ " : "") + (d == 0 ? "0.00%" : Pct(d)) : "--";
    private static string Pts(double? v) => v is { } d ? (d > 0 ? "+" : "") + d.ToString("0.00", Us) + " pts" : "--";
    private static string P1(double? v) => v is { } d ? d.ToString("0.0", Us) + "%" : "--";
    private static string Bps(double? v) => v is { } d ? (d > 0 ? "+" : "") + d.ToString("0.#", Us) + " bps" : "";
    private static string Date(string? iso, string format = "MMM d") =>
        iso is not null && DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString(format, Us) : iso ?? "";
    private static string Big(double? v) => v switch
    {
        null or <= 0 => "--", // no market cap from Tradier (ETFs, some funds)
        { } d when Math.Abs(d) >= 1e12 => "$" + (d / 1e12).ToString("0.00", Us) + "T",
        { } d when Math.Abs(d) >= 1e9 => "$" + (d / 1e9).ToString("0.00", Us) + "B",
        { } d when Math.Abs(d) >= 1e6 => "$" + (d / 1e6).ToString("0.0", Us) + "M",
        _ => Money(v),
    };

    /// <summary>A right-aligned number cell (Segoe UI's digits are tabular, so columns line up).</summary>
    private static TextBlock NumCell(string text, string brush = "TextFillColorPrimaryBrush", double size = 14, bool bold = false) => new()
    {
        Text = text, Foreground = Res(brush), FontSize = size, HorizontalAlignment = HorizontalAlignment.Right, TextAlignment = TextAlignment.Right,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Cell(string text, double size = 14, bool bold = false, string? brush = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        Foreground = Res(brush ?? "TextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Caps(string text) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText"), CharacterSpacing = 60,
    };

    /// <summary>A grid table: column widths (star when &gt; 0, pixels when &lt; 0), rows added with <see cref="AddRow"/>.</summary>
    private static Grid Table(params double[] widths)
    {
        var g = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        foreach (var w in widths)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w, GridUnitType.Star) : new GridLength(-w) });
        return g;
    }

    private static void AddRow(Grid g, params UIElement?[] cells)
    {
        var r = g.RowDefinitions.Count;
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < cells.Length; i++)
        {
            if (cells[i] is not { } c) continue;
            Grid.SetRow((FrameworkElement)c, r);
            Grid.SetColumn((FrameworkElement)c, i);
            g.Children.Add(c);
        }
    }

    /// <summary>A labelled figure: small caps label over a value.</summary>
    private static StackPanel Figure(string label, string value, string brush = "TextFillColorPrimaryBrush", double size = 20, string? note = null)
    {
        var sp = new StackPanel { Spacing = 2, MinWidth = 150 };
        sp.Children.Add(Caps(label));
        sp.Children.Add(new TextBlock { Text = value, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Res(brush) });
        if (note is not null) sp.Children.Add(Muted(note, 12));
        return sp;
    }

    /// <summary>A horizontal bar of <paramref name="pct"/> (0-100) with a label and value; colour optional.</summary>
    private static Grid Bar(string label, double pct, string value, string brush = "AccentText", double labelWidth = 170)
    {
        var g = new Grid { ColumnSpacing = 10 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        var name = Cell(label, 13);
        g.Children.Add(name);
        var track = new Grid { Height = 10, VerticalAlignment = VerticalAlignment.Center, Background = Res("PanelBorder"), CornerRadius = new CornerRadius(5) };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(pct, 0, 100), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 100 - Math.Clamp(pct, 0, 100)), GridUnitType.Star) });
        track.Children.Add(new Border { Background = Res(brush), CornerRadius = new CornerRadius(5) });
        Grid.SetColumn(track, 1);
        g.Children.Add(track);
        var v = NumCell(value, size: 13);
        Grid.SetColumn(v, 2);
        g.Children.Add(v);
        AutomationProperties.SetName(g, $"{label} {value}");
        return g;
    }

    /// <summary>A dashboard card: title, optional subtitle, content.</summary>
    private static Border Panel(string title, UIElement content, string? subtitle = null, UIElement? action = null)
    {
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(Heading(title, 17));
        if (subtitle is not null) titles.Children.Add(Muted(subtitle, 12));
        head.Children.Add(titles);
        if (action is FrameworkElement a) { a.VerticalAlignment = VerticalAlignment.Top; Grid.SetColumn(a, 1); head.Children.Add(a); }
        var sp = new StackPanel { Spacing = 10 };
        sp.Children.Add(head);
        sp.Children.Add(content);
        var card = Card(sp);
        card.CornerRadius = new CornerRadius(8);
        card.Padding = new Thickness(18, 14, 18, 16);
        return card;
    }

    /// <summary>Cards in 1-3 columns by width (each column a stack, so tall and short cards don't leave gaps).</summary>
    private sealed class Dashboard : Grid
    {
        private readonly List<UIElement> _items = [];
        private int _cols;
        private readonly double _two, _three;

        public Dashboard(double two = 900, double three = 1450)
        {
            _two = two; _three = three;
            ColumnSpacing = 12;
            SizeChanged += (_, e) => Layout(e.NewSize.Width);
        }

        public void Set(IEnumerable<UIElement> items)
        {
            _items.Clear();
            _items.AddRange(items);
            _cols = 0;
            Layout(ActualWidth > 0 ? ActualWidth : 1200);
        }

        private void Layout(double width)
        {
            var cols = width >= _three ? 3 : width >= _two ? 2 : 1;
            if (cols == _cols && Children.Count > 0) return;
            _cols = cols;
            foreach (var s in Children.OfType<StackPanel>()) s.Children.Clear();
            Children.Clear();
            ColumnDefinitions.Clear();
            var stacks = new List<StackPanel>();
            for (var i = 0; i < cols; i++)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                var s = new StackPanel { Spacing = 12 };
                SetColumn(s, i);
                Children.Add(s);
                stacks.Add(s);
            }
            for (var i = 0; i < _items.Count; i++) stacks[i % cols].Children.Add(_items[i]);
        }
    }

    // ---- Tabs ----

    private StackPanel TabBar() => Tabs(["Insights", "Discover", "Accounts", "Retirement"], _tab.ToString(), label =>
    {
        if (Enum.TryParse<StocksTab>(label, out var t))
        {
            // Accounts from the tab bar always lands on the list.
            if (t == StocksTab.Accounts && _tab == StocksTab.Accounts) { _pid = null; _symbol = null; _portfolio = null; }
            SetTab(t);
        }
    });

    private RetirementView? _ret;
    private DateTime _retRefreshed = DateTime.MinValue;

    /// <summary>The Retirement tab: the retirement planner (it scrolls itself, so it replaces the tab's ScrollViewer content).</summary>
    private void DrawRetirement()
    {
        if (_ret is null)
        {
            _ret = new RetirementView(Desk);
            _ret.Interacted += KeepRevealed;
            _retirementView!.Content = _ret.Root;
            _retirementView.VerticalScrollMode = ScrollMode.Disabled;
            _retirementView.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }
        _ret.Revealed = _revealed;
        // The page redraws on every refresh; the plan itself only needs fetching when the tab opens or once a minute.
        if (DateTime.Now - _retRefreshed > TimeSpan.FromSeconds(60)) { _retRefreshed = DateTime.Now; _ = _ret.RefreshAsync(); }
    }

    // ---- Insights tab ----

    private JsonNode? Ins => _data?["insights"];

    private void DrawInsights(bool available)
    {
        _insights.Children.Clear();
        if (_data is null) { _insights.Children.Add(Muted("Loading…")); return; }
        if (!available) { _insights.Children.Add(Muted(Str(_data, "problem") ?? "Stocks is turned off on the kiosk.")); return; }
        if (!Arr(_data, "portfolios").Any())
        {
            _insights.Children.Add(Panel("No accounts yet", Stack(10,
                Muted("Insights appear once you add an account: open Accounts and click +, then enter holdings, import your broker's CSV or read screenshots.", 15),
                Btn("Go to Accounts", () => SetTab(StocksTab.Accounts), "\uE8A7", accent: true))));
            return;
        }
        // Order: Today's story, the headline strip and the dashboard, the weekly pitch and options ideas, then the
        // concerns / recommended actions and the risk panel at the bottom.
        _insights.Children.Add(StoryPanel());
        _insights.Children.Add(SummaryStrip());
        var cards = new List<UIElement?> { MarketPanel(), AttributionPanel(), PerformancePanel(), ExposurePanel(), IncomePanel(), CalendarPanel(), MonitorPanel() };
        if (Ins?["market"] is null) cards.Insert(0, Panel("Insights", Muted("This kiosk doesn't send the full Insights yet (update the kiosk). Showing what it has.", 13)));
        var dash = new Dashboard();
        dash.Set(cards.OfType<UIElement>());
        _insights.Children.Add(dash);
        if (PitchesPanel() is { } pitches) _insights.Children.Add(pitches);
        if (OptionsIdeasPanel() is { } ideas) _insights.Children.Add(ideas);
        if (ConcernsPanel() is { } concerns) _insights.Children.Add(concerns);
        if (RiskPanel() is { } risk) _insights.Children.Add(risk);
        var foot = new List<string?> { Str(Ins, "source") ?? "Tradier market data via the kiosk" };
        if (AsOf(_data) is { } a) foot.Add("prices " + a);
        if (When(Ins, "builtAt") is { } b) foot.Add("computed " + b.ToString("h:mm tt", Us));
        foot.Add("Account totals stay hidden until you click the eye; everything else is shown.");
        _insights.Children.Add(Muted(string.Join(" · ", foot.Where(s => !string.IsNullOrEmpty(s))), 12));
    }

    // ---- Concerns & recommended actions ----

    private bool _concernsAll;
    private readonly HashSet<string> _concernBusy = [];

    private static string SeverityBrush(string? s) => s switch { "high" => "AlertBrush", "medium" => "WarnBrush", "low" => "AccentText", _ => "MutedText" };

    private static Border Chip(string text, string brush) => new()
    {
        Background = Res(brush), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = White },
    };

    /// <summary>
    /// The top of Insights (from <c>insights.concerns</c>): the advisor's verdict and ranked "What I'd change", then the
    /// rule findings by severity (top 3, then Show all), each with Send to Workstream (live, never resent), Dismiss
    /// (outbox; hidden 30 days unless the numbers move) and Ask (opens the chat with the finding). Null from an older kiosk.
    /// </summary>
    private UIElement? ConcernsPanel()
    {
        if (Ins?["concerns"] is not JsonObject c) return null;
        var items = Arr(c, "items").OfType<JsonNode>().ToList();
        var sp = new StackPanel { Spacing = 10 };
        if (Str(c, "verdict") is { Length: > 0 } verdict) sp.Children.Add(TickerText.Tick(Heading(verdict, 18)));
        var changes = Arr(c, "changes").OfType<JsonNode>().ToList();
        if (changes.Count > 0)
        {
            sp.Children.Add(Caps("What I'd change" + (When(c, "changesAsOf") is { } at ? " · " + (at.Date == DateTime.Today ? at.ToString("h:mm tt", Us) : at.ToString("ddd MMM d", Us)) : "")));
            var n = 0;
            foreach (var ch in changes)
            {
                n++;
                var row = new StackPanel { Spacing = 3 };
                var head = new Grid { ColumnSpacing = 10 };
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.ColumnDefinitions.Add(new ColumnDefinition());
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(Colored($"{n}.", "AccentText", 15));
                var t = TickerText.Tick(Body(Str(ch, "title") ?? "", 15));
                t.FontWeight = FontWeights.SemiBold;
                Grid.SetColumn(t, 1);
                head.Children.Add(t);
                var chip = Chip((Str(ch, "confidence") ?? "medium") + " confidence", Str(ch, "confidence") == "high" ? "AccentText" : "MutedText");
                Grid.SetColumn(chip, 2);
                head.Children.Add(chip);
                row.Children.Add(head);
                if (Str(ch, "why") is { Length: > 0 } why) row.Children.Add(TickerText.Tick(Body(why, 13)));
                if (Str(ch, "tradeoff") is { Length: > 0 } to) row.Children.Add(Muted("Trade-off: " + to, 12));
                if (Str(ch, "changeMyMind") is { Length: > 0 } cm) row.Children.Add(Muted("What would change my mind: " + cm, 12));
                if ((c["changeDrills"] as JsonArray)?.ElementAtOrDefault(n - 1) is JsonArray links && links.Count > 0)
                {
                    var dr = new WrapPanel { Gap = 8 };
                    foreach (var link in links) if (Str(link, "path") is { } lp) dr.Children.Add(Btn(Str(link, "label") ?? "Scenarios", () => OpenDrill(lp)));
                    row.Children.Add(dr);
                }
                sp.Children.Add(row);
            }
        }
        else sp.Children.Add(Muted(Str(Ins?["story"], "status") == "writing" ? "Writing the advisor's view with today's story…" : "The advisor's \"What I'd change\" comes with the next story (or Refresh insights).", 13));

        if (items.Count > 0)
        {
            sp.Children.Add(Caps("Findings"));
            foreach (var it in _concernsAll ? items : items.Take(3)) sp.Children.Add(ConcernCard(it, Flag(c, "canSend")));
            if (items.Count > 3) sp.Children.Add(Btn(_concernsAll ? "Show top 3" : $"Show all ({items.Count})", () => { _concernsAll = !_concernsAll; Draw(); }));
        }
        else sp.Children.Add(Muted("Nothing needs attention right now.", 13));
        var yieldNote = $"cash yield used ~{Dbl(c, "cashYield").ToString("0.0", Us)}%{(Flag(c, "cashYieldMeasured") ? " (T-bills now)" : " (assumed)")}";
        sp.Children.Add(Muted($"Recommendations from rules and SideCar's analysis; you decide · {yieldNote} · SideCar never trades: Workstream only records your decision.", 12));

        var counts = new[] { "high", "medium", "low", "info" }.Select(s => (s, k: items.Count(i => Str(i, "severity") == s))).Where(x => x.k > 0).Select(x => $"{x.k} {x.s}");
        var subtitle = (items.Count == 0 ? "All clear" : string.Join(" · ", counts)) +
                       (Int(c, "dismissed") > 0 ? $" · {Int(c, "dismissed")} dismissed" : "");
        // The same allocation lines as Retirement: the household mix (as the plan counts it) and the plan's three-way target.
        var fromPlan = Flag(c, "mixFromPlan");
        var stocksOnly = c["stocksOnly"] as JsonObject;
        sp.Children.Insert(0, Muted($"Now: stocks {Dbl(c, "stockPct"):0}% · bonds {Dbl(c, "bondPct"):0}% · cash {Dbl(c, "cashPct"):0}%" + (fromPlan ? " (household)" : " (in Stocks)") +
            " · " + (Str(c, "targetLine") ?? $"Target: stocks ~{Dbl(c, "targetStockPct"):0}%") +
            (fromPlan && stocksOnly is not null ? $" · in Stocks alone: stocks {Dbl(stocksOnly, "stocks"):0}% · bonds {Dbl(stocksOnly, "bonds"):0}% · cash {Dbl(stocksOnly, "cash"):0}%" : Flag(c, "targetFromPlan") ? "" : " · set yours in Retirement"), 12));
        var card = Panel("Concerns & recommended actions", sp, subtitle);
        card.BorderBrush = Res("AccentText");
        card.BorderThickness = new Thickness(2);
        return card;
    }

    private UIElement ConcernCard(JsonNode c, bool canSend)
    {
        var id = Str(c, "id") ?? "";
        var sev = Str(c, "severity") ?? "info";
        var sp = new StackPanel { Spacing = 6, Padding = new Thickness(12, 8, 12, 10) };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(Chip(sev.ToUpperInvariant(), SeverityBrush(sev)));
        var title = TickerText.Tick(Body(Str(c, "title") ?? "", 15));
        title.FontWeight = FontWeights.SemiBold;
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        sp.Children.Add(head);
        sp.Children.Add(TickerText.Tick(Body(Str(c, "detail") ?? "", 13)));
        var rec = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, IsTextSelectionEnabled = true };
        rec.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "What I'd do: ", FontWeight = FontWeights.SemiBold });
        TickerText.AddText(rec, rec.Inlines, Str(c, "recommendation") ?? "");
        sp.Children.Add(rec);
        var accounts = Arr(c, "accounts").Select(a => a?.GetValue<string>()).Where(a => !string.IsNullOrEmpty(a)).ToList();
        sp.Children.Add(Muted($"{Str(c, "category")} · {Str(c, "confidence")} confidence" + (accounts.Count > 0 ? " · " + string.Join(", ", accounts) : ""), 12));

        // "Set the interest rate on N cash holdings": a rate box + Save per holding, right here (through the outbox).
        foreach (var t in Arr(c, "setRates"))
        {
            var sym = Str(t, "symbol");
            var pid = Str(t, "portfolioId");
            if (sym is null || pid is null) continue;
            var name = Str(t, "name") ?? sym;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = Muted($"{name} · {Str(t, "account")}" + (D(t, "rate") is { } cur ? $" · {cur.ToString("0.##", Us)}%" : " · rate unknown"), 13);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            var box = new TextBox { PlaceholderText = "APY %", Width = 90, Text = D(t, "rate")?.ToString("0.##", Us) ?? "" };
            ToolTipService.SetToolTip(box, "The interest rate (APY) on your statement, in percent, e.g. 4.1");
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            async Task SaveRate()
            {
                if (ParseNum(box.Text.TrimEnd('%')) is not { } rate || rate < 0 || rate > 25) { Desk.Say("Enter the APY in percent, between 0 and 25.", error: true); return; }
                var r = await Desk.Send($"/api/stocks/portfolios/{Enc(pid)}/holdings/{Enc(sym)}/update", new JsonObject { ["rate"] = rate, ["device"] = "desk" },
                    "Set rate", $"Saved: {name} pays {rate.ToString("0.##", Us)}%.");
                if (r.Accepted) await ReloadAsync();
            }
            box.KeyDown += async (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) await SaveRate(); };
            var save = Btn("Save", SaveRate, accent: true); // queued in the outbox when the kiosk is out of reach
            Grid.SetColumn(save, 2);
            row.Children.Add(save);
            sp.Children.Add(row);
        }

        var actions = new WrapPanel { Gap = 8 };
        foreach (var link in Arr(c, "drills"))
            if (Str(link, "path") is { } lp) actions.Children.Add(Btn(Str(link, "label") ?? "See options", () => OpenDrill(lp), "\uE9D2", accent: true));
        var held = Arr(_data, "portfolios").Select(p => Str(p, "id")).ToHashSet();
        foreach (var h in Arr(c, "holdings").GroupBy(h => Str(h, "symbol")).Select(g => g.First()).Take(8))
        {
            var sym = Str(h, "symbol");
            if (sym is null) continue;
            var pid = Str(h, "portfolioId");
            var b = Btn(sym, async () =>
            {
                if (pid is null || !held.Contains(pid)) { Desk.Say($"Open {sym} from its account on the Accounts tab."); return; }
                OpenPortfolio(pid);
                _symbol = sym;
                _portfolio = null;
                Draw();
                await ReloadAsync();
            });
            ToolTipService.SetToolTip(b, $"Open {sym}");
            actions.Children.Add(b);
        }
        if (When(c, "sentAt") is { } sent)
            actions.Children.Add(Btn((Str(c, "sentBy") is { Length: > 0 } by ? $"Already in Workstream from the {by} · " : "In Workstream · ") + (sent.Date == DateTime.Today ? sent.ToString("h:mm tt", Us) : sent.ToString("MMM d", Us)), () => Desk.Open("Workstream"), ""));
        else
        {
            var send = Btn(_concernBusy.Contains(id) ? "Sending…" : "Send to Workstream", () => SendConcernAsync(id), "", accent: true);
            send.IsEnabled = canSend && !KioskOffline && !_concernBusy.Contains(id);
            ToolTipService.SetToolTip(send, !canSend ? "Workstream is turned off on the kiosk" : "A decision card with the proposed action recommended; approving only records your decision");
            actions.Children.Add(send);
        }
        actions.Children.Add(Btn("Dismiss 30 days", async () =>
        {
            var r = await Desk.Send($"/api/stocks/insights/concerns/{Uri.EscapeDataString(id)}/dismiss", new JsonObject { ["device"] = "desk" }, "Dismiss", "Dismissed for 30 days (it comes back sooner if the numbers change).");
            if (r.Accepted) await ReloadAsync();
        }, ""));
        if (Desk.AskInChat is { } ask)
            actions.Children.Add(Btn("Ask", () => ask($"About my portfolio: \"{Str(c, "title")}\". {Str(c, "detail")} Your recommendation: {Str(c, "recommendation")} Walk me through it: is this the right move for me, what are the trade-offs, and exactly how would I do it?"), ""));
        sp.Children.Add(actions);
        return new Border { Child = sp, BorderBrush = Res(SeverityBrush(sev)), BorderThickness = new Thickness(4, 0, 0, 0), Background = Res("PanelBackground"), CornerRadius = new CornerRadius(4) };
    }

    private async Task SendConcernAsync(string id)
    {
        if (!_concernBusy.Add(id)) return;
        Draw();
        try
        {
            var (code, body) = await Client.PostOnceAsync($"/api/stocks/insights/concerns/{Uri.EscapeDataString(id)}/send", new JsonObject { ["device"] = "desk" }, TimeSpan.FromSeconds(120));
            if (code is >= 200 and < 300)
                Desk.Say(Flag(body, "alreadySent") ? "Already in Workstream." : Flag(body, "uncertain") ? "Workstream was slow to answer; check it there (it won't be sent again)." : "Sent to Workstream as a decision.");
            else Desk.Say("Send to Workstream: " + (Str(body, "error") ?? (code == 404 ? "this kiosk needs an update" : $"the kiosk refused it ({code})")), error: true);
        }
        catch (Exception ex) when (ex is KioskOfflineException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        {
            Desk.Say("Send to Workstream: " + (ex is KioskOfflineException ? "the kiosk is out of reach" : ex.Message), error: true);
        }
        finally { _concernBusy.Remove(id); }
        await ReloadAsync();
    }

    /// <summary>"Risk, position by position" (from insights.riskBlocks): the risk drill-down's blocks inline, the full view one click away.</summary>
    private UIElement? RiskPanel()
    {
        if (Ins?["riskBlocks"] is not JsonArray blocks || blocks.Count == 0) return null;
        var sp = new StackPanel { Spacing = 8 };
        var i = 0;
        foreach (var b in blocks.OfType<JsonObject>()) sp.Children.Add(DrillBlock(b, 1000 + i++));
        return Panel("Risk, position by position", sp, "The stock/bond % treats every stock alike; this measures what each position really adds (a year of daily returns)",
            Btn("Open the risk view", () => OpenDrill("/api/stocks/risk")));
    }

    /// <summary>"Moves to consider" on a big day: each action and size (tickers clickable), why and the risk, in its own block.</summary>
    private static UIElement MovesBlock(List<JsonNode?> moves)
    {
        var sp = new StackPanel { Spacing = 8, Padding = new Thickness(14, 10, 14, 12) };
        sp.Children.Add(Colored("Moves to consider today", "WarnBrush", 15));
        var n = 0;
        foreach (var m in moves)
        {
            n++;
            var head = TickerText.Tick(Body($"{n}. {Str(m, "action")}" + (Str(m, "size") is { Length: > 0 } size ? $" ({size})" : ""), 15));
            head.FontWeight = FontWeights.SemiBold;
            sp.Children.Add(head);
            if (Str(m, "why") is { Length: > 0 } why) sp.Children.Add(TickerText.Tick(Body(why, 13)));
            if (Str(m, "risk") is { Length: > 0 } risk) sp.Children.Add(Muted("Risk: " + risk, 13));
        }
        sp.Children.Add(Muted("Ideas for you to decide on; SideCar never trades.", 12));
        return new Border { Child = sp, BorderBrush = Res("WarnBrush"), BorderThickness = new Thickness(4, 0, 0, 0), Background = Res("PanelBackground"), CornerRadius = new CornerRadius(4) };
    }

    private UIElement StoryPanel()
    {
        var s = Ins?["story"];
        var status = Str(s, "status") ?? "off";
        var sp = new StackPanel { Spacing = 8 };
        if (status == "writing")
            sp.Children.Add(Row(new ProgressRing { IsActive = true, Width = 18, Height = 18 }, Muted("Writing today's story… (reads the market and news on your top movers; about a minute)", 14)));
        foreach (var a in Arr(s, "alerts").TakeLast(4))
            sp.Children.Add(TickerText.Tick(Colored("⚡ " + (Str(a, "title") ?? "") + (Str(a, "detail") is { Length: > 0 } ad ? " · " + ad : ""), "WarnBrush", 13)));
        if (Str(s, "text") is { Length: > 0 } text)
        {
            // Paragraphs and "- " bullets (hanging "•").
            foreach (var b in SideCarTasks.InsightStory.Blocks(text))
            {
                var body = TickerText.Tick(Body(b.Text, 17));
                body.LineHeight = 26;
                if (!b.Bullet) { sp.Children.Add(body); continue; }
                var g = new Grid { ColumnSpacing = 10, Margin = new Thickness(6, 0, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.Children.Add(new TextBlock { Text = "•", FontSize = 17, Foreground = Res("AccentText") });
                Grid.SetColumn(body, 1);
                g.Children.Add(body);
                sp.Children.Add(g);
            }
        }
        if (Arr(s, "moves").Any()) sp.Children.Add(MovesBlock(Arr(s, "moves").ToList()));
        else if (status != "writing")
            sp.Children.Add(Muted(status == "off" ? (Str(s, "refreshProblem") ?? "The story needs the assistant on the kiosk.") : "No story yet today: it's written after the open, at midday and after the close on trading days, or click Refresh insights.", 14));
        var watch = Arr(s, "watch").Select(w => w?.GetValue<string>()).Where(w => !string.IsNullOrWhiteSpace(w)).ToList();
        if (watch.Count > 0)
        {
            sp.Children.Add(Caps("Worth watching"));
            foreach (var w in watch) sp.Children.Add(TickerText.Tick(Body("•  " + w, 14)));
        }
        var sources = Arr(s, "sources").Where(x => Str(x, "url") is not null).ToList();
        if (sources.Count > 0)
        {
            var links = new WrapPanel { Gap = 14 };
            links.Children.Add(Muted("Sources:", 12));
            foreach (var src in sources) links.Children.Add(Link(Str(src, "title") ?? "link", Str(src, "url")!));
            sp.Children.Add(links);
        }
        if (Str(s, "error") is { } err) sp.Children.Add(Colored("The last refresh didn't finish: " + err, "WarnBrush", 13));
        var meta = new List<string>();
        if (When(s, "asOf") is { } at) meta.Add("Written " + (at.Date == DateTime.Today ? at.ToString("h:mm tt", Us) : at.ToString("ddd MMM d, h:mm tt", Us)));
        if (Str(s, "nextSlot") is { } next) meta.Add("next update " + next);
        if (Int(s, "dailyTurns") > 0) meta.Add($"{Int(s, "turnsToday")} of {Int(s, "dailyTurns")} refreshes used today");
        meta.Add("by SideCar from market data and news");
        sp.Children.Add(Muted(string.Join(" · ", meta), 12));

        var refresh = Btn("Refresh insights", RefreshInsightsAsync, "\uE72C");
        refresh.IsEnabled = s is not null && Flag(s, "canRefresh") && !KioskOffline;
        if (Str(s, "refreshProblem") is { } why) ToolTipService.SetToolTip(refresh, why);
        var card = Panel("Today's story", sp, null, refresh);
        card.BorderBrush = Res("AccentText");
        return card;
    }

    private async Task RefreshInsightsAsync()
    {
        try
        {
            var (code, body) = await Client.PostOnceAsync("/api/stocks/insights/refresh", new JsonObject { ["device"] = "desk" }, TimeSpan.FromSeconds(20));
            if (code is >= 200 and < 300) { Desk.Say("Writing a new story on the kiosk…"); _ = PollStoryAsync(); }
            else Desk.Say("Refresh insights: " + (Str(body, "error") ?? (code == 404 ? "this kiosk needs an update" : $"the kiosk refused it ({code})")), error: true);
        }
        catch (Exception ex) when (ex is KioskOfflineException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        {
            Desk.Say("Refresh insights: " + (ex is KioskOfflineException ? "the kiosk is out of reach" : ex.Message), error: true);
        }
    }

    /// <summary>Re-reads Stocks every 8 s while the story is being written (up to ~7 minutes, while the page shows).</summary>
    private async Task PollStoryAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            for (var i = 0; i < 52 && _visible; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(8));
                if (!_visible) break;
                try { _data = await Client.GetJsonAsync("/api/stocks"); } catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or System.Text.Json.JsonException) { continue; }
                Draw();
                if (i >= 1 && Str(Ins?["story"], "status") != "writing") break;
            }
        }
        finally { _polling = false; }
    }

    private UIElement SummaryStrip()
    {
        var t = _data!["totals"];
        var priced = Int(t, "priced") > 0;
        var wrap = new WrapPanel { Gap = 28 };
        wrap.Children.Add(Figure("Total market value", priced ? Total(D(t, "value")) : "--", size: 26,
            note: _revealed ? "hides 5 min after your last click" : "hidden: click the eye to show"));
        wrap.Children.Add(Figure("Day change", priced ? Change(D(t, "dayChange"), D(t, "dayChangePct")) : "--", UpDown(D(t, "dayChange"))));
        wrap.Children.Add(Figure("Unrealized gain/loss", D(t, "gain") is { } g ? Change(g, D(t, "gainPct")) : "--", UpDown(D(t, "gain")),
            note: Int(t, "costCovered") < Int(t, "priced") ? $"cost basis known for {Int(t, "costCovered")} of {Int(t, "priced")}" : null));
        var alloc = Ins?["allocation"];
        if (D(alloc, "cashPct") is { } cp) wrap.Children.Add(Figure("Cash", P1(cp)));
        if (D(alloc, "fixedPct") is { } fp && fp > 0) wrap.Children.Add(Figure("CDs & bonds", P1(fp)));
        var m = _data["market"];
        var market = Str(m, "description") is { Length: > 0 } d ? d : Str(m, "state") ?? "";
        wrap.Children.Add(Figure("Market", market.Length > 0 ? market : "--", size: 15,
            note: Str(m, "nextChange") is { Length: > 0 } nc && Str(m, "nextState") is { Length: > 0 } ns ? $"{ns} at {nc} ET" : null));
        var card = Card(wrap);
        card.CornerRadius = new CornerRadius(8);
        card.Padding = new Thickness(18, 14, 18, 14);
        return card;
    }

    private UIElement? MarketPanel()
    {
        var m = Ins?["market"];
        if (m is null) return null;
        var table = Table(1.6, 1, 1.1);
        AddRow(table, Caps("Index / proxy"), NumCell("Last", "MutedText", 11), NumCell("Today", "MutedText", 11));
        foreach (var it in Arr(m, "items"))
        {
            var kind = Str(it, "kind");
            var label = new StackPanel();
            label.Children.Add(Cell(Str(it, "label") ?? "", 14, bold: true));
            label.Children.Add(Cell(Str(it, "symbol") ?? "", 12, brush: "MutedText"));
            string last, change;
            if (kind == "yield" && D(it, "value") is { } y) { last = y.ToString("0.000", Us) + "%"; change = Bps(D(it, "changeBps")) is { Length: > 0 } b ? b : PctA(D(it, "changePct")); }
            else { last = Num(D(it, "last")); change = PctA(D(it, "changePct")); }
            // Rising yields and VIX aren't "good": keep them neutral-coloured but still arrowed.
            var brush = kind is "yield" || Str(it, "symbol") == "VIX" ? "TextFillColorPrimaryBrush" : UpDown(D(it, "changePct"));
            AddRow(table, label, NumCell(last), NumCell(change, brush));
        }
        var sp = new StackPanel { Spacing = 10 };
        sp.Children.Add(table);
        if (D(m, "portfolioPct") is { } pp && D(m, "spyPct") is { } sp1)
        {
            var verdict = Str(m, "verdict");
            var gap = Math.Abs(D(m, "vsSpyPts") ?? 0);
            var text = $"Your portfolio {Pct(pp)} vs S&P 500 {Pct(sp1)}: " + verdict switch
            {
                "beat" => $"beat by {gap.ToString("0.00", Us)} pts", "lagged" => $"lagged by {gap.ToString("0.00", Us)} pts", _ => "in line",
            };
            sp.Children.Add(Colored(text, verdict == "beat" ? "OkBrush" : verdict == "lagged" ? "AlertBrush" : "MutedText", 14));
        }
        return Panel("Markets", sp, When(m, "asOf") is { } at ? "as of " + at.ToString("h:mm tt", Us) + " · 10-yr = CBOE TNX (yield)" : null);
    }

    private UIElement? AttributionPanel()
    {
        var all = Arr(Ins, "attribution").ToList();
        if (all.Count == 0) return null;
        var a = all.FirstOrDefault(x => Str(x, "period") == _attrPeriod) ?? all[0];
        var sp = new StackPanel { Spacing = 8 };
        var labels = all.Select(x => Str(x, "label") ?? Str(x, "period") ?? "").ToList();
        sp.Children.Add(Tabs(labels, Str(a, "label") ?? labels[0], label =>
        {
            _attrPeriod = Str(all.FirstOrDefault(x => Str(x, "label") == label), "period") ?? "today";
            Draw();
        }));
        sp.Children.Add(Colored($"Portfolio {PctA(D(a, "portfolioPct"))}", UpDown(D(a, "portfolioPct")), 15));
        void Section(string title, IEnumerable<JsonNode?> rows, string empty)
        {
            sp.Children.Add(Caps(title));
            var list = rows.ToList();
            if (list.Count == 0) { sp.Children.Add(Muted(empty, 13)); return; }
            var table = Table(1.7, 1.1, 0.9, 0.9);
            foreach (var c in list)
            {
                var name = new StackPanel();
                name.Children.Add(Cell(Str(c, "symbol") ?? "", 14, bold: true));
                if (Str(c, "name") is { Length: > 0 } n) name.Children.Add(Cell(n, 12, brush: "MutedText"));
                AddRow(table, name, NumCell(Change(D(c, "dollars"), null), UpDown(D(c, "dollars"))), NumCell(Pts(D(c, "points")), UpDown(D(c, "points"))),
                    NumCell(Pct(D(c, "changePct")), "MutedText", 12));
            }
            sp.Children.Add(table);
        }
        Section("Top contributors", Arr(a, "contributors"), "None");
        Section("Top detractors", Arr(a, "detractors"), "None");
        sp.Children.Add(Muted("pts = percentage points of the portfolio's move (weight × return)." + (Str(a, "period") != "today" ? " MTD / YTD use today's holdings at past prices." : ""), 12));
        return Panel("Attribution", sp, "What moved the portfolio");
    }

    private UIElement? PerformancePanel()
    {
        var p = Ins?["performance"];
        if (p is null) return null;
        var table = Table(1.8, 1, 1, 1, 1, 1.1);
        AddRow(table, Caps("Account"), NumCell("Today", "MutedText", 11), NumCell("MTD", "MutedText", 11), NumCell("YTD", "MutedText", 11), NumCell("1Y", "MutedText", 11), NumCell("From high", "MutedText", 11));
        void R(JsonNode? r, bool bench)
        {
            var brushName = bench ? "MutedText" : null;
            AddRow(table, Cell(Str(r, "name") ?? "", 14, bold: !bench, brush: brushName),
                NumCell(Pct(D(r, "today")) is { Length: > 0 } a ? a : "--", bench ? "MutedText" : UpDown(D(r, "today"))),
                NumCell(Pct(D(r, "mtd")) is { Length: > 0 } b ? b : "--", bench ? "MutedText" : UpDown(D(r, "mtd"))),
                NumCell(Pct(D(r, "ytd")) is { Length: > 0 } c ? c : "--", bench ? "MutedText" : UpDown(D(r, "ytd"))),
                NumCell(Pct(D(r, "y1")) is { Length: > 0 } d ? d : "--", bench ? "MutedText" : UpDown(D(r, "y1"))),
                NumCell(D(r, "drawdownPct") is { } dd ? P1(dd) : "--", "MutedText"));
        }
        foreach (var r in Arr(p, "rows")) R(r, false);
        if (p["spy"] is { } spy) R(spy, true);
        return Panel("Performance", Stack(8, table, Muted((Str(p, "basis") ?? "") + ". Percent only; From high = drawdown from the 52-week high.", 12)), "vs the S&P 500");
    }

    private UIElement? ExposurePanel()
    {
        var e = Ins?["exposure"];
        if (e is null) return null;
        var sp = new StackPanel { Spacing = 8 };
        var sectors = Arr(e, "sectors").ToList();
        if (sectors.Count > 0)
        {
            sp.Children.Add(Caps("Sectors"));
            var max = sectors.Max(s => D(s, "weight") ?? 0);
            foreach (var s in sectors.Take(10))
                sp.Children.Add(Bar(Str(s, "name") ?? "", max > 0 ? (D(s, "weight") ?? 0) / max * 100 : 0, P1(D(s, "weight"))));
            if (Int(e, "stocks") > 0 && Int(e, "sectorsKnown") < Int(e, "stocks"))
                sp.Children.Add(Muted($"Sector known for {Int(e, "sectorsKnown")} of {Int(e, "stocks")} stocks / ETFs so far (fundamentals load over a few minutes).", 12));
        }
        var figs = new WrapPanel { Gap = 22 };
        var top5 = string.Join(", ", Arr(e, "top5").Select(x => x?.GetValue<string>()));
        figs.Children.Add(Figure("Top 5 weight", P1(D(e, "top5Weight")), size: 17, note: top5.Length > 0 ? top5 : null));
        figs.Children.Add(Figure("Beta vs S&P", D(e, "beta") is { } b ? b.ToString("0.00", Us) : "--", size: 17, note: "1 year, daily"));
        figs.Children.Add(Figure("Volatility", P1(D(e, "volatility")), size: 17, note: "1 year, annualized"));
        figs.Children.Add(Figure("From 52-wk high", P1(D(e, "drawdownPct")), (D(e, "drawdownPct") ?? 0) < -10 ? "WarnBrush" : "TextFillColorPrimaryBrush", 17,
            Str(e, "highDate") is { } hd ? "high on " + Date(hd, "MMM d, yyyy") : null));
        figs.Children.Add(Figure("Cash", P1(D(e, "cashPct")), size: 17));
        figs.Children.Add(Figure("Fixed income", P1(D(e, "fixedPct")), size: 17));
        sp.Children.Add(figs);
        var clusters = Arr(e, "clusters").ToList();
        if (clusters.Count > 0)
        {
            // Exposure, not a risk warning: these holdings tend to move together.
            sp.Children.Add(Caps("Exposure: holdings that move together"));
            foreach (var c in clusters)
                sp.Children.Add(Line($"{Str(c, "label")}: {P1(D(c, "weight"))}",
                    $"{string.Join(", ", Arr(c, "symbols").Select(x => x?.GetValue<string>()))} · avg correlation {D(c, "correlation")?.ToString("0.00", Us)}", size: 14));
        }
        return Panel("Exposure & risk", sp);
    }

    private UIElement? IncomePanel()
    {
        var i = Ins?["income"];
        if (i is null) return null;
        var sp = new StackPanel { Spacing = 8 };
        var figs = new WrapPanel { Gap = 22 };
        figs.Children.Add(Figure("Next 30 days", Money(D(i, "next30")), size: 17));
        figs.Children.Add(Figure("Next 90 days", Money(D(i, "next90")), size: 17));
        figs.Children.Add(Figure("Forward annual", Money(D(i, "forwardAnnual")), size: 17, note: "dividends + coupons"));
        figs.Children.Add(Figure("Trailing 12 mo", Money(D(i, "trailing12")), size: 17));
        figs.Children.Add(Figure("Forward yield", P1(D(i, "forwardYieldPct")), size: 17, note: "TTM " + P1(D(i, "ttmYieldPct"))));
        if (Ins?["maturitySummary"] is null && D(i, "maturingNext90") is > 0 and var mat) figs.Children.Add(Figure("CD principal back", Money(mat), size: 17, note: "within 90 days"));
        sp.Children.Add(figs);
        if (Ins?["maturitySummary"] is { } ms) sp.Children.Add(MaturitiesLine(ms));
        var up = Arr(i, "upcoming").ToList();
        if (up.Count > 0)
        {
            sp.Children.Add(Caps("Upcoming payments"));
            var table = Table(-64, 1.4, 1, 1);
            foreach (var u in up.Take(10))
            {
                var kind = Str(u, "kind");
                var maturity = kind == "maturity";
                var coupon = kind == "coupon";
                var what = new StackPanel();
                what.Children.Add(Cell(coupon || maturity ? Str(u, "name") ?? Str(u, "symbol") ?? "" : Str(u, "symbol") ?? "", 14, bold: true));
                what.Children.Add(Cell(maturity ? "CD / bond matures" : coupon ? "Coupon · est." : "Dividend" + (Str(u, "exDate") is { } ex ? " · ex " + Date(ex) : "") + (Flag(u, "estimated") ? " · est." : ""), 12, brush: "MutedText"));
                AddRow(table, Cell(Date(Str(u, "date")), 13), what,
                    NumCell(maturity ? "" : coupon ? (D(u, "perShare") ?? 0).ToString("0.###", Us) + "% of face" : Money(D(u, "perShare")) + "/sh", "MutedText", 12), NumCell(Money(D(u, "amount"))));
            }
            sp.Children.Add(table);
        }
        else sp.Children.Add(Muted("No payments expected in the next 90 days.", 13));
        if (Int(i, "stocks") > 0) sp.Children.Add(Muted($"Dividend history for {Int(i, "covered")} of {Int(i, "stocks")} stocks / ETFs. Estimates repeat the last payment on its usual schedule.", 12));
        return Panel("Income", sp, "Dividends, distributions and coupons");
    }

    private UIElement? CalendarPanel()
    {
        var items = Arr(Ins, "calendar").ToList();
        if (Ins?["calendar"] is null) return null;
        var sp = new StackPanel { Spacing = 6 };
        // CD / bond maturities as one line that expands, instead of one entry per CD.
        if (Ins?["maturitySummary"] is { } ms)
        {
            sp.Children.Add(MaturitiesLine(ms));
            items = items.Where(c => Str(c, "kind") != "maturity").ToList();
        }
        if (items.Count == 0) sp.Children.Add(Muted("Nothing in the next few weeks.", 13));
        // The next 7 days show; everything after folds into "See N more" (open / closed remembered while the app runs).
        var cutoff = DateTime.Today.AddDays(7);
        bool Near(JsonNode? c) => !DateTime.TryParse(Str(c, "date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) || d.Date <= cutoff;
        var near = items.Where(Near).ToList();
        var later = items.Where(c => !Near(c)).ToList();
        void Days(IEnumerable<JsonNode?> part)
        {
            foreach (var day in part.GroupBy(c => Str(c, "date") ?? ""))
            {
                sp.Children.Add(Caps(Date(day.Key, "ddd, MMM d")));
                foreach (var c in day)
                {
                    var (glyph, brush) = Str(c, "kind") switch
                    {
                        "earnings" => ("\uE9D2", "AccentText"), "exdiv" => ("\uE8C7", "OkBrush"), "maturity" => ("\uE787", "WarnBrush"),
                        "holiday" => ("\uE7BA", "MutedText"), _ => ("\uE823", "MutedText"),
                    };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                    row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14, Foreground = Res(brush) });
                    row.Children.Add(new TextBlock { Text = Str(c, "text") ?? "", FontSize = 14, TextWrapping = TextWrapping.Wrap });
                    if (Str(c, "detail") is { Length: > 0 } det) row.Children.Add(Muted(det, 12));
                    sp.Children.Add(row);
                }
            }
        }
        if (items.Count > 0 && near.Count == 0) sp.Children.Add(Muted("Nothing in the next 7 days.", 13));
        Days(near);
        if (later.Count > 0)
        {
            if (s_calendarMore) Days(later.Take(60));
            var more = new HyperlinkButton { Content = s_calendarMore ? "See less" : $"See {later.Count} more", Padding = new Thickness(0, 2, 0, 2) };
            more.Click += (_, _) => { s_calendarMore = !s_calendarMore; Draw(); };
            sp.Children.Add(more);
        }
        return Panel("Calendar", sp, "Earnings, ex-dividend, maturities, market holidays");
    }

    /// <summary>Calendar items after the next 7 days are shown (remembered while the app runs).</summary>
    private static bool s_calendarMore;

    private UIElement? MonitorPanel()
    {
        var m = Ins?["monitor"];
        if (m is null) return null;
        var sp = new StackPanel { Spacing = 8 };
        sp.Children.Add(Muted(Flag(m, "enabled")
            ? $"{Int(m, "monitored")} monitored position{(Int(m, "monitored") == 1 ? "" : "s")} · {Int(m, "turnsToday")} of {Int(m, "dailyTurns")} monitor turns used today"
            : $"Position monitoring is off on the kiosk · {Int(m, "monitored")} positions have Monitor on", 13));
        static string WhenText(DateTime t) => t.Date == DateTime.Today ? t.ToString("h:mm tt", Us) : t.ToString("MMM d h:mm tt", Us);
        var held = Arr(_data, "portfolios").Select(p => Str(p, "id")).ToHashSet();
        // Each monitored holding: symbol (opens it), name / accounts, reviewed, sensitivity, next check, the last look.
        foreach (var h in Arr(m, "monitoredList"))
        {
            var sym = Str(h, "symbol") ?? "";
            var pid = Str(h, "portfolioId");
            var row = new StackPanel { Spacing = 2 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            var open = Btn("◉ " + sym, async () =>
            {
                if (pid is null || !held.Contains(pid)) { Desk.Say($"Open {sym} from its account on the Accounts tab."); return; }
                OpenPortfolio(pid);
                _symbol = sym;
                _portfolio = null;
                Draw();
                await ReloadAsync();
            });
            ToolTipService.SetToolTip(open, $"Open {sym}");
            head.Children.Add(open);
            var name = Str(h, "name") is { Length: > 0 } n && !n.Equals(sym, StringComparison.OrdinalIgnoreCase) ? n : null;
            var accounts = string.Join(", ", Arr(h, "accounts").Select(a => a?.GetValue<string>()).Where(a => !string.IsNullOrEmpty(a)));
            var label = string.Join(" · ", new[] { name, accounts }.Where(x => x is { Length: > 0 }));
            if (label.Length > 0) { var t = Muted(label, 13); t.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(t); }
            row.Children.Add(head);
            var facts = new List<string> { When(h, "lastReviewed") is { } lr ? "Reviewed " + WhenText(lr) : Flag(h, "hasFile") ? "Not reviewed yet" : "Setup pending (no position file yet)" };
            if (D(h, "sensitivity") is { } sens) facts.Add("sensitivity " + sens.ToString("0.##", Us));
            row.Children.Add(Muted(string.Join(" · ", facts), 12));
            if (Str(h, "nextCheck") is { Length: > 0 } nc) row.Children.Add(TickerText.Tick(Muted("Next check: " + nc, 12)));
            if (Str(h, "lastLook") is { } look) row.Children.Add(Muted("Last look" + (When(h, "lastLookAt") is { } la ? " " + WhenText(la) : "") + ": " + look, 12));
            sp.Children.Add(row);
        }
        if (Str(m, "empty") is { } why) sp.Children.Add(Colored(why, "WarnBrush", 13));
        var runs = Arr(m, "runs").ToList();
        if (runs.Count > 0)
        {
            sp.Children.Add(Caps("Recent looks"));
            foreach (var r in runs.Take(10))
            {
                var card = Str(r, "card") ?? "none";
                var result = Str(r, "result") ?? "";
                var syms = Arr(r, "symbols").Select(x => x?.GetValue<string>()).Where(x => x is not null).ToList();
                var text = $"{(When(r, "at") is { } at ? WhenText(at) : "")} · {string.Join(", ", syms.Take(4))}{(syms.Count > 4 ? $" +{syms.Count - 4}" : "")} · {Str(r, "kind")} · " +
                           (result == "ok" ? (card is "" or "none" ? "nothing published" : card.Replace("→activity", " (in Activity)")) : result) +
                           (Str(r, "title") is { Length: > 0 } tt ? " · " + tt : "");
                if (card is not ("" or "none") && !card.EndsWith("activity", StringComparison.Ordinal))
                {
                    var link = new HyperlinkButton { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 }, Padding = new Thickness(0, 2, 0, 2), HorizontalContentAlignment = HorizontalAlignment.Left };
                    link.Click += (_, _) => Desk.Open("Workstream");
                    ToolTipService.SetToolTip(link, "Open Workstream");
                    sp.Children.Add(link);
                }
                else sp.Children.Add(result.StartsWith("error", StringComparison.Ordinal) ? Colored(text, "WarnBrush", 13) : Muted(text, 13));
            }
        }
        else if (Str(m, "empty") is null && !Arr(m, "monitoredList").Any())
        {
            // Older kiosks: the findings list only.
            var items = Arr(m, "items").ToList();
            if (items.Count == 0) sp.Children.Add(Muted("No findings in the last two weeks: nothing needed your attention.", 13));
            foreach (var f in items)
            {
                var when = When(f, "at") is { } at ? (at.Date == DateTime.Today ? at.ToString("h:mm tt", Us) : at.ToString("MMM d", Us)) : "";
                var kind = Str(f, "card") ?? "";
                sp.Children.Add(Line(Str(f, "title") ?? "", $"{when} · {kind.Replace("→activity", " (in Activity)")}" +
                    (Arr(f, "symbols").Any() ? " · " + string.Join(", ", Arr(f, "symbols").Select(x => x?.GetValue<string>())) : ""), size: 14));
            }
        }
        return Panel("Position monitor", sp, "What's watched and what the monitor looked at", Btn("Workstream", () => Desk.Open("Workstream"), "\uE8A7"));
    }

    // ---- Account detail extras ----

    /// <summary>A one-line strip over a drilled-down account: today vs the S&amp;P plus this account's day and gain.</summary>
    private UIElement AccountStrip(JsonNode p)
    {
        var ai = p["insights"];
        var parts = new WrapPanel { Gap = 18 };
        parts.Children.Add(Colored("Day " + Change(D(p, "dayChange"), D(p, "dayChangePct")), UpDown(D(p, "dayChange")), 14));
        if (D(p, "gain") is { } g) parts.Children.Add(Colored("Unrealized " + Change(g, D(p, "gainPct")), UpDown(g), 14));
        var spy = D(ai, "spyPct") ?? D(Ins?["market"], "spyPct");
        if (spy is not null) parts.Children.Add(Muted($"S&P 500 {Pct(spy)} today", 14));
        return parts;
    }

    private UIElement AccountSummary(JsonNode p, bool priced)
    {
        var ai = p["insights"];
        var wrap = new WrapPanel { Gap = 28 };
        wrap.Children.Add(Figure("Market value", priced ? Total(D(p, "value")) : "--", size: 26, note: _revealed ? null : "hidden: click the eye"));
        wrap.Children.Add(Figure("Day change", priced ? Change(D(p, "dayChange"), D(p, "dayChangePct")) : "--", UpDown(D(p, "dayChange"))));
        // The account's total cost basis is masked like its value (value = cost + gain would give the total away).
        wrap.Children.Add(Figure("Unrealized gain/loss", D(p, "gain") is { } g ? Change(g, D(p, "gainPct")) : "--", UpDown(D(p, "gain")),
            note: D(p, "cost") is { } c ? "cost basis " + Total(c) : null));
        if (ai?["income"] is { } inc) wrap.Children.Add(Figure("Yield", P1(D(inc, "yieldPct")), note: "est. annual " + Money(D(inc, "annual"))));
        var alloc = p["allocation"];
        if (D(alloc, "cashPct") is { } cp) wrap.Children.Add(Figure("Cash", P1(cp)));
        if (ai is not null)
        {
            wrap.Children.Add(Figure("Beta", D(ai, "beta") is { } b ? b.ToString("0.00", Us) : "--", note: "vs S&P, 1 year"));
            wrap.Children.Add(Figure("Volatility", P1(D(ai, "volatility")), note: "1 year, annualized"));
        }
        var card = Card(wrap);
        card.CornerRadius = new CornerRadius(8);
        return card;
    }

    private IEnumerable<UIElement> AccountPanels(JsonNode p)
    {
        var ai = p["insights"];
        if (ai is null) yield break;
        // Allocation by asset class and sector.
        var alloc = new StackPanel { Spacing = 6 };
        alloc.Children.Add(Caps("Asset class"));
        foreach (var a in Arr(ai, "assetClasses")) alloc.Children.Add(Bar(Str(a, "name") ?? "", D(a, "weight") ?? 0, P1(D(a, "weight")), "AccentText", 140));
        var sectors = Arr(ai, "sectors").ToList();
        if (sectors.Count > 0)
        {
            alloc.Children.Add(Caps("Sector"));
            var max = sectors.Max(s => D(s, "weight") ?? 0);
            foreach (var s in sectors.Take(10)) alloc.Children.Add(Bar(Str(s, "name") ?? "", max > 0 ? (D(s, "weight") ?? 0) / max * 100 : 0, P1(D(s, "weight")), "OkBrush", 140));
        }
        yield return Panel("Allocation", alloc, "% of this account's market value");

        // Performance vs the S&P 500.
        var perf = Table(1.6, 1, 1, 1, 1, 1.1);
        AddRow(perf, Caps(""), NumCell("Today", "MutedText", 11), NumCell("MTD", "MutedText", 11), NumCell("YTD", "MutedText", 11), NumCell("1Y", "MutedText", 11), NumCell("From high", "MutedText", 11));
        foreach (var (row, bench) in new[] { (ai["performance"], false), (ai["spy"], true) })
        {
            if (row is null) continue;
            string Pc(string k) => Pct(D(row, k)) is { Length: > 0 } x ? x : "--";
            string B(string k) => bench ? "MutedText" : UpDown(D(row, k));
            AddRow(perf, Cell(bench ? "S&P 500" : "This account", 14, !bench, bench ? "MutedText" : null), NumCell(Pc("today"), B("today")), NumCell(Pc("mtd"), B("mtd")),
                NumCell(Pc("ytd"), B("ytd")), NumCell(Pc("y1"), B("y1")), NumCell(D(row, "drawdownPct") is { } dd ? P1(dd) : "--", "MutedText"));
        }
        yield return Panel("Performance", Stack(6, perf, Muted("Today's holdings at past prices (no deposits, withdrawals or trades).", 12)), "vs the S&P 500");

        // Income by holding.
        var incomeRows = Arr(ai["income"], "holdings").Where(h => D(h, "annual") is not null || Str(h, "nextExDate") is not null).OrderByDescending(h => D(h, "annual") ?? 0).ToList();
        var inc = new StackPanel { Spacing = 6 };
        if (incomeRows.Count == 0) inc.Children.Add(Muted("No dividend, distribution or coupon data for these holdings yet.", 13));
        else
        {
            var t = Table(1.2, 1.1, 0.8, 1.3);
            AddRow(t, Caps("Holding"), NumCell("Annual", "MutedText", 11), NumCell("Yield", "MutedText", 11), NumCell("Next ex-div", "MutedText", 11));
            foreach (var h in incomeRows.Take(25))
                AddRow(t, Cell(Str(h, "symbol") ?? "", 14, true), NumCell(Money(D(h, "annual"))), NumCell(P1(D(h, "yieldPct"))),
                    NumCell(Str(h, "nextExDate") is { } ex ? Date(ex) + (D(h, "nextExAmount") is { } amt ? " · " + amt.ToString("$0.00##", Us) : "") + (Flag(h, "nextExEstimated") ? " est." : "") : "--", "MutedText", 13));
            inc.Children.Add(t);
            inc.Children.Add(Muted($"Estimated annual income {Money(D(ai["income"], "annual"))} · yield {P1(D(ai["income"], "yieldPct"))} of market value. Coupons are face × rate.", 12));
        }
        yield return Panel("Income", inc, "Dividends, distributions and coupons by holding");

        // CD / bond ladder.
        var ladder = Arr(ai, "ladder").ToList();
        if (ladder.Count > 0)
        {
            var sp = new StackPanel { Spacing = 6 };
            if (ai["maturities"] is { } ms) sp.Children.Add(MaturitiesLine(ms));
            var max = ladder.Max(r => D(r, "face") ?? 0);
            foreach (var r in ladder)
            {
                var bucket = Str(r, "bucket") ?? "";
                var label = bucket.Length == 7 ? Date(bucket + "-01", "MMM yyyy") : bucket;
                var rate = D(r, "averageRate") is { } ar ? " · " + ar.ToString("0.00", Us) + "%" : "";
                sp.Children.Add(Bar(label, max > 0 ? (D(r, "face") ?? 0) / max * 100 : 0, "", bucket == "Matured" ? "WarnBrush" : "AccentText", 100));
                sp.Children.Add(Muted($"{Money(D(r, "face"))} face{rate} · " + string.Join("; ", Arr(r, "holdings").Select(x =>
                    $"{Str(x, "name") ?? Str(x, "symbol")} {Date(Str(x, "maturity"), "MMM d, yyyy")}" + (D(x, "rate") is { } xr ? $" at {xr.ToString("0.###", Us)}%" : ""))), 12));
            }
            yield return Panel("CD & bond ladder", sp, "Face value maturing by period, with the average rate");
        }
    }

    // Whether the maturities line is expanded (this session; every copy follows it).
    private static bool s_maturitiesOpen;

    /// <summary>
    /// Upcoming CD / bond maturities as one clickable line ("$25K next 7 days · $32K in 8–30 days · $40K later") that
    /// expands in place to each window and its CDs (name, maturity date, rate, face). Per-holding amounts: never masked.
    /// </summary>
    private static UIElement MaturitiesLine(JsonNode m)
    {
        var buckets = Arr(m, "buckets").ToList();
        var matured = buckets.Any(b => Str(b, "key") == "matured");
        var details = new StackPanel { Spacing = 2, Margin = new Thickness(22, 2, 0, 0), Visibility = s_maturitiesOpen ? Visibility.Visible : Visibility.Collapsed };
        foreach (var b in buckets)
        {
            var label = Str(b, "label") ?? "";
            details.Children.Add(Colored((label.Length > 0 ? char.ToUpper(label[0], Us) + label[1..] : "") + " · " + Money(D(b, "face")), Str(b, "key") == "matured" ? "WarnBrush" : "AccentText", 13));
            foreach (var x in Arr(b, "items"))
                details.Children.Add(Muted($"{Str(x, "name") ?? Str(x, "symbol")} · {Date(Str(x, "maturity"), "MMM d, yyyy")} · " +
                    (D(x, "rate") is { } r ? r.ToString("0.00", Us) + "%" : "rate --") + $" · {Money(D(x, "face"))} face", 12));
        }
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = Res(matured ? "WarnBrush" : "AccentText") };
        void SetText() => text.Text = $"{(s_maturitiesOpen ? "▾" : "▸")} CD/bond maturities: {Str(m, "line")}";
        SetText();
        var head = new HyperlinkButton { Content = text, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        ToolTipService.SetToolTip(head, "Click to show or hide each CD");
        head.Click += (_, _) =>
        {
            s_maturitiesOpen = !s_maturitiesOpen;
            details.Visibility = s_maturitiesOpen ? Visibility.Visible : Visibility.Collapsed;
            SetText();
        };
        var wrap = new StackPanel();
        wrap.Children.Add(head);
        wrap.Children.Add(details);
        return wrap;
    }

    /// <summary>A holding's yield from the account's income rows.</summary>
    private double? YieldOf(string? symbol) => D(Arr(_portfolio?["insights"]?["income"], "holdings").FirstOrDefault(h => Str(h, "symbol") == symbol), "yieldPct");

    // ---- Holdings table (sortable columns) ----

    private static readonly (string Key, string Label, double Width, bool Num)[] HoldingColumns =
    [
        ("symbol", "Holding", 2.4, false), ("shares", "Shares", 0.9, true), ("price", "Price", 0.9, true), ("day", "Day", 0.9, true),
        ("value", "Market value", 1.1, true), ("weight", "Weight", 0.7, true), ("cost", "Cost basis", 1.1, true),
        ("gain", "Unrealized G/L", 1.1, true), ("gainPct", "G/L %", 0.8, true), ("yield", "Yield", 0.7, true),
        ("rating", "Rating", 1.2, false),
    ];

    private double? SortValue(JsonNode h, string key) => key switch
    {
        "shares" => D(h, "shares"), "price" => D(h, "last"), "day" => D(h, "changePct"), "value" => D(h, "value"), "weight" => D(h, "weight"),
        "cost" => D(h, "costBasis"), "gain" => D(h, "gain"), "gainPct" => D(h, "gainPct"), "yield" => YieldOf(Str(h, "symbol")),
        "rating" => D(h?["rating"], "score"), _ => null,
    };

    private UIElement HoldingsTable(List<JsonNode> holdings)
    {
        IEnumerable<JsonNode> sorted = _sort == "symbol"
            ? (_sortDesc ? holdings.OrderByDescending(h => HoldingTitle(h), StringComparer.OrdinalIgnoreCase) : holdings.OrderBy(h => HoldingTitle(h), StringComparer.OrdinalIgnoreCase))
            : _sortDesc ? holdings.OrderByDescending(h => SortValue(h, _sort) ?? double.NegativeInfinity) : holdings.OrderBy(h => SortValue(h, _sort) ?? double.PositiveInfinity);
        var table = new StackPanel { Spacing = 2, MinWidth = 1200 };
        Grid RowGrid()
        {
            var g = new Grid { ColumnSpacing = 10, Padding = new Thickness(10, 6, 10, 6) };
            foreach (var c in HoldingColumns) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.Width, GridUnitType.Star) });
            return g;
        }
        var head = RowGrid();
        for (var i = 0; i < HoldingColumns.Length; i++)
        {
            var col = HoldingColumns[i];
            var arrow = _sort == col.Key ? (_sortDesc ? " ▼" : " ▲") : "";
            var b = new HyperlinkButton
            {
                Content = new TextBlock { Text = col.Label + arrow, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res(_sort == col.Key ? "AccentText" : "MutedText") },
                Padding = new Thickness(0), HorizontalAlignment = col.Num ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(b, $"Sort by {col.Label}");
            var key = col.Key;
            b.Click += (_, _) =>
            {
                if (_sort == key) _sortDesc = !_sortDesc;
                else { _sort = key; _sortDesc = key != "symbol"; }
                DrawRight();
            };
            Grid.SetColumn(b, i);
            head.Children.Add(b);
        }
        table.Children.Add(head);
        foreach (var h in sorted)
        {
            var g = RowGrid();
            var manual = IsManual(h);
            var name = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            top.Children.Add(Cell(HoldingTitle(h), 14, bold: true));
            top.Children.Add(new Border
            {
                Background = Res("PanelBorder"), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = KindLabel(Str(h, "kind")) is var k && k == "Stock" && Str(h, "type") == "etf" ? "ETF" : k, FontSize = 10, Foreground = Res("MutedText") },
            });
            if (Flag(h, "monitor")) top.Children.Add(new TextBlock { Text = "◉", FontSize = 12, Foreground = Res("AccentText"), VerticalAlignment = VerticalAlignment.Center });
            name.Children.Add(top);
            name.Children.Add(Cell(manual ? ManualLine(h) : Str(h, "description") ?? "", 12, brush: manual && Str(h, "maturityNote")?.StartsWith("Matured", StringComparison.Ordinal) == true ? "WarnBrush" : "MutedText"));
            var kind = Str(h, "kind");
            var cells = new UIElement[]
            {
                name,
                NumCell(kind is "cash" ? "--" : Shares(D(h, "shares")) is { Length: > 0 } sh ? (kind == "fixed" ? Money(D(h, "shares")) : double.Parse(sh, Us).ToString("#,##0.####", Us)) : "--"),
                NumCell(kind switch { "cash" => "--", "fixed" => D(h, "last") is { } pp ? pp.ToString("0.000", Us) : "--", _ => Money(D(h, "last")) }),
                NumCell(manual ? "--" : PctA(D(h, "changePct")), manual ? "MutedText" : UpDown(D(h, "changePct"))),
                NumCell(A(D(h, "value")), bold: true),
                NumCell(P1(D(h, "weight"))),
                NumCell(D(h, "costBasis") is { } cb ? Money(cb) : "--", "MutedText"),
                NumCell(D(h, "gain") is { } gn ? Change(gn, null) : "--", UpDown(D(h, "gain"))),
                NumCell(Pct(D(h, "gainPct")) is { Length: > 0 } gp ? gp : "--", UpDown(D(h, "gainPct"))),
                NumCell(P1(YieldOf(Str(h, "symbol"))), "MutedText"),
                HoldingRatingCell(h),
            };
            for (var i = 0; i < cells.Length; i++) { Grid.SetColumn((FrameworkElement)cells[i], i); g.Children.Add(cells[i]); }
            var b = new Button
            {
                Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0), Background = Res("PanelBackground"), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Res("PanelBorder"),
            };
            AutomationProperties.SetName(b, $"{HoldingTitle(h)}, market value {A(D(h, "value"))}");
            b.Click += (_, _) => { _symbol = Str(h, "symbol"); DrawRight(); };
            table.Children.Add(b);
        }
        return new ScrollViewer { Content = table, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Disabled };
    }

    /// <summary>The SideCar Rating in the holdings table: a chip, "(was Hold)" when it changed in the last 7 days, the why as a tooltip.</summary>
    private static UIElement HoldingRatingCell(JsonNode h)
    {
        if (h["rating"] is not JsonObject r || Str(r, "rating") is not { Length: > 0 } rating) return Cell("--", 12, brush: "MutedText");
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(RatingChip(rating));
        if (Str(r, "previous") is { Length: > 0 } was && was != rating && When(r, "changedOn") is { } on && (DateTime.Today - on.Date).TotalDays <= 7)
            sp.Children.Add(Cell($"(was {was})", 11, brush: "MutedText"));
        if (Str(r, "why") is { Length: > 0 } why) ToolTipService.SetToolTip(sp, why);
        AutomationProperties.SetName(sp, "Rated " + rating);
        return sp;
    }

    // ---- Holding detail: key stats and the 52-week range bar ----

    private async Task LoadStatsAsync(string sym, StackPanel host, double? last)
    {
        JsonNode? s;
        try { s = await Client.GetJsonAsync($"/api/stocks/stats/{Enc(sym)}"); }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or System.Text.Json.JsonException)
        {
            if (_symbol == sym) { host.Children.Clear(); host.Children.Add(Muted("Key stats aren't available" + (ex.Message.Contains("404") ? " (update the kiosk)." : ": " + ex.Message), 13)); }
            return;
        }
        if (_symbol != sym || s is null) return;
        host.Children.Clear();
        var t = Table(1, 1, 1, 1);
        UIElement Kv(string label, string value) => Stack(1, Caps(label), new TextBlock { Text = value, FontSize = 15, FontWeight = FontWeights.SemiBold });
        string Earn() => Str(s, "nextEarnings") is { } ne ? Date(ne, "MMM d, yyyy") : Str(s, "lastEarnings") is { } le ? "last " + Date(le, "MMM d") : "--";
        string Ex() => Str(s, "nextExDate") is { } nx ? Date(nx, "MMM d") + (D(s, "nextExAmount") is { } a ? " · " + a.ToString("$0.00##", Us) : "") + (Flag(s, "nextExEstimated") ? " (est.)" : "") : "--";
        AddRow(t, Kv("Market cap", Big(D(s, "marketCap"))), Kv("P/E", D(s, "pe") is { } pe ? pe.ToString("0.0", Us) : "--"), Kv("Dividend yield", P1(D(s, "dividendYieldPct"))), Kv("Beta", D(s, "beta") is { } b ? b.ToString("0.00", Us) : "--"));
        AddRow(t, Kv("Sector", Str(s, "sector") ?? "--"), Kv("Avg volume", Volume(D(s, "averageVolume"))), Kv("Next earnings", Earn()), Kv("Next ex-dividend", Ex()));
        host.Children.Add(t);
        if (D(s, "week52Low") is { } lo && D(s, "week52High") is { } hi && hi > lo)
            host.Children.Add(RangeBar("52-week range", lo, hi, last));
        if (When(s, "fundamentalsAsOf") is { } fa) host.Children.Add(Muted("Fundamentals from Tradier, " + fa.ToString("MMM d", Us), 12));
    }

    /// <summary>A low-high range with a marker at the current price.</summary>
    private static UIElement RangeBar(string label, double lo, double hi, double? at)
    {
        var sp = new StackPanel { Spacing = 4 };
        sp.Children.Add(Caps(label));
        var track = new Grid { Height = 18 };
        track.Children.Add(new Border { Height = 6, Background = Res("PanelBorder"), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center });
        if (at is { } a)
        {
            var frac = Math.Clamp((a - lo) / (hi - lo), 0, 1);
            var marker = new Grid();
            marker.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, frac), GridUnitType.Star) });
            marker.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            marker.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - frac), GridUnitType.Star) });
            var dot = new Border { Width = 4, Height = 18, Background = Res("AccentText"), CornerRadius = new CornerRadius(2) };
            Grid.SetColumn(dot, 1);
            marker.Children.Add(dot);
            track.Children.Add(marker);
        }
        sp.Children.Add(track);
        var ends = new Grid();
        ends.ColumnDefinitions.Add(new ColumnDefinition());
        ends.ColumnDefinitions.Add(new ColumnDefinition());
        ends.ColumnDefinitions.Add(new ColumnDefinition());
        ends.Children.Add(Muted(Money(lo), 12));
        if (at is { } a2) { var mid = Muted($"{Money(a2)} · {((a2 - lo) / (hi - lo) * 100).ToString("0", Us)}% of range", 12); mid.HorizontalAlignment = HorizontalAlignment.Center; Grid.SetColumn(mid, 1); ends.Children.Add(mid); }
        var r = Muted(Money(hi), 12);
        r.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(r, 2);
        ends.Children.Add(r);
        sp.Children.Add(ends);
        AutomationProperties.SetName(sp, $"{label} {Money(lo)} to {Money(hi)}");
        return sp;
    }

    /// <summary>
    /// A price chart: the line, a dashed previous-close line (1D), a dotted cost-basis line for your position, low / high
    /// labels, and a crosshair that reads the price and time under the pointer.
    /// </summary>
    private static Grid PriceChart(IReadOnlyList<(string T, double P)> points, double height, double? prevClose, double? cost, string range)
    {
        var host = new Grid { Height = height, HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        var canvas = new Canvas();
        var overlay = new Canvas { IsHitTestVisible = false };
        var readout = new Border
        {
            Background = Res("PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1), Padding = new Thickness(8, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
            Child = new TextBlock { FontSize = 12 },
        };
        host.Children.Add(canvas);
        host.Children.Add(overlay);
        host.Children.Add(readout);
        var values = points.Select(p => p.P).ToList();
        double w = 0, h = 0, min = 0, span = 1;
        double Y(double v) => (1 - (v - min) / span) * (h - 24) + 12;
        double X(int i) => w * i / Math.Max(1, values.Count - 1);
        Brush stroke = Res(values[^1] >= (prevClose ?? values[0]) ? "OkBrush" : "AlertBrush");
        void Label(string text, double y, string brush)
        {
            var tb = new TextBlock { Text = text, FontSize = 11, Foreground = Res(brush) };
            Canvas.SetLeft(tb, 4);
            Canvas.SetTop(tb, Math.Clamp(y - 15, 0, Math.Max(0, h - 14)));
            canvas.Children.Add(tb);
        }
        host.SizeChanged += (_, e) =>
        {
            canvas.Children.Clear();
            w = e.NewSize.Width; h = e.NewSize.Height;
            if (w <= 0 || h <= 0 || values.Count < 2) return;
            var all = values.AsEnumerable();
            if (prevClose is { } pc) all = all.Append(pc);
            if (cost is { } c0 && c0 > values.Min() * 0.6 && c0 < values.Max() * 1.6) all = all.Append(c0);
            min = all.Min();
            var max = all.Max();
            span = max - min > 0 ? max - min : Math.Max(1, Math.Abs(max) * 0.01);
            if (prevClose is { } p2)
            {
                canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = 0, X2 = w, Y1 = Y(p2), Y2 = Y(p2), Stroke = Res("MutedText"), StrokeThickness = 1, StrokeDashArray = [4, 4] });
                Label("Prev close " + p2.ToString("0.00", Us), Y(p2), "MutedText");
            }
            if (cost is { } c && c >= min && c <= min + span)
            {
                canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = 0, X2 = w, Y1 = Y(c), Y2 = Y(c), Stroke = Res("WarnBrush"), StrokeThickness = 1, StrokeDashArray = [1, 3] });
                Label("Your cost " + c.ToString("0.00", Us), Y(c), "WarnBrush");
            }
            var line = new Microsoft.UI.Xaml.Shapes.Polyline { Stroke = stroke, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            for (var i = 0; i < values.Count; i++) line.Points.Add(new Windows.Foundation.Point(X(i), Y(values[i])));
            canvas.Children.Add(line);
        };
        host.PointerMoved += (_, e) =>
        {
            if (w <= 0 || values.Count < 2) return;
            var x = e.GetCurrentPoint(host).Position.X;
            var i = (int)Math.Round(Math.Clamp(x / w, 0, 1) * (values.Count - 1));
            overlay.Children.Clear();
            overlay.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = X(i), X2 = X(i), Y1 = 0, Y2 = h, Stroke = Res("MutedText"), StrokeThickness = 1 });
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = stroke };
            Canvas.SetLeft(dot, X(i) - 4);
            Canvas.SetTop(dot, Y(values[i]) - 4);
            overlay.Children.Add(dot);
            var when = points[i].T;
            if (DateTime.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) when = range == "1d" ? t.ToString("h:mm tt", Us) : t.ToString("MMM d, yyyy", Us);
            var change = prevClose ?? values[0];
            ((TextBlock)readout.Child).Text = $"{Money(values[i])}  {Pct((values[i] - change) / change * 100)}  ·  {when}";
            readout.Margin = new Thickness(Math.Clamp(X(i) + 10, 0, Math.Max(0, w - 240)), 0, 0, 0);
            readout.Visibility = Visibility.Visible;
        };
        host.PointerExited += (_, _) => { overlay.Children.Clear(); readout.Visibility = Visibility.Collapsed; };
        AutomationProperties.SetName(host, $"Price chart, {values.Min():0.00} to {values.Max():0.00}");
        return host;
    }
}
