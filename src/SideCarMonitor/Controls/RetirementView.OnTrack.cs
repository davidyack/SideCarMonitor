using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SideCarTasks.Retirement;
using static SideCarMonitor.Controls.RetirementCharts;

namespace SideCarMonitor.Controls;

/// <summary>
/// "Get on track" on the Plan section, right under the success gauge (engine: SideCarTasks.Retirement.OnTrack, computed with
/// the plan off the UI thread): the target (70 / 80 / 90% or any level, saved to the profile), what success means, the
/// estimates to confirm first, what drives the number, the recommended balanced plan and each lever on its own. "Try it"
/// runs the lever as a what-if; "Make it my plan" (tap twice) writes it into the profile and recomputes. Every element is
/// built fresh on each draw.
/// </summary>
public sealed partial class RetirementView
{
    private readonly Dictionary<string, ScenarioResult> _tryResults = [];
    private readonly HashSet<string> _tryBusy = [];
    private readonly Dictionary<string, string> _tryErrors = [];
    private bool _showSuccessHelp;
    private bool _customTarget;
    private string? _onTrackNote;
    private DateTime _onTrackNoteAt;

    private UIElement OnTrackCard(PlanResult r)
    {
        var o = r.OnTrack;
        var s = RetirementCharts.Scale;
        if (!o.Available)
            return Card(Stack(Txt("Get on track", "FontTitle", bold: true), Muted("Working out what it takes to reach your target… (part of the full plan; a few seconds)", "FontBody")));
        if (_onTrackNote is not null && r.ComputedAt > _onTrackNoteAt) _onTrackNote = null;
        var accent = o.IsOnTrack ? Good : "#F59E0B";
        var c = Stack(Txt(o.IsOnTrack ? "On track" : "Get on track", "FontTitle", B(accent), bold: true));
        c.Children.Add(Txt(o.Headline));
        if (_onTrackNote is { } note) c.Children.Add(Txt(note, color: B(Mid)));

        // Target: 70 / 80 / 90 or the confidence you're comfortable with.
        var targets = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        targets.Children.Add(Muted("Target", "FontBody"));
        foreach (var t in new[] { 0.70, 0.80, 0.90 })
        {
            var tt = t;
            targets.Children.Add(Btn(P(t), Math.Abs(o.Target - t) < 0.005 && !_customTarget ? "TileCobalt" : "PanelBorder", () => SetTarget(tt)));
        }
        var isCustom = new[] { 0.70, 0.80, 0.90 }.All(t => Math.Abs(o.Target - t) >= 0.005);
        targets.Children.Add(Btn(isCustom ? $"My level: {P(o.Target)}" : "The confidence I'm comfortable with", isCustom || _customTarget ? "TileCobalt" : "PanelBorder", () => { _customTarget = !_customTarget; Render(); }));
        c.Children.Add(new ScrollViewer { Content = targets, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled });
        if (_customTarget)
        {
            var value = Txt(P(o.Target), bold: true);
            var pick = o.Target;
            var slider = new Slider { Minimum = 50, Maximum = 95, StepFrequency = 1, Value = Math.Round(o.Target * 100), MinHeight = Res<double>("TouchTarget"), IsThumbToolTipEnabled = false };
            slider.ValueChanged += (_, e) => { pick = e.NewValue / 100; value.Text = P(pick); };
            c.Children.Add(Stack(Muted("Drag to the success rate you'd be comfortable with, then save.", "FontBody"), slider,
                Columns(value, Btn("Save this target", "TileCobalt", () => { _customTarget = false; SetTarget(pick); }, ""))));
        }
        c.Children.Add(Btn(_showSuccessHelp ? "Hide: what does success mean?" : "What does success mean?", "PanelBorder", () => { _showSuccessHelp = !_showSuccessHelp; Render(); }, ""));
        if (_showSuccessHelp) c.Children.Add(Stack(Txt(o.WhatSuccessMeans), Muted(o.TargetNote, "FontBody")));

        if (o.IsOnTrack)
        {
            if (o.Caveat is { } cv0) c.Children.Add(CaveatBlock(cv0));
            c.Children.Add(Muted(o.Note, "FontBody"));
            return Card(c, accent);
        }

        // Confirm these first (before the levers when the estimates could move the answer a lot).
        if (o.Caveat is { ConfirmFirst: true } cv) c.Children.Add(CaveatBlock(cv));

        if (o.Diagnosis.Count > 0)
        {
            var d = Stack(Txt($"Why it's {P(o.Success)}", "FontTitle", bold: true));
            foreach (var x in o.Diagnosis) d.Children.Add(Stack(Txt(x.Title, bold: true), Muted(x.Detail, "FontBody")));
            c.Children.Add(Card(d));
        }

        if (o.Balanced is { } b)
        {
            var bc = Stack(Txt(b.Reaches ? "Recommended path" : "The gentler levers combined", "FontTitle", B(b.Reaches ? Good : Mid), bold: true));
            foreach (var step in b.Steps) bc.Children.Add(Txt("• " + step));
            bc.Children.Add(Txt($"Success about {P(b.Success)} ({Pts(b.Success - o.Success)})" + (b.Reaches ? "" : $" — short of {P(o.Target)}"), bold: true, color: B(SuccessColor(b.Success))));
            bc.Children.Add(Muted($"Median left at the end {T(b.MedianEndWealth)} · lifetime tax {M(b.LifetimeTax)} ({Signed(b.LifetimeTaxDelta)} vs now)", "FontBody"));
            bc.Children.Add(Muted("The smallest combination of small changes that gets there (each step weighed by how hard it is).", "FontCaption"));
            bc.Children.Add(LeverButtons("balanced", b.Changes, true, b.AdoptText));
            c.Children.Add(Card(bc, b.Reaches ? Good : Mid));
        }

        if (o.Caveat is { ConfirmFirst: false } cv2) c.Children.Add(CaveatBlock(cv2));

        c.Children.Add(Txt("Or one lever on its own", "FontTitle", bold: true));
        foreach (var l in o.Levers) c.Children.Add(LeverRow(l, o));
        c.Children.Add(Muted(o.Note, "FontCaption"));
        _ = s;
        return Card(c, accent);
    }

    private UIElement CaveatBlock(OnTrackCaveat cv)
    {
        var k = Stack(Txt(cv.ConfirmFirst ? "Confirm these first" : "Estimates in this answer", "FontTitle", B(Mid), bold: true), Txt(cv.Text));
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        foreach (var it in cv.Items)
        {
            var x = it;
            var btn = Btn($"Confirm {x.Label} ({P(x.Low)}–{P(x.High)})", "TileCobalt", () => OpenFocus(x.Section, x.Id, "Confirm " + x.Label), "");
            btn.Margin = new Thickness(0, 0, 8, 8);
            wrap.Children.Add(btn);
        }
        k.Children.Add(wrap);
        return Card(k, Mid);
    }

    private UIElement LeverRow(OnTrackLever l, OnTrackOut o)
    {
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Stack(Muted(l.Title, "FontBody"), Txt(l.Summary, bold: true)));
        var badge = Stack(Txt(P(l.Success), "FontTitle", B(SuccessColor(l.Success)), bold: true), Muted(Pts(l.SuccessDelta), "FontBody"));
        Grid.SetColumn(badge, 1);
        head.Children.Add(badge);
        var row = Stack(head);
        if (l.NotEnough) row.Children.Add(Txt("Not enough on its own", color: B(Bad)));
        if (l.Detail.Length > 0) row.Children.Add(Muted(l.Detail, "FontBody"));
        if (l.Options.Count > 1)
            row.Children.Add(Muted(string.Join(" · ", l.Options.Select(x => $"{x.Label} {P(x.Success)}{(x.Chosen ? " ✓" : "")}")), "FontBody"));
        if (!l.Changes.IsEmpty) row.Children.Add(LeverButtons(l.Id, l.Changes, l.CanAdopt, l.AdoptText));
        _ = o;
        return Card(row);
    }

    private UIElement LeverButtons(string id, ScenarioChanges changes, bool canAdopt, string adoptText)
    {
        var box = Stack();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn(_tryBusy.Contains(id) ? "Trying…" : "Try it", "PanelBorder", () => _ = TryLeverAsync(id, changes), ""));
        if (canAdopt)
        {
            var key = "adopt:" + id;
            var armed = _armed == key;
            buttons.Children.Add(Btn(armed ? "Tap again to make it your plan" : "Make it my plan", armed ? "TileAmber" : "TileCobalt", () =>
            {
                if (_armed != key)
                {
                    _armed = key;
                    var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                    t.Tick += (_, _) => { t.Stop(); if (_armed == key) { _armed = null; Render(); } };
                    t.Start();
                    Render();
                    return;
                }
                _armed = null;
                Adopt(changes, null);
            }, ""));
        }
        box.Children.Add(buttons);
        if (canAdopt && _armed == "adopt:" + id && adoptText.Length > 0) box.Children.Add(Txt(adoptText, color: B(Mid)));
        if (_tryErrors.TryGetValue(id, out var err)) box.Children.Add(Txt(err, color: B(Bad)));
        if (_tryResults.TryGetValue(id, out var w))
            box.Children.Add(Muted($"Tried on 2,000 futures: success {P(w.Success)} ({Pts(w.SuccessDelta)}) · sustainable spending {M(w.SustainableSpending)} ({Signed(w.SustainableDelta)}) · lifetime tax {Signed(w.LifetimeTaxDelta)}" + (w.RuinAge is { } ra ? $" · typical path runs out at {ra}" : ""), "FontBody"));
        return box;
    }

    private async Task TryLeverAsync(string id, ScenarioChanges changes)
    {
        if (_svc is null || !_tryBusy.Add(id)) return;
        _tryErrors.Remove(id);
        Render();
        try { _tryResults[id] = await _svc.WhatIfAsync(changes); }
        catch (Exception ex) { _tryErrors[id] = "Couldn't run that: " + ex.Message; }
        finally
        {
            _tryBusy.Remove(id);
            if (_section == "plan") Render();
        }
    }

    private void SetTarget(double target)
    {
        if (_svc is null) return;
        var err = _svc.Adopt(null, target, "kiosk");
        _onTrackNote = err ?? $"Target set to {P(target)}; the plan is recomputing (a few seconds).";
        _onTrackNoteAt = DateTime.Now;
        _tryResults.Clear();
        Render();
    }

    private void Adopt(ScenarioChanges changes, double? target)
    {
        if (_svc is null) return;
        var err = _svc.Adopt(changes, target, "kiosk");
        _onTrackNote = err ?? $"Saved to your plan ({changes.Describe()}); recomputing (a few seconds).";
        _onTrackNoteAt = DateTime.Now;
        _tryResults.Clear();
        Render();
    }
}
