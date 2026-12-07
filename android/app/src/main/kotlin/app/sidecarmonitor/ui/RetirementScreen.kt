package app.sidecarmonitor.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.LinkAnnotation
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextLinkStyles
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withLink
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.NOT_ON_KIOSK
import app.sidecarmonitor.data.Outbox
import app.sidecarmonitor.data.RetFormat
import app.sidecarmonitor.data.RetPlan
import app.sidecarmonitor.data.RetProfileInfo
import app.sidecarmonitor.data.RetRecommendation
import app.sidecarmonitor.data.RetScenario
import app.sidecarmonitor.data.RetSsOption
import app.sidecarmonitor.data.RetStrategy
import app.sidecarmonitor.data.RetStress
import app.sidecarmonitor.data.RetThisYear
import app.sidecarmonitor.data.RetYear
import app.sidecarmonitor.data.RetirementInfo
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.put

/**
 * The Retirement tab of Stocks (docs/retirement-planner.md): a dashboard (success gauge, can-I-retire answer,
 * sustainable spending, essential coverage, lifetime tax, net worth, tax buckets), sections with Canvas charts (cash
 * flow, wealth fan and stress tests, Social Security grid and break-evens, Roth conversions and taxes, allocation vs glide
 * path, Medicare / insurance / estate), the action plan, live what-if sliders, the advisor report, assumptions with
 * sources, and the profile wizard / editor. Phone: one column with section chips; tablet (two panes): the dashboard on
 * the left, the chosen section on the right. Reads use the read cache; the profile save goes through the outbox;
 * what-if, Write a fresh report and Recompute are live only.
 *
 * Privacy: wealth totals ([Total] in PlanResult.cs: net worth, investable, account-type values, projected wealth, legacy,
 * stress-test end wealth, estate) show "$•••••" unless [revealed], including the fan chart's axis labels and its tap
 * detail. Income, spending, taxes, conversions, deltas and percentages always show.
 *
 * Hosting (paste into the Stocks Retirement tab; the host owns the eye, FLAG_SECURE and the 5-minute re-hide, and
 * `lastTouch` is the timer it restarts):
 * ```
 * RetirementPanel(vm, revealed = revealed, onInteract = { lastTouch = System.currentTimeMillis() },
 *     modifier = Modifier.fillMaxSize())
 * ```
 */
@Composable
fun RetirementPanel(vm: AppViewModel, revealed: Boolean, onInteract: () -> Unit, modifier: Modifier = Modifier) {
    var info by remember { mutableStateOf<RetirementInfo?>(null) }
    var loadError by remember { mutableStateOf<String?>(null) }
    var reload by remember { mutableIntStateOf(0) }
    var screen by rememberSaveable { mutableStateOf("") } // "", "editor"
    var editorSection by rememberSaveable { mutableStateOf("household") }
    // Set when the editor was opened from the checklist / an assumed value: only that section shows.
    var focusTitle by rememberSaveable { mutableStateOf<String?>(null) }
    var focusItem by rememberSaveable { mutableStateOf<String?>(null) }
    var qsError by remember { mutableStateOf<String?>(null) }
    var section by rememberSaveable { mutableStateOf("overview") }
    var message by remember { mutableStateOf<String?>(null) }
    var profile by remember { mutableStateOf<RetProfileInfo?>(null) }
    var busy by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val interact by rememberUpdatedState(onInteract)
    val twoPane = isTwoPane()

    LaunchedEffect(reload) {
        while (true) {
            val k = vm.kiosk
            if (k == null) loadError = "Not paired" else runCatching { k.retirement() }
                .onSuccess { info = it; loadError = null }
                .onFailure { e -> loadError = if (e.message?.contains("404") == true) NOT_ON_KIOSK else "Can't reach the kiosk" }
            val i = info
            val fast = i != null && (i.computing || i.state == "computing" || i.report?.status == "writing")
            delay(if (fast) 5_000 else 60_000)
        }
    }

    fun loadProfile(then: (RetProfileInfo) -> Unit = {}) {
        val k = vm.kiosk ?: run { message = "Not paired"; return }
        scope.launch {
            runCatching { k.retirementProfile() }
                .onSuccess { profile = it; then(it) }
                .onFailure { message = "Can't load the profile: the kiosk is out of reach and nothing is saved on the phone" }
        }
    }

    fun openEditor(at: String = "household", title: String? = null, item: String? = null) {
        message = null; profile = null; editorSection = at; focusTitle = title; focusItem = item; screen = "editor"; loadProfile()
    }

    /** A checklist item or an assumed value: just its section of the profile. */
    val openFocus: (String, String?, String) -> Unit = { section, item, title -> openEditor(editorSectionFor(section), title, item ?: "") }

    /** Quick start through the outbox: the kiosk fills the profile and computes. */
    fun quickStart(input: JsonObject) {
        val k = vm.kiosk ?: run { qsError = "Not paired"; return }
        scope.launch {
            busy = true
            val r = k.retirementQuickStart(input)
            busy = false
            when (r) {
                is Outbox.Result.Sent -> { qsError = null; message = "Building your plan…"; reload++ }
                is Outbox.Result.Offline -> { qsError = null; message = "Saved on the phone: your plan is built when the kiosk is back in reach" }
                is Outbox.Result.Refused -> qsError = r.reason
            }
        }
    }

    /** Skip (use the estimate) or bring back a checklist item. */
    val mark: (String, String) -> Unit = { item, action ->
        vm.kiosk?.let { k ->
            scope.launch {
                when (val r = k.retirementImprove(item, action)) {
                    is Outbox.Result.Sent -> reload++
                    is Outbox.Result.Offline -> message = "Saved on the phone: it goes to the kiosk when it's back in reach"
                    is Outbox.Result.Refused -> message = "Couldn't update the checklist: ${r.reason}"
                }
            }
        }
    }

    /** Get on track → Make it my plan / the target, through the outbox. */
    val adopt: (JsonObject?, Double?, String) -> Unit = { changes, target, done ->
        vm.kiosk?.let { k ->
            scope.launch {
                when (val r = k.retirementAdopt(changes, target)) {
                    is Outbox.Result.Sent -> { message = done; reload++ }
                    is Outbox.Result.Offline -> message = "Saved on the phone: it goes to the kiosk when it's back in reach"
                    is Outbox.Result.Refused -> message = "Couldn't update the plan: ${r.reason}"
                }
            }
        } ?: run { message = "Not paired" }
    }

    /** Saves through the outbox: sent now, or kept on the phone and sent when the kiosk is back. */
    fun save(p: JsonObject, done: String, leave: Boolean = true) {
        val k = vm.kiosk ?: run { message = "Not paired"; return }
        scope.launch {
            busy = true
            val r = k.retirementSaveProfile(p)
            busy = false
            when (r) {
                is Outbox.Result.Sent -> {
                    val problems = runCatching {
                        (kotlinx.serialization.json.Json.parseToJsonElement(r.body).jsonObject["problems"] as? JsonArray)
                            ?.mapNotNull { (it as? JsonPrimitive)?.content }
                    }.getOrNull().orEmpty()
                    message = done + (if (problems.isNotEmpty()) " · " + problems.joinToString(" ") else "")
                    if (leave) screen = ""
                    reload++
                }
                is Outbox.Result.Offline -> { message = "Saved on the phone: it goes to the kiosk when it's back in reach"; if (leave) screen = "" }
                is Outbox.Result.Refused -> message = "Couldn't save: ${r.reason}"
            }
        }
    }

    fun start(what: String, started: String) {
        val k = vm.kiosk ?: run { message = "Not paired"; return }
        scope.launch {
            busy = true
            message = k.retirementStart(what) ?: started
            busy = false
            reload++
        }
    }

    val markBeneficiaries = {
        loadProfile { pi ->
            val doc = ProfileDoc(pi.profile)
            doc.set("estate.beneficiariesReviewed", java.time.LocalDate.now().toString())
            save(doc.root, "Beneficiaries marked reviewed today", leave = false)
        }
    }

    /** One profile change saved straight away (health, the discount rate), through the outbox. */
    val quickSave: (String, (ProfileDoc) -> Unit) -> Unit = { done, change ->
        loadProfile { pi ->
            val doc = ProfileDoc(pi.profile)
            change(doc)
            save(doc.root, done, leave = false)
        }
    }

    if (screen.isNotEmpty()) BackHandler { screen = "" }
    else if (!twoPane && section != "overview") BackHandler { section = "overview" }

    CompositionLocalProvider(LocalRetReveal provides revealed) {
        Box(modifier.pointerInput(Unit) {
            awaitPointerEventScope { while (true) { awaitPointerEvent(PointerEventPass.Initial); interact() } }
        }) {
            val pi = profile
            when {
                screen.isNotEmpty() && pi == null -> Column(Modifier.fillMaxSize().padding(16.dp)) {
                    RetButton("Back", SideCarColors.Panel) { screen = "" }
                    Text(message ?: "Loading the profile…", Modifier.padding(top = 16.dp), color = if (message != null) SideCarColors.Amber else SideCarColors.Muted)
                }
                screen.isNotEmpty() && pi != null -> Readable(900.dp) {
                    RetirementEditor(pi, busy = busy, message = message, onBack = { screen = "" }, kiosk = vm.kiosk, initialSection = editorSection,
                        focusTitle = focusTitle, focusItem = focusItem, budget = info?.results?.budget, onBudgetSeed = {
                            vm.kiosk?.let { k ->
                                scope.launch {
                                    busy = true
                                    val r = k.retirementBudget("seed")
                                    busy = false
                                    when (r) {
                                        is Outbox.Result.Sent -> { reload++; openEditor("spending"); message = "Budget started from a typical retiree budget at your current spending. Recomputing…" }
                                        is Outbox.Result.Offline -> message = "Saved on the phone: the budget starts when the kiosk is back in reach"
                                        is Outbox.Result.Refused -> message = "Couldn't start the budget: ${r.reason}"
                                    }
                                }
                            }
                        }) { p ->
                        save(p, "Saved. Recomputing…")
                    }
                }
                else -> Column(Modifier.fillMaxSize()) {
                    val i = info
                    StatusNotes(i, loadError, message)
                    when {
                        i == null -> Text(loadError ?: "Loading the plan…", Modifier.padding(16.dp), color = SideCarColors.Muted)
                        !i.available -> Text(i.problem ?: "The retirement planner is turned off on the kiosk.", Modifier.padding(16.dp), color = SideCarColors.Muted)
                        i.state == "needsSetup" -> QuickStartScreen(busy, qsError, null, i.disclaimer, onSubmit = { quickStart(it) }, onFull = { openEditor() })
                        i.results == null -> Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                            if (i.state == "error") Text(i.problem ?: "The plan couldn't be computed.", color = SideCarColors.Alert)
                            else Row(verticalAlignment = Alignment.CenterVertically) {
                                CircularProgressIndicator(Modifier.size(28.dp), color = SideCarColors.Cobalt)
                                Text("  Computing your plan (5,000 futures)…", color = SideCarColors.Muted)
                            }
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                RetButton("Edit plan", SideCarColors.Panel) { openEditor() }
                                RetButton("Recompute", SideCarColors.Panel, enabled = !busy) { start("recompute", "Recomputing…") }
                            }
                        }
                        else -> {
                            val plan = i.results
                            val chips = if (twoPane) Sections.drop(1) else Sections
                            Row(Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp, vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                chips.forEach { (id, name) -> RetChip(name, section == id || (twoPane && section == "overview" && id == "cashflow")) { section = id } }
                                RetChip("✎ Edit plan", false) { openEditor() }
                            }
                            val body: @Composable (String) -> Unit = { s ->
                                SectionBody(s, vm, plan, i, busy,
                                    onSection = { section = it },
                                    onWriteReport = { start("report", "Writing a fresh report: it takes a few minutes") },
                                    onRecompute = { start("recompute", "Recomputing…") },
                                    onBeneficiaries = markBeneficiaries,
                                    quickSave = quickSave,
                                    onEditSs = { openEditor("ss") },
                                    onOpen = openFocus, onMark = mark, onAdopt = adopt)
                            }
                            if (twoPane) Row(Modifier.fillMaxSize()) {
                                ScrollPane(Modifier.weight(1f)) { body("overview") }
                                ScrollPane(Modifier.weight(1.25f).fillMaxHeight().background(SideCarColors.Panel.copy(alpha = 0.4f))) {
                                    body(if (section == "overview") "cashflow" else section)
                                }
                            } else ScrollPane(Modifier.fillMaxSize()) { body(section) }
                        }
                    }
                }
            }
        }
    }
}

private val Sections = listOf(
    "overview" to "Overview", "cashflow" to "Cash flow", "wealth" to "Wealth & risk", "ss" to "Social Security", "tax" to "Taxes & Roth",
    "invest" to "Investing", "protect" to "Health & estate", "actions" to "Action plan", "whatif" to "What-if", "report" to "Advisor report",
    "assumptions" to "Assumptions",
)

/** Whether wealth totals show right now (the Stocks eye). */
internal val LocalRetReveal = compositionLocalOf { false }

/** A wealth total: "$•••••" unless revealed. */
@Composable
private fun total(v: Double): String = if (LocalRetReveal.current) RetFormat.money(v) else RetFormat.MASKED

@Composable
private fun totalShort(v: Double): String = if (LocalRetReveal.current) RetFormat.short(v) else RetFormat.MASKED

@Composable
private fun ScrollPane(modifier: Modifier, content: @Composable () -> Unit) {
    Column(modifier.verticalScroll(rememberScrollState()).padding(horizontal = 12.dp, vertical = 6.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        content()
        Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
    }
}

@Composable
private fun SectionBody(
    s: String, vm: AppViewModel, plan: RetPlan, info: RetirementInfo, busy: Boolean,
    onSection: (String) -> Unit, onWriteReport: () -> Unit, onRecompute: () -> Unit, onBeneficiaries: () -> Unit,
    quickSave: (String, (ProfileDoc) -> Unit) -> Unit = { _, _ -> }, onEditSs: () -> Unit = {},
    onOpen: (String, String?, String) -> Unit = { _, _, _ -> }, onMark: (String, String) -> Unit = { _, _ -> },
    onAdopt: (JsonObject?, Double?, String) -> Unit = { _, _, _ -> },
) {
    when (s) {
        "overview" -> Overview(plan, info, onSection, onOpen, onMark, vm, onAdopt)
        "cashflow" -> CashFlowSection(plan)
        "wealth" -> WealthSection(plan)
        "ss" -> SsDecisionSection(plan, quickSave, onEditSs) { SocialSecuritySection(plan) }
        "tax" -> TaxSection(plan)
        "invest" -> InvestingSection(plan)
        "protect" -> ProtectSection(plan, onBeneficiaries)
        "actions" -> ActionsSection(plan)
        "whatif" -> WhatIfSection(vm, plan)
        "report" -> ReportSection(info, busy, onWriteReport, onRecompute)
        "assumptions" -> AssumptionsCard(plan)
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Status, setup, disclaimer

@Composable
private fun StatusNotes(info: RetirementInfo?, loadError: String?, message: String?) {
    val notes = listOfNotNull(
        info?.savedAt?.let { "Kiosk out of reach · showing saved data as of " + clock(it) },
        if (info != null && info.savedAt == null && loadError != null) loadError else null,
        if (info?.computing == true && info.results != null) "Recomputing… showing the last results" else null,
        if (info?.state == "error" && info.results != null) info.problem ?: "The last recompute failed: showing the previous results" else null,
        message,
    )
    notes.forEach { Text(it, Modifier.padding(horizontal = 16.dp, vertical = 3.dp), color = SideCarColors.Amber, fontSize = 14.sp) }
    val p = info?.results
    if (p != null && notes.isEmpty()) Text(listOfNotNull(info.computedAt?.let { "Computed " + whenText(it) }, if (p.seconds > 0) String.format(java.util.Locale.US, "%.1f s", p.seconds) else null,
        "${p.headline.paths.takeIf { it > 0 } ?: 5000} futures").joinToString(" · "), Modifier.padding(horizontal = 16.dp, vertical = 2.dp), fontSize = 12.sp, color = SideCarColors.Muted)
}

private fun clock(millis: Long): String {
    val t = java.time.Instant.ofEpochMilli(millis).atZone(java.time.ZoneId.systemDefault())
    val f = if (t.toLocalDate() == java.time.LocalDate.now()) "h:mm a" else "MMM d, h:mm a"
    return t.format(java.time.format.DateTimeFormatter.ofPattern(f, java.util.Locale.US))
}

private fun whenText(iso: String): String {
    val t = runCatching { java.time.OffsetDateTime.parse(iso).atZoneSameInstant(java.time.ZoneId.systemDefault()) }.getOrNull()
        ?: return runCatching { java.time.LocalDateTime.parse(iso.take(19)).format(java.time.format.DateTimeFormatter.ofPattern("MMM d, h:mm a", java.util.Locale.US)) }.getOrDefault(iso)
    return clock(t.toInstant().toEpochMilli())
}

@Composable
private fun SetupCard(disclaimer: String, onStart: () -> Unit) {
    Column(Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Card("Plan your retirement") {
            Text("Can you retire when you want, how much can you spend, when to claim Social Security, and how to keep taxes down. " +
                "SideCar builds the plan from your Stocks portfolios plus a few answers: birth dates, work and income, Social Security, " +
                "spending, and anything held outside Stocks.", fontSize = 15.sp, lineHeight = 22.sp)
            Text("About 5 minutes. Everything can be changed later.", fontSize = 14.sp, color = SideCarColors.Muted)
            RetButton("Set up your plan", SideCarColors.Cobalt, onClick = onStart)
        }
        Disclaimer(disclaimer)
    }
}

@Composable
private fun Disclaimer(text: String) {
    if (text.isBlank()) return
    Text("ⓘ $text", Modifier.fillMaxWidth().border(1.dp, SideCarColors.PanelBorder).padding(12.dp), fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
}

// ---------------------------------------------------------------------------------------------------------------
// Building blocks

@Composable
private fun Card(title: String, trailing: String? = null, content: @Composable () -> Unit) {
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(title, Modifier.weight(1f), fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            if (trailing != null) Text(trailing, fontSize = 13.sp, color = SideCarColors.Muted)
        }
        content()
    }
}

@Composable
private fun Stat(label: String, value: String, modifier: Modifier = Modifier, sub: String? = null, color: Color = Color.White) {
    Column(modifier) {
        Text(label, fontSize = 13.sp, color = SideCarColors.Muted)
        Text(value, fontSize = 22.sp, fontWeight = FontWeight.SemiBold, color = color, maxLines = 1, overflow = TextOverflow.Ellipsis)
        if (sub != null) Text(sub, fontSize = 12.sp, color = SideCarColors.Muted)
    }
}

@Composable
private fun StatRow(vararg stats: @Composable (Modifier) -> Unit) {
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) { stats.forEach { it(Modifier.weight(1f)) } }
}

@Composable
private fun KV(label: String, value: String, color: Color = Color.White) {
    Row(Modifier.fillMaxWidth().padding(vertical = 1.dp)) {
        Text(label, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
        Text(value, fontSize = 14.sp, color = color, fontWeight = FontWeight.Medium)
    }
}

@Composable
private fun Badge(text: String, color: Color) {
    Text(text, Modifier.background(color).padding(horizontal = 8.dp, vertical = 3.dp), fontSize = 12.sp, color = Color.White, fontWeight = FontWeight.SemiBold)
}

@Composable
private fun Bullet(text: String) {
    Row { Text("•  ", fontSize = 14.sp, color = SideCarColors.Muted); Text(text, fontSize = 14.sp, lineHeight = 20.sp) }
}

@Composable
private fun Hint(text: String) = Text(text, fontSize = 12.sp, color = SideCarColors.Muted)

private fun deltaColor(v: Double, goodWhenUp: Boolean = true): Color = when {
    v == 0.0 -> SideCarColors.Muted
    (v > 0) == goodWhenUp -> SideCarColors.Ok
    else -> SideCarColors.Alert
}

private fun categoryColor(c: String): Color = when (c) {
    "tax" -> SideCarColors.Cobalt; "income" -> SideCarColors.Teal; "investing" -> SideCarColors.Emerald; "insurance" -> SideCarColors.Mauve
    "estate" -> SideCarColors.Steel; "healthcare" -> SideCarColors.Crimson; "spending" -> SideCarColors.Amber; else -> SideCarColors.PanelBorder
}

// ---------------------------------------------------------------------------------------------------------------
// Overview (dashboard)

@Composable
private fun Overview(plan: RetPlan, info: RetirementInfo, onSection: (String) -> Unit, onOpen: (String, String?, String) -> Unit = { _, _, _ -> }, onMark: (String, String) -> Unit = { _, _ -> },
    vm: AppViewModel? = null, onAdopt: (JsonObject?, Double?, String) -> Unit = { _, _, _ -> }) {
    val h = plan.headline
    val verdictColor = RetColors.success(h.success)
    Card("Can you retire?") {
        val text: @Composable () -> Unit = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (h.verdict.isNotBlank()) Badge(h.verdict, verdictColor)
                Text(h.canRetireAnswer.ifBlank { "Retiring at ${RetFormat.age(h.retireAge)} works in ${RetFormat.pct(h.success)} of futures." },
                    fontSize = 17.sp, lineHeight = 24.sp)
                h.earliestRetireAge?.let { Text("Earliest age with 85% confidence: ${RetFormat.age(it)}", fontSize = 14.sp, color = SideCarColors.Muted) }
            }
        }
        if (isWide()) Row(verticalAlignment = Alignment.CenterVertically) {
            SuccessGauge(h.success, h.successLow, h.successHigh)
            Box(Modifier.padding(start = 16.dp).weight(1f)) { text() }
        } else {
            Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) { SuccessGauge(h.success, h.successLow, h.successHigh) }
            text()
        }
        Text("Parametric ${RetFormat.pct(h.parametricSuccess)} · Historical ${RetFormat.pct(h.historicalSuccess)} · range across models ${RetFormat.pct(h.successLow)}–${RetFormat.pct(h.successHigh)}" +
            (if (h.samplingError > 0) " · ±" + String.format(java.util.Locale.US, "%.1f", h.samplingError * 100) + " pts sampling" else "") + " · headline uses ${h.model}",
            fontSize = 12.sp, color = SideCarColors.Muted)
        Hint("Success = every year's spending is met to the end of the plan. The outer ring is the range across both models.")
    }

    // Get on track: the centerpiece right under the gauge (RetirementOnTrack.kt).
    if (vm != null) OnTrackCard(plan.onTrack, vm, onAdopt, onOpen)

    // The data-quality warnings are the checklist now (no duplicates); cross-check warnings stay inside it.
    AccuracyCard(plan.accuracy, onOpen, onMark)

    ThisYearCard(plan.thisYear)

    Card("Spending a year", "today's dollars") {
        RetCompareBars(listOf(
            Triple("You plan", h.currentSpending, RetColors.Spend),
            Triple("Sustainable (80%)", h.sustainableSpending80, RetColors.success(if (h.sustainableSpending80 >= h.currentSpending) 1.0 else 0.75)),
            Triple("Very safe (90%)", h.sustainableSpending90, RetColors.Ss),
        ))
        val gap = h.sustainableSpending80 - h.currentSpending
        Text(if (gap >= 0) "Room to spend about ${RetFormat.money(gap)} more a year at 80% confidence."
            else "About ${RetFormat.money(-gap)} a year more than is sustainable at 80% confidence.", fontSize = 14.sp, color = deltaColor(gap))
    }

    Card("Essential spending covered by guaranteed income") {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(RetFormat.pct(h.essentialCoveredPct), fontSize = 26.sp, fontWeight = FontWeight.SemiBold, color = RetColors.Ss)
            RetMeter(h.essentialCoveredPct, RetColors.Ss, Modifier.padding(start = 12.dp).weight(1f), marker = 1.0)
        }
        Text("${RetFormat.money(h.guaranteedIncome)} of Social Security and pensions vs ${RetFormat.money(h.essentialNeed)} essential need incl. healthcare" +
            (if (h.guaranteedYear > 0) " (from ${h.guaranteedYear})" else ""), fontSize = 13.sp, color = SideCarColors.Muted)
    }

    Card("Taxes over the plan") {
        StatRow(
            { m -> Stat("Lifetime tax", RetFormat.short(h.lifetimeTax), m, "today's dollars") },
            { m -> Stat("Effective rate", RetFormat.pct(h.effectiveTaxRate, 1), m) },
            { m -> Stat("IRMAA", RetFormat.short(h.lifetimeIrmaa), m, "Medicare surcharges") },
        )
    }

    Card("Net worth", if (LocalRetReveal.current) null else "tap the eye to show") {
        StatRow({ m -> Stat("Net worth", total(h.netWorth), m) }, { m -> Stat("Investable", total(h.investable), m) })
        StatRow({ m -> Stat("Liabilities", total(h.liabilities), m) }, { m -> Stat("Median at the end", total(h.medianEndWealth), m, "10th pct ${totalShort(h.p10EndWealth)}") })
        if (kotlin.math.abs(h.propertyEquity) >= 1) KV("Property equity (value less loans)", total(h.propertyEquity))
        KV("Median after-tax legacy", total(h.medianLegacy))
    }

    Card("Where it's held") { TaxBucketBars(plan.buckets, LocalRetReveal.current) }

    if (plan.recommendations.isNotEmpty()) Card("Top moves", "${plan.recommendations.size} in the plan") {
        plan.recommendations.sortedBy { it.priority }.take(3).forEach { RecommendationRow(it, compact = true) }
        RetButton("See the action plan", SideCarColors.PanelBorder) { onSection("actions") }
    }

    AssumedValuesCard(plan.accuracy, onOpen)

    if (plan.problems.isNotEmpty()) Card("Check your inputs") { plan.problems.forEach { Text("⚠ $it", fontSize = 14.sp, color = SideCarColors.Amber) } }
    Disclaimer(plan.disclaimer.ifBlank { info.disclaimer })
}

/** What has to happen by December 31, on the whole year's income (nothing shows when there's nothing to do). */
@Composable
private fun ThisYearCard(t: RetThisYear) {
    if (t.year <= 0) return
    val any = t.rothConversion >= 0.5 || t.rmd >= 0.5 || t.qcd >= 0.5 || t.gainHarvestRoom >= 0.5 || t.marginalRate > 0 || t.irmaaHeadroom != null || t.notes.any { it.isNotBlank() }
    if (!any) return
    Card("This year (by Dec 31, ${t.year})", if (t.daysLeft > 0) "${t.daysLeft} days left" else null) {
        if (t.rothConversion >= 0.5) KV("Roth conversion", RetFormat.money(t.rothConversion) + " · adds ${RetFormat.money(t.conversionTax)} tax" + (if (t.conversionRate > 0) " (${RetFormat.pct(t.conversionRate, 1)})" else ""), RetColors.Conversion)
        if (t.rmd >= 0.5) KV("RMD for the year", RetFormat.money(t.rmd) + (if (t.qcd >= 0.5) " · QCDs ${RetFormat.money(t.qcd)} count" else ""))
        else if (t.qcd >= 0.5) KV("QCD giving", RetFormat.money(t.qcd))
        if (t.gainHarvestRoom >= 0.5) KV("0% gains room", RetFormat.money(t.gainHarvestRoom))
        if (t.marginalRate > 0) KV("Marginal rate (next \$1,000)", RetFormat.pct(t.marginalRate, 1) + (if (t.bracket > 0) " · ${RetFormat.pct(t.bracket)} bracket" else ""))
        t.irmaaHeadroom?.takeIf { !it.isNaN() && !it.isInfinite() }?.let { KV("IRMAA headroom (${t.year + 2} premiums)", RetFormat.money(it)) }
        t.notes.filter { it.isNotBlank() }.forEach { Bullet(it) }
        Hint("These use the whole year's income" + (if (t.taxableIncome >= 0.5) " (taxable income about ${RetFormat.money(t.taxableIncome)}, MAGI ${RetFormat.money(t.magi)})." else "."))
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Cash flow

@Composable
private fun CashFlowSection(plan: RetPlan) {
    val years = plan.years
    var sel by rememberSaveable { mutableStateOf(years.indexOfFirst { it.year == plan.household.retireYear }.coerceAtLeast(0)) }
    Card("Income and spending by year", "today's dollars") {
        IncomeChart(years, plan.household.retireYear, sel, { sel = it })
        Hint("Bars: where each year's money comes from. White line: spending incl. healthcare and debt. Red dashes: tax. Tap a year.")
        years.getOrNull(sel)?.let { YearDetail(it, plan.household.married) }
    }
    val b = plan.bucket
    if (b.ladder.isNotEmpty()) {
        var ls by remember { mutableStateOf<Int?>(null) }
        Card("Cash bucket and CD ladder", "${RetFormat.age(b.years)} years") {
            LadderTimeline(b, ls) { ls = it }
            ls?.let { b.ladder.getOrNull(it) }?.let { y ->
                Text("${y.year}: need ${RetFormat.money(y.need)} · guaranteed ${RetFormat.money(y.guaranteed)} · from cash ${RetFormat.money(y.covered)} · ${y.source}", fontSize = 13.sp)
            }
            KV("Target", RetFormat.money(b.target))
            KV("Cash now", total(b.cashNow))
            KV("Years covered now", RetFormat.age(Math.round(b.coveredYears * 10) / 10.0))
            KV("Success with / without the bucket", "${RetFormat.pct(b.successWith)} / ${RetFormat.pct(b.successWithout)}")
            b.maturities.forEach { KV("${it.name}" + (it.date?.let { d -> " · matures ${RetFormat.date(d)}" } ?: ""), RetFormat.money(it.value)) }
            if (b.refillRule.isNotBlank()) Text(b.refillRule, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
        }
    }
}

/** The tapped year's numbers (the chart's tooltip card). */
@Composable
private fun YearDetail(y: RetYear, married: Boolean) {
    Column(Modifier.fillMaxWidth().background(SideCarColors.Background).border(1.dp, SideCarColors.PanelBorder).padding(12.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
        val ages = y.ages.mapIndexed { i, a -> if (y.alive.getOrElse(i) { true }) a.toString() else "†" }.joinToString(" / ")
        Text("${y.year} · age${if (married) "s" else ""} $ages", fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
        @Composable fun line(label: String, v: Double, c: Color = Color.White) { if (v > 0.5) KV(label, RetFormat.money(v), c) }
        Text("Money in", fontSize = 12.sp, color = SideCarColors.Muted, modifier = Modifier.padding(top = 4.dp))
        line("Wages + business", y.work); line("Social Security", y.ss); line("Pensions", y.pensions); line("RMDs", y.rmd)
        line("From taxable", y.wdTaxable); line("From pre-tax", y.wdPretax); line("From Roth", y.wdRoth); line("From cash / HSA", y.wdCash + y.wdHsa)
        line("Roth conversion (moved, not spent)", y.conversion, RetColors.Conversion); line("QCD to charity", y.qcd)
        Text("Money out", fontSize = 12.sp, color = SideCarColors.Muted, modifier = Modifier.padding(top = 4.dp))
        line("Living + goals + giving", y.spending); line("Healthcare", y.healthcare); line("IRMAA", y.irmaa); line("Long-term care", y.ltc); line("Debt payments", y.debt)
        line("Tax", y.tax, RetColors.Tax)
        if (y.tax > 0) Text("Federal ${RetFormat.money(y.federalTax)} · state ${RetFormat.money(y.stateTax)} · payroll ${RetFormat.money(y.payrollTax)} · ${RetFormat.pct(y.bracket)} bracket" +
            (if (y.irmaaTier > 0) " · IRMAA tier ${y.irmaaTier}" else "") + " · MAGI ${RetFormat.money(y.magi)} (nominal)", fontSize = 12.sp, color = SideCarColors.Muted)
        if (y.shortfall > 0) KV("Shortfall", RetFormat.money(y.shortfall), SideCarColors.Alert)
        KV("Balance at year end", total(y.endTotal))
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Wealth & risk

@Composable
private fun WealthSection(plan: RetPlan) {
    val h = plan.headline
    val fan = plan.fan
    var sel by remember { mutableStateOf<Int?>(null) }
    val revealed = LocalRetReveal.current
    Card("Investable wealth across 5,000 futures", "today's dollars") {
        FanChart(fan, revealed, sel, { sel = it })
        sel?.let { i ->
            val age = fan.ages.getOrNull(i); val yr = fan.years.getOrNull(i)
            Text("Age $age ($yr): 10th ${totalShort(fan.p10.getOrElse(i) { 0.0 })} · median ${totalShort(fan.p50.getOrElse(i) { 0.0 })} · 90th ${totalShort(fan.p90.getOrElse(i) { 0.0 })}", fontSize = 14.sp)
        } ?: Hint(if (revealed) "Tap a year for its percentiles." else "Amounts are hidden: tap the eye to show them. Tap a year for its percentiles.")
        StatRow({ m -> Stat("Median at the end", total(h.medianEndWealth), m) }, { m -> Stat("Bad case (10th)", total(h.p10EndWealth), m) })
    }
    if (plan.ruinAges.isNotEmpty()) Card("When money runs short", "share of all futures") {
        RuinHistogram(plan.ruinAges)
        val peak = plan.ruinAges.maxByOrNull { it.share }
        Text("In ${RetFormat.pct(1 - h.success)} of futures spending can't be met at some point" + (peak?.let { "; most often around age ${it.age}" } ?: "") + ".",
            fontSize = 14.sp, color = SideCarColors.Muted)
    }
    if (plan.stress.isNotEmpty()) Card("Stress tests") { plan.stress.forEach { StressRow(it) } }
    val ro = plan.rolling
    if (ro.periods > 0) Card("Every historical retirement period", if (ro.firstStart > 0) "${ro.firstStart}–${ro.lastStart}" else null) {
        Text("${ro.survived} of ${ro.periods} last · ${RetFormat.pct(ro.successRate)}", fontSize = 20.sp, fontWeight = FontWeight.SemiBold, color = RetColors.success(ro.successRate))
        RetMeter(ro.successRate, RetColors.success(ro.successRate))
        if (ro.historyYears > 0) Hint("Each period uses ${ro.historyYears} years of actual history (no reshuffling).")
        ro.worst.forEach { w ->
            KV("Starting in ${w.startYear}", (if (w.survives) "lasts" else "runs short" + (w.ruinAge?.let { " at $it" } ?: "")) + " · ends with ${total(w.endWealth)}",
                if (w.survives) SideCarColors.Ok else SideCarColors.Alert)
        }
        if (ro.note.isNotBlank()) Hint(ro.note)
    }
    val g = plan.guardrails
    Card("Spending guardrails") {
        StatRow({ m -> Stat("Fixed spending", RetFormat.pct(g.fixedSuccess), m, "success") },
            { m -> Stat("With guardrails", RetFormat.pct(g.guardrailsSuccess), m, "success", deltaColor(g.guardrailsSuccess - g.fixedSuccess)) })
        KV("Deepest discretionary cut (bad case)", String.format(java.util.Locale.US, "%.0f%%", g.worstCutPct))
        KV("Median spending fixed / guardrails", "${RetFormat.money(g.medianSpendingFixed)} / ${RetFormat.money(g.medianSpendingGuardrails)}")
        if (g.rule.isNotBlank()) Text(g.rule, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
    }
}

@Composable
private fun StressRow(s: RetStress) {
    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(s.name, Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            Text(RetFormat.pct(s.success), fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = RetColors.success(s.success))
            s.successDelta?.let { Text("  ${RetFormat.pts(it)}", fontSize = 13.sp, color = deltaColor(it)) }
        }
        RetMeter(s.success, RetColors.success(s.success))
        Text(s.description, fontSize = 13.sp, color = SideCarColors.Muted)
        Text((if (s.survives) "✓ Money lasts" else "✗ Runs short" + (s.ruinAge?.let { " at $it" } ?: "")) + " · ends with ${total(s.endWealth)}",
            fontSize = 13.sp, color = if (s.survives) SideCarColors.Ok else SideCarColors.Alert)
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Social Security

@Composable
private fun SocialSecuritySection(plan: RetPlan) {
    val ss = plan.socialSecurity
    val married = plan.household.married
    var sel by remember { mutableStateOf<RetSsOption?>(null) }
    Card("Best claiming ages") {
        val best = if (married) "${RetFormat.age(ss.bestPrimary)} and ${RetFormat.age(ss.bestSpouse)}" else RetFormat.age(ss.bestPrimary)
        val now = if (married) "${RetFormat.age(ss.currentPrimary)} and ${RetFormat.age(ss.currentSpouse)}" else RetFormat.age(ss.currentPrimary)
        Text("Claim at $best", fontSize = 22.sp, fontWeight = FontWeight.SemiBold)
        Text(if (ss.bestGain > 0) "${RetFormat.delta(ss.bestGain)} after tax over the plan vs your current $now" else "Your current choice ($now) is already the best.",
            fontSize = 14.sp, color = deltaColor(ss.bestGain))
        plan.household.people.forEach { p ->
            KV(p.name, "${RetFormat.money(p.pia)}/mo at FRA ${RetFormat.age(p.fraAge)}" + (if (p.piaEstimated) " (estimated)" else "") + " · claims at ${RetFormat.age(p.claimAge)}")
        }
    }
    if (ss.grid.isNotEmpty()) Card("Every pair of claiming ages", "after-tax legacy vs now, \$K") {
        val cols = ss.grid.map { it.spouseAge }.distinct().size
        if (cols > 1) {
            Text("Rows: ${plan.household.people.getOrNull(0)?.name ?: "you"} · columns: ${plan.household.people.getOrNull(1)?.name ?: "spouse"}", fontSize = 12.sp, color = SideCarColors.Muted)
            SsHeatmap(ss, sel, { sel = it })
            Hint("White frame: your current choice. ★ best. Tap a cell.")
        } else {
            val maxAbs = ss.grid.maxOf { kotlin.math.abs(it.legacyDelta) }
            ss.grid.sortedBy { it.primaryAge }.forEach { o ->
                Row(Modifier.fillMaxWidth().heightIn(min = 40.dp).clickable { sel = o }, verticalAlignment = Alignment.CenterVertically) {
                    Text("Claim at ${RetFormat.age(o.primaryAge)}", Modifier.width(110.dp), fontSize = 14.sp)
                    RetDeltaBar(o.legacyDelta, maxAbs, Modifier.weight(1f))
                    Text(RetFormat.delta(o.legacyDelta), Modifier.width(96.dp).padding(start = 8.dp), fontSize = 13.sp, color = deltaColor(o.legacyDelta))
                }
            }
        }
        sel?.let { o ->
            Column(Modifier.fillMaxWidth().background(SideCarColors.Background).border(1.dp, SideCarColors.PanelBorder).padding(12.dp)) {
                Text(if (married) "Claim at ${RetFormat.age(o.primaryAge)} and ${RetFormat.age(o.spouseAge)}" else "Claim at ${RetFormat.age(o.primaryAge)}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                KV("Lifetime benefits", RetFormat.money(o.lifetimeBenefits))
                KV("Lifetime tax", RetFormat.money(o.lifetimeTax))
                KV("Legacy vs your current choice", RetFormat.delta(o.legacyDelta), deltaColor(o.legacyDelta))
                KV("After-tax legacy", total(o.legacy))
            }
        }
    }
    if (ss.curves.isNotEmpty()) Card("Cumulative benefits and break-even", "${plan.household.people.getOrNull(0)?.name ?: ""}") {
        SsCurves(ss.curves)
        retSsBreakEvens(ss.curves).forEach { Bullet("Claiming at ${it.later} catches up with ${it.earlier} at age ${it.age}") }
    }
    if (ss.notes.isNotEmpty()) Card("Notes") { ss.notes.forEach { Bullet(it) } }
}

// ---------------------------------------------------------------------------------------------------------------
// Taxes & Roth

@Composable
private fun TaxSection(plan: RetPlan) {
    val roth = plan.roth
    Card("Roth conversions", roth.window.ifBlank { null }) {
        val applied = roth.strategies.firstOrNull { it.id == roth.applied }
        Text(applied?.name ?: "No conversions", fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
        if (roth.recommended != roth.applied) Text("Recommended: " + (roth.strategies.firstOrNull { it.id == roth.recommended }?.name ?: roth.recommended), fontSize = 14.sp, color = SideCarColors.Amber)
        StatRow({ m -> Stat("Convert this year", RetFormat.money(roth.thisYearAmount), m) },
            { m -> Stat("Tax on it", RetFormat.money(roth.thisYearTax), m, if (roth.thisYearRate > 0) RetFormat.pct(roth.thisYearRate, 1) + " of it" else null) })
        if (roth.plan.isNotEmpty()) {
            Row(Modifier.fillMaxWidth().padding(top = 6.dp)) {
                listOf("Year" to 0.8f, "Age" to 0.6f, "Convert" to 1.2f, "Bracket" to 0.9f, "Tax" to 1f, "Rate" to 0.7f).forEach { (h, w) ->
                    Text(h, Modifier.weight(w), fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                }
            }
            roth.plan.forEach { r ->
                Row(Modifier.fillMaxWidth().heightIn(min = 28.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("${r.year}", Modifier.weight(0.8f), fontSize = 14.sp)
                    Text("${r.age}", Modifier.weight(0.6f), fontSize = 14.sp)
                    Text(RetFormat.money(r.amount), Modifier.weight(1.2f), fontSize = 14.sp, color = RetColors.Conversion)
                    Text(RetFormat.pct(r.bracket) + if (r.irmaaTier > 0) " · T${r.irmaaTier}" else "", Modifier.weight(0.9f), fontSize = 14.sp)
                    Text(RetFormat.money(r.tax), Modifier.weight(1f), fontSize = 14.sp)
                    Text(if (r.rate > 0) RetFormat.pct(r.rate, 1) else "–", Modifier.weight(0.7f), fontSize = 14.sp)
                }
            }
            Hint("Today's dollars. T = IRMAA tier reached. Tax = what the conversion adds (incl. Social Security taxation and phase-outs); rate = tax ÷ amount.")
        }
    }
    if (roth.strategies.isNotEmpty()) Card("Conversion strategies compared", "after-tax legacy vs none") {
        val maxAbs = roth.strategies.maxOf { kotlin.math.abs(it.legacyDelta) }
        roth.strategies.forEach { s ->
            CompareRow(s.name + (if (s.id == roth.recommended) " ★" else ""), s.legacyDelta, maxAbs,
                "converts ${RetFormat.short(s.totalConverted)} · tax ${RetFormat.short(s.lifetimeTax)}" + (if (s.lifetimeIrmaa > 0) " · IRMAA ${RetFormat.short(s.lifetimeIrmaa)}" else "") +
                    " · success ${RetFormat.pct(s.success)} · legacy ${totalShort(s.legacy)}", s.id == roth.applied)
        }
    }
    if (plan.withdrawal.isNotEmpty()) Card("Withdrawal order compared") {
        val maxAbs = plan.withdrawal.maxOf { kotlin.math.abs(it.legacyDelta) }
        plan.withdrawal.forEach { w: RetStrategy ->
            CompareRow(w.name + (if (w.id == plan.withdrawalRecommended) " ★" else ""), w.legacyDelta, maxAbs,
                "success ${RetFormat.pct(w.success)} · tax ${RetFormat.short(w.lifetimeTax)} · legacy ${totalShort(w.legacy)}", w.id == plan.withdrawalRecommended)
        }
    }
    if (plan.rmds.isNotEmpty()) {
        var sel by remember { mutableStateOf<Int?>(null) }
        Card("Required minimum distributions", "today's dollars") {
            RmdBars(plan.rmds, sel) { sel = it }
            sel?.let { plan.rmds.getOrNull(it) }?.let { r -> Text("${r.year} (age ${r.age}): RMD ${RetFormat.money(r.amount)}" + (if (r.qcd > 0) " · ${RetFormat.money(r.qcd)} as QCD" else ""), fontSize = 14.sp) }
        }
    }
    if (plan.taxLoss.isNotEmpty()) Card("Tax-loss harvesting candidates") {
        plan.taxLoss.forEach { t ->
            Column(Modifier.padding(vertical = 3.dp)) {
                Row { Text("${t.symbol} · ${t.account}", Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold); Text("worth ${RetFormat.money(t.taxValue)}", fontSize = 14.sp, color = SideCarColors.Ok) }
                Text("Loss ${RetFormat.money(t.loss)} on ${RetFormat.money(t.value)}" + (if (t.washSaleRisk) " · ⚠ wash-sale risk (also held in an IRA)" else ""), fontSize = 13.sp, color = if (t.washSaleRisk) SideCarColors.Amber else SideCarColors.Muted)
                if (t.note.isNotBlank()) Text(t.note, fontSize = 12.sp, color = SideCarColors.Muted)
            }
        }
    }
    if (plan.gainHarvest.any { it.room > 0 }) Card("0% capital-gains room") {
        plan.gainHarvest.filter { it.room > 0 }.forEach { KV("${it.year}", RetFormat.money(it.room)) }
        Hint("Gains you could realize at a 0% federal rate (resets basis higher).")
    }
    if (plan.businessPlans.isNotEmpty()) Card("Business retirement plans") {
        plan.businessPlans.forEach { b ->
            Column(Modifier.padding(vertical = 3.dp)) {
                Row { Text(b.name, Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold); Text("saves ${RetFormat.money(b.taxSaved)}/yr", fontSize = 14.sp, color = SideCarColors.Ok) }
                Text("Up to ${RetFormat.money(b.maxContribution)} a year", fontSize = 13.sp)
                if (b.notes.isNotBlank()) Text(b.notes, fontSize = 12.sp, color = SideCarColors.Muted, lineHeight = 17.sp)
            }
        }
    }
    val gv = plan.giving
    if (gv.annual > 0) Card("Giving and QCDs") {
        KV("Giving a year", RetFormat.money(gv.annual))
        gv.qcdFromYear?.let { KV("QCDs from", "$it · saves ${RetFormat.money(gv.qcdTaxSaved)}/yr") }
        KV("Standard deduction vs itemized", "${RetFormat.money(gv.standardDeduction)} vs ${RetFormat.money(gv.itemized)}")
        if (gv.bunchYears > 1) KV("Bunch ${gv.bunchYears} years (donor-advised fund)", "saves ${RetFormat.money(gv.bunchingTaxSaved)}/yr")
        if (gv.note.isNotBlank()) Text(gv.note, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
    }
}

/** A strategy row: name, a diverging bar of its after-tax difference, the difference, and a detail line. */
@Composable
private fun CompareRow(name: String, delta: Double, maxAbs: Double, detail: String, highlight: Boolean) {
    Column(Modifier.fillMaxWidth().background(if (highlight) SideCarColors.Cobalt.copy(alpha = 0.18f) else Color.Transparent).padding(6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(name, Modifier.weight(1f), fontSize = 14.sp, fontWeight = if (highlight) FontWeight.SemiBold else null)
            Text(RetFormat.delta(delta), fontSize = 14.sp, color = deltaColor(delta), fontWeight = FontWeight.SemiBold)
        }
        RetDeltaBar(delta, maxAbs, Modifier.fillMaxWidth().padding(vertical = 3.dp))
        Text(detail, fontSize = 12.sp, color = SideCarColors.Muted)
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Investing

@Composable
private fun InvestingSection(plan: RetPlan) {
    val a = plan.allocation
    Card("Allocation today") {
        RetMixBar(a.us, a.intl, a.bonds, a.cash)
        RetLegend(listOf(
            "US ${pct1(a.us)}" to RetColors.Us, "International ${pct1(a.intl)}" to RetColors.Intl,
            "Bonds ${pct1(a.bonds)}" to RetColors.Bonds, "Cash ${pct1(a.cash)}" to RetColors.Cash,
        ))
        // The same lines as Stocks > Insights > Concerns (one shared three-way target, cash = the bucket).
        if (a.targetLine.isNotBlank()) Text("${a.currentLine} (household) · ${a.targetLine}", fontSize = 13.sp, fontWeight = FontWeight.SemiBold, lineHeight = 18.sp)
        a.byType.forEach { t ->
            Text(taxTypeLabel(t.type), fontSize = 13.sp, color = SideCarColors.Muted, modifier = Modifier.padding(top = 4.dp))
            RetMixBar(t.us, t.intl, t.bonds, t.cash)
        }
    }
    if (a.glide.isNotEmpty()) Card("Stocks vs the glide path") {
        val planLine = plan.years.mapNotNull { y -> y.ages.firstOrNull()?.let { it to y.stockPct } }
        GlideChart(a.glide, planLine, a.us + a.intl)
        if (a.note.isNotBlank()) Text(a.note, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
    }
    val l = plan.location
    if (l.moves.isNotEmpty()) Card("Asset location", if (l.annualSavings > 0) "≈ ${RetFormat.money(l.annualSavings)}/yr" else null) {
        l.moves.forEach { Bullet(it) }
        l.suggested.forEach { t ->
            Text("Suggested ${taxTypeLabel(t.type)}", fontSize = 13.sp, color = SideCarColors.Muted, modifier = Modifier.padding(top = 4.dp))
            RetMixBar(t.us, t.intl, t.bonds, t.cash)
        }
    }
}

private fun pct1(v: Double) = String.format(java.util.Locale.US, "%.0f%%", v)
private fun taxTypeLabel(t: String) = when (t) { "pretax" -> "Pre-tax"; "roth" -> "Roth"; "taxable" -> "Taxable"; "hsa" -> "HSA"; "cash" -> "Cash"; else -> t }

// ---------------------------------------------------------------------------------------------------------------
// Health & estate

@Composable
private fun ProtectSection(plan: RetPlan, onBeneficiaries: () -> Unit) {
    if (plan.medicare.isNotEmpty()) Card("Medicare dates") {
        plan.medicare.forEach { m ->
            Column(Modifier.padding(vertical = 3.dp)) {
                Text("${m.person} turns 65 on ${RetFormat.date(m.turns65)}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                KV("Enroll between", "${RetFormat.date(m.iepStart)} – ${RetFormat.date(m.iepEnd)}")
                if (m.hsaStop.isNotBlank()) KV("Stop HSA contributions by", RetFormat.date(m.hsaStop), SideCarColors.Amber)
            }
        }
        plan.medicare.firstOrNull()?.note?.takeIf { it.isNotBlank() }?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted, lineHeight = 17.sp) }
    }
    val hsa = plan.hsa
    Card("HSA") {
        KV("Eligible", if (hsa.eligible) "Yes" else "No")
        if (hsa.limit > 0) KV("Limit / contributing", "${RetFormat.money(hsa.limit)} / ${RetFormat.money(hsa.contributing)}")
        if (hsa.note.isNotBlank()) Text(hsa.note, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
    }
    val ins = plan.insurance
    Card("Insurance and long-term care") {
        StatRow({ m -> Stat("Care a year (CO)", RetFormat.short(ins.ltcAnnualCost), m) }, { m -> Stat("3 years", RetFormat.short(ins.ltcThreeYearCost), m) },
            { m -> Stat("Success with care", RetFormat.pct(ins.ltcSuccess), m, color = RetColors.success(ins.ltcSuccess)) })
        Badge(if (ins.selfInsureLtc) "Can self-insure long-term care" else "Consider long-term-care coverage", if (ins.selfInsureLtc) SideCarColors.Emerald else SideCarColors.Amber)
        if (ins.lifeNeed > 0 || ins.lifeHave > 0) KV("Life insurance need / have", "${RetFormat.money(ins.lifeNeed)} / ${RetFormat.money(ins.lifeHave)}")
        ins.survivor.forEach { StressRow(it) }
        ins.notes.forEach { Bullet(it) }
        if (ins.ltcSource.isNotBlank()) SourceLink("Cost source", ins.ltcSource.substringBefore(' ').takeIf { it.startsWith("http") } ?: "", ins.ltcSource)
    }
    val e = plan.estate
    Card("Estate") {
        KV("Estate", total(e.estate))
        KV("Federal exemption", RetFormat.money(e.exemption) + if (e.belowExemption) " · below it" else " · above it", if (e.belowExemption) SideCarColors.Ok else SideCarColors.Amber)
        if (e.inheritedIraTax > 0) KV("Heirs' tax on inherited IRAs", RetFormat.money(e.inheritedIraTax))
        KV("Roth share of retirement money at the end", RetFormat.pct(e.rothShare))
        if (e.stepUpGains > 0) KV("Gains stepped up at death", RetFormat.money(e.stepUpGains))
        Text("Checklist", fontSize = 13.sp, color = SideCarColors.Muted, modifier = Modifier.padding(top = 4.dp))
        e.checklist.forEach { c ->
            Row(Modifier.padding(vertical = 2.dp)) {
                Text(if (c.done) "✓ " else "○ ", fontSize = 15.sp, color = if (c.done) SideCarColors.Ok else SideCarColors.Amber)
                Column {
                    Text(c.item, fontSize = 14.sp)
                    if (c.note.isNotBlank()) Text(c.note, fontSize = 12.sp, color = SideCarColors.Muted)
                }
            }
        }
        RetButton("Beneficiaries reviewed today", SideCarColors.Emerald, onClick = onBeneficiaries)
        e.notes.forEach { Bullet(it) }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Action plan

@Composable
private fun ActionsSection(plan: RetPlan) {
    if (plan.recommendations.isNotEmpty()) Card("Recommendations", "most important first") {
        plan.recommendations.sortedBy { it.priority }.forEach { RecommendationRow(it, compact = false) }
    }
    if (plan.actions.isNotEmpty()) Card("Next 12 months") {
        plan.actions.sortedBy { it.date }.groupBy { it.date.take(7) }.forEach { (month, items) ->
            val label = runCatching { java.time.YearMonth.parse(month).format(java.time.format.DateTimeFormatter.ofPattern("MMMM yyyy", java.util.Locale.US)) }.getOrDefault(month)
            Text(label, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 6.dp))
            items.forEach { a ->
                val d = runCatching { java.time.LocalDate.parse(a.date.take(10)) }.getOrNull()
                Row(Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
                    Column(Modifier.width(52.dp).background(categoryColor(a.category).copy(alpha = 0.35f)).padding(vertical = 6.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                        Text(d?.dayOfMonth?.toString() ?: "", fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
                        Text(d?.dayOfWeek?.getDisplayName(java.time.format.TextStyle.SHORT, java.util.Locale.US) ?: "", fontSize = 11.sp, color = SideCarColors.Muted)
                    }
                    Column(Modifier.padding(start = 10.dp).weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Text(a.title, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                        if (a.detail.isNotBlank()) Text(a.detail, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
                    }
                }
            }
        }
    }
}

@Composable
private fun RecommendationRow(r: RetRecommendation, compact: Boolean) {
    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp).border(1.dp, SideCarColors.PanelBorder).padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
            when (r.priority) {
                1 -> Badge("Do first", SideCarColors.Crimson)
                2 -> Badge("Next", SideCarColors.Amber)
                else -> Badge("Later", SideCarColors.Steel)
            }
            if (r.category.isNotBlank()) Badge(r.category.replaceFirstChar { it.uppercase() }, categoryColor(r.category).copy(alpha = 0.6f))
        }
        Text(r.title, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
        if (r.impact > 0) Text("≈ ${RetFormat.money(r.impact)} ${r.impactLabel}", fontSize = 14.sp, color = SideCarColors.Ok)
        r.deadline?.let { Text("By ${RetFormat.date(it)}", fontSize = 13.sp, color = SideCarColors.Amber) }
        if (!compact && r.detail.isNotBlank()) Text(r.detail, fontSize = 14.sp, color = SideCarColors.Muted, lineHeight = 20.sp)
    }
}

// ---------------------------------------------------------------------------------------------------------------
// What-if

@Composable
private fun WhatIfSection(vm: AppViewModel, plan: RetPlan) {
    val p0 = plan.household.people.getOrNull(0)
    val p1 = plan.household.people.getOrNull(1)?.takeIf { plan.household.married }
    val baseRetire = (p0?.retireAge ?: 65.0).coerceIn(50.0, 75.0).toFloat()
    val baseSs0 = (p0?.claimAge ?: 67.0).coerceIn(62.0, 70.0).toFloat()
    val baseSs1 = (p1?.claimAge ?: 67.0).coerceIn(62.0, 70.0).toFloat()
    var retire by rememberSaveable { mutableStateOf(baseRetire) }
    var spend by rememberSaveable { mutableStateOf(0f) }
    var ss0 by rememberSaveable { mutableStateOf(baseSs0) }
    var ss1 by rememberSaveable { mutableStateOf(baseSs1) }
    var ret by rememberSaveable { mutableStateOf(0f) }
    var convert by rememberSaveable { mutableStateOf(0f) }
    var result by remember { mutableStateOf<RetScenario?>(null) }
    var error by remember { mutableStateOf<String?>(null) }
    var loading by remember { mutableStateOf(false) }
    val life = remember { LifeWhatIfState() }

    val changes = buildJsonObject {
        if (retire != baseRetire) put("retireAge", retire.toDouble())
        if (spend != 0f) put("spendingDelta", spend.toDouble())
        if (ss0 != baseSs0) put("ssAge", ss0.toDouble())
        if (p1 != null && ss1 != baseSs1) put("spouseSsAge", ss1.toDouble())
        if (ret != 0f) put("returnAdjust", ret / 100.0)
        if (convert > 0f) put("convertThisYear", convert.toDouble())
        life.put(this, p1 != null)
    }
    val key = changes.toString() + "#" + life.nonce
    LaunchedEffect(key) {
        if (changes.isEmpty()) { result = null; error = null; loading = false; return@LaunchedEffect }
        delay(700) // debounce while a slider moves
        val k = vm.kiosk ?: run { error = "Not paired"; return@LaunchedEffect }
        loading = true
        val (r, e) = k.retirementWhatIf(changes)
        loading = false
        if (r != null) { result = r; error = null } else error = e
    }

    Card("What if…", if (loading) "computing…" else null) {
        WhatIfSlider("Retire at", RetFormat.age(retire.toDouble()), retire, 50f..75f, 49) { retire = it }
        WhatIfSlider("Spending a year", if (spend == 0f) "as planned" else RetFormat.delta(spend.toDouble()), spend, -50_000f..50_000f, 39) { spend = it }
        WhatIfSlider("${p0?.name ?: "You"} claims Social Security at", RetFormat.age(ss0.toDouble()), ss0, 62f..70f, 7) { ss0 = it }
        if (p1 != null) WhatIfSlider("${p1.name} claims at", RetFormat.age(ss1.toDouble()), ss1, 62f..70f, 7) { ss1 = it }
        WhatIfSlider("Returns", if (ret == 0f) "as assumed" else String.format(java.util.Locale.US, "%+.1f pts a year", ret), ret, -3f..3f, 11) { ret = it }
        WhatIfSlider("Convert to Roth this year", if (convert == 0f) "none" else RetFormat.money(convert.toDouble()), convert, 0f..200_000f, 39) { convert = it }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            RetButton("Reset", SideCarColors.PanelBorder, enabled = !changes.isEmpty()) {
                retire = baseRetire; spend = 0f; ss0 = baseSs0; ss1 = baseSs1; ret = 0f; convert = 0f; life.reset()
            }
        }
        LifeWhatIfGroups(life, plan)
        Hint("Live on the kiosk (about a second each); nothing is saved. Change the plan itself under Edit plan.")
    }

    error?.let { Text(if (it.contains("out of reach")) "Kiosk out of reach: what-ifs need it live" else it, color = SideCarColors.Amber, fontSize = 14.sp, modifier = Modifier.padding(horizontal = 4.dp)) }
    val r = result
    if (changes.isEmpty()) Hint("Move a slider to see how the plan changes.")
    else if (r != null) {
        Card("Result", r.description.ifBlank { null }) {
            StatRow(
                { m -> Stat("Success", RetFormat.pct(r.success), m, RetFormat.pts(r.successDelta), deltaColor(r.successDelta)) },
                { m -> Stat("Sustainable spending", RetFormat.short(r.sustainableSpending), m, RetFormat.delta(r.sustainableDelta), deltaColor(r.sustainableDelta)) },
            )
            StatRow(
                { m -> Stat("Lifetime tax", RetFormat.delta(r.lifetimeTaxDelta), m, "IRMAA ${RetFormat.delta(r.lifetimeIrmaaDelta)}", deltaColor(r.lifetimeTaxDelta, goodWhenUp = false)) },
                { m -> Stat("After-tax legacy", RetFormat.delta(r.legacyDelta), m, "now ${totalShort(r.legacy)}", deltaColor(r.legacyDelta)) },
            )
            if (r.medianEndWealth != 0.0 || r.medianEndDelta != 0.0) KV("Median left at the end", "${RetFormat.delta(r.medianEndDelta)} · now ${totalShort(r.medianEndWealth)}", deltaColor(r.medianEndDelta))
            if (r.thisYearTaxDelta != 0.0) KV("Tax this year", RetFormat.delta(r.thisYearTaxDelta), deltaColor(r.thisYearTaxDelta, goodWhenUp = false))
            r.ruinAge?.let { KV("Median shortfall age", "$it", SideCarColors.Alert) }
            LifeWhatIfResults(r)
            r.notes.forEach { Bullet(it) }
        }
        if (r.fanP50.isNotEmpty()) {
            var sel by remember { mutableStateOf<Int?>(null) }
            Card("Median wealth: plan vs what-if", "today's dollars") {
                FanChart(plan.fan, LocalRetReveal.current, sel, { sel = it }, overlay = r.fanP50)
                sel?.let { i -> Text("Age ${plan.fan.ages.getOrNull(i)}: plan ${totalShort(plan.fan.p50.getOrElse(i) { 0.0 })} · what-if ${totalShort(r.fanP50.getOrElse(i) { 0.0 })}", fontSize = 14.sp) }
            }
        }
    }
}

@Composable
private fun WhatIfSlider(label: String, value: String, v: Float, range: ClosedFloatingPointRange<Float>, steps: Int, onChange: (Float) -> Unit) {
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(label, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
            Text(value, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
        Slider(v.coerceIn(range.start, range.endInclusive), onChange, Modifier.fillMaxWidth().heightIn(min = 48.dp), valueRange = range, steps = steps)
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Advisor report

@Composable
private fun ReportSection(info: RetirementInfo, busy: Boolean, onWrite: () -> Unit, onRecompute: () -> Unit) {
    val rep = info.report
    val writing = rep?.status == "writing"
    Card("Advisor report", rep?.at?.let { "written " + whenText(it) }) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            RetButton(if (writing) "Writing…" else "Write a fresh report", SideCarColors.Cobalt, enabled = !writing && !busy && info.savedAt == null, onClick = onWrite)
            RetButton(if (info.computing) "Recomputing…" else "Recompute", SideCarColors.PanelBorder, enabled = !info.computing && !busy && info.savedAt == null, onClick = onRecompute)
        }
        if (info.savedAt != null) Hint("Kiosk out of reach: these need it live.")
        when {
            writing -> Row(verticalAlignment = Alignment.CenterVertically) {
                CircularProgressIndicator(Modifier.size(20.dp), color = SideCarColors.Cobalt, strokeWidth = 2.dp)
                Text("  Writing the report (a few minutes)…", fontSize = 14.sp, color = SideCarColors.Muted)
            }
            rep?.status == "error" -> Text(rep.error ?: "The report couldn't be written.", color = SideCarColors.Alert, fontSize = 14.sp)
        }
    }
    val md = rep?.markdown
    if (!md.isNullOrBlank()) Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(16.dp)) { ReportMarkdown(md) }
    else if (!writing) Hint("No report yet. Write one: SideCar's advisor reads the whole plan and writes a plain-English review (wealth totals are never stated).")
    Disclaimer(info.results?.disclaimer?.ifBlank { null } ?: info.disclaimer)
}

/** Light markdown for the report: headings, paragraphs, bullets, numbered lines, quotes, tables, **bold**, *italic*, `code`, links. */
@Composable
private fun ReportMarkdown(text: String) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        val lines = text.replace("\r", "").split('\n')
        var i = 0
        while (i < lines.size) {
            val line = lines[i].trimEnd()
            when {
                line.isBlank() -> {}
                line.trimStart().startsWith("|") -> {
                    val rows = mutableListOf<List<String>>()
                    while (i < lines.size && lines[i].trimStart().startsWith("|")) {
                        val cells = lines[i].trim().trim('|').split('|').map { it.trim() }
                        if (!cells.all { it.matches(Regex(":?-{2,}:?")) }) rows += cells
                        i++
                    }
                    i--
                    MdTable(rows)
                }
                line.startsWith("#") -> {
                    val level = line.takeWhile { it == '#' }.length
                    Text(inlineMd(line.trimStart('#', ' ')), fontSize = when (level) { 1 -> 22.sp; 2 -> 19.sp; else -> 17.sp }, fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.padding(top = if (level <= 2) 10.dp else 6.dp))
                }
                line.matches(Regex("^\\s*(-{3,}|\\*{3,}|_{3,})\\s*$")) -> Box(Modifier.fillMaxWidth().padding(vertical = 4.dp).heightIn(min = 1.dp).background(SideCarColors.PanelBorder))
                line.trimStart().startsWith(">") -> Text(inlineMd(line.trimStart().trimStart('>', ' ')), Modifier.border(1.dp, SideCarColors.PanelBorder).padding(10.dp),
                    fontSize = 14.sp, color = SideCarColors.Muted, lineHeight = 20.sp)
                else -> {
                    val bullet = Regex("^(\\s*)[-*•]\\s+").find(line)
                    val number = Regex("^(\\s*)(\\d+)[.)]\\s+").find(line)
                    val indent = ((bullet ?: number)?.groupValues?.get(1)?.length ?: 0).coerceAtMost(8)
                    val body = when { bullet != null -> line.substring(bullet.range.last + 1); number != null -> line.substring(number.range.last + 1); else -> line }
                    Row(Modifier.padding(start = (indent * 6).dp)) {
                        if (bullet != null) Text("•  ", fontSize = 15.sp)
                        if (number != null) Text("${number.groupValues[2]}.  ", fontSize = 15.sp)
                        Text(inlineMd(body), fontSize = 15.sp, lineHeight = 22.sp)
                    }
                }
            }
            i++
        }
    }
}

@Composable
private fun MdTable(rows: List<List<String>>) {
    if (rows.isEmpty()) return
    val n = rows.maxOf { it.size }
    Column(Modifier.fillMaxWidth().border(1.dp, SideCarColors.PanelBorder)) {
        rows.forEachIndexed { r, cells ->
            Row(Modifier.fillMaxWidth().background(if (r == 0) SideCarColors.PanelBorder else Color.Transparent).padding(horizontal = 6.dp, vertical = 4.dp)) {
                for (c in 0 until n) Text(inlineMd(cells.getOrElse(c) { "" }), Modifier.weight(1f).padding(end = 4.dp), fontSize = 13.sp,
                    fontWeight = if (r == 0) FontWeight.SemiBold else null)
            }
        }
    }
}

private val MdLink = Color(0xFF6CB4FF)

private fun inlineMd(s: String): AnnotatedString = buildAnnotatedString {
    val token = Regex("\\*\\*(.+?)\\*\\*|(?<![*\\w])\\*(?!\\s)(.+?)\\*(?!\\w)|`([^`]+)`|\\[([^\\]]+)]\\((https?://[^)\\s]+)\\)|(https?://[^\\s)]+)")
    var at = 0
    for (m in token.findAll(s)) {
        append(s.substring(at, m.range.first))
        val g = m.groupValues
        when {
            g[1].isNotEmpty() -> withStyle(SpanStyle(fontWeight = FontWeight.SemiBold)) { append(g[1]) }
            g[2].isNotEmpty() -> withStyle(SpanStyle(fontStyle = FontStyle.Italic)) { append(g[2]) }
            g[3].isNotEmpty() -> withStyle(SpanStyle(background = Color(0xFF2A2F3A))) { append(g[3]) }
            g[4].isNotEmpty() -> withLink(LinkAnnotation.Url(g[5], TextLinkStyles(SpanStyle(color = MdLink, textDecoration = TextDecoration.Underline)))) { append(g[4]) }
            else -> withLink(LinkAnnotation.Url(g[6], TextLinkStyles(SpanStyle(color = MdLink, textDecoration = TextDecoration.Underline)))) { append(g[6]) }
        }
        at = m.range.last + 1
    }
    append(s.substring(at))
}

// ---------------------------------------------------------------------------------------------------------------
// Assumptions

@Composable
private fun AssumptionsCard(plan: RetPlan) {
    val a = plan.assumptions
    Card("Assumptions", if (a.tablesYear > 0) "tax tables ${a.tablesYear}" else null) {
        KV("Inflation", RetFormat.pct(a.inflation, 1))
        KV("Healthcare inflation", RetFormat.pct(a.healthcareInflation, 1))
        if (a.returnAdjust != 0.0) KV("Return adjustment", RetFormat.pts(a.returnAdjust))
        KV("Heirs' tax rate on pre-tax money", RetFormat.pct(a.heirsTaxRate))
        if (a.classes.isNotEmpty()) {
            Row(Modifier.fillMaxWidth().padding(top = 6.dp)) {
                Text("Asset class", Modifier.weight(1.6f), fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                Text("Return", Modifier.weight(0.8f), fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                Text("Volatility", Modifier.weight(0.8f), fontSize = 12.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            }
            a.classes.forEach { c ->
                Row(Modifier.fillMaxWidth()) {
                    Text(c.name, Modifier.weight(1.6f), fontSize = 14.sp)
                    Text(RetFormat.pct(c.mean, 1), Modifier.weight(0.8f), fontSize = 14.sp)
                    Text(RetFormat.pct(c.vol, 1), Modifier.weight(0.8f), fontSize = 14.sp)
                }
            }
        }
        a.notes.forEach { Bullet(it) }
    }
    if (a.sources.isNotEmpty()) Card("Sources") {
        a.sources.forEach { SourceLink(sourceName(it.name), it.url, it.url) }
    }
    Disclaimer(plan.disclaimer)
}

private fun sourceName(id: String): String = when (id) {
    "brackets" -> "Tax brackets and deductions"; "seniorDeduction" -> "Senior deduction"; "niit" -> "Net investment income tax"
    "ssTaxation" -> "Social Security taxation"; "socialSecurity" -> "Social Security COLA and limits"; "ssRules" -> "Social Security claiming rules"
    "medicare" -> "Medicare Part B and IRMAA"; "irmaaLookback" -> "IRMAA lookback"; "limits" -> "Retirement plan limits"; "hsa" -> "HSA limits"
    "sep" -> "SEP and Solo 401(k)"; "estate" -> "Estate and gift exemption"; "qcd" -> "QCD limit"; "colorado" -> "Colorado income tax"
    "rmd" -> "RMD tables"; "history" -> "Historical returns 1928-2025"; "ltc" -> "Long-term-care costs"
    else -> id.replaceFirstChar { it.uppercase() }
}

@Composable
private fun SourceLink(name: String, url: String, shown: String) {
    val uri = LocalUriHandler.current
    Column(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(enabled = url.startsWith("http")) { runCatching { uri.openUri(url) } }.padding(vertical = 4.dp),
        verticalArrangement = Arrangement.Center) {
        Text(name, fontSize = 14.sp)
        Text(shown, fontSize = 12.sp, color = MdLink, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.widthIn(max = 900.dp))
    }
}
