package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material3.DatePicker
import androidx.compose.material3.DatePickerDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberDatePickerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.RetFormat
import app.sidecarmonitor.data.RetPortfolio
import app.sidecarmonitor.data.RetProfileInfo
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.put

/**
 * The retirement profile as a JSON tree, edited in place by dotted paths ("primary.retireAge", "goals.2.amount"), so
 * fields this app doesn't show (asset-class overrides, future fields) survive a save untouched.
 */
internal class ProfileDoc(initial: JsonObject) {
    var root by mutableStateOf(initial)

    fun get(path: String): JsonElement? {
        var cur: JsonElement? = root
        for (seg in path.split('.')) {
            cur = when (cur) {
                is JsonObject -> cur[seg]
                is JsonArray -> seg.toIntOrNull()?.let { cur.getOrNull(it) }
                else -> null
            }
        }
        return cur
    }

    fun num(path: String, def: Double = 0.0): Double = (get(path) as? JsonPrimitive)?.let { if (it.isString) it.content.toDoubleOrNull() else it.doubleOrNull } ?: def
    fun numOrNull(path: String): Double? = (get(path) as? JsonPrimitive)?.takeIf { it !is JsonNull }?.doubleOrNull
    fun str(path: String, def: String = ""): String = (get(path) as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content ?: def
    fun bool(path: String, def: Boolean = false): Boolean = (get(path) as? JsonPrimitive)?.booleanOrNull ?: def
    fun list(path: String): List<JsonObject> = (get(path) as? JsonArray)?.filterIsInstance<JsonObject>().orEmpty()
    fun has(path: String): Boolean = get(path).let { it != null && it !is JsonNull }

    fun set(path: String, v: JsonElement) { root = setIn(root, path.split('.'), v) as JsonObject }
    fun set(path: String, v: Double) = set(path, JsonPrimitive(v))
    fun set(path: String, v: Int) = set(path, JsonPrimitive(v))
    fun set(path: String, v: String) = set(path, JsonPrimitive(v))
    fun set(path: String, v: Boolean) = set(path, JsonPrimitive(v))

    fun add(path: String, item: JsonObject) = set(path, JsonArray((get(path) as? JsonArray).orEmpty() + item))
    fun removeAt(path: String, index: Int) = set(path, JsonArray((get(path) as? JsonArray).orEmpty().filterIndexed { i, _ -> i != index }))

    private fun setIn(node: JsonElement?, segs: List<String>, v: JsonElement): JsonElement {
        if (segs.isEmpty()) return v
        val seg = segs.first(); val rest = segs.drop(1)
        val idx = seg.toIntOrNull()
        return if (idx != null && node is JsonArray) {
            JsonArray(node.mapIndexed { i, e -> if (i == idx) setIn(e, rest, v) else e })
        } else {
            val obj = node as? JsonObject ?: JsonObject(emptyMap())
            JsonObject(obj.toMutableMap().apply { put(seg, setIn(obj[seg], rest, v)) })
        }
    }

    val married: Boolean get() = str("filing", "married") != "single"
    fun personName(i: Int): String = str(if (i == 0) "primary.name" else "spouse.name").ifBlank { if (i == 0) "You" else "Spouse" }

    /** Every Stocks portfolio gets an accounts entry, prefilled from the kiosk's link or the guessed tax type. */
    fun ensureAccounts(portfolios: List<RetPortfolio>) {
        val have = list("accounts").map { it["portfolioId"]?.let { e -> (e as? JsonPrimitive)?.content } }.toSet()
        for (p in portfolios) if (p.id !in have) add("accounts", buildJsonObject {
            put("portfolioId", p.id)
            put("taxType", p.linked?.taxType ?: p.guessedTaxType ?: "taxable")
            put("owner", p.linked?.owner ?: p.defaultOwner ?: if (married && (p.guessedTaxType ?: "taxable") in listOf("taxable", "cash")) 2 else 0)
            put("include", p.linked?.include ?: true)
        })
    }

    /** Entries for the last two tax years' MAGI (0 = not entered; the kiosk drops those on save). */
    fun ensurePriorMagi() {
        val thisYear = java.time.LocalDate.now().year
        for (year in listOf(thisYear - 1, thisYear - 2)) {
            if (list("priorMagi").none { (it["year"] as? JsonPrimitive)?.content?.toDoubleOrNull()?.toInt() == year })
                add("priorMagi", buildJsonObject { put("year", year); put("magi", 0); put("filing", if (married) "married" else "single") })
        }
    }

    /** A spouse object exists while married (the engine needs one). */
    fun ensureSpouse() { if (married && get("spouse") !is JsonObject) set("spouse", buildJsonObject { put("name", "Spouse"); put("lifeExpectancy", 95); put("retireAge", 65); put("ssClaimAge", 67) }) }
}

// ---------------------------------------------------------------------------------------------------------------
// Editor (every section, or one section opened from the "Improve your plan" checklist)

private val sections = listOf(
    "household" to "Household", "work" to "Work & savings", "ss" to "Social Security", "spending" to "Spending & health",
    "goals" to "Goals", "income" to "Pensions & income", "accounts" to "Stocks accounts", "assets" to "Outside assets",
    "debts" to "Liabilities", "strategy" to "Strategy", "assumptions" to "Assumptions", "giving" to "Giving", "estate" to "Estate",
)

/** A checklist / assumption section (Accuracy.cs) → this editor's section. */
internal fun editorSectionFor(section: String): String = when (section) {
    "healthcare", "magi" -> "spending"
    "outside", "basis" -> "assets"
    "strategy" -> "assumptions"
    "household", "work", "ss", "spending", "accounts", "income", "goals", "assets", "debts", "assumptions", "giving", "estate" -> section
    else -> "household"
}

/** Checklist items a saved section counts as entered. */
private fun itemsForSection(section: String): List<String> = when (section) {
    "household" -> listOf("household", "birth")
    "work" -> listOf("work")
    "ss" -> listOf("ss")
    "spending" -> listOf("spending", "healthcare", "magi")
    "income" -> listOf("income")
    "accounts" -> listOf("accounts")
    "assets" -> listOf("outside")
    else -> emptyList()
}

/** Adds checklist ids to the profile's `confirmed` list (and takes them off `skipped`). */
internal fun markConfirmed(doc: ProfileDoc, ids: Collection<String>) {
    if (ids.isEmpty()) return
    fun strings(path: String) = (doc.get(path) as? JsonArray)?.mapNotNull { (it as? JsonPrimitive)?.content }.orEmpty()
    val confirmed = (strings("confirmed") + ids).filter { it.isNotBlank() }.distinct()
    doc.set("confirmed", JsonArray(confirmed.map { JsonPrimitive(it) }))
    doc.set("skipped", JsonArray(strings("skipped").filter { it !in ids }.map { JsonPrimitive(it) }))
}

/**
 * The profile editor: every section behind chips, or ([focusTitle] set) only [initialSection], opened from a checklist
 * item or an assumed value. There's no forced wizard: Quick start gets the plan going. [onSave] gets the edited
 * profile with the looked-at sections' checklist items (and [focusItem]) marked entered; the screen shows [message] and
 * disables Save while [busy].
 */
@Composable
internal fun RetirementEditor(
    info: RetProfileInfo, busy: Boolean, message: String?, onBack: () -> Unit,
    kiosk: app.sidecarmonitor.data.SideCarClient? = null, initialSection: String = "household",
    focusTitle: String? = null, focusItem: String? = null, budget: app.sidecarmonitor.data.RetBudget? = null,
    onBudgetSeed: (() -> Unit)? = null, onSave: (JsonObject) -> Unit,
) {
    val doc = remember(info) { ProfileDoc(info.profile).apply { ensureSpouse(); ensurePriorMagi() } }
    var section by rememberSaveable { mutableStateOf(initialSection) }
    var focused by rememberSaveable { mutableStateOf(focusTitle != null) }
    val visited = remember { mutableSetOf<String>() }
    var birthTried by rememberSaveable { mutableStateOf(false) }
    fun save() {
        if (!doc.has("primary.birthDate")) { birthTried = true; section = "household"; focused = false; return }
        doc.set("setupDone", true)
        if (doc.str("setupMode").isBlank()) doc.set("setupMode", "full")
        markConfirmed(doc, visited.flatMap { itemsForSection(it) } + listOfNotNull(focusItem?.takeIf { it.isNotBlank() }))
        onSave(doc.root)
    }
    visited += section

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = onBack, modifier = Modifier.size(56.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
            Text(if (focused) "Improve your plan" else "Edit plan", Modifier.weight(1f), fontSize = 22.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
            RetButton(if (busy) "Saving…" else if (focused) "Save and see my plan" else "Save", SideCarColors.Cobalt, enabled = !busy) { save() }
        }
        if (message != null) Text(message, Modifier.padding(horizontal = 16.dp, vertical = 4.dp), color = SideCarColors.Amber, fontSize = 14.sp)
        if (birthTried && !doc.has("primary.birthDate")) Text("Enter your birth month and year before saving.", Modifier.padding(horizontal = 16.dp), fontSize = 14.sp, color = SideCarColors.Amber)
        if (focused) {
            Column(Modifier.padding(horizontal = 16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (focusTitle != null) Text(focusTitle, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
                Hint("Just this part of the profile. Save, and the plan recomputes with your real numbers; anything you leave keeps its estimate.")
                RetButton("Show every section", SideCarColors.Panel) { focused = false }
            }
        } else {
            Row(Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                sections.forEach { (id, name) -> RetChip(name, section == id) { section = id } }
            }
        }
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            when (section) {
                "household" -> HouseholdSection(doc, showErrors = birthTried)
                "work" -> WorkSection(doc)
                "ss" -> SsSection(doc, kiosk)
                "spending" -> SpendingSection(doc, budget, onBudgetSeed)
                "goals" -> GoalsSection(doc)
                "income" -> IncomeSection(doc)
                "accounts" -> AccountsSection(doc, info.portfolios)
                "assets" -> AssetsSection(doc)
                "debts" -> DebtsSection(doc)
                "strategy" -> StrategySection(doc)
                "assumptions" -> AssumptionsSection(doc)
                "giving" -> GivingSection(doc)
                "estate" -> EstateSection(doc)
            }
            if (focused) RetButton(if (busy) "Saving…" else "Save and see my plan", SideCarColors.Emerald, enabled = !busy) { save() }
            Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
        }
    }
}

/** Only your birth date is required (a missing spouse birth date is assumed 55 and flagged in the plan). */
private fun birthDatesOk(doc: ProfileDoc) = doc.has("primary.birthDate")

private fun people(doc: ProfileDoc): List<Pair<String, String>> =
    listOfNotNull("primary" to doc.personName(0), if (doc.married) "spouse" to doc.personName(1) else null)

@Composable
private fun HouseholdSection(doc: ProfileDoc, wizard: Boolean = false, showErrors: Boolean = false) {
    RetGroup("Household") {
        Choice("Filing", listOf("married" to "Married", "single" to "Single"), doc.str("filing", "married")) { doc.set("filing", it); doc.ensureSpouse() }
        TextField("State (only Colorado tax is modeled)", doc.str("state", "CO")) { doc.set("state", it.uppercase().take(2)) }
    }
    for ((p, name) in people(doc)) RetGroup(if (p == "primary") "You" else "Spouse (optional now)") {
        TextField("Name", doc.str("$p.name", name)) { doc.set("$p.name", it) }
        BirthField(doc, p, required = p == "primary", showError = showErrors)
        if (wizard) NumField("Retire at age (62.5 = halfway through 62)", doc, "$p.retireAge", def = 65.0)
        NumField("Plan to age", doc, "$p.lifeExpectancy", def = 95.0, integer = true)
    }
}

private val monthNames = listOf("Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec")

/** Birth month (12 chips) + 4-digit year (number pad); stores the 1st of the month. The message shows right here. */
@Composable
private fun BirthField(doc: ProfileDoc, p: String, required: Boolean, showError: Boolean) {
    val current = runCatching { java.time.LocalDate.parse(doc.str("$p.birthDate").take(10)) }.getOrNull()
    var month by remember(p) { mutableStateOf(current?.monthValue ?: 0) }
    var year by remember(p) { mutableStateOf(current?.year?.toString() ?: "") }
    val thisYear = java.time.LocalDate.now().year
    val y = year.toIntOrNull()
    val yearOk = y != null && y in (thisYear - 110)..(thisYear - 15)
    fun apply() {
        val yy = year.toIntOrNull()
        if (month in 1..12 && yy != null && yy in (thisYear - 110)..(thisYear - 15)) doc.set("$p.birthDate", String.format(java.util.Locale.US, "%04d-%02d-01", yy, month))
        else doc.set("$p.birthDate", JsonNull)
    }
    Text("Birth month", fontSize = 13.sp, color = SideCarColors.Muted)
    for (row in 0..1) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        for (c in 0..5) {
            val m = row * 6 + c + 1
            Box(Modifier.weight(1f).heightIn(min = 48.dp).background(if (month == m) SideCarColors.Cobalt else SideCarColors.PanelBorder)
                .clickable { month = m; apply() }, contentAlignment = Alignment.Center) {
                Text(monthNames[m - 1], fontSize = 14.sp, color = Color.White, maxLines = 1)
            }
        }
    }
    val message = when {
        year.length == 4 && !yearOk -> "Enter a year between ${thisYear - 110} and ${thisYear - 15}."
        year.length == 4 && month == 0 -> "Tap the birth month."
        required && showError && !(month in 1..12 && yearOk) -> "Your birth month and year are needed to continue."
        else -> null
    }
    OutlinedTextField(year, { t -> year = t.filter { it.isDigit() }.take(4); apply() }, Modifier.fillMaxWidth(), label = { Text("Birth year") },
        placeholder = { Text("YYYY") }, singleLine = true, isError = message != null,
        supportingText = message?.let { { Text(it, color = SideCarColors.Amber) } },
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number))
}

@Composable
private fun WorkSection(doc: ProfileDoc, wizard: Boolean = false) {
    if (wizard) Hint("Optional: what you earn and save until you retire. Skip it if you're already retired.")
    for ((p, name) in people(doc)) RetGroup("$name · work and savings") {
        if (!wizard) NumField("Retire at age (62.5 = halfway through 62)", doc, "$p.retireAge", def = 65.0)
        MoneyField("Wages a year (W-2)", doc, "$p.wages")
        MoneyField("Business / self-employment profit a year", doc, "$p.businessIncome")
        PctField("Real raise a year (above inflation)", doc, "$p.raisePct")
        MoneyField("401(k) deferral a year", doc, "$p.deferral401k")
        PctField("Share of the deferral to Roth 401(k)", doc, "$p.rothShare")
        MoneyField("Employer match a year", doc, "$p.employerMatch")
        MoneyField("IRA contribution a year", doc, "$p.iraContribution")
        Toggle("IRA contribution is Roth", doc, "$p.iraIsRoth", def = true)
        MoneyField("HSA contribution a year", doc, "$p.hsaContribution")
        MoneyField("Business plan contribution a year (Solo 401(k) / SEP)", doc, "$p.businessPlanContribution")
        MoneyField("Taxable savings a year", doc, "$p.taxableSavings")
        Toggle("HSA-eligible (high-deductible plan) while working", doc, "$p.hsaEligible")
        Toggle("Employer health coverage while working", doc, "$p.employerCoverage")
        if (!wizard || doc.num("$p.businessIncome") > 0) {
            Toggle("Specified service business (consulting, health, law, finance...)", doc, "$p.businessSstb")
            MoneyField("W-2 wages the business pays (QBI wage limit)", doc, "$p.businessW2Wages")
        }
    }
    RetGroup("While working") { Toggle("Save leftover pay to the taxable account", doc, "strategy.saveSurplus") }
}

/**
 * Social Security inputs: what the my Social Security statement shows (monthly at 62 / full retirement age / 70, its
 * date), the earnings record (pasted), a statement import (pictures or a PDF, read by the kiosk's Vision, reviewed here
 * before it goes into the profile), health and the life table for the claiming analysis.
 */
@Composable
private fun SsSection(doc: ProfileDoc, kiosk: app.sidecarmonitor.data.SideCarClient?) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val scope = androidx.compose.runtime.rememberCoroutineScope()
    var importFor by remember { mutableStateOf(0) }
    var busy by remember { mutableStateOf(false) }
    var note by remember { mutableStateOf<String?>(null) }
    var review by remember { mutableStateOf<Pair<Int, JsonObject>?>(null) }
    val picker = androidx.activity.compose.rememberLauncherForActivityResult(androidx.activity.result.contract.ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        val k = kiosk
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        if (k == null) { note = "Not paired with the kiosk"; return@rememberLauncherForActivityResult }
        val person = importFor
        scope.launch {
            busy = true; note = "Reading the statement on the kiosk…"
            try {
                val files = statementPages(context, uris.take(6))
                if (files.isEmpty()) { note = "Couldn't read those files"; return@launch }
                val ids = files.map { app.sidecarmonitor.data.Attachments.upload(k, it) }
                val (res, err) = k.retirementSsImport(ids, person)
                if (res != null) { review = person to res; note = null } else note = err
            } catch (e: java.io.IOException) { note = "Kiosk out of reach: reading a statement needs the kiosk" }
            catch (e: IllegalStateException) { note = e.message }
            finally { busy = false }
        }
    }
    Hint("Enter what your my Social Security statement shows (ssa.gov/myaccount → Plan for retirement): the monthly benefit at 62, at full retirement age and/or at 70. Any one is enough; several are cross-checked. Without them the plan uses a rough estimate from your wages.")
    Hint("Your statement's figures assume you keep working at your current pay until you claim.")
    note?.let { Text(it, fontSize = 14.sp, color = SideCarColors.Amber) }
    people(doc).forEachIndexed { idx, (p, name) -> RetGroup("$name · Social Security") {
        Toggle("No Social Security benefit", doc, "$p.noSocialSecurity")
        if (!doc.bool("$p.noSocialSecurity")) {
            val st = "$p.ssStatement"
            MoneyField("Monthly at 62", doc, "$st.at62")
            // The FRA figure is the PIA: kept in ssPia too for older apps.
            var fra by remember(p) { mutableStateOf(fmtNum(doc.num("$st.atFra").takeIf { it > 0 } ?: doc.num("$p.ssPia"))) }
            OutlinedTextField(fra, { t ->
                fra = t
                t.replace(",", "").replace("$", "").trim().toDoubleOrNull()?.let { v -> doc.set("$st.atFra", v); doc.set("$p.ssPia", v) }
            }, Modifier.fillMaxWidth(), label = { Text("Monthly at full retirement age") }, singleLine = true, prefix = { Text("$") },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
            MoneyField("Monthly at 70", doc, "$st.at70")
            DateField("Statement date", doc.str("$st.asOf")) { doc.set("$st.asOf", it) }
            NumField("Claim at age (62-70)", doc, "$p.ssClaimAge", def = 67.0)
            if (idx == 1 && doc.num("$st.at62") + doc.num("$st.atFra") + doc.num("$st.at70") + doc.num("$p.ssPia") <= 0)
                Hint("No work record? Then the benefit is the spousal one: up to half of your spouse's full-retirement-age benefit (less before full retirement age, and only once they've filed), and the survivor benefit after a death.")
            val years = doc.list("$st.earnings").size
            Text(if (years > 0) "Earnings record: $years years" + (if (years >= 10) ", used to compute the benefit with work stopping at your retirement age." else " (10+ needed before it's used).")
                else "Earnings record (optional): makes 'what if I stop working at X' exact.", fontSize = 13.sp, color = SideCarColors.Muted)
            var paste by remember(p) { mutableStateOf("") }
            OutlinedTextField(paste, { paste = it }, Modifier.fillMaxWidth(), label = { Text("Paste the earnings record: year, amount per line") }, minLines = 3)
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                RetButton("Use these earnings", SideCarColors.Panel) {
                    val rows = parseEarnings(paste)
                    if (rows.isEmpty()) note = "No 'year, amount' lines found" else {
                        doc.set("$st.earnings", JsonArray(rows.map { (y, a) -> buildJsonObject { put("year", y); put("amount", a) } }))
                        doc.set("$st.source", "csv"); paste = ""; note = "${rows.size} years of earnings added to $name. Save to use them."
                    }
                }
                if (years > 0) RetButton("Clear record", SideCarColors.Panel) { doc.set("$st.earnings", JsonArray(emptyList())) }
                RetButton(if (busy && importFor == idx) "Reading…" else "Import my statement", SideCarColors.Cobalt, enabled = !busy) {
                    importFor = idx; picker.launch(arrayOf("image/*", "application/pdf"))
                }
            }
            Hint("Download the statement PDF at ssa.gov/myaccount, or take screenshots of the benefit-by-age and earnings pages.")
            review?.takeIf { it.first == idx }?.let { (_, res) -> StatementReview(doc, p, res, onDone = { review = null; note = it }) }
            Choice("Health (for the claiming analysis)", listOf("below" to "Below average", "average" to "Average", "above" to "Above average"), doc.str("$p.health", "average")) { doc.set("$p.health", it) }
            Choice("Life table", listOf("male" to "Male", "female" to "Female"), doc.str("$p.sex").ifBlank { if (idx == 0) "male" else "female" }) { doc.set("$p.sex", it) }
        }
    } }
}

/** What the kiosk read from a statement, to check before it goes into the profile. */
@Composable
private fun StatementReview(doc: ProfileDoc, p: String, res: JsonObject, onDone: (String?) -> Unit) {
    val st = res["statement"] as? JsonObject ?: JsonObject(emptyMap())
    fun n(k: String) = (st[k] as? JsonPrimitive)?.doubleOrNull ?: 0.0
    val byAge = (st["byAge"] as? JsonObject).orEmpty()
    val earnings = (st["earnings"] as? JsonArray)?.filterIsInstance<JsonObject>().orEmpty()
    val warnings = (res["warnings"] as? JsonArray)?.mapNotNull { (it as? JsonPrimitive)?.content }.orEmpty()
    Column(Modifier.fillMaxWidth().background(SideCarColors.Background).padding(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text("Check what was read before using it", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        (st["asOf"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.let { Text("• Statement date ${RetFormat.date(it)}", fontSize = 14.sp) }
        if (n("at62") > 0) Text("• At 62: ${RetFormat.money(n("at62"))}/mo", fontSize = 14.sp)
        byAge.entries.sortedBy { it.key.toIntOrNull() ?: 0 }.forEach { (a, v) -> Text("• At $a: ${RetFormat.money((v as? JsonPrimitive)?.doubleOrNull ?: 0.0)}/mo", fontSize = 14.sp) }
        if (n("atFra") > 0) Text("• At full retirement age: ${RetFormat.money(n("atFra"))}/mo", fontSize = 14.sp)
        if (n("at70") > 0) Text("• At 70: ${RetFormat.money(n("at70"))}/mo", fontSize = 14.sp)
        if (earnings.isNotEmpty()) Text("• Earnings record: ${earnings.size} years", fontSize = 14.sp)
        ((res["impliedPia"] as? JsonPrimitive)?.doubleOrNull ?: 0.0).takeIf { it > 0 }?.let { Text("That means about ${RetFormat.money(it)}/month at full retirement age.", fontSize = 14.sp) }
        warnings.forEach { Text("⚠ $it", fontSize = 13.sp, color = SideCarColors.Amber) }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            RetButton("Use these figures", SideCarColors.Emerald) {
                val b = "$p.ssStatement"
                (st["asOf"] as? JsonPrimitive)?.takeIf { it !is JsonNull }?.content?.let { doc.set("$b.asOf", it) }
                if (n("at62") > 0) doc.set("$b.at62", n("at62"))
                if (n("atFra") > 0) { doc.set("$b.atFra", n("atFra")); doc.set("$p.ssPia", n("atFra")) }
                if (n("at70") > 0) doc.set("$b.at70", n("at70"))
                byAge.forEach { (a, v) -> doc.set("$b.byAge.$a", v) }
                if (earnings.isNotEmpty()) doc.set("$b.earnings", JsonArray(earnings))
                doc.set("$b.source", "import")
                onDone("Statement figures added. Save to update the plan.")
            }
            RetButton("Discard", SideCarColors.Panel) { onDone(null) }
        }
    }
}

/** "2019, $54,000" / "2019\t54000" lines → (year, amount). */
private fun parseEarnings(text: String): List<Pair<Int, Double>> {
    val rx = Regex("""^\s*"?((?:19|20)\d\d)"?\s*[,;\t ]\s*"?\$?\s*([\d,]+(?:\.\d+)?)""")
    val out = linkedMapOf<Int, Double>()
    text.lines().forEach { line -> rx.find(line)?.let { m -> m.groupValues[2].replace(",", "").toDoubleOrNull()?.let { out[m.groupValues[1].toInt()] = it } } }
    return out.entries.sortedBy { it.key }.map { it.key to it.value }
}

/** Picked statement files as JPEG pages: pictures downscaled, PDFs rendered one page each (up to 6). */
private suspend fun statementPages(context: android.content.Context, uris: List<android.net.Uri>): List<java.io.File> = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
    val out = mutableListOf<java.io.File>()
    for (uri in uris) {
        val type = context.contentResolver.getType(uri) ?: ""
        if (type == "application/pdf") {
            runCatching {
                context.contentResolver.openFileDescriptor(uri, "r")?.use { fd ->
                    android.graphics.pdf.PdfRenderer(fd).use { pdf ->
                        for (i in 0 until minOf(pdf.pageCount, 6)) pdf.openPage(i).use { page ->
                            val w = minOf(2000, page.width * 2); val h = (w.toDouble() * page.height / page.width).toInt()
                            val bmp = android.graphics.Bitmap.createBitmap(w, h, android.graphics.Bitmap.Config.ARGB_8888)
                            bmp.eraseColor(android.graphics.Color.WHITE)
                            page.render(bmp, null, null, android.graphics.pdf.PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                            val f = java.io.File(app.sidecarmonitor.data.Attachments.dir(context), "img-${java.util.UUID.randomUUID()}.jpg")
                            f.outputStream().use { bmp.compress(android.graphics.Bitmap.CompressFormat.JPEG, 85, it) }
                            bmp.recycle()
                            out += f
                        }
                    }
                }
            }
        } else app.sidecarmonitor.data.Attachments.prepare(context, uri)?.let { out += it }
    }
    out
}

@Composable
private fun SpendingSection(doc: ProfileDoc, budget: app.sidecarmonitor.data.RetBudget?, onBudgetSeed: (() -> Unit)?) {
    val hasBudget = doc.get("budget") is JsonObject
    RetGroup("Spending (today's dollars a year)") {
        Choice("Plan spending as", listOf("simple" to "Simple: two numbers", "budget" to "Budget: item by item"), if (hasBudget) "budget" else "simple") {
            if (it == "budget" && !hasBudget) onBudgetSeed?.invoke()
            else if (it == "simple" && hasBudget) doc.set("budget", JsonNull) // the numbers already hold the budget's first year
        }
        if (!hasBudget) {
            MoneyField("Essential: housing, food, utilities, insurance, taxes on property", doc, "essentialSpending", def = 60000.0)
            MoneyField("Discretionary: travel, hobbies, dining, gifts", doc, "discretionarySpending", def = 30000.0)
            PctField("Discretionary falls this much a year from 75", doc, "discretionaryDeclineAfter75", def = 0.01, digits = 1)
            Hint("Budget starts on the kiosk from a typical retiree budget scaled to these numbers, with life stages (travel slowing, two cars to one to none, health costs rising). Save other changes first.")
        }
        PctField("Survivor spends this share of the couple's" + if (hasBudget) " (lines without their own share)" else "", doc, "survivorSpendingPct", def = 0.8)
    }
    if (hasBudget) BudgetSection(doc, budget)
    RetGroup("Healthcare") {
        MoneyField("Before 65, after leaving work: premium + out-of-pocket per person", doc, "healthcare.pre65PerPerson", def = 12000.0)
        MoneyField("From 65: Medigap / Advantage + Part D + out-of-pocket per person (Part B and IRMAA are added)", doc, "healthcare.medicareExtrasPerPerson", def = 4500.0)
        PctField("Healthcare inflation (blank = table default 5%)", doc, "healthcare.inflation", nullable = true, digits = 1)
        MoneyField("Long-term-care policy daily benefit (0 = none)", doc, "healthcare.ltcPolicyDaily")
        PctField("Pre-65 cost that is insurance premium (default 70%)", doc, "healthcare.pre65PremiumShare", def = 0.7)
        Hint("An HSA can't pay individual-market premiums; it can pay the rest (care you pay for).")
        NumField("COBRA months right after leaving work (default 0)", doc, "healthcare.cobraMonths", integer = true)
        Hint("Usually up to 18 months; an HSA can pay COBRA premiums.")
        PctField("Medicare extras that are Medigap premium (default 55%)", doc, "healthcare.medigapShare", def = 0.55)
        Hint("An HSA can't pay Medigap; it can pay Part B, Part D, Advantage premiums and care.")
        Choice("Roth conversions run", listOf("life" to "Through life expectancy", "rmd" to "Stop before RMDs"), doc.str("strategy.conversionEnd", "life")) { doc.set("strategy.conversionEnd", it) }
        Hint("Stopping before RMDs keeps conversions to the low-income years before required distributions.")
    }
    IrmaaSection(doc)
}

/** The last two years' MAGI as filed (Medicare IRMAA looks back two years), kept in priorMagi as {year, magi, filing}. */
@Composable
private fun IrmaaSection(doc: ProfileDoc) {
    RetGroup("Medicare IRMAA lookback") {
        Hint("Medicare premiums are set by the modified AGI on your return from two years earlier (Form 1040 lines 11 + 2a). Leave 0 if you don't know.")
        val thisYear = java.time.LocalDate.now().year
        for (year in listOf(thisYear - 1, thisYear - 2)) {
            val list = doc.list("priorMagi")
            val i = list.indexOfFirst { (it["year"] as? JsonPrimitive)?.content?.toDoubleOrNull()?.toInt() == year }
            if (i < 0) continue // added by ensurePriorMagi when the editor opens
            androidx.compose.runtime.key("magi$year") {
                MoneyField("$year MAGI", doc, "priorMagi.$i.magi")
                Choice("$year return", listOf("married" to "Married filing jointly", "single" to "Single"), doc.str("priorMagi.$i.filing", if (doc.married) "married" else "single")) { doc.set("priorMagi.$i.filing", it) }
            }
        }
    }
}

@Composable
private fun GoalsSection(doc: ProfileDoc) {
    Hint("One-off or repeating expenses: a new car every 8 years, a kitchen, a wedding, travel.")
    doc.list("goals").forEachIndexed { i, item -> androidx.compose.runtime.key(itemKey(item, i)) {
        val b = "goals.$i"
        RetGroup(doc.str("$b.name").ifBlank { "Goal ${i + 1}" }, onRemove = { doc.removeAt("goals", i) }) {
            TextField("Name", doc.str("$b.name")) { doc.set("$b.name", it) }
            Choice("Kind", listOf("travel" to "Travel", "home" to "Home", "car" to "Car", "gift" to "Gift", "ltc" to "Care", "other" to "Other"), doc.str("$b.kind", "other")) { doc.set("$b.kind", it) }
            MoneyField("Amount each time (today's dollars)", doc, "$b.amount")
            NumField("Year", doc, "$b.year", def = java.time.LocalDate.now().year.toDouble(), integer = true)
            NumField("Times (1 = once)", doc, "$b.repeat", def = 1.0, integer = true)
            NumField("Every N years", doc, "$b.every", def = 1.0, integer = true)
            Toggle("Essential (not cut by guardrails)", doc, "$b.essential")
        }
    } }
    RetButton("+ Add a goal", SideCarColors.Panel) {
        doc.add("goals", buildJsonObject { put("id", newId("g_")); put("name", "New goal"); put("kind", "other"); put("amount", 10000); put("year", java.time.LocalDate.now().year + 1); put("repeat", 1); put("every", 1); put("essential", false) })
    }
}

@Composable
private fun IncomeSection(doc: ProfileDoc) {
    RetGroup("Pensions, annuities and other income") {
        if (doc.list("income").isEmpty()) Text("None yet.", fontSize = 14.sp, color = SideCarColors.Muted)
    }
    doc.list("income").forEachIndexed { i, item -> androidx.compose.runtime.key(itemKey(item, i)) {
        val b = "income.$i"
        RetGroup(doc.str("$b.name").ifBlank { "Income ${i + 1}" }, onRemove = { doc.removeAt("income", i) }) {
            TextField("Name", doc.str("$b.name")) { doc.set("$b.name", it) }
            Choice("Kind", listOf("pension" to "Pension", "annuity" to "Annuity", "rental" to "Rental", "other" to "Other"), doc.str("$b.kind", "pension")) { doc.set("$b.kind", it) }
            OwnerChoice(doc, "$b.owner")
            MoneyField("Amount a year", doc, "$b.annual")
            NumField("Starts at age", doc, "$b.startAge", def = 65.0)
            NumField("Ends at age (0 = for life)", doc, "$b.endAge")
            PctField("Yearly increase (COLA)", doc, "$b.cola", digits = 1)
            PctField("Share that continues to the survivor", doc, "$b.survivorPct")
            Toggle("Taxable", doc, "$b.taxable", def = true)
            Toggle("Guaranteed (counts toward essential coverage)", doc, "$b.guaranteed", def = true)
        }
    } }
    RetButton("+ Add income", SideCarColors.Panel) {
        doc.add("income", buildJsonObject { put("id", newId("in_")); put("name", "Pension"); put("kind", "pension"); put("owner", 0); put("annual", 0); put("startAge", 65); put("endAge", 0); put("cola", 0); put("survivorPct", 0.5); put("taxable", true); put("guaranteed", true) })
    }
}

@Composable
private fun AccountsSection(doc: ProfileDoc, portfolios: List<RetPortfolio>) {
    Hint("Your Stocks portfolios count toward the plan. Set each one's tax treatment and owner (guessed from the name).")
    if (portfolios.isEmpty()) Text("No Stocks portfolios yet: add them on the Accounts tab, or enter accounts as outside assets.", fontSize = 14.sp, color = SideCarColors.Muted)
    // Explicit links only once this section is opened, so saving another section doesn't turn guessed tax types into
    // "entered" ones on the checklist.
    androidx.compose.runtime.LaunchedEffect(portfolios) { doc.ensureAccounts(portfolios) }
    val accounts = doc.list("accounts")
    for (p in portfolios) {
        val i = accounts.indexOfFirst { (it["portfolioId"] as? JsonPrimitive)?.content == p.id }.takeIf { it >= 0 } ?: continue
        val b = "accounts.$i"
        RetGroup(p.name.ifBlank { p.id }) {
            Text("${p.holdingCount} holding${if (p.holdingCount == 1) "" else "s"}" + (p.guessedTaxType?.let { " · name suggests ${taxLabel(it)}" } ?: ""), fontSize = 13.sp, color = SideCarColors.Muted)
            Toggle("Include in the plan", doc, "$b.include", def = true)
            Choice("Tax type", taxChoices, doc.str("$b.taxType", "taxable")) { doc.set("$b.taxType", it); fixOwner(doc, "$b.owner", it) }
            OwnerChoice(doc, "$b.owner", doc.str("$b.taxType", "taxable"))
        }
    }
}

private val taxChoices = listOf("pretax" to "Pre-tax", "roth" to "Roth", "taxable" to "Taxable", "hsa" to "HSA", "cash" to "Cash")
private fun taxLabel(t: String) = taxChoices.firstOrNull { it.first == t }?.second ?: t

@Composable
private fun AssetsSection(doc: ProfileDoc) {
    Hint("Anything not in Stocks: a workplace 401(k), HSA, savings, home equity, a business, insurance cash value.")
    doc.list("outsideAssets").forEachIndexed { i, item -> androidx.compose.runtime.key(itemKey(item, i)) {
        val b = "outsideAssets.$i"
        val type = doc.str("$b.type", "pretax")
        RetGroup(doc.str("$b.name").ifBlank { "Asset ${i + 1}" }, onRemove = { removeAssetLoan(doc, doc.str("$b.id")); doc.removeAt("outsideAssets", i) }) {
            TextField("Name", doc.str("$b.name")) { doc.set("$b.name", it) }
            Choice("Type", taxChoices + listOf("realEstate" to "Real estate", "business" to "Business", "insurance" to "Insurance", "other" to "Other"), type) { doc.set("$b.type", it); fixOwner(doc, "$b.owner", it) }
            OwnerChoice(doc, "$b.owner", type)
            MoneyField("Value", doc, "$b.value")
            MoneyField("Cost basis (taxable / property; blank = unknown)", doc, "$b.costBasis", nullable = true)
            if (type in listOf("pretax", "roth", "taxable", "hsa", "cash")) {
                NumField("Stocks %", doc, "$b.stockPct", def = 60.0)
                NumField("Bonds %", doc, "$b.bondPct", def = 35.0)
                NumField("Cash %", doc, "$b.cashPct", def = 5.0)
                PctField("International share of stocks", doc, "$b.intlShare", def = 0.25)
            } else {
                PctField("Growth a year", doc, "$b.growth", def = 0.03, digits = 1)
                NumField("Sale year (0 = never)", doc, "$b.saleYear", integer = true)
                if (type == "realEstate" && doc.num("$b.saleYear") > 0) NextHome(doc, b)
            }
            Toggle("Counts toward spending money", doc, "$b.spendable", def = type != "realEstate")
            if (type == "realEstate" || type == "business") PropertyLoan(doc, b)
        }
    } }
    RetButton("+ Add an asset", SideCarColors.Panel) {
        doc.add("outsideAssets", buildJsonObject { put("id", newId("oa_")); put("name", "Workplace 401(k)"); put("type", "pretax"); put("owner", 0); put("value", 0); put("stockPct", 60); put("bondPct", 35); put("cashPct", 5); put("intlShare", 0.25); put("growth", 0.03); put("spendable", true); put("saleYear", 0) })
    }
}

/**
 * "Then buy a home" under a real-estate asset with a sale year (`replaceWith` on the asset, the kiosk's HomePurchase):
 * the next home's price in today's dollars and an optional new mortgage, with the payment worked out. A blank price means
 * sell and rent (the kiosk drops a `replaceWith` without a price when it saves).
 */
@Composable
private fun NextHome(doc: ProfileDoc, b: String) {
    val r = "$b.replaceWith"
    Text("Then buy a home", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
    var price by remember(r) { mutableStateOf(doc.num("$r.price").takeIf { it > 0 }?.let { fmtNum(it) } ?: "") }
    OutlinedTextField(price, { t ->
        price = t
        val v = t.replace(",", "").replace("$", "").trim().toDoubleOrNull()
        if (v != null) doc.set("$r.price", maxOf(0.0, v)) else if (t.isBlank()) doc.set("$r.price", 0.0)
    }, Modifier.fillMaxWidth(), label = { Text("Price (today's \$)") }, singleLine = true, prefix = { Text("$") },
        keyboardOptions = androidx.compose.foundation.text.KeyboardOptions(keyboardType = androidx.compose.ui.text.input.KeyboardType.Number))
    Hint("Leave blank to sell and rent. Optional: a new mortgage on it.")
    MoneyField("New mortgage (today's \$)", doc, "$r.loanAmount")
    PctField("Mortgage rate", doc, "$r.loanRate", def = 0.065, digits = 2)
    NumField("Mortgage years", doc, "$r.loanYears", def = 30.0, integer = true)
    val p = doc.num("$r.price")
    val loan = minOf(doc.num("$r.loanAmount"), p)
    if (p > 0 && loan > 0) {
        val years = doc.num("$r.loanYears", 30.0).toInt().coerceIn(1, 40)
        Hint("Payment about ${RetFormat.money(LoanMath.payment(loan, doc.num("$r.loanRate", 0.065), years * 12))} a month (principal + interest, today's dollars), from the year after the move.")
    }
    Hint(nextHomeSummary(doc, b))
}

/** "Sell in 2034, buy for $450,000 (today's $) with a $200,000 mortgage." / "Sell in 2034 and rent." */
internal fun nextHomeSummary(doc: ProfileDoc, b: String): String {
    val year = doc.num("$b.saleYear").toInt()
    if (doc.str("$b.type") != "realEstate" || year <= 0) return ""
    val p = doc.num("$b.replaceWith.price")
    if (p <= 0) return "Sell in $year and rent."
    val loan = minOf(doc.num("$b.replaceWith.loanAmount"), p)
    return "Sell in $year, buy for ${RetFormat.money(p)} (today's \$)" + if (loan > 0) " with a ${RetFormat.money(loan)} mortgage." else ", paid from the sale."
}

/** Removes the loan linked to the asset with [assetId] (when the asset itself is removed). */
private fun removeAssetLoan(doc: ProfileDoc, assetId: String) {
    if (assetId.isBlank()) return
    val left = doc.list("liabilities").filter { (it["linkedAssetId"] as? JsonPrimitive)?.content != assetId }
    if (left.size != doc.list("liabilities").size) doc.set("liabilities", JsonArray(left))
}

/**
 * "Loan on this property" inside a real-estate / business asset: a liability linked to it by `linkedAssetId` (also
 * listed, and editable, under Liabilities). Balance, rate, payment and payoff year: any two with the rate give the third
 * (the same rules as the kiosk's Loans.cs).
 */
@Composable
private fun PropertyLoan(doc: ProfileDoc, b: String) {
    val type = doc.str("$b.type")
    val assetId = doc.str("$b.id")
    val what = if (type == "realEstate") "property" else "business"
    val loans = doc.list("liabilities")
    val li = if (assetId.isBlank()) -1 else loans.indexOfFirst { (it["linkedAssetId"] as? JsonPrimitive)?.content == assetId }
    Text("Loan on this $what", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
    if (li < 0) {
        Hint("Any ${if (type == "realEstate") "mortgage" else "loan"} on it? Add the balance so the plan counts your equity, not the full value.")
        RetButton("+ Add a loan", SideCarColors.Cobalt) {
            val id = assetId.ifBlank { newId("oa_").also { doc.set("$b.id", it) } }
            val name = doc.str("$b.name").trim().ifBlank { if (type == "realEstate") "the property" else "the business" }
            val owner = if (doc.married) doc.num("$b.owner").toInt().coerceIn(0, 2) else 0
            doc.add("liabilities", buildJsonObject {
                put("id", newId("li_")); put("name", (if (type == "realEstate") "Mortgage on " else "Loan on ") + name)
                put("kind", if (type == "realEstate") "mortgage" else "loan"); put("balance", 0); put("rate", 0.065)
                put("monthlyPayment", 0); put("payoffYear", 0); put("owner", owner); put("linkedAssetId", id)
            })
            doc.set("$b.noLoan", false)
        }
        if (type == "realEstate") Toggle("No loan", doc, "$b.noLoan")
        return
    }
    val l = "liabilities.$li"
    androidx.compose.runtime.key(itemKey(loans[li], li)) {
        MoneyField("Loan balance", doc, "$l.balance")
        PctField("Interest rate", doc, "$l.rate", digits = 2)
        MoneyField("Monthly payment (principal + interest)", doc, "$l.monthlyPayment")
        NumField("Paid off in (year, 0 = not sure)", doc, "$l.payoffYear", integer = true)
        val t = LoanMath.resolve(doc.num("$l.balance"), doc.num("$l.rate"), doc.num("$l.monthlyPayment"), doc.num("$l.payoffYear").toInt())
        Hint("Equity ${RetFormat.money(maxOf(0.0, doc.num("$b.value")) - t.balance)} (value less the loan)." + LoanMath.describe(t).let { if (it.isEmpty()) "" else " $it" })
        RetButton("Remove the loan", SideCarColors.PanelBorder) { doc.removeAt("liabilities", li) }
    }
}

/** Standard monthly amortization, counted from this month (the same as the kiosk's Loans.cs). */
internal object LoanMath {
    data class Terms(val balance: Double, val monthly: Double, val payoffYear: Int?, val months: Int?, val derived: String)

    fun payment(balance: Double, rate: Double, months: Int): Double {
        if (balance <= 0 || months <= 0) return 0.0
        val i = rate / 12
        return if (i <= 0) balance / months else balance * i / (1 - Math.pow(1 + i, -months.toDouble()))
    }

    fun monthsToPayoff(balance: Double, rate: Double, monthly: Double): Int? {
        if (balance <= 0) return 0
        if (monthly <= 0) return null
        val i = rate / 12
        if (i <= 0) return kotlin.math.ceil(balance / monthly - 0.01).toInt()
        if (monthly <= balance * i + 1e-9) return null
        return kotlin.math.ceil(-kotlin.math.ln(1 - balance * i / monthly) / kotlin.math.ln(1 + i) - 0.01).toInt()
    }

    fun balance(monthly: Double, rate: Double, months: Int): Double {
        if (monthly <= 0 || months <= 0) return 0.0
        val i = rate / 12
        return if (i <= 0) monthly * months else monthly * (1 - Math.pow(1 + i, -months.toDouble())) / i
    }

    fun resolve(balance: Double, rate: Double, monthly: Double, payoffYear: Int, today: java.time.LocalDate = java.time.LocalDate.now()): Terms {
        var bal = maxOf(0.0, balance); var pay = maxOf(0.0, monthly); val r = maxOf(0.0, rate)
        var derived = ""
        val until = maxOf(1, (payoffYear - today.year) * 12 + 13 - today.monthValue)
        val given = payoffYear >= today.year
        if (bal > 0 && pay <= 0 && given) { pay = payment(bal, r, until); derived = "payment" }
        else if (bal <= 0 && pay > 0 && given) { bal = balance(pay, r, until); derived = "balance" }
        val months = monthsToPayoff(bal, r, pay)
        val year = if (months != null && bal > 0) today.year + (today.monthValue - 1 + maxOf(1, months) - 1) / 12 else null
        if (derived.isEmpty() && bal > 0 && year != null) derived = "payoff"
        return Terms(bal, pay, year, months, derived)
    }

    fun describe(t: Terms): String {
        if (t.balance <= 0) return if (t.monthly > 0) "Add the balance, or the year it's paid off to work it out." else ""
        if (t.monthly <= 0) return "Add the monthly payment (principal + interest) or the year it's paid off."
        if (t.months == null) return "That payment doesn't cover the interest, so the balance never comes down."
        val s = when (t.derived) {
            "payment" -> "Payment works out to ${RetFormat.money(t.monthly)} a month (principal + interest). "
            "balance" -> "Balance works out to ${RetFormat.money(t.balance)}. "
            else -> ""
        }
        return s + "Paid off in ${t.payoffYear} (${t.months} payment${if (t.months == 1) "" else "s"} left)."
    }
}

@Composable
private fun DebtsSection(doc: ProfileDoc) {
    val assets = doc.list("outsideAssets")
    doc.list("liabilities").forEachIndexed { i, item -> androidx.compose.runtime.key(itemKey(item, i)) {
        val b = "liabilities.$i"
        val linked = doc.str("$b.linkedAssetId")
        val on = if (linked.isBlank()) null else assets.firstOrNull { (it["id"] as? JsonPrimitive)?.content == linked }
        RetGroup(doc.str("$b.name").ifBlank { "Liability ${i + 1}" }, onRemove = { doc.removeAt("liabilities", i) }) {
            if (on != null) Hint("On ${(on["name"] as? JsonPrimitive)?.content?.ifBlank { null } ?: "a property"} · also edited in its asset card")
            TextField("Name", doc.str("$b.name")) { doc.set("$b.name", it) }
            Choice("Kind", listOf("mortgage" to "Mortgage", "heloc" to "HELOC", "auto" to "Auto", "student" to "Student", "loan" to "Business loan", "other" to "Other"), doc.str("$b.kind", "mortgage")) { doc.set("$b.kind", it) }
            MoneyField("Balance", doc, "$b.balance")
            PctField("Interest rate", doc, "$b.rate", digits = 2)
            MoneyField("Monthly payment (principal + interest)", doc, "$b.monthlyPayment")
            NumField("Paid off in (year, 0 = not sure)", doc, "$b.payoffYear", integer = true)
            LoanMath.describe(LoanMath.resolve(doc.num("$b.balance"), doc.num("$b.rate"), doc.num("$b.monthlyPayment"), doc.num("$b.payoffYear").toInt())).let { if (it.isNotEmpty()) Hint(it) }
            OwnerChoice(doc, "$b.owner", "debt", def = 2)
        }
    } }
    RetButton("+ Add a liability", SideCarColors.Panel) {
        doc.add("liabilities", buildJsonObject { put("id", newId("li_")); put("name", "Mortgage"); put("kind", "mortgage"); put("balance", 0); put("rate", 0.05); put("monthlyPayment", 0) })
    }
}

@Composable
private fun StrategySection(doc: ProfileDoc) {
    RetGroup("Withdrawals") {
        Choice("Order", listOf("conventional" to "Taxable → pre-tax → Roth", "proportional" to "Proportional", "bracket" to "Fill low bracket first"), doc.str("strategy.withdrawal", "conventional")) { doc.set("strategy.withdrawal", it) }
        Toggle("Spending guardrails (Guyton-Klinger)", doc, "strategy.guardrails")
        NumField("Cash bucket: years of the essential gap in cash / CDs", doc, "strategy.bucketYears", def = 2.0)
    }
    RetGroup("Roth conversions") {
        val mode = doc.str("strategy.rothConversion", "auto")
        Choice("Strategy", listOf("auto" to "Best (auto)", "none" to "None", "bracket" to "Fill a bracket", "irmaa" to "Under IRMAA", "fixed" to "Fixed amount"), mode) { doc.set("strategy.rothConversion", it) }
        if (mode == "bracket" || mode == "irmaa") Choice("Fill to the top of", listOf("0.1" to "10%", "0.12" to "12%", "0.22" to "22%", "0.24" to "24%", "0.32" to "32%", "0.35" to "35%"),
            doc.num("strategy.conversionBracket", 0.22).toString()) { doc.set("strategy.conversionBracket", it.toDouble()) }
        if (mode == "irmaa") NumField("Highest IRMAA tier allowed (0 = standard premium)", doc, "strategy.irmaaMaxTier", integer = true)
        if (mode == "fixed") MoneyField("Convert this much a year", doc, "strategy.conversionAmount")
    }
}

@Composable
private fun AssumptionsSection(doc: ProfileDoc) {
    RetGroup("Markets and inflation") {
        PctField("Inflation (blank = table default 2.5%)", doc, "assumptions.inflation", nullable = true, digits = 1)
        PctField("Return adjustment for every asset class (-1 = 1 point lower)", doc, "assumptions.returnAdjust", digits = 1)
        PctField("Heirs' tax rate on inherited pre-tax money", doc, "assumptions.heirsTaxRate", def = 0.24)
        NumField("Stocks % at retirement (0 = keep each account's mix)", doc, "assumptions.stockPctAtRetirement")
        NumField("Stocks % at 85", doc, "assumptions.stockPctAt85")
    }
    RetGroup("Simulation") {
        Choice("Headline model", listOf("parametric" to "Parametric", "historical" to "Historical"), doc.str("assumptions.model", "parametric")) { doc.set("assumptions.model", it) }
        NumField("Monte Carlo paths (500-20,000)", doc, "assumptions.paths", def = 5000.0, integer = true)
        Toggle("Fat tails (crashes more often than a bell curve)", doc, "assumptions.fatTails", def = true)
    }
}

@Composable
private fun GivingSection(doc: ProfileDoc) {
    RetGroup("Giving") {
        MoneyField("Charitable giving a year", doc, "giving.annual")
        Toggle("Give from the IRA as QCDs from 70½", doc, "giving.useQcd", def = true)
        MoneyField("Other itemizable a year (state and local tax, mortgage interest)", doc, "giving.otherItemized")
    }
}

@Composable
private fun EstateSection(doc: ProfileDoc) {
    val today = java.time.LocalDate.now().toString()
    RetGroup("Reviews") {
        DateField("Beneficiaries last reviewed", doc.str("estate.beneficiariesReviewed")) { doc.set("estate.beneficiariesReviewed", it) }
        RetButton("Beneficiaries reviewed today", SideCarColors.Emerald) { doc.set("estate.beneficiariesReviewed", today) }
        DateField("Will last reviewed", doc.str("estate.willReviewed")) { doc.set("estate.willReviewed", it) }
        RetButton("Will reviewed today", SideCarColors.Panel) { doc.set("estate.willReviewed", today) }
    }
    RetGroup("Documents and goals") {
        Toggle("Revocable living trust", doc, "estate.hasTrust")
        Toggle("Durable financial power of attorney", doc, "estate.hasPoa")
        Toggle("Healthcare directive", doc, "estate.hasHealthcareDirective")
        MoneyField("Life insurance death benefit", doc, "estate.lifeInsurance")
        MoneyField("Legacy goal (today's dollars)", doc, "estate.legacyGoal")
    }
}

@Composable
private fun ReviewSection(doc: ProfileDoc, portfolios: List<RetPortfolio>) {
    RetGroup("Review") {
        for ((p, name) in people(doc)) {
            Line("$name", "born ${doc.str("$p.birthDate").take(7).ifBlank { "not entered" }} · retire at ${RetFormat.age(doc.num("$p.retireAge", 65.0))} · claim SS at ${RetFormat.age(doc.num("$p.ssClaimAge", 67.0))}")
        }
        Line("Spending", "${RetFormat.money(doc.num("essentialSpending", 60000.0))} essential + ${RetFormat.money(doc.num("discretionarySpending", 30000.0))} discretionary")
        val linked = doc.list("accounts").count { (it["include"] as? JsonPrimitive)?.booleanOrNull != false }
        Line("Stocks accounts", "$linked of ${portfolios.size} included")
        Line("Outside assets", "${doc.list("outsideAssets").size}")
        Line("Liabilities", "${doc.list("liabilities").size}")
        Line("Pensions / income", "${doc.list("income").size}")
    }
    Hint("Save sends the profile to the kiosk (kept on the phone and sent when it's back in reach), which computes the plan in a few seconds. Fine-tune goals, strategy, giving and estate later under Edit plan.")
}

// ---------------------------------------------------------------------------------------------------------------
// Fields (48 dp+ touch targets)

@Composable
internal fun RetGroup(title: String, onRemove: (() -> Unit)? = null, content: @Composable () -> Unit) {
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(title, Modifier.weight(1f), fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (onRemove != null) IconButton(onClick = onRemove, modifier = Modifier.size(48.dp)) { Icon(Icons.Filled.Delete, "Remove", tint = SideCarColors.Muted) }
        }
        content()
    }
}

@Composable
private fun Hint(text: String) = Text(text, fontSize = 14.sp, color = SideCarColors.Muted)

@Composable
private fun Line(label: String, value: String) {
    Row { Text(label, Modifier.weight(0.4f), fontSize = 14.sp, color = SideCarColors.Muted); Text(value, Modifier.weight(0.6f), fontSize = 14.sp) }
}

@Composable
private fun TextField(label: String, value: String, onChange: (String) -> Unit) {
    OutlinedTextField(value, onChange, Modifier.fillMaxWidth(), label = { Text(label) }, singleLine = true)
}

private fun fmtNum(v: Double): String = if (v % 1.0 == 0.0) v.toLong().toString() else java.math.BigDecimal(v).setScale(4, java.math.RoundingMode.HALF_UP).stripTrailingZeros().toPlainString()

/** A number at [path]; blank keeps the default (or writes null when [nullable]). */
@Composable
private fun NumField(label: String, doc: ProfileDoc, path: String, def: Double = 0.0, integer: Boolean = false, nullable: Boolean = false,
                     scale: Double = 1.0, digits: Int = 4, prefix: String? = null, suffix: String? = null) {
    val current = if (nullable) doc.numOrNull(path) else doc.num(path, def)
    var text by remember(path) { mutableStateOf(current?.let { fmtNum(java.math.BigDecimal(it * scale).setScale(digits, java.math.RoundingMode.HALF_UP).toDouble()) } ?: "") }
    OutlinedTextField(text, { t ->
        text = t
        val v = t.replace(",", "").replace("$", "").replace("%", "").trim().toDoubleOrNull()
        when {
            v != null -> if (integer) doc.set(path, (v / scale).toInt()) else doc.set(path, v / scale)
            t.isBlank() && nullable -> doc.set(path, JsonNull)
        }
    }, Modifier.fillMaxWidth(), label = { Text(label) }, singleLine = true,
        prefix = prefix?.let { { Text(it) } }, suffix = suffix?.let { { Text(it) } },
        keyboardOptions = KeyboardOptions(keyboardType = if (integer) KeyboardType.Number else KeyboardType.Decimal))
}

@Composable
private fun MoneyField(label: String, doc: ProfileDoc, path: String, def: Double = 0.0, nullable: Boolean = false) =
    NumField(label, doc, path, def = def, nullable = nullable, digits = 0, prefix = "$")

/** A 0-1 fraction at [path], edited as a percent. */
@Composable
private fun PctField(label: String, doc: ProfileDoc, path: String, def: Double = 0.0, nullable: Boolean = false, digits: Int = 0) =
    NumField(label, doc, path, def = def, nullable = nullable, scale = 100.0, digits = digits + 2, suffix = "%")

@Composable
private fun Toggle(label: String, doc: ProfileDoc, path: String, def: Boolean = false) {
    val on = doc.bool(path, def)
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { doc.set(path, !on) }, verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f), fontSize = 15.sp)
        Switch(on, { doc.set(path, it) })
    }
}

@Composable
private fun Choice(label: String, options: List<Pair<String, String>>, value: String, onPick: (String) -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(label, fontSize = 13.sp, color = SideCarColors.Muted)
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            options.forEach { (id, name) -> RetChip(name, id == value || id.toDoubleOrNull()?.let { it == value.toDoubleOrNull() } == true) { onPick(id) } }
        }
    }
}

/** Retirement accounts are one person's (no joint IRAs); taxable, cash and property may be joint. */
private fun allowsJoint(type: String) = type !in listOf("pretax", "roth", "hsa")

private fun fixOwner(doc: ProfileDoc, path: String, type: String) { if (!allowsJoint(type) && doc.num(path).toInt() == 2) doc.set(path, 0) }

@Composable
private fun OwnerChoice(doc: ProfileDoc, path: String, type: String = "taxable", def: Int = 0) {
    if (!doc.married) return
    val joint = allowsJoint(type)
    val options = listOf("0" to doc.personName(0), "1" to doc.personName(1)) + (if (joint) listOf("2" to "Joint") else emptyList())
    val cur = doc.num(path, def.toDouble()).toInt().let { if (!joint && it == 2) 0 else it }
    Choice("Owner", options, cur.toString()) { doc.set(path, it.toInt()) }
    if (!joint) Text("IRAs, Roth IRAs, 401(k)s and HSAs are always one person's (no joint retirement accounts); name the other spouse as beneficiary.", fontSize = 12.sp, color = SideCarColors.Muted)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun DateField(label: String, value: String, onPick: (String) -> Unit) {
    var open by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).background(SideCarColors.Background).clickable { open = true }.padding(horizontal = 14.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f), fontSize = 15.sp, color = SideCarColors.Muted)
        Text(if (value.isBlank()) "Pick a date" else RetFormat.date(value), fontSize = 16.sp, color = if (value.isBlank()) SideCarColors.Amber else Color.White)
    }
    if (open) {
        val initial = runCatching { java.time.LocalDate.parse(value.take(10)) }.getOrNull()
            ?.atStartOfDay(java.time.ZoneOffset.UTC)?.toInstant()?.toEpochMilli()
        val state = rememberDatePickerState(initialSelectedDateMillis = initial, initialDisplayedMonthMillis = initial)
        DatePickerDialog(onDismissRequest = { open = false },
            confirmButton = {
                TextButton(onClick = {
                    state.selectedDateMillis?.let { onPick(java.time.Instant.ofEpochMilli(it).atZone(java.time.ZoneOffset.UTC).toLocalDate().toString()) }
                    open = false
                }, modifier = Modifier.heightIn(min = 48.dp)) { Text("OK") }
            },
            dismissButton = { TextButton(onClick = { open = false }, modifier = Modifier.heightIn(min = 48.dp)) { Text("Cancel") } }) {
            DatePicker(state, showModeToggle = true)
        }
    }
}

/** A flat chip (48 dp tall), selected in cobalt. */
@Composable
internal fun RetChip(label: String, selected: Boolean = false, enabled: Boolean = true, onClick: () -> Unit) {
    Box(Modifier.heightIn(min = 48.dp).background(if (selected) SideCarColors.Cobalt else SideCarColors.PanelBorder)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 14.dp), contentAlignment = Alignment.Center) {
        Text(label, fontSize = 15.sp, color = if (enabled) Color.White else SideCarColors.Muted, maxLines = 1)
    }
}

/** A flat button (48 dp tall). */
@Composable
internal fun RetButton(label: String, color: Color, enabled: Boolean = true, onClick: () -> Unit) {
    Box(Modifier.heightIn(min = 48.dp).background(if (enabled) color else SideCarColors.PanelBorder).clickable(enabled = enabled, onClick = onClick)
        .padding(horizontal = 18.dp), contentAlignment = Alignment.Center) {
        Text(label, fontSize = 16.sp, color = if (enabled) Color.White else SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
    }
}

/** A list item's stable key (its id; the index for an old item without one), so a removed item's fields don't linger. */
private fun itemKey(item: JsonObject, index: Int): String = (item["id"] as? JsonPrimitive)?.content?.takeIf { it.isNotBlank() } ?: "idx$index"

private fun newId(prefix: String) = prefix + java.util.UUID.randomUUID().toString().replace("-", "").take(10)


// ---------------------------------------------------------------------------------------------------------------
// The year-by-year budget (profile.budget; Budget.cs on the kiosk). Items list with an editor sheet, each item's
// timeline as a bar, and the yearly totals. The kiosk expands it (PlanResult.budget), so timelines and totals show the
// last saved budget; edits show after Save.

private val budgetCategories = listOf(
    "housing" to "Housing", "utilities" to "Utilities", "food" to "Food", "transport" to "Transport / cars", "travel" to "Travel",
    "health" to "Health (out-of-pocket)", "insurance" to "Insurance", "gifts" to "Gifts", "personal" to "Personal",
    "entertainment" to "Entertainment", "upkeep" to "Home upkeep", "other" to "Other",
)

@Composable
private fun BudgetSection(doc: ProfileDoc, budget: app.sidecarmonitor.data.RetBudget?) {
    var open by remember { mutableStateOf<String?>(null) }
    val items = doc.list("budget.items")
    RetGroup("Budget") {
        Hint("Today's dollars a year. Leave out income taxes, health insurance and Medicare (Healthcare adds them) and mortgage payments (Debts). Life-stage ages are " + (if (doc.married) "the older of you." else "yours."))
        if (doc.bool("budget.seeded") && !doc.bool("budget.edited"))
            Text("Started from a typical retiree budget (BLS Consumer Expenditure Survey, households 65+) scaled to your numbers. Change any line to make it yours.", fontSize = 14.sp, color = SideCarColors.Amber)
        if (budget != null && budget.total.isNotEmpty()) {
            val n = budget.total.size
            fun at(i: Int) = if (i < n) " · at ${budget.ages[i]}: ${RetFormat.money(budget.total[i])}" else ""
            Text("${budget.years.first()}: ${RetFormat.money(budget.essential.first())} required + ${RetFormat.money(budget.discretionary.first())} discretionary${at(10)}${at(20)}",
                fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
        val maxAmt = budget?.items?.flatMap { it.amounts }?.maxOrNull()?.takeIf { it > 0 } ?: 1.0
        items.forEachIndexed { i, item -> androidx.compose.runtime.key(itemKey(item, i)) {
            val id = (item["id"] as? JsonPrimitive)?.content ?: ""
            val row = budget?.items?.firstOrNull { it.id == id }
            val name = doc.str("budget.items.$i.name").ifBlank { "Item ${i + 1}" }
            val essential = doc.bool("budget.items.$i.essential", true)
            Column(Modifier.fillMaxWidth().heightIn(min = 56.dp).background(SideCarColors.Background).clickable { open = id }.padding(10.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(name, Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(if (essential) "Required" else "Discretionary", fontSize = 13.sp, color = if (essential) SideCarColors.Cobalt else SideCarColors.Teal)
                }
                Text(row?.summary?.ifBlank { null } ?: RetFormat.money(doc.num("budget.items.$i.amount")) + " a year", fontSize = 13.sp, color = SideCarColors.Muted)
                if (row != null && row.amounts.isNotEmpty()) BudgetBar(row.amounts, maxAmt, if (essential) SideCarColors.Cobalt else SideCarColors.Teal)
            }
        } }
        RetButton("+ Add an item", SideCarColors.Panel) {
            val nid = newId("bi_")
            doc.add("budget.items", buildJsonObject { put("id", nid); put("name", "New item"); put("category", "other"); put("amount", 0); put("essential", false); put("inflation", "cpi") })
            doc.set("budget.edited", true)
            open = nid
        }
    }
    if (budget != null && budget.years.isNotEmpty()) BudgetTotals(budget)
    val idx = items.indexOfFirst { (it["id"] as? JsonPrimitive)?.content == open }
    if (open != null && idx >= 0) BudgetItemSheet(doc, idx) { open = null }
}

/** One item's amounts across the plan years as thin bars (height = amount). */
@Composable
private fun BudgetBar(amounts: List<Double>, max: Double, color: Color) {
    androidx.compose.foundation.Canvas(Modifier.fillMaxWidth().heightIn(min = 22.dp, max = 22.dp)) {
        val n = amounts.size
        if (n == 0) return@Canvas
        val w = size.width / n
        amounts.forEachIndexed { t, v ->
            val h = (v / max).coerceIn(0.0, 1.0).toFloat() * size.height
            if (h > 0f) drawRect(color, topLeft = androidx.compose.ui.geometry.Offset(t * w, size.height - h), size = androidx.compose.ui.geometry.Size((w - 1f).coerceAtLeast(1f), h))
        }
    }
}

/** Required / discretionary / total by year (a vertical list: no sideways grid on the phone). */
@Composable
private fun BudgetTotals(b: app.sidecarmonitor.data.RetBudget) {
    var all by remember { mutableStateOf(false) }
    RetGroup("Year by year") {
        Row { listOf("Year · age" to 0.34f, "Required" to 0.22f, "Discr." to 0.22f, "Total" to 0.22f).forEach { (t, w) -> Text(t, Modifier.weight(w), fontSize = 13.sp, color = SideCarColors.Muted) } }
        val n = b.years.size
        val shown = if (all) (0 until n).toList() else (0 until n).filter { it < 5 || it % 5 == 0 || it == n - 1 }
        for (t in shown) Row {
            Text("${b.years[t]} · ${b.ages.getOrNull(t) ?: ""}", Modifier.weight(0.34f), fontSize = 14.sp)
            Text(RetFormat.short(b.essential.getOrElse(t) { 0.0 }), Modifier.weight(0.22f), fontSize = 14.sp, color = SideCarColors.Cobalt)
            Text(RetFormat.short(b.discretionary.getOrElse(t) { 0.0 }), Modifier.weight(0.22f), fontSize = 14.sp, color = SideCarColors.Teal)
            Text(RetFormat.short(b.total.getOrElse(t) { 0.0 }), Modifier.weight(0.22f), fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
        }
        RetButton(if (all) "Show every 5 years" else "Show every year", SideCarColors.Panel) { all = !all }
        Hint("Health items grow with healthcare inflation in the plan; amounts here are at today's prices. Saved budget: edits show here after Save.")
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun BudgetItemSheet(doc: ProfileDoc, i: Int, onClose: () -> Unit) {
    val b = "budget.items.$i"
    val before = remember(i) { doc.get(b) }
    fun close() { if (doc.get(b) != before) doc.set("budget.edited", true); onClose() }
    val thisYear = java.time.LocalDate.now().year
    androidx.compose.material3.ModalBottomSheet(onDismissRequest = { close() },
        sheetState = androidx.compose.material3.rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = SideCarColors.Panel) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text(doc.str("$b.name").ifBlank { "Item" }, fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
            TextField("Name", doc.str("$b.name")) { doc.set("$b.name", it) }
            MoneyField("Amount a year (today's dollars)", doc, "$b.amount")
            Toggle("Required (off = discretionary: cut first in bad years)", doc, "$b.essential", def = true)
            Choice("Category", budgetCategories, doc.str("$b.category", "other")) { doc.set("$b.category", it) }
            if (doc.str("$b.category") == "health") Hint("Out-of-pocket only: health insurance and Medicare are already in the plan.")
            Choice("Grows with", listOf("cpi" to "Inflation", "healthcare" to "Healthcare inflation", "real" to "Inflation + a fixed %"), doc.str("$b.inflation", "cpi")) { doc.set("$b.inflation", it) }
            if (doc.str("$b.inflation") == "real") PctField("Above inflation, a year", doc, "$b.realGrowth", digits = 1)
            if (doc.married) PctField("Continues after the first death (blank = the survivor share above)", doc, "$b.survivorShare", nullable = true)
            for ((key, label) in listOf("start" to "From", "end" to "Until")) {
                if (doc.married) Choice("$label: whose age", listOf("0" to doc.personName(0), "1" to doc.personName(1)), doc.num("$b.$key.person").toInt().toString()) { doc.set("$b.$key.person", it.toInt()) }
                NumField("$label age (blank = ${if (key == "start") "from now" else "to the end"})", doc, "$b.$key.age", integer = true, nullable = true)
                NumField("…or $label year", doc, "$b.$key.year", integer = true, nullable = true)
            }
            Hint("\"Until 87\" stops at 87.")

            Text("Life stages: from an age or year on, the amount changes", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            doc.list("$b.steps").forEachIndexed { j, st -> androidx.compose.runtime.key("step$j${st.hashCode()}") {
                val s = "$b.steps.$j"
                RetGroup((doc.str("$s.label").ifBlank { "Stage ${j + 1}" }), onRemove = { doc.removeAt("$b.steps", j) }) {
                    if (doc.married) Choice("Whose age", listOf("0" to doc.personName(0), "1" to doc.personName(1)), doc.num("$s.person").toInt().toString()) { doc.set("$s.person", it.toInt()) }
                    NumField("From age", doc, "$s.fromAge", integer = true, nullable = true)
                    NumField("…or from year", doc, "$s.fromYear", integer = true, nullable = true)
                    MoneyField("Amount a year from then", doc, "$s.amount")
                    TextField("Label", doc.str("$s.label")) { doc.set("$s.label", it) }
                }
            } }
            RetButton("+ Add a life stage", SideCarColors.Panel) {
                doc.add("$b.steps", buildJsonObject { put("person", 0); put("fromAge", 80); put("amount", kotlin.math.round(doc.num("$b.amount") / 2)); put("label", "") })
            }

            Text("Comes back every few years", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            if (doc.get("$b.repeat") is JsonObject) {
                RetGroup("Repeat", onRemove = { doc.set("$b.repeat", JsonNull) }) {
                    MoneyField("Amount each time", doc, "$b.repeat.amount")
                    NumField("Every N years", doc, "$b.repeat.everyYears", def = 8.0, integer = true)
                    NumField("First in year (blank = when the item starts)", doc, "$b.repeat.firstYear", integer = true, nullable = true)
                }
            } else RetButton("+ Add a repeat (e.g. a car every 8 years)", SideCarColors.Panel) {
                doc.set("$b.repeat", buildJsonObject { put("everyYears", 8); put("amount", 30000); put("firstYear", thisYear + 2) })
            }

            Text("One-year amounts (replace that year)", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
            val ov = (doc.get("$b.overrides") as? JsonObject).orEmpty()
            ov.entries.sortedBy { it.key }.forEach { (year, v) ->
                Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text("$year: ${RetFormat.money((v as? JsonPrimitive)?.doubleOrNull ?: 0.0)}", Modifier.weight(1f), fontSize = 15.sp)
                    IconButton(onClick = { doc.set("$b.overrides", JsonObject(ov - year)) }, modifier = Modifier.size(48.dp)) { Icon(Icons.Filled.Delete, "Remove", tint = SideCarColors.Muted) }
                }
            }
            var ovYear by remember(i) { mutableStateOf("") }
            var ovAmt by remember(i) { mutableStateOf("") }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                OutlinedTextField(ovYear, { ovYear = it }, Modifier.weight(1f), label = { Text("Year") }, singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number))
                OutlinedTextField(ovAmt, { ovAmt = it }, Modifier.weight(1f), label = { Text("Amount") }, singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
            }
            RetButton("Set that year", SideCarColors.Panel) {
                val y = ovYear.trim().toIntOrNull(); val a = ovAmt.replace(",", "").replace("$", "").trim().toDoubleOrNull()
                if (y != null && y in 1950..2200 && a != null && a >= 0) { doc.set("$b.overrides", JsonObject(ov + (y.toString() to JsonPrimitive(a)))); ovYear = ""; ovAmt = "" }
            }
            val note = doc.str("$b.note")
            if (note.isNotBlank()) Hint(note)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                RetButton("Done", SideCarColors.Emerald) { close() }
                RetButton("Delete item", SideCarColors.Crimson) { doc.removeAt("budget.items", i); doc.set("budget.edited", true); onClose() }
            }
            Spacer(Modifier.heightIn(min = 48.dp))
        }
    }
}
