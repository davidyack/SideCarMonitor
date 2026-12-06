# Stock position monitoring (agreed plan, not built yet)

Build after the Stocks holding kinds/privacy work and the Scheduled jobs + Workstream publish work are merged.
Read CLAUDE.md first (Stocks tile, Scheduled jobs, Workstream bullets).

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
- No dollar amounts in cards (%, shares, prices only) - same privacy rule as the Stocks screens.
- The agent never gets the Tradier token; stock/filing tools are kiosk-answered, read-only.
- Every run logged; failures are System events.

## SEC EDGAR
- Read-only, via the kiosk (agent tools kiosk-answered), e.g. company submissions JSON and filing documents.
- **User-Agent must identify the tool honestly** (SEC fair access policy): `SideCar/1.0 evadrm+sec@gmail.com` (the user chose
  this Gmail alias; use it ONLY in requests to sec.gov, nowhere else). Never a browser User-Agent. Stay well under 10 req/s.
- Map tickers to CIK via SEC's company tickers file (cache).
