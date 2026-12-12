using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The weekly stock pitch and the weekly options ideas on the Insights tab (from <c>insights.pitches</c> and
/// <c>insights.optionsIdeas</c> of GET /api/stocks), plus an account's settings (options enabled and approval level,
/// owner and tax type read-only from the retirement profile). Run now is live (never queued); settings go through the
/// outbox. Privacy: no account or portfolio totals here, only per-position amounts (pitch amount, capital, P&amp;L).
/// SideCar never trades: Workstream cards only record decisions.
/// </summary>
public sealed partial class StocksPage
{
    private readonly HashSet<string> _pitchOpen = [];
    private readonly HashSet<string> _ideaOpen = [];
    private readonly HashSet<string> _pitchPosOpen = [];
    private bool _pitchBusy, _ideasBusy;

    private static readonly string[] OptionLevels =
    [
        "1 · Covered calls & cash-secured puts",
        "2 · + Long calls / puts",
        "3 · + Spreads",
        "4 · + Naked",
    ];

    // ---- Small helpers ----

    /// <summary>A string or number field as text ("" when missing).</summary>
    private static string Txt(JsonNode? n, string key) => n?[key] is JsonValue v
        ? v.TryGetValue<string>(out var s) ? s : v.TryGetValue<double>(out var d) ? d.ToString("0.##", Us) : v.ToJsonString()
        : "";

    /// <summary>Plain (not selectable) wrapping text, for content inside a clickable card.</summary>
    private static TextBlock T(string text, double size = 14, string brush = "TextFillColorPrimaryBrush", bool bold = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Res(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    private static string WhenShort(DateTime? at) => at is { } t ? (t.Date == DateTime.Today ? t.ToString("h:mm tt", Us) : t.ToString("MMM d", Us)) : "";

    private static (string Text, string Brush) DecisionBadge(string? decision) => decision switch
    {
        "buy" => ("Bought", "OkBrush"),
        "starter" => ("Starter position", "OkBrush"),
        "place" => ("Placed", "OkBrush"),
        "adjust" => ("Adjusted", "AccentText"),
        "watch" => ("Watching", "AccentText"),
        "pass" => ("Passed", "MutedText"),
        "rejected" => ("Rejected", "MutedText"),
        "deferred" => ("Deferred", "MutedText"),
        "closed" => ("Closed", "MutedText"),
        _ => ("Awaiting your decision", "WarnBrush"),
    };

    /// <summary>The badge for a pitch or idea: its status while it isn't a Workstream card yet, else its decision.</summary>
    private static Border StatusBadge(JsonNode? n) => Str(n, "status") switch
    {
        "writing" => Chip("Writing…", "AccentText"),
        "error" => Chip("Error", "AlertBrush"),
        "none" => Chip("Nothing passed the checks", "MutedText"),
        "uncertain" => Chip("Check Workstream", "WarnBrush"),
        "activity" => Chip("In Activity", "MutedText"),
        _ => Chip(DecisionBadge(Str(n, "decision")).Text, DecisionBadge(Str(n, "decision")).Brush),
    };

    /// <summary>A clickable summary (toggles the detail) over the detail when open.</summary>
    private UIElement ExpandCard(string id, HashSet<string> open, UIElement summary, Func<UIElement> detail, string accent)
    {
        var isOpen = open.Contains(id);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(summary);
        var chevron = new FontIcon { Glyph = isOpen ? "" : "", FontSize = 12, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        Grid.SetColumn(chevron, 1);
        head.Children.Add(chevron);
        var toggle = new Button
        {
            Content = head, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Res("PanelBackground"), BorderThickness = new Thickness(0), Padding = new Thickness(12, 8, 12, 8),
        };
        AutomationProperties.SetName(toggle, isOpen ? "Hide details" : "Show details");
        toggle.Click += (_, _) => { if (!open.Remove(id)) open.Add(id); Draw(); };
        var sp = new StackPanel { Spacing = 0 };
        sp.Children.Add(toggle);
        if (isOpen)
        {
            var d = detail();
            if (d is FrameworkElement fe) fe.Margin = new Thickness(12, 0, 12, 12);
            sp.Children.Add(d);
        }
        return new Border { Child = sp, BorderBrush = Res(accent), BorderThickness = new Thickness(4, 0, 0, 0), Background = Res("PanelBackground"), CornerRadius = new CornerRadius(4) };
    }

    private static TextBlock Labelled(string label, string text, double size = 13)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, IsTextSelectionEnabled = true };
        t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label + ": ", FontWeight = FontWeights.SemiBold });
        TickerText.AddText(t, t.Inlines, text);
        return t;
    }

    private async Task RunLiveAsync(string path, JsonObject body, string label)
    {
        body["device"] = "desk";
        try
        {
            var (code, answer) = await Client.PostOnceAsync(path, body, TimeSpan.FromSeconds(60));
            if (code is >= 200 and < 300) Desk.Say(Str(answer, "message") ?? $"{label}: started on the kiosk.");
            else Desk.Say($"{label}: " + (Str(answer, "error") ?? (code == 404 ? "this kiosk needs an update" : $"the kiosk refused it ({code})")), error: true);
        }
        catch (Exception ex) when (ex is KioskOfflineException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException)
        {
            Desk.Say($"{label}: " + (ex is KioskOfflineException ? "the kiosk is out of reach" : ex.Message), error: true);
        }
        await ReloadAsync();
    }

    // ---- Account settings ----

    /// <summary>The open portfolio's "Account settings": options trading and approval level (outbox), owner and tax type
    /// read-only from the retirement profile ("Set in Retirement" when it isn't tagged).</summary>
    private async Task AccountSettingsAsync()
    {
        if (_pid is not { } pid) return;
        var acct = _portfolio?["account"] ?? Arr(_data, "portfolios").FirstOrDefault(p => Str(p, "id") == pid)?["account"];
        if (acct is null) { Desk.Say("Account settings: this kiosk needs an update.", error: true); return; }
        var wasOn = Flag(acct, "optionsEnabled");
        var wasLevel = Math.Clamp(Int(acct, "optionsLevel"), 1, 4);
        var toggle = new ToggleSwitch { Header = "Options trading enabled", IsOn = wasOn, OnContent = "On", OffContent = "Off" };
        var level = new ComboBox { Header = "Approval level", MinWidth = 420, IsEnabled = wasOn };
        foreach (var l in OptionLevels) level.Items.Add(l);
        level.SelectedIndex = wasLevel - 1;
        toggle.Toggled += (_, _) => level.IsEnabled = toggle.IsOn;
        var badges = new WrapPanel { Gap = 8 };
        badges.Children.Add(Chip("Owner: " + (Str(acct, "owner") ?? "not set"), "MutedText"));
        badges.Children.Add(Chip("Tax type: " + (Str(acct, "taxLabel") ?? Str(acct, "taxType") ?? "not set"), "MutedText"));
        var tagged = Flag(acct, "tagged");
        var content = Stack(12, toggle, level, Muted("Weekly options ideas stay within this level, using only what the account holds or its cash. SideCar never trades.", 12), badges);
        if (!tagged) content.Children.Add(Colored("Not tagged — Set in Retirement (owner and tax type come from the retirement plan's accounts).", "WarnBrush", 13));
        if (Flag(acct, "employerPlan")) content.Children.Add(Muted("401(k)-style account: skipped by weekly pitches", 12));
        var r = await Desk.DialogChoiceAsync($"Account settings · {Str(_portfolio, "name") ?? "this account"}", content, "Save", tagged ? null : "Set in Retirement", 560);
        if (r == ContentDialogResult.None) return;
        var on = toggle.IsOn;
        var lvl = Math.Clamp(level.SelectedIndex + 1, 1, 4);
        if (r == ContentDialogResult.Primary || on != wasOn || lvl != wasLevel)
        {
            var sent = await Desk.Send($"/api/stocks/portfolios/{Enc(pid)}/settings", new JsonObject { ["optionsEnabled"] = on, ["optionsLevel"] = lvl, ["device"] = "desk" },
                "Account settings", "Saved account settings");
            if (sent.Accepted) await ReloadAsync();
        }
        if (r == ContentDialogResult.Secondary) SetTab(StocksTab.Retirement);
    }

    // ---- Pitches ----

    /// <summary>"Weekly pitch": the track record, this week's pitch cards (click for the full case), accounts that need
    /// tagging or are skipped, a short history, Pitch now (live) and Open Workstream. Null from an older kiosk.</summary>
    private UIElement? PitchesPanel()
    {
        if (Ins?["pitches"] is not JsonObject p) return null;
        var sp = new StackPanel { Spacing = 10 };
        if (!Flag(p, "enabled"))
        {
            sp.Children.Add(Muted("Weekly pitches are off on the kiosk.", 13));
            return Panel("Weekly pitch", sp);
        }
        var sc = p["score"];
        if (Int(sc, "count") > 0)
        {
            var parts = new List<string> { $"{Int(sc, "count")} pitch{(Int(sc, "count") == 1 ? "" : "es")}" };
            if (Int(sc, "measured") > 0)
            {
                parts.Add($"avg {Pct(D(sc, "avgReturnPct"))} since pitch, {Pts(D(sc, "avgExcessPct"))} vs SPY");
                if (D(sc, "hitRatePct") is { } hr) parts.Add($"beat SPY {hr:0}% of the time");
            }
            parts.Add($"{Int(sc, "bought")} bought / {Int(sc, "passed")} passed / {Int(sc, "watched")} watched" + (Int(sc, "open") > 0 ? $" / {Int(sc, "open")} open" : ""));
            sp.Children.Add(Body(string.Join(" · ", parts), 14));
            if (sc?["trades"] is { } tr && Int(tr, "positions") > 0)
                sp.Children.Add(Colored($"Your trades: {Int(tr, "positions")} position{(Int(tr, "positions") == 1 ? "" : "s")} ({Int(tr, "open")} open) · {Money(D(tr, "pnl"))} on {Money(D(tr, "invested"))} put in · {Pct(D(tr, "returnPct"))}" +
                                        (D(tr, "spyReturnPct") is { } sr ? $" vs {Pct(sr)} for the same dollars in SPY ({Pts(D(tr, "excessPct"))})" : ""), UpDown(D(tr, "excessPct") ?? D(tr, "returnPct")), 13));
        }
        if (Flag(p, "writing")) sp.Children.Add(Row(new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Muted("Writing a pitch on the kiosk… (a few minutes)", 13)));
        if (Str(p, "lastError") is { Length: > 0 } le) sp.Children.Add(Colored("Last run: " + le, "WarnBrush", 13));

        var latest = Arr(p, "latest").OfType<JsonNode>().ToList();
        sp.Children.Add(Caps("This week"));
        if (latest.Count == 0) sp.Children.Add(Muted("No pitch yet this week: they're written once a week per eligible account, or use Pitch now.", 13));
        foreach (var pitch in latest) sp.Children.Add(PitchCard(pitch));

        var accounts = Arr(p, "accounts").OfType<JsonNode>().ToList();
        var needTag = accounts.Where(a => Str(a, "eligibility") == "needstag").Select(a => Str(a, "name") ?? "").ToList();
        if (needTag.Count > 0)
        {
            var line = new WrapPanel { Gap = 10 };
            line.Children.Add(Colored("Needs tagging: " + string.Join(", ", needTag), "WarnBrush", 13));
            var set = new HyperlinkButton { Content = "Set in Retirement", Padding = new Thickness(0) };
            set.Click += (_, _) => SetTab(StocksTab.Retirement);
            line.Children.Add(set);
            sp.Children.Add(line);
        }
        var skipped = accounts.Where(a => Str(a, "eligibility") == "employerplan").Select(a => Str(a, "name") ?? "").ToList();
        if (skipped.Count > 0) sp.Children.Add(Muted("Skipped (401(k)): " + string.Join(", ", skipped), 12));

        var latestIds = latest.Select(x => Str(x, "id")).ToHashSet();
        var history = Arr(p, "history").OfType<JsonNode>().Where(h => !latestIds.Contains(Str(h, "id"))).Take(8).ToList();
        if (history.Count > 0)
        {
            sp.Children.Add(Caps("Earlier pitches"));
            var table = Table(0.8, 1.4, -70, 1.2, 1.4, -80, -110, -130);
            AddRow(table, Cell("", 12), Cell("", 12), Cell("", 12), Cell("", 12), NumCell("Idea", "MutedText", 12), NumCell("You", "MutedText", 12), null, null);
            foreach (var h in history)
            {
                var ret = D(h, "returnPct") is { } rp ? $"{Pct(rp)}" + (D(h, "spyPct") is { } spy ? $" vs SPY {Pct(spy)}" : "") : "--";
                var pos = h["position"];
                var you = Int(pos, "buys") > 0 && D(pos, "returnPct") is { } yr ? Pct(yr) : "--";
                var hid = Str(h, "id") ?? "";
                var posLink = new HyperlinkButton { Content = _pitchPosOpen.Contains(hid) ? "Hide position" : Int(pos, "buys") > 0 ? "Your position" : "I bought…", Padding = new Thickness(0), FontSize = 13 };
                posLink.Click += (_, _) => { if (!_pitchPosOpen.Remove(hid)) _pitchPosOpen.Add(hid); Draw(); };
                UIElement? open = null;
                if (Str(h, "riskPath") is { } riskPath)
                {
                    var link = new HyperlinkButton { Content = "Risk vs reward", Padding = new Thickness(0), FontSize = 13 };
                    link.Click += (_, _) => OpenDrill(riskPath);
                    ToolTipService.SetToolTip(link, "Its risk vs reward and every name it beat");
                    open = link;
                }
                AddRow(table, Cell(Str(h, "symbol") ?? "", 14, bold: true), Cell(Str(h, "account") ?? "", 13, brush: "MutedText"),
                    Cell(Date(Str(h, "created")), 13), Cell(DecisionBadge(Str(h, "decision")).Text, 13, brush: DecisionBadge(Str(h, "decision")).Brush),
                    NumCell(ret, UpDown(D(h, "excessPct")), 13), NumCell(you, UpDown(D(pos, "returnPct")), 13), pos is null ? null : posLink, open);
            }
            sp.Children.Add(table);
            foreach (var h in history.Where(h => _pitchPosOpen.Contains(Str(h, "id") ?? "")))
            {
                sp.Children.Add(Caps($"{Str(h, "symbol")} · {Str(h, "account")} · pitched {Date(Str(h, "created"))}"));
                sp.Children.Add(PositionPanel(h));
            }
        }
        sp.Children.Add(Muted("A pitch is research for one account; you decide. SideCar never trades: Workstream only records your decision.", 12));

        // Pitch now: a menu of the accounts that can get one.
        var eligible = accounts.Where(a => Str(a, "eligibility") == "eligible").ToList();
        var pitchNow = new Button { Content = IconText("", _pitchBusy ? "Starting…" : "Pitch now…") };
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        foreach (var a in eligible)
        {
            var id = Str(a, "id");
            var item = new MenuFlyoutItem { Text = (Str(a, "name") ?? "Account") + (Str(a, "taxLabel") is { } tl ? $" · {tl}" : "") + (Flag(a, "pitchedThisWeek") ? " (pitched this week)" : "") };
            item.Click += async (_, _) =>
            {
                if (id is null || _pitchBusy) return;
                _pitchBusy = true;
                Draw();
                try { await RunLiveAsync("/api/stocks/pitches/run", new JsonObject { ["portfolio"] = id }, "Pitch now"); }
                finally { _pitchBusy = false; Draw(); }
            };
            menu.Items.Add(item);
        }
        pitchNow.Flyout = menu;
        pitchNow.IsEnabled = eligible.Count > 0 && !_pitchBusy && !KioskOffline && !Flag(p, "writing");
        ToolTipService.SetToolTip(pitchNow, eligible.Count == 0 ? "No eligible accounts: tag them in Retirement (401(k)-style accounts are skipped)" : "Write a pitch for one account now");
        sp.Children.Add(Actions(pitchNow, Btn("Open Workstream", () => Desk.Open("Workstream"), "")));

        var budget = p["budget"];
        var subtitle = "One idea a week per account, from its tax type and what it holds" +
                       (budget is not null && Int(budget, "max") > 0 ? $" · {Int(budget, "used")} of {Int(budget, "max")} runs this week" : "");
        return Panel("Weekly pitch", sp, subtitle);
    }

    private UIElement PitchCard(JsonNode pitch)
    {
        var id = Str(pitch, "id") ?? Str(pitch, "symbol") ?? "";
        var summary = new StackPanel { Spacing = 4 };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var sym = Str(pitch, "symbol");
        head.Children.Add(T(string.IsNullOrEmpty(sym) ? "Pitch" : sym + (Str(pitch, "name") is { Length: > 0 } nm ? " · " + nm : ""), 15, bold: true));
        var badge = StatusBadge(pitch);
        Grid.SetColumn(badge, 1);
        head.Children.Add(badge);
        summary.Children.Add(head);
        summary.Children.Add(T(string.Join(" · ", new[] { Str(pitch, "account"), Str(pitch, "sector"), Str(pitch, "taxType") is { } tt ? tt : null }.Where(s => !string.IsNullOrEmpty(s))), 12, "MutedText"));
        if (Str(pitch, "thesis") is { Length: > 0 } th) summary.Children.Add(T(th, 13));
        var size = new List<string>();
        if (D(pitch, "sizePct") is > 0 and var szp) size.Add($"Size {szp:0.#}%" + (D(pitch, "starterPct") is > 0 and var st ? $" (starter {st:0.#}%)" : ""));
        if (D(pitch, "amount") is > 0 and var amt) size.Add("≈ " + Money(amt));
        if (Str(pitch, "funding") is { Length: > 0 } fund) size.Add("Funding: " + fund);
        if (size.Count > 0) summary.Children.Add(T(string.Join(" · ", size), 12, "MutedText"));
        if (D(pitch, "returnPct") is { } ret)
            summary.Children.Add(T($"Since pitch {Pct(ret)}" + (D(pitch, "spyPct") is { } spy ? $" vs SPY {Pct(spy)}" : "") + (D(pitch, "excessPct") is { } ex ? $" ({Pts(ex)})" : ""), 12, UpDown(D(pitch, "excessPct") ?? ret)));
        if (Str(pitch, "status") == "error" && Str(pitch, "error") is { Length: > 0 } err) summary.Children.Add(T(err, 12, "AlertBrush"));
        var position = pitch["position"];
        if (Int(position, "buys") > 0) summary.Children.Add(T("You: " + (Str(position, "line") ?? ""), 12, UpDown(D(position, "excessPct") ?? D(position, "returnPct"))));
        var accent = Str(pitch, "status") == "error" ? "AlertBrush" : Str(pitch, "decision") is "buy" or "starter" || Int(position, "buys") > 0 ? "OkBrush" : "AccentText";
        var card = ExpandCard("p:" + id, _pitchOpen, summary, () => PitchDetail(pitch), accent);
        var outer = new StackPanel { Spacing = 6 };
        outer.Children.Add(card);
        if (position is not null)
        {
            var pos = PositionPanel(pitch);
            pos.Margin = new Thickness(16, 0, 0, 0);
            outer.Children.Add(pos);
        }
        if (ContendersList(pitch) is { } contenders)
        {
            contenders.Margin = new Thickness(16, 0, 0, 0);
            outer.Children.Add(contenders);
        }
        return outer;
    }

    /// <summary>"Your position" on a pitch: each tranche (from the account's holdings or entered here) with Edit / Remove,
    /// your return vs the same dollars in SPY, your average buy vs the pitch price, how much of the suggested size is in,
    /// and I bought… / I sold… (through the outbox).</summary>
    private StackPanel PositionPanel(JsonNode pitch)
    {
        var sp = new StackPanel { Spacing = 6 };
        var pos = pitch["position"];
        var pid = Str(pitch, "id") ?? "";
        var sym = Str(pitch, "symbol") ?? "";
        sp.Children.Add(Caps("Your position"));
        if (Int(pos, "buys") == 0)
            sp.Children.Add(Muted($"Not bought yet. Shares of {sym} that show up in {Str(pitch, "account")} are added on their own; or record each tranche with I bought….", 12));
        else
        {
            sp.Children.Add(Colored(Str(pos, "line") ?? "", UpDown(D(pos, "excessPct") ?? D(pos, "returnPct")), 13));
            var more = new List<string>();
            if (D(pos, "shares") is > 0 and var shn) more.Add($"{shn:#,0.####} shares now, worth {Money(D(pos, "value"))}");
            more.Add($"{Money(D(pos, "pnl"))} on {Money(D(pos, "invested"))} put in");
            if (D(pos, "realized") is { } rz && rz != 0) more.Add($"{Money(rz)} realized");
            if (D(pos, "excessPct") is { } ex) more.Add($"{Pts(ex)} vs SPY");
            if (D(pos, "entryVsPitchPct") is { } ev) more.Add(ev >= 0 ? $"your buys {ev:0.#}% cheaper than the pitch price" : $"your buys {-ev:0.#}% above the pitch price");
            if (Str(pos, "status") != "closed" && D(pos, "filledPct") is { } fp && fp < 90)
                more.Add($"~{Money(Math.Max(0, (D(pos, "targetAmount") ?? 0) * (1 - fp / 100)))} to go for the full size");
            sp.Children.Add(Muted(string.Join(" · ", more), 12));
            var table = Table(-70, -60, 1, 1.4, -50, -70);
            foreach (var fill in Arr(pos, "fills").OfType<JsonNode>())
            {
                var sell = Str(fill, "side") == "sell";
                var est = string.Join(", ", new[] { Flag(fill, "priceEstimated") ? "price estimated" : null, Flag(fill, "dateEstimated") ? "date = when noticed" : null }.Where(x => x is not null));
                var edit = new HyperlinkButton { Content = "Edit", Padding = new Thickness(0), FontSize = 13 };
                edit.Click += async (_, _) => await FillDialogAsync(pid, sym, sell ? "sell" : "buy", fill);
                var remove = new HyperlinkButton { Content = "Remove", Padding = new Thickness(0), FontSize = 13 };
                remove.Click += async (_, _) =>
                {
                    if (!await Desk.ConfirmAsync("Remove this tranche?", $"{(sell ? "Sold" : "Bought")} {D(fill, "shares"):#,0.####} {sym} on {Date(Str(fill, "date"))}. It won't be added back from the holdings.", "Remove")) return;
                    var r = await Desk.Send($"/api/stocks/pitches/{Enc(pid)}/fills", new JsonObject { ["action"] = "delete", ["fillId"] = Str(fill, "id"), ["device"] = "desk" }, "Remove tranche", "Removed");
                    if (r.Accepted) await ReloadAsync();
                };
                AddRow(table, Cell(Date(Str(fill, "date")), 13), Cell(sell ? "Sold" : "Bought", 13, bold: true, brush: sell ? "WarnBrush" : "OkBrush"),
                    Cell($"{D(fill, "shares"):#,0.####} @ {Money(D(fill, "price"))} ({Money(D(fill, "amount"))})", 13),
                    Cell((Str(fill, "source") == "auto" ? "from holdings" : "entered") + (est.Length > 0 ? " · " + est : "") + (Str(fill, "note") is { } n ? " · " + n : ""), 12, brush: est.Length > 0 ? "WarnBrush" : "MutedText"),
                    edit, remove);
            }
            sp.Children.Add(table);
        }
        var bought = Btn("I bought…", async () => await FillDialogAsync(pid, sym, "buy", null), "");
        sp.Children.Add((D(pos, "shares") ?? 0) > 0 ? Actions(bought, Btn("I sold…", async () => await FillDialogAsync(pid, sym, "sell", null), "")) : Actions(bought));
        return sp;
    }

    /// <summary>Records or corrects one tranche (shares, price per share, date, note) through the outbox; a new one carries
    /// its own id so a resend is harmless.</summary>
    private async Task FillDialogAsync(string pitchId, string symbol, string side, JsonNode? fill)
    {
        var shares = new NumberBox { Header = "Shares", Value = D(fill, "shares") ?? double.NaN, Minimum = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, Width = 200 };
        var price = new NumberBox { Header = "Price per share ($)", Value = D(fill, "price") ?? double.NaN, Minimum = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, Width = 200 };
        var date = new CalendarDatePicker
        {
            Header = "Date", MaxDate = DateTime.Today,
            Date = DateOnly.TryParse(Str(fill, "date"), CultureInfo.InvariantCulture, out var d0) ? d0.ToDateTime(TimeOnly.MinValue) : DateTime.Today,
        };
        var note = new TextBox { Header = "Note (optional)", Text = Str(fill, "note") ?? "", Width = 420 };
        var content = Stack(10, Row(shares, price), date, note, Muted("Records what you did so the pitch's track record uses your real buys. SideCar never trades.", 12));
        var title = fill is null ? $"{(side == "sell" ? "Sold" : "Bought")} {symbol}" : $"Correct this {(side == "sell" ? "sale" : "buy")} of {symbol}";
        if (await Desk.DialogChoiceAsync(title, content, "Save", null, 520) != ContentDialogResult.Primary) return;
        if (double.IsNaN(shares.Value) || shares.Value <= 0 || double.IsNaN(price.Value) || price.Value <= 0)
        {
            Desk.Say("Enter the shares and the price per share.", error: true);
            return;
        }
        var body = new JsonObject
        {
            ["action"] = fill is null ? "add" : "update", ["fillId"] = fill is null ? "fl_" + Guid.NewGuid().ToString("N")[..10] : Str(fill, "id"),
            ["side"] = side, ["shares"] = shares.Value, ["price"] = price.Value,
            ["date"] = DateOnly.FromDateTime((date.Date ?? DateTimeOffset.Now).Date).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["note"] = note.Text.Trim(), ["device"] = "desk",
        };
        var r = await Desk.Send($"/api/stocks/pitches/{Enc(pitchId)}/fills", body, fill is null ? $"Record {side}" : "Correct tranche", "Saved");
        if (r.Accepted) await ReloadAsync();
    }

    /// <summary>"Contenders": every name the agent proposed for the pitch (the pitch, the others that passed by fit, the
    /// ones that failed a check: why it was proposed or the failed check, the fit score, a reward / risk hint once its
    /// view was built); click one for its risk vs reward drill-down. Null when the pitch has none (an older kiosk).</summary>
    private StackPanel? ContendersList(JsonNode pitch)
    {
        var list = Arr(pitch, "contenders").OfType<JsonNode>().ToList();
        if (list.Count == 0) return null;
        var sp = new StackPanel { Spacing = 4 };
        var head = new WrapPanel { Gap = 12 };
        head.Children.Add(Caps($"Contenders ({list.Count})"));
        if (Str(pitch, "riskPath") is { } riskPath)
        {
            var b = Btn("Risk vs reward", () => OpenDrill(riskPath), "\uE9D2", accent: true);
            ToolTipService.SetToolTip(b, "The pitch's reward (median, upside, dividends) vs its risk (bad year, drawdown, account volatility before → after)");
            head.Children.Add(b);
        }
        sp.Children.Add(head);
        foreach (var c in list)
        {
            var passed = Flag(c, "passed");
            var winner = Flag(c, "winner");
            var sent = Str(c, "sentAt") is not null;
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(T($"{Int(c, "rank")}.", 13, "MutedText"));
            var mid = new StackPanel { Spacing = 1 };
            mid.Children.Add(T((Str(c, "symbol") ?? "") + (Str(c, "name") is { Length: > 0 } nm ? " · " + nm : ""), 14, winner ? "AccentText" : "TextFillColorPrimaryBrush", bold: winner));
            var meta = new List<string>();
            if (Str(c, "sector") is { Length: > 0 } sec) meta.Add(sec);
            if (D(c, "fitScore") is { } fit) meta.Add($"fit {fit:0}");
            var line = passed ? Str(c, "why") : Arr(c, "problems").Select(x => x?.ToString()).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            if (line is { Length: > 0 }) meta.Add(line);
            mid.Children.Add(T(string.Join(" · ", meta), 12, passed ? "MutedText" : "WarnBrush"));
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);
            var right = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(Chip(winner ? "The pitch" : sent ? "Sent" : passed ? "Passed" : "Failed checks", winner ? "AccentText" : sent ? "OkBrush" : passed ? "MutedText" : "WarnBrush"));
            if (Str(c, "hint") is { Length: > 0 } hint)
            {
                var ht = T(hint, 12, "MutedText");
                ht.HorizontalAlignment = HorizontalAlignment.Right;
                ToolTipService.SetToolTip(ht, "Median / 1-in-10 bad year, one year out");
                right.Children.Add(ht);
            }
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            if (Str(c, "path") is { } path)
            {
                var row = new Button
                {
                    Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = Res("PanelBackground"), BorderThickness = new Thickness(0), Padding = new Thickness(8, 6, 8, 6),
                };
                AutomationProperties.SetName(row, $"{Str(c, "symbol")}: risk vs reward");
                ToolTipService.SetToolTip(row, "Open its risk vs reward");
                row.Click += (_, _) => OpenDrill(path);
                sp.Children.Add(row);
            }
            else sp.Children.Add(g);
        }
        return sp;
    }

    private UIElement PitchDetail(JsonNode pitch)
    {
        var sp = new StackPanel { Spacing = 8 };
        if (Str(pitch, "fit") is { Length: > 0 } fit) sp.Children.Add(Labelled("Fit", fit));
        var facts = Arr(pitch, "facts").Select(f => f?.GetValue<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        if (facts.Count > 0)
        {
            sp.Children.Add(Caps("Facts"));
            foreach (var f in facts) sp.Children.Add(TickerText.Tick(Body("•  " + f, 13)));
        }
        if (Str(pitch, "valuation") is { Length: > 0 } val) sp.Children.Add(Labelled("Valuation", val));
        var cats = Arr(pitch, "catalysts").OfType<JsonNode>().ToList();
        if (cats.Count > 0)
        {
            sp.Children.Add(Caps("Catalysts"));
            foreach (var c in cats) sp.Children.Add(Body($"•  {(Txt(c, "when") is { Length: > 0 } w ? w + ": " : "")}{Txt(c, "what")}", 13));
        }
        var cases = Arr(pitch, "cases").OfType<JsonNode>().ToList();
        if (cases.Count > 0)
        {
            sp.Children.Add(Caps("Bull / base / bear"));
            var table = Table(-60, -90, -60, 1);
            foreach (var c in cases)
            {
                var name = Str(c, "name") ?? "";
                var brush = name switch { "bull" => "OkBrush", "bear" => "AlertBrush", _ => "TextFillColorPrimaryBrush" };
                var thesis = TickerText.Tick(Body(Str(c, "thesis") ?? "", 13));
                AddRow(table, Cell(CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name), 13, bold: true, brush: brush),
                    NumCell(D(c, "target") is { } tg ? Money(tg) : "--", size: 13),
                    NumCell(D(c, "probability") is { } pr ? $"{pr * 100:0}%" : "--", "MutedText", 13), thesis);
            }
            sp.Children.Add(table);
        }
        if (Str(pitch, "risks") is { Length: > 0 } risks) sp.Children.Add(Labelled("Risks", risks));
        if (Str(pitch, "wrongIf") is { Length: > 0 } wi) sp.Children.Add(Labelled("Wrong if", wi));
        if (Str(pitch, "entryPlan") is { Length: > 0 } ep) sp.Children.Add(Labelled("Entry plan", ep));
        var meta = new List<string>();
        if (Txt(pitch, "confidence") is { Length: > 0 } conf) meta.Add(conf + " confidence");
        if (D(pitch, "entryPrice") is { } e) meta.Add("entry " + Money(e));
        if (D(pitch, "priceNow") is { } pn) meta.Add("now " + Money(pn));
        if (Str(pitch, "week") is { Length: > 0 } wk) meta.Add("week of " + Date(wk));
        if (When(pitch, "decidedAt") is { } da) meta.Add("decided " + WhenShort(da));
        if (Flag(pitch, "monitorTurnedOn")) meta.Add("Monitor turned on");
        if (meta.Count > 0) sp.Children.Add(Muted(string.Join(" · ", meta), 12));
        var sources = Arr(pitch, "sources").Where(x => Str(x, "url") is not null).ToList();
        if (sources.Count > 0)
        {
            var links = new WrapPanel { Gap = 14 };
            links.Children.Add(Muted("Sources:", 12));
            foreach (var src in sources) links.Children.Add(Link(Str(src, "title") ?? "link", Str(src, "url")!));
            sp.Children.Add(links);
        }
        var rejected = Arr(pitch, "rejected").Select(r => r?.GetValue<string>()).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (rejected.Count > 0 && !Arr(pitch, "contenders").Any()) sp.Children.Add(Muted("Considered and rejected: " + string.Join("; ", rejected), 12));
        if (Desk.AskInChat is { } ask && Str(pitch, "symbol") is { Length: > 0 } s)
            sp.Children.Add(Actions(Btn("Ask", () => ask($"About this week's pitch: {s} for my {Str(pitch, "account")} account. Thesis: {Str(pitch, "thesis")} Walk me through it: is it right for me, what could go wrong, and how would I size and enter it?"), "")));
        return sp;
    }

    // ---- Options ideas ----

    /// <summary>"Options ideas": the track record, this week's ideas (click for quotes and the management plan), a short
    /// history with outcomes, Build now (live) when this week's aren't done. Null from an older kiosk.</summary>
    private UIElement? OptionsIdeasPanel()
    {
        if (Ins?["optionsIdeas"] is not JsonObject o) return null;
        var sp = new StackPanel { Spacing = 10 };
        if (!Flag(o, "enabled"))
        {
            sp.Children.Add(Muted("Options ideas are off on the kiosk.", 13));
            return Panel("Options ideas", sp);
        }
        var sc = o["score"];
        if (Int(sc, "count") > 0)
        {
            var parts = new List<string> { $"{Int(sc, "count")} idea{(Int(sc, "count") == 1 ? "" : "s")}", $"{Int(sc, "settled")} settled" };
            if (Int(sc, "settled") > 0)
            {
                parts.Add($"won {Int(sc, "won")} ({D(sc, "winRatePct") ?? 0:0}%)");
                if (D(sc, "avgReturnPct") is { } ar) parts.Add($"avg {Pct(ar)} on capital");
            }
            if (Int(sc, "assigned") > 0) parts.Add($"{Int(sc, "assigned")} assigned");
            parts.Add($"{Int(sc, "placed")} placed / {Int(sc, "passed")} passed");
            if (Int(sc, "placed") > 0 && D(sc, "placedPnl") is { } pp) parts.Add("placed P&L " + Change(pp, null));
            sp.Children.Add(Body(string.Join(" · ", parts), 14));
        }
        if (Flag(o, "writing")) sp.Children.Add(Row(new ProgressRing { IsActive = true, Width = 16, Height = 16 }, Muted("Building this week's options ideas on the kiosk…", 13)));
        if (Str(o, "lastError") is { Length: > 0 } le) sp.Children.Add(Colored("Last run: " + le, "WarnBrush", 13));
        if (Str(o, "lastNote") is { Length: > 0 } note) sp.Children.Add(Muted(note, 12));

        var accounts = Arr(o, "accounts").OfType<JsonNode>().ToList();
        if (accounts.Count == 0)
            sp.Children.Add(Muted("Turn on options in an account's … > Account settings (Accounts tab, open the account).", 13));
        else
            sp.Children.Add(Muted("Accounts: " + string.Join(", ", accounts.Select(a => $"{Str(a, "name")} (level {Int(a, "level")})")), 12));

        var latest = Arr(o, "latest").OfType<JsonNode>().ToList();
        if (accounts.Count > 0 || latest.Count > 0)
        {
            sp.Children.Add(Caps("This week"));
            if (latest.Count == 0) sp.Children.Add(Muted(Flag(o, "thisWeekDone") ? "Nothing worth placing this week." : "Not built yet this week.", 13));
            foreach (var idea in latest) sp.Children.Add(IdeaCard(idea));
        }

        var latestIds = latest.Select(x => Str(x, "id")).ToHashSet();
        var history = Arr(o, "history").OfType<JsonNode>().Where(h => !latestIds.Contains(Str(h, "id"))).Take(8).ToList();
        if (history.Count > 0)
        {
            sp.Children.Add(Caps("Earlier ideas"));
            var table = Table(1.6, 1.2, -70, 1.1, 1.3);
            foreach (var h in history)
            {
                var oc = h["outcome"];
                var result = oc is null ? DecisionBadge(Str(h, "decision")).Text
                    : (Str(oc, "result") ?? "settled") + (D(oc, "returnPct") is { } r ? " " + Pct(r) : "") + (D(oc, "pnl") is { } pnl ? " · " + Change(pnl, null) : "");
                AddRow(table, Cell($"{Str(h, "strategyLabel") ?? Str(h, "strategy")} {Str(h, "symbol")}", 13, bold: true), Cell(Str(h, "account") ?? "", 13, brush: "MutedText"),
                    Cell(Date(Str(h, "expiration")), 13), Cell(DecisionBadge(Str(h, "decision")).Text, 13, brush: DecisionBadge(Str(h, "decision")).Brush),
                    NumCell(result, oc is null ? "MutedText" : UpDown(D(oc, "pnl") ?? D(oc, "returnPct")), 13));
            }
            sp.Children.Add(table);
        }
        sp.Children.Add(Muted("Ideas use live option quotes at the time they're built; prices move. SideCar never trades: Workstream only records your decision.", 12));

        var actions = new List<UIElement>();
        if (!Flag(o, "thisWeekDone") && accounts.Count > 0)
        {
            var build = Btn(_ideasBusy ? "Starting…" : "Build now", async () =>
            {
                if (_ideasBusy) return;
                _ideasBusy = true;
                Draw();
                try { await RunLiveAsync("/api/stocks/options-ideas/run", new JsonObject(), "Build options ideas"); }
                finally { _ideasBusy = false; Draw(); }
            }, "", accent: true);
            build.IsEnabled = !_ideasBusy && !KioskOffline && !Flag(o, "writing");
            actions.Add(build);
        }
        actions.Add(Btn("Open Workstream", () => Desk.Open("Workstream"), ""));
        sp.Children.Add(Actions(actions.ToArray()));

        var budget = o["budget"];
        var subtitle = "Weekly, within each account's approval level" +
                       (budget is not null && Int(budget, "ideasPerWeek") > 0 ? $" · up to {Int(budget, "ideasPerWeek")} a week" : "") +
                       (budget is not null && Int(budget, "max") > 0 ? $" · {Int(budget, "used")} of {Int(budget, "max")} runs this week" : "");
        return Panel("Options ideas", sp, subtitle);
    }

    private static string Unl(double? v) => v is { } d ? Money(d) : "unlimited";

    private UIElement IdeaCard(JsonNode idea)
    {
        var id = Str(idea, "id") ?? "";
        var summary = new StackPanel { Spacing = 6 };
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = $"{Str(idea, "strategyLabel") ?? Str(idea, "strategy")} on {Str(idea, "symbol")}" + (Str(idea, "account") is { Length: > 0 } acc ? " · " + acc : "");
        head.Children.Add(T(title, 15, bold: true));
        var badge = StatusBadge(idea);
        Grid.SetColumn(badge, 1);
        head.Children.Add(badge);
        summary.Children.Add(head);
        if (Str(idea, "trade") is { Length: > 0 } trade) summary.Children.Add(T(trade, 14));
        var when = new List<string?>
        {
            Str(idea, "name"), Str(idea, "expiration") is { } ex ? "expires " + Date(ex, "MMM d, yyyy") : null,
            Int(idea, "dte") > 0 ? $"{Int(idea, "dte")} days" : null, Int(idea, "contracts") > 0 ? $"{Int(idea, "contracts")} contract{(Int(idea, "contracts") == 1 ? "" : "s")}" : null,
            Int(idea, "level") > 0 ? $"level {Int(idea, "level")}" : null,
        };
        summary.Children.Add(T(string.Join(" · ", when.Where(s => !string.IsNullOrEmpty(s))), 12, "MutedText"));

        var figs = new WrapPanel { Gap = 18 };
        var net = D(idea, "netPremium") ?? 0;
        figs.Children.Add(Figure(net >= 0 ? "Net credit" : "Net debit", Money(Math.Abs(net)) + "/sh", net >= 0 ? "OkBrush" : "TextFillColorPrimaryBrush", 15));
        figs.Children.Add(Figure("Chance of profit", P1(D(idea, "pop")), size: 15, note: D(idea, "assignment") is { } asg ? $"assignment {asg:0.#}%" : null));
        if (D(idea, "yieldPct") is not null || D(idea, "annualizedPct") is not null)
            figs.Children.Add(Figure("Yield", P1(D(idea, "yieldPct")), size: 15, note: D(idea, "annualizedPct") is { } an ? $"{an:0.#}% annualized" : null));
        figs.Children.Add(Figure("Max profit / loss", $"{Unl(D(idea, "maxProfit"))} / {Unl(D(idea, "maxLoss"))}", size: 15));
        var bes = Arr(idea, "breakevens").Select(b => b is JsonValue v && v.TryGetValue<double>(out var d) ? Money(d) : null).Where(b => b is not null).ToList();
        if (bes.Count > 0) figs.Children.Add(Figure("Breakeven", string.Join(" / ", bes), size: 15));
        var ivRank = D(idea, "ivRank") is { } rank ? $"IV rank {rank:0}" + (D(idea, "ivPercentile") is { } pctl ? $" · pctl {pctl:0}" : "") : $"IV rank building, {Int(idea, "ivDays")} days";
        figs.Children.Add(Figure("IV", P1(D(idea, "ivNow")), size: 15, note: ivRank));
        if (D(idea, "capital") is { } cap)
            figs.Children.Add(Figure("Collateral", Money(cap), size: 15, note: D(idea, "collateralPct") is { } cp ? $"{cp:0.#}% of the account" : null));
        summary.Children.Add(figs);
        var greeks = new List<string>();
        if (D(idea, "netDelta") is { } nd) greeks.Add($"delta {nd:0.00}");
        if (D(idea, "thetaPerDay") is { } th) greeks.Add($"theta {Change(th, null).Replace("▲ ", "").Replace("▼ ", "")}/day");
        if (D(idea, "vegaPerPoint") is { } vg) greeks.Add($"vega {Change(vg, null).Replace("▲ ", "").Replace("▼ ", "")}/IV pt");
        if (D(idea, "hv30") is { } hv) greeks.Add($"HV30 {hv:0.#}%");
        if (greeks.Count > 0) summary.Children.Add(T(string.Join(" · ", greeks), 12, "MutedText"));
        foreach (var f in Arr(idea, "flags").Select(x => x?.GetValue<string>()).Where(x => !string.IsNullOrWhiteSpace(x)))
            summary.Children.Add(T("⚠ " + f, 12, "WarnBrush"));
        if (Str(idea, "rationale") is { Length: > 0 } rat) summary.Children.Add(T(rat, 13));
        var rec = Str(idea, "recommendation") ?? "place";
        var recLine = $"Recommendation: {rec}" + (Txt(idea, "confidence") is { Length: > 0 } conf ? $" ({conf} confidence)" : "");
        summary.Children.Add(T(recLine, 13, rec switch { "place" => "OkBrush", "pass" => "MutedText", _ => "AccentText" }, bold: true));
        if (rec == "adjust" && Str(idea, "adjust") is { Length: > 0 } adj) summary.Children.Add(T("Adjust: " + adj, 13));
        if (idea["outcome"] is { } oc)
            summary.Children.Add(T($"Outcome: {Str(oc, "result")}" + (D(oc, "pnl") is { } pnl ? " · " + Change(pnl, D(oc, "returnPct")) : "") + (D(oc, "expiryPrice") is { } xp ? $" · {Str(idea, "symbol")} at expiry {Money(xp)}" : ""),
                13, UpDown(D(oc, "pnl"))));
        if (Str(idea, "status") == "error" && Str(idea, "error") is { Length: > 0 } err) summary.Children.Add(T(err, 12, "AlertBrush"));
        var accent = Str(idea, "status") == "error" ? "AlertBrush" : rec == "pass" ? "MutedText" : "AccentText";
        return ExpandCard("o:" + id, _ideaOpen, summary, () => IdeaDetail(idea), accent);
    }

    private UIElement IdeaDetail(JsonNode idea)
    {
        var sp = new StackPanel { Spacing = 8 };
        var quotes = Arr(idea, "quotes").OfType<JsonNode>().ToList();
        if (quotes.Count > 0)
        {
            sp.Children.Add(Caps("Quotes"));
            var table = Table(1.4, 1, 1, 1, 1, 1, 0.9, 0.9);
            AddRow(table, Caps("Contract"), NumCell("Bid", "MutedText", 11), NumCell("Ask", "MutedText", 11), NumCell("Mid", "MutedText", 11),
                NumCell("Open int.", "MutedText", 11), NumCell("Volume", "MutedText", 11), NumCell("IV", "MutedText", 11), NumCell("Delta", "MutedText", 11));
            foreach (var q in quotes)
            {
                var iv = D(q, "iv") is { } v ? (v < 5 ? v * 100 : v) : (double?)null; // Tradier gives a fraction
                AddRow(table, Cell($"{D(q, "strike")?.ToString("0.##", Us)} {Str(q, "type")}".Trim(), 13, bold: true),
                    NumCell(Money(D(q, "bid")), size: 13), NumCell(Money(D(q, "ask")), size: 13), NumCell(Money(D(q, "mid")), size: 13),
                    NumCell(D(q, "openInterest") is { } oi ? oi.ToString("#,##0", Us) : "--", size: 13), NumCell(D(q, "volume") is { } vol ? vol.ToString("#,##0", Us) : "--", size: 13),
                    NumCell(P1(iv), size: 13), NumCell(D(q, "delta") is { } d ? d.ToString("0.00", Us) : "--", size: 13));
            }
            sp.Children.Add(table);
        }
        var legs = Arr(idea, "legs").OfType<JsonNode>().ToList();
        if (legs.Count > 0)
            sp.Children.Add(Muted("Legs: " + string.Join("; ", legs.Select(l => $"{Int(l, "quantity"):+0;-0} {D(l, "strike")?.ToString("0.##", Us)} {Str(l, "type")} @ {Money(D(l, "premium"))}")), 12));
        if (Str(idea, "fit") is { Length: > 0 } fit) sp.Children.Add(Labelled("Fit", fit));
        if (Str(idea, "management") is { Length: > 0 } mg) sp.Children.Add(Labelled("Management plan", mg));
        var meta = new List<string>();
        if (Str(idea, "week") is { Length: > 0 } wk) meta.Add("week of " + Date(wk));
        if (Str(idea, "taxType") is { Length: > 0 } tt) meta.Add(tt);
        if (When(idea, "decidedAt") is { } da) meta.Add("decided " + WhenShort(da));
        if (meta.Count > 0) sp.Children.Add(Muted(string.Join(" · ", meta), 12));
        if (Desk.AskInChat is { } ask)
            sp.Children.Add(Actions(Btn("Ask", () => ask($"About this week's options idea: {Str(idea, "trade")} in my {Str(idea, "account")} account. {Str(idea, "rationale")} Walk me through the risks, what happens at expiration and how I'd manage it."), "")));
        return sp;
    }
}
