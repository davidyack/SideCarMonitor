# Retirement planner

A retirement plan for the household (the user is the advisor and makes every decision), built from the Stocks portfolios plus what you enter, on the
kiosk, desk and phone/tablet. It lives in the Stocks page's **Retirement** tab.

> Planning analysis from your inputs and stated assumptions: estimates, with tax rules simplified. Nothing is executed.
> (`Planner.Disclaimer`; every screen and the report show it. Nothing in the plan, the report, the cards or the agent's
> answers tells the user to consult a CPA, attorney or financial advisor: the user is the advisor.)

## Pieces

| Part | Where |
|---|---|
| Tables (tax, Medicare, RMD, Colorado, LTC, capital markets, history) | `src/SideCarTasks/RetirementTables/*.json`, `history-returns.csv` (embedded) |
| Engine (pure, unit tested) | `src/SideCarTasks/Retirement/` |
| Tests | `tests/SideCarTasks.Tests/RetirementTests.cs` (+ `RetirementOnTrackTests.cs`, `RetirementAccuracyTests.cs`, ...) |
| Get on track (solver) | `src/SideCarTasks/Retirement/OnTrack.cs`; views kiosk `Controls/RetirementView.OnTrack.cs`, desk `Pages/RetirementView.OnTrack.cs`, phone `ui/RetirementOnTrack.kt` |
| Kiosk service (profile store, results cache, advisor report, Workstream cards, agent tools) | `src/SideCarMonitor/Services/RetirementService.cs`, `RetirementAdvisor.cs`, `RetirementTools.cs` |
| Gateway | `src/SideCarMonitor/Services/Gateway.Retirement.cs` |
| Kiosk UI | `src/SideCarMonitor/Controls/RetirementView.cs` (+ `.Start.cs`: Quick start, accuracy checklist) |
| Desk UI | `src/SideCarDesk/Pages/RetirementView.cs` (+ `.Start.cs`) |
| Phone/tablet UI | `android/app/src/main/kotlin/app/sidecarmonitor/ui/RetirementScreen.kt` (+ `RetirementStart.kt`) |
| Year-by-year budget | engine `src/SideCarTasks/Retirement/Budget.cs`, template `RetirementTables/budget-template.json`; editors kiosk `Controls/RetirementView.Budget.cs`, desk `Pages/RetirementView.Budget.cs`, phone `ui/RetirementEditor.kt` (`BudgetSection`) |
| Export to Excel (desk) | model `src/SideCarTasks/Retirement/Workbook.cs` (tested in `RetirementWorkbookTests.cs`), writer `src/SideCarDesk/Services/XlsxWriter.cs` (ClosedXML 0.105, MIT), button `Pages/RetirementView.Export.cs` |

Data (never committed): profile `%APPDATA%\SideCarMonitor\retirement-profile.json`; results cache
`%LOCALAPPDATA%\SideCarMonitor\retirement-results.json`; advisor report `%APPDATA%\SideCarMonitor\retirement-report.json`;
card state `%LOCALAPPDATA%\SideCarMonitor\retirement-cards.json`.

## Methods

**Projection** (`Projection.Run`): one call simulates one life, year by year from this calendar year until the last
person reaches their life expectancy (default 95; the longevity test uses 100). Cash flows happen at the start of each
year, then the accounts grow. **The first year is only the rest of this calendar year** (`Household.FirstYearFraction`,
e.g. 26/365 on Dec 6): wages, contributions, Social Security, spending, healthcare, debt payments, the RMD share and
growth are prorated (one-off goals and sales are not), but the tax year is whole: tax is figured on the full year's
income (portfolio draws annualized) and the year-0 tax cash flow is the prorated regular tax plus the full tax of the
one-off items (a conversion, a sale). `thisYear` reports what has to happen by Dec 31 on the full year's income.

- Work: wages and business (self-employment) profit, in today's dollars with an optional real raise, until each
  person's retirement age (partial first year from the birth month). 401(k) deferrals (pre-tax / Roth split), employer
  match, IRA, HSA, business-plan and taxable savings come out of pay. HSA contributions stop when Medicare starts: at 65,
  or, when working past 65 on an employer plan (`employerCoverage`), 6 months before Part A starts (it's backdated up
  to 6 months, never before 65; claiming Social Security from 65 starts Part A), prorated by month. Payroll tax on each
  person's wages; self-employment tax on business profit (half deductible); the 0.9% additional Medicare tax on the
  couple's combined wages over $250k ($200k single) plus SE earnings over the threshold left after wages (Form 8959;
  not indexed). Leftover pay is assumed spent unless `strategy.saveSurplus`.
- Social Security: PIA at full retirement age (`SsInputs.Resolve`, in this order: an earnings record of 10+ years →
  AIME from the top 35 years indexed by the national average wage index of the year you turn 60, capped at each year's
  taxable maximum, divided by 420, then 90/32/15% across the eligibility year's bend points, rounded down to the dime,
  COLAs from the eligibility year; future earnings at current pay until the retirement age, so "stop working at X" is
  exact; younger than 62 in the latest AWI year → indexed to the latest AWI with the bend points it sets, a today's-
  dollars figure like SSA's calculators. Else the statement's amounts at 62 / FRA / 70 / any age, each turned into a
  PIA with the reduction / credit factors, the FRA figure first, else the median; amounts implying PIAs more than 4%
  apart are flagged, and a record that disagrees with the statement by 5%+ is flagged. Else `ssPia` typed in. Else a
  rough estimate from current wages over 35 years, flagged in `headline.warnings`), adjusted for claiming age (5/9% a month for 36 months early then 5/12%; 2/3% a month delayed credit to 70),
  spousal excess (50% of the other's PIA less your own, 25/36% then 5/12% a month early, no delayed credits; it starts
  at the later of your own filing and the worker's and is reduced for your age then; a spouse with no work record —
  PIA 0 — gets it alone) and the survivor benefit after a death (POMS RS 00615.320: 100% of the deceased's PIA, plus
  delayed credits if they claimed late or died after FRA unclaimed, reduced for the survivor's age to 71.5% at 60, and
  only then capped by the widow(er)'s limit — the larger of the deceased's reduced benefit and 82.5% of PIA — when the
  deceased claimed early). Benefits rise with inflation (COLA). **Earnings test** (20 CFR 404.415-.435): before the FRA
  year $1 withheld per $2 of wages + net SE earnings over the lower limit ($24,480 in 2026), in the FRA year $1 per $3
  over the higher limit ($65,160) counting only months before FRA; in the grace year (the first year of benefits) no
  withholding for months not worked; withholding is charged to the whole family benefit on the worker's record (own
  first, then the spouse's spousal benefit; POMS RS 02501.095); the months withheld raise the benefit from the year
  after FRA (reduction factor refigured, 20 CFR 404.412), and survivor benefits use the refigured claim.
- Pensions / annuities: nominal from their start age with their own COLA and survivor percentage.
- Spending: essential + discretionary (discretionary falls `discretionaryDeclineAfter75` a year from 75: the "spending
  smile"), goals (one-off or repeating, essential or not), giving, debts (amortized month by month: 12 payments a year,
  the first plan year pays its remaining months; the payment stops at payoff; see Loans below), healthcare: pre-65 coverage per
  person after leaving work (by month, before 65); from Medicare (65, or retirement when employer coverage continues
  past 65), Part B and the Part D IRMAA surcharge from the tables, plus Medigap/Advantage + Part D + out-of-pocket from
  the profile; all growing at healthcare inflation (5% default). **IRMAA** looks back two years at the return filed for
  that year: the first two plan years use `priorMagi` (the last two returns' MAGI with their filing status; when missing,
  year 0 has no surcharge, year 1 uses this year's projected MAGI, and a headline warning asks for them); later years use
  the projection's own MAGI, always with the thresholds of the lookback return's filing status (so a survivor's
  premiums use the joint table for the two years after the death; SSA-44 could change that). The survivor spends
  `survivorSpendingPct` (80%) of the couple's spending.
- **Year-by-year budget** (`Budget.cs`, `profile.budget`, unit tested in `RetirementBudgetTests.cs`; null = the two
  numbers above). Items, each required or discretionary, with a category (housing, utilities, food, transport, travel,
  health, insurance, gifts, personal, entertainment, upkeep, other), an amount in today's dollars, how it grows (`cpi` =
  flat in today's dollars, `healthcare` = healthcare inflation like the Healthcare costs, `real` = inflation + a fixed %),
  `start` / `end` ({person 0|1, age} or {year}; null = from now / to the end; "until 87" stops at 87; a single household
  uses person 0), `steps` (from an age or year on, a new amount: 2 cars → 1 → none), a `repeat` ({everyYears, amount,
  firstYear | firstAge}: a car every 7 years, on top of the yearly amount while the item runs), `overrides` ({year:
  amount}, one cell) and `survivorShare` (what continues after the first death; null = `survivorSpendingPct`).
  `Budget.Expand` gives the grid (`PlanResult.budget`: years, the older person's ages, every item by year at today's
  prices, its timeline in words, required / discretionary / total). The projection (`Budget.Arrays` → `Household.Budget`)
  uses per-year arrays split by required / discretionary × cpi / healthcare × couple / survivor: cpi items × the path's
  price index, healthcare items × the healthcare index (so Monte Carlo inflation still applies), each item's survivor
  share after a death; the 75+ decline doesn't apply (the budget has its own life stages); guardrails still cut only the
  discretionary part. **Keeping in step:** with a budget, `essentialSpending` / `discretionarySpending` always equal its
  first year (`Budget.Sync` in `Normalize`, against `refEssential` / `refDiscretionary` / `refYear`), so everything that
  reads them (current spending, Accuracy, the diagnosis) keeps working; a what-if or lever that changes them (spend less,
  sustainable spending, Accuracy's ±10%) scales the budget by number ÷ ref (discretionary items for a cut that fits in
  them; an empty side gets the number as a flat amount), and `Budget.Bake` writes such a change into the items when it's
  saved (Make it my plan, Quick start over a budget; `RetirementService.SaveProfile`). Switching to a budget keeps the
  first year equal; switching back keeps the first year's totals. **Template** (`Budget.Seed`,
  `RetirementTables/budget-template.json`): 22 lines weighted by the BLS Consumer Expenditure Survey 2022 means for
  households headed by someone 65+ (total $57,818), leaving out what the plan models elsewhere (health insurance and
  Medicare, most out-of-pocket care (in Healthcare's per-person costs: only dental, vision and hearing stay), mortgage
  interest (Liabilities), payroll / pension contributions, charity (Giving)); required lines scaled to the current
  essential number and discretionary ones to the discretionary number; life stages on the older person's age: travel
  100% to 75, 50% to 85, 15% after; two cars until 80, one (55%) until 87, then rideshare; a car (net $25,000 × the overall
  spending level, kept within 60-160%) every 7 years (10 single) from three years out until 85, skipped when a car goal
  exists; dining 80% from 85; entertainment 70% from 80; household help 150% from 85; dental / vision / hearing 125% from
  75, 160% from 85 (at healthcare inflation). A single household starts with one car. `seeded` / `edited` tell the
  accuracy checklist (a budget counts as the detailed spending input; an untouched template is listed as assumed).
  Get on track's "spend less" with a budget names the items the cut comes from (`Budget.DescribeCut`: "dining out −$3,200,
  travel −$2,700…", in proportion to their first-year amounts) and Make it my plan scales them. Agent tool
  `retirement_budget()` (items, timelines, yearly totals; spending only).
- RMDs from the Uniform Lifetime Table from the SECURE 2.0 start age (73 for 1951-1959, 75 for 1960+). QCDs from 70½
  cover giving from the IRA (up to the indexed limit), count toward the RMD and aren't income.
- Roth conversions (`strategy.rothConversion`): `bracket` converts the largest amount whose **final** ordinary taxable
  income stays at or under the top of the target bracket; `irmaa` also keeps MAGI under the chosen IRMAA tier less a
  $2,000 margin (from 63, IRMAA's two-year lookback). The amount is solved on the full tax calculation (regula falsi on
  `Tax.Compute`, never over the target), so the Social Security "tax torpedo", the senior-deduction phase-out, gains
  pushed out of the 0% band and NIIT are all counted, and each year's conversion tax is the true difference (federal +
  Colorado, with minus without; `roth.plan[].tax` and `.rate`). `fixed` converts a set amount; `auto` (default)
  compares none, 12%, 22%, 24%, 22% under IRMAA, 24% up to tier 1, and 22% / 24% until RMDs, and plans with the one
  that leaves the most after tax for heirs without costing more than 2 points of success (and at least $5,000 better
  than not converting). Window: from the first year someone has stopped working, from both spouses' IRAs, through life
  expectancy (`strategy.conversionEnd` = life), or until the year before the first RMDs (`rmd`).
- Withdrawals (`strategy.withdrawal`): the HSA first for qualified costs only — out-of-pocket care, COBRA premiums
  (`healthcare.cobraMonths` after leaving work), Medicare Part B / D / Advantage premiums and long-term care; not
  individual-market premiums before 65 (`healthcare.pre65PremiumShare`, 70%) or Medigap (`healthcare.medigapShare`, 55%
  of the extras); HSA money used for anything else comes last, taxed (+20% before 65). Then cash above the bucket target (or the whole bucket
  after a losing year for stocks); then `conventional` taxable → pre-tax → Roth, `proportional` across all three, or
  `bracket` pre-tax up to the top of the target bracket first. Taxable sales realize gains pro rata to basis.
- Taxes: federal (Social Security taxable portion per Pub. 915; standard deduction with 65+ additions plus, from 2026,
  up to $1,000 / $2,000 of direct cash gifts for non-itemizers (IRC 170(p); not DAF gifts), or itemized: other itemized +
  gifts above 0.5% of AGI (170(b)(1)(I)), reduced by 2/37 in the 37% bracket so they're worth at most 35% (§68); the
  2025-2028 senior deduction on top — $6,000 per person less 6% of MAGI over $75k / $150k; the §199A QBI deduction on
  net business profit less half the SE tax and plan contributions: 20%, limited to 20% of taxable income less net
  capital gain, with the 50%-of-W-2-wages limit phasing in and specified service businesses (`businessSstb`) phasing
  out over $75k / $150k above the threshold ($201,750 / $403,500 in 2026, Rev. Proc. 2025-32 §4.26), and the $400
  minimum for $1,000+ of active QBI (199A(i)); ordinary brackets; qualified dividends and gains stacked on top at
  0/15/20%; 3.8% NIIT), Colorado (federal taxable income plus the whole QBI deduction when AGI is over $500k / $1M joint
  (C.R.S. 39-22-104(3)(o), made permanent by HB25B-1001), less, per person 55-64 / 65+, the $20k / $24k pension-annuity-IRA subtraction and the Social
  Security subtraction — all taxable SS at 65+, and at 55-64 when AGI ≤ $75k / $95k; flat 4.4% in 2026; Amendment 87's
  graduated brackets from 2027), payroll and SE tax. Taxes and withdrawals depend on each other, so each year is
  solved by fixed-point iteration (4 passes).
- Taxable account: dividends (qualified) and bond interest are taxed every year and reinvested (raising basis).
- Death (end of the year at the person's death age): IRAs roll to the survivor (spousal rollover: the survivor's own
  RMD age applies from then on), the taxable account's unrealized gain is stepped up by owner (IRC 1014 / 2040(b)): all
  of the decedent's own accounts, half of joint ones, none of the survivor's own (shares by value at the start);
  property half (assumed joint), single brackets the next year (the "widow's penalty"), Social Security steps up to the
  survivor benefit, pensions pay the survivor percentage.
- Guardrails (`strategy.guardrails`, Guyton-Klinger on discretionary spending): cut 10% when the withdrawal rate is
  20% above where it started (not in the last 15 years); raise 10% when 20% below *and* the portfolio is above its
  real starting value (so Social Security starting isn't a reason to spend more); skip the inflation raise after a
  losing year; kept between 40% and 125% of plan.
- Cash bucket (`strategy.bucketYears`, default 2): that many years of the essential-spending gap (essential spending +
  healthcare + debts − Social Security − pensions) kept in cash / CDs once retired; spent after down years, refilled
  from the taxable account after up years.

**Monte Carlo** (`MonteCarlo.Run`): 5,000 paths by default (`assumptions.paths`), each with its own seed (base seed +
path index, xoshiro256**), so results are deterministic and independent of threads.

- Parametric: annual lognormal returns per asset class (US stocks, international stocks, bonds, cash) with the
  correlation matrix (Cholesky), fat tails by default (multivariate Student-t, 5 degrees of freedom, scaled to unit
  variance, each shock capped at ±5 standard deviations), and AR(1) inflation (mean 2.5%, sd 1.2%, persistence 0.6).
  The base (deterministic) case uses each class's median return and mean inflation.
- Historical: a stationary block bootstrap (Politis-Romano) of 1928-2025: runs of actual consecutive years with a
  random length averaging 7 years, a new block at a random year when one ends or when 2025 is reached (history never
  wraps into 1928); each year keeps its stocks, bonds, bills and CPI together. Stocks = S&P 500 (international too: no
  long international series), bonds = the average of the 10-year Treasury and Baa corporate returns, cash = T-bills,
  inflation = CPI-U Dec/Dec.
- **Rolling historical periods** (`rolling`, a separate stress view): the plan run once for every actual start year
  whose retirement gets at least 30 years of real history (1928-1996), from the primary's retirement; later years use
  the base case. Overlapping periods aren't independent, so it's shown as "N of M periods last", not a probability.
- Each path re-indexes the projected years' tax tables (brackets, deductions, LTCG breakpoints, IRMAA tiers, limits)
  by its own realized CPI from the latest published table, so high-inflation paths keep real thresholds; Social
  Security taxation thresholds, NIIT, additional Medicare, the senior deduction and the non-itemizer charity amounts
  stay nominal, and the top IRMAA tier is indexed only from 2028.
- Success = no year in which spending couldn't be met. The headline uses the model chosen in the profile
  (parametric default). `successLow`–`successHigh` is the range across the two return models widened by the sampling
  error — a model-risk range, not a confidence interval; `samplingError` is the ±95% Monte Carlo noise alone.
- Data quality: gaps the plan fills with assumptions are listed in `headline.warnings` (missing birth date → assumed
  55, Social Security not entered → estimated or none, taxable accounts without cost basis → no gains assumed, no
  accounts, missing prior-year MAGI near Medicare) for the agent and report; the apps show them as the accuracy
  checklist below instead (no duplicate warnings).
- Fan chart: 10/25/50/75/90th percentiles of investable assets in today's dollars per year. Ruin-age distribution:
  the primary's age at the first shortfall.
- Sustainable spending at 80% / 90% confidence: bisection on a multiplier of essential + discretionary spending
  (1,000 paths each, common random numbers). Earliest retirement age: the youngest whole age (spouse moved by the same
  amount) with ≥ 85% success.

**Progressive setup** (`QuickStart.cs`, `Accuracy.cs`, unit tested in `RetirementAccuracyTests.cs`). The plan starts
from **Quick start**, one screen on every app: married / single, birth month and year (and the spouse's), the
retirement age (the spouse's defaults to the same) and one spending number, or "use a typical figure" (70% of pay when
pay is given, else $90,000 for a couple / $60,000 single; before taxes and healthcare, which the plan adds). Pay is
optional and also feeds the Social Security estimate. `QuickStart.Apply` keeps anything already in the profile, splits
spending 2/3 essential, sets `spendingTypical` when no number was typed, and marks each person `ssTypical`: with no
statement, typed figure or pay, Social Security is assumed at a typical $2,000/month at full retirement age
(`SsInputs.TypicalPia`, flagged as an estimate everywhere) instead of nothing. Stocks portfolios link themselves with
tax types guessed from their names and default owners; healthcare, returns and inflation use the defaults. A profile
with only birth dates always plans (`RetirementProfile.Default`). There's no forced wizard: the full sectioned editor
stays for anyone who wants every field.

**Loans on a property** (`Loans.cs`, unit tested in `RetirementLoanTests.cs`): a real-estate or business outside
asset has a "Loan on this property" block in its card on the kiosk, desk and phone: balance, rate, monthly payment
(principal + interest) and an optional "paid off in" year. It's a `Liability` with `linkedAssetId` set to the asset
(kind `mortgage` for real estate, `loan` for a business), created by Add a loan, removed by Remove loan or with the
asset; the Liabilities list still shows every debt, a linked one with "On <asset>", editable in either place. Any two
of balance, payment and payoff year (with the rate) give the third by standard amortization (`Loans.Resolve`; months
count from this month through December of the payoff year; a payment entered wins over the year; a payment below the
interest is flagged as never paying off). The projection pays each debt monthly from cash flow (it's part of the
year's need) until it's paid off. Net worth and the estate snapshot count property at its equity (value less the
linked loan; `headline.propertyEquity`); in a sale year the linked loan is paid off from the price first (`YearRow.SaleLoanPayoff`
in the projection) and only the rest (`SaleProceeds`) goes to the taxable account; the capital gain is still on the
price less basis; an underwater loan keeps its remainder and payments. Normalize turns a link to a missing asset into a
plain debt and keeps one loan per asset. Real estate with no loan accounted for (none linked, not matched by a debt
named after it or a spare unlinked mortgage / HELOC, not marked `noLoan`) adds the checklist item "Any mortgage on
<name>?" (`loan`, weight 4, opens Outside assets): "Add the balance so the plan counts your equity, not the full value";
done once a loan is added or "No loan" is ticked.

**Sell and buy the next home** (`OutsideAsset.replaceWith`, a `HomePurchase`; unit tested in `RetirementHomeReplaceTests`):
real estate with a sale year may name the home bought that year: `price` in today's dollars, `growth` (null = the sold
property's), and an optional new mortgage `loanAmount` (today's dollars, ≤ price), `loanRate`, `loanYears` (1-40); the
payment is `Loans.Payment` (shown in the editors in today's dollars). Absent or a blank / 0 price = sell and rent; it's
dropped on anything but real estate. In the sale year, after the old loan is paid off, the projection buys it
(`Household.Purchase`): price and loan are grown by the path's realized inflation (like a goal), the down payment
(price − loan) comes out of the proceeds first, and whatever they don't cover is drawn like a goal (`YearRow.HomeFromSavings`,
included in `goals`). From then on it's a property of its own (value = price, basis = price, its growth; in net worth,
end-of-plan net worth and legacy, and the half step-up at the first death), and the new mortgage is a debt linked to
it that amortizes monthly from the next year (its payments are part of the year's need, so success, the "Loan payments
in retirement" diagnosis and the year table see them). The year table adds `homePurchase`, `endProperty` and `endDebt`
([Total] for the last two). The "Any mortgage on <name>?" checklist item is about today's loans only. Selling the main
home gets the IRC §121 exclusion (`Section121`: $500k of gain on a joint return while both are alive, else $250k; the
2-of-5-years use test is assumed; `OutsideAsset.primaryHome`, null = the largest real-estate asset); other property's
gain is taxed in full. No property taxes / insurance are modeled (those belong in spending). The editors on all three apps show,
under Sale year (only when one is set), "Then buy a home": price (today's $), new mortgage, rate, years, the monthly
P+I, "Leave blank to sell and rent", and a summary line ("Sell in 2034, buy for $450,000 (today's $) with a $200,000
mortgage"); amounts follow the same masking as the asset's value (the desk's follow the Stocks eye).

**Accuracy** (`PlanResult.accuracy`, also top-level `accuracy` on `GET /api/retirement`): a 0-100 `score` = the weight
of the relevant inputs that are entered over all relevant inputs, `level` Basic (< 50) / Good (50-84) / Detailed (85+),
`items` (open, most valuable first), `skipped`, `doneCount` / `totalCount`, `summary`, `assumptions` [{field, label,
value, source, section, item}] (every assumed value: typical Social Security, the spending split, pre-65 healthcare and
Medicare extras, guessed account types, missing cost basis / MAGI, nothing outside Stocks, no pensions, no pay, default
returns / inflation / plan-to age) and `warnings` (statement vs earnings-record cross-checks, which aren't checklist
items). Items (weight): birth dates (15), Social Security statement (20), account tax types (12; open while any Stocks
portfolio has no explicit link), essential / discretionary split (12), accounts outside Stocks (10; 14 when there are
no accounts at all), a loan on each property (4; only with real estate entered; see Loans), pensions (6), healthcare (8), prior-year MAGI (5; only within a year of Medicare), cost basis for
taxable accounts (6; Stocks holdings without cost → `link: "stocks"`, outside ones → the Outside assets section), pay and
savings (6; only while someone still works). Detection comes from the data where it can, else from the profile's
`confirmed` list (a section was saved, so its values are real even when they equal a default). The Social Security,
spending and pre-65 healthcare items are measured (`swing`): the plan re-run on the same 600 paths with the benefit ±25%,
spending ±10% and healthcare +50%, shown as "success moves between X% and Y%". Rank = weight + swing in points.
`skipped` items ("Skip — use the estimate", the profile's `skipped` list) leave the list but don't count as entered.
Profiles older than version 3 that finished the old wizard count spending, healthcare, other assets, pensions and work
as entered. Every app shows the meter and the checklist on the Overview / Plan section; each item (and each assumed
value) opens just its profile section ("Save and see my plan" marks it entered and recomputes); the full editor marks
the sections looked at before Save. The editors link Stocks portfolios explicitly only once their accounts section is
opened, so saving another section doesn't hide the guessed-types item.

**Account owners** (`AccountOwners`): every linked portfolio, outside asset and debt is the primary's (0), the spouse's
(1) or joint (2). IRAs, Roth IRAs, 401(k)s and HSAs are always one person's (the editors explain why when Joint is
offered only for taxable, cash and property); single households own everything as the primary. New taxable and cash
accounts default to joint when married; profiles older than version 2 have a married couple's taxable / cash accounts
filed under the primary moved to joint once. RMDs, QCDs and Roth conversions follow the IRA owner's age; the step-up
at a death follows the owner (above); the estate checklist lists each person's beneficiary forms by account and the
joint accounts' transfer-on-death. `GET /api/retirement` and `/api/retirement/accounts` give each portfolio's owner and
tax type (for a Stocks badge).

**Social Security claiming decision** (`Claiming.Analyze` → `PlanResult.ssDecision`, unit tested in
`SocialSecurityDecisionTests.cs`). Per person: the monthly benefit at each claiming age 62-70 and the exact FRA month
(today's dollars and the first check with COLAs at the plan's inflation; ages already passed are marked), cumulative
curves for the earliest age, FRA, 70, the recommended and the planned age counted four ways (today's dollars, with
COLAs, after tax — each year's marginal federal bracket from the base projection plus Colorado 4.4% on 85% — and
discounted at `assumptions.ssDiscountRate`, default 2% real ≈ the 10-year TIPS yield), break-even ages month by month
for each pair in each way with the chance of living past the real one, the longevity lens (lifetime value discounted
through death at 80/85/90/95/100 and weighted by the life table), the real yield at which delaying stops paying, claim
early and invest the checks (`assumptions.ssInvestReturn`, 0 = the plan's expected real return: the age the delayed
claim catches up), the earnings test while working before FRA (withheld per year, months withheld, the factor after the
FRA recomputation), decision dates. Life table (`Mortality`): Gompertz-Makeham fitted to the SSA 2022 period life
table's remaining life expectancy at 62/65/70/80 (men 19.9/17.5/13.9/7.9, women 22.7/20.1/16.1/9.3, within ~0.1 year);
health `below` ×1.6 hazard, `above` ×0.65; each person's `sex` (blank: primary male, spouse female). Couples: the
probability-weighted value over both lives (spousal excess from the later filing while both live; after a death the
survivor gets the larger of their own and the survivor benefit), the widow(er)'s check if the higher earner dies at 80
by the higher earner's claiming age, the spousal top-up and when it starts. **Plan impact**: the full projection and
Monte Carlo for each choice (single: every age; married: earliest / FRA / 67 / 70 for each spouse, plus the planned
pair), all on the same random paths with `min(comparePaths, 1000)` paths (the note says so and gives the sampling
noise): success and its change vs the plan, median ending wealth ([Total]), lifetime tax and IRMAA, IRMAA years,
bridge years / withdrawals / share of the portfolio at retirement (retirement to the last claim), Roth conversions and
room to the top of the bracket in those years, retiring into the 2000-2009 sequence, the life-table-weighted household
benefits, after-tax legacy delta. **Recommendation**: among choices within 1.5 points of the best success whose bridge
takes at most half the portfolio and (if any choice does) survives the 2000 start, the one with the most
probability-weighted benefits; per person the age in that pair, confidence high (beats the runner-up by 3+ points of
success or 4%+ of weighted value) / medium (1 point or 1.5%) / low, reasons (longevity and the chance of passing the
break-even, survivor protection for the higher earner, the lower earner's check ending at the first death, bridge
size, the conversion window, plan success vs the earliest claim, IRMAA), what would change my mind (health, the real
yield, a market drop before claiming, working before FRA, an estimated benefit), and "claim now or wait a year" for
anyone 62-70 not yet claimed (the rise, the cost, the break-even, the weighted value and success both ways; wait when
it's worth more and success doesn't fall more than a point). Someone past the planned claiming age is treated as
collecting. A full plan with the decision and Get on track takes ~3 s on a desktop (Get on track ~0.6-0.8 s of it).

**Get on track** (`OnTrack.Solve`, unit tested in `RetirementOnTrackTests.cs`) → `onTrack`, computed after the accuracy
check in every full plan (not in quick runs). It answers "I'm at 31%, what do I do?" like a planner would:
- **Target**: `profile.targetSuccess` (0.80 default; the apps offer 70 / 80 / 90% or any level 50-95%). It says what
  success means (the money lasts to the planning age in X% of simulated futures; in the rest you'd cut back at some
  point) and why 80% (with guardrail flexibility, fee-only planners commonly aim for 75-85%, not 100%).
- **Accuracy caveat** (`OnTrack.Caveat`): unless accuracy is Detailed, the checklist items whose re-runs moved success
  (Social Security ±25%, spending ±10%, pre-65 healthcare +50%; `ImproveItem.low/high`) are named with the range they
  could move success; with a swing of 10+ points the apps put "Confirm these first" before the levers.
- **Diagnosis** (`OnTrack.Diagnose`, from the base projection): spending vs guaranteed income in the first full retired
  year (the withdrawal rate vs ~4%), years to bridge before the last Social Security claim and the share of the
  portfolio they use, pre-65 healthcare person-years, loan payments in retirement, a defensive mix (< 40% stocks at
  retirement), sequence risk (the year-one crash stress and the typical failing age), and planned spending above the 80%
  sustainable level; the four weightiest.
- **Single levers**, each solved on the same `min(comparePaths, 500)` futures so they compare like for like. The
  solver's base success on those futures is set against the headline and the difference (pure sampling: the same seeds)
  is carried over, so its numbers read on the headline's scale; the precision (±1.96·√(t(1-t)/n)) is stated.
  Spend less (bisection to $500, discretionary first, up to 40%; also as % and per month), retire later per person still
  working (integer search, up to 8 years / 75; the other spouse held), save more until retirement (bisection to $500, up
  to $60k or half the pay; 401(k) room first per person: the year's elective limit + catch-up minus what's deferred, the
  rest to taxable, `ScenarioChanges.SavingsSplit`), part-time pay after retiring (bisection to $1,000, up to $60k, for
  the years until the primary's claim when 2-8, else 5; payroll tax taken off, earnings test not modeled), claiming ages
  (the claiming decision's recommended pair, 70 for either / both; the first that reaches the target, recommended first,
  else the best unless the recommended is within a point), the stock share at retirement (now ±10 / ±20 points, 20-90%;
  shown as alternatives with their success, never as a promise, with a pointer to Stocks > Risk), home equity (the
  largest property: the latest sale year from retirement that still reaches the target, buying a home for half the
  price as its `replaceWith` (paid from the sale; the new home stays in net worth and the estate; `downsizePct` 0 =
  sell and rent); the loan is paid off from the sale), guardrails (Guyton-Klinger: success, the worst-10% spending dip and typical
  spending), and an inflation-adjusted annuity floor sized to the essential gap (illustrative payout
  `ScenarioChanges.AnnuityPayout`: 5% at 65 for one life, +0.2 points a year older, -0.7 for two lives; capped at 40% of
  savings; Try it only). A lever that can't reach the target in its range is marked "not enough on its own" with the
  most it reaches; levers that reach are listed first, by pain.
- **Balanced plan** (`Solver.Balance`): a lazy greedy search over small steps of the gentler levers (3% less spending =
  pain 1, a year later = 2, $5k more saved = 1, $10k part-time = 1.5, guardrails = 1.5, the recommended claiming ages =
  0.3, other ages = 1): each round takes the step with the most success per unit of pain (re-checking only the leader),
  until the target is reached; an overshoot on spending is trimmed by bisection. It reports the steps, success, the
  median ending wealth ([Total]) and lifetime tax vs the current plan. Downsizing, the mix and the annuity are left to
  the single levers (bigger decisions).
- Every lever carries its `changes` (a `ScenarioChanges`): Try it posts them to `/api/retirement/whatif`; Make it my plan
  posts them to `/api/retirement/adopt`, which writes them into the profile (spending, retirement ages, claiming ages,
  extra savings into 401(k) deferral / taxable savings, a "Part-time work" income stream, a sale year plus the next
  home as the property's `replaceWith` (an older plan's `g_downsize` "Next home" goal is left alone, and dropped only when
  the lever is applied again, so it's never paid twice), guardrails, the glide path) and recomputes. New what-if fields: `extraSavings`, `partTimeIncome`,
  `partTimeYears`, `sellHomeYear`, `downsizePct`, `annuityAmount`.

**Life-event what-ifs** (never levers, never adoptable; `ScenarioChanges` in `Scenario.cs`, tests in
`RetirementDisabilityCareTests.cs`):

- **Disability (SSDI)**: `disabledAge` / `spouseDisabledAge` (+ optional `disabilityInsuranceMonthly` /
  `spouseDisabilityInsuranceMonthly`). Only for someone still working with pay, before both their retirement age and
  full retirement age; otherwise a note says it changes nothing. The onset becomes their retirement age (wages, business
  income, 401(k) / IRA / HSA contributions and the match stop) and `Overrides.DisabledAge` tells the household: SSDI is
  entitled 5 full months after onset (`Household.SsdiWaitMonths`) at 100% of the PIA (no early reduction, no delayed
  credits; the planned claiming age no longer applies; at FRA it simply continues as the retirement benefit), there's no
  earnings test, survivor benefits treat it as claimed at FRA, and Medicare starts 24 months after entitlement
  (`MedicareStartAge` = onset + 29 months, or the usual start if sooner): pre-65 cover runs from onset to then, Medicare
  premiums and IRMAA after. SSDI is taxed like Social Security. The spouse's spousal benefit on the disabled worker's
  record starts at the later of the two filings (never before 62). PIA (`SsInputs.DisabilityPia`): with an earnings
  record, SSA's disability computation (earnings stop at onset; computation years = elapsed years after 21 before the
  onset year less one dropout year per 5, at most 5, between 2 and 35; indexing and bend points for the onset year,
  future onsets in today's dollars); from a statement, typed figure or estimate the PIA is kept as is (an approximation,
  noted; the statement's own disability figure is usually close to its FRA one). The LTD benefit is today's dollars at
  onset, then level (no COLA), taxable and guaranteed, to 64. Not modeled (said in the notes): SSA approval and insured
  status are assumed, the family maximum, child benefits, a disabled widow(er)'s benefits from 50 and workers' comp
  offsets. `ScenarioResult.disability`: per person onset, SSDI start (age, year), SSDI a month vs the planned benefit,
  Medicare start; household pay lost, savings that stop, the income gap from onset to the planned retirement (pay,
  Social Security, pensions / LTD), lifetime Social Security and healthcare deltas.
- **Care at home**: `homeCare` {`person` 0 | 1 | 2 (both: each gets the same episode at their own age), `startAge`,
  `years` 1-10, `hoursPerWeek` (44), `hourlyCost` (null = CareScout's Colorado home-health-aide median: the annual
  in-home figure ÷ 44 h × 52, grown 3% a year to today, `HomeCareChange.DefaultHourly`), `homeMods` (one time, today's
  $, at the first episode's start), `policyDaily` (overrides the profile's LTC benefit)}. Cost = hours × 52 × rate,
  growing with healthcare inflation in the projection exactly like the nursing-home stress (both are `CareEpisode`s in
  `Household.Care`); the policy pays its daily benefit (CPI-indexed) up to the cost, per person in care; care ends at
  death and the survivor's plan shows the effect. Care costs aren't deducted as medical expenses (the engine doesn't
  model the 7.5%-of-AGI medical deduction; noted). `ScenarioResult.homeCare`: rate and source, the first year's cost,
  total cost, policy paid, paid from the plan, home changes, care years and the years' worth the policy covered, the
  policy's daily benefit, the worst year and its calendar year. Every what-if now also returns `medianEndWealth`
  ([Total]) and `medianEndDelta`.
- Apps: a collapsed "Disability" group (per person still working, `PersonInfo.working`: on / off, the onset age, the LTD
  benefit) and a collapsed "Care at home" group (who, start age, years, hours a week, $/hour with the default from
  `assumptions.homeCareHourly`, home changes) in each What-if section (kiosk `Controls/RetirementView.WhatIfLife.cs`, desk
  `Pages/RetirementView.WhatIfLife.cs` with Num boxes that don't mark the profile unsaved, phone
  `ui/RetirementWhatIfLife.kt`), each with Try it; the results show the figures above under the usual deltas.

**Comparisons**: Social Security grid (62-70 × 62-70, ranked by after-tax legacy at the end of the plan; cumulative
benefit curves at 62 / FRA / 70), Roth strategies, withdrawal orders, guardrails vs fixed, bucket with vs without.
**Stress tests**: historical sequences from the retirement year (1929, 1966, 1973, 2000, 2008), a 35% crash in year
one, 7% inflation for five years, healthcare 50% higher and +2 points/year, three years of Colorado nursing-home care
at 85, care at home (a 44 h/week aide for four years from 82 at the Colorado median, less any policy; `homecare`), both
live to 100, each spouse dying at 75, returns 2 points lower.

**Advisor analyses** (`Advisor`): cash bucket / CD ladder timeline (the bucket holds cash, cash accounts, the taxable
accounts' cash, and T-bill funds and CDs / bonds maturing within 5 years in taxable accounts: `AllocationTargets.Counts`;
it applies from 3 years before the last retirement), allocation and glide path (the profile's, else 110 − age within
30-80%) with **one three-way target** shared with Stocks Concerns (`AllocationTargets.TargetFor`: stocks = the glide
path for this year, cash = the bucket's target as a share of investable money while it applies (else a 5% reserve),
bonds = the rest; the current mix on the same household base, with short-term holdings in taxable counted as cash;
`allocation.targetLine` / `currentLine` are shown word for word on Retirement and on Stocks > Concerns), asset location
(bonds in pre-tax, growth in Roth, tax-efficient equity and international in taxable; estimated tax saved), tax-loss
harvesting candidates in taxable accounts (the same rule as the Stocks year-end view and its concern:
`TaxHarvest.Candidates` with lots and wash-sale flags across every account, at the plan's rates, raised when the loss
is ≥ $1,000 and 10% of cost: `TaxHarvest.WorthRaising`), 0% capital-gains harvesting room by year, QCDs, bunching / donor-
advised fund, business retirement plans for self-employment income (Solo 401(k): deferral + catch-up + 20% of net SE
earnings within the 415(c) limit; SEP; a cash-balance estimate — illustrative, needs an actuary), HSA, Medicare
enrollment dates (IEP 3 months before the 65th-birthday month to 3 after; HSA contributions end the month before 65,
or 6 months before Part A when Medicare is delayed past 65), insurance
(survivor scenarios, life-insurance gap estimate, LTC self-insure test at Colorado costs), estate snapshot (exemption
check, inherited-IRA 10-year rule tax for heirs, Roth share, step-up, document checklist). The 0% gain room is solved
on the full calculation (the gains that add no federal tax, after the Social Security torpedo and the senior-deduction
phase-out); QCD savings and DAF bunching are compared on the full 2026 rules (standard + senior deduction, non-itemizer
deduction, 0.5% floor, 35% cap); marginal rates are true marginal rates (tax on the next $1,000). Then prioritized
recommendations (with a line-item dollar impact) and a 12-month action calendar.

## Assumptions and data sources

| Table | Figures | Source |
|---|---|---|
| `federal-2026.json` | brackets, standard deduction, 65+ additions, LTCG, estate/gift | [Rev. Proc. 2025-32](https://www.irs.gov/pub/irs-drop/rp-25-32.pdf) |
| | senior deduction | [IRS](https://www.irs.gov/newsroom/check-your-eligibility-for-the-new-enhanced-deduction-for-seniors), [Schedule 1-A](https://www.irs.gov/pub/irs-pdf/f1040s1a.pdf) |
| | retirement plan limits, QCD | [Notice 2025-67](https://www.irs.gov/pub/irs-drop/n-25-67.pdf) |
| | HSA | [Rev. Proc. 2025-19](https://www.irs.gov/pub/irs-drop/rp-25-19.pdf) |
| | SS COLA 2.8%, wage base, earnings test, bend points | [SSA notice, Federal Register](https://www.govinfo.gov/content/pkg/FR-2025-11-03/html/2025-19763.htm) |
| | Part B, IRMAA | [CMS 2026](https://www.cms.gov/newsroom/fact-sheets/2026-medicare-parts-b-premiums-deductibles) |
| | NIIT (not indexed) | [IRS](https://www.irs.gov/individuals/net-investment-income-tax) |
| | SS taxation thresholds (not indexed) | [Pub. 915](https://www.irs.gov/publications/p915) |
| `federal-2027.json` | the same for 2027 | [Rev. Proc. 2026-35](https://www.irs.gov/pub/irs-drop/rp-26-35.pdf), [Notice 2026-66](https://www.irs.gov/pub/irs-drop/n-26-66.pdf), [Rev. Proc. 2026-24](https://www.irs.gov/pub/irs-drop/rp-26-24.pdf), [SSA 2027 notice](https://public-inspection.federalregister.gov/2026-21796.pdf) (3.6% COLA), [CMS 2027](https://www.cms.gov/newsroom/fact-sheets/2027-medicare-parts-b-premiums-deductibles) |
| `rmd.json` | Uniform Lifetime Table, start ages | [Pub. 590-B](https://www.irs.gov/publications/p590b), [T.D. 10001](https://www.govinfo.gov/content/pkg/FR-2024-07-19/html/2024-14542.htm) (1959 births = 73 per the proposed regulation) |
| SS rules | reductions, spousal, survivor, widow's limit | SSA POMS [RS 00615.101](https://secure.ssa.gov/poms.nsf/lnx/0300615101), [.201](https://secure.ssa.gov/apps10/poms.nsf/lnx/0300615201), [.301](https://secure.ssa.gov/apps10/poms.nsf/lnx/0300615301), [.320](https://secure.ssa.gov/poms.nsf/links/0300615320) |
| `colorado.json` | rates, subtractions | [CO DOR guide](https://tax.colorado.gov/individual-income-tax-guide), [Social Security, Pensions and Annuities](https://tax.colorado.gov/sites/tax/files/documents/ITT_Social_Security_Pensions_and_Annuities_Jan_2025.pdf), [Amendment 87 Blue Book](https://leg.colorado.gov/ballots/graduated-income-tax-2/files/blue-book), [June 2026 forecast](https://content.leg.colorado.gov/sites/default/files/june-2026-forecast-for-posting-accessible_0.pdf) |
| | long-term care (not official) | [CareScout/Genworth 2025](https://assets.carescout.com/x/8fcb50422f/282102.pdf) |
| `capital-markets.json` | expected return / volatility / correlation, inflation, healthcare inflation | rounded, slightly conservative, in the range of [J.P. Morgan LTCMA](https://am.jpmorgan.com/us/en/asset-management/adv/insights/portfolio-insights/ltcma/) / [Vanguard](https://corporate.vanguard.com/content/corporatesite/us/en/corp/vemo/vemo-return-forecasts.html) |
| `history-returns.csv` | 1928-2025 S&P 500, T-bill, T-bond, Baa, CPI | [Damodaran histretSP](https://pages.stern.nyu.edu/~adamodar/New_Home_Page/datafile/histretSP.html) (xls revision Aug 2026) |

Open items: Amendment 87 (Colorado graduated rates from 2027) is used as reported by news; the official result and
whether joint filers get different brackets weren't published when the table was written. The SEP 25% rate and the
HSA 55+ catch-up are statutory and weren't re-checked against a 2026 document. ssa.gov pages refused automated
fetches; SSA figures come from its Federal Register notices and POMS.

Years after the latest table are projected: indexed amounts grow at each path's realized inflation (the mean on the
base case); NIIT, additional Medicare, Social Security taxation thresholds and the senior deduction (2025-2028 only)
are not indexed by law, and the top IRMAA tier is frozen through 2027 and CPI-indexed from 2028 (42 U.S.C.
1395r(i)(5)(C)). The gift exclusion is indexed down to $1,000. Part B premiums after the table years grow at healthcare
inflation from the latest table.

| More sources | | |
|---|---|---|
| §199A | thresholds, OBBBA phase-in, $400 minimum | [Rev. Proc. 2025-32](https://www.irs.gov/pub/irs-drop/rp-25-32.pdf) §4.26, §2.12; [Rev. Proc. 2026-35](https://www.irs.gov/pub/irs-drop/rp-26-35.pdf) §3.28 ($208,300 / $416,600, $415 / $1,030) |
| Colorado QBI addback | AGI over $500k / $1M joint | [HB25B-1001](https://leg.colorado.gov/bills/hb25B-1001), [DR 0104 book line 3](https://tax.colorado.gov/sites/tax/files/documents/DR0104_book_2024.pdf) |
| Charity (2026+) | 170(p), 170(b)(1)(I), §68 | [26 USC 170](https://www.law.cornell.edu/uscode/text/26/170), [26 USC 68](https://www.law.cornell.edu/uscode/text/26/68) |
| IRMAA top tier | frozen through 2027 | [42 USC 1395r(i)](https://www.law.cornell.edu/uscode/text/42/1395r) |
| Earnings test | limits, grace year, family withholding | [SSA notice](https://www.govinfo.gov/content/pkg/FR-2025-11-03/pdf/2025-19763.pdf), [20 CFR 404.435](https://www.law.cornell.edu/cfr/text/20/404.435), [POMS RS 02501.095](https://secure.ssa.gov/poms.nsf/lnx/0302501095) |

## Updating the tables each year

1. **October**: SSA announces the COLA, wage base, earnings test and bend points (Federal Register notice). IRS
   publishes the next year's Revenue Procedure (brackets, standard deduction, LTCG, estate/gift) and the retirement plan
   limits Notice (401(k), IRA, catch-ups, 415(c), 401(a)(17), 415(b), QCD). HSA limits come out in May.
2. **November**: CMS publishes Part B premiums, deductibles and IRMAA (fact sheet + Federal Register).
3. Copy the latest `federal-YYYY.json` to `federal-<next>.json`, update `year`, every figure and `sources`; the loader
   picks up every `federal-*.json` automatically (it's embedded by the csproj wildcard).
4. Colorado: add a `years` entry when the rate, brackets or subtractions change (check the DOR guide and the TABOR
   rate-cut forecast). LTC costs: refresh from the CareScout survey when it's published.
5. RMD tables only change by regulation; `history-returns.csv`: append last year from Damodaran's January update.
6. Update the expected values in `RetirementTablesTests` and run `dotnet test tests/SideCarTasks.Tests`.

## Gateway API (`Services/Gateway.Retirement.cs`)

All JSON is camelCase. Reads go through the phone's read cache and the desk's `ReadCache`; profile writes go through
the outbox with an Idempotency-Key; what-ifs are live-only (never queued).

- `GET /api/retirement` → `{available, state, problem, computing, computedAt, profileUpdated, setupDone, disclaimer,
  results: PlanResult | null, accuracy, report: {status, at, markdown, error} | null}`. `state`: `needsSetup` (no profile
  yet or birth dates missing: show Quick start), `computing` (first run, or results from an older profile being redone),
  `ready`, `error`. While a recompute runs, the last results stay and `computing` is true.
- `POST /api/retirement/quickstart` `{married, birthYear, birthMonth, spouseBirthYear, spouseBirthMonth, retireAge,
  spouseRetireAge, spending (omit = typical), income, spouseIncome, device}` → `{ok, problems, updated}`; 400 `{ok: false,
  error}` for missing / bad birth dates or ages. Through the outbox. Keeps what the profile already has.
- `POST /api/retirement/improve` `{item, action: skip|unskip|done|undone, device}` → `{ok}` (checklist; through the outbox).
- `POST /api/retirement/adopt` `{changes?: ScenarioChanges, targetSuccess?: 0.5-0.95 (or 50-95), device}` → `{ok,
  updated}`: Get on track's Make it my plan and the target. Only the lever fields can be adopted (retire / claiming ages,
  spending, extraSavings, partTime*, sellHomeYear / downsizePct, guardrails, stockPctAtRetirement); anything else
  (one-off conversions or expenses, assumptions, the annuity) is a 400. Through the outbox; recomputes like a save.
  With a budget, a spending change is written into the items (`Budget.Bake`: discretionary items scaled for a cut).
- `POST /api/retirement/budget` `{action: seed|simple, replace?, device}` → `{ok, updated}`: seed starts a year-by-year
  budget from the typical template (first year = today's spending numbers; an existing budget is kept unless `replace`);
  simple goes back to the two numbers (they keep the budget's first year). Through the outbox. Items are edited through
  `POST /api/retirement/profile` (`profile.budget`); the expanded grid comes back as `results.budget`.
- `GET /api/retirement/profile` → `{profile: RetirementProfile, portfolios: [{id, name, holdings, guessedTaxType,
  linked: {taxType, owner, include} | null}], taxTypes: [...], disclaimer}` (no portfolio values: those are totals).
- `POST /api/retirement/profile` `{profile, device}` → `{ok, problems: [string], updated}`; stores it (stamps
  `updated`/`updatedBy`) and recomputes. 400 `{ok: false, error}` for a body that isn't a profile.
- `POST /api/retirement/whatif` `ScenarioChanges` (any subset: `retireAge`, `spouseRetireAge`, `spendingDelta`,
  `essential`, `discretionary`, `ssAge`, `spouseSsAge`, `returnAdjust` (fraction, or points if |x| ≥ 0.2),
  `inflation`, `convertThisYear`, `convertEachYear`, `conversionStrategy`, `conversionBracket`, `withdrawal`,
  `guardrails`, `bucketYears`, `oneTimeExpense`, `oneTimeYear`, `lifeExpectancy`, `stockPctAtRetirement`,
  `extraSavings`, `partTimeIncome`, `partTimeYears`, `sellHomeYear`, `downsizePct`, `annuityAmount`, `disabledAge`,
  `spouseDisabledAge`, `disabilityInsuranceMonthly`, `spouseDisabilityInsuranceMonthly`, `homeCare` {person, startAge,
  years, hoursPerWeek, hourlyCost, homeMods, policyDaily}) → `ScenarioResult` (~1 s; `disability` / `homeCare` when
  those are set, `medianEndWealth` [Total], `medianEndDelta`). One-off overrides now also reach the sustainable-spending
  search.
- `GET /api/retirement/report` → `{status: none|writing|ready|error, at, markdown, error}`; `POST /api/retirement/report`
  → `{ok}` writes a fresh one (background `ret-` turn).
- `POST /api/retirement/recompute` → `{ok}`.
- `GET /api/retirement/accounts` → `{available, accounts: [{portfolioId, name, taxType, taxTypeLabel, owner (you|spouse|
  joint), ownerLabel, linked, included}]}` (also as `accounts` on `GET /api/retirement`; no values).
- `POST /api/retirement/ss-import` `{attachments: [att ids], person: 0|1}` (live only, nothing saved) → `{ok, person,
  result: {statement: {asOf, at62, atFra, at70, byAge, earnings, source: "import"}, fraAge, name, warnings, impliedPia}}`.
  The kiosk's Vision reads each page with `SsImport.VisionPrompt`; `SsImport.Parse` merges the pages and checks them.
  The devices render a PDF to page pictures first (kiosk and desk `Windows.Data.Pdf`, phone `PdfRenderer`), and always
  show a review before the figures go into the profile. The kiosk's own editor reads pictures / PDFs directly.

### Result fields (`PlanResult`, source of truth: `src/SideCarTasks/Retirement/PlanResult.cs`)

`headline` {success, successLow, successHigh (range across return models), samplingError, warnings, parametricSuccess,
historicalSuccess, paths, model, verdict,
canRetireAnswer, retireAge, earliestRetireAge, currentSpending, sustainableSpending80, sustainableSpending90,
essentialCoveredPct, guaranteedIncome, essentialNeed, guaranteedYear, lifetimeTax, lifetimeIrmaa, effectiveTaxRate,
**netWorth, investable, liabilities, propertyEquity, medianEndWealth, p10EndWealth, medianLegacy, baseLegacy**};
`household` {people [{name, age, birthYear, retireAge, claimAge, lifeExpectancy, rmdAge, fraAge, pia, piaEstimated}],
married, startYear, endYear, retireYear, state}; `buckets` [{type, label, **value**, pct}];
`years` [{year, ages, alive, wages, business, ssPrimary, ssSpouse, pensions, rmd, qcd, wdTaxable, wdPretax, wdRoth,
wdHsa, wdCash, conversion, spending, essential, discretionary, goals, healthcare, irmaa, ltc, debt, tax, federalTax,
stateTax, payrollTax, magi, taxableIncome, bracket, irmaaTier, **endTaxable, endPretax, endRoth, endHsa, endCash,
endTotal**, shortfall, stockPct}] (today's dollars except magi / taxableIncome, which are nominal);
`fan` {years, ages, **p10, p25, p50, p75, p90**}; `ruinAges` [{age, share}];
`socialSecurity` {currentPrimary, currentSpouse, bestPrimary, bestSpouse, bestGain, grid [{primaryAge, spouseAge,
lifetimeBenefits, lifetimeTax, **legacy**, legacyDelta}], curves [{label, claimAge, monthly, ages, cumulative}], notes};
`ssDecision` {available, headline, people [{index, name, age, fraAge, pia, piaSource (earnings|statement|entered|
estimate|none), piaSourceLabel, piaNotes, statementPia, earningsPia, spousalOnly, health, sex, medianLifespan,
alreadyClaimed, plannedAge, earliestAge, table [{age, label, factor, monthlyToday, monthlyNominal, startYear, past,
recommended, planned}], curves [{label, claimAge, monthly, ages, real, nominal, afterTax, discounted}], breakevens
[{early, late, earlyAge, lateAge, nominal, real, afterTax, discounted, chancePastReal}], deathAges, longevity [{label,
claimAge, valueAtDeath, expected, best}], waitWinsPast, chanceLivePastWaitWins, breakevenRealYield, earningsTest
{earnings, limit, note, rows}, claimAndInvest {return, catchUpAge62To70, catchUpEarlyToRecommended, note},
recommendation {age, confidence, summary, reasons, changeMyMind, alternatives [{age, label, monthly, success,
successDelta, expectedDelta, recommended}]}, nowVsWait {nowAge, waitAge, monthlyNow, monthlyWait, increasePct,
costOfWaiting, breakeven, expectedDelta, successNow, successWait, verdict wait|claim, answer}, dates [{label, date,
age}]}], couple {higherEarner, survivor [{higherClaimAge, label, widowMonthly, higherMonthly, recommended}], spousal
{person, excessAtFra, monthlyAtPlan, startAge, note}, combos, notes}, planGrid [{primaryAge, spouseAge, label, success,
successDelta, **medianEndWealth**, lifetimeTax, lifetimeIrmaa, irmaaYears, lifetimeBenefits, bridgeWithdrawals,
bridgePct, bridgeYears, bridgeConversions, bridgeRoom, survives2000, ruinAge2000, expectedBenefits, legacyDelta,
recommended, planned}], planPaths, planNote, assumptions {discountRate, investReturn, inflation, mortality, afterTax},
notes};
`roth` {strategies [{id, name, totalConverted, lifetimeTax, lifetimeIrmaa, heirsTax, **legacy**, legacyDelta,
success}], recommended, applied, plan [{year, age, amount, bracket, irmaaTier, tax, rate, magi}], thisYearAmount,
thisYearTax, thisYearRate, window}; `thisYear` {year, daysLeft, fractionLeft, rothConversion, conversionTax,
conversionRate, rmd, qcd, gainHarvestRoom, taxableIncome, magi, marginalRate, bracket, irmaaHeadroom, notes};
`rolling` {periods, survived, successRate, firstStart, lastStart, historyYears, worst [{startYear, survives, ruinAge,
**endWealth**}], note}; `withdrawal` [{id, name, success, lifetimeTax, **legacy**, legacyDelta}],
`withdrawalRecommended`; `guardrails` {fixedSuccess, guardrailsSuccess, worstCutPct, medianSpendingFixed,
medianSpendingGuardrails, rule}; `bucket` {years, target, cashNow, coveredYears, ladder [{year, need, guaranteed, gap,
covered, source}], maturities [{name, date, value}], refillRule, successWith, successWithout};
`stress` [{id, name, description, success, successDelta, ruinAge, survives, **endWealth**}];
`accuracy` {score, level, summary, items / skipped [{id, title, detail, impact, swing, low, high, weight, section,
action, link, status}], doneCount, totalCount, assumptions [{field, label, value, source, section, item}], warnings};
`onTrack` {available, target, success, onTrack, headline, whatSuccessMeans, targetNote, diagnosis [{id, title, detail,
weight}], caveat {confirmFirst, text, low, high, items [{id, label, section, low, high}]} | null, levers [{id (spend|
retire|retireSpouse|save|parttime|ss|mix|home|guardrails|annuity), title, summary, detail, reaches, notEnough, success,
successDelta, amount, unit, pain, changes, canAdopt, adoptText, options [{label, success, chosen, changes}]}], balanced
{steps, description, reaches, success, pain, **medianEndWealth**, lifetimeTax, lifetimeTaxDelta, changes, adoptText} |
null, paths, precision, evaluations, note, spendingRoom}; `onTrackSeconds`; `budget` (null in simple mode) {years,
ages (the older person's), items [{id, name, category, essential, inflation, survivorShare, amounts (by year, today's
prices), overrideYears, timeline [{fromYear, toYear, fromAge, toAge, amount}], summary}], essential, discretionary,
total, seeded, edited, note, source} (spending: never masked);
`rmds` [{year, age, amount, qcd}]; `allocation` {us, intl, bonds, cash (cash as the bucket counts it), byType [{type, us,
intl, bonds, cash}], glide [{age, stockPct}], note, stocks, targetStocks, targetBonds, targetCash, cashBasis
(bucket | reserve), reservedShare, targetLine, currentLine}; `bucket` also has `active` and `startYear`; `location` {moves, suggested, annualSavings}; `taxLoss` [{symbol, account, loss, value,
taxValue, washSaleRisk, note}]; `gainHarvest` [{year, room}]; `giving` {annual, qcdFromYear, qcdTaxSaved,
standardDeduction, itemized, bunchingTaxSaved, bunchYears, note}; `businessPlans` [{id, name, maxContribution,
taxSaved, notes}]; `hsa` {eligible, limit, contributing, note}; `medicare` [{person, turns65, iepStart, iepEnd,
hsaStop, note}]; `insurance` {lifeNeed, lifeHave, survivor [stress], ltcAnnualCost, ltcThreeYearCost, ltcSuccess,
selfInsureLtc, ltcSource, notes}; `estate` {exemption, belowExemption, **estate**, inheritedIraTax, rothShare,
stepUpGains, checklist [{item, done, note}], notes}; `recommendations` [{id, priority, category, title, detail,
impact, impactLabel, deadline}]; `actions` [{date, title, detail, category}] (`consult` is no longer set); `assumptions`
{inflation, healthcareInflation, classes [{id, name, mean, vol}], returnAdjust, heirsTaxRate, tablesYear, sources
[{name, url}], notes}; `problems`, `ready`, `disclaimer`, `computedAt`, `seconds`.

**Privacy:** the **bold** fields are totals of wealth (marked `[Total]` in `PlanResult.cs`). Every app shows them as
`$•••••` until the Stocks eye is tapped (same 5-minute re-hide, never persisted), and charts of them (fan chart,
balance areas, legacy bars) draw their shape with the dollar axis labels masked. Income lines, taxes, spending,
conversion amounts, tax savings, deltas and percentages always show. The agent's tools, the advisor report and
Workstream cards never state those totals (the kiosk redacts any figure within 1.5% of one with `MonitorPrivacy`).

### Profile (`RetirementProfile`, source of truth: `src/SideCarTasks/Retirement/Profile.cs`)

`filing` married|single, `state` (CO), `primary` / `spouse` {name, birthDate (yyyy-MM-dd), lifeExpectancy,
retireAge, wages, businessIncome, raisePct, deferral401k, rothShare, employerMatch, iraContribution, iraIsRoth,
hsaContribution, businessPlanContribution, taxableSavings, ssPia (monthly at FRA, 0 = estimate), ssClaimAge,
noSocialSecurity, ssTypical (Quick start: assume a typical benefit when nothing else is known), hsaEligible, employerCoverage, businessSstb, businessW2Wages, ssStatement {asOf, at62, atFra, at70,
byAge {62..70: monthly}, earnings [{year, amount}], source manual|import|csv}, health below|average|above, sex
male|female|""}, `priorMagi` [{year, magi, filing}]
(the last two returns, for IRMAA), `essentialSpending`, `discretionarySpending`,
`survivorSpendingPct`, `discretionaryDeclineAfter75`, `budget` (null = simple) {items [{id, name, category, amount,
essential, inflation (cpi|healthcare|real), realGrowth, start / end {person, age, year}, survivorShare, repeat
{everyYears, amount, person, firstAge, firstYear}, steps [{person, fromAge, fromYear, amount, label}], overrides
{"year": amount}, note}], seeded, edited, refEssential, refDiscretionary, refYear}, `goals` [{id, name, kind, amount, year, repeat, every,
essential}], `healthcare` {pre65PerPerson, medicareExtrasPerPerson, inflation, ltcPolicyDaily, pre65PremiumShare, cobraMonths,
medigapShare}, `income` [{id, name,
kind, owner, annual, startAge, endAge, cola, survivorPct, taxable, guaranteed}], `accounts` [{portfolioId, taxType
(roth|pretax|taxable|hsa|cash), owner (0 primary | 1 spouse | 2 joint, joint only for taxable / cash), include}], `outsideAssets` [{id, name, type (roth|pretax|taxable|hsa|cash|
realEstate|business|insurance|other), owner, value, costBasis, stockPct, bondPct, cashPct, intlShare, growth, spendable,
saleYear, noLoan, replaceWith {price, growth?, loanAmount, loanRate, loanYears} (real estate only; absent = sell and
rent)}], `liabilities` [{id, name, kind, balance, rate, monthlyPayment, payoffYear (0 = not given), owner
(default 2 joint), linkedAssetId (the outside asset it's on, or empty)}], `strategy` {withdrawal, rothConversion
(auto|none|bracket|irmaa|fixed), conversionBracket, conversionAmount, irmaaMaxTier, guardrails, bucketYears,
saveSurplus, conversionEnd (life|rmd)}, `assumptions` {inflation, returnAdjust, classes {id: [mean, vol]}, heirsTaxRate, stockPctAtRetirement,
stockPctAt85, paths, fatTails, model, ssDiscountRate (0.02), ssInvestReturn (0 = plan's)}, `giving` {annual, useQcd, otherItemized}, `estate` {beneficiariesReviewed,
willReviewed, hasTrust, hasPoa, hasHealthcareDirective, lifeInsurance, legacyGoal}, `setupDone`, `setupMode`
(quick|full), `spendingTypical`, `confirmed` [checklist ids whose section was saved], `skipped` [checklist ids using the
estimate], `targetSuccess` (Get on track's target, 0.80), `updated`, `updatedBy`, `version` (3). Stocks portfolios with no entry in `accounts` are linked automatically with the tax type guessed from
the name (`TaxTypes.Guess`: "Roth Contributory IRA" → roth) or taxable.

## Kiosk behaviour

- Recompute: 2 s after a profile save, when the Stocks total moves 2%+ (at most every 30 minutes), and otherwise
  once a day; results cached so the page shows at once after a restart.
- Advisor report: a background read-only `ret-` turn (`AgentHost.BackgroundPrefixes`) given the facts from
  `RetirementTools.Facts` (no wealth totals); written when the first plan exists, monthly, 10 minutes after a profile
  change once the plan is recomputed, and on demand. The reply is redacted with `MonitorPrivacy.Redact` against the real
  totals before it's saved.
- Workstream cards (`RetirementCards.Due`, unit tested): checked after every recompute and hourly by the advisor's own
  timer. The tax-loss, drift and cash-bucket cards are skipped while Stocks Concerns sent the same kind of advice in the
  last 30 days, and the other way round (`AdviceOverlap`, unit tested; the concern then shows "Already in Workstream from
  the retirement planner"). The drift card quotes the shared target line. We chose that over ScheduledJobs entries: scheduled jobs are user-created agent tasks (20 active at most),
  whereas these checks are deterministic and cost no agent turns. Each card key is sent once (e.g. `roth-2026`), at most
  6 a month: retirement's own budget, separate from the position monitor's daily turns. The Social Security decision
  card (`ss-decision-<name>-<yyyyMM>`) goes out within 90 days of a person's 62nd birthday month, full retirement age
  or the recommended age (not yet claimed): the call, every alternative with the recommended one starred (monthly,
  plan success, life-table value), the reasons, what would change it and claim-now-or-wait.
- Get on track decision card: when the plan is below the target, one `record_decision` ("Retirement: 31% vs your 80%
  target — choose a way to get on track") with the balanced plan (recommended), up to three single levers that reach the
  target and "Confirm the estimates first" when the caveat is large; the rationale has the diagnosis and every lever.
  Records only: approving records the choice, the plan changes only through Make it my plan. A new card goes out only
  when the numbers change materially (`OnTrack.Material`: success moved 5+ points, the target changed or the recommended
  plan differs) and at most once a week; the last one's numbers are in `retirement-cards.json`. Activity when Workstream
  is down.
- Agent tools: `retirement_summary()`, `retirement_scenario(changes)` (also the disability and home-care what-ifs: "what
  if my spouse became disabled at 58" → `{spouseDisabledAge: 58}`, "home care at 82 for 5 years" → `{homeCare: {person:
  0, startAge: 82, years: 5}}`; returns their figures, never wealth totals), `retirement_actions()`,
  `retirement_social_security(personAges?)` (the claiming comparison without wealth totals; "68" or "68/66" also runs
  that choice through the full plan on 1,000 paths, with deltas vs the planned ages), `retirement_get_on_track()`
  (target, diagnosis, the estimates to confirm, each lever with its what-if, the balanced plan; no wealth totals). The
  `ret-` report has a Social Security section from `socialSecurityDecision` and a Get on track section from
  `getOnTrack` in the facts.
- Get on track views (kiosk `Controls/RetirementView.OnTrack.cs`, desk `Pages/RetirementView.OnTrack.cs`, phone
  `ui/RetirementOnTrack.kt`), right under the success gauge on the Plan / Overview section: the headline, target chips
  (70 / 80 / 90%, "the confidence I'm comfortable with" slider 50-95%, saved through `/adopt`), "What does success
  mean?", Confirm these first (opens the profile section of each estimate), Why it's X%, the recommended path and each
  lever with its success, delta, "not enough on its own", alternatives, Try it (a what-if on 2,000 futures, shown under
  the row) and Make it my plan (kiosk: tap twice; desk: a confirm dialog; phone: an inline confirm; desk and phone go
  through the outbox).
- Social Security views (kiosk `Controls/RetirementView.SocialSecurity.cs`, desk `Pages/RetirementView.SocialSecurity.cs`,
  phone `ui/RetirementSocialSecurity.kt`): tabs Decision (the call per person with confidence, reasons, what would
  change my mind, claim now or wait a year, the alternatives, health), Benefit by age (today's $ / with COLAs),
  Break-even (four ways of counting, crossover markers, discount rate ±0.25%), Longevity, Plan impact (the grid plus the
  older heat map), Spouse & survivor, Earnings test / tax / Medicare. Health and the discount rate save straight to the
  profile and recompute. The profile editors take the statement amounts, its date, the earnings record (paste / CSV),
  a statement import (pictures or PDF, reviewed first), health and the life table, the healthcare shares (pre-65
  premium, COBRA months, Medigap) and when conversions stop, and the owner (you / spouse / joint) of every account.
- Budget editors (Spending section, Simple | Budget): kiosk `Controls/RetirementView.Budget.cs` (touch-sized: summary
  line, required vs discretionary bars by year, the item list (tap to open the editor: name, amount, required, survivor
  share, category, how it grows, from / until by age or year, life stages, a repeat, hand-set years; Done redraws), Add an
  item, Start over from the typical budget, and the year grid: names fixed on the left, years scrolling sideways, required
  / discretionary / total rows, tap a cell for a flyout that sets or clears that year); desk `Pages/RetirementView.Budget.cs`
  (the switch in Spending & healthcare and its own "Budget (year by year)" section with the same chart, list, inline
  editor and grid; cells are TextBlocks with one flyout; redraws through `Later()`; the grid is expanded locally with
  `Budget.Expand`, so it follows unsaved edits); phone `ui/RetirementEditor.kt` `BudgetSection` (items with their
  timeline in words and as bars, an editor bottom sheet with every field incl. one-year amounts, the yearly totals as a
  vertical list (every 5 years or every year); Budget asks the kiosk to seed it (`POST /api/retirement/budget`), Simple
  removes it locally; no sideways grid and no nested horizontal scrollers).
- Export to Excel (desk only, `Pages/RetirementView.Export.cs`): a top-bar button, enabled only while the Stocks eye is
  revealed (tooltip "Tap the eye to export (the workbook includes account totals)"); a save picker, then
  `RetirementWorkbook.Build` (from the results and profile the desk already has, plus the last what-if) written by
  `XlsxWriter` (ClosedXML). Sheets: Summary (titled "Private — contains account totals": headline, decisions incl. the
  claiming ages and Get on track, top recommendations, next 12 months, generated time, disclaimer), Year by year (every
  year column, net worth as a live formula, lifetime SUMs), Budget (items × years with SUMIF required / discretionary and
  SUM totals), Outcomes (fan percentiles, ruin ages), Social Security (benefit by age, break-evens, each choice through the
  plan, recommendation), Roth & strategies (conversion strategies, plan by year with totals, withdrawal order, guardrails,
  RMDs), Stress tests, What-if (the last run, else a note), Assumptions & sources (links as hyperlinks, estimated values
  flagged), Inputs (the profile flattened). Each block is an Excel table (sort / filter), the first header row is frozen
  (plus label columns), currency / percent formats, widths fitted.

## Hosting the views in the Stocks Retirement tab

The Stocks pages own the eye, the 5-minute re-hide and (on the phone) FLAG_SECURE; each Retirement view takes the
reveal state and reports interactions.

- Kiosk (`MainWindow.RetirementPanel`, already initialized by `StartRetirement`): put the control in the tab, set
  `RetirementPanel.Revealed = _revealed` whenever the eye changes, subscribe `RetirementPanel.Interacted += KeepRevealed`
  once, and call `RetirementPanel.Show()` when the tab opens. StocksPage needs a way to get it, e.g. a
  `UIElement? RetirementContent` property MainWindow sets after `StartRetirement()`.
- Desk (`Pages/RetirementView.cs`): `_ret ??= new RetirementView(Desk); _ret.Interacted += KeepRevealed;` then
  `host.Content = _ret.Root; _ret.Revealed = _revealed; _ = _ret.RefreshAsync();`, and set `_ret.Revealed` in the reveal
  setter. It scrolls itself: host it in a fixed-height Grid row, not inside another ScrollViewer.
- Phone (`ui/RetirementScreen.kt`): `RetirementPanel(vm, revealed = revealed, onInteract = { lastTouch = System.currentTimeMillis() }, modifier = Modifier.fillMaxSize())`.
