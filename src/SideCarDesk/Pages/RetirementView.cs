using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using SideCarTasks.Retirement;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Stocks page's Retirement tab on the desk (docs/retirement-planner.md): dashboard with the success gauge,
/// charts (income vs spending, wealth fan, Social Security grid and break-even, RMDs, balances, allocation and glide
/// path, cash ladder), tax / investing / protection tables, the action plan, the advisor report, live what-ifs and the
/// profile (first-run wizard, then a sectioned editor). Reads go through the read cache (GetJsonAsync), the profile
/// save through the outbox (Desk.Send), what-ifs / report / recompute are live only (PostOnceAsync).
///
/// Privacy: every [Total] field of PlanResult (net worth, investable, liabilities, end / legacy wealth, bucket values,
/// end balances, fan percentiles, legacy columns, stress end wealth, estate) shows "$•••••" until <see cref="Revealed"/>
/// (the Stocks eye); wealth charts keep their shape with masked axis labels and tooltips. Outside-asset values and
/// liability balances in the profile editor are masked the same way. Income, taxes, spending, conversions, deltas and
/// percentages always show.
///
/// Hosting (StocksPage's Retirement tab):
///   _ret ??= new RetirementView(Desk); _ret.Interacted += KeepRevealed;   // once
///   retirementTabHost.Content = _ret.Root; _ret.Revealed = _revealed; _ = _ret.RefreshAsync();   // when the tab is shown
///   if (_ret is not null) _ret.Revealed = on;   // in SetReveal (and in Hidden via SetReveal(false))
///   in LoadAsync while the tab is showing: await _ret.RefreshAsync();
/// </summary>
public sealed partial class RetirementView
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private const string Masked = "$•••••";

    private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Desk _desk;
    private readonly Grid _root = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly TextBlock _status = Muted("", 13);
    private readonly ProgressRing _busy = new() { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly Border _navHost = new();
    private readonly StackPanel _body = new() { Spacing = 14, Padding = new Thickness(0, 0, 8, 24) };
    private readonly ScrollViewer _scroll;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(6) };

    private JsonNode? _data;
    private PlanResult? _r;
    private string? _loadError;
    private string _sig = "";
    private bool _loading;
    private bool _revealed;
    private string _section = "overview";
    private DateTime _pollUntil = DateTime.MinValue;
    private string? _reportLocal; // "writing" right after asking for a report, until the kiosk says so

    public RetirementView(Desk desk)
    {
        _desk = desk;
        _scroll = new ScrollViewer { Content = _body, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var top = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _busy.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_busy);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_status, 1);
        top.Children.Add(_status);
        var buttons = Row(
            ExportButton(),
            Btn("Recompute", Safe(RecomputeAsync, "Recompute"), ""),
            Btn("Refresh", Safe(RefreshAsync, "Refresh"), ""));
        Grid.SetColumn(buttons, 2);
        top.Children.Add(buttons);

        var nav = new ScrollViewer
        {
            Content = _navHost, HorizontalScrollMode = ScrollMode.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 0, 0, 10),
        };

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition());
        _root.Children.Add(top);
        Grid.SetRow(nav, 1);
        _root.Children.Add(nav);
        Grid.SetRow(_scroll, 2);
        _root.Children.Add(_scroll);

        // Any click, key or scroll counts as activity (the host restarts its 5-minute re-hide timer).
        _root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Interacted?.Invoke()), handledEventsToo: true);
        _root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => Interacted?.Invoke()), handledEventsToo: true);
        _root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => Interacted?.Invoke()), handledEventsToo: true);

        _poll.Tick += async (_, _) =>
        {
            try
            {
                if (!NeedsPoll) { _poll.Stop(); return; }
                await RefreshAsync();
            }
            catch (Exception ex) { Fail("Refreshing the plan", ex); }
        };
        _root.Unloaded += (_, _) => _poll.Stop();
        _root.Loaded += (_, _) => { if (NeedsPoll) _poll.Start(); };
        _whatIfTimer.Tick += async (_, _) =>
        {
            _whatIfTimer.Stop();
            try { await RunWhatIfAsync(); }
            catch (Exception ex) { _wRunning = false; _wError = "The what-if failed: " + ex.Message; try { DrawWhatIfResult(); } catch { } }
        };
        Draw();
    }

    /// <summary>The view to put in the Retirement tab.</summary>
    public FrameworkElement Root => _root;

    // ---- crash guards: every handler goes through these so one bad value never takes the desk app down ----

    /// <summary>Shows a failure in the status bar instead of letting it escape a UI event.</summary>
    private void Fail(string what, Exception ex)
    {
        try { _desk.Say($"{what} failed: {ex.Message}", error: true); } catch { /* the status bar itself failed: nothing more to do */ }
    }

    /// <summary>Wraps a click handler: it runs after the click event has finished (so a redraw that removes the button
    /// is safe) and its exceptions are shown instead of crashing the app.</summary>
    private Func<Task> Safe(Func<Task> f, string what = "That")
    {
        return async () =>
        {
            await Task.Yield();
            try { await f(); }
            catch (Exception ex) { Fail(what, ex); }
        };
    }

    private Button SPrimary(string text, Func<Task> onClick, string? glyph = null, double height = 36) => Fluent.Primary(text, Safe(onClick, text), glyph, height);
    private Button SSecondary(string text, Func<Task> onClick, string? glyph = null) => Fluent.Secondary(text, Safe(onClick, text), glyph);
    private Button SQuiet(string text, Func<Task> onClick, string? glyph = null) => Fluent.Quiet(text, Safe(onClick, text), glyph);
    private Button SQuiet(string text, Action onClick, string? glyph = null) => SQuiet(text, () => { onClick(); return Task.CompletedTask; }, glyph);

    /// <summary>Runs <paramref name="a"/> on the UI thread after the current event (a ComboBox / date picker / expander
    /// must not be torn out of the tree from inside its own change event).</summary>
    private void Later(Action a)
    {
        var q = _root.DispatcherQueue;
        if (q is null || !q.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { try { a(); } catch (Exception ex) { Fail("Redrawing", ex); } }))
        {
            try { a(); } catch (Exception ex) { Fail("Redrawing", ex); }
        }
    }

    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    /// <summary>A confirm dialog, one at a time (WinUI allows only one open ContentDialog; a second one throws).</summary>
    private async Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        if (!await DialogGate.WaitAsync(0)) return false;
        try { return await _desk.ConfirmAsync(title, text, yes); }
        catch (Exception ex) { Fail("The dialog", ex); return false; }
        finally { DialogGate.Release(); }
    }

    /// <summary>The host's Stocks eye: wealth totals show only while true. Setting it redraws.</summary>
    public bool Revealed
    {
        get => _revealed;
        set { if (_revealed == value) return; _revealed = value; Draw(); }
    }

    /// <summary>Raised on any click, key or scroll in the view (restart the re-hide timer).</summary>
    public event Action? Interacted;

    private bool KioskOffline => _desk.Client.Link == Services.Link.Offline;
    private string State => Str(_data, "state") ?? "";
    private bool Computing => Flag(_data, "computing") || State == "computing";
    private JsonNode? Report => _data?["report"];
    private string ReportStatus => _reportLocal ?? Str(Report, "status") ?? "none";
    private bool NeedsPoll => Computing || ReportStatus == "writing" || DateTime.Now < _pollUntil;

    /// <summary>Loads (or reloads) the plan from the kiosk; offline it shows the saved copy.</summary>
    public async Task RefreshAsync()
    {
        if (_loading) return;
        _loading = true;
        try
        {
            _data = await _desk.Client.GetJsonAsync("/api/retirement");
            _loadError = null;
            _r = null;
            if (_data?["results"] is JsonObject o)
            {
                try { _r = Sanitize(JsonSerializer.Deserialize<PlanResult>(o.ToJsonString(), J)); }
                catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { _loadError = "Couldn't read the plan: " + ex.Message; }
            }
            // The local "writing" ends once the kiosk reports writing / error, a report newer than the ask, or after 15 minutes.
            var ks = Str(Report, "status");
            if (_reportLocal is not null && (ks is "writing" or "error" || (ks == "ready" && When(Report, "at") > _reportAskedAt) || DateTime.Now > _reportAskedAt.AddMinutes(15))) _reportLocal = null;
            if (_section == "profile" || State == "needsSetup") await EnsureProfileAsync();
        }
        catch (Exception ex)
        {
            _loadError = ex is KioskOfflineException ? "Kiosk out of reach, and nothing saved on this PC yet." : ex.Message;
        }
        finally { _loading = false; }

        var sig = string.Join("|", Str(_data, "computedAt"), State, Computing, ReportStatus, Str(Report, "at"), KioskOffline, _loadError, Str(_data, "profileUpdated"));
        var changed = sig != _sig;
        _sig = sig;
        // Don't rebuild the profile editor under the user's hands (edits live in _edit; a rebuild would only lose focus).
        if (changed && !(_section == "profile" && _dirty)) Draw(); else DrawStatus();
        if (NeedsPoll && _root.IsLoaded && !_poll.IsEnabled) _poll.Start();
    }

    /// <summary>Makes a deserialized result safe to draw: null lists / objects become empty ones, null list items are
    /// dropped and NaN / infinite numbers become 0 (the JSON options accept "NaN"; one would poison a chart).</summary>
    internal static T? Sanitize<T>(T? o) where T : class
    {
        Scrub(o, 0);
        return o;
    }

    private static void Scrub(object? o, int depth)
    {
        if (o is null || depth > 6) return;
        var t = o.GetType();
        if (t.Namespace != typeof(PlanResult).Namespace) return;
        foreach (var prop in t.GetProperties())
        {
            if (!prop.CanRead || !prop.CanWrite || prop.GetIndexParameters().Length > 0) continue;
            var pt = prop.PropertyType;
            var v = prop.GetValue(o);
            if (pt == typeof(double)) { if (!double.IsFinite((double)v!)) prop.SetValue(o, 0.0); }
            else if (pt == typeof(double?)) { if (v is double d && !double.IsFinite(d)) prop.SetValue(o, null); }
            else if (pt == typeof(string)) { if (v is null && Nullable.GetUnderlyingType(pt) is null && !IsNullableRef(prop)) prop.SetValue(o, ""); }
            else if (pt.IsArray)
            {
                var et = pt.GetElementType()!;
                if (v is null) prop.SetValue(o, Array.CreateInstance(et, 0));
                else if (et == typeof(double)) { var a = (double[])v; for (var i = 0; i < a.Length; i++) if (!double.IsFinite(a[i])) a[i] = 0; }
            }
            else if (pt.IsGenericType && pt.GetGenericTypeDefinition() == typeof(List<>))
            {
                if (v is null) { prop.SetValue(o, Activator.CreateInstance(pt)); continue; }
                var list = (System.Collections.IList)v;
                for (var i = list.Count - 1; i >= 0; i--) if (list[i] is null) list.RemoveAt(i); else Scrub(list[i], depth + 1);
            }
            else if (pt.IsClass && pt.Namespace == typeof(PlanResult).Namespace)
            {
                if (v is null && pt.GetConstructor(Type.EmptyTypes) is not null && !IsNullableRef(prop)) { v = Activator.CreateInstance(pt); prop.SetValue(o, v); }
                Scrub(v, depth + 1);
            }
        }
    }

    private static bool IsNullableRef(System.Reflection.PropertyInfo p) =>
        new System.Reflection.NullabilityInfoContext().Create(p).ReadState == System.Reflection.NullabilityState.Nullable;

    // ================================================================ formatting

    private static string M(double v) => (v < 0 ? "−" : "") + "$" + Math.Round(Math.Abs(v)).ToString("N0", Us);
    private static string K(double v) => RetCharts.Short(v);
    private static string P(double frac, string f = "0") => (frac * 100).ToString(f, Us) + "%";
    private static string Pct(double pct, string f = "0.#") => pct.ToString(f, Us) + "%";
    private static string Pts(double fracDelta) => (fracDelta >= 0 ? "+" : "−") + Math.Abs(fracDelta * 100).ToString("0.#", Us) + " pts";
    private static string Dm(double v) => Math.Abs(v) < 0.5 ? "$0" : (v > 0 ? "+" : "−") + K(Math.Abs(v));
    private static string Age(double a) => a.ToString(Math.Abs(a % 1) < 0.01 ? "0" : "0.#", Us);
    private string Tot(double v) => _revealed ? K(v) : Masked;
    private string TotFull(double v) => _revealed ? M(v) : Masked;
    private static string Date(string? iso, string fmt = "MMM d, yyyy") =>
        DateTime.TryParse(iso, Us, DateTimeStyles.None, out var d) ? d.ToString(fmt, Us) : iso ?? "";

    // ================================================================ building blocks

    private static TextBlock Cap(string text) => new() { Text = text.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = Res("MutedText") };

    private static TextBlock Big(string text, double size = 26) => new() { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, FontFamily = Fluent.Display, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };

    /// <summary>A section card: small caps title, optional subtitle, content.</summary>
    private static Border Sec(string title, string? subtitle, params UIElement?[] content)
    {
        var sp = new StackPanel { Spacing = 10 };
        sp.Children.Add(Heading(title, 18));
        if (!string.IsNullOrWhiteSpace(subtitle)) sp.Children.Add(Muted(subtitle, 13));
        foreach (var c in content) if (c is not null) sp.Children.Add(c);
        var b = Card(sp);
        b.CornerRadius = new CornerRadius(8);
        b.Padding = new Thickness(20, 16, 20, 18);
        return b;
    }

    /// <summary>A figure tile: label, big value, a line under it, optional extra (a mini bar).</summary>
    private static Border Kpi(string label, string value, string? sub = null, string? tip = null, UIElement? extra = null, double width = 262)
    {
        var sp = new StackPanel { Spacing = 4 };
        sp.Children.Add(Cap(label));
        sp.Children.Add(Big(value));
        if (!string.IsNullOrWhiteSpace(sub)) sp.Children.Add(Muted(sub, 12));
        if (extra is not null) sp.Children.Add(extra);
        var b = new Border
        {
            Child = sp, Width = width, Background = Res("PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 14),
        };
        if (tip is not null) ToolTipService.SetToolTip(b, tip);
        return b;
    }

    private static WrapPanel Tiles(params UIElement?[] items)
    {
        var w = new WrapPanel { Gap = 12 };
        foreach (var i in items) if (i is not null) w.Children.Add(i);
        return w;
    }

    /// <summary>A labelled bar against a scale (sustainable spending, coverage).</summary>
    private static Grid MiniBar(string label, double v, double max, Brush brush, string valueText, string? tip = null)
    {
        var g = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Center });
        var track = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Center };
        var f = !(max > 0) || !double.IsFinite(v / max) ? 0 : Math.Clamp(v / max, 0, 1); // GridLength(NaN) throws
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, f), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - f), GridUnitType.Star) });
        var back = new Border { Background = RetCharts.Track, CornerRadius = new CornerRadius(4) };
        Grid.SetColumnSpan(back, 2);
        track.Children.Add(back);
        track.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(4) });
        Grid.SetColumn(track, 1);
        g.Children.Add(track);
        var t = new TextBlock { Text = valueText, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(t, 2);
        g.Children.Add(t);
        if (tip is not null) ToolTipService.SetToolTip(g, tip);
        return g;
    }

    private sealed record TRow(string[] Cells, bool Strong = false, string? Tip = null);

    /// <summary>A simple table: first column wide and left, the rest right-aligned; strong rows highlighted.</summary>
    private static Grid Table(string[] head, IEnumerable<TRow> rows, double firstWidth = 2.2)
    {
        var g = new Grid { ColumnSpacing = 14 };
        for (var c = 0; c < head.Length; c++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c == 0 ? firstWidth : 1, GridUnitType.Star) });
        var r = 0;
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < head.Length; c++)
        {
            var t = new TextBlock { Text = head[c], FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, TextAlignment = c == 0 ? TextAlignment.Left : TextAlignment.Right };
            Grid.SetColumn(t, c);
            g.Children.Add(t);
        }
        foreach (var row in rows)
        {
            r++;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bg = new Border
            {
                Background = row.Strong ? Fluent.AccentSoft : RetCharts.Clear, BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(0, 1, 0, 0),
                CornerRadius = new CornerRadius(row.Strong ? 4 : 0), Margin = new Thickness(-6, 0, -6, 0),
            };
            if (row.Tip is not null) ToolTipService.SetToolTip(bg, row.Tip);
            Grid.SetRow(bg, r);
            Grid.SetColumnSpan(bg, head.Length);
            g.Children.Add(bg);
            for (var c = 0; c < head.Length && c < row.Cells.Length; c++)
            {
                var t = new TextBlock
                {
                    Text = row.Cells[c], FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6), IsHitTestVisible = false,
                    FontWeight = row.Strong ? FontWeights.SemiBold : FontWeights.Normal,
                    HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, TextAlignment = c == 0 ? TextAlignment.Left : TextAlignment.Right,
                };
                Grid.SetRow(t, r);
                Grid.SetColumn(t, c);
                g.Children.Add(t);
            }
        }
        return g;
    }

    private static StackPanel Bullets(IEnumerable<string> lines, double size = 13)
    {
        var sp = new StackPanel { Spacing = 4 };
        foreach (var l in lines.Where(l => !string.IsNullOrWhiteSpace(l)))
            sp.Children.Add(new TextBlock { Text = "•  " + l, FontSize = size, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        return sp;
    }

    private static Border Badge(string text, Brush? fg = null, Brush? bg = null) => Fluent.Tag(text, fg, bg);

    // ================================================================ drawing

    private static readonly (string Key, string Label)[] Sections =
    [
        ("overview", "Overview"), ("income", "Income & tax"), ("ss", "Social Security"), ("invest", "Investments"),
        ("protect", "Protection"), ("plan", "Action plan"), ("report", "Report"), ("whatif", "What-if"), ("profile", "Profile"), ("assumptions", "Assumptions"),
    ];

    private void Go(string section)
    {
        _section = section;
        Draw();
        _scroll.ChangeView(null, 0, null, true);
        if (section == "profile" && _edit is null) _ = LoadProfileThenDrawAsync();
    }

    private async Task LoadProfileThenDrawAsync()
    {
        await EnsureProfileAsync();
        if (_section == "profile") Draw();
    }

    private void Draw()
    {
        _typedNumbers.Clear();
        DrawStatus();
        _navHost.Child = Fluent.Segmented(Sections, _section, Go);
        _body.Children.Clear();
        try { DrawBody(); }
        catch (Exception ex)
        {
            App.LogCrash("Retirement." + _section, ex);
            _body.Children.Add(new TextBlock { Text = "⚠ Couldn't draw this part of the plan: " + ex.Message, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap });
        }
        _body.Children.Add(Footer());
    }

    private void DrawStatus()
    {
        UpdateExport();
        var at = When(_data, "computedAt") ?? _r?.ComputedAt;
        string text;
        var warn = false;
        if (_data is null) { text = _loadError ?? "Loading…"; warn = _loadError is not null; }
        else if (_data["available"] is JsonValue av && av.TryGetValue<bool>(out var ok) && !ok) { text = Str(_data, "problem") ?? "The retirement planner is off on the kiosk."; warn = true; }
        else if (KioskOffline) { text = "Kiosk out of reach · showing saved data" + (at is { } a ? " from " + a.ToString("MMM d, h:mm tt", Us) : ""); warn = true; }
        else if (Computing) text = _r is null ? "Computing your plan (5,000 futures)…" : "Recomputing… showing the last results";
        else if (_loadError is not null) { text = _loadError; warn = true; }
        else if (at is { } a2) text = "Computed " + (a2.Date == DateTime.Today ? a2.ToString("h:mm tt", Us) : a2.ToString("MMM d, h:mm tt", Us)) + (_r is { Seconds: > 0 } ? $" in {_r.Seconds:0.#} s" : "");
        else text = State == "needsSetup" ? "Set up your profile to see your plan" : "";
        _status.Text = text;
        _status.Foreground = Res(warn ? "WarnBrush" : "MutedText");
        var busy = Computing || ReportStatus == "writing";
        _busy.IsActive = busy;
        _busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private UIElement Footer()
    {
        var disclaimer = _r?.Disclaimer is { Length: > 0 } d ? d : Str(_data, "disclaimer") ?? Planner.Disclaimer;
        var sp = new StackPanel { Spacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        sp.Children.Add(new TextBlock { Text = "ⓘ " + disclaimer, FontSize = 12, FontStyle = Windows.UI.Text.FontStyle.Italic, Foreground = Res("MutedText"), TextWrapping = TextWrapping.Wrap });
        return sp;
    }

    private void DrawBody()
    {
        if (_data is null) { if (_loadError is null) _body.Children.Add(Muted("Loading your retirement plan…")); return; }
        if (_data["available"] is JsonValue av && av.TryGetValue<bool>(out var on) && !on) { _body.Children.Add(Muted(Str(_data, "problem") ?? "The retirement planner is turned off on the kiosk.")); return; }

        if (_section == "profile") { DrawProfile(); return; }

        // Problems (top-level and from the engine) stay visible above every results section.
        var problems = new List<string>();
        if (Str(_data, "problem") is { Length: > 0 } pr) problems.Add(pr);
        if (_r is not null) problems.AddRange(_r.Problems);
        if (problems.Count > 0)
        {
            var sp = new StackPanel { Spacing = 4 };
            foreach (var p in problems.Distinct()) sp.Children.Add(new TextBlock { Text = "⚠ " + p, FontSize = 13, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap });
            _body.Children.Add(Card(sp));
        }

        if (_r is null)
        {
            if (State == "needsSetup") DrawQuickStart();
            else if (Computing)
            {
                var sp = Row(new ProgressRing { IsActive = true, Width = 28, Height = 28 }, Body("Computing your plan: 5,000 market futures, both return models and every comparison. This takes a few seconds."));
                _body.Children.Add(Card(sp));
            }
            else _body.Children.Add(Muted(State == "error" ? "The plan couldn't be computed. Check the profile, then Recompute." : "No plan yet."));
            if (_section == "report") DrawReport();
            return;
        }

        switch (_section)
        {
            case "overview": DrawOverview(_r); break;
            case "income": DrawIncome(_r); break;
            case "ss": DrawSocialSecurity(_r); break;
            case "invest": DrawInvest(_r); break;
            case "protect": DrawProtect(_r); break;
            case "plan": DrawPlan(_r); break;
            case "report": DrawReport(); break;
            case "whatif": DrawWhatIf(_r); break;
            case "assumptions": DrawAssumptions(_r); break;
        }
    }

    // ================================================================ overview

    private void DrawOverview(PlanResult r)
    {
        var h = r.Headline;
        var people = r.Household.People;

        // Hero: the gauge and the answer.
        var hero = new Grid { ColumnSpacing = 28 };
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition());
        hero.Children.Add(RetCharts.Gauge(h.Success, h.SuccessLow, h.SuccessHigh, 230));
        var text = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var verdict = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        verdict.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = RetCharts.StatusFor(h.Success), VerticalAlignment = VerticalAlignment.Center });
        verdict.Children.Add(new TextBlock { Text = (h.Verdict is { Length: > 0 } v ? v : "Plan") + $" · {P(h.Success)} of futures work", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        text.Children.Add(verdict);
        text.Children.Add(new TextBlock { Text = h.CanRetireAnswer, FontSize = 22, FontFamily = Fluent.Display, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var modelLine = $"Parametric {P(h.ParametricSuccess)} · Historical {P(h.HistoricalSuccess)} · range across models {P(h.SuccessLow)}–{P(h.SuccessHigh)}"
            + (h.SamplingError > 0 ? $" · ±{(h.SamplingError * 100).ToString("0.#", Us)} pts sampling" : "") + $" · {h.Paths:N0} futures · headline uses the {h.Model} model";
        text.Children.Add(Muted(modelLine, 13));
        var ages = new List<string> { $"Planned retirement at {Age(h.RetireAge)}" };
        if (h.EarliestRetireAge is { } e) ages.Add($"earliest with ≥ 85% success: {Age(e)}");
        text.Children.Add(Body(string.Join(" · ", ages), 14));
        if (people.Count > 0)
            text.Children.Add(Muted(string.Join("   ", people.Select(p => $"{p.Name} {p.Age}: retires {Age(p.RetireAge)}, Social Security at {Age(p.ClaimAge)}, plan to {p.LifeExpectancy}")), 13));
        Grid.SetColumn(text, 1);
        hero.Children.Add(text);
        _body.Children.Add(Card(hero));
        // Get on track: the centerpiece right under the gauge (RetirementView.OnTrack.cs).
        _body.Children.Add(OnTrackSection(r));
        // The data-quality warnings are the checklist now (no duplicates); cross-check warnings stay inside it.
        _body.Children.Add(AccuracySection(r));
        if (ThisYearCard(r) is { } thisYear) _body.Children.Add(thisYear);

        // Figures.
        var maxSpend = new[] { h.CurrentSpending, h.SustainableSpending80, h.SustainableSpending90 }.Max();
        var spend = new StackPanel { Spacing = 2 };
        spend.Children.Add(MiniBar("Planned", h.CurrentSpending, maxSpend, RetCharts.Ink2, K(h.CurrentSpending)));
        spend.Children.Add(MiniBar("80% sure", h.SustainableSpending80, maxSpend, RetCharts.Blue, K(h.SustainableSpending80)));
        spend.Children.Add(MiniBar("90% sure", h.SustainableSpending90, maxSpend, RetCharts.Aqua, K(h.SustainableSpending90)));
        var gap = h.SustainableSpending80 - h.CurrentSpending;
        var cover = new StackPanel { Spacing = 2 };
        cover.Children.Add(MiniBar("Covered", h.EssentialCoveredPct, 1, RetCharts.Aqua, P(h.EssentialCoveredPct)));
        _body.Children.Add(Tiles(
            Kpi("Sustainable spending", K(h.SustainableSpending80) + " / yr",
                gap >= 0 ? $"{K(gap)} a year of room at 80% confidence" : $"{K(-gap)} a year over what's 80% sustainable",
                "The most you could spend each year (essential + discretionary, today's dollars) and still succeed in 80% / 90% of futures.", spend, 300),
            Kpi("Essential covered", P(h.EssentialCoveredPct),
                $"Guaranteed {K(h.GuaranteedIncome)} of {K(h.EssentialNeed)} a year" + (h.GuaranteedYear > 0 ? $" (from {h.GuaranteedYear})" : ""),
                "Social Security and pensions as a share of essential spending including healthcare, once all have started.", cover),
            Kpi("Lifetime tax", K(h.LifetimeTax), $"Effective rate {P(h.EffectiveTaxRate, "0.#")}" + (h.LifetimeIrmaa > 0 ? $" · IRMAA {K(h.LifetimeIrmaa)}" : " · no IRMAA"),
                "Federal, Colorado and payroll tax over the whole plan, today's dollars."),
            Kpi("Net worth", Tot(h.NetWorth), $"Investable {Tot(h.Investable)}" + (Math.Abs(h.PropertyEquity) >= 1 ? $" · property equity {Tot(h.PropertyEquity)}" : "") + $" · debts {Tot(h.Liabilities)}",
                _revealed ? null : "Hidden: click the Stocks eye to show wealth totals for 5 minutes."),
            Kpi("Median at the end", Tot(h.MedianEndWealth), $"Bad markets (10th pct) {Tot(h.P10EndWealth)} · legacy after tax {Tot(h.MedianLegacy)}",
                "Investable assets at the end of the plan in today's dollars; legacy is after heirs' taxes.")));
        if (!_revealed) _body.Children.Add(Muted("Wealth totals are hidden: click the eye to show them for 5 minutes.", 12));

        // Tax buckets.
        if (r.Buckets.Count > 0)
        {
            var parts = r.Buckets.Select(b => (b.Label, b.Pct, (Brush)TypeBrush(b.Type), $"{b.Label}: {Pct(b.Pct)} · {TotFull(b.Value)}")).ToList();
            var legend = RetCharts.Legend(r.Buckets.Select(b => ($"{b.Label} {Pct(b.Pct)} · {Tot(b.Value)}", (Brush)TypeBrush(b.Type), false, false)));
            _body.Children.Add(Sec("Tax buckets", "How your investable money is taxed when you spend it. A good mix gives you control over your tax bracket each year.",
                RetCharts.ShareBar(parts, 22), legend));
        }

        // Wealth fan.
        _body.Children.Add(FanSection(r, "Investable assets across 5,000 futures", "Today's dollars. The dark band holds the middle half of outcomes, the light band 80%; the line is the median."));

        // Ruin ages.
        if (r.RuinAges.Count > 0 && r.RuinAges.Sum(x => x.Share) > 0.001)
        {
            var bins = r.RuinAges.OrderBy(x => x.Age).ToList();
            var chart = new RetCharts.Box(150, (c, w, hh) =>
            {
                const double left = 64, right = 12, top = 8;
                var bottom = hh - 22;
                var max = bins.Max(b => b.Share);
                var Y = RetCharts.YAxis(c, left, top, w - right, bottom, max * 100 * 1.05, v => v.ToString("0.#", Us) + "%");
                var slot = (w - left - right) / bins.Count;
                for (var i = 0; i < bins.Count; i++)
                {
                    var y = Y(bins[i].Share * 100);
                    RetCharts.Rect(c, left + i * slot + 1, y, Math.Max(1, slot - 2), Y(0) - y, RetCharts.Orange, 2);
                    if (i % Math.Max(1, bins.Count / 12) == 0) RetCharts.Label(c, bins[i].Age.ToString(Us), left + i * slot + slot / 2, bottom + 4, 11, null, TextAlignment.Center);
                    RetCharts.HoverColumn(c, left + i * slot, top, slot, bottom - top, $"Runs short at age {bins[i].Age} in {P(bins[i].Share, "0.#")} of futures");
                }
            });
            _body.Children.Add(Sec("When plans fail", $"Age of {people.FirstOrDefault()?.Name ?? "the primary"} at the first shortfall, share of all futures ({P(r.RuinAges.Sum(x => x.Share), "0.#")} in total).", chart));
        }

        // Top recommendations.
        var top = r.Recommendations.OrderBy(x => x.Priority).Take(3).ToList();
        if (top.Count > 0)
        {
            var sp = new StackPanel { Spacing = 10 };
            foreach (var rec in top) sp.Children.Add(RecCard(rec, compact: true));
            sp.Children.Add(Actions(SSecondary($"See all {r.Recommendations.Count} recommendations and the 12-month plan", () => { Go("plan"); return Task.CompletedTask; }, "")));
            _body.Children.Add(Sec("Do these first", null, sp));
        }
        if (AssumptionsSection(r) is { } assumed) _body.Children.Add(assumed);
    }

    /// <summary>What has to happen by December 31, on the whole year's income (hidden when there's nothing to do).</summary>
    private Border? ThisYearCard(PlanResult r)
    {
        var t = r.ThisYear;
        if (t is null || t.Year <= 0) return null;
        var tiles = new List<UIElement?>();
        if (t.RothConversion >= 0.5)
            tiles.Add(Kpi("Roth conversion", M(t.RothConversion), $"adds about {M(t.ConversionTax)} in tax" + (t.ConversionRate > 0 ? $" ({P(t.ConversionRate, "0.#")} on it)" : ""),
                "Federal + Colorado tax the conversion adds, including Social Security taxation and deduction phase-outs."));
        if (t.Rmd >= 0.5) tiles.Add(Kpi("RMD for the year", M(t.Rmd), t.Qcd >= 0.5 ? $"QCDs of {M(t.Qcd)} count toward it" : "any part already taken counts toward it"));
        else if (t.Qcd >= 0.5) tiles.Add(Kpi("QCD giving", M(t.Qcd), "straight from the IRA to charity"));
        if (t.GainHarvestRoom >= 0.5) tiles.Add(Kpi("0% gains room", M(t.GainHarvestRoom), "long-term gains you can still realize with no added federal tax"));
        if (t.MarginalRate > 0) tiles.Add(Kpi("Marginal rate", P(t.MarginalRate, "0.#"), "federal + state on the next $1,000" + (t.Bracket > 0 ? $" · {P(t.Bracket)} bracket" : "")));
        if (t.IrmaaHeadroom is { } ih && double.IsFinite(ih)) tiles.Add(Kpi("IRMAA headroom", M(ih), $"MAGI room before the next Medicare premium tier ({t.Year + 2} premiums)"));
        var notes = t.Notes.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (tiles.Count == 0 && notes.Count == 0) return null;
        var sub = (t.DaysLeft > 0 ? $"{t.DaysLeft} day{(t.DaysLeft == 1 ? "" : "s")} left in {t.Year}. " : "") + "These use the whole year's income"
            + (t.TaxableIncome >= 0.5 ? $" (taxable income about {M(t.TaxableIncome)}, MAGI {M(t.Magi)})" : "") + ".";
        return Sec($"This year (by Dec 31, {t.Year})", sub, tiles.Count > 0 ? Tiles(tiles.ToArray()) : null, notes.Count > 0 ? Bullets(notes) : null);
    }

    private static SolidColorBrush TypeBrush(string type) => type switch
    {
        "pretax" => RetCharts.Blue,
        "roth" => RetCharts.Orange,
        "taxable" => RetCharts.Aqua,
        "hsa" => RetCharts.Yellow,
        "cash" => RetCharts.Magenta,
        _ => RetCharts.Violet,
    };

    private Border FanSection(PlanResult r, string title, string subtitle)
    {
        var f = r.Fan;
        var years = f.Years;
        var tip = (int i) =>
        {
            var age = i < f.Ages.Length ? $" · age {f.Ages[i]}" : "";
            string V(double[] a) => i < a.Length ? TotFull(a[i]) : "--";
            return $"{years[i]}{age}\n90th pct {V(f.P90)}\n75th pct {V(f.P75)}\nMedian {V(f.P50)}\n25th pct {V(f.P25)}\n10th pct {V(f.P10)}" + (_revealed ? "" : "\n(wealth totals hidden: click the eye)");
        };
        var chart = RetCharts.FanChart(years, f.Ages, f.P10, f.P25, f.P50, f.P75, f.P90, v => _revealed ? K(v) : Masked, tip, r.Household.RetireYear, null, 320);
        var legend = RetCharts.Legend(new (string, Brush, bool, bool)[]
        {
            ("Median", RetCharts.Blue, true, false), ("Middle 50%", RetCharts.Alpha(RetCharts.Blue, 0x70), false, false), ("Middle 80%", RetCharts.Alpha(RetCharts.Blue, 0x38), false, false),
        });
        return Sec(title, subtitle, chart, legend);
    }

    private Border RecCard(Recommendation rec, bool compact = false)
    {
        var g = new Grid { ColumnSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var num = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = rec.Priority <= 1 ? Fluent.Accent : Fluent.Selected, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = rec.Priority.ToString(Us), FontWeight = FontWeights.SemiBold, Foreground = rec.Priority <= 1 ? Fluent.OnAccent : Fluent.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        ToolTipService.SetToolTip(num, $"Priority {rec.Priority} (1 = do first)");
        g.Children.Add(num);
        var sp = new StackPanel { Spacing = 6 };
        var head = new WrapPanel { Gap = 8 };
        head.Children.Add(new TextBlock { Text = rec.Title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        if (rec.Category is { Length: > 0 } cat) head.Children.Add(Badge(char.ToUpperInvariant(cat[0]) + cat[1..]));
        if (rec.Deadline is { Length: > 0 } dl) head.Children.Add(Badge("⏰ " + (DateTime.TryParse(dl, Us, DateTimeStyles.None, out var dd) ? "By " + dd.ToString("MMM d, yyyy", Us) : dl), Fluent.Hex(0xFF1F1500), RetCharts.Warning));
        sp.Children.Add(head);
        sp.Children.Add(new TextBlock { Text = rec.Detail, FontSize = 14, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, MaxLines = compact ? 3 : 0, TextTrimming = TextTrimming.WordEllipsis });
        if (rec.Impact != 0)
            sp.Children.Add(new TextBlock { Text = $"Impact: {M(rec.Impact)} {rec.ImpactLabel}".TrimEnd(), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("OkBrush") });
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);
        var b = new Border { Child = g, Background = Res("DeskBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12) };
        return b;
    }

    // ================================================================ income & tax

    private void DrawIncome(PlanResult r)
    {
        var ys = r.Years;
        if (ys.Count > 0)
        {
            var years = ys.Select(y => y.Year).ToList();
            var ages = ys.Select(y => y.Ages.FirstOrDefault()).ToList();
            var series = new List<RetCharts.Series>
            {
                new("Work (wages + business)", RetCharts.Blue, ys.Select(y => y.Wages + y.Business).ToArray()),
                new("Social Security", RetCharts.Orange, ys.Select(y => y.SsPrimary + y.SsSpouse).ToArray()),
                new("Pensions & annuities", RetCharts.Aqua, ys.Select(y => y.Pensions).ToArray()),
                new("RMDs (after QCDs)", RetCharts.Yellow, ys.Select(y => Math.Max(0, y.Rmd - y.Qcd)).ToArray()),
                new("From taxable", RetCharts.Magenta, ys.Select(y => y.WdTaxable).ToArray()),
                new("From pre-tax", RetCharts.Green, ys.Select(y => y.WdPretax).ToArray()),
                new("From Roth", RetCharts.Violet, ys.Select(y => y.WdRoth).ToArray()),
                new("From HSA & cash", RetCharts.Red, ys.Select(y => y.WdHsa + y.WdCash).ToArray()),
            }.Where(s => s.Values.Any(v => v > 0.5)).ToList();
            var spendLine = ys.Select(y => y.Spending + y.Healthcare + y.Ltc + y.Debt).ToArray();
            var taxLine = ys.Select(y => y.Tax).ToArray();
            var conv = ys.Select(y => y.Conversion).ToArray();
            var lines = new List<RetCharts.LineSeries> { new("Spending + healthcare + debt", RetCharts.Ink, spendLine), new("Tax", RetCharts.Ink2, taxLine, true) };
            var chart = RetCharts.StackedBars(years, ages, series, lines, i => YearTip(ys[i], r.Household.People), M0, r.Household.RetireYear, "Retire", 340,
                RetCharts.Violet, conv.Any(v => v > 0.5) ? conv : null);
            var legendItems = series.Select(s => (s.Label, s.Brush, false, false)).ToList();
            legendItems.Add(("Spending + healthcare + debt", RetCharts.Ink, true, false));
            legendItems.Add(("Tax", RetCharts.Ink2, true, true));
            if (conv.Any(v => v > 0.5)) legendItems.Add(("Roth conversion (dashed outline, not spent)", RetCharts.Violet, true, true));
            _body.Children.Add(Sec("Where the money comes from, year by year", "Today's dollars. Bars are income and withdrawals; the lines are what you spend and the tax you pay. Hover a year for the details.",
                chart, RetCharts.Legend(legendItems)));
        }

        // Roth conversions.
        var roth = r.Roth;
        if (roth.Strategies.Count > 0 || roth.Plan.Count > 0)
        {
            var content = new StackPanel { Spacing = 12 };
            var rec = roth.Strategies.FirstOrDefault(s => s.Id == roth.Recommended);
            content.Children.Add(Tiles(
                Kpi("This year", roth.ThisYearAmount > 0 ? M(roth.ThisYearAmount) : "No conversion", roth.ThisYearAmount > 0 ? $"Tax on it about {M(roth.ThisYearTax)}" + (roth.ThisYearRate > 0 ? $" ({P(roth.ThisYearRate, "0.#")})" : "") : "Nothing to convert this year"),
                Kpi("Recommended", rec?.Name ?? roth.Recommended, roth.Applied != roth.Recommended ? $"Plan uses: {roth.Strategies.FirstOrDefault(s => s.Id == roth.Applied)?.Name ?? roth.Applied}" : "Applied in this plan", null, null, 330),
                Kpi("Window", roth.Window is { Length: > 0 } w ? w : "--", "Years with conversions in the plan")));
            if (roth.Strategies.Count > 0)
                content.Children.Add(Table(["Strategy", "Converted", "Lifetime tax", "IRMAA", "Heirs' tax", "Legacy", "vs none", "Success"],
                    roth.Strategies.Select(s => new TRow([s.Name, K(s.TotalConverted), K(s.LifetimeTax), K(s.LifetimeIrmaa), K(s.HeirsTax), Tot(s.Legacy), Dm(s.LegacyDelta), P(s.Success)],
                        s.Id == roth.Recommended, s.Id == roth.Recommended ? "Recommended: the most left after tax for heirs without costing more than 2 points of success" : null))));
            if (roth.Plan.Count > 0)
            {
                content.Children.Add(Cap("Conversion plan"));
                content.Children.Add(Table(["Year", "Age", "Convert", "Bracket", "IRMAA tier", "Tax on it", "Rate", "MAGI (nominal)"],
                    roth.Plan.Select(p => new TRow([p.Year.ToString(Us), p.Age.ToString(Us), M(p.Amount), P(p.Bracket), p.IrmaaTier == 0 ? "Standard" : "Tier " + p.IrmaaTier, M(p.Tax), p.Rate > 0 ? P(p.Rate, "0.#") : "--", M(p.Magi)],
                        false, "Rate: the tax the conversion adds ÷ the amount (its true marginal rate, incl. Social Security taxation and phase-outs)")), 1));
            }
            _body.Children.Add(Sec("Roth conversions", "Moving pre-tax money to Roth in low-tax years, before RMDs and Social Security push you into higher brackets.", content));
        }

        // Withdrawal order + gains room.
        if (r.Withdrawal.Count > 0)
            _body.Children.Add(Sec("Which account to spend from", "The order you draw accounts changes lifetime tax and what's left.",
                Table(["Order", "Success", "Lifetime tax", "Legacy", "vs first"],
                    r.Withdrawal.Select(s => new TRow([s.Name, P(s.Success), K(s.LifetimeTax), Tot(s.Legacy), Dm(s.LegacyDelta)], s.Id == r.WithdrawalRecommended,
                        s.Id == r.WithdrawalRecommended ? "Recommended" : null)))));

        // RMDs.
        if (r.Rmds.Count > 0)
        {
            var rm = r.Rmds;
            var chart = RetCharts.StackedBars(rm.Select(x => x.Year).ToList(), rm.Select(x => x.Age).ToList(),
                [new("Taken as income", RetCharts.Yellow, rm.Select(x => Math.Max(0, x.Amount - x.Qcd)).ToArray()), new("Given as QCD", RetCharts.Aqua, rm.Select(x => Math.Min(x.Qcd, x.Amount)).ToArray())],
                [], i => $"{rm[i].Year} · age {rm[i].Age}\nRMD {M(rm[i].Amount)}" + (rm[i].Qcd > 0 ? $"\nQCD {M(rm[i].Qcd)} (not income)" : ""), M0, null, "", 220);
            _body.Children.Add(Sec("Required minimum distributions", $"Starting at {rm[0].Age} in {rm[0].Year}; today's dollars. Qualified charitable distributions count toward them and stay out of income.",
                chart, RetCharts.Legend(("Taken as income", RetCharts.Yellow), ("Given as QCD", RetCharts.Aqua))));
        }

        // Smaller tax cards.
        var cards = new List<UIElement>();
        if (r.TaxLoss.Count > 0)
            cards.Add(Sec("Tax-loss harvesting", "Losses in taxable accounts worth realizing.",
                Table(["Holding", "Account", "Loss", "Value", "Tax value", "Wash sale"],
                    r.TaxLoss.Select(t => new TRow([t.Symbol, t.Account, M(t.Loss), M(t.Value), M(t.TaxValue), t.WashSaleRisk ? "⚠ risk" : "ok"], false, t.Note)), 1)));
        if (r.GainHarvest.Count > 0)
            cards.Add(Sec("0% capital-gains room", "Gains you could realize tax-free each year (resets your cost basis).",
                Table(["Year", "Room"], r.GainHarvest.Take(12).Select(g => new TRow([g.Year.ToString(Us), M(g.Room)])), 1)));
        var gv = r.Giving;
        if (gv.Annual > 0 || gv.Note.Length > 0)
            cards.Add(Sec("Giving", gv.Note,
                Tiles(Kpi("Giving a year", M(gv.Annual), gv.QcdFromYear is { } q ? $"QCDs from {q}" : null, null, null, 200),
                    Kpi("QCD tax saved", M(gv.QcdTaxSaved), "a year once QCDs start", null, null, 200),
                    Kpi("Bunching", gv.BunchingTaxSaved > 0 ? M(gv.BunchingTaxSaved) : "--", gv.BunchYears > 0 ? $"saved by giving {gv.BunchYears} years at once (donor-advised fund)" : $"Standard deduction {M(gv.StandardDeduction)} vs itemized {M(gv.Itemized)}", null, null, 240))));
        foreach (var bp in r.BusinessPlans)
            cards.Add(Sec(bp.Name, bp.Notes, Tiles(Kpi("Up to", M(bp.MaxContribution) + " / yr", null, null, null, 220), Kpi("Tax saved", M(bp.TaxSaved) + " / yr", null, null, null, 220))));
        if (r.Hsa.Note.Length > 0 || r.Hsa.Eligible)
            cards.Add(Sec("Health savings account", r.Hsa.Note,
                Tiles(Kpi("Eligible", r.Hsa.Eligible ? "Yes" : "No", null, null, null, 160), Kpi("Limit", M(r.Hsa.Limit), null, null, null, 180), Kpi("Contributing", M(r.Hsa.Contributing), null, null, null, 180))));
        foreach (var c in cards) _body.Children.Add(c);
    }

    private static string M0(double v) => K(v);

    private string YearTip(YearOut y, List<PersonInfo> people)
    {
        var lines = new List<string>();
        var ages = string.Join(" / ", y.Ages.Select((a, i) => i < y.Alive.Length && !y.Alive[i] ? "—" : a.ToString(Us)));
        lines.Add($"{y.Year} · age {ages}");
        void Add(string label, double v) { if (Math.Abs(v) >= 0.5) lines.Add($"{label} {M(v)}"); }
        Add("Wages", y.Wages); Add("Business", y.Business);
        Add($"Social Security ({people.ElementAtOrDefault(0)?.Name ?? "you"})", y.SsPrimary);
        Add($"Social Security ({people.ElementAtOrDefault(1)?.Name ?? "spouse"})", y.SsSpouse);
        Add("Pensions", y.Pensions);
        if (y.Rmd > 0.5) lines.Add($"RMD {M(y.Rmd)}" + (y.Qcd > 0.5 ? $" (QCD {M(y.Qcd)})" : ""));
        Add("From taxable", y.WdTaxable); Add("From pre-tax", y.WdPretax); Add("From Roth", y.WdRoth); Add("From HSA", y.WdHsa); Add("From cash", y.WdCash);
        if (y.Conversion > 0.5) lines.Add($"Roth conversion {M(y.Conversion)}");
        lines.Add($"Spending {M(y.Spending)} (essential {K(y.Essential)}, discretionary {K(y.Discretionary)}" + (y.Goals > 0.5 ? $", goals {K(y.Goals)}" : "") + ")");
        Add("Healthcare", y.Healthcare); Add("  of which IRMAA", y.Irmaa); Add("Long-term care", y.Ltc); Add("Debt payments", y.Debt);
        lines.Add($"Tax {M(y.Tax)} (federal {K(y.FederalTax)}, state {K(y.StateTax)}" + (y.PayrollTax > 0.5 ? $", payroll {K(y.PayrollTax)}" : "") + ")");
        lines.Add($"Bracket {P(y.Bracket)} · IRMAA {(y.IrmaaTier == 0 ? "standard" : "tier " + y.IrmaaTier)} · stocks {Pct(y.StockPct, "0")}");
        if (y.Shortfall > 0.5) lines.Add($"⚠ Shortfall {M(y.Shortfall)}");
        lines.Add($"Balance at year end {TotFull(y.EndTotal)}");
        return string.Join("\n", lines);
    }

    // ================================================================ Social Security

    private void DrawSsLegacy(PlanResult r)
    {
        var ss = r.SocialSecurity;
        var people = r.Household.People;
        var n0 = people.ElementAtOrDefault(0)?.Name ?? "You";
        var n1 = people.ElementAtOrDefault(1)?.Name ?? "Spouse";
        var married = r.Household.Married && people.Count > 1;

        var tiles = new List<UIElement?>();
        foreach (var p in people)
            tiles.Add(Kpi(p.Name, $"{M(p.Pia)}/mo", $"at full retirement age {Age(p.FraAge)}" + (p.PiaEstimated ? " (estimated from earnings)" : " (from your statement)") + $" · claiming at {Age(p.ClaimAge)}"));
        tiles.Add(Kpi("Best claiming ages", married ? $"{Age(ss.BestPrimary)} / {Age(ss.BestSpouse)}" : Age(ss.BestPrimary),
            ss.BestGain > 0 ? $"{K(ss.BestGain)} more after tax than {(married ? $"{Age(ss.CurrentPrimary)} / {Age(ss.CurrentSpouse)}" : Age(ss.CurrentPrimary))}" : "Your current choice is already the best",
            "Ranked by what's left after taxes at the end of the plan (today's dollars)."));
        _body.Children.Add(Tiles(tiles.ToArray()));

        if (ss.Grid.Count > 0)
        {
            var pAges = ss.Grid.Select(g => g.PrimaryAge).Distinct().OrderBy(a => a).ToList();
            var sAges = ss.Grid.Select(g => g.SpouseAge).Distinct().OrderBy(a => a).ToList();
            var maxAbs = ss.Grid.Max(g => Math.Abs(g.LegacyDelta));
            var grid = new Grid { ColumnSpacing = 3, RowSpacing = 3 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(married ? 74 : 0) });
            foreach (var _ in pAges) grid.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 56 });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < pAges.Count; c++)
            {
                var t = new TextBlock { Text = Age(pAges[c]), FontSize = 12, Foreground = Res("MutedText"), HorizontalAlignment = HorizontalAlignment.Center };
                Grid.SetColumn(t, c + 1);
                grid.Children.Add(t);
            }
            for (var rr = 0; rr < sAges.Count; rr++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
                if (married)
                {
                    var t = new TextBlock { Text = Age(sAges[rr]), FontSize = 12, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0) };
                    Grid.SetRow(t, rr + 1);
                    grid.Children.Add(t);
                }
                for (var c = 0; c < pAges.Count; c++)
                {
                    var o = ss.Grid.FirstOrDefault(g => g.PrimaryAge == pAges[c] && g.SpouseAge == sAges[rr]);
                    if (o is null) continue;
                    var isCur = Math.Abs(o.PrimaryAge - ss.CurrentPrimary) < 0.01 && (!married || Math.Abs(o.SpouseAge - ss.CurrentSpouse) < 0.01);
                    var isBest = Math.Abs(o.PrimaryAge - ss.BestPrimary) < 0.01 && (!married || Math.Abs(o.SpouseAge - ss.BestSpouse) < 0.01);
                    var cell = new Border
                    {
                        Background = RetCharts.Diverging(o.LegacyDelta, maxAbs), CornerRadius = new CornerRadius(4),
                        BorderBrush = isBest ? RetCharts.Ink : isCur ? RetCharts.Ink2 : null, BorderThickness = new Thickness(isBest || isCur ? 2 : 0),
                        Child = new TextBlock
                        {
                            Text = isCur ? "Now" : isBest ? "★ " + Dm(o.LegacyDelta) : Dm(o.LegacyDelta), FontSize = 11, Foreground = RetCharts.Ink,
                            FontWeight = isBest || isCur ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    var who = married ? $"{n0} at {Age(o.PrimaryAge)}, {n1} at {Age(o.SpouseAge)}" : $"Claim at {Age(o.PrimaryAge)}";
                    ToolTipService.SetToolTip(cell, $"{who}{(isBest ? " (best)" : isCur ? " (your plan)" : "")}\nLifetime benefits {M(o.LifetimeBenefits)}\nLifetime tax {M(o.LifetimeTax)}\nAfter-tax legacy {TotFull(o.Legacy)}\nvs your plan {Dm(o.LegacyDelta)}");
                    Grid.SetRow(cell, rr + 1);
                    Grid.SetColumn(cell, c + 1);
                    grid.Children.Add(cell);
                }
            }
            var axis = new StackPanel { Spacing = 6 };
            axis.Children.Add(Muted(married ? $"Columns: {n0} claims at · rows: {n1} claims at. Each cell is the after-tax legacy compared with your plan ('Now'); ★ is the best pair." : "Each cell is the after-tax legacy compared with your plan ('Now'); ★ is the best age.", 12));
            axis.Children.Add(grid);
            axis.Children.Add(RetCharts.Legend(("Better than your plan", RetCharts.Diverging(maxAbs, maxAbs)), ("About the same", RetCharts.Diverging(0, maxAbs)), ("Worse", RetCharts.Diverging(-maxAbs, maxAbs))));
            _body.Children.Add(Sec("Claiming ages compared", "Today's dollars, accounting for taxes, drawdown and survivor benefits at your life expectancy.", axis));
        }

        if (ss.Curves.Count > 0)
        {
            var palette = new[] { RetCharts.Blue, RetCharts.Orange, RetCharts.Aqua, RetCharts.Yellow };
            var curves = ss.Curves.OrderBy(c => c.ClaimAge).ToList();
            var lines = curves.Select((c, i) => ($"{c.Label}", (Brush)palette[i % palette.Length], c.Ages.Select(a => (double)a).ToArray(), c.Cumulative, false)).ToList();
            var chart = RetCharts.Lines(lines, K, a => Age(a), age =>
                $"Age {Age(age)}\n" + string.Join("\n", curves.Select(c =>
                {
                    var idx = Array.IndexOf(c.Ages, (int)Math.Round(age));
                    return $"Claim at {c.Label}: {(idx >= 0 && idx < c.Cumulative.Length ? M(c.Cumulative[idx]) : "--")}";
                })), null, 280);
            var notes = new List<string>();
            for (var i = 0; i < curves.Count; i++)
                for (var j = i + 1; j < curves.Count; j++)
                    if (BreakEven(curves[i], curves[j]) is { } be) notes.Add($"Claiming at {curves[j].Label} catches up with {curves[i].Label} at age {be}.");
            var legend = RetCharts.Legend(curves.Select((c, i) => ($"Claim at {c.Label} · {M(c.Monthly)}/mo", (Brush)palette[i % palette.Length], true, false)));
            _body.Children.Add(Sec($"Break-even: {n0}'s cumulative benefits", "Total benefits received by each age (today's dollars) for claiming early, at full retirement age, or at 70.",
                chart, legend, Bullets(notes)));
        }
        if (ss.Notes.Count > 0) _body.Children.Add(Sec("Notes", null, Bullets(ss.Notes)));
    }

    private static int? BreakEven(SsCurve early, SsCurve late)
    {
        var e = early.Ages.Zip(early.Cumulative).ToDictionary(x => x.First, x => x.Second);
        for (var i = 0; i < late.Ages.Length && i < late.Cumulative.Length; i++)
            if (late.Cumulative[i] > 0 && e.TryGetValue(late.Ages[i], out var ev) && late.Cumulative[i] >= ev) return late.Ages[i];
        return null;
    }

    // ================================================================ investments

    private void DrawInvest(PlanResult r)
    {
        var a = r.Allocation;
        var classes = new (string Label, Func<double> Get, SolidColorBrush Brush)[] { ("US stocks", () => a.Us, RetCharts.Blue), ("International", () => a.Intl, RetCharts.Orange), ("Bonds", () => a.Bonds, RetCharts.Aqua), ("Cash", () => a.Cash, RetCharts.Yellow) };
        var allocContent = new StackPanel { Spacing = 10 };
        allocContent.Children.Add(Cap("All accounts"));
        allocContent.Children.Add(RetCharts.ShareBar(classes.Select(c => (c.Label, c.Get(), (Brush)c.Brush, $"{c.Label}: {Pct(c.Get())}")), 22));
        allocContent.Children.Add(RetCharts.Legend(classes.Select(c => ($"{c.Label} {Pct(c.Get())}", (Brush)c.Brush, false, false))));
        foreach (var t in a.ByType)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = TaxTypes.Label(t.Type), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var bar = RetCharts.ShareBar([("US", t.Us, RetCharts.Blue, $"US stocks {Pct(t.Us)}"), ("Intl", t.Intl, RetCharts.Orange, $"International {Pct(t.Intl)}"), ("Bonds", t.Bonds, RetCharts.Aqua, $"Bonds {Pct(t.Bonds)}"), ("Cash", t.Cash, RetCharts.Yellow, $"Cash {Pct(t.Cash)}")], 14);
            Grid.SetColumn(bar, 1);
            g.Children.Add(bar);
            allocContent.Children.Add(g);
        }
        if (a.Note.Length > 0) allocContent.Children.Add(Muted(a.Note, 13));
        // The same lines as Stocks > Insights > Concerns (one shared three-way target, cash = the bucket).
        if (a.TargetLine.Length > 0) allocContent.Children.Add(new TextBlock { Text = a.CurrentLine + " (household) · " + a.TargetLine, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });

        // Glide path vs projected.
        if (a.Glide.Count > 1)
        {
            var lines = new List<(string, Brush, double[], double[], bool)>
            {
                ("Target", RetCharts.Blue, a.Glide.Select(gp => (double)gp.Age).ToArray(), a.Glide.Select(gp => gp.StockPct).ToArray(), false),
            };
            var proj = r.Years.Where(y => y.Ages.Length > 0 && y.StockPct > 0).ToList();
            if (proj.Count > 1) lines.Add(("Projected", RetCharts.Orange, proj.Select(y => (double)y.Ages[0]).ToArray(), proj.Select(y => y.StockPct).ToArray(), true));
            var chart = RetCharts.Lines(lines, v => v.ToString("0", Us) + "%", v => Age(v), age =>
            {
                var gp = a.Glide.OrderBy(x => Math.Abs(x.Age - age)).First();
                var py = proj.FirstOrDefault(y => y.Ages[0] == (int)Math.Round(age));
                return $"Age {Age(age)}\nTarget stocks ~{Pct(gp.StockPct, "0")} (at {gp.Age})" + (py is not null ? $"\nProjected {Pct(py.StockPct, "0")}" : "");
            }, 100, 220);
            allocContent.Children.Add(Cap("Stock share by age"));
            allocContent.Children.Add(chart);
            allocContent.Children.Add(RetCharts.Legend(new (string, Brush, bool, bool)[] { ("Glide path target", RetCharts.Blue, true, false), ("Projected mix", RetCharts.Orange, true, true) }));
        }
        _body.Children.Add(Sec("Allocation and glide path", "Your mix today across every linked account, and how the stock share should step down through retirement.", allocContent));

        // Asset location.
        if (r.Location.Moves.Count > 0)
            _body.Children.Add(Sec("Asset location", r.Location.AnnualSavings > 0 ? $"Putting each asset in the right kind of account saves about {M(r.Location.AnnualSavings)} a year in tax." : null, Bullets(r.Location.Moves, 14)));

        // Balances by account type (wealth: masked axis).
        var ys = r.Years;
        if (ys.Count > 0)
        {
            var series = new List<RetCharts.Series>
            {
                new("Pre-tax", RetCharts.Blue, ys.Select(y => y.EndPretax).ToArray()),
                new("Roth", RetCharts.Orange, ys.Select(y => y.EndRoth).ToArray()),
                new("Taxable", RetCharts.Aqua, ys.Select(y => y.EndTaxable).ToArray()),
                new("HSA", RetCharts.Yellow, ys.Select(y => y.EndHsa).ToArray()),
                new("Cash", RetCharts.Magenta, ys.Select(y => y.EndCash).ToArray()),
            }.Where(s => s.Values.Any(v => v > 0.5)).ToList();
            var chart = RetCharts.StackedBars(ys.Select(y => y.Year).ToList(), ys.Select(y => y.Ages.FirstOrDefault()).ToList(), series, [],
                i => $"{ys[i].Year} · age {ys[i].Ages.FirstOrDefault()}\nPre-tax {TotFull(ys[i].EndPretax)}\nRoth {TotFull(ys[i].EndRoth)}\nTaxable {TotFull(ys[i].EndTaxable)}\nHSA {TotFull(ys[i].EndHsa)}\nCash {TotFull(ys[i].EndCash)}\nTotal {TotFull(ys[i].EndTotal)}",
                v => _revealed ? K(v) : Masked, r.Household.RetireYear, "Retire", 280);
            _body.Children.Add(Sec("Balances by tax type (base case)", "Year-end balances in today's dollars with median returns. Watch pre-tax shrink as conversions and RMDs move it.",
                chart, RetCharts.Legend(series.Select(s => (s.Label, s.Brush, false, false)))));
        }

        // Cash bucket / CD ladder.
        var b = r.Bucket;
        if (b.Ladder.Count > 0 || b.Years > 0)
        {
            var content = new StackPanel { Spacing = 10 };
            content.Children.Add(Tiles(
                Kpi("Bucket target", $"{b.Years:0.#} years", $"{M(b.Target)} of essential gap"),
                Kpi("Cash and CDs now", M(b.CashNow), $"covers {b.CoveredYears:0.#} years"),
                Kpi("Success with bucket", P(b.SuccessWith), $"without: {P(b.SuccessWithout)}")));
            if (b.Ladder.Count > 0)
            {
                var ld = b.Ladder;
                var chart = RetCharts.StackedBars(ld.Select(x => x.Year).ToList(), null,
                    [new("Guaranteed income", RetCharts.Aqua, ld.Select(x => x.Guaranteed).ToArray()), new("From cash / CDs", RetCharts.Blue, ld.Select(x => x.Covered).ToArray()), new("From the portfolio", RetCharts.Track, ld.Select(x => Math.Max(0, x.Gap - x.Covered)).ToArray())],
                    [], i => $"{ld[i].Year}\nEssential need {M(ld[i].Need)}\nGuaranteed {M(ld[i].Guaranteed)}\nGap {M(ld[i].Gap)}\nCovered by cash {M(ld[i].Covered)}\nSource: {ld[i].Source}", M0, null, "", 220);
                content.Children.Add(chart);
                content.Children.Add(RetCharts.Legend(("Guaranteed income", RetCharts.Aqua), ("From cash / CDs", RetCharts.Blue), ("From the portfolio", RetCharts.Track)));
            }
            if (b.Maturities.Count > 0)
                content.Children.Add(Table(["CD / bond", "Matures", "Value"], b.Maturities.Select(m => new TRow([m.Name, Date(m.Date), M(m.Value)])), 2));
            if (b.RefillRule.Length > 0) content.Children.Add(Muted(b.RefillRule, 13));
            _body.Children.Add(Sec("Cash bucket and CD ladder", "Years of essential spending held safe, so a bad market never forces you to sell stocks low.", content));
        }
    }

    // ================================================================ protection

    private void DrawProtect(PlanResult r)
    {
        if (r.Stress.Count > 0)
        {
            var w = new WrapPanel { Gap = 12 };
            foreach (var s in r.Stress) w.Children.Add(StressCard(s));
            _body.Children.Add(Sec("Stress tests", "Your plan replayed through bad histories and hard events.", w));
        }

        var ro = r.Rolling;
        if (ro is { Periods: > 0 })
        {
            var content = new StackPanel { Spacing = 10 };
            content.Children.Add(Tiles(
                Kpi("Historical periods that last", $"{ro.Survived} of {ro.Periods}", ro.FirstStart > 0 ? $"retirements starting {ro.FirstStart}–{ro.LastStart}" : null),
                Kpi("Success", P(ro.SuccessRate), ro.HistoryYears > 0 ? $"{ro.HistoryYears} years of actual history in each period" : null, null, MiniBar("", ro.SuccessRate, 1, RetCharts.StatusFor(ro.SuccessRate), ""))));
            if (ro.Worst.Count > 0)
                content.Children.Add(Table(["Starting in", "Outcome", "End wealth"],
                    ro.Worst.Select(x => new TRow([x.StartYear.ToString(Us), x.Survives ? "✓ Money lasts" : x.RuinAge is { } a ? $"⚠ Runs out at age {a}" : "⚠ Runs short", Tot(x.EndWealth)])), 1.2));
            if (ro.Note.Length > 0) content.Children.Add(Muted(ro.Note, 12));
            _body.Children.Add(Sec("Every historical retirement period", "Your plan replayed from each actual starting year in history (no reshuffling), as a check on the simulations. The worst starting years are listed.", content));
        }

        var g = r.Guardrails;
        if (g.Rule.Length > 0 || g.FixedSuccess > 0)
        {
            var bars = new StackPanel { Spacing = 4 };
            bars.Children.Add(MiniBar("Fixed", g.FixedSuccess, 1, RetCharts.Ink2, P(g.FixedSuccess)));
            bars.Children.Add(MiniBar("Guardrails", g.GuardrailsSuccess, 1, RetCharts.Blue, P(g.GuardrailsSuccess)));
            _body.Children.Add(Sec("Spending guardrails vs fixed spending", g.Rule,
                bars,
                Tiles(Kpi("Success", $"{P(g.FixedSuccess)} → {P(g.GuardrailsSuccess)}", Pts(g.GuardrailsSuccess - g.FixedSuccess) + " with guardrails"),
                    Kpi("Median spending", K(g.MedianSpendingGuardrails), $"fixed plan: {K(g.MedianSpendingFixed)}"),
                    Kpi("Worst cut (bad 10%)", Pct(g.WorstCutPct, "0"), "deepest discretionary cut in the worst 10% of futures"))));
        }

        var ins = r.Insurance;
        var insContent = new StackPanel { Spacing = 10 };
        insContent.Children.Add(Tiles(
            Kpi("Life insurance need", ins.LifeNeed > 0 ? M(ins.LifeNeed) : "None", $"have {M(ins.LifeHave)}"),
            Kpi("Nursing home", M(ins.LtcAnnualCost) + " / yr", $"3 years ≈ {M(ins.LtcThreeYearCost)}"),
            Kpi("Success with 3 years of care", P(ins.LtcSuccess), ins.SelfInsureLtc ? "You can self-insure" : "Consider LTC coverage")));
        if (ins.Survivor.Count > 0)
        {
            var w = new WrapPanel { Gap = 12 };
            foreach (var s in ins.Survivor) w.Children.Add(StressCard(s));
            insContent.Children.Add(Cap("If one of you dies early"));
            insContent.Children.Add(w);
        }
        insContent.Children.Add(Bullets(ins.Notes));
        if (ins.LtcSource.Length > 0) insContent.Children.Add(Muted("Source: " + ins.LtcSource, 12));
        _body.Children.Add(Sec("Insurance and long-term care", null, insContent));

        if (r.Medicare.Count > 0)
            _body.Children.Add(Sec("Medicare dates", "Enroll in the Initial Enrollment Period to avoid lifelong penalties.",
                Table(["Person", "Turns 65", "Enroll from", "Enroll by", "Stop HSA"],
                    r.Medicare.Select(m => new TRow([m.Person, Date(m.Turns65), Date(m.IepStart), Date(m.IepEnd), m.HsaStop.Length > 0 ? Date(m.HsaStop) : "--"], false, m.Note)), 1.4),
                Bullets(r.Medicare.Select(m => m.Note).Distinct().Take(2))));

        var e = r.Estate;
        var est = new StackPanel { Spacing = 10 };
        est.Children.Add(Tiles(
            Kpi("Estate", Tot(e.Estate), e.BelowExemption ? $"below the {K(e.Exemption)} federal exemption" : $"above the {K(e.Exemption)} exemption"),
            Kpi("Roth share", P(e.RothShare), "of what heirs inherit from retirement accounts (tax-free to them)"),
            Kpi("Heirs' tax on IRAs", M(e.InheritedIraTax), "10-year rule on inherited pre-tax money"),
            Kpi("Step-up gains", M(e.StepUpGains), "taxable gains that vanish at death")));
        if (e.Checklist.Count > 0)
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var c in e.Checklist)
            {
                var row = new Grid { ColumnSpacing = 10 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.Children.Add(new TextBlock { Text = c.Done ? "✓" : "○", FontSize = 16, Foreground = c.Done ? Res("OkBrush") : Res("MutedText"), Width = 18 });
                var t = Line(c.Item + (c.Done ? " · done" : ""), c.Note, null, 14);
                Grid.SetColumn(t, 1);
                row.Children.Add(t);
                list.Children.Add(row);
            }
            est.Children.Add(Cap("Checklist"));
            est.Children.Add(list);
            est.Children.Add(Actions(SQuiet("Update in the profile (Estate)", () => { _open.Add("Estate"); Go("profile"); }, "")));
        }
        est.Children.Add(Bullets(e.Notes));
        _body.Children.Add(Sec("Estate", "Documents, beneficiaries and titling.", est));
    }

    private Border StressCard(StressOut s)
    {
        var sp = new StackPanel { Spacing = 4 };
        sp.Children.Add(new TextBlock { Text = s.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Big(P(s.Success), 24));
        if (s.SuccessDelta is { } d) row.Children.Add(new TextBlock { Text = Pts(d), FontSize = 13, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(row);
        sp.Children.Add(MiniBar("Success", s.Success, 1, RetCharts.StatusFor(s.Success), ""));
        sp.Children.Add(new TextBlock
        {
            Text = s.Survives ? "✓ Money lasts" : s.RuinAge is { } ra ? $"⚠ Runs out at age {ra}" : "⚠ Doesn't hold up", FontSize = 13,
            Foreground = Res(s.Survives ? "OkBrush" : "WarnBrush"),
        });
        sp.Children.Add(Muted(s.Description, 12));
        sp.Children.Add(Muted($"End wealth {Tot(s.EndWealth)}", 12));
        return new Border
        {
            Child = sp, Width = 250, Background = Res("DeskBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12),
        };
    }

    // ================================================================ action plan

    private void DrawPlan(PlanResult r)
    {
        var recs = r.Recommendations.OrderBy(x => x.Priority).ToList();
        if (recs.Count > 0)
        {
            var sp = new StackPanel { Spacing = 10 };
            foreach (var rec in recs) sp.Children.Add(RecCard(rec));
            _body.Children.Add(Sec("Recommendations", $"{recs.Count} moves, most important first. Impacts are line items (a year of tax saved, spending changed), not totals; they don't add up.", sp));
        }
        if (r.Actions.Count > 0)
        {
            var months = r.Actions.Select(a => (a, d: DateTime.TryParse(a.Date, Us, DateTimeStyles.None, out var d) ? d : DateTime.MaxValue))
                .OrderBy(x => x.d).GroupBy(x => x.d == DateTime.MaxValue ? "Anytime" : x.d.ToString("MMMM yyyy", Us));
            var w = new WrapPanel { Gap = 12 };
            foreach (var m in months)
            {
                var sp = new StackPanel { Spacing = 8 };
                sp.Children.Add(new TextBlock { Text = m.Key, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Fluent.Accent });
                foreach (var (a, d) in m)
                {
                    var item = new Grid { ColumnSpacing = 10 };
                    item.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
                    item.ColumnDefinitions.Add(new ColumnDefinition());
                    var day = new StackPanel();
                    if (d != DateTime.MaxValue)
                    {
                        day.Children.Add(new TextBlock { Text = d.ToString("ddd", Us).ToUpperInvariant(), FontSize = 10, Foreground = Res("MutedText"), HorizontalAlignment = HorizontalAlignment.Center });
                        day.Children.Add(new TextBlock { Text = d.Day.ToString(Us), FontSize = 20, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
                    }
                    item.Children.Add(day);
                    var text = new StackPanel { Spacing = 3 };
                    text.Children.Add(new TextBlock { Text = a.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                    if (a.Detail.Length > 0) text.Children.Add(Muted(a.Detail, 12));
                    var tags = new WrapPanel { Gap = 6 };
                    if (a.Category.Length > 0) tags.Children.Add(Badge(a.Category));
                    if (tags.Children.Count > 0) text.Children.Add(tags);
                    Grid.SetColumn(text, 1);
                    item.Children.Add(text);
                    sp.Children.Add(item);
                }
                w.Children.Add(new Border
                {
                    Child = sp, Width = 330, Background = Res("DeskBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12),
                });
            }
            _body.Children.Add(Sec("Next 12 months", "Dated steps from the recommendations: deadlines, enrollment windows and yearly reviews.", w));
        }
        if (recs.Count == 0 && r.Actions.Count == 0) _body.Children.Add(Muted("No recommendations yet."));
    }

    // ================================================================ report

    private DateTime _reportAskedAt = DateTime.MinValue;

    private void DrawReport()
    {
        var rep = Report;
        var status = ReportStatus;
        var content = new StackPanel { Spacing = 12 };
        var write = SPrimary(status == "ready" ? "Write a fresh report" : "Write the report", WriteReportAsync, "");
        write.IsEnabled = status != "writing" && _r is not null;
        content.Children.Add(Actions(write));
        switch (status)
        {
            case "writing":
                content.Children.Add(Row(new ProgressRing { IsActive = true, Width = 22, Height = 22 }, Body("SideCar is writing your advisor report from the plan. This takes a minute or two; it appears here when it's done.")));
                if (Str(rep, "markdown") is { Length: > 0 } old) { content.Children.Add(Muted("The last report, until the new one is ready:", 12)); content.Children.Add(Paper(old)); }
                break;
            case "ready":
                if (When(rep, "at") is { } at) content.Children.Add(Muted("Written " + at.ToString("MMM d, yyyy h:mm tt", Us) + (When(_data, "computedAt") is { } c && c > at.AddMinutes(1) ? " · the plan has changed since; write a fresh one to catch up" : ""), 12));
                content.Children.Add(Paper(Str(rep, "markdown") ?? ""));
                break;
            case "error":
                content.Children.Add(new TextBlock { Text = "The report couldn't be written: " + (Str(rep, "error") ?? "unknown error"), Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap });
                break;
            default:
                content.Children.Add(Body("No report yet. SideCar can write a plain-English advisor report from this plan: where you stand, the biggest levers, taxes, Social Security, risks and a to-do list. Wealth totals are never stated in it."));
                break;
        }
        _body.Children.Add(Sec("Advisor report", null, content));
    }

    private static Border Paper(string markdown) => new()
    {
        Child = IdeasList.Markdown(markdown), Background = Res("DeskBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8), Padding = new Thickness(24, 18, 24, 18), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Left,
    };

    private async Task WriteReportAsync()
    {
        try
        {
            var (status, body) = await _desk.Client.PostOnceAsync("/api/retirement/report", new JsonObject(), TimeSpan.FromSeconds(30));
            if (status is >= 200 and < 300)
            {
                _reportLocal = "writing";
                _reportAskedAt = DateTime.Now;
                _pollUntil = DateTime.Now.AddMinutes(10);
                _desk.Say("Writing a fresh retirement report…");
                Draw();
                if (!_poll.IsEnabled) _poll.Start();
            }
            else _desk.Say("Report: " + (Str(body, "error") ?? (status == 404 ? "the kiosk doesn't support this yet (it needs an update)" : $"the kiosk refused it (HTTP {status})")), error: true);
        }
        catch (KioskOfflineException) { _desk.Say("Kiosk out of reach: the report can only be written while it's connected.", error: true); }
        catch (TimeoutException ex) { _desk.Say("Report: " + ex.Message, error: true); }
        catch (UnauthorizedAccessException ex) { _desk.Say(ex.Message, error: true); }
    }

    private async Task RecomputeAsync()
    {
        try
        {
            var (status, body) = await _desk.Client.PostOnceAsync("/api/retirement/recompute", new JsonObject(), TimeSpan.FromSeconds(30));
            if (status is >= 200 and < 300)
            {
                _pollUntil = DateTime.Now.AddMinutes(2);
                _desk.Say("Recomputing the retirement plan…");
                await RefreshAsync();
                if (!_poll.IsEnabled) _poll.Start();
            }
            else _desk.Say("Recompute: " + (Str(body, "error") ?? $"the kiosk refused it (HTTP {status})"), error: true);
        }
        catch (KioskOfflineException) { _desk.Say("Kiosk out of reach: recompute needs the kiosk.", error: true); }
        catch (TimeoutException ex) { _desk.Say("Recompute: " + ex.Message, error: true); }
        catch (UnauthorizedAccessException ex) { _desk.Say(ex.Message, error: true); }
    }

    // ================================================================ assumptions

    private void DrawAssumptions(PlanResult r)
    {
        var a = r.Assumptions;
        _body.Children.Add(Tiles(
            Kpi("Inflation", P(a.Inflation, "0.0#")), Kpi("Healthcare inflation", P(a.HealthcareInflation, "0.0#")),
            Kpi("Return adjustment", a.ReturnAdjust == 0 ? "None" : Pts(a.ReturnAdjust)), Kpi("Heirs' tax rate", P(a.HeirsTaxRate)),
            Kpi("Tax tables", a.TablesYear > 0 ? a.TablesYear.ToString(Us) : "--", "later years indexed to inflation"),
            Kpi("Simulation", $"{r.Headline.Paths:N0} futures", $"headline model: {r.Headline.Model}")));
        if (a.Classes.Count > 0)
            _body.Children.Add(Sec("Capital-market assumptions", "Expected return and volatility per asset class (a year, nominal).",
                Table(["Asset class", "Expected return", "Volatility"], a.Classes.Select(c => new TRow([c.Name, P(c.Mean, "0.0#"), P(c.Vol, "0.0#")])))));
        if (a.Notes.Count > 0) _body.Children.Add(Sec("Notes", null, Bullets(a.Notes)));
        if (a.Sources.Count > 0)
        {
            var w = new StackPanel { Spacing = 4 };
            foreach (var s in a.Sources) w.Children.Add(Ui.Link(s.Name.Length > 0 ? $"{s.Name}: {s.Url}" : s.Url, s.Url));
            _body.Children.Add(Sec("Sources", "Where the tax, Medicare, RMD, Colorado, care-cost and market figures come from.", w));
        }
    }

    // ================================================================ what-if

    private readonly DispatcherTimer _whatIfTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private double? _wRetire, _wSs, _wSpouseSs;
    private double _wSpend, _wReturn, _wConvert;
    private ScenarioResult? _wResult;
    private string? _wError;
    private bool _wRunning;
    private int _wSeq;
    private StackPanel? _wOut;

    private PersonInfo? P0 => _r?.Household.People.ElementAtOrDefault(0);
    private PersonInfo? P1 => _r?.Household.Married == true ? _r.Household.People.ElementAtOrDefault(1) : null;

    private void DrawWhatIf(PlanResult r)
    {
        _wRetire ??= P0?.RetireAge ?? 65;
        _wSs ??= P0?.ClaimAge ?? 67;
        _wSpouseSs ??= P1?.ClaimAge ?? 67;

        var sliders = new StackPanel { Spacing = 6, Width = 380 };
        sliders.Children.Add(WSlider($"{P0?.Name ?? "You"} retire at", 50, 75, 0.5, _wRetire.Value, v => Age(v), v => _wRetire = v));
        sliders.Children.Add(WSlider("Spend more / less a year", -60000, 60000, 1000, _wSpend, v => v == 0 ? "No change" : Dm(v), v => _wSpend = v));
        sliders.Children.Add(WSlider($"{P0?.Name ?? "You"} claim Social Security at", 62, 70, 1, _wSs.Value, v => Age(v), v => _wSs = v));
        if (P1 is not null) sliders.Children.Add(WSlider($"{P1.Name} claims at", 62, 70, 1, _wSpouseSs.Value, v => Age(v), v => _wSpouseSs = v));
        sliders.Children.Add(WSlider("Market returns", -3, 3, 0.25, _wReturn, v => v == 0 ? "As assumed" : (v > 0 ? "+" : "−") + Math.Abs(v).ToString("0.##", Us) + " pts a year", v => _wReturn = v));
        sliders.Children.Add(WSlider("Roth conversion this year", 0, 300000, 5000, _wConvert, v => v == 0 ? "None" : M(v), v => _wConvert = v));
        sliders.Children.Add(Actions(SSecondary("Reset", () =>
        {
            _wRetire = P0?.RetireAge ?? 65; _wSs = P0?.ClaimAge ?? 67; _wSpouseSs = P1?.ClaimAge ?? 67; _wSpend = 0; _wReturn = 0; _wConvert = 0;
            ResetLifeWhatIfs();
            _wResult = null; _wError = null; _wSeq++;
            Draw();
            return Task.CompletedTask;
        }, "")));
        if (P1 is not null) sliders.Children.Add(Muted($"Moving the retirement age moves {P1.Name}'s by the same amount.", 12));
        sliders.Children.Add(LifeWhatIfs());

        _wOut = new StackPanel { Spacing = 12 };
        DrawWhatIfResult();
        var g = new Grid { ColumnSpacing = 24 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(sliders);
        Grid.SetColumn(_wOut, 1);
        g.Children.Add(_wOut);
        _body.Children.Add(Sec("What if…", "Move a slider: the kiosk reruns the whole plan in about a second (only while it's connected). Nothing is saved; change the profile to make it stick.", g));
    }

    private Slider WSlider(string label, double min, double max, double step, double value, Func<double, string> fmt, Action<double> set)
    {
        var header = new TextBlock { FontSize = 13 };
        void Head(double v) { header.Inlines.Clear(); header.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label + ": " }); header.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = fmt(v), FontWeight = FontWeights.SemiBold }); }
        Head(value);
        var s = new Slider { Header = header, Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step, LargeChange = step * 4, Value = Math.Clamp(value, min, max), IsThumbToolTipEnabled = false };
        s.ValueChanged += (_, e) =>
        {
            set(e.NewValue);
            Head(e.NewValue);
            _whatIfTimer.Stop();
            _whatIfTimer.Start();
        };
        return s;
    }

    private JsonObject WhatIfChanges()
    {
        var c = new JsonObject();
        if (_wRetire is { } ra && Math.Abs(ra - (P0?.RetireAge ?? ra)) > 0.01) c["retireAge"] = ra;
        if (_wSpend != 0) c["spendingDelta"] = _wSpend;
        if (_wSs is { } s && Math.Abs(s - (P0?.ClaimAge ?? s)) > 0.01) c["ssAge"] = s;
        if (P1 is not null && _wSpouseSs is { } ss && Math.Abs(ss - P1.ClaimAge) > 0.01) c["spouseSsAge"] = ss;
        if (_wReturn != 0) c["returnAdjust"] = _wReturn / 100; // a fraction (|x| < 0.2)
        if (_wConvert > 0) c["convertThisYear"] = _wConvert;
        AddLifeChanges(c);
        return c;
    }

    private async Task RunWhatIfAsync()
    {
        var changes = WhatIfChanges();
        var seq = ++_wSeq;
        if (changes.Count == 0) { _wResult = null; _wError = null; _wRunning = false; DrawWhatIfResult(); return; }
        _wRunning = true;
        DrawWhatIfResult();
        ScenarioResult? result = null;
        string? error = null;
        try
        {
            var (status, body) = await _desk.Client.PostOnceAsync("/api/retirement/whatif", changes, TimeSpan.FromSeconds(60));
            if (status is >= 200 and < 300 && body is JsonObject o) result = Sanitize(JsonSerializer.Deserialize<ScenarioResult>(o.ToJsonString(), J));
            else error = Str(body, "error") ?? (status == 404 ? "The kiosk doesn't support what-ifs yet (it needs an update)." : $"The kiosk refused it (HTTP {status}).");
        }
        catch (KioskOfflineException) { error = "Kiosk out of reach: what-ifs run live on the kiosk."; }
        catch (TimeoutException) { error = "The kiosk didn't answer in time."; }
        catch (JsonException ex) { error = "Couldn't read the answer: " + ex.Message; }
        catch (Exception ex) { error = ex.Message; }
        if (seq != _wSeq) return; // a newer slider move is on its way
        _wRunning = false;
        _wResult = result;
        _wError = error;
        DrawWhatIfResult();
    }

    private void DrawWhatIfResult()
    {
        if (_wOut is null || _r is null || _section != "whatif") return;
        _wOut.Children.Clear();
        var h = _r.Headline;
        if (_wRunning) _wOut.Children.Add(Row(new ProgressRing { IsActive = true, Width = 18, Height = 18 }, Muted("Running 5,000 futures on the kiosk…", 13)));
        if (_wError is not null) _wOut.Children.Add(new TextBlock { Text = "⚠ " + _wError, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap });
        var w = _wResult;
        if (w is null)
        {
            _wOut.Children.Add(Tiles(
                Kpi("Success today", P(h.Success), h.Verdict),
                Kpi("Sustainable spending", K(h.SustainableSpending80), "at 80% confidence"),
                Kpi("Lifetime tax", K(h.LifetimeTax))));
            if (!_wRunning && _wError is null) _wOut.Children.Add(Muted("Move a slider to see how the plan changes.", 13));
            return;
        }
        _wOut.Children.Add(new TextBlock { Text = w.Description.Length == 0 ? "What-if" : char.ToUpperInvariant(w.Description[0]) + w.Description[1..], FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        string Arrow(double d, bool upIsGood = true) => Math.Abs(d) < 1e-9 ? "" : (d > 0) == upIsGood ? "▲ " : "▼ ";
        _wOut.Children.Add(Tiles(
            Kpi("Success", P(w.Success), $"{Arrow(w.SuccessDelta)}{Pts(w.SuccessDelta)} vs {P(h.Success)}", null, MiniBar("", w.Success, 1, RetCharts.StatusFor(w.Success), ""), 230),
            Kpi("Sustainable spending", K(w.SustainableSpending), $"{Arrow(w.SustainableDelta)}{Dm(w.SustainableDelta)} a year", null, null, 230),
            Kpi("Lifetime tax", K(w.LifetimeTax), $"{Arrow(w.LifetimeTaxDelta, false)}{Dm(w.LifetimeTaxDelta)}" + (Math.Abs(w.LifetimeIrmaaDelta) >= 1 ? $" · IRMAA {Dm(w.LifetimeIrmaaDelta)}" : ""), null, null, 230),
            Kpi("Legacy after tax", Dm(w.LegacyDelta), $"total {Tot(w.Legacy)}" + (w.RuinAge is { } ra ? $" · runs out at {ra} in the base case" : ""), null, null, 230),
            w.MedianEndWealth != 0 || w.MedianEndDelta != 0 ? Kpi("Median left at the end", Dm(w.MedianEndDelta), $"total {Tot(w.MedianEndWealth)}", null, null, 230) : null,
            Math.Abs(w.ThisYearTaxDelta) >= 1 ? Kpi("Tax this year", Dm(w.ThisYearTaxDelta), "change in this year's tax bill", null, null, 230) : null));
        DrawLifeResults(w);
        if (w.FanP50.Length > 1)
        {
            var f = _r.Fan;
            var n = Math.Max(f.Years.Length, w.FanP50.Length);
            var start = f.Years.FirstOrDefault(_r.Household.StartYear);
            var age0 = f.Ages.FirstOrDefault(P0?.Age ?? 0);
            var years = Enumerable.Range(start, n).ToList();
            var ages = Enumerable.Range(age0, n).ToList();
            var tip = (int i) => $"{years[i]} · age {ages[i]}\nWhat-if median {(i < w.FanP50.Length ? TotFull(w.FanP50[i]) : "--")}\nWhat-if 10th–90th {(i < w.FanP10.Length ? TotFull(w.FanP10[i]) : "--")} – {(i < w.FanP90.Length ? TotFull(w.FanP90[i]) : "--")}\nCurrent plan median {(i < f.P50.Length ? TotFull(f.P50[i]) : "--")}";
            var chart = RetCharts.FanChart(years, ages, w.FanP10, [], w.FanP50, [], w.FanP90, v => _revealed ? K(v) : Masked, tip, null,
                [new RetCharts.LineSeries("Current plan", RetCharts.Ink2, f.P50, true)], 220, RetCharts.Orange);
            _wOut.Children.Add(chart);
            _wOut.Children.Add(RetCharts.Legend(new (string, Brush, bool, bool)[] { ("What-if median", RetCharts.Orange, true, false), ("What-if 10th–90th", RetCharts.Alpha(RetCharts.Orange, 0x38), false, false), ("Current plan median", RetCharts.Ink2, true, true) }));
        }
        if (w.Notes.Count > 0) _wOut.Children.Add(Bullets(w.Notes));
    }

    // ================================================================ profile

    private RetirementProfile? _edit;
    private JsonNode? _profileData;
    private bool _dirty;
    private bool _pendingSave;
    // Focus mode: one section opened from the checklist / an assumed value (null = every section).
    private string? _focusTitle;
    private string? _focusItem;
    private string? _focusItemTitle;
    // Sections opened since the last save: their checklist items count as entered when saved.
    private readonly HashSet<string> _seen = [];
    private string? _profileError;
    private List<string> _saveProblems = [];
    private readonly HashSet<string> _open = ["Household"];
    // Recreated on every editor draw: WinUI refuses to re-add an element that's still attached elsewhere (it
    // reports that as 0x800F1000 "No installed components were detected").
    private TextBlock _dirtyText = Muted("", 13);
    /// <summary>Each number box on the editor reads its own typed text (see Num); run before saving.</summary>
    private readonly List<Action> _typedNumbers = [];
    private void CommitTypedNumbers() { foreach (var a in _typedNumbers.ToList()) a(); }

    private async Task EnsureProfileAsync()
    {
        if (_dirty) return;
        try
        {
            var node = await _desk.Client.GetJsonAsync("/api/retirement/profile");
            if (_dirty) return;
            if (_pendingSave && _edit is not null && KioskOffline) return; // the saved copy is older than the queued save
            _pendingSave = false;
            _profileData = node;
            var p = node?["profile"] is JsonObject po ? JsonSerializer.Deserialize<RetirementProfile>(po.ToJsonString(), RetirementProfile.Json) : null;
            p?.Normalize(); // a partial file (null lists, "primary": null, NaN) becomes a complete, drawable profile
            _edit = p ?? RetirementProfile.Default();
            _profileError = null;
            // Portfolios get explicit links only once the Stocks accounts section is opened, so saving another section
            // doesn't quietly turn the guessed tax types into "entered" ones on the checklist.
        }
        catch (Exception ex)
        {
            _profileError = ex is KioskOfflineException ? "Kiosk out of reach: the profile isn't saved on this PC yet." : "Couldn't load the profile: " + ex.Message;
        }
    }

    private List<JsonNode> Portfolios => Arr(_profileData, "portfolios").OfType<JsonNode>().ToList();

    /// <summary>Gives every Stocks portfolio an explicit account link (from the kiosk's link or its guessed tax type).</summary>
    private void LinkPortfolios()
    {
        if (_edit is null) return;
        foreach (var pf in Portfolios)
        {
            var id = Str(pf, "id");
            if (id is null || _edit.Accounts.Any(a => a.PortfolioId == id)) continue;
            var linked = pf["linked"];
            _edit.Accounts.Add(new AccountLink
            {
                PortfolioId = id,
                TaxType = TaxTypes.Normalize(Str(linked, "taxType") ?? Str(pf, "guessedTaxType") ?? TaxTypes.Guess(Str(pf, "name")) ?? TaxTypes.Taxable),
                Owner = linked is null ? (pf["defaultOwner"] is JsonValue dv && dv.TryGetValue<int>(out var dOwn) ? dOwn : AccountOwners.Default(TaxTypes.Normalize(Str(pf, "guessedTaxType")), _edit.Married)) : Int(linked, "owner"),
                Include = linked is null || linked["include"] is not JsonValue v || !v.TryGetValue<bool>(out var inc) || inc,
            });
        }
    }

    private static void Detach(FrameworkElement e)
    {
        if (e.Parent is Panel p) p.Children.Remove(e);
    }

    private void MarkDirty()
    {
        _dirty = true;
        _dirtyText.Text = "Unsaved changes";
        _dirtyText.Foreground = Res("WarnBrush");
    }

    private void DrawProfile()
    {
        if (_edit is null)
        {
            _body.Children.Add(_profileError is not null ? new TextBlock { Text = _profileError, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap } : Muted("Loading your profile…"));
            if (_profileError is not null) _body.Children.Add(Actions(SSecondary("Try again", LoadProfileThenDrawAsync, "")));
            return;
        }
        DrawEditor();
    }

    // ---- field builders (each writes straight into _edit and marks it dirty) ----

    private const double FieldWidth = 210;

    private NumberBox Num(string header, double value, Action<double> set, double min = 0, double max = 10_000_000, double step = 1000, string? tip = null, int decimals = 0, bool profile = true)
    {
        // What-if boxes (profile: false) don't touch the profile, so they never mark it unsaved.
        void MarkDirty() { if (profile) this.MarkDirty(); }
        var nb = new NumberBox
        {
            Header = header, Minimum = min, Maximum = max, Value = double.IsNaN(value) ? double.NaN : double.IsFinite(value) ? Math.Clamp(value, min, max) : min, SmallChange = step, LargeChange = step * 10, Width = FieldWidth,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, ValidationMode = NumberBoxValidationMode.Disabled,
        };
        // NumberBox parses typed text with Windows.Globalization, which fails on some setups ("No installed components");
        // with InvalidInputOverwritten that silently put the old value back. Read the text ourselves on leaving the box
        // and again just before saving (CommitTypedNumbers), so "6,000" or "$6000" always sticks.
        // NumberBox.Text only updates when the box commits, so read the template's inner TextBox (what's on screen).
        TextBox? inner = null;
        string Typed() => inner?.Text ?? nb.Text ?? "";
        void Apply()
        {
            try
            {
                var t = Typed().Replace("$", "").Replace(",", "").Replace("%", "").Trim();
                if (t.Length == 0 || !double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return;
                var r = Math.Round(Math.Clamp(v, min, max), decimals);
                set(r);
                if (!(nb.Value is var cur && double.IsFinite(cur) && Math.Abs(cur - r) < 1e-9)) { MarkDirty(); nb.Value = r; }
            }
            catch (Exception ex) { Fail("That change", ex); }
        }
        nb.LostFocus += (_, _) => Apply();
        nb.Loaded += (_, _) =>
        {
            if (inner is not null) return;
            inner = FindTextBox(nb);
            // Every keystroke updates the profile copy (like the kiosk's boxes), so Save always has what's on screen.
            if (inner is not null) inner.TextChanged += (_, _) =>
            {
                try
                {
                    var t = Typed().Replace("$", "").Replace(",", "").Replace("%", "").Trim();
                    if (t.Length == 0 || !double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v)) return;
                    var r = Math.Round(Math.Clamp(v, min, max), decimals);
                    if (!(nb.Value is var cur && double.IsFinite(cur) && Math.Abs(cur - r) < 1e-9)) { set(r); MarkDirty(); }
                }
                catch (Exception ex) { Fail("That change", ex); }
            };
        };
        _typedNumbers.Add(Apply);
        // Grouped digits are nice to have; Windows.Globalization's formatter throws "No installed components were
        // detected" on some Windows setups, so the box works without it (the value is still rounded on change).
        try
        {
            nb.NumberFormatter = new Windows.Globalization.NumberFormatting.DecimalFormatter
            {
                IsGrouped = true, FractionDigits = 0, IntegerDigits = 1,
                NumberRounder = new Windows.Globalization.NumberFormatting.IncrementNumberRounder { Increment = Math.Pow(10, -decimals) },
            };
        }
        catch (Exception) { }
        if (tip is not null) ToolTipService.SetToolTip(nb, tip);
        nb.ValueChanged += (_, e) =>
        {
            try { if (double.IsFinite(e.NewValue)) { set(Math.Round(Math.Clamp(e.NewValue, min, max), decimals)); MarkDirty(); } }
            catch (Exception ex) { Fail("That change", ex); }
        };
        return nb;
    }

    private static TextBox? FindTextBox(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is TextBox tb) return tb;
            if (FindTextBox(c) is { } found) return found;
        }
        return null;
    }

    private NumberBox Money(string header, double value, Action<double> set, string? tip = null, double max = 10_000_000) => Num(header, value, set, 0, max, 1000, tip);

    /// <summary>A share edited as a percent (0.015 shows as 1.5).</summary>
    private NumberBox Percent(string header, double frac, Action<double> set, double minPct = 0, double maxPct = 100, double step = 0.5, string? tip = null) =>
        Num(header, Math.Round(frac * 100, 4), v => set(v / 100), minPct, maxPct, step, tip, 2);

    /// <summary>A percent that may be left blank (null = the table default).</summary>
    private NumberBox PercentOrDefault(string header, double? frac, Action<double?> set, double minPct, double maxPct, string tip)
    {
        var nb = Num(header, frac is { } f ? Math.Round(f * 100, 4) : double.NaN, v => set(v / 100), minPct, maxPct, 0.25, tip, 2);
        nb.PlaceholderText = "Default";
        nb.ValueChanged += (_, e) => { try { if (double.IsNaN(e.NewValue)) { set(null); MarkDirty(); } } catch (Exception ex) { Fail("That change", ex); } };
        return nb;
    }

    private UIElement MaskedMoney(string header, double value, Action<double> set, string? tip = null)
    {
        if (_revealed) return Money(header, value, set, tip);
        var sp = new StackPanel { Width = FieldWidth, Spacing = 4 };
        sp.Children.Add(new TextBlock { Text = header, FontSize = 14 });
        var b = new Button { Content = Masked, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
        ToolTipService.SetToolTip(b, "Hidden: click the Stocks eye to see and edit amounts.");
        sp.Children.Add(b);
        return sp;
    }

    private TextBox Txt(string header, string value, Action<string> set, double width = FieldWidth)
    {
        var t = new TextBox { Header = header, Text = value, Width = width };
        t.TextChanged += (_, _) => { try { set(t.Text ?? ""); MarkDirty(); } catch (Exception ex) { Fail("That change", ex); } };
        return t;
    }

    private CheckBox Chk(string text, bool value, Action<bool> set, string? tip = null)
    {
        var c = new CheckBox { Content = text, IsChecked = value, MinWidth = FieldWidth, VerticalAlignment = VerticalAlignment.Bottom };
        if (tip is not null) ToolTipService.SetToolTip(c, tip);
        c.Click += (_, _) => { try { set(c.IsChecked == true); MarkDirty(); } catch (Exception ex) { Fail("That change", ex); } };
        return c;
    }

    private ComboBox Pick(string header, (string Key, string Label)[] items, string selected, Action<string> set, Action? after = null, double width = FieldWidth)
    {
        var cb = new ComboBox { Header = header, Width = width };
        foreach (var (k, l) in items)
        {
            var it = new ComboBoxItem { Content = l, Tag = k };
            cb.Items.Add(it);
            if (k == selected) cb.SelectedItem = it;
        }
        if (cb.SelectedItem is null && cb.Items.Count > 0) cb.SelectedIndex = 0;
        cb.SelectionChanged += (_, _) =>
        {
            try
            {
                if (cb.SelectedItem is not ComboBoxItem { Tag: string k }) return;
                set(k); MarkDirty();
                // A redraw rebuilds this ComboBox: never from inside its own SelectionChanged (WinUI stowed exception).
                if (after is not null) Later(after);
            }
            catch (Exception ex) { Fail("That change", ex); }
        };
        return cb;
    }

    private static readonly DateTimeOffset MinPick = new(1920, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private CalendarDatePicker DateBox(string header, DateOnly? value, Action<DateOnly?> set, Action? after = null)
    {
        var max = DateTimeOffset.Now.AddYears(5);
        DateTimeOffset? date = null;
        if (value is { } v)
        {
            var dto = new DateTimeOffset(v.ToDateTime(new TimeOnly(12, 0)));
            date = dto < MinPick ? MinPick : dto > max ? max : dto; // a date outside MinDate / MaxDate makes the picker throw
        }
        var d = new CalendarDatePicker
        {
            Header = header, Width = FieldWidth, PlaceholderText = "Pick a date", MinDate = MinPick, MaxDate = max,
            Date = date, DateFormat = "{month.abbreviated} {day.integer}, {year.full}",
        };
        d.DateChanged += (_, e) =>
        {
            try
            {
                set(e.NewDate is { } n ? DateOnly.FromDateTime(n.Date) : null);
                MarkDirty();
                if (after is not null) Later(after);
            }
            catch (Exception ex) { Fail("That date", ex); }
        };
        return d;
    }

    private static WrapPanel Fields(params UIElement?[] items)
    {
        var w = new WrapPanel { Gap = 14 };
        foreach (var i in items) if (i is not null) w.Children.Add(i);
        return w;
    }

    private (string, string)[] Owners => [("0", _edit?.Primary.Name is { Length: > 0 } a ? a : "You"), ("1", _edit?.Spouse?.Name is { Length: > 0 } b ? b : "Spouse")];

    private IEnumerable<PersonProfile> People => _edit is null ? [] : _edit.Married ? [_edit.Primary, _edit.Spouse!] : [_edit.Primary];

    private static string Who(PersonProfile p, bool primary) => p.Name is { Length: > 0 } n ? n : primary ? "You" : "Spouse";

    // ---- the sections (shared by the wizard and the editor) ----

    private UIElement HouseholdFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Fields(
            Pick("Filing", [("married", "Married filing jointly"), ("single", "Single")], e.Filing, v => { e.Filing = v; if (v == "married") e.Spouse ??= new PersonProfile { Name = "Spouse" }; }, Draw, 240),
            Txt("State (2 letters)", e.State, v => e.State = v, 140)));
        foreach (var (p, i) in People.Select((p, i) => (p, i)))
        {
            sp.Children.Add(Cap(i == 0 ? "You" : "Spouse (optional now: fill in later if you like)"));
            sp.Children.Add(Fields(
                Txt("Name", p.Name, v => p.Name = v),
                BirthBox(p, required: i == 0),
                Num("Retire at age", p.RetireAge, v => p.RetireAge = v, 40, 80, 0.5, "Decimal is fine: 62.5 = half way through the year you turn 62.", 1),
                Num("Plan to age", p.LifeExpectancy, v => p.LifeExpectancy = (int)Math.Round(v), 70, 105, 1, "Plan for a long life: 95 is a common choice; the longevity test runs to 100.")));
        }
        return sp;
    }

    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private readonly Dictionary<PersonProfile, TextBlock> _birthErrors = [];

    /// <summary>Birth month + 4-digit year (the plan only needs the month: it stores the 1st). The message shows right
    /// under the field; nothing is ever blocked silently.</summary>
    private UIElement BirthBox(PersonProfile p, bool required)
    {
        var sp = new StackPanel { Spacing = 4 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var month = new ComboBox { Header = "Birth month", Width = 120, PlaceholderText = "Month" };
        foreach (var m in MonthNames) month.Items.Add(m);
        if (p.BirthDate is { } bd) month.SelectedIndex = bd.Month - 1;
        var year = new TextBox
        {
            Header = "Birth year", Width = 96, MaxLength = 4, PlaceholderText = "YYYY", Text = p.BirthDate is { } b2 ? b2.Year.ToString(Us) : "",
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
        };
        row.Children.Add(month);
        row.Children.Add(year);
        sp.Children.Add(row);
        var err = new TextBlock { FontSize = 12, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 230, Visibility = Visibility.Collapsed };
        sp.Children.Add(err);
        _birthErrors[p] = err;
        var thisYear = DateTime.Today.Year;
        void Apply(bool show)
        {
            try
            {
                var m = month.SelectedIndex + 1;
                var ok = int.TryParse((year.Text ?? "").Trim(), NumberStyles.None, Us, out var y) && y >= thisYear - 110 && y <= thisYear - 15;
                string? message = null;
                if (m >= 1 && ok) p.BirthDate = new DateOnly(y, m, 1);
                else
                {
                    p.BirthDate = null;
                    var typed = (year.Text ?? "").Trim();
                    message = typed.Length == 4 && !ok ? $"Enter a year between {thisYear - 110} and {thisYear - 15}."
                        : m < 1 && typed.Length == 4 ? "Pick the birth month."
                        : required ? "Your birth month and year are needed to continue." : null;
                    if (!show && typed.Length < 4 && m < 1) message = null; // don't nag before they've typed anything
                }
                err.Text = message ?? "";
                err.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
                MarkDirty();
            }
            catch (Exception ex) { Fail("That date", ex); }
        }
        month.SelectionChanged += (_, _) => Apply(false);
        year.TextChanged += (_, _) => { if ((year.Text ?? "").Trim().Length is 0 or 4) Apply(false); };
        year.LostFocus += (_, _) => Apply(true);
        return sp;
    }

    /// <summary>Shows the birth-date message under the field (used when Next / Save is pressed without one).</summary>
    private void ShowBirthMissing(PersonProfile p)
    {
        if (_birthErrors.TryGetValue(p, out var err))
        {
            err.Text = "Your birth month and year are needed to continue.";
            err.Visibility = Visibility.Visible;
        }
    }

    private UIElement WorkFields(bool wizard)
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 12 };
        foreach (var (p, i) in People.Select((p, i) => (p, i)))
        {
            sp.Children.Add(Cap(Who(p, i == 0)));
            sp.Children.Add(Fields(
                wizard ? null : Num("Retire at age", p.RetireAge, v => p.RetireAge = v, 40, 80, 0.5, "Decimal is fine: 62.5 = half way through the year you turn 62.", 1),
                Money("Wages (W-2) a year", p.Wages, v => p.Wages = v),
                Money("Business profit a year", p.BusinessIncome, v => p.BusinessIncome = v, "Net self-employment profit (Schedule C or K-1)."),
                Percent("Real raise a year (%)", p.RaisePct, v => p.RaisePct = v, -5, 10, 0.25, "Above inflation; 0 = keeps pace with inflation.")));
            if (!wizard || p.Wages > 0 || p.BusinessIncome > 0)
                sp.Children.Add(Fields(
                    Money("401(k) deferral a year", p.Deferral401k, v => p.Deferral401k = v),
                    Percent("Share to Roth 401(k) (%)", p.RothShare, v => p.RothShare = v, 0, 100, 5),
                    Money("Employer match a year", p.EmployerMatch, v => p.EmployerMatch = v),
                    Money("IRA contribution a year", p.IraContribution, v => p.IraContribution = v),
                    Chk("IRA contribution is Roth", p.IraIsRoth, v => p.IraIsRoth = v),
                    Money("HSA contribution a year", p.HsaContribution, v => p.HsaContribution = v),
                    Chk("HSA-eligible (high-deductible plan)", p.HsaEligible, v => p.HsaEligible = v),
                    Chk("Employer health coverage while working", p.EmployerCoverage, v => p.EmployerCoverage = v, "Medicare can wait without penalty while you have employer coverage."),
                    Money("Business plan contribution", p.BusinessPlanContribution, v => p.BusinessPlanContribution = v, "Solo 401(k) employer part / SEP / cash balance, pre-tax."),
                    !wizard || p.BusinessIncome > 0 ? Chk("Specified service business (consulting, health, law, finance...)", p.BusinessSstb, v => p.BusinessSstb = v,
                        "Specified service trades lose the 20% qualified business income deduction above an income range.") : null,
                    !wizard || p.BusinessIncome > 0 ? Money("W-2 wages the business pays", p.BusinessW2Wages, v => p.BusinessW2Wages = v,
                        "Wages your business pays employees (including an S-corp owner's own salary); they set the QBI deduction's wage limit at higher incomes.") : null,
                    Money("Taxable savings a year", p.TaxableSavings, v => p.TaxableSavings = v)));
        }
        sp.Children.Add(Chk("Save leftover pay to the taxable account (off = assume it's spent)", e.Strategy.SaveSurplus, v => e.Strategy.SaveSurplus = v));
        return sp;
    }

    /// <summary>The last two years' modified AGI as filed (Medicare IRMAA for this year and next looks back at them).</summary>
    private UIElement IrmaaFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 10 };
        sp.Children.Add(Muted("Medicare premiums (IRMAA) are set by the modified AGI on your tax return from two years earlier (AGI + tax-exempt interest: Form 1040 lines 11 + 2a). Enter the last two years so this year's and next year's premiums are right; leave 0 if you don't know.", 13));
        var thisYear = DateTime.Today.Year;
        void Upsert(int year, Action<MagiYear> change)
        {
            var m = e.PriorMagi.FirstOrDefault(x => x is not null && x.Year == year);
            if (m is null) { m = new MagiYear { Year = year, Filing = e.Married ? "married" : "single" }; e.PriorMagi.Add(m); }
            change(m);
        }
        foreach (var year in new[] { thisYear - 1, thisYear - 2 })
        {
            var cur = e.PriorMagi.FirstOrDefault(x => x is not null && x.Year == year);
            sp.Children.Add(Fields(
                Money($"{year} MAGI", cur?.Magi ?? 0, v => Upsert(year, m => m.Magi = v), "0 = not entered."),
                Pick($"{year} return", [("married", "Married filing jointly"), ("single", "Single")], cur?.Filing ?? (e.Married ? "married" : "single"), v => Upsert(year, m => m.Filing = v), null, 240)));
        }
        return sp;
    }

    private UIElement SpendingFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(SpendingModePick());
        if (e.Budget is not null)
        {
            sp.Children.Add(Muted($"Spending comes from your year-by-year budget ({K(e.EssentialSpending)} required + {K(e.DiscretionarySpending)} discretionary this year): edit it in the Budget section below.", 13));
            sp.Children.Add(Fields(Percent("Survivor spends (%)", e.SurvivorSpendingPct, v => e.SurvivorSpendingPct = v, 40, 100, 5, "For budget lines without their own survivor share.")));
        }
        else sp.Children.Add(Fields(
            Money("Essential spending a year", e.EssentialSpending, v => e.EssentialSpending = v, "Housing, food, utilities, insurance, transportation: what you'd spend in a bad year. Today's dollars, excluding healthcare and debt payments."),
            Money("Discretionary a year", e.DiscretionarySpending, v => e.DiscretionarySpending = v, "Travel, hobbies, gifts, dining: what you could cut if markets fell."),
            Percent("Survivor spends (%)", e.SurvivorSpendingPct, v => e.SurvivorSpendingPct = v, 40, 100, 5, "Spending of the survivor as a share of the couple's."),
            Percent("Discretionary falls a year after 75 (%)", e.DiscretionaryDeclineAfter75, v => e.DiscretionaryDeclineAfter75 = v, 0, 5, 0.25, "The 'retirement spending smile'; 0 = flat.")));
        sp.Children.Add(Cap("Healthcare"));
        sp.Children.Add(Fields(
            Money("Before 65, per person a year", e.Healthcare.Pre65PerPerson, v => e.Healthcare.Pre65PerPerson = v, "Coverage after leaving work: premiums plus typical out-of-pocket."),
            Money("From 65, extras per person a year", e.Healthcare.MedicareExtrasPerPerson, v => e.Healthcare.MedicareExtrasPerPerson = v, "Medigap / Advantage + Part D + out-of-pocket (Part B and IRMAA are added from the tables)."),
            PercentOrDefault("Healthcare inflation (%)", e.Healthcare.Inflation, v => e.Healthcare.Inflation = v, 0, 15, "Blank = the table default (5%)."),
            Money("LTC policy daily benefit", e.Healthcare.LtcPolicyDaily, v => e.Healthcare.LtcPolicyDaily = v, "0 = no long-term-care insurance.", 2000),
            Percent("Pre-65 cost that is premium (%)", e.Healthcare.Pre65PremiumShare, v => e.Healthcare.Pre65PremiumShare = v, 0, 100, 5, "Default 70%. An HSA can't pay individual-market premiums; it can pay the rest (care you pay for)."),
            Num("COBRA months after leaving work", e.Healthcare.CobraMonths, v => e.Healthcare.CobraMonths = (int)v, 0, 36, 1, "Default 0. Usually up to 18 months; an HSA can pay COBRA premiums."),
            Percent("Medicare extras that are Medigap premium (%)", e.Healthcare.MedigapShare, v => e.Healthcare.MedigapShare = v, 0, 100, 5, "Default 55%. An HSA can't pay Medigap; it can pay Part B, Part D, Advantage premiums and care."),
            Pick("Roth conversions run", [("life", "Through life expectancy (default)"), ("rmd", "Stop before RMDs start")], e.Strategy.ConversionEnd, v => e.Strategy.ConversionEnd = v, null, 300)));
        sp.Children.Add(Muted("Stopping conversions before RMDs keeps them to the low-income years before required distributions; through life keeps filling the bracket later too.", 12));
        return sp;
    }

    private UIElement AccountFields()
    {
        LinkPortfolios();
        var e = _edit!;
        var sp = new StackPanel { Spacing = 8 };
        var pfs = Portfolios;
        if (pfs.Count == 0) { sp.Children.Add(Muted("No Stocks portfolios yet. Add them in the Stocks tab, or enter accounts as outside assets.", 13)); return sp; }
        sp.Children.Add(Muted("Each Stocks portfolio counts in the plan with its tax treatment and owner. Guesses come from the account names; check them.", 13));
        var types = Arr(_profileData, "taxTypes").Select(t => t is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
        if (types.Count == 0) types = [.. TaxTypes.All];
        var typeItems = types.Select(t => (t, TaxTypes.Label(t))).ToArray();
        foreach (var pf in pfs)
        {
            var id = Str(pf, "id");
            var link = e.Accounts.FirstOrDefault(a => a.PortfolioId == id);
            if (link is null) continue;
            var holdings = pf["holdings"] is JsonArray ha ? ha.Count : Int(pf, "holdings");
            var name = new StackPanel { Width = 240, VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(new TextBlock { Text = Str(pf, "name") ?? id, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            name.Children.Add(Muted($"{holdings} holding{(holdings == 1 ? "" : "s")}" + (Str(pf, "guessedTaxType") is { } g ? $" · looks {TaxTypes.Label(g)}" : ""), 12));
            var row = Fields(name,
                Chk("Include in the plan", link.Include, v => link.Include = v),
                Pick("Tax type", typeItems, link.TaxType, v => { link.TaxType = v; link.Owner = AccountOwners.Normalize(link.Owner, v, e.Married); }, Draw),
                e.Married ? OwnerPick(link.TaxType, link.Owner, v => link.Owner = v) : null);
            sp.Children.Add(new Border { Child = row, BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 4) });
        }
        return sp;
    }

    private static readonly (string, string)[] AssetTypes =
    [
        ("pretax", "Pre-tax (401k / IRA)"), ("roth", "Roth"), ("taxable", "Taxable brokerage"), ("hsa", "HSA"), ("cash", "Cash / CDs"),
        ("realEstate", "Real estate"), ("business", "Business"), ("insurance", "Insurance cash value"), ("other", "Other"),
    ];

    private UIElement OutsideAssetFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 8 };
        sp.Children.Add(Muted("Anything not in Stocks: a 401(k), HSA, home equity, a business, cash at the bank." + (_revealed ? "" : " Amounts are hidden until you click the Stocks eye."), 13));
        foreach (var a in e.OutsideAssets.ToList())
        {
            var invested = a.Type is "pretax" or "roth" or "taxable" or "hsa";
            var growthy = a.Type is "realEstate" or "business" or "other" or "insurance";
            var row = Fields(
                Txt("Name", a.Name, v => a.Name = v),
                Pick("Type", AssetTypes, a.Type, v => { a.Type = v; a.Owner = AccountOwners.Normalize(a.Owner, v, e.Married); }, Draw),
                e.Married ? OwnerPick(a.Type, a.Owner, v => a.Owner = v) : null,
                MaskedMoney("Value", a.Value, v => a.Value = v),
                a.Type is "taxable" or "realEstate" or "business" ? MaskedMoney("Cost basis", a.CostBasis ?? 0, v => a.CostBasis = v, "For capital-gains tax when sold.") : null,
                invested ? Num("Stocks %", a.StockPct, v => a.StockPct = v, 0, 100, 5) : null,
                invested ? Num("Bonds %", a.BondPct, v => a.BondPct = v, 0, 100, 5) : null,
                invested ? Num("Cash %", a.CashPct, v => a.CashPct = v, 0, 100, 5) : null,
                invested ? Percent("International share of stocks (%)", a.IntlShare, v => a.IntlShare = v, 0, 100, 5) : null,
                growthy ? Percent("Growth a year (%)", a.Growth, v => a.Growth = v, -10, 20, 0.5) : null,
                Chk("Counts toward spending", a.Spendable, v => a.Spendable = v, "Home equity is usually off (it's shelter) unless you'd downsize."),
                growthy ? Num("Sale year (0 = never)", a.SaleYear, v =>
                {
                    // The next-home fields show only with a sale year: redraw when that flips (never inside ValueChanged).
                    var was = a.SaleYear > 0;
                    a.SaleYear = (int)v;
                    if (a.Type == "realEstate" && was != a.SaleYear > 0) Later(Draw);
                }, 0, 2100, 1) : null,
                SQuiet("Remove", () => { Loans.Remove(e, a); e.OutsideAssets.Remove(a); MarkDirty(); Draw(); }, ""));
            var card = new StackPanel { Spacing = 6 };
            card.Children.Add(row);
            if (NextHomeFields(a) is { } nextPanel) card.Children.Add(nextPanel);
            if (PropertyLoanFields(a) is { } loanPanel) card.Children.Add(loanPanel);
            sp.Children.Add(new Border { Child = card, BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 4) });
        }
        sp.Children.Add(Actions(SSecondary("Add an asset", () => { e.OutsideAssets.Add(new OutsideAsset { Id = "oa_" + Guid.NewGuid().ToString("N")[..10], Name = "New asset" }); MarkDirty(); Draw(); return Task.CompletedTask; }, "")));
        return sp;
    }

    /// <summary>"Then buy a home" under a real-estate asset with a sale year: the next home's price (today's $) and an optional
    /// new mortgage, with the payment worked out. A blank price means sell and rent. Amounts follow the Stocks eye, like Value.</summary>
    private UIElement? NextHomeFields(OutsideAsset a)
    {
        if (a.Type != "realEstate" || a.SaleYear <= 0) return null;
        var draft = a.ReplaceWith ?? new HomePurchase();
        var sp = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        sp.Children.Add(new TextBlock { Text = "Then buy a home", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var info = Muted("", 13);
        void Changed()
        {
            a.ReplaceWith = draft.Price > 0 ? draft : null;
            var line = NextHomeSummary(a);
            if (_revealed && draft.Price > 0 && draft.LoanAmount > 0)
                line += $" Payment about {M(draft.MonthlyPayment)} a month (principal + interest, today's dollars), from the year after the move.";
            info.Text = line + " Leave the price blank to sell and rent.";
        }
        UIElement Amount(string header, double v, Action<double> set, string tip)
        {
            if (!_revealed) return MaskedMoney(header, v, set, tip);
            var nb = Money(header, v > 0 ? v : double.NaN, set, tip);
            nb.PlaceholderText = "None";
            nb.ValueChanged += (_, ev) => { try { if (double.IsNaN(ev.NewValue)) { set(0); MarkDirty(); } } catch (Exception ex) { Fail("That change", ex); } };
            return nb;
        }
        sp.Children.Add(Fields(
            Amount("Price (today's $)", draft.Price, v => { draft.Price = Math.Max(0, v); Changed(); }, "What the next home would cost today; it grows with inflation to the sale year."),
            Amount("New mortgage (today's $)", draft.LoanAmount, v => { draft.LoanAmount = Math.Max(0, v); Changed(); }, "Optional. The rest of the price comes from the sale, then savings."),
            Percent("Mortgage rate (%)", draft.LoanRate, v => { draft.LoanRate = v; Changed(); }, 0, 30, 0.125),
            Num("Mortgage years", draft.LoanYears, v => { draft.LoanYears = Math.Clamp((int)v, 1, 40); Changed(); }, 1, 40, 1)));
        sp.Children.Add(info);
        Changed();
        return sp;
    }

    /// <summary>"Sell in 2034, buy for $450,000 (today's $) with a $200,000 mortgage." (amounts follow the Stocks eye).</summary>
    private string NextHomeSummary(OutsideAsset a)
    {
        if (a.Type != "realEstate" || a.SaleYear <= 0) return "";
        if (a.ReplaceWith is not { Price: > 0 } r) return $"Sell in {a.SaleYear} and rent.";
        return $"Sell in {a.SaleYear}, buy for {TotFull(r.Price)} (today's $)" + (r.LoanAmount > 0 ? $" with a {TotFull(Math.Min(r.LoanAmount, r.Price))} mortgage." : ", paid from the sale.");
    }

    /// <summary>The loan line under a loan's fields: the equity (when on an asset) and what was worked out (payment, balance
    /// or payoff year). Amounts follow the Stocks eye; the payoff year always shows.</summary>
    private string LoanLine(Liability l, OutsideAsset? on)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var t = Loans.Resolve(l, today);
        var parts = new List<string>();
        if (on is not null) parts.Add($"Equity {TotFull(Math.Max(0, on.Value) - t.Balance)} (value less the loan).");
        if (_revealed) { var d = Loans.Describe(l, today); if (d.Length > 0) parts.Add(d); }
        else if (t.PayoffYear is { } y) parts.Add($"Paid off in {y}.");
        else if (t.NeverPaidOff) parts.Add("That payment doesn't cover the interest.");
        return string.Join(" ", parts);
    }

    /// <summary>"Loan on this property" under a real-estate / business asset: a Liability linked to it (also in the
    /// Liabilities section), with balance, rate, payment and payoff year (any two with the rate give the third).</summary>
    private UIElement? PropertyLoanFields(OutsideAsset a)
    {
        var e = _edit!;
        if (!Loans.CanHaveLoan(a.Type)) return null;
        var what = a.Type == "realEstate" ? "property" : "business";
        var sp = new StackPanel { Spacing = 6, Margin = new Thickness(16, 0, 0, 0) };
        sp.Children.Add(new TextBlock { Text = $"Loan on this {what}", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var l = Loans.For(e, a);
        if (l is null)
        {
            sp.Children.Add(Muted($"Any {(a.Type == "realEstate" ? "mortgage" : "loan")} on it? Add the balance so the plan counts your equity, not the full value.", 13));
            sp.Children.Add(Fields(
                SSecondary("Add a loan", () => { Loans.Ensure(e, a); MarkDirty(); Draw(); return Task.CompletedTask; }, ""),
                a.Type == "realEstate" ? Chk("No loan", a.NoLoan, v => a.NoLoan = v, "Closes the \"Any mortgage?\" checklist item.") : null));
            return sp;
        }
        var info = Muted(LoanLine(l, a), 13);
        void Changed() => info.Text = LoanLine(l, a);
        sp.Children.Add(Fields(
            MaskedMoney("Balance", l.Balance, v => { l.Balance = v; Changed(); }),
            Percent("Interest rate (%)", l.Rate, v => { l.Rate = v; Changed(); }, 0, 30, 0.125),
            Money("Monthly payment (P+I)", l.MonthlyPayment, v => { l.MonthlyPayment = v; Changed(); }, "Principal and interest only (taxes and insurance belong in spending).", 100_000),
            Num("Paid off in (0 = not sure)", l.PayoffYear, v => { l.PayoffYear = (int)v; Changed(); }, 0, 2100, 1, "With the balance and rate, the payoff year works out the payment (or the payment the payoff year)."),
            SQuiet("Remove loan", () => { Loans.Remove(e, a); MarkDirty(); Draw(); }, "")));
        sp.Children.Add(info);
        return sp;
    }

    private UIElement LiabilityFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 8 };
        foreach (var l in e.Liabilities.ToList())
        {
            var on = Loans.AssetOf(e, l);
            var info = Muted(LoanLine(l, null), 13);
            void Changed() => info.Text = LoanLine(l, null);
            var row = Fields(
                Txt("Name", l.Name, v => l.Name = v),
                Pick("Kind", [("mortgage", "Mortgage"), ("heloc", "HELOC"), ("auto", "Auto loan"), ("student", "Student loan"), ("card", "Credit card"), ("loan", "Business loan"), ("other", "Other")], l.Kind, v => l.Kind = v),
                MaskedMoney("Balance", l.Balance, v => { l.Balance = v; Changed(); }),
                Percent("Interest rate (%)", l.Rate, v => { l.Rate = v; Changed(); }, 0, 30, 0.125),
                Money("Monthly payment (P+I)", l.MonthlyPayment, v => { l.MonthlyPayment = v; Changed(); }, null, 100_000),
                Num("Paid off in (0 = not sure)", l.PayoffYear, v => { l.PayoffYear = (int)v; Changed(); }, 0, 2100, 1),
                e.Married ? OwnerPick("debt", l.Owner, v => l.Owner = v) : null,
                SQuiet("Remove", () => { e.Liabilities.Remove(l); MarkDirty(); Draw(); }, ""));
            var card = new StackPanel { Spacing = 4 };
            if (on is not null) card.Children.Add(Muted($"On {(string.IsNullOrWhiteSpace(on.Name) ? "a property" : on.Name)} · also edited under Outside assets", 13));
            card.Children.Add(row);
            card.Children.Add(info);
            sp.Children.Add(new Border { Child = card, BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 4) });
        }
        if (e.Liabilities.Count == 0) sp.Children.Add(Muted("No debts entered.", 13));
        sp.Children.Add(Actions(SSecondary("Add a debt", () => { e.Liabilities.Add(new Liability { Id = "li_" + Guid.NewGuid().ToString("N")[..10], Name = "Mortgage" }); MarkDirty(); Draw(); return Task.CompletedTask; }, "")));
        return sp;
    }

    private UIElement GoalFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 8 };
        sp.Children.Add(Muted("One-off or repeating expenses on top of regular spending: a new roof, a car every 8 years, a big trip, gifts to kids.", 13));
        foreach (var g in e.Goals.ToList())
        {
            var row = Fields(
                Txt("Name", g.Name, v => g.Name = v),
                Pick("Kind", [("travel", "Travel"), ("home", "Home"), ("car", "Car"), ("gift", "Gift"), ("ltc", "Care"), ("other", "Other")], g.Kind, v => g.Kind = v),
                Money("Amount (today's $)", g.Amount, v => g.Amount = v),
                Num("Year", g.Year == 0 ? DateTime.Today.Year + 1 : g.Year, v => g.Year = (int)v, 2000, 2100, 1),
                Num("Times", g.Repeat, v => g.Repeat = (int)v, 1, 60, 1),
                Num("Every (years)", g.Every, v => g.Every = (int)v, 1, 30, 1),
                Chk("Essential", g.Essential, v => g.Essential = v),
                SQuiet("Remove", () => { e.Goals.Remove(g); MarkDirty(); Draw(); }, ""));
            sp.Children.Add(new Border { Child = row, BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 4) });
        }
        sp.Children.Add(Actions(SSecondary("Add a goal", () => { e.Goals.Add(new Goal { Id = "g_" + Guid.NewGuid().ToString("N")[..10], Name = "New goal", Year = DateTime.Today.Year + 1 }); MarkDirty(); Draw(); return Task.CompletedTask; }, "")));
        return sp;
    }

    private UIElement IncomeFields()
    {
        var e = _edit!;
        var sp = new StackPanel { Spacing = 8 };
        sp.Children.Add(Muted("Pensions, annuities, rental income and other income streams (Social Security is separate).", 13));
        foreach (var i in e.Income.ToList())
        {
            var row = Fields(
                Txt("Name", i.Name, v => i.Name = v),
                Pick("Kind", [("pension", "Pension"), ("annuity", "Annuity"), ("rental", "Rental"), ("other", "Other")], i.Kind, v => i.Kind = v),
                e.Married ? Pick("Owner", Owners, i.Owner.ToString(Us), v => i.Owner = v == "1" ? 1 : 0) : null,
                Money("A year", i.Annual, v => i.Annual = v),
                Num("Starts at age", i.StartAge, v => i.StartAge = v, 0, 100, 1, null, 1),
                Num("Ends at age (0 = life)", i.EndAge, v => i.EndAge = v, 0, 110, 1, null, 1),
                Percent("Raise a year (%)", i.Cola, v => i.Cola = v, 0, 10, 0.25, "0 = flat in dollars (loses value to inflation)."),
                e.Married ? Percent("To survivor (%)", i.SurvivorPct, v => i.SurvivorPct = v, 0, 100, 5) : null,
                Chk("Taxable", i.Taxable, v => i.Taxable = v),
                Chk("Guaranteed", i.Guaranteed, v => i.Guaranteed = v, "Counts toward covering essential spending."),
                SQuiet("Remove", () => { e.Income.Remove(i); MarkDirty(); Draw(); }, ""));
            sp.Children.Add(new Border { Child = row, BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 4) });
        }
        sp.Children.Add(Actions(SSecondary("Add income", () => { e.Income.Add(new IncomeStream { Id = "in_" + Guid.NewGuid().ToString("N")[..10], Name = "Pension" }); MarkDirty(); Draw(); return Task.CompletedTask; }, "")));
        return sp;
    }

    private UIElement StrategyFields()
    {
        var s = _edit!.Strategy;
        return Fields(
            Pick("Withdrawal order", [("conventional", "Taxable → pre-tax → Roth"), ("proportional", "Proportional"), ("bracket", "Fill a bracket from pre-tax")], s.Withdrawal, v => s.Withdrawal = v, null, 260),
            Pick("Roth conversions", [("auto", "Best strategy (auto)"), ("none", "None"), ("bracket", "Fill a bracket"), ("irmaa", "Fill a bracket under IRMAA"), ("fixed", "Fixed amount")], s.RothConversion, v => s.RothConversion = v, null, 260),
            Pick("Conversion bracket", [("0.1", "10%"), ("0.12", "12%"), ("0.22", "22%"), ("0.24", "24%"), ("0.32", "32%"), ("0.35", "35%")], s.ConversionBracket.ToString("0.##", Us), v => s.ConversionBracket = double.TryParse(v, NumberStyles.Float, Us, out var cb) ? cb : 0.22),
            Money("Fixed conversion a year", s.ConversionAmount, v => s.ConversionAmount = v),
            Num("Highest IRMAA tier allowed", s.IrmaaMaxTier, v => s.IrmaaMaxTier = (int)v, 0, 5, 1, "0 = stay at the standard Medicare premium."),
            Chk("Spending guardrails", s.Guardrails, v => s.Guardrails = v, "Guyton-Klinger: trim discretionary spending 10% after bad markets, raise it after good ones."),
            Num("Cash bucket (years)", s.BucketYears, v => s.BucketYears = v, 0, 10, 0.5, "Years of the essential-spending gap held in cash / CDs once retired.", 1));
    }

    private UIElement AssumptionFields()
    {
        var a = _edit!.Assumptions;
        return new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Fields(
                    PercentOrDefault("Inflation (%)", a.Inflation, v => a.Inflation = v, 0, 12, "Blank = the table default (2.5%)."),
                    Percent("Return adjustment (pts)", a.ReturnAdjust, v => a.ReturnAdjust = v, -5, 5, 0.25, "Added to every asset class's expected return: -1 = one point lower."),
                    Percent("Heirs' tax rate (%)", a.HeirsTaxRate, v => a.HeirsTaxRate = v, 0, 50, 1, "Tax your heirs pay on inherited pre-tax money."),
                    Num("Stocks % at retirement", a.StockPctAtRetirement, v => a.StockPctAtRetirement = v, 0, 100, 5, "0 = keep each account's own mix."),
                    Num("Stocks % at 85", a.StockPctAt85, v => a.StockPctAt85 = v, 0, 100, 5),
                    Num("Monte Carlo futures", a.Paths, v => a.Paths = (int)v, 500, 20000, 500),
                    Chk("Fat-tailed returns", a.FatTails, v => a.FatTails = v, "Crashes happen more often than a bell curve says (recommended)."),
                    Pick("Headline model", [("parametric", "Parametric (forward-looking)"), ("historical", "Historical (1928–2025)")], a.Model, v => a.Model = v, null, 260)),
                Muted("Per-asset-class return overrides can be set by the agent or in the kiosk's profile file; they show on the Assumptions tab.", 12),
            },
        };
    }

    private UIElement GivingFields()
    {
        var g = _edit!.Giving;
        return Fields(
            Money("Charitable giving a year", g.Annual, v => g.Annual = v),
            Chk("Give from the IRA (QCDs) from 70½", g.UseQcd, v => g.UseQcd = v),
            Money("Other itemized deductions a year", g.OtherItemized, v => g.OtherItemized = v, "State and local taxes + mortgage interest + other (for the bunching / donor-advised fund analysis)."));
    }

    private UIElement EstateFields()
    {
        var es = _edit!.Estate;
        var sp = new StackPanel { Spacing = 10 };
        var today = DateOnly.FromDateTime(DateTime.Today);
        sp.Children.Add(Fields(
            DateBox("Beneficiaries reviewed", es.BeneficiariesReviewed, v => es.BeneficiariesReviewed = v),
            SSecondary("Reviewed today", () => { es.BeneficiariesReviewed = today; MarkDirty(); Draw(); return Task.CompletedTask; }, ""),
            DateBox("Will reviewed", es.WillReviewed, v => es.WillReviewed = v),
            SSecondary("Reviewed today", () => { es.WillReviewed = today; MarkDirty(); Draw(); return Task.CompletedTask; }, "")));
        sp.Children.Add(Fields(
            Chk("Revocable trust", es.HasTrust, v => es.HasTrust = v),
            Chk("Financial power of attorney", es.HasPoa, v => es.HasPoa = v),
            Chk("Healthcare directive", es.HasHealthcareDirective, v => es.HasHealthcareDirective = v),
            Money("Life insurance (death benefit)", es.LifeInsurance, v => es.LifeInsurance = v),
            Money("Legacy goal (today's $)", es.LegacyGoal, v => es.LegacyGoal = v)));
        return sp;
    }

    private UIElement ProblemsBox()
    {
        var problems = _edit!.Clone().Normalize();
        foreach (var p in People) if (p.BirthDate is { } b && p.RetireAge < (DateTime.Today - b.ToDateTime(TimeOnly.MinValue)).TotalDays / 365.25 - 1 && (p.Wages > 0 || p.BusinessIncome > 0))
            problems.Add($"{p.Name}'s retirement age is in the past but wages are entered.");
        problems.AddRange(_saveProblems);
        var sp = new StackPanel { Spacing = 4 };
        foreach (var p in problems.Distinct()) sp.Children.Add(new TextBlock { Text = "⚠ " + p, Foreground = Res("WarnBrush"), FontSize = 13, TextWrapping = TextWrapping.Wrap });
        return sp;
    }

    // ---- editor (every section, or one section opened from the "Improve your plan" checklist) ----

    private void DrawEditor()
    {
        var e = _edit!;
        _typedNumbers.Clear();
        var bar = new Grid { ColumnSpacing = 10 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var focus = _focusTitle is not null;
        var save = SPrimary(focus ? "Save and see my plan" : "Save profile", () => SaveProfileAsync(backToOverview: focus), "", 40);
        bar.Children.Add(save);
        if (!_dirty) { _dirtyText.Text = e.Updated is { } u ? $"Saved {u.ToLocalTime():MMM d, h:mm tt}" + (e.UpdatedBy is { Length: > 0 } by ? $" from the {by}" : "") : ""; _dirtyText.Foreground = Res("MutedText"); }
        var dirtyText = Muted(_dirtyText.Text, 13);
        dirtyText.Foreground = _dirtyText.Foreground;
        _dirtyText = dirtyText;
        _dirtyText.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_dirtyText, 1);
        bar.Children.Add(_dirtyText);
        var right = focus
            ? Row(
                SQuiet("Cancel", async () =>
                {
                    if (_dirty && !await ConfirmAsync("Discard changes?", "Your unsaved changes will be lost.", "Discard")) return;
                    _dirty = false; _edit = null; ClearFocus(); await EnsureProfileAsync(); Go("overview");
                }, ""),
                SQuiet("Show every section", () => { ClearFocus(); Draw(); }, ""))
            : Row(new UIElement[]
                {
                    SQuiet("Discard changes", async () =>
                    {
                        if (_dirty && !await ConfirmAsync("Discard changes?", "Your unsaved profile changes will be lost.", "Discard")) return;
                        _dirty = false; _edit = null; await EnsureProfileAsync(); Draw();
                    }, ""),
                }.Concat(State == "needsSetup" ? [SQuiet("Quick start instead", () => Go("overview"), "")] : Array.Empty<UIElement>()).ToArray());
        Grid.SetColumn(right, 2);
        bar.Children.Add(right);
        if (focus)
        {
            var head = new StackPanel { Spacing = 4 };
            head.Children.Add(Fluent.Eyebrow("Improve your plan"));
            head.Children.Add(Heading(_focusItemTitle ?? _focusTitle!, 18));
            head.Children.Add(Muted("Just this part of the profile. Save, and the plan recomputes with your real numbers; anything you leave keeps its estimate.", 13));
            head.Children.Add(bar);
            _body.Children.Add(Card(head));
        }
        else _body.Children.Add(Card(bar));
        if (KioskOffline) _body.Children.Add(Muted("Kiosk out of reach: saving keeps the profile on this PC and sends it when the kiosk is back.", 13));
        var problems = ProblemsBox();
        if (problems is StackPanel { Children.Count: > 0 }) _body.Children.Add(Card(problems));

        Section("Household", "Filing, names, birth dates, life expectancy", HouseholdFields);
        Section("Work & savings", "Retirement ages, pay and contributions", () => WorkFields(false));
        Section("Social Security", "Benefits at full retirement age and claiming ages", SsFields);
        Section("Spending & healthcare", $"{K(e.EssentialSpending)} essential + {K(e.DiscretionarySpending)} discretionary" + (e.Budget is not null ? " · from your budget" : ""), SpendingFields);
        if (e.Budget is not null) Section("Budget (year by year)", $"{e.Budget.Items.Count} items" + (e.Budget.Seeded && !e.Budget.Edited ? " · typical template, not edited yet" : ""), BudgetFields);
        Section("Medicare IRMAA lookback", e.PriorMagi.Count(m => m is not null && m.Magi > 0) is var nm and > 0 ? $"{nm} year{(nm == 1 ? "" : "s")} of MAGI entered" : "Last two years' MAGI not entered", IrmaaFields);
        Section("Goals", e.Goals.Count == 0 ? "None" : $"{e.Goals.Count} goal{(e.Goals.Count == 1 ? "" : "s")}", GoalFields);
        Section("Pensions & other income", e.Income.Count == 0 ? "None" : $"{e.Income.Count} stream{(e.Income.Count == 1 ? "" : "s")}", IncomeFields);
        var pfCount = Portfolios.Count;
        Section("Stocks accounts", pfCount == 0 ? "None in Stocks" : $"{pfCount} portfolio{(pfCount == 1 ? "" : "s")}" + (Portfolios.Any(p => p["linked"] is null) && !_open.Contains("Stocks accounts") ? " · types guessed from names" : ""), AccountFields);
        Section("Outside assets", e.OutsideAssets.Count == 0 ? "None" : $"{e.OutsideAssets.Count} asset{(e.OutsideAssets.Count == 1 ? "" : "s")}", OutsideAssetFields);
        Section("Liabilities", e.Liabilities.Count == 0 ? "None" : $"{e.Liabilities.Count} debt{(e.Liabilities.Count == 1 ? "" : "s")}", LiabilityFields);
        Section("Strategy", "Withdrawals, Roth conversions, guardrails, cash bucket", StrategyFields);
        Section("Assumptions", "Inflation, returns, glide path, simulation", AssumptionFields);
        Section("Giving", e.Giving.Annual > 0 ? $"{K(e.Giving.Annual)} a year" : "None", GivingFields);
        Section("Estate", e.Estate.BeneficiariesReviewed is { } br ? $"Beneficiaries reviewed {br:MMM d, yyyy}" : "Beneficiaries not reviewed yet", EstateFields);
    }

    private void Section(string title, string summary, Func<UIElement> build)
    {
        if (_focusTitle is not null && _focusTitle != title) return; // focus mode: only the section the checklist opened
        var header = new StackPanel { Spacing = 2, Padding = new Thickness(0, 6, 0, 6) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold });
        header.Children.Add(Muted(summary, 12));
        UIElement Build()
        {
            try { return build(); }
            catch (Exception e) { return new TextBlock { Text = $"⚠ Couldn't show {title}: {e.Message}", Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap }; }
        }
        if (_focusTitle is not null) _open.Add(title);
        var ex = new Expander
        {
            Header = header, IsExpanded = _open.Contains(title), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = _open.Contains(title) ? Build() : null,
        };
        if (_open.Contains(title)) _seen.Add(title);
        ex.Expanding += (_, _) => { _open.Add(title); _seen.Add(title); ex.Content ??= Build(); };
        ex.Collapsed += (_, _) => _open.Remove(title);
        _body.Children.Add(ex);
    }

    private async Task SaveProfileAsync(bool backToOverview)
    {
        if (_edit is null) return;
        CommitTypedNumbers();
        if (_edit.Primary.BirthDate is null)
        {
            _desk.Say("Enter your birth month and year before saving.", error: true);
            ClearFocus();
            _open.Add("Household"); Draw();
            var prim = _edit.Primary; Later(() => ShowBirthMissing(prim));
            return;
        }
        if (_edit.Married && _edit.Spouse?.BirthDate is null)
            _desk.Say("Saved without your spouse's birth date: the plan assumes age 55 until you add it.");
        var copy = _edit.Clone();
        var firstSetup = !copy.SetupDone;
        copy.SetupDone = true;
        if (copy.SetupMode.Length == 0) copy.SetupMode = "full";
        // The sections opened before saving (and the checklist item) count as entered.
        foreach (var t in _seen) foreach (var id in ItemsForSection(t)) QuickStart.Mark(copy, id, "done");
        if (!string.IsNullOrEmpty(_focusItem)) QuickStart.Mark(copy, _focusItem, "done");
        var body = new JsonObject { ["profile"] = JsonSerializer.SerializeToNode(copy, RetirementProfile.Json), ["device"] = "desk" };
        var r = await _desk.Send("/api/retirement/profile", body, "Retirement profile");
        if (!r.Accepted) return;
        _edit.SetupDone = true;
        var leave = backToOverview || firstSetup;
        if (r.Queued)
        {
            // Waiting in the outbox: keep the edits on screen (the cached profile is older), clear the dirty mark.
            _dirty = false;
            _pendingSave = true;
            _seen.Clear();
            if (leave) { ClearFocus(); _section = "overview"; }
            Draw();
            return;
        }
        _saveProblems = Arr(r.Body, "problems").Select(p => p is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
        _dirty = false;
        _seen.Clear();
        if (r.Ok) _desk.Say(_saveProblems.Count > 0 ? "Profile saved, with notes to check." : "Profile saved. Recomputing your plan…");
        if (leave) { ClearFocus(); _section = "overview"; }
        _pollUntil = DateTime.Now.AddMinutes(2);
        _edit = null; // reload what the kiosk stored (normalized)
        await RefreshAsync();
        if (_section == "profile" && _edit is null) await EnsureProfileAsync();
        Draw();
    }
}
