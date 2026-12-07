using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using SideCarTasks.Retirement;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// "Get on track" on the desk's Overview, right under the success gauge (engine: SideCarTasks.Retirement.OnTrack, computed
/// with the plan on the kiosk): the target (70 / 80 / 90% or your own level, saved through the outbox), what success means,
/// the estimates to confirm first, what drives the number, the recommended balanced plan and each lever alone. "Try it" is a
/// live what-if (POST /api/retirement/whatif); "Make it my plan" confirms, then POST /api/retirement/adopt through the
/// outbox. Elements are built fresh on every draw.
/// </summary>
public sealed partial class RetirementView
{
    private readonly Dictionary<string, ScenarioResult> _tryOut = [];
    private readonly Dictionary<string, string> _tryErr = [];
    private readonly HashSet<string> _tryRunning = [];
    private bool _successHelp;
    private bool _ownTarget;

    private UIElement OnTrackSection(PlanResult r)
    {
        var o = r.OnTrack;
        if (!o.Available)
            return Sec("Get on track", "Worked out with the full plan on the kiosk; it appears after the next recompute.");
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(new TextBlock { Text = o.Headline, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });

        // Target.
        var targets = new List<UIElement> { Muted("Target", 13) };
        var custom = new[] { 0.70, 0.80, 0.90 }.All(t => Math.Abs(o.Target - t) >= 0.005);
        foreach (var t in new[] { 0.70, 0.80, 0.90 })
        {
            var tt = t;
            var chosen = Math.Abs(o.Target - t) < 0.005;
            targets.Add(chosen ? SPrimary(P(t), () => Task.CompletedTask) : SSecondary(P(t), () => SetTargetAsync(tt)));
        }
        targets.Add(custom ? SPrimary($"My level: {P(o.Target)}", () => { _ownTarget = !_ownTarget; Draw(); return Task.CompletedTask; })
            : SQuiet("The confidence I'm comfortable with…", () => { _ownTarget = !_ownTarget; Draw(); }));
        targets.Add(SQuiet(_successHelp ? "Hide: what does success mean?" : "What does success mean?", () => { _successHelp = !_successHelp; Draw(); }));
        sp.Children.Add(Actions(targets.ToArray()));
        if (_ownTarget)
        {
            var pick = o.Target;
            var value = new TextBlock { Text = P(pick), FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var slider = new Slider { Minimum = 50, Maximum = 95, StepFrequency = 1, Value = Math.Round(o.Target * 100), Width = 320 };
            slider.ValueChanged += (_, e) => { pick = e.NewValue / 100; value.Text = P(pick); };
            sp.Children.Add(Actions(slider, value, SPrimary("Save this target", () => { _ownTarget = false; return SetTargetAsync(pick); })));
        }
        if (_successHelp) sp.Children.Add(Body(o.WhatSuccessMeans + " " + o.TargetNote, 13));

        if (o.IsOnTrack)
        {
            if (o.Caveat is { } c0) sp.Children.Add(CaveatCard(c0));
            sp.Children.Add(Muted(o.Note, 12));
            return Sec("On track", null, sp);
        }

        if (o.Caveat is { ConfirmFirst: true } cv) sp.Children.Add(CaveatCard(cv));

        if (o.Diagnosis.Count > 0)
        {
            var d = new StackPanel { Spacing = 6 };
            d.Children.Add(Heading($"Why it's {P(o.Success)}", 15));
            foreach (var x in o.Diagnosis)
            {
                d.Children.Add(new TextBlock { Text = x.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                d.Children.Add(Body(x.Detail, 13));
            }
            var dc = Card(d);
            dc.Padding = new Thickness(14, 10, 14, 12);
            sp.Children.Add(dc);
        }

        if (o.Balanced is { } b)
        {
            var bs = new StackPanel { Spacing = 6 };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            head.Children.Add(Heading(b.Reaches ? "Recommended path" : "The gentler levers combined", 16));
            head.Children.Add(Badge($"{P(b.Success)} · {Pts(b.Success - o.Success)}", RetCharts.Ink, RetCharts.StatusFor(b.Success)));
            bs.Children.Add(head);
            bs.Children.Add(Bullets(b.Steps, 14));
            bs.Children.Add(Muted($"Median left at the end {TotFull(b.MedianEndWealth)} · lifetime tax {M(b.LifetimeTax)} ({Dm(b.LifetimeTaxDelta)} vs now)" + (b.Reaches ? "" : $" · short of {P(o.Target)}"), 12));
            bs.Children.Add(Muted("The smallest combination of small changes that gets there, each step weighed by how hard it is.", 12));
            bs.Children.Add(LeverActions("balanced", b.Changes, true, b.AdoptText, "the balanced plan"));
            var bc = Card(bs);
            bc.BorderBrush = b.Reaches ? RetCharts.Good : RetCharts.Warning;
            bc.BorderThickness = new Thickness(2);
            bc.Padding = new Thickness(16, 12, 16, 14);
            sp.Children.Add(bc);
        }

        if (o.Caveat is { ConfirmFirst: false } cv2) sp.Children.Add(CaveatCard(cv2));

        sp.Children.Add(Heading("Or one lever on its own", 15));
        foreach (var l in o.Levers)
        {
            var row = new StackPanel { Spacing = 4 };
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(Muted(l.Title, 12));
            left.Children.Add(new TextBlock { Text = l.Summary, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            g.Children.Add(left);
            var right = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(new TextBlock { Text = P(l.Success), FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = RetCharts.StatusFor(l.Success), HorizontalAlignment = HorizontalAlignment.Right });
            right.Children.Add(Muted(Pts(l.SuccessDelta), 12));
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            row.Children.Add(g);
            if (l.NotEnough) row.Children.Add(Badge("Not enough on its own", RetCharts.Ink, RetCharts.Red));
            if (l.Detail.Length > 0) row.Children.Add(Body(l.Detail, 13));
            if (l.Options.Count > 1) row.Children.Add(Muted(string.Join(" · ", l.Options.Select(x => $"{x.Label} {P(x.Success)}{(x.Chosen ? " ✓" : "")}")), 12));
            if (!l.Changes.IsEmpty) row.Children.Add(LeverActions(l.Id, l.Changes, l.CanAdopt, l.AdoptText, l.Title.ToLowerInvariant()));
            var card = Card(row);
            card.Padding = new Thickness(14, 10, 14, 12);
            sp.Children.Add(card);
        }
        sp.Children.Add(Muted(o.Note, 12));
        return Sec("Get on track", $"What it takes to reach your {P(o.Target)} target.", sp);
    }

    private UIElement CaveatCard(OnTrackCaveat cv)
    {
        var k = new StackPanel { Spacing = 6 };
        k.Children.Add(Heading(cv.ConfirmFirst ? "Confirm these first" : "Estimates in this answer", 15));
        k.Children.Add(Body(cv.Text, 13));
        k.Children.Add(Actions(cv.Items.Select(x => (UIElement)SSecondary($"Confirm {x.Label} ({P(x.Low)}–{P(x.High)})",
            () => { OpenFocus(x.Section, x.Id, "Confirm " + x.Label); return Task.CompletedTask; }, "")).ToArray()));
        var c = Card(k);
        c.BorderBrush = RetCharts.Warning;
        c.BorderThickness = new Thickness(2);
        c.Padding = new Thickness(14, 10, 14, 12);
        return c;
    }

    private UIElement LeverActions(string id, ScenarioChanges changes, bool canAdopt, string adoptText, string what)
    {
        var sp = new StackPanel { Spacing = 4 };
        var buttons = new List<UIElement> { SSecondary(_tryRunning.Contains(id) ? "Trying…" : "Try it", () => TryAsync(id, changes), "") };
        if (canAdopt) buttons.Add(SPrimary("Make it my plan", () => AdoptAsync(changes, adoptText, what)));
        sp.Children.Add(Actions(buttons.ToArray()));
        if (_tryErr.TryGetValue(id, out var e)) sp.Children.Add(new TextBlock { Text = e, FontSize = 13, Foreground = RetCharts.Red, TextWrapping = TextWrapping.Wrap });
        if (_tryOut.TryGetValue(id, out var w))
            sp.Children.Add(Muted($"Tried on 2,000 futures: success {P(w.Success)} ({Pts(w.SuccessDelta)}) · sustainable spending {M(w.SustainableSpending)} ({Dm(w.SustainableDelta)}) · lifetime tax {Dm(w.LifetimeTaxDelta)}"
                + (w.RuinAge is { } ra ? $" · typical path runs out at {ra}" : ""), 12));
        return sp;
    }

    private async Task TryAsync(string id, ScenarioChanges changes)
    {
        if (!_tryRunning.Add(id)) return;
        _tryErr.Remove(id);
        Draw();
        try
        {
            var body = new JsonObject { ["changes"] = JsonSerializer.SerializeToNode(changes, RetirementProfile.Json) };
            var (status, res) = await _desk.Client.PostOnceAsync("/api/retirement/whatif", body, TimeSpan.FromSeconds(60));
            if (status is >= 200 and < 300 && res is JsonObject o && Sanitize(JsonSerializer.Deserialize<ScenarioResult>(o.ToJsonString(), J)) is { } w) _tryOut[id] = w;
            else _tryErr[id] = Str(res, "error") ?? $"The kiosk refused it (HTTP {status}).";
        }
        catch (KioskOfflineException) { _tryErr[id] = "Kiosk out of reach: Try it runs live on the kiosk."; }
        catch (TimeoutException) { _tryErr[id] = "The kiosk didn't answer in time."; }
        catch (Exception ex) { _tryErr[id] = ex.Message; }
        finally { _tryRunning.Remove(id); Draw(); }
    }

    private async Task AdoptAsync(ScenarioChanges changes, string adoptText, string what)
    {
        if (!await ConfirmAsync("Make it my plan?", (adoptText.Length > 0 ? adoptText : changes.Describe()) + "\n\nThis updates your retirement profile; the plan recomputes on the kiosk.", "Make it my plan")) return;
        var body = new JsonObject { ["changes"] = JsonSerializer.SerializeToNode(changes, RetirementProfile.Json), ["device"] = "desk" };
        var r = await _desk.Send("/api/retirement/adopt", body, "Make it my plan", DoneText(what));
        if (!r.Accepted) return;
        _tryOut.Clear();
        _pollUntil = DateTime.Now.AddMinutes(2);
        _edit = null;
        await RefreshAsync();
    }

    private static string DoneText(string what) => $"Saved {what} to your plan. Recomputing…";

    private async Task SetTargetAsync(double target)
    {
        var body = new JsonObject { ["targetSuccess"] = Math.Round(target, 2), ["device"] = "desk" };
        var r = await _desk.Send("/api/retirement/adopt", body, "Target", $"Target set to {P(target)}. Recomputing…");
        if (!r.Accepted) return;
        _tryOut.Clear();
        _pollUntil = DateTime.Now.AddMinutes(2);
        await RefreshAsync();
    }
}
