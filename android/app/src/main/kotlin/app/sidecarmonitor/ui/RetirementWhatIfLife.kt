package app.sidecarmonitor.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.RetFormat
import app.sidecarmonitor.data.RetPerson
import app.sidecarmonitor.data.RetPlan
import app.sidecarmonitor.data.RetScenario
import kotlinx.serialization.json.JsonObjectBuilder
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * The What-if section's two life-event groups, each collapsed by default: Disability (per person still working: on / off, the
 * onset age and an optional disability-insurance benefit) and Care at home (who, start age, years, hours a week, the hourly
 * rate with the CareScout default shown, one-time home changes). They add fields to the same live what-if request
 * (POST /api/retirement/whatif); "Try it" runs it again now. No horizontal scrollers here (the section sits in a vertical one).
 */
internal class LifeWhatIfState {
    var disOpen by mutableStateOf(false)
    var careOpen by mutableStateOf(false)
    var dis0 by mutableStateOf<Float?>(null)
    var dis1 by mutableStateOf<Float?>(null)
    var ltd0 by mutableStateOf(0f)
    var ltd1 by mutableStateOf(0f)
    var careOn by mutableStateOf(false)
    var carePerson by mutableIntStateOf(0)
    var careStart by mutableStateOf(82f)
    var careYears by mutableStateOf(4f)
    var careHours by mutableStateOf(44f)
    var careRate by mutableStateOf<Float?>(null)
    var careMods by mutableStateOf(0f)
    /** Bumped by "Try it" so the same changes run again. */
    var nonce by mutableIntStateOf(0)

    val active: Boolean get() = dis0 != null || dis1 != null || careOn

    fun reset() { dis0 = null; dis1 = null; ltd0 = 0f; ltd1 = 0f; careOn = false; careRate = null; careMods = 0f; carePerson = 0 }

    fun put(b: JsonObjectBuilder, married: Boolean) {
        dis0?.let { b.put("disabledAge", it.toDouble()); if (ltd0 > 0f) b.put("disabilityInsuranceMonthly", ltd0.toDouble()) }
        if (married) dis1?.let { b.put("spouseDisabledAge", it.toDouble()); if (ltd1 > 0f) b.put("spouseDisabilityInsuranceMonthly", ltd1.toDouble()) }
        if (careOn) b.putJsonObject("homeCare") {
            put("person", if (married) carePerson else 0)
            put("startAge", careStart.roundToInt())
            put("years", careYears.roundToInt())
            put("hoursPerWeek", careHours.roundToInt())
            careRate?.let { put("hourlyCost", it.toDouble()) }
            if (careMods > 0f) put("homeMods", careMods.toDouble())
        }
    }
}

@Composable
internal fun LifeWhatIfGroups(s: LifeWhatIfState, plan: RetPlan) {
    val p0 = plan.household.people.getOrNull(0)
    val p1 = plan.household.people.getOrNull(1)?.takeIf { plan.household.married }

    GroupHeader("Disability", s.disOpen) { s.disOpen = !s.disOpen }
    if (s.disOpen) {
        Note("If someone still working became disabled: pay and savings stop, SSDI starts after 5 months at the full benefit (no early reduction), Medicare 24 months after that.")
        val working = listOfNotNull(p0?.takeIf { it.working }?.let { 0 to it }, p1?.takeIf { it.working }?.let { 1 to it })
        if (working.isEmpty()) Note("Nobody in the plan is still working with pay, so there's nothing to model.")
        working.forEach { (i, x) -> DisabilityPerson(s, i, x) }
        if (working.isNotEmpty()) RetButton("Try it", SideCarColors.Teal) { s.nonce++ }
    }

    GroupHeader("Care at home", s.careOpen) { s.careOpen = !s.careOpen }
    if (s.careOpen) {
        val rate = plan.assumptions.homeCareHourly.takeIf { it > 0 }
        Note("A home health aide for one or both of you, paid from the plan less any long-term-care policy. " +
            (rate?.let { "Default rate ${money2(it)}/hour (CareScout Colorado median, 44 h/week)" } ?: "Default rate: Colorado's median") + ", rising with healthcare costs.")
        RetButton(if (s.careOn) "On" else "Off (tap to try)", if (s.careOn) SideCarColors.Cobalt else SideCarColors.PanelBorder) {
            s.careOn = !s.careOn
            if (s.careOn) s.careStart = maxOf(82f, ((p0?.age ?: 60) + 1).toFloat())
        }
        if (s.careOn) {
            if (p1 != null) {
                Text("Who", fontSize = 14.sp, color = SideCarColors.Muted)
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.fillMaxWidth()) {
                    listOf(p0?.name ?: "You", p1.name, "Both").forEachIndexed { i, label ->
                        Choice(label, s.carePerson == i, Modifier.weight(1f)) { s.carePerson = i }
                    }
                }
            }
            val minAge = maxOf(55, (p0?.age ?: 55) + 1).toFloat()
            LifeSlider(if (s.carePerson == 2) "Starting at each person's age" else "Starting at age", RetFormat.age(s.careStart.toDouble()), s.careStart.coerceAtLeast(minAge), minAge..100f, (100 - minAge).toInt() - 1) { s.careStart = it.roundToInt().toFloat() }
            LifeSlider("For", "${s.careYears.roundToInt()} year${if (s.careYears.roundToInt() == 1) "" else "s"}", s.careYears, 1f..10f, 8) { s.careYears = it.roundToInt().toFloat() }
            LifeSlider("Hours a week", "${s.careHours.roundToInt()} h", s.careHours, 4f..168f, 40) { s.careHours = it.roundToInt().toFloat() }
            val shownRate = s.careRate ?: rate?.toFloat() ?: 43f
            LifeSlider("Cost an hour", money2(shownRate.toDouble()) + if (s.careRate == null) " (default)" else "", shownRate, 15f..100f, 84) {
                val v = it.roundToInt().toFloat()
                s.careRate = if (rate != null && abs(v - rate) < 0.5) null else v
            }
            if (s.careRate != null) RetButton("Use the default rate", SideCarColors.PanelBorder) { s.careRate = null }
            LifeSlider("Home changes (one time)", if (s.careMods == 0f) "none" else RetFormat.money(s.careMods.toDouble()), s.careMods, 0f..150_000f, 59) { s.careMods = (it / 2500f).roundToInt() * 2500f }
            val perYear = s.careHours * 52 * shownRate
            Note("About ${RetFormat.money(perYear.toDouble())} a year in today's dollars, less any long-term-care policy in the profile.")
            RetButton("Try it", SideCarColors.Teal) { s.nonce++ }
        }
    }
}

@Composable
private fun DisabilityPerson(s: LifeWhatIfState, i: Int, x: RetPerson) {
    val lo = x.age + 1
    val hi = ceil(min(x.retireAge, x.fraAge)).toInt() - 1
    if (hi < lo) { Note("${x.name} retires within a year: nothing to model."); return }
    val age = if (i == 0) s.dis0 else s.dis1
    fun set(v: Float?) { if (i == 0) { s.dis0 = v; if (v == null) s.ltd0 = 0f } else { s.dis1 = v; if (v == null) s.ltd1 = 0f } }
    RetButton(if (age == null) "${x.name}: off (tap to try)" else "${x.name}: on", if (age == null) SideCarColors.PanelBorder else SideCarColors.Cobalt) {
        set(if (age == null) ((lo + hi) / 2).toFloat() else null)
    }
    if (age != null) {
        if (hi > lo) LifeSlider("${x.name} disabled at", RetFormat.age(age.toDouble()), age, lo.toFloat()..hi.toFloat(), (hi - lo - 1).coerceAtLeast(0)) { set(it.roundToInt().toFloat()) }
        else Note("${x.name} disabled at $lo")
        val ltd = if (i == 0) s.ltd0 else s.ltd1
        LifeSlider("Disability insurance a month", if (ltd == 0f) "none" else RetFormat.money(ltd.toDouble()), ltd, 0f..15_000f, 59) {
            val v = (it / 250f).roundToInt() * 250f
            if (i == 0) s.ltd0 = v else s.ltd1 = v
        }
    }
}

/** The disability and home-care figures under the what-if result. */
@Composable
internal fun LifeWhatIfResults(r: RetScenario) {
    r.disability?.let { d ->
        Text("Disability", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 8.dp))
        d.people.forEach { x ->
            Note("${x.name}: disabled at ${RetFormat.age(x.onsetAge)} (${x.onsetYear}). SSDI ${RetFormat.money(x.ssdiMonthly)}/month from ${RetFormat.age(x.ssdiStartAge)} (${x.ssdiStartYear}), the same after full retirement age, vs ${RetFormat.money(x.plannedMonthly)} planned at ${RetFormat.age(x.plannedClaimAge)}. Medicare from ${RetFormat.age(x.medicareStartAge)} (${x.medicareStartYear}).")
        }
        Line("Pay lost", RetFormat.money(d.payLost))
        Line("Savings that stop", RetFormat.money(d.contributionsLost))
        Line("Income gap until planned retirement", RetFormat.money(d.incomeGap))
        Line("Lifetime Social Security", RetFormat.delta(d.lifetimeSsDelta))
        Line("Lifetime healthcare", RetFormat.delta(d.healthcareDelta))
    }
    r.homeCare?.let { h ->
        Text("Care at home", fontSize = 16.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 8.dp))
        Note("${h.hoursPerWeek.roundToInt()} h/week at ${money2(h.hourlyRate)}/hour (${if (h.defaultRate) "CareScout Colorado median" else "as entered"}): about ${RetFormat.money(h.annualCost)} a year to start.")
        Line("Total care cost", RetFormat.money(h.totalCost))
        if (h.policyPaid > 0) Line("Policy pays (${RetFormat.money(h.policyDaily)}/day)", "${RetFormat.money(h.policyPaid)} · ≈ ${fmt1(h.yearsCoveredByPolicy)} of ${fmt1(h.careYears)} years")
        Line("Paid from the plan", RetFormat.money(h.outOfPocket + h.homeMods) + if (h.homeMods > 0) " incl. ${RetFormat.money(h.homeMods)} home changes" else "")
        if (h.worstYear > 0) Line("Worst year (${h.worstYearYear})", RetFormat.money(h.worstYear))
    }
}

private fun money2(v: Double) = "$" + String.format(java.util.Locale.US, if (v >= 100) "%,.0f" else "%.2f", v)
private fun fmt1(v: Double) = String.format(java.util.Locale.US, "%.1f", v)

@Composable
private fun GroupHeader(title: String, open: Boolean, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(onClick = onClick).padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Text((if (open) "▾  " else "▸  ") + title, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
    }
}

@Composable
private fun Note(text: String) = Text(text, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp)

@Composable
private fun Line(label: String, value: String) {
    Row(Modifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(label, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
        Text(value, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = Color.White)
    }
}

@Composable
private fun Choice(label: String, selected: Boolean, modifier: Modifier, onClick: () -> Unit) {
    Column(modifier.heightIn(min = 48.dp).clickable(onClick = onClick)
        .padding(2.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
        Text(label, fontSize = 15.sp, maxLines = 1, color = if (selected) Color.White else SideCarColors.Muted, fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal)
        Text(if (selected) "●" else "○", fontSize = 12.sp, color = if (selected) SideCarColors.Cobalt else SideCarColors.Muted)
    }
}

@Composable
private fun LifeSlider(label: String, value: String, v: Float, range: ClosedFloatingPointRange<Float>, steps: Int, onChange: (Float) -> Unit) {
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(label, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
            Text(value, fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        }
        Slider(v.coerceIn(range.start, range.endInclusive), onChange, Modifier.fillMaxWidth().heightIn(min = 48.dp), valueRange = range, steps = steps.coerceAtLeast(0))
    }
}
