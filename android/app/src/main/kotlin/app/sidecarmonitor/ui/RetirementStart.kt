package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.RetAccuracy
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

// Progressive setup on the phone / tablet: Quick start (one screen) and, on the Overview, the accuracy meter with the
// "Improve your plan" checklist and the assumed values (src/SideCarTasks/Retirement/Accuracy.cs, QuickStart.cs).

private val qsMonths = listOf("Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec")

/** A typical spending figure, as the kiosk computes it (QuickStart.TypicalSpending): 70% of pay, else $90k / $60k. */
private fun typicalSpending(pay: Double, married: Boolean): Double =
    if (pay > 0) maxOf(20000.0, Math.round(pay * 0.7 / 1000.0) * 1000.0) else if (married) 90000.0 else 60000.0

/**
 * Quick start: married / single, birth month and year (and the spouse's), retirement age, one spending number or a
 * typical figure, optional pay. [onSubmit] gets the QuickStartInput JSON for POST /api/retirement/quickstart.
 */
@Composable
internal fun QuickStartScreen(busy: Boolean, error: String?, portfolios: Int?, disclaimer: String, onSubmit: (JsonObject) -> Unit, onFull: () -> Unit) {
    var married by rememberSaveable { mutableStateOf(true) }
    var month by rememberSaveable { mutableStateOf(0) }
    var year by rememberSaveable { mutableStateOf("") }
    var spouseMonth by rememberSaveable { mutableStateOf(0) }
    var spouseYear by rememberSaveable { mutableStateOf("") }
    var retireAge by rememberSaveable { mutableStateOf("65") }
    var typical by rememberSaveable { mutableStateOf(true) }
    var spending by rememberSaveable { mutableStateOf("") }
    var pay by rememberSaveable { mutableStateOf("") }
    var spousePay by rememberSaveable { mutableStateOf("") }
    var tried by rememberSaveable { mutableStateOf(false) }
    val thisYear = java.time.LocalDate.now().year
    fun yearOk(y: String) = y.toIntOrNull()?.let { it in (thisYear - 110)..(thisYear - 15) } == true
    val missing = buildList {
        if (month == 0 || !yearOk(year)) add("your birth month and year")
        if (married && (spouseMonth == 0 || !yearOk(spouseYear))) add("your spouse's birth month and year")
        if ((retireAge.toDoubleOrNull() ?: 0.0) !in 40.0..80.0) add("a retirement age between 40 and 80")
        if (!typical && (spending.toDoubleOrNull() ?: 0.0) <= 0) add("a spending figure (or use a typical one)")
    }
    val payTotal = (pay.toDoubleOrNull() ?: 0.0) + (if (married) spousePay.toDoubleOrNull() ?: 0.0 else 0.0)

    Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(12.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("Quick start", fontSize = 20.sp, fontWeight = FontWeight.SemiBold)
            Text("Four answers and you'll see your plan. Everything else starts from clearly labelled estimates you can replace over time; the plan ranks which ones matter most.",
                fontSize = 15.sp, lineHeight = 22.sp, color = SideCarColors.Muted)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                RetChip("Married", married) { married = true }
                RetChip("Single", !married) { married = false }
            }
            QsBirth("Your birth", month, year, { month = it }, { year = it })
            if (married) QsBirth("Your spouse's birth", spouseMonth, spouseYear, { spouseMonth = it }, { spouseYear = it })
            QsNumber("Retire at age", retireAge) { retireAge = it }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("Use a typical spending figure", Modifier.weight(1f), fontSize = 15.sp)
                Switch(typical, { typical = it })
            }
            if (typical) Text("The plan will use ${app.sidecarmonitor.data.RetFormat.money(typicalSpending(payTotal, married))} a year" +
                (if (payTotal > 0) " (about 70% of pay)" else if (married) " (typical for a couple)" else " (typical for one person)") +
                ", before taxes and healthcare (the plan adds those).", fontSize = 14.sp, color = SideCarColors.Muted)
            else QsNumber("Spending a year in retirement (today's \$, before taxes and healthcare)", spending) { spending = it }
            QsNumber("Your pay a year (optional)", pay) { pay = it }
            if (married) QsNumber("Spouse's pay a year (optional)", spousePay) { spousePay = it }
            Text(if (portfolios != null && portfolios > 0) "Your $portfolios Stocks portfolio${if (portfolios == 1) " is" else "s are"} linked automatically, with the account type guessed from the name. Social Security, healthcare and returns start from estimates."
                else "Your Stocks portfolios are linked automatically, with the account type guessed from the name. Social Security, healthcare and returns start from estimates.",
                fontSize = 13.sp, color = SideCarColors.Muted)
            if (tried && missing.isNotEmpty()) Text("Still needed: " + missing.joinToString(", ") + ".", fontSize = 14.sp, color = SideCarColors.Amber)
            if (error != null) Text(error, fontSize = 14.sp, color = SideCarColors.Amber)
            RetButton(if (busy) "Building your plan…" else "See my plan", SideCarColors.Emerald, enabled = !busy) {
                tried = true
                if (missing.isEmpty()) onSubmit(buildJsonObject {
                    put("married", married)
                    put("birthYear", year.toInt()); put("birthMonth", month)
                    if (married) { put("spouseBirthYear", spouseYear.toInt()); put("spouseBirthMonth", spouseMonth) }
                    put("retireAge", retireAge.toDouble())
                    if (!typical) put("spending", spending.toDouble())
                    pay.toDoubleOrNull()?.takeIf { it > 0 }?.let { put("income", it) }
                    if (married) spousePay.toDoubleOrNull()?.takeIf { it > 0 }?.let { put("spouseIncome", it) }
                })
            }
            RetButton("I'd rather fill in everything", SideCarColors.Panel) { onFull() }
        }
        if (disclaimer.isNotBlank()) Text("ⓘ $disclaimer", fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)
    }
}

@Composable
private fun QsBirth(label: String, month: Int, year: String, onMonth: (Int) -> Unit, onYear: (String) -> Unit) {
    Text("$label month", fontSize = 13.sp, color = SideCarColors.Muted)
    for (row in 0..1) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp)) {
        for (c in 0..5) {
            val m = row * 6 + c + 1
            Box(Modifier.weight(1f).heightIn(min = 48.dp).background(if (month == m) SideCarColors.Cobalt else SideCarColors.PanelBorder).clickable { onMonth(m) },
                contentAlignment = Alignment.Center) { Text(qsMonths[m - 1], fontSize = 14.sp, color = Color.White, maxLines = 1) }
        }
    }
    OutlinedTextField(year, { t -> onYear(t.filter { it.isDigit() }.take(4)) }, Modifier.fillMaxWidth(), label = { Text("$label year") },
        placeholder = { Text("YYYY") }, singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number))
}

@Composable
private fun QsNumber(label: String, value: String, onChange: (String) -> Unit) =
    OutlinedTextField(value, { t -> onChange(t.filter { it.isDigit() || it == '.' }.take(10)) }, Modifier.fillMaxWidth(), label = { Text(label) },
        singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))

/**
 * The accuracy meter and the "Improve your plan" checklist. [onOpen] (section, item id, title) opens just that profile
 * section; [onMark] (item id, skip|unskip) uses the estimate / brings an item back.
 */
@Composable
internal fun AccuracyCard(a: RetAccuracy, onOpen: (String, String?, String) -> Unit, onMark: (String, String) -> Unit) {
    if (a.level.isBlank()) return
    val color = when (a.level) { "Detailed" -> SideCarColors.Ok; "Good" -> SideCarColors.Cobalt; else -> SideCarColors.Amber }
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(if (a.items.isNotEmpty()) "Improve your plan" else "Plan accuracy", Modifier.weight(1f), fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            Text("${a.doneCount} of ${a.totalCount} entered", fontSize = 13.sp, color = SideCarColors.Muted)
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(a.level, Modifier.background(color).padding(horizontal = 8.dp, vertical = 3.dp), fontSize = 13.sp, color = Color.White, fontWeight = FontWeight.SemiBold)
            RetMeter(a.score / 100.0, color, Modifier.padding(start = 12.dp).weight(1f), marker = 0.85)
            Text(" ${a.score}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
        Text("Basic → Good (50) → Detailed (85)", fontSize = 12.sp, color = SideCarColors.Muted)
        if (a.summary.isNotBlank()) Text(a.summary, fontSize = 14.sp, lineHeight = 20.sp)
        a.items.forEachIndexed { i, it ->
            Column(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.35f)).padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text("${i + 1}. ${it.title}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                if (it.detail.isNotBlank()) Text(it.detail, fontSize = 14.sp, lineHeight = 20.sp)
                if (it.impact.isNotBlank()) Text("Impact: ${it.impact}", fontSize = 13.sp, color = SideCarColors.Amber)
                if (it.link == "stocks") Text("Cost basis lives in Stocks: open the account on the Accounts tab and edit each holding's cost.", fontSize = 13.sp, color = SideCarColors.Muted)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (it.link != "stocks") RetButton(it.action.ifBlank { "Enter it" }, SideCarColors.Cobalt) { onOpen(it.section, it.id, it.title) }
                    RetButton("Skip — use the estimate", SideCarColors.Panel) { onMark(it.id, "skip") }
                }
            }
        }
        if (a.skipped.isNotEmpty()) {
            Text("Skipped, using the estimate:", fontSize = 13.sp, color = SideCarColors.Muted)
            a.skipped.forEach { RetButton("Undo skip: ${it.title}", SideCarColors.Panel) { onMark(it.id, "unskip") } }
        }
        a.warnings.filter { it.isNotBlank() }.distinct().forEach { Text("⚠ $it", fontSize = 14.sp, color = SideCarColors.Amber) }
    }
}

/** Every assumed value; tap one to enter the real number. */
@Composable
internal fun AssumedValuesCard(a: RetAccuracy, onOpen: (String, String?, String) -> Unit) {
    if (a.assumptions.isEmpty()) return
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text("What the plan assumes", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
        Text("Tap any of these to enter your real number.", fontSize = 12.sp, color = SideCarColors.Muted)
        a.assumptions.forEach { x ->
            Column(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { onOpen(x.section, x.item, x.label) }.padding(vertical = 6.dp)) {
                Text("Assumed: ${x.label} — ${x.value}", fontSize = 14.sp)
                Text("${x.source} · tap to enter yours", fontSize = 12.sp, color = SideCarColors.Teal)
            }
        }
    }
}
