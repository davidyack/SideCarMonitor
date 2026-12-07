using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>
/// The agent's retirement tools, answered by the kiosk (read-only, allowed in background turns):
/// retirement_summary(), retirement_scenario(changes) and retirement_actions(). Privacy: the agent never gets a total of
/// wealth (net worth, investable, account-type totals, projected wealth or legacy): the facts carry success rates,
/// ages, spending and income lines, taxes, conversion amounts, deltas and percentages only, and every text is passed
/// through <see cref="MonitorPrivacy.Redact"/> against the real totals as a backstop.
/// </summary>
public sealed class RetirementTools(RetirementService svc)
{
    public static readonly string[] Names = ["retirement_summary", "retirement_scenario", "retirement_actions"];
    public static bool Handles(string name) => Names.Contains(name);

    public async Task<object?> HandleAsync(AgentHost.ToolCall call)
    {
        if (!svc.HasProfile) return new { error = "No retirement profile yet: the user sets it up in Stocks > Retirement (kiosk, phone or desk)." };
        if (svc.Results is not { } r) return new { error = "The retirement plan is still being computed; try again in a minute." };
        try
        {
            return call.Name switch
            {
                "retirement_summary" => Redact(Facts(r, svc.Profile)),
                "retirement_actions" => Redact(new JsonObject
                {
                    ["recommendations"] = Recs(r),
                    ["actions"] = JsonSerializer.SerializeToNode(r.Actions, RetirementProfile.Json),
                    ["disclaimer"] = Planner.Disclaimer,
                }),
                "retirement_scenario" => Redact(await ScenarioAsync(call.Args as JsonObject ?? [])),
                _ => new { error = $"Unknown retirement tool '{call.Name}'." },
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
        {
            return new { error = ex.Message };
        }
    }

    private async Task<JsonNode> ScenarioAsync(JsonObject a)
    {
        // Accept either {changes: {...}} or the fields at the top level; changes may also be a JSON string.
        var changesNode = a["changes"] switch
        {
            JsonObject o => o,
            JsonValue v when v.TryGetValue<string>(out var s) && s.TrimStart().StartsWith('{') => JsonNode.Parse(s) as JsonObject,
            _ => a,
        };
        var c = ScenarioChanges.FromJson(changesNode);
        if (c.IsEmpty) throw new ArgumentException("No recognised changes. Use fields like retireAge, spouseRetireAge, spendingDelta, essential, discretionary, ssAge, spouseSsAge, returnAdjust, inflation, convertThisYear, convertEachYear, conversionStrategy, withdrawal, guardrails, bucketYears, oneTimeExpense, oneTimeYear, lifeExpectancy, stockPctAtRetirement.");
        var res = await svc.WhatIfAsync(c);
        return new JsonObject
        {
            ["scenario"] = res.Description,
            ["success"] = res.Success, ["successDelta"] = res.SuccessDelta,
            ["sustainableSpending80"] = res.SustainableSpending, ["sustainableSpendingDelta"] = res.SustainableDelta,
            ["lifetimeTaxDelta"] = res.LifetimeTaxDelta, ["lifetimeIrmaaDelta"] = res.LifetimeIrmaaDelta,
            ["afterTaxLegacyDelta"] = res.LegacyDelta, ["thisYearTaxDelta"] = res.ThisYearTaxDelta,
            ["runsOutAtAge"] = res.RuinAge is { } ra ? ra : null,
            ["notes"] = new JsonArray(res.Notes.Select(n => (JsonNode)n).ToArray()),
            ["units"] = "Dollars are today's dollars; deltas are changed plan minus current plan. Totals of wealth are never given.",
        };
    }

    private JsonNode Redact(JsonNode node)
    {
        var text = MonitorPrivacy.Redact(node.ToJsonString(), svc.SensitiveAmounts());
        return JsonNode.Parse(text)!;
    }

    private JsonNode Redact(object o) => Redact(JsonSerializer.SerializeToNode(o, RetirementProfile.Json)!);

    private static JsonArray Recs(PlanResult r) => new(r.Recommendations.Select(x => (JsonNode)new JsonObject
    {
        ["priority"] = x.Priority, ["category"] = x.Category, ["title"] = x.Title, ["detail"] = x.Detail,
        ["impact"] = x.Impact, ["impactLabel"] = x.ImpactLabel, ["consult"] = x.Consult, ["deadline"] = x.Deadline,
    }).ToArray());

    /// <summary>The plan's facts with no wealth totals (for the summary tool and the advisor report).</summary>
    public static JsonObject Facts(PlanResult r, RetirementProfile p)
    {
        var h = r.Headline;
        var people = new JsonArray(r.Household.People.Select(x => (JsonNode)new JsonObject
        {
            ["name"] = x.Name, ["age"] = x.Age, ["retireAge"] = x.RetireAge, ["ssClaimAge"] = x.ClaimAge, ["fullRetirementAge"] = x.FraAge,
            ["ssMonthlyAtFra"] = x.Pia, ["ssEstimated"] = x.PiaEstimated, ["rmdStartAge"] = x.RmdAge, ["planToAge"] = x.LifeExpectancy,
        }).ToArray());
        var firstRetired = r.Years.FirstOrDefault(y => y.Wages + y.Business == 0);
        return new JsonObject
        {
            ["computedAt"] = r.ComputedAt.ToString("yyyy-MM-dd HH:mm"),
            ["household"] = new JsonObject { ["married"] = r.Household.Married, ["state"] = r.Household.State, ["people"] = people, ["planYears"] = $"{r.Household.StartYear}-{r.Household.EndYear}" },
            ["headline"] = new JsonObject
            {
                ["successProbability"] = h.Success, ["rangeAcrossReturnModels"] = $"{h.SuccessLow:P0}-{h.SuccessHigh:P0}", ["samplingErrorPlusMinus"] = h.SamplingError,
                ["parametric"] = h.ParametricSuccess, ["historicalBlockBootstrap"] = h.HistoricalSuccess,
                ["paths"] = h.Paths, ["verdict"] = h.Verdict, ["canRetireAnswer"] = h.CanRetireAnswer, ["earliestRetireAgeAt85pct"] = h.EarliestRetireAge,
                ["plannedSpending"] = h.CurrentSpending, ["essentialSpending"] = p.EssentialSpending, ["discretionarySpending"] = p.DiscretionarySpending,
                ["sustainableSpending80pct"] = h.SustainableSpending80, ["sustainableSpending90pct"] = h.SustainableSpending90,
                ["guaranteedIncome"] = h.GuaranteedIncome, ["essentialNeedInclHealthcare"] = h.EssentialNeed, ["essentialCoveredByGuaranteedPct"] = h.EssentialCoveredPct,
                ["lifetimeTax"] = h.LifetimeTax, ["lifetimeIrmaa"] = h.LifetimeIrmaa, ["effectiveTaxRate"] = h.EffectiveTaxRate,
            },
            ["dataWarnings"] = new JsonArray(h.Warnings.Select(x => (JsonNode)x).ToArray()),
            ["thisYearByDec31"] = new JsonObject
            {
                ["year"] = r.ThisYear.Year, ["daysLeft"] = r.ThisYear.DaysLeft, ["rothConversion"] = r.ThisYear.RothConversion, ["conversionTax"] = r.ThisYear.ConversionTax,
                ["conversionTaxRate"] = r.ThisYear.ConversionRate, ["rmdWholeYear"] = r.ThisYear.Rmd, ["qcd"] = r.ThisYear.Qcd, ["zeroPctGainRoom"] = r.ThisYear.GainHarvestRoom,
                ["taxableIncome"] = r.ThisYear.TaxableIncome, ["magi"] = r.ThisYear.Magi, ["trueMarginalRate"] = r.ThisYear.MarginalRate, ["bracket"] = r.ThisYear.Bracket,
                ["irmaaHeadroom"] = r.ThisYear.IrmaaHeadroom, ["notes"] = new JsonArray(r.ThisYear.Notes.Select(n => (JsonNode)n).ToArray()),
            },
            ["rollingHistoricalPeriods"] = new JsonObject
            {
                ["periods"] = r.Rolling.Periods, ["survived"] = r.Rolling.Survived, ["successRate"] = r.Rolling.SuccessRate, ["startYears"] = $"{r.Rolling.FirstStart}-{r.Rolling.LastStart}",
                ["worst"] = new JsonArray(r.Rolling.Worst.Select(w => (JsonNode)new JsonObject { ["startYear"] = w.StartYear, ["survives"] = w.Survives, ["runsOutAtAge"] = w.RuinAge }).ToArray()),
                ["note"] = r.Rolling.Note,
            },
            ["accountMix"] = new JsonArray(r.Buckets.Select(b => (JsonNode)new JsonObject { ["type"] = b.Label, ["pctOfInvestable"] = b.Pct }).ToArray()),
            ["allocation"] = JsonSerializer.SerializeToNode(new { r.Allocation.Us, r.Allocation.Intl, r.Allocation.Bonds, r.Allocation.Cash, r.Allocation.Note }, RetirementProfile.Json),
            ["firstRetiredYear"] = firstRetired is null ? null : JsonSerializer.SerializeToNode(new
            {
                firstRetired.Year, firstRetired.SsPrimary, firstRetired.SsSpouse, firstRetired.Pensions, firstRetired.Rmd, firstRetired.WdTaxable, firstRetired.WdPretax,
                firstRetired.WdRoth, firstRetired.Conversion, firstRetired.Spending, firstRetired.Healthcare, firstRetired.Tax,
            }, RetirementProfile.Json),
            ["socialSecurity"] = new JsonObject
            {
                ["current"] = $"{r.SocialSecurity.CurrentPrimary:0.#}" + (r.Household.Married ? $" / {r.SocialSecurity.CurrentSpouse:0.#}" : ""),
                ["best"] = $"{r.SocialSecurity.BestPrimary:0}" + (r.Household.Married ? $" / {r.SocialSecurity.BestSpouse:0}" : ""),
                ["bestAfterTaxGainOverPlan"] = r.SocialSecurity.BestGain,
                ["notes"] = new JsonArray(r.SocialSecurity.Notes.Select(n => (JsonNode)n).ToArray()),
            },
            ["rothConversions"] = new JsonObject
            {
                ["recommended"] = r.Roth.Recommended, ["window"] = r.Roth.Window, ["thisYearAmount"] = r.Roth.ThisYearAmount, ["thisYearTax"] = r.Roth.ThisYearTax, ["thisYearTaxRate"] = r.Roth.ThisYearRate,
                ["strategies"] = new JsonArray(r.Roth.Strategies.Select(s => (JsonNode)new JsonObject
                {
                    ["id"] = s.Id, ["name"] = s.Name, ["totalConverted"] = s.TotalConverted, ["lifetimeTax"] = s.LifetimeTax, ["irmaa"] = s.LifetimeIrmaa,
                    ["heirsTax"] = s.HeirsTax, ["afterTaxLegacyVsNoConversion"] = s.LegacyDelta, ["success"] = s.Success,
                }).ToArray()),
                ["plan"] = JsonSerializer.SerializeToNode(r.Roth.Plan.Take(15), RetirementProfile.Json),
            },
            ["withdrawalOrder"] = new JsonArray(r.Withdrawal.Select(w => (JsonNode)new JsonObject { ["id"] = w.Id, ["name"] = w.Name, ["success"] = w.Success, ["lifetimeTax"] = w.LifetimeTax, ["afterTaxLegacyDelta"] = w.LegacyDelta }).ToArray()),
            ["withdrawalRecommended"] = r.WithdrawalRecommended,
            ["guardrails"] = JsonSerializer.SerializeToNode(r.Guardrails, RetirementProfile.Json),
            ["bucket"] = new JsonObject { ["years"] = r.Bucket.Years, ["coveredYearsNow"] = r.Bucket.CoveredYears, ["successWith"] = r.Bucket.SuccessWith, ["successWithout"] = r.Bucket.SuccessWithout, ["rule"] = r.Bucket.RefillRule },
            ["stressTests"] = new JsonArray(r.Stress.Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["success"] = s.Success, ["survivesDeterministic"] = s.Survives, ["runsOutAtAge"] = s.RuinAge }).ToArray()),
            ["rmds"] = JsonSerializer.SerializeToNode(r.Rmds.Take(6), RetirementProfile.Json),
            ["taxLossHarvest"] = JsonSerializer.SerializeToNode(r.TaxLoss.Take(8).Select(t => new { t.Symbol, t.Account, t.Loss, t.TaxValue, t.WashSaleRisk }), RetirementProfile.Json),
            ["zeroPctGainRoom"] = JsonSerializer.SerializeToNode(r.GainHarvest.Take(5), RetirementProfile.Json),
            ["giving"] = JsonSerializer.SerializeToNode(r.Giving, RetirementProfile.Json),
            ["businessPlans"] = JsonSerializer.SerializeToNode(r.BusinessPlans, RetirementProfile.Json),
            ["hsa"] = JsonSerializer.SerializeToNode(r.Hsa, RetirementProfile.Json),
            ["medicare"] = JsonSerializer.SerializeToNode(r.Medicare, RetirementProfile.Json),
            ["insurance"] = new JsonObject { ["ltcThreeYearCostToday"] = r.Insurance.LtcThreeYearCost, ["successWithLtc"] = r.Insurance.LtcSuccess, ["selfInsureLtc"] = r.Insurance.SelfInsureLtc, ["notes"] = new JsonArray(r.Insurance.Notes.Select(n => (JsonNode)n).ToArray()) },
            ["estate"] = new JsonObject
            {
                ["belowFederalExemption"] = r.Estate.BelowExemption, ["heirsTaxOnInheritedIras"] = r.Estate.InheritedIraTax, ["rothShareAtEnd"] = r.Estate.RothShare,
                ["checklist"] = new JsonArray(r.Estate.Checklist.Select(c => (JsonNode)new JsonObject { ["item"] = c.Item, ["done"] = c.Done, ["note"] = c.Note }).ToArray()),
                ["notes"] = new JsonArray(r.Estate.Notes.Select(n => (JsonNode)n).ToArray()),
            },
            ["recommendations"] = Recs(r),
            ["actions"] = JsonSerializer.SerializeToNode(r.Actions, RetirementProfile.Json),
            ["assumptions"] = new JsonObject
            {
                ["inflation"] = r.Assumptions.Inflation, ["healthcareInflation"] = r.Assumptions.HealthcareInflation, ["returnAdjust"] = r.Assumptions.ReturnAdjust,
                ["classes"] = JsonSerializer.SerializeToNode(r.Assumptions.Classes, RetirementProfile.Json), ["tablesYear"] = r.Assumptions.TablesYear,
                ["notes"] = new JsonArray(r.Assumptions.Notes.Select(n => (JsonNode)n).ToArray()),
            },
            ["problems"] = new JsonArray(r.Problems.Select(x => (JsonNode)x).ToArray()),
            ["units"] = "Today's dollars a year unless noted. Totals of wealth (net worth, account totals, projected wealth, legacy) are deliberately left out and must never be stated.",
        };
    }
}
