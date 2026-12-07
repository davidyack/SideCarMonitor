# Stock position monitoring (agreed plan; built, see "What was built" at the end)

Read CLAUDE.md first (Stocks tile, Scheduled jobs, Workstream, Position monitoring bullets).

## What the user asked for
Each position has a **Monitor** flag (default off). When on, SideCar watches it the way a hedge fund manager watches key
positions and advises through Workstream on anything significant, or actions that would protect or maximize the position.
The user rejected rigid rules: **no fixed thresholds or per-position caps**. Everything scales to each stock's own behaviour,
and the agent uses judgement.

## Design
- **Monitor flag** per holding (kiosk, phone, desk: holding detail switch, badge in lists, column in import review).
- **Position file (thesis)**: when Monitor is turned on, the agent writes and then maintains a brief per position: why own it,
  what matters for this name, what would change the view, key dates, levels worth watching, how sensitive the name is.
  Visible on the holding page; the user can correct it (e.g. "I hold WES for the distribution").
- **Agent sets its own cadence**: each review ends with when/why to look next (earnings date, filing due, ex-dividend,
  CD maturity); it books those as scheduled jobs. A light daily sweep across monitored names catches surprises.
- **Wake-ups are relative, not fixed**: unusual vs the stock's own history: daily move in units of its recent volatility
  (e.g. > ~2 sigma), gaps/intraday vs its ATR, volume vs its own average for the time of day, multi-day drift; new filings,
  earnings and key dates always wake it. The agent tunes sensitivity per position and records why in the position file.
  Wake-ups only trigger a look; the agent decides whether anything is worth telling.
- **Research it does**: results (earnings releases/calls, guidance, segments vs expectations); SEC filings (8-K, 10-Q/10-K
  incl. risk-factor and guidance changes, Form 4 insiders, 13D/G, S-3/424B offerings, DEF 14A); analyst rating/target changes;
  short interest; unusual options activity (Tradier options chains = market data only); dividend/distribution changes (MLPs:
  WES, PAGP, AMLP); peers/sector; macro drivers per name (oil/gas, rates for REIT/CDs, defense budgets, freight); news via
  web_search and Context.dev; position weight and concentration.
- **Weekly review** per monitored position + a short portfolio-level note (concentration, correlated bets, CD ladder, cash drag).
- **Delivery via Workstream** (CoWorkStream `record_*` through the kiosk's MCP client): `prepared` for research reviews,
  `signal` for something significant now, `decision` for recommended actions (trim/add/hedge/rebalance/roll a CD/alert level)
  with options + recommended + rationale. No quota; quiet when nothing matters; record what was reviewed so "what did you look
  at on LMT this week?" can be answered.
- **Budget**: no per-position cap; one overall daily budget of ~40 background turns (setting), spent where activity is. If it
  runs short, publish a Workstream note saying so (user asked to be told if the budget is too low).

## Fixed guardrails
- Never trades or touches the Tradier account; approving a card only records the decision. Tradier stays read-only market data
  via `TradierPolicy`; anything else only through an approval card, never automatic orders.
- Never the account's or a portfolio's total value in cards; gains / losses and today's moves in $ or %, shares and prices are fine (same privacy rule as the Stocks screens: only account totals are masked).
- The agent never gets the Tradier token; stock/filing tools are kiosk-answered, read-only.
- Every run logged; failures are System events.

## SEC EDGAR
- Read-only, via the kiosk (agent tools kiosk-answered), e.g. company submissions JSON and filing documents.
- **User-Agent must identify the tool honestly** (SEC fair access policy): `SideCar/1.0 evadrm+sec@gmail.com` (the user chose
  this Gmail alias; use it ONLY in requests to sec.gov, nowhere else). Never a browser User-Agent. Stay well under 10 req/s.
- Map tickers to CIK via SEC's company tickers file (cache).

## What was built
- **Monitor flag** (`Holding.Monitor`, `StocksService.SetMonitor`): stocks / ETFs (market wake-ups) and CDs / bonds (maturity
  reminders and the portfolio note); cash and "other" can't be monitored. Switch + position file on the holding detail and a ◉
  badge in the lists on kiosk, phone and desk. No import-review column: turn it on per holding (decided to keep imports simple).
- **Position files**: one JSON per symbol (shared by every portfolio holding it) in `%APPDATA%\SideCarMonitor\position-files\`,
  written by a setup turn when Monitor is turned on and maintained by every look; the user's notes ("Add a note" on all three
  apps, or telling the assistant in chat) are kept separately, shown first, and the agent must respect them and can't remove them.
- **Wake-ups** (`src/SideCarTasks/MonitorSignals.cs`, unit tested): move in σ of the stock's own ~60-day volatility, gap and
  range in ATR(14), volume vs its own average for the time of day (U-shaped session curve on the daily average, since intraday
  volume history isn't kept), 5/20-day drift; every threshold divided by the per-position sensitivity the agent tunes; de-duped.
  Events: new SEC filings (morning + after the close), earnings (day after), ex-dividend (2 days before), CD maturity (30/7/0
  days), the agent's own follow-ups.
- **Cadence**: daily sweep after the close on trading days (Tradier calendar), weekly review per position spread over the
  configured days, weekly portfolio note; the agent books its own one-time follow-ups with `schedule_task(..., symbol)` from
  monitor turns (the only background exception to scheduling; monitored symbols only, ≤ 3 waiting each, ≤ 120 days ahead,
  delivered back into the monitor and its budget).
- **Budget**: `stocks.monitorDailyTurns` (40) turns a day overall; non-urgent work waits for tomorrow when it's spent (urgent wake-ups
  have a small reserve) and one Workstream note a day says so.
- **Research tools** (kiosk-answered, read-only): `stocks_positions`, `stocks_quote`, `stocks_history`, `stocks_options_summary`,
  `stocks_fundamentals`, `sec_filings`, `sec_filing_text`, `position_file_get/update`, plus web_search, Context.dev read tools and decide.
- **Delivery**: `record_prepared` / `record_signal` / `record_decision` ("SideCar > position monitor"), Activity as the fallback;
  any figure matching the account's or a portfolio's total value is masked before publishing (gains / losses and today's moves in $ are allowed); nothing ever trades.
- **SEC EDGAR**: `Services/SecEdgar.cs` with the honest User-Agent above (sec.gov only), < 5 req/s, cached ticker map and
  submissions, filing text cut to MD&A / risk factors / guidance / 8-K items + press release.
- Not built yet: short interest and analyst rating feeds beyond what web_search / Context.dev find; briefs mentioning the monitor.


## Weekly stock pitch (built; see CLAUDE.md "Weekly stock pitch and options ideas")
User: "Once a week pitch a stock with details via Workstream that would improve each non-401(k) account."
- One pitch per account per week (skip accounts tagged 401(k) in the retirement profile; until accounts are tagged, ask/skip
  rather than guess). Background read-only turn (own small budget or the monitor's), spread across the week.
- The pick must improve THAT account given its tax type and current holdings: fill a gap or diversify (sector/factor/geography),
  improve the risk budget (lower risk concentration, raise equity-equivalent exposure efficiently), fit the tax location (taxable:
  tax-efficient/low-dividend growth or munis; Roth: highest expected growth; IRA: income/bonds/REITs), avoid overlap and
  wash-sale conflicts, respect the user's notes and past passes.
- Pitch content (PM style, opinionated): ticker + one-line thesis; why it fits this account (before/after weights, risk share,
  overlap); valuation and fundamentals; catalysts and dates; bull/base/bear with 12-month targets and probabilities; key risks
  and what would make it wrong; suggested size (% of account), entry plan (e.g. buy in 2 tranches, limit below $X), funding source
  (cash / trim which holding); scenario stats from PositionScenarios; sources.
- Delivered as a Workstream decision card (attribution "SideCar > weekly pitch"): options "Buy ~X% (recommended)", "Smaller
  starter", "Add to watchlist / monitor", "Pass" (records only; never trades). Track outcomes of past pitches (price since pitch)
  and show a pitch scorecard on Insights; learn from passes.
- No total account or portfolio $ in cards; per-holding amounts OK.

## Weekly options ideas (built; see CLAUDE.md "Weekly stock pitch and options ideas")
User: "Tag accounts as option enabled and each week prepare pitches on 3 options deals."
- Per-account flags (Stocks account settings, all 3 apps; stored with the portfolio): `optionsEnabled` and an approval level
  (1 covered calls / cash-secured puts, 2 + long calls/puts, 3 + spreads, 4 naked - default 1 if unset). Cash-secured puts and
  spreads (and the weekly pitch's cash funding) never use the cash the retirement plan keeps for its cash bucket
  (`AllocationTargets.SpendableCash`); when only bucket cash is left they're skipped with a note. IRAs/Roths: no naked,
  no margin; respect the level. Only option-enabled accounts get ideas.
- Each week: 3 options ideas across those accounts (background read-only turn + quant from Tradier option chains, which are market
  data under TradierPolicy), e.g. covered calls on held shares (≥ 100 shares), cash-secured puts on names the user would like to own
  (from the stock pitch / watchlist / monitored names) funded by the account's cash, collars to protect a big gain, defined-risk
  spreads where the level allows.
- Each idea: strategy, underlying, expiry, strikes, contracts, net premium/debit (mid, with bid/ask spread and liquidity: OI,
  volume), max profit / max loss, breakeven(s), probability of profit and of assignment (from delta/IV), annualized return on
  capital / yield, IV vs its own history (IV rank), Greeks summary, earnings/ex-dividend dates inside the window (early assignment
  risk on calls before ex-div), capital/collateral required and % of account, how it fits the holding/account (e.g. "caps LMT
  upside at $X for 3.1% in 45 days"), exit/management plan (take profit at 50%, roll rules, what to do at expiry), and an
  opinionated recommendation with confidence. Liquidity filter: skip wide spreads / thin OI.
- Delivered as Workstream decision cards (attribution "SideCar > options ideas"): "Place as proposed (recommended)", "Adjust
  strikes", "Pass" - records only, never trades; the user places orders themselves. Track outcomes (expired/assigned/P&L at
  expiry from later quotes) on an options scorecard.
- No total account / portfolio $ in cards; per-position amounts and collateral OK.

## What was built (weekly pitch and options ideas)
- Account settings in Stocks (portfolio "…" > Account settings on kiosk, desk, phone): `optionsEnabled` + `optionsLevel` (1-4,
  default 1) stored on the portfolio in portfolios.json (absent in older files = off / 1); owner and tax type shown read-only from
  the retirement profile, with "Set in Retirement" when the account isn't tagged.
- Weekly pitch: `Services/WeeklyPitch.cs` + `src/SideCarTasks/PitchRules.cs` (unit tested). Two `pitch-` turns per pitch
  (propose, then write) within `stocks.pitchTurnsPerWeek`; candidates are rule-checked by the kiosk; PositionScenarios and the
  account's risk before / after for the suggested size; one Workstream decision per account per week; decisions recorded from
  SideCar's own card actions (`CoWorkStream.Acted`); a card resolved directly in CoWorkStream shows as "handled in Workstream"
  (its option isn't visible). "Watchlist / monitor" turns Monitor on only when the name is already held in that account; otherwise
  the name goes on the pitch watchlist (used for cash-secured put ideas). Scorecard vs SPY in pitches.json.
- Top contenders (user: "I want to be able to click on them to see what the risk is as well as the reward"): every name the
  agent proposes stays on the pitch (`Contenders`: symbol, name, sector, why, fit, rank, passed / failed checks, price when
  proposed, winner; old `Rejected` strings are mapped on load; `src/SideCarTasks/PitchContenders.cs`, unit tested). Each opens a
  risk vs reward drill-down (`GET /api/stocks/pitches/{id}/contender/{symbol}`, built on demand with the winner's quant, cached
  ~4 h): reward (median / P90 of the position, expected return, dividends), risk (P10, chance of loss, drawdown, 95% $ at risk,
  volatility, beta), the account before → after, correlation with what it holds, drawdown analogs, events, a summary line and a
  rule verdict vs the winner. Research runs the `scn-` analyst for a contender (scenarios budget); "Pitch this instead" sends one
  Workstream decision per pitch and name.
- Options ideas: `Services/OptionsIdeas.cs` + `src/SideCarTasks/OptionsIdeas.cs` (`OptionsIdeaRules`) and Black-Scholes /
  implied vol / IV rank in `OptionsMath.cs` (unit tested). Chains with Tradier greeks (computed from the mid when missing), daily
  ATM IV snapshots for IV rank, one `opt-` turn for the week's rationale, three Workstream decisions, outcomes at expiry.
- Not built: rolling suggestions on open option positions (SideCar doesn't see orders or fills), per-lot covered-call tax
  checks (a covered call on a short-term lot can change its holding period: noted in the plan text only).