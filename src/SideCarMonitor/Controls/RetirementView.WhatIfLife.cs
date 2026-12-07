using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Controls;

/// <summary>
/// The What if section's two life-event groups, each collapsed by default: Disability (per person still working: on / off,
/// the onset age and an optional disability-insurance benefit) and Care at home (who, start age, years, hours a week, the
/// hourly rate with the CareScout default shown, one-time home changes). They set fields of the same ScenarioChanges the
/// sliders use, so the existing what-if run (on the same futures) does the work; "Try it" runs it now. Touch sized.
/// </summary>
public sealed partial class RetirementView
{
    private bool _disabilityOpen, _careOpen;

    private static int AgeNow(PersonProfile x) => DateTime.Now.Year - (x.BirthDate?.Year ?? DateTime.Now.Year - 55);
    private static bool StillWorking(PersonProfile x) => x.Wages + x.BusinessIncome > 0 && AgeNow(x) < x.RetireAge;
    private static string Who(PersonProfile x, int i) => string.IsNullOrWhiteSpace(x.Name) ? (i == 0 ? "You" : "Spouse") : x.Name;

    private void RunWhatIfNow() { _whatIfTimer.Stop(); _ = RunWhatIfAsync(); }

    private UIElement WhatIfDisability(RetirementProfile p)
    {
        var box = Stack(Btn((_disabilityOpen ? "▾  " : "▸  ") + "Disability", _disabilityOpen ? "TileCobalt" : "PanelBorder", () => { _disabilityOpen = !_disabilityOpen; Render(); }));
        if (!_disabilityOpen) return box;
        box.Children.Add(Muted("If someone still working became disabled: pay and savings stop, SSDI starts after 5 months at the full benefit (no early reduction), Medicare 24 months after that."));
        var any = false;
        for (var i = 0; i < 2; i++)
        {
            var x = i == 0 ? p.Primary : p.Married ? p.Spouse : null;
            if (x is null || !StillWorking(x)) continue;
            any = true;
            var who = i;
            var name = Who(x, i);
            var age = (i == 0 ? _whatIf.DisabledAge : _whatIf.SpouseDisabledAge);
            var lo = AgeNow(x) + 1;
            var hi = (int)Math.Ceiling(Math.Min(x.RetireAge, SocialSecurity.FraMonths(x.BirthDate?.Year ?? DateTime.Now.Year - 55) / 12.0)) - 1;
            if (hi < lo) { box.Children.Add(Muted($"{name} retires within a year: nothing to model.")); continue; }
            box.Children.Add(Btn(age is null ? $"{name}: off (tap to try)" : $"{name}: on", age is null ? "PanelBorder" : "TileCobalt", () =>
            {
                SetDisabled(who, age is null ? Math.Clamp(Math.Round((lo + hi) / 2.0), lo, hi) : null);
                Render();
                RunWhatIfNow();
            }));
            if (age is { } a)
            {
                box.Children.Add(SliderRow($"{name} disabled at", a, lo, hi, 1, v => $"{v:0}", v => SetDisabled(who, v)));
                var ltd = (who == 0 ? _whatIf.DisabilityInsuranceMonthly : _whatIf.SpouseDisabilityInsuranceMonthly) ?? 0;
                box.Children.Add(SliderRow("Disability insurance a month (after any SSDI offset)", ltd, 0, 15000, 250, v => v > 0 ? M(v) : "none",
                    v => { if (who == 0) _whatIf.DisabilityInsuranceMonthly = v > 0 ? v : null; else _whatIf.SpouseDisabilityInsuranceMonthly = v > 0 ? v : null; }));
            }
        }
        if (!any) box.Children.Add(Muted("Nobody in the plan is still working with pay, so there's nothing to model."));
        else box.Children.Add(Btn("Try it", "TileTeal", RunWhatIfNow));
        return box;
    }

    private void SetDisabled(int who, double? age)
    {
        if (who == 0) { _whatIf.DisabledAge = age; if (age is null) _whatIf.DisabilityInsuranceMonthly = null; }
        else { _whatIf.SpouseDisabledAge = age; if (age is null) _whatIf.SpouseDisabilityInsuranceMonthly = null; }
    }

    private UIElement WhatIfCare(RetirementProfile p)
    {
        var box = Stack(Btn((_careOpen ? "▾  " : "▸  ") + "Care at home", _careOpen ? "TileCobalt" : "PanelBorder", () => { _careOpen = !_careOpen; Render(); }));
        if (!_careOpen) return box;
        var rate = HomeCareChange.DefaultHourly(DateTime.Now.Year);
        box.Children.Add(Muted($"A home health aide for one or both of you, paid from the plan less any long-term-care policy. Default rate {M2(rate)}/hour (CareScout Colorado median, 44 h/week), rising with healthcare costs."));
        var c = _whatIf.HomeCare;
        box.Children.Add(Btn(c is null ? "Off (tap to try)" : "On", c is null ? "PanelBorder" : "TileCobalt", () =>
        {
            _whatIf.HomeCare = c is null ? new HomeCareChange { Person = 0, StartAge = Math.Max(82, AgeNow(p.Primary) + 1), Years = 4 } : null;
            Render();
            RunWhatIfNow();
        }));
        if (c is null) return box;
        if (p.Married)
            box.Children.Add(Choice("Who", c.Person.ToString(), [("0", Who(p.Primary, 0)), ("1", Who(p.Spouse!, 1)), ("2", "Both")], v => { c.Person = int.Parse(v); Render(); RunWhatIfNow(); }));
        var minAge = Math.Max(55, AgeNow(p.Primary) + 1);
        box.Children.Add(SliderRow(c.Person == 2 ? "Starting at each person's age" : "Starting at age", Math.Max(c.StartAge, minAge), minAge, 100, 1, v => $"{v:0}", v => c.StartAge = (int)v));
        box.Children.Add(SliderRow("For", c.Years, 1, 10, 1, v => $"{v:0} year{(v == 1 ? "" : "s")}", v => c.Years = (int)v));
        box.Children.Add(SliderRow("Hours a week", c.Hours, 4, 168, 4, v => $"{v:0} h", v => c.HoursPerWeek = v));
        box.Children.Add(SliderRow("Cost an hour", c.HourlyCost ?? rate, 15, 100, 1, v => M2(v) + (c.HourlyCost is null && Math.Abs(v - rate) < 0.5 ? " (default)" : ""), v => c.HourlyCost = Math.Abs(v - rate) < 0.5 ? null : v));
        box.Children.Add(SliderRow("Home changes (one time)", c.HomeMods ?? 0, 0, 150000, 2500, v => v > 0 ? M(v) : "none", v => c.HomeMods = v > 0 ? v : null));
        var annual = c.Annual(DateTime.Now.Year);
        box.Children.Add(Muted($"About {M(annual)} a year in today's dollars." + (p.Healthcare.LtcPolicyDaily > 0 ? $" Your policy pays up to {M(p.Healthcare.LtcPolicyDaily * 365)} a year of it." : " No long-term-care policy in the profile.")));
        box.Children.Add(Btn("Try it", "TileTeal", RunWhatIfNow));
        return box;
    }

    private static string M2(double v) => "$" + v.ToString(v >= 100 ? "N0" : "0.00", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The disability and home-care figures under the what-if result.</summary>
    private void WhatIfLifeResults(ScenarioResult w, StackPanel res)
    {
        if (w.Disability is { } d)
        {
            res.Children.Add(Txt("Disability", bold: true));
            foreach (var x in d.People)
                res.Children.Add(Muted($"{x.Name}: disabled at {x.OnsetAge:0.#} ({x.OnsetYear}). SSDI {M(x.SsdiMonthly)}/month from {x.SsdiStartAge:0.#} ({x.SsdiStartYear}), the same amount after full retirement age, vs {M(x.PlannedMonthly)} planned at {x.PlannedClaimAge:0.#}. Medicare from {x.MedicareStartAge:0.#} ({x.MedicareStartYear}).", "FontBody"));
            res.Children.Add(Delta("Pay lost", M(d.PayLost), 0, ""));
            res.Children.Add(Delta("Savings that stop", M(d.ContributionsLost), 0, ""));
            res.Children.Add(Delta("Income gap until planned retirement", M(d.IncomeGap), 0, ""));
            res.Children.Add(Delta("Lifetime Social Security", "", d.LifetimeSsDelta, Signed(d.LifetimeSsDelta)));
            res.Children.Add(Delta("Lifetime healthcare", "", -d.HealthcareDelta, Signed(d.HealthcareDelta)));
        }
        if (w.HomeCare is { } h)
        {
            res.Children.Add(Txt("Care at home", bold: true));
            res.Children.Add(Muted($"{h.HoursPerWeek:0} h/week at {M2(h.HourlyRate)}/hour ({(h.DefaultRate ? "CareScout Colorado median" : "as entered")}): about {M(h.AnnualCost)} a year to start.", "FontBody"));
            res.Children.Add(Delta("Total care cost", M(h.TotalCost), 0, ""));
            if (h.PolicyPaid > 0) res.Children.Add(Delta($"Policy pays ({M(h.PolicyDaily)}/day)", M(h.PolicyPaid), 0, $"≈ {h.YearsCoveredByPolicy:0.#} of {h.CareYears:0.#} years"));
            res.Children.Add(Delta("Paid from the plan", M(h.OutOfPocket + h.HomeMods), 0, h.HomeMods > 0 ? $"incl. {M(h.HomeMods)} home changes" : ""));
            if (h.WorstYear > 0) res.Children.Add(Delta($"Worst year ({h.WorstYearYear})", M(h.WorstYear), 0, ""));
        }
    }
}
