using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;
using SideCarTasks;

namespace SideCarMonitor.Controls;

/// <summary>
/// The weekly stock pitch and options ideas on the kiosk's Insights ("Pitches" and "Options ideas" panels, from the same
/// JSON the gateway serves, masked for totals), and an account's settings (options enabled + approval level, the
/// retirement profile's owner and tax type read-only with "Set in Retirement" when untagged). Touch-sized; Workstream
/// cards only record decisions: SideCar never trades.
/// </summary>
public sealed partial class StocksPage
{
    private readonly HashSet<string> _pitchOpen = [];
    private readonly HashSet<string> _ideaOpen = [];
    private string? _pitchNote;
    private string? _settingsPid;

    private static string? JS(JsonNode? o, string k) => o?[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static double? JD(JsonNode? o, string k) => o?[k] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    private static bool JB(JsonNode? o, string k) => o?[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static IEnumerable<JsonNode> JA(JsonNode? o, string k) => (o?[k] as JsonArray ?? []).Where(n => n is not null)!;
    private static string Signed(double? v, string fmt = "0.0") => v is { } x ? (x > 0 ? "+" : x < 0 ? "−" : "") + Math.Abs(x).ToString(fmt, Us) + "%" : "--";
    private static string Usd(double? v) => v is { } x ? (x < 0 ? "−" : "") + "$" + Math.Abs(Math.Round(x)).ToString("#,0", Us) : "--";
    private static string UsdPx(double? v) => v is { } x ? "$" + x.ToString(x >= 100 ? "#,0.00" : "0.00", Us) : "--";

    private static string DecisionLabel(string? d) => d switch
    {
        "buy" => "Bought", "starter" => "Starter", "watch" => "Watchlist", "pass" => "Passed", "rejected" => "Rejected", "deferred" => "Later",
        "closed" => "Handled in Workstream", "place" => "Placing", "adjust" => "Adjusting", _ => "Waiting in Workstream",
    };

    private static string DecisionBrush(string? d) => d switch
    {
        "buy" or "starter" or "place" or "adjust" => "TileEmerald", "watch" => "TileCobalt", "pass" or "rejected" => "PanelBorder", _ => "TileAmber",
    };

    // ---- Pitches ----

    private UIElement PitchesPanel(WeeklyPitch wp)
    {
        var j = wp.ToJson();
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(PanelTitle("Pitches"));
        var sc = j["score"];
        var count = (int)(JD(sc, "count") ?? 0);
        p.Children.Add(Caption(count == 0
            ? "One stock pitch per account a week, after the close, as a Workstream decision."
            : $"{count} pitch{(count == 1 ? "" : "es")} · avg {Signed(JD(sc, "avgReturnPct"))} since the pitch, {Signed(JD(sc, "avgExcessPct"))} vs SPY" +
              (JD(sc, "hitRatePct") is { } hr ? $" · beat SPY {hr:0}% of the time" : "") + $" · {JD(sc, "bought") ?? 0:0} taken, {JD(sc, "watched") ?? 0:0} watched, {JD(sc, "passed") ?? 0:0} passed", "MutedText"));
        if (JB(j, "writing")) p.Children.Add(Caption("Writing a pitch…", "AccentText"));
        foreach (var pitch in JA(j, "latest")) p.Children.Add(PitchCard(pitch));
        var accounts = JA(j, "accounts").ToList();
        var needTag = accounts.Where(a => JS(a, "eligibility") == "needstag").Select(a => JS(a, "name")).ToList();
        if (needTag.Count > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(Caption("Needs tagging: " + string.Join(", ", needTag), "TileAmber"));
            row.Children.Add(Btn("", "Set in Retirement", "PanelBorder", () => { _tab = Tab.Retirement; Go(View.Overview); }));
            p.Children.Add(HScroll(row));
        }
        var skipped = accounts.Where(a => JS(a, "eligibility") == "employerplan").Select(a => JS(a, "name")).ToList();
        if (skipped.Count > 0) p.Children.Add(Caption("Skipped (401(k)-style): " + string.Join(", ", skipped), "MutedText"));
        var history = JA(j, "history").Where(h => !JA(j, "latest").Any(l => JS(l, "id") == JS(h, "id"))).Take(6).ToList();
        if (history.Count > 0)
        {
            p.Children.Add(Label("Past pitches"));
            p.Children.Add(Row([2.2, 2.4, 1.6, 1.4, 1.4], Head("Pitch", right: false), Head("Account", right: false), Head("Decision"), Head("Since"), Head("vs SPY")));
            foreach (var h in history)
            {
                var row = Row([2.2, 2.4, 1.6, 1.4, 1.4],
                    Cell($"{JS(h, "symbol")} · {(DateTime.TryParse(JS(h, "created"), out var c) ? c.ToString("MMM d", Us) : "")}", bold: true), Cell(JS(h, "account") ?? ""),
                    Fig(DecisionLabel(JS(h, "decision"))), Fig(Signed(JD(h, "returnPct")), brush: ChangeBrush((decimal?)JD(h, "returnPct"))), Fig(Signed(JD(h, "excessPct")), brush: ChangeBrush((decimal?)JD(h, "excessPct"))));
                if (Drilldowns is not null && JS(h, "riskPath") is { } rp) p.Children.Add(Tappable(row, () => OpenDrill(rp)));
                else p.Children.Add(row);
            }
            if (Drilldowns is not null) p.Children.Add(Caption("Tap a past pitch for its risk vs reward and the names it beat.", "MutedText"));
        }
        var eligible = accounts.Where(a => JS(a, "eligibility") == "eligible").ToList();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (eligible.Count > 0 && !JB(j, "writing"))
        {
            var run = Btn("", "Pitch now…", "TileCobalt", () => { });
            var menu = new MenuFlyout();
            foreach (var a in eligible)
            {
                var id = JS(a, "id")!;
                var item = new MenuFlyoutItem { Text = $"{JS(a, "name")} ({JS(a, "taxLabel")})", FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget") };
                item.Click += (_, _) => { _pitchNote = wp.RunNow(id) ?? "Writing a pitch (a few minutes); it goes to Workstream."; Render(top: false); };
                menu.Items.Add(item);
            }
            run.Flyout = menu;
            actions.Children.Add(run);
        }
        actions.Children.Add(Btn("", "Open Workstream", "PanelBorder", () => WorkStreamRequested?.Invoke()));
        p.Children.Add(HScroll(actions));
        if (JS(j, "lastError") is { } err) p.Children.Add(Caption(err, "TileAmber"));
        if (_pitchNote is { } note) { p.Children.Add(Caption(note, "AccentText")); _pitchNote = null; }
        var b = j["budget"];
        p.Children.Add(Caption($"{JD(b, "used") ?? 0:0} of {JD(b, "max") ?? 0:0} pitch turns used this week. Picks are checked for quotes, liquidity, overlap, wash sales, past passes and tax location. SideCar never trades.", "MutedText"));
        return Panel(p);
    }

    private UIElement PitchCard(JsonNode pitch)
    {
        var id = JS(pitch, "id") ?? "";
        var open = _pitchOpen.Contains(id);
        var s = new StackPanel { Spacing = 6, Padding = new Thickness(12, 10, 12, 10) };
        var status = JS(pitch, "status");
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = status == "writing" ? $"Writing a pitch for {JS(pitch, "account")}…"
            : status is "none" or "error" ? $"No pitch for {JS(pitch, "account")} this time"
            : $"{JS(pitch, "symbol")} · {JS(pitch, "name") ?? ""}";
        head.Children.Add(Tick(new TextBlock { Text = title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) }));
        if (status is "sent" or "uncertain" or "activity")
        {
            var chip = Chip(DecisionLabel(JS(pitch, "decision")), DecisionBrush(JS(pitch, "decision")));
            Grid.SetColumn(chip, 1);
            head.Children.Add(chip);
        }
        s.Children.Add(head);
        if (status is "none" or "error")
        {
            s.Children.Add(Caption(JS(pitch, "error") ?? "", "MutedText"));
            if (Contenders(pitch) is { } none) s.Children.Add(none);
            else foreach (var r in JA(pitch, "rejected").Take(4)) s.Children.Add(Caption("• " + r, "MutedText"));
            return CardBorder(s, "PanelBorder");
        }
        if (status == "writing") return CardBorder(s, "TileCobalt");
        s.Children.Add(TText(JS(pitch, "thesis") ?? "", "FontCaption", "MutedText"));
        s.Children.Add(Caption($"{JS(pitch, "account")} · {JS(pitch, "sector")} · size ~{JD(pitch, "sizePct"):0.#}% (starter {JD(pitch, "starterPct"):0.#}%, ~{Usd(JD(pitch, "amount"))}) · {JS(pitch, "confidence")} confidence", "MutedText"));
        if (JS(pitch, "funding") is { } f) s.Children.Add(Caption("Funding: " + f, "MutedText"));
        if (JD(pitch, "returnPct") is { } ret) s.Children.Add(Caption($"Since the pitch: {Signed(ret)} (SPY {Signed(JD(pitch, "spyPct"))})", "MutedText"));
        if (Contenders(pitch) is { } list) s.Children.Add(list);
        if (open)
        {
            if (JS(pitch, "fit") is { } fit) s.Children.Add(TText("Why it fits: " + fit, "FontCaption", "MutedText"));
            foreach (var fact in JA(pitch, "facts")) s.Children.Add(Caption("• " + fact, "MutedText"));
            if (JS(pitch, "valuation") is { } val) s.Children.Add(TText("Valuation: " + val, "FontCaption", "MutedText"));
            var cats = JA(pitch, "catalysts").Select(c => $"{JS(c, "when")}: {JS(c, "what")}").ToList();
            if (cats.Count > 0) s.Children.Add(Caption("Catalysts: " + string.Join("; ", cats), "MutedText"));
            foreach (var cs in JA(pitch, "cases"))
                s.Children.Add(Caption($"{JS(cs, "name")} {UsdPx(JD(cs, "target"))} ({(JD(cs, "probability") ?? 0) * 100:0}%): {JS(cs, "thesis")}", JS(cs, "name") == "bear" ? "TileAmber" : "MutedText"));
            if (JS(pitch, "risks") is { } risks) s.Children.Add(TCaption("Risks: " + risks, "MutedText"));
            if (JS(pitch, "wrongIf") is { } w) s.Children.Add(TCaption("Wrong if: " + w, "MutedText"));
            if (JS(pitch, "entryPlan") is { } e) s.Children.Add(Caption("Entry: " + e, "MutedText"));
            var src = JA(pitch, "sources").Select(x => JS(x, "title")).Where(t => t is not null).Take(5).ToList();
            if (src.Count > 0) s.Children.Add(Caption("Sources: " + string.Join(" · ", src), "AccentText"));
            if (!JA(pitch, "contenders").Any())
            {
                var rej = JA(pitch, "rejected").Take(4).Select(r => r.ToString()).ToList();
                if (rej.Count > 0) s.Children.Add(Caption("Also considered: " + string.Join(" · ", rej), "MutedText"));
            }
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Btn(open ? "" : "", open ? "Less" : "Details", "PanelBorder", () => { if (!_pitchOpen.Remove(id)) _pitchOpen.Add(id); Render(top: false); }));
        if (JS(pitch, "decision") == "open") actions.Children.Add(Btn("", "Decide in Workstream", "TileCobalt", () => WorkStreamRequested?.Invoke()));
        if (Drilldowns is not null && JS(pitch, "riskPath") is { } riskPath) actions.Children.Add(Btn("\uE9D2", "Risk vs reward", "TileCobalt", () => OpenDrill(riskPath)));
        s.Children.Add(HScroll(actions));
        return CardBorder(s, DecisionBrush(JS(pitch, "decision")));
    }

    /// <summary>"Contenders": every name the agent proposed (the pitch, the others that passed by fit, the ones that
    /// failed a check), each a touch row opening its risk vs reward drill-down. Null when the pitch has none.</summary>
    private UIElement? Contenders(JsonNode pitch)
    {
        var list = JA(pitch, "contenders").ToList();
        if (list.Count == 0) return null;
        var s = new StackPanel { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        s.Children.Add(Label($"Contenders ({list.Count})" + (Drilldowns is not null ? " · tap one for its risk vs reward" : "")));
        foreach (var c in list)
        {
            var passed = JB(c, "passed");
            var winner = JB(c, "winner");
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(new TextBlock
            {
                Text = $"{JD(c, "rank"):0}. {JS(c, "symbol")}" + (JS(c, "name") is { } nm ? " · " + nm : ""), FontSize = Font("FontBody"), FontWeight = winner ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, Foreground = winner ? Res<Brush>("AccentText") : new SolidColorBrush(Microsoft.UI.Colors.White),
            });
            var meta = new List<string>();
            if (JS(c, "sector") is { } sec) meta.Add(sec);
            if (JD(c, "fitScore") is { } fit) meta.Add($"fit {fit:0}");
            var problems = JA(c, "problems").Select(x => x.ToString()).ToList();
            var line = passed ? JS(c, "why") : problems.FirstOrDefault();
            if (line is { Length: > 0 }) meta.Add(line);
            left.Children.Add(Caption(string.Join(" · ", meta), passed ? "MutedText" : "TileAmber"));
            g.Children.Add(left);
            var right = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(Chip(winner ? "The pitch" : JS(c, "sentAt") is not null ? "Sent" : passed ? "Passed" : "Failed",
                winner ? "TileCobalt" : JS(c, "sentAt") is not null ? "TileEmerald" : passed ? "PanelBorder" : "TileAmber"));
            if (JS(c, "hint") is { } hint) right.Children.Add(Caption(hint, "MutedText"));
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            if (Drilldowns is not null && JS(c, "path") is { } path) s.Children.Add(Tappable(g, () => OpenDrill(path)));
            else s.Children.Add(g);
        }
        return s;
    }

    /// <summary>A full-width touch row around <paramref name="content"/>.</summary>
    private static Button Tappable(UIElement content, Action onClick)
    {
        var b = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = Res<double>("TouchTarget"), Padding = new Thickness(10, 6, 10, 6), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>("PanelBorder") is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = 0.6 } : null,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Border CardBorder(UIElement child, string brush) => new()
    {
        Child = child, BorderBrush = Res<Brush>(brush), BorderThickness = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(4),
        Background = Res<Brush>("PanelBorder") is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = 0.35 } : null,
    };

    // ---- Options ideas ----

    private UIElement OptionIdeasPanel(OptionsIdeas oi)
    {
        var j = oi.ToJson();
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(PanelTitle("Options ideas"));
        var sc = j["score"];
        var accounts = JA(j, "accounts").ToList();
        if (accounts.Count == 0)
            p.Children.Add(Caption("No account has options turned on. Open an account in Accounts, then … > Account settings to enable options and set its approval level.", "MutedText"));
        else
            p.Children.Add(Caption($"{accounts.Count} option-enabled account{(accounts.Count == 1 ? "" : "s")} · {JD(sc, "count") ?? 0:0} ideas so far" +
                                   (JD(sc, "settled") is > 0 ? $" · {JD(sc, "settled"):0} expired: {JD(sc, "winRatePct") ?? 0:0}% profitable, avg {Signed(JD(sc, "avgReturnPct"), "0.00")} on capital, {JD(sc, "assigned") ?? 0:0} assigned" : "") +
                                   $" · {JD(sc, "placed") ?? 0:0} placed, {JD(sc, "passed") ?? 0:0} passed", "MutedText"));
        if (JB(j, "writing")) p.Children.Add(Caption("Building this week's ideas from the option chains…", "AccentText"));
        foreach (var idea in JA(j, "latest")) p.Children.Add(IdeaCard(idea));
        if (JS(j, "lastNote") is { } ln) p.Children.Add(Caption(ln, "MutedText"));
        var settled = JA(j, "history").Where(h => h["outcome"] is JsonObject).Take(5).ToList();
        if (settled.Count > 0)
        {
            p.Children.Add(Label("At expiry"));
            foreach (var h in settled)
            {
                var o = h["outcome"];
                p.Children.Add(Row([3, 2.6, 1.4, 1.6], Cell($"{JS(h, "strategyLabel")} {JS(h, "symbol")} · {JS(h, "expiration")}", bold: true), Cell(JS(o, "result") ?? ""),
                    Fig(Usd(JD(o, "pnl")), brush: ChangeBrush((decimal?)JD(o, "pnl"))), Fig(DecisionLabel(JS(h, "decision")))));
            }
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (accounts.Count > 0 && !JB(j, "thisWeekDone") && !JB(j, "writing"))
            actions.Children.Add(Btn("", "Build now", "TileCobalt", () => { _pitchNote = oi.RunNow() ?? "Building this week's options ideas; they go to Workstream."; Render(top: false); }));
        actions.Children.Add(Btn("", "Open Workstream", "PanelBorder", () => WorkStreamRequested?.Invoke()));
        p.Children.Add(HScroll(actions));
        if (JS(j, "lastError") is { } err) p.Children.Add(Caption(err, "TileAmber"));
        p.Children.Add(Caption("Quotes from Tradier option chains (mid prices; probabilities from implied volatility). Per-position amounts and collateral only. SideCar never trades: place orders yourself.", "MutedText"));
        return Panel(p);
    }

    private UIElement IdeaCard(JsonNode idea)
    {
        var id = JS(idea, "id") ?? "";
        var open = _ideaOpen.Contains(id);
        var s = new StackPanel { Spacing = 6, Padding = new Thickness(12, 10, 12, 10) };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = $"{JS(idea, "strategyLabel")} on {JS(idea, "symbol")} · {JS(idea, "account")}", FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        });
        var chip = Chip(DecisionLabel(JS(idea, "decision")), DecisionBrush(JS(idea, "decision")));
        Grid.SetColumn(chip, 1);
        head.Children.Add(chip);
        s.Children.Add(head);
        s.Children.Add(TText(JS(idea, "trade") ?? "", "FontCaption", "MutedText"));
        s.Children.Add(TText(JS(idea, "fit") ?? "", "FontCaption", "MutedText"));
        var net = JD(idea, "netPremium") ?? 0;
        s.Children.Add(Caption($"Net {(net >= 0 ? "credit" : "debit")} {UsdPx(Math.Abs(net))}/share · profit chance {JD(idea, "pop"):0}% · assignment {JD(idea, "assignment")?.ToString("0", Us) ?? "n/a"}%" +
                               (JD(idea, "yieldPct") is { } y ? $" · {y:0.00}% ({JD(idea, "annualizedPct"):0}%/yr)" : ""), "MutedText"));
        s.Children.Add(Caption($"Max profit {(idea["maxProfit"] is null ? "unlimited" : Usd(JD(idea, "maxProfit")))} · max loss {(idea["maxLoss"] is null ? "unlimited" : Usd(JD(idea, "maxLoss")))} · breakeven {string.Join(" / ", JA(idea, "breakevens").Select(b => UsdPx(b.GetValue<double>())))}", "MutedText"));
        s.Children.Add(Caption($"Collateral {Usd(JD(idea, "capital"))} ({JD(idea, "collateralPct"):0.#}% of the account) · IV {JD(idea, "ivNow")?.ToString("0", Us) ?? "?"}%" +
                               (JD(idea, "ivRank") is { } r ? $", IV rank {r:0}" : $", IV rank building ({JD(idea, "ivDays") ?? 0:0} days)") + $" · {JD(idea, "dte"):0} days", "MutedText"));
        foreach (var f in JA(idea, "flags")) s.Children.Add(Caption("⚠ " + f, "TileAmber"));
        if (JS(idea, "rationale") is { } rat)
        {
            var rec = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Font("FontCaption"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
            rec.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{(JS(idea, "recommendation") switch { "adjust" => "Adjust", "pass" => "Pass", _ => "Place it" })} ({JS(idea, "confidence")} confidence): ", FontWeight = FontWeights.SemiBold });
            TickerText.AddText(rec, rec.Inlines, rat + (JS(idea, "adjust") is { } adj && JS(idea, "recommendation") == "adjust" ? " → " + adj : ""));
            s.Children.Add(rec);
        }
        if (open)
        {
            foreach (var q in JA(idea, "quotes"))
                s.Children.Add(Caption($"{JD(q, "strike"):0.##} {JS(q, "type")}: bid {UsdPx(JD(q, "bid"))} / ask {UsdPx(JD(q, "ask"))} · OI {JD(q, "openInterest"):#,0} · vol {JD(q, "volume"):#,0} · IV {(JD(q, "iv") ?? 0) * 100:0}% · delta {JD(q, "delta"):0.00}", "MutedText"));
            s.Children.Add(Caption($"Greeks: delta {JD(idea, "netDelta"):0} shares · theta {JD(idea, "thetaPerDay"):+0.00;-0.00} $/day · vega {JD(idea, "vegaPerPoint"):+0.00;-0.00} $/vol pt · 30-day realized {JD(idea, "hv30")?.ToString("0", Us) ?? "?"}%", "MutedText"));
            if (JS(idea, "management") is { } m) s.Children.Add(Caption("Plan: " + m, "MutedText"));
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Btn(open ? "" : "", open ? "Less" : "Details", "PanelBorder", () => { if (!_ideaOpen.Remove(id)) _ideaOpen.Add(id); Render(top: false); }));
        if (JS(idea, "decision") == "open") actions.Children.Add(Btn("", "Decide in Workstream", "TileCobalt", () => WorkStreamRequested?.Invoke()));
        s.Children.Add(HScroll(actions));
        return CardBorder(s, DecisionBrush(JS(idea, "decision")));
    }

    // ---- Account settings ----

    private void OpenAccountSettings(string pid)
    {
        _settingsPid = pid;
        Go(View.AccountSettings);
    }

    private void RenderAccountSettings()
    {
        var p = _settingsPid is { } id ? _svc?.Find(id) : null;
        if (p is null) { Go(View.Overview); return; }
        _title.Text = p.Name;
        _subtitle.Text = "Account settings";
        var info = Pitches?.Accounts().FirstOrDefault(a => a.Id == p.Id);
        var s = new StackPanel { Spacing = 14 };
        s.Children.Add(PanelTitle("Tags from Retirement"));
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        if (info is { Tagged: true })
        {
            tags.Children.Add(Chip("Owner: " + (WeeklyPitch.OwnerLabel(info.Owner) is { Length: > 0 } o ? o : "?"), "PanelBorder"));
            tags.Children.Add(Chip("Tax type: " + (info.TaxType is { } t ? SideCarTasks.Retirement.TaxTypes.Label(t) : "?"), "PanelBorder"));
            tags.Children.Add(Btn("", "Change in Retirement", "PanelBorder", () => { _tab = Tab.Retirement; Go(View.Overview); }));
        }
        else
        {
            tags.Children.Add(Caption("Not tagged: the weekly pitch needs this account's owner and tax type.", "TileAmber"));
            tags.Children.Add(Btn("", "Set in Retirement", "TileCobalt", () => { _tab = Tab.Retirement; Go(View.Overview); }));
        }
        s.Children.Add(HScroll(tags));
        if (info?.Eligibility == PitchEligibility.EmployerPlan) s.Children.Add(Caption("401(k)-style account: skipped by weekly pitches.", "MutedText"));

        s.Children.Add(PanelTitle("Options"));
        var on = p.Options;
        s.Children.Add(Btn(on ? "" : "", on ? "Options trading enabled (tap to turn off)" : "Options trading off (tap to enable)", on ? "TileEmerald" : "PanelBorder", () =>
        {
            _note = _svc!.SetAccountSettings(p.Id, !on, null) ?? "";
            Render(top: false);
        }));
        s.Children.Add(Label("Approval level"));
        var levels = new[] { (1, "1 · Covered calls & cash-secured puts"), (2, "2 · + Long calls / puts (collars)"), (3, "3 · + Spreads"), (4, "4 · + Naked (never proposed)") };
        foreach (var (lv, text) in levels)
            s.Children.Add(Wide(Btn(p.Level == lv ? "" : "", text, p.Level == lv ? "TileCobalt" : "PanelBorder", () =>
            {
                _note = _svc!.SetAccountSettings(p.Id, null, lv) ?? "";
                Render(top: false);
            })));
        s.Children.Add(Caption("Option-enabled accounts get weekly options ideas within their level (IRAs and Roths never naked or on margin). Ideas are Workstream decisions only: SideCar never trades.", "MutedText"));
        _body.Children.Add(Panel(s));
    }
}
