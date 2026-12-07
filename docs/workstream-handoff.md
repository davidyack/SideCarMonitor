# Workstream tile: remaining work (handoff)

You're picking up the Workstream tile for SideCar on the kiosk PC (Windows). Read `CLAUDE.md` at the repo root first and follow its "How we work" rules: propose before building, **stop and check in with the user after each milestone below**, ask before system installs, and commit/push checkpoints to `origin/main` only when things build and work.

## Background

- **Workstream = CoWorkStream Personal**, the local triage queue that agents publish into (decision, draft, signal, prepared, incident). It has **nothing to do with PMCollab**: don't use `PmCollabMcp.cs` or the PMCollab `workstream_*` tools.
- CoWorkStream Personal is a Node app from the `davidyack/MissionControl` repo (`packages/personal-app`, npm package `@pmcollab/coworkstream-personal-app`, binary `coworkstream`).
  - It listens only on `127.0.0.1:7100`, with its data in `%USERPROFILE%\.coworkstream\` (`items.db`, `token`, `attestation.json`).
  - REST: `GET /api/inbox?filter=pending` returns `{items:[{id, category, title, payload, attribution, status, createdAt, ...}]}`.
  - Actions: `POST /api/inbox/{id}/{action}` with a JSON body. Allowed actions: approve, reject, modify, ready, reschedule, need-more, acknowledge, dig-deeper, open-draft, request-changes, approve-bundle, request-review, investigate, escalate, resolve, advance, request-more, delegate, defer, ignore.
  - Event stream: SSE at `GET /api/inbox/stream`. MCP: streamable HTTP at `POST /mcp`.
  - Auth: `Authorization: Bearer <token file contents>`.
  - Until the first-run wizard has been completed in a browser, every `/api/*` and `/mcp` call answers 412.
  - REST actions are **not** published to the SSE stream; MCP `record_*` calls are.
- MCP tools on `/mcp`:
  - Publish a card: `record_decision(summary, options[{id,label,description}], recommended_option, rationale, urgency)`, `record_prepared(topic, context_blob, sources)`, `record_signal(severity, title, body, source)`, `record_draft(target, draft_text)`, `record_incident(severity, summary, evidence, suggested_recovery)`.
  - Read: `get_workstream(filter)`, `get_resolved_items(since_cursor)`.
  - Act: `approve_task(task_id, decision: approve|reject|modify)` (destructive), `pause_agent(reason)`, `escalate_issue(item_id, to)`.
  - Every publish tool takes an optional `attribution` string ("framework > subagent > role"). Urgency is one of low/medium/high/critical; severity is one of info/warning/error/critical.
  - 2025-era clients must send `Accept: application/json, text/event-stream`. Replies are plain JSON or SSE.
- **Decisions already made with the user:**
  1. Run CoWorkStream on the kiosk PC as a startup task. The kiosk is its only client. The phone, tablet and desk reach it through the kiosk gateway, so CoWorkStream itself is never exposed to the network.
  2. In chat, **only user turns** may resolve cards (approve, reject, resolve, escalate, pause). Background turns may read the queue and publish signal or prepared cards, never resolve or pause.
  3. SideCar publishes its own cards sparingly at first: incidents from System alert events, and decisions a to-do review is waiting on.
  4. Card actions from the phone or desk are sent only while the kiosk is reachable. They are **not** queued in the outbox.

## Already done (merged to main, PR #1), but never built or run

- `src/SideCarMonitor/Services/CoWorkStream.cs`: client. It reads the token file, re-reads on SSE events and every 60 s, has `ActAsync(id, action, option, note, actor)`, caches the last good list in `%LOCALAPPDATA%\SideCarMonitor\coworkstream.json`, and has `Card` with `Verbs`, `Options`, `Alert`, `Group` and `ToJson()`.
- `src/SideCarMonitor/Controls/WorkStreamPage.cs`: kiosk touch page.
- `src/SideCarMonitor/MainWindow.WorkStream.cs`: tile, Activity entries (`Source` "workstream"), popup and voice.
- Home tile in `MainWindow.xaml`, at the top of column 4 above a shortened X tile. Tile switcher entry in `MainWindow.Switcher.cs`.
- `coWorkStream` block in `Models/AppSettings.cs` and `settings.sample.json`.
- `ActivityRules` "workstream" case, plus a test in `tests/SideCarTasks.Tests/ActivityRulesTests.cs`.
- CLAUDE.md bullet "Workstream tile".

This code was written in a Linux container with no .NET SDK, **so expect some compile errors**; fix them.

---

## Milestone 1: get the kiosk side working (finish this first)

1. **Ask the user before installing anything.** Install Node.js LTS (20+) if `node --version` fails, e.g. `winget install OpenJS.NodeJS.LTS`.
2. `npm install --global @pmcollab/coworkstream-personal-app`.
   - If it isn't on npm, tell the user. The fallback is to clone `davidyack/MissionControl`, run `npm install` at its root, then run `node packages/personal-app/bin/coworkstream.js`.
   - CoWorkStream's docs only promise macOS/Linux (Windows "under WSL2"). Try native Windows first: `better-sqlite3` has Windows prebuilds. Report what happens.
3. Run `coworkstream`, open `http://localhost:7100/` and **have the user complete the first-run wizard** (it's their eligibility attestation; don't answer it for them). Check that `%USERPROFILE%\.coworkstream\token` exists. Never print the token.
4. Make it start with Windows: a Scheduled Task at logon running `coworkstream`, hidden. Ask the user first.
5. Build: `dotnet build src/SideCarMonitor/SideCarMonitor.csproj` (the SDK is in `C:\Program Files\dotnet`). Fix the errors. Then run `dotnet test tests/SideCarTasks.Tests`.
6. Test end to end. Stop SideCarMonitor before SideCarAgent when restarting.
   - Publish test cards through MCP with a small script that POSTs JSON-RPC `initialize`, then `tools/call` `record_decision`, `record_incident` and `record_signal`, using the bearer token.
   - Check the tile count and title.
   - Check the page: filters, detail, one Approve button per option with the recommended one starred, and the second-tap confirm.
   - Check the popup (Open goes to the card), the voice outside 22:00–07:00, and the Activity entries.
   - Approve and Reject a card and confirm the change shows on the dashboard.
   - Stop `coworkstream`: the tile and page should say why, keep the cached list, and add a System event once a read has worked. Start it again: the "back" event should appear.
7. Check the touch sizes on the real 7" screen, especially the shortened X tile. The tile position was my call (the grid was full); ask the user if they'd like it elsewhere.
8. Update the CLAUDE.md bullet if anything changed. Suggest a checkpoint commit and push to `origin/main`. **Check in with the user.**

## Milestone 2: chat through MCP (agent tools)

**Done (built, unit tested, not yet run against a live CoWorkStream):** the agent tools and guards. Agent: `workstream_list(filter?)`, `workstream_card(id)`, `workstream_act(id, action, option?, note?)`, `workstream_publish(kind, fields)` host tools in `src/SideCarAgent/Program.cs` and a system prompt paragraph next to Context.dev. Kiosk: `Services/CoWorkStreamTools.cs` (dispatched in `MainWindow.xaml.cs`), rules in `src/SideCarTasks/WorkStreamRules.cs` with `tests/SideCarTasks.Tests/WorkStreamRulesTests.cs` (guards, id/action/option checks, publish fields). SideCar's own cards are done too (`Services/WorkStreamPublisher.cs`, behind `coWorkStream.publish`; see CLAUDE.md). Still to do: the live test with chat and voice.

- [x] Agent side tools + prompt
- [x] Kiosk dispatch + `CoWorkStreamTools` (reads/acts via REST, publishes via `/mcp` with attribution)
- [x] Guards, id/action validation, `coworkstream-actions.log`, System events for failures and refusals
- [x] SideCar's own cards (`record_incident` from alert System events, `record_decision` from to-do review questions resolved when answered in To-do, `coWorkStream.publish`)
- [ ] Live test with kiosk chat and voice

Follow the Context.dev pattern exactly: the agent never reaches the network itself, and the kiosk answers the tools over the stdin/stdout pipe.

- **Agent side** (`src/SideCarAgent/Program.cs`, see `HostTool("context_call", …)` around line 264): add host tools.
  - `workstream_list(filter?)`: waiting cards, compact.
  - `workstream_card(id)`: full card.
  - `workstream_act(id, action, option?, note?)`.
  - `workstream_publish(kind: signal|prepared|decision|incident|draft, fields)`.
  - Describe them in the system prompt next to the Context.dev paragraph (around line 516): "CoWorkStream is the user's agent triage queue; resolve a card only when the user asks in this turn."
- **Kiosk side**: dispatch them in `MainWindow.xaml.cs` beside `"context_tools" or "context_call" => ContextDevAsync(call)` (around line 1567), handled by a new `Services/CoWorkStreamTools.cs`.
  - Reading and acting reuse `CoWorkStream` (REST): `Cards`, `ActAsync(..., actor: "chat")`.
  - Publishing goes through CoWorkStream's `/mcp` (`record_*`), so the SSE stream fires.
  - **Done:** the MCP client in `CoWorkStream.cs` (`PublishAsync(tool, args)`: initialize once per process, keeps `Mcp-Session-Id`, 2025 Accept header, JSON or SSE replies, re-initializes once on a lost session, `record_*` only). Scheduled jobs (`Services/ScheduledJobs.cs`) already publish their results through it as `record_prepared` / `record_decision`. Built, not yet run against a live CoWorkStream.
  - Always pass `attribution: "SideCar > <turn kind>"`.
- **Guards** (as in `ContextDevMcp.cs`, `IsBackgroundTurn` around line 113):
  - Background turns (`review-`, `brief-`, `idea-`, `li-`, `xr-`, `mail-`, `prep-`, `share-`, `lp-`, or no user text) may only list, read and publish `signal`/`prepared`.
  - `act`, and publishing decision/incident/draft, need a user turn. A refusal is a System event.
  - Validate the id with the pattern `^[A-Za-z0-9._:\-]{1,256}$` and the action against the allowed set.
  - Log every call to `%APPDATA%\SideCarMonitor\coworkstream-actions.log` (tool, time, id, action, ok/error; no card text). Failures are System events, deduped to once per 30 min.
- **SideCar's own cards** (decision 3):
  - When `SystemEvents.Report(..., alert: true)` fires, publish a `record_incident` (severity warning or error), deduped by headline for 6 h.
  - When a to-do review adds a question to Needs me, publish a `record_decision` with the options if the review gave them, otherwise acknowledge/later.
  - Keep both behind a setting `coWorkStream.publish` (default true).
- **Test** with the kiosk chat and voice: "what's waiting for me?", "approve the Contoso one" (user turn: works), a background review trying to approve (refused, System event), and a published signal appearing on the tile within a second or two.
- Update CLAUDE.md, checkpoint, **check in with the user.**

## Milestone 3: gateway, then phone/tablet, then desk (check in between each)

**Done (built, not yet run end to end):** gateway `GET /api/workstream`, `POST /api/workstream/{id}/action` and `workstream` in `/api/summary` (`Services/Gateway.WorkStream.cs`); phone/tablet tile, `ui/WorkStreamScreen.kt`, `SideCarClient.workStream`/`workStreamAction` (live, never queued) and the tile switcher entry; desk `Pages/WorkStreamPage.cs`, home tile and rail entry. Kiosk, desk and phone build; `dotnet test` passes. Still to do: try it on a real phone, tablet and desk PC against the running kiosk (list, filters, approve with option, reject, out-of-reach message). Skipped as optional (ask the user): the phone "Workstream" notification channel and desk `Alerts` for new decisions/incidents.

**Gateway** (`src/SideCarMonitor/Services/Gateway.cs`, next to `/api/ideas` around line 510):
- `GET /api/workstream` returns `{connected, problem, lastRead, dashboard:false, items:[card.ToJson()...]}`. It serves the cached list when offline.
- `POST /api/workstream/{id}/action` with `{action, option?, note?}` calls `ActAsync(..., actor: "phone"|"desk")` and returns `{ok, error?}`.
- Pass the Idempotency-Key middleware as the other POSTs do. Clients must not queue these actions (decision 4).
- Add a workstream count to `/api/status` if the home tiles read their counts from it there.

**Phone + tablet** (`android/app/src/main/kotlin/app/sidecarmonitor/`):
- A Workstream home tile.
- `ui/WorkStreamScreen.kt`: list with All / Needs you / Review / Watch filters and a detail view, using `ui/Adaptive.kt` two panes at ≥ 840dp like To-do and Activity.
- One Approve per decision option with the recommended one starred, the card's verbs, and a confirm step for approve/reject/resolve/escalate/approve-bundle.
- `SideCarClient` calls. Reads go through the read cache. Actions are sent live and never through the Outbox: when the kiosk is out of reach, show "Kiosk out of reach, try again" and keep the card.
- A tile switcher entry (`ui/TileSwitcher.kt`).
- Optional, ask the user: a notification for new decisions and incidents, on the same 15-minute check as `reminders/WeatherAlerts.kt`, on a new channel "Workstream".
- Build with `gradlew.bat assembleDebug` via `Start-Process ... --no-daemon` (see CLAUDE.md).

**Desk** (`src/SideCarDesk/Pages/WorkStreamPage.cs` on `DeskPage`, like `IdeasPage.cs`):
- The same list and detail, plus the rail entry (`MainWindow.Rail.cs`).
- Actions sent once, not queued (`KioskClient.PostOnceAsync`).
- Optional desk notifications through `Alerts` for new decisions and incidents.

Update CLAUDE.md after each, checkpoint, **check in with the user.**

## Milestone 4: polish

- [x] Briefs: `workstream: {waiting, needsYou, top3 titles, newSinceLastBrief, resolvedSinceLastBrief}` is in the morning/evening brief facts (`MainWindow.BriefFacts.cs`, built by `SideCarTasks/BriefFacts.cs`, unit tested), alongside new `stocks`, `retirement` and `scheduled` sections.
- Kiosk Activity: maybe a Workstream filter (phone and desk too). Ask the user first.
- Make sure CLAUDE.md describes the final state.

## Don'ts

- Never print, log or commit the CoWorkStream token. Never put it in settings.json or send it to the agent.
- Don't bind CoWorkStream to anything but 127.0.0.1, and don't open firewall ports.
- Don't change the agent sandbox or the `AllowlistProxy` allowlist for this; the kiosk answers the tools.
- Don't answer the CoWorkStream attestation wizard on the user's behalf.
