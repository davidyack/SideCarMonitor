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
    public static readonly string[] Names = ["retirement_summary", "retirement_scenario", "retirement_actions", "retirement_social_security", "retirement_get_on_track", "retirement_budget"];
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
                "retirement_social_security" => Redact(await SocialSecurityAsync(r, call.Args as JsonObject ?? [])),
                "retirement_get_on_track" => Redact(OnTrackFacts(r.OnTrack)),
                "retirement_budget" => Redact(BudgetFacts(r, svc.Profile)),
                _ => new { error = $"Unknown retirement tool '{call.Name}'." },
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or JsonException)
        {
            return new { error = ex.Message };
        }
    }

    /// <summary>retirement_budget(): the year-by-year budget (items, life stages, yearly required / discretionary totals).
    /// Spending only, never wealth.</summary>
    private static JsonNode BudgetFacts(PlanResult r, RetirementProfile p)
    {
        if (r.Budget is not { } b)
            return new JsonObject
            {
                ["mode"] = "simple",
                ["essentialSpending"] = p.EssentialSpending, ["discretionarySpending"] = p.DiscretionarySpending,
                ["discretionaryDeclineAfter75"] = p.DiscretionaryDeclineAfter75, ["survivorSpendingShare"] = p.SurvivorSpendingPct,
                ["note"] = "No year-by-year budget: the plan uses two flat numbers (today's dollars). The user can switch to a budget in Stocks > Retirement > Spending (Simple | Budget).",
            };
        var years = new JsonArray();
        for (var t = 0; t < b.Years.Length; t++)
            years.Add(new JsonObject { ["year"] = b.Years[t], ["olderAge"] = b.Ages[t], ["required"] = b.Essential[t], ["discretionary"] = b.Discretionary[t], ["total"] = b.Total[t] });
        var items = new JsonArray();
        foreach (var row in b.Items)
        {
            var src = p.Budget?.Items.FirstOrDefault(i => i.Id == row.Id);
            items.Add(new JsonObject
            {
                ["name"] = row.Name, ["category"] = row.Category, ["required"] = row.Essential, ["inflation"] = row.Inflation,
                ["firstYear"] = row.Amounts.Length > 0 ? row.Amounts[0] : 0, ["timeline"] = row.Summary, ["survivorShare"] = row.SurvivorShare,
                ["repeats"] = src?.Repeat is { } rp ? $"{rp.Amount:0} every {rp.EveryYears} years" : null,
                ["overriddenYears"] = new JsonArray(row.OverrideYears.Select(y => (JsonNode)y).ToArray()),
            });
        }
        return new JsonObject
        {
            ["mode"] = "budget",
            ["seededFromTemplate"] = b.Seeded, ["editedSinceSeeded"] = b.Edited,
            ["items"] = items, ["years"] = years,
            ["units"] = "Today's dollars a year. Health items grow with healthcare inflation in the plan; health insurance, Medicare and mortgage payments are modeled outside the budget. Life-stage ages are the older person's.",
        };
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
        if (c.IsEmpty) throw new ArgumentException("No recognised changes. Use fields like retireAge, spouseRetireAge, spendingDelta, essential, discretionary, ssAge, spouseSsAge, returnAdjust, inflation, convertThisYear, convertEachYear, conversionStrategy, withdrawal, guardrails, bucketYears, oneTimeExpense, oneTimeYear, lifeExpectancy, stockPctAtRetirement, extraSavings, partTimeIncome, partTimeYears, sellHomeYear, downsizePct, annuityAmount, disabledAge, spouseDisabledAge, disabilityInsuranceMonthly, spouseDisabilityInsuranceMonthly, homeCare {person: 0|1|2, startAge, years, hoursPerWeek, hourlyCost, homeMods, policyDaily}.");
        var res = await svc.WhatIfAsync(c);
        JsonObject? disability = res.Disability is { } d ? new JsonObject
        {
            ["people"] = new JsonArray(d.People.Select(x => (JsonNode)new JsonObject
            {
                ["name"] = x.Name, ["onsetAge"] = x.OnsetAge, ["onsetYear"] = x.OnsetYear, ["ssdiStartAge"] = x.SsdiStartAge, ["ssdiStartYear"] = x.SsdiStartYear,
                ["ssdiMonthlyTodayDollars"] = x.SsdiMonthly, ["plannedMonthlyAtPlannedClaimAge"] = x.PlannedMonthly, ["plannedClaimAge"] = x.PlannedClaimAge,
                ["fullRetirementAge"] = x.FraAge, ["medicareStartAge"] = x.MedicareStartAge, ["medicareStartYear"] = x.MedicareStartYear,
                ["plannedRetireAge"] = x.PlannedRetireAge, ["benefitNote"] = x.PiaNote,
            }).ToArray()),
            ["incomeGapUntilPlannedRetirement"] = d.IncomeGap, ["payLost"] = d.PayLost, ["savingsContributionsLost"] = d.ContributionsLost,
            ["lifetimeSocialSecurityDelta"] = d.LifetimeSsDelta, ["lifetimeHealthcareDelta"] = d.HealthcareDelta,
        } : null;
        JsonObject? care = res.HomeCare is { } h ? new JsonObject
        {
            ["hourlyRate"] = h.HourlyRate, ["rateSource"] = h.RateSource, ["hoursPerWeek"] = h.HoursPerWeek, ["firstYearCost"] = h.AnnualCost,
            ["totalCareCost"] = h.TotalCost, ["policyPaid"] = h.PolicyPaid, ["paidFromPlan"] = h.OutOfPocket, ["homeChanges"] = h.HomeMods,
            ["careYears"] = h.CareYears, ["yearsCoveredByPolicy"] = h.YearsCoveredByPolicy, ["policyDaily"] = h.PolicyDaily,
            ["worstYearFromPlan"] = h.WorstYear, ["worstYear"] = h.WorstYearYear,
        } : null;
        return new JsonObject
        {
            ["disability"] = disability,
            ["homeCare"] = care,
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

    /// <summary>retirement_social_security(personAges?): the claiming comparison; with "68" or "68/66" also that choice
    /// through the full plan (success and tax deltas vs the planned ages, never wealth totals).</summary>
    private async Task<JsonNode> SocialSecurityAsync(PlanResult r, JsonObject a)
    {
        var node = SsFacts(r.SsDecision);
        var text = a["personAges"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : a["personAges"]?.ToJsonString().Trim('"');
        if (!string.IsNullOrWhiteSpace(text))
        {
            var parts = text.Split(['/', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(x => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToList();
            if (parts.Count == 0 || parts.Any(x => !double.IsFinite(x) || x < 62 || x > 70)) throw new ArgumentException("personAges takes claiming ages 62-70, e.g. \"68\" or \"68/66\" (you / spouse).");
            var (o, planned) = await svc.SsEvaluateAsync(parts[0], parts.Count > 1 ? parts[1] : null);
            node["evaluated"] = new JsonObject
            {
                ["ages"] = o.Label, ["success"] = o.Success, ["successDeltaVsPlanned"] = o.SuccessDelta, ["plannedAges"] = planned.Label, ["plannedSuccess"] = planned.Success,
                ["lifetimeTaxDelta"] = o.LifetimeTax - planned.LifetimeTax, ["lifetimeIrmaaDelta"] = o.LifetimeIrmaa - planned.LifetimeIrmaa, ["irmaaYears"] = o.IrmaaYears,
                ["lifetimeBenefits"] = o.LifetimeBenefits, ["bridgeYears"] = o.BridgeYears, ["bridgePctOfPortfolio"] = o.BridgePct, ["bridgeWithdrawals"] = o.BridgeWithdrawals,
                ["bridgeConversionRoom"] = o.BridgeRoom, ["survives2000Start"] = o.Survives2000, ["lifeTableWeightedBenefitsDelta"] = o.ExpectedBenefits - planned.ExpectedBenefits,
                ["afterTaxLegacyDelta"] = o.LegacyDelta - planned.LegacyDelta, ["paths"] = 1000,
            };
        }
        return node;
    }

    /// <summary>The claiming decision without wealth totals (per-benefit amounts, percentages and deltas only).</summary>
    public static JsonObject SsFacts(SsDecision d)
    {
        if (!d.Available) return new JsonObject { ["available"] = false, ["headline"] = d.Headline };
        JsonArray Arr<T>(IEnumerable<T> xs, Func<T, JsonNode?> f) => new(xs.Select(f).ToArray());
        return new JsonObject
        {
            ["available"] = true,
            ["headline"] = d.Headline,
            ["people"] = Arr(d.People, x => new JsonObject
            {
                ["name"] = x.Name, ["age"] = x.Age, ["fullRetirementAge"] = x.FraAge, ["monthlyAtFra"] = x.Pia, ["benefitSource"] = x.PiaSourceLabel,
                ["sourceNotes"] = Arr(x.PiaNotes, n => n), ["spousalOnly"] = x.SpousalOnly, ["health"] = x.Health, ["medianLifespanLifeTable"] = x.MedianLifespan,
                ["alreadyClaimed"] = x.AlreadyClaimed, ["plannedAge"] = x.PlannedAge,
                ["monthlyByAge"] = Arr(x.Table, t => new JsonObject { ["age"] = t.Label, ["todayDollars"] = t.MonthlyToday, ["firstCheckNominal"] = t.MonthlyNominal, ["factor"] = t.Factor }),
                ["breakevens"] = Arr(x.Breakevens, b => new JsonObject { ["early"] = b.Early, ["late"] = b.Late, ["real"] = b.Real, ["nominal"] = b.Nominal, ["afterTax"] = b.AfterTax, ["discounted"] = b.Discounted, ["chanceLivePastReal"] = b.ChancePastReal }),
                ["longevity"] = Arr(x.Longevity, l => new JsonObject { ["claim"] = l.Label, ["deathAges"] = Arr(x.DeathAges, a => a), ["valueAtDeath"] = Arr(l.ValueAtDeath, v => v), ["lifeTableWeighted"] = l.Expected, ["best"] = l.Best }),
                ["waitWinsIfLivePast"] = x.WaitWinsPast, ["chanceLivePast"] = x.ChanceLivePastWaitWins, ["delayStopsPayingAboveRealYield"] = x.BreakevenRealYield,
                ["earningsTest"] = x.EarningsTest is { } et ? JsonSerializer.SerializeToNode(et, RetirementProfile.Json) : null,
                ["claimAndInvest"] = x.ClaimAndInvest is { } ci ? JsonSerializer.SerializeToNode(ci, RetirementProfile.Json) : null,
                ["recommendation"] = JsonSerializer.SerializeToNode(x.Recommendation, RetirementProfile.Json),
                ["claimNowOrWaitAYear"] = x.NowVsWait?.Answer,
                ["decisionDates"] = Arr(x.Dates, dd => new JsonObject { ["label"] = dd.Label, ["date"] = dd.Date }),
            }),
            ["couple"] = d.Couple is { } c ? new JsonObject
            {
                ["survivorIfHigherEarnerDiesAt80"] = Arr(c.Survivor, s => new JsonObject { ["higherEarnerClaims"] = s.Label, ["widowMonthly"] = s.WidowMonthly, ["recommended"] = s.Recommended }),
                ["spousal"] = c.Spousal?.Note, ["notes"] = Arr(c.Notes, n => n),
            } : null,
            ["planImpact"] = Arr(d.PlanGrid, o => new JsonObject
            {
                ["ages"] = o.Label, ["success"] = o.Success, ["successDeltaVsPlanned"] = o.SuccessDelta, ["lifetimeTax"] = o.LifetimeTax, ["lifetimeIrmaa"] = o.LifetimeIrmaa,
                ["irmaaYears"] = o.IrmaaYears, ["bridgeYears"] = o.BridgeYears, ["bridgePctOfPortfolio"] = o.BridgePct, ["bridgeConversionRoom"] = o.BridgeRoom,
                ["survives2000Start"] = o.Survives2000, ["lifeTableWeightedBenefits"] = o.ExpectedBenefits, ["afterTaxLegacyDelta"] = o.LegacyDelta,
                ["recommended"] = o.Recommended, ["planned"] = o.Planned,
            }),
            ["planImpactNote"] = d.PlanNote,
            ["assumptions"] = JsonSerializer.SerializeToNode(d.Assumptions, RetirementProfile.Json),
            ["notes"] = Arr(d.Notes, n => n),
            ["units"] = "Monthly benefits in today's dollars unless 'nominal'. Lifetime values are discounted at the real rate. Wealth totals are never given.",
        };
    }

    /// <summary>"Get on track" without wealth totals: the target, the diagnosis, the caveat, each lever (value, success,
    /// whether it reaches the target alone, the what-if to run) and the balanced plan (success and lifetime tax change, no
    /// ending wealth).</summary>
    public static JsonObject OnTrackFacts(OnTrackOut o)
    {
        if (!o.Available) return new JsonObject { ["available"] = false, ["note"] = "Not computed yet (the plan recomputes in full shortly)." };
        JsonArray Arr<T>(IEnumerable<T> xs, Func<T, JsonNode?> f) => new(xs.Select(f).ToArray());
        return new JsonObject
        {
            ["available"] = true,
            ["target"] = o.Target, ["success"] = o.Success, ["onTrack"] = o.IsOnTrack, ["headline"] = o.Headline,
            ["whatSuccessMeans"] = o.WhatSuccessMeans, ["targetNote"] = o.TargetNote,
            ["spendingRoomAtTarget"] = o.SpendingRoom,
            ["confirmFirst"] = o.Caveat is { } c ? new JsonObject
            {
                ["confirmBeforeActing"] = c.ConfirmFirst, ["text"] = c.Text, ["successLow"] = c.Low, ["successHigh"] = c.High,
                ["estimates"] = Arr(c.Items, i => new JsonObject { ["input"] = i.Label, ["successLow"] = i.Low, ["successHigh"] = i.High }),
            } : null,
            ["diagnosis"] = Arr(o.Diagnosis, d => new JsonObject { ["title"] = d.Title, ["detail"] = d.Detail }),
            ["levers"] = Arr(o.Levers, l => new JsonObject
            {
                ["id"] = l.Id, ["lever"] = l.Title, ["what"] = l.Summary, ["detail"] = l.Detail, ["reachesTargetAlone"] = l.Reaches,
                ["success"] = l.Success, ["successDelta"] = l.SuccessDelta, ["amount"] = l.Amount, ["unit"] = l.Unit, ["pain"] = l.Pain,
                ["options"] = Arr(l.Options, x => new JsonObject { ["option"] = x.Label, ["success"] = x.Success, ["chosen"] = x.Chosen }),
                ["whatIf"] = JsonSerializer.SerializeToNode(l.Changes, RetirementProfile.Json),
            }),
            ["balancedPlan"] = o.Balanced is { } b ? new JsonObject
            {
                ["steps"] = Arr(b.Steps, x => x), ["reachesTarget"] = b.Reaches, ["success"] = b.Success, ["pain"] = b.Pain,
                ["lifetimeTax"] = b.LifetimeTax, ["lifetimeTaxDelta"] = b.LifetimeTaxDelta,
                ["whatIf"] = JsonSerializer.SerializeToNode(b.Changes, RetirementProfile.Json),
            } : null,
            ["paths"] = o.Paths, ["precisionPlusMinus"] = o.Precision, ["note"] = o.Note,
            ["units"] = "Success rates 0-1 on the headline's scale; dollars are today's dollars a year unless noted. Wealth totals are never given. The user can apply a lever with 'Make it my plan' in Stocks > Retirement > Plan; you can't change the plan.",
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
        ["impact"] = x.Impact, ["impactLabel"] = x.ImpactLabel, ["deadline"] = x.Deadline,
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
            // How much is real vs assumed, and the next inputs worth adding (no amounts that are wealth totals).
            ["accuracy"] = new JsonObject
            {
                ["score"] = r.Accuracy.Score, ["level"] = r.Accuracy.Level, ["summary"] = r.Accuracy.Summary,
                ["nextInputs"] = new JsonArray(r.Accuracy.Items.Take(5).Select(i => (JsonNode)new JsonObject { ["title"] = i.Title, ["impact"] = i.Impact }).ToArray()),
                ["assumed"] = new JsonArray(r.Accuracy.Assumptions.Take(12).Select(a => (JsonNode)$"{a.Label}: {a.Value} ({a.Source})").ToArray()),
            },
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
            ["allocation"] = JsonSerializer.SerializeToNode(new { r.Allocation.Us, r.Allocation.Intl, r.Allocation.Bonds, r.Allocation.Cash, r.Allocation.Note,
                r.Allocation.TargetStocks, r.Allocation.TargetBonds, r.Allocation.TargetCash, r.Allocation.TargetLine, r.Allocation.CurrentLine,
                sharedWith = "Stocks Concerns use this same target and household mix; the tax-loss candidates are the same rules too." }, RetirementProfile.Json),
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
            ["socialSecurityDecision"] = SsFacts(r.SsDecision),
            ["getOnTrack"] = OnTrackFacts(r.OnTrack),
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
            ["bucket"] = new JsonObject { ["years"] = r.Bucket.Years, ["coveredYearsNow"] = r.Bucket.CoveredYears, ["appliesNow"] = r.Bucket.Active, ["startsYear"] = r.Bucket.StartYear,
                ["targetPctOfInvestable"] = r.Allocation.CashBasis == "bucket" ? r.Allocation.TargetCash : null, ["successWith"] = r.Bucket.SuccessWith, ["successWithout"] = r.Bucket.SuccessWithout, ["rule"] = r.Bucket.RefillRule },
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
