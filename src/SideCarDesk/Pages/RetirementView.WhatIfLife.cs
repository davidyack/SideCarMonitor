using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SideCarTasks.Retirement;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The desk What-if's two life-event groups, collapsed by default: Disability (per person still working: a switch, the
/// onset age and an optional disability-insurance benefit) and Care at home (who, start age, years, hours a week, the hourly
/// rate with the CareScout default shown, one-time home changes). Their fields go into the same live what-if request
/// (POST /api/retirement/whatif); "Try it" runs it now. Number boxes use Num / Money (typed text read on every keystroke)
/// without marking the profile unsaved; anything that changes which fields show redraws through Later(). Built fresh on
/// every draw.
/// </summary>
public sealed partial class RetirementView
{
    private readonly double?[] _wDisAge = new double?[2];
    private readonly double[] _wLtd = new double[2];
    private HomeCareChange? _wCare;
    private bool _wDisOpen, _wCareOpen;

    private void ResetLifeWhatIfs() { _wDisAge[0] = _wDisAge[1] = null; _wLtd[0] = _wLtd[1] = 0; _wCare = null; }

    private void AddLifeChanges(JsonObject c)
    {
        if (_wDisAge[0] is { } a0) { c["disabledAge"] = a0; if (_wLtd[0] > 0) c["disabilityInsuranceMonthly"] = _wLtd[0]; }
        if (P1 is not null && _wDisAge[1] is { } a1) { c["spouseDisabledAge"] = a1; if (_wLtd[1] > 0) c["spouseDisabilityInsuranceMonthly"] = _wLtd[1]; }
        if (_wCare is { } h)
        {
            var o = new JsonObject { ["person"] = P1 is null ? 0 : h.Person, ["startAge"] = h.StartAge, ["years"] = h.YearsClamped, ["hoursPerWeek"] = h.Hours };
            if (h.HourlyCost is { } rate) o["hourlyCost"] = rate;
            if (h.HomeMods is { } m && m > 0) o["homeMods"] = m;
            c["homeCare"] = o;
        }
    }

    private void KickWhatIf() { _whatIfTimer.Stop(); _whatIfTimer.Start(); }

    private UIElement LifeWhatIfs()
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };

        // ---- Disability ----
        var dis = new StackPanel { Spacing = 8 };
        dis.Children.Add(Muted("If someone still working became disabled: pay and savings stop, SSDI starts after 5 months at the full benefit (no early reduction), Medicare 24 months after that.", 12));
        var any = false;
        foreach (var (i, x) in new[] { (0, P0), (1, P1) })
        {
            if (x is null || !x.Working) continue;
            any = true;
            var who = i;
            var lo = x.Age + 1;
            var hi = (int)Math.Ceiling(Math.Min(x.RetireAge, x.FraAge)) - 1;
            if (hi < lo) { dis.Children.Add(Muted($"{x.Name} retires within a year: nothing to model.", 12)); continue; }
            var sw = new ToggleSwitch { Header = $"{x.Name} becomes disabled", IsOn = _wDisAge[who] is not null, OnContent = "On", OffContent = "Off" };
            sw.Toggled += (_, _) =>
            {
                _wDisAge[who] = sw.IsOn ? Math.Clamp(Math.Round((lo + hi) / 2.0), lo, hi) : null;
                if (!sw.IsOn) _wLtd[who] = 0;
                KickWhatIf();
                Later(Draw);
            };
            dis.Children.Add(sw);
            if (_wDisAge[who] is { } a)
            {
                dis.Children.Add(Num($"At age ({lo}–{hi})", a, v => { _wDisAge[who] = v; KickWhatIf(); }, lo, hi, 1, $"{x.Name} stops working at this age; SSDI starts 5 months later.", 0, profile: false));
                dis.Children.Add(Num("Disability insurance a month", _wLtd[who], v => { _wLtd[who] = v; KickWhatIf(); }, 0, 50000, 250,
                    "A private long-term-disability benefit (what it pays after any Social Security offset), today's dollars; taxable, level until 65. 0 = none.", 0, profile: false));
            }
        }
        if (!any) dis.Children.Add(Muted("Nobody in the plan is still working with pay, so there's nothing to model.", 12));
        else dis.Children.Add(Actions(SPrimary("Try it", RunWhatIfAsync, "")));
        panel.Children.Add(Group("Disability", dis, _wDisOpen, v => _wDisOpen = v));

        // ---- Care at home ----
        var care = new StackPanel { Spacing = 8 };
        var rate = HomeCareChange.DefaultHourly(DateTime.Now.Year);
        care.Children.Add(Muted($"A home health aide for one or both of you, paid from the plan less any long-term-care policy. Default rate ${rate:0.00}/hour (CareScout Colorado median, 44 h/week), rising with healthcare costs.", 12));
        var on = new ToggleSwitch { Header = "Care at home", IsOn = _wCare is not null, OnContent = "On", OffContent = "Off" };
        on.Toggled += (_, _) =>
        {
            _wCare = on.IsOn ? new HomeCareChange { Person = 0, StartAge = Math.Max(82, (P0?.Age ?? 60) + 1), Years = 4 } : null;
            KickWhatIf();
            Later(Draw);
        };
        care.Children.Add(on);
        if (_wCare is { } h)
        {
            if (P1 is not null)
            {
                var whoBox = new ComboBox { Header = "Who", Width = FieldWidth, ItemsSource = new[] { P0?.Name ?? "You", P1.Name, "Both" }, SelectedIndex = Math.Clamp(h.Person, 0, 2) };
                whoBox.SelectionChanged += (_, _) => { if (whoBox.SelectedIndex >= 0) { h.Person = whoBox.SelectedIndex; KickWhatIf(); } };
                care.Children.Add(whoBox);
            }
            care.Children.Add(Num(h.Person == 2 ? "Starting at each person's age" : "Starting at age", h.StartAge, v => { h.StartAge = (int)v; KickWhatIf(); }, 50, 105, 1, null, 0, profile: false));
            care.Children.Add(Num("For (years, 1–10)", h.YearsClamped, v => { h.Years = (int)v; KickWhatIf(); }, 1, 10, 1, null, 0, profile: false));
            care.Children.Add(Num("Hours a week", h.Hours, v => { h.HoursPerWeek = v; KickWhatIf(); }, 1, 168, 4, "44 is a full-time aide (CareScout's basis); 168 is round the clock.", 0, profile: false));
            care.Children.Add(Num($"Cost an hour (default ${rate:0.00})", h.HourlyCost ?? Math.Round(rate, 2), v => { h.HourlyCost = Math.Abs(v - rate) < 0.01 ? null : v; KickWhatIf(); }, 5, 300, 1,
                "Today's dollars; leave the default for Colorado's median home-health-aide rate.", 2, profile: false));
            care.Children.Add(Num("Home changes (one time)", h.HomeMods ?? 0, v => { h.HomeMods = v > 0 ? v : null; KickWhatIf(); }, 0, 1_000_000, 1000, "Ramps, a bathroom, a stair lift (today's dollars).", 0, profile: false));
            care.Children.Add(Muted($"About {M(h.Annual(DateTime.Now.Year))} a year in today's dollars, less any long-term-care policy in the profile.", 12));
            care.Children.Add(Actions(SPrimary("Try it", RunWhatIfAsync, "")));
        }
        panel.Children.Add(Group("Care at home", care, _wCareOpen, v => _wCareOpen = v));
        return panel;
    }

    private static Expander Group(string title, UIElement content, bool open, Action<bool> remember)
    {
        var e = new Expander
        {
            Header = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold }, Content = content, IsExpanded = open,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        e.Expanding += (_, _) => remember(true);
        e.Collapsed += (_, _) => remember(false);
        return e;
    }

    /// <summary>The disability and home-care figures under the what-if result.</summary>
    private void DrawLifeResults(ScenarioResult w)
    {
        if (_wOut is null) return;
        if (w.Disability is { } d)
        {
            var lines = d.People.Select(x =>
                $"{x.Name}: disabled at {Age(x.OnsetAge)} ({x.OnsetYear}). SSDI {M(x.SsdiMonthly)}/month from {Age(x.SsdiStartAge)} ({x.SsdiStartYear}), the same amount after full retirement age, vs {M(x.PlannedMonthly)} planned at {Age(x.PlannedClaimAge)}. Medicare from {Age(x.MedicareStartAge)} ({x.MedicareStartYear}).").ToList();
            _wOut.Children.Add(Sec("Disability", null,
                Bullets(lines),
                Tiles(
                    Kpi("Pay lost", K(d.PayLost), "wages and business income, today's $", null, null, 200),
                    Kpi("Savings that stop", K(d.ContributionsLost), "401(k), IRA, HSA, match", null, null, 200),
                    Kpi("Income gap", K(d.IncomeGap), "until the planned retirement, after SSDI", null, null, 200),
                    Kpi("Lifetime Social Security", Dm(d.LifetimeSsDelta), null, null, null, 200),
                    Kpi("Lifetime healthcare", Dm(d.HealthcareDelta), "pre-Medicare cover, then Medicare early", null, null, 200))));
        }
        if (w.HomeCare is { } h)
        {
            _wOut.Children.Add(Sec("Care at home", $"{h.HoursPerWeek:0} h/week at ${h.HourlyRate:0.00}/hour ({(h.DefaultRate ? "CareScout Colorado median" : "as entered")}): about {M(h.AnnualCost)} a year to start.",
                Tiles(
                    Kpi("Total care cost", K(h.TotalCost), $"{h.CareYears:0.#} years of care, today's $", null, null, 200),
                    h.PolicyPaid > 0 ? Kpi("Policy pays", K(h.PolicyPaid), $"≈ {h.YearsCoveredByPolicy:0.#} of {h.CareYears:0.#} years ({M(h.PolicyDaily)}/day)", null, null, 200) : null,
                    Kpi("Paid from the plan", K(h.OutOfPocket + h.HomeMods), h.HomeMods > 0 ? $"incl. {K(h.HomeMods)} home changes" : null, null, null, 200),
                    h.WorstYear > 0 ? Kpi("Worst year", K(h.WorstYear), h.WorstYearYear.ToString(Us), null, null, 200) : null)));
        }
    }
}
