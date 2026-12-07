package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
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
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.RetFormat
import app.sidecarmonitor.data.RetPlan
import app.sidecarmonitor.data.RetSsBreakeven
import app.sidecarmonitor.data.RetSsCum
import app.sidecarmonitor.data.RetSsDecision
import app.sidecarmonitor.data.RetSsPerson

/**
 * The Social Security claiming decision on the phone (Retirement > Social Security; SsDecision in
 * src/SideCarTasks/Retirement/Claiming.cs): the call per person with confidence, reasons and what would change it,
 * "claim now or wait a year", benefits by age (today's dollars or with COLAs), break-even curves with crossover markers
 * (real / nominal / after-tax / discounted; the discount rate is adjustable), the longevity lens, the plan impact of
 * each claiming choice, spouse and survivor, the earnings test. [quickSave] saves one profile change (health, discount
 * rate) through the outbox; [onEditSs] opens the profile's Social Security inputs; [legacy] is the older grid and curves.
 */
@Composable
internal fun SsDecisionSection(plan: RetPlan, quickSave: (String, (ProfileDoc) -> Unit) -> Unit, onEditSs: () -> Unit, legacy: @Composable () -> Unit) {
    val d = plan.ssDecision
    var tab by rememberSaveable { mutableStateOf("decision") }
    if (!d.available) {
        SsCard("Social Security") {
            Text(d.headline.ifBlank { "No Social Security benefit is in the plan yet." }, fontSize = 15.sp)
            RetButton("Enter my statement", SideCarColors.Cobalt) { onEditSs() }
        }
        legacy()
        return
    }
    SsCard("Social Security: when to claim") {
        Text(d.headline, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            listOf("decision" to "Decision", "benefits" to "Benefit by age", "breakeven" to "Break-even", "longevity" to "Longevity",
                "impact" to "Plan impact", "couple" to "Spouse & survivor", "rules" to "Earnings test & tax")
                .filter { it.first != "couple" || d.couple != null }
                .forEach { (id, name) -> RetChip(name, tab == id) { tab = id } }
        }
    }
    when (tab) {
        "benefits" -> SsBenefitsTab(d)
        "breakeven" -> SsBreakevenTab(d, quickSave)
        "longevity" -> SsLongevityTab(d)
        "impact" -> { SsImpactTab(d, plan.household.married); legacy() }
        "couple" -> SsCoupleTab(d)
        "rules" -> SsRulesTab(d)
        else -> SsDecisionTab(d, quickSave, onEditSs)
    }
}

private fun fa(a: Double): String {
    val y = kotlin.math.floor(a + 1e-9).toInt()
    var m = Math.round((a - y) * 12).toInt()
    var yy = y
    if (m == 12) { yy++; m = 0 }
    return if (m == 0) "$yy" else "$yy and $m mo"
}

private fun confColor(c: String): Color = when (c) { "high" -> SideCarColors.Ok; "medium" -> SideCarColors.Amber; else -> SideCarColors.Alert }
private fun be1(v: Double?): String = v?.let { String.format(java.util.Locale.US, "%.1f", it) } ?: "never"

@Composable
private fun SsCard(title: String, content: @Composable () -> Unit) {
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(title, fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
        content()
    }
}

@Composable
private fun SsBullet(text: String, color: Color = Color.White) {
    Row { Text("•  ", fontSize = 14.sp, color = SideCarColors.Muted); Text(text, fontSize = 14.sp, lineHeight = 20.sp, color = color) }
}

@Composable
private fun SsHint(text: String) = Text(text, fontSize = 12.sp, color = SideCarColors.Muted)

/** A small table: the first column takes the room, the rest are fixed widths (scrolls sideways on a phone). */
@Composable
private fun SsTable(head: List<String>, rows: List<List<String>>, strong: (Int) -> Boolean = { false }) {
    Column(Modifier.horizontalScroll(rememberScrollState())) {
        Row { head.forEachIndexed { i, h -> Text(h, Modifier.width(if (i == 0) 130.dp else 92.dp).padding(vertical = 4.dp), fontSize = 12.sp, color = SideCarColors.Muted) } }
        rows.forEachIndexed { r, row ->
            Row(Modifier.background(if (strong(r)) SideCarColors.Cobalt.copy(alpha = 0.25f) else Color.Transparent)) {
                row.forEachIndexed { i, c -> Text(c, Modifier.width(if (i == 0) 130.dp else 92.dp).padding(vertical = 5.dp), fontSize = 13.sp, fontWeight = if (strong(r)) FontWeight.SemiBold else FontWeight.Normal) }
            }
        }
    }
}

@Composable
private fun SsSource(x: RetSsPerson, onEditSs: (() -> Unit)? = null) {
    val text = if (x.spousalOnly) "No work record of their own: the benefit is the spousal one (and the survivor benefit after a death)."
    else "Full-retirement-age benefit ${RetFormat.money(x.pia)}/month, ${x.piaSourceLabel}. Full retirement age ${fa(x.fraAge)}."
    Text(text, fontSize = 14.sp, color = if (x.piaSource == "estimate") SideCarColors.Amber else Color.White)
    if (x.piaSource == "estimate" && onEditSs != null) RetButton("Rough estimate: enter or import the statement", SideCarColors.Amber) { onEditSs() }
    x.piaNotes.forEach { SsHint("⚠ $it") }
}

@Composable
private fun SsDecisionTab(d: RetSsDecision, quickSave: (String, (ProfileDoc) -> Unit) -> Unit, onEditSs: () -> Unit) {
    d.people.forEach { x ->
        SsCard(x.name) {
            SsSource(x, onEditSs)
            val rec = x.recommendation
            if (x.alreadyClaimed || rec.age <= 0) {
                Text(rec.summary.ifBlank { "No benefit of their own to decide on." }, fontSize = 14.sp)
                return@SsCard
            }
            Text("★ Claim at ${fa(rec.age)}", fontSize = 24.sp, fontWeight = FontWeight.SemiBold, color = confColor(rec.confidence))
            Text(rec.summary, fontSize = 15.sp)
            Text("Why", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            rec.reasons.forEach { SsBullet(it) }
            Text("What would change my mind", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            rec.changeMyMind.forEach { SsBullet(it, SideCarColors.Muted) }
            x.nowVsWait?.let { n ->
                Column(Modifier.fillMaxWidth().background(SideCarColors.Background).border(1.dp, if (n.verdict == "wait") SideCarColors.Ok else SideCarColors.Amber).padding(12.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text("Claim now or wait a year? ${if (n.verdict == "wait") "Wait." else "Claim now."}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold,
                        color = if (n.verdict == "wait") SideCarColors.Ok else SideCarColors.Amber)
                    Text(n.answer, fontSize = 14.sp)
                }
            }
            if (rec.alternatives.isNotEmpty()) {
                Text("The alternatives", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                SsTable(listOf("Claim at", "Monthly", "Success", "vs ★", "Life-table"),
                    rec.alternatives.map { a -> listOf((if (a.recommended) "★ " else "") + a.label, RetFormat.money(a.monthly), a.success?.let { RetFormat.pct(it) } ?: "",
                        a.successDelta?.let { RetFormat.pts(it) } ?: "", if (a.recommended) "best" else RetFormat.delta(a.expectedDelta)) }) { rec.alternatives[it].recommended }
            }
            Text("Health vs others the same age (half live past ${x.medianLifespan.toInt()})", fontSize = 13.sp, color = SideCarColors.Muted)
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("below" to "Below average", "average" to "Average", "above" to "Above average").forEach { (id, name) ->
                    RetChip(name, x.health == id) {
                        if (x.health != id) quickSave("Saved. Recomputing with $name health…") { it.set(if (x.index == 0) "primary.health" else "spouse.health", id) }
                    }
                }
            }
            if (x.dates.isNotEmpty()) SsHint("Decision dates: " + x.dates.joinToString(" · ") { "${it.label} ${RetFormat.date(it.date)}" })
        }
    }
    SsHint("A recommendation from your inputs and the life table, not a guarantee. You can apply up to four months before benefits start, at ssa.gov.")
}

@Composable
private fun SsBenefitsTab(d: RetSsDecision) {
    var cola by rememberSaveable { mutableStateOf(false) }
    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        RetChip("Today's dollars", !cola) { cola = false }
        RetChip("With COLAs", cola) { cola = true }
    }
    d.people.filter { it.table.isNotEmpty() }.forEach { x ->
        SsCard(x.name) {
            SsSource(x)
            SsTable(listOf("Claim at", "% of FRA", "Monthly", "A year", "Starts"),
                x.table.map { t ->
                    val m = if (cola) t.monthlyNominal else t.monthlyToday
                    listOf((if (t.recommended) "★ " else "") + t.label + (if (t.planned) " (plan)" else "") + (if (t.past) " (passed)" else ""),
                        RetFormat.pct(t.factor, 1), RetFormat.money(m), RetFormat.money(12 * m), t.startYear.toString())
                }) { x.table[it].recommended }
            SsHint(if (x.spousalOnly) "Spousal benefit: up to 50% of the worker's full benefit, reduced before full retirement age; no delayed credits after it."
                else "Before full retirement age: 5/9 of 1% less a month for 36 months, 5/12 of 1% beyond. After it: 2/3 of 1% more a month (8% a year) to 70.")
        }
    }
}

@Composable
private fun SsBreakevenTab(d: RetSsDecision, quickSave: (String, (ProfileDoc) -> Unit) -> Unit) {
    var mode by rememberSaveable { mutableStateOf("real") }
    val a = d.assumptions
    SsCard("Count the checks") {
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            listOf("real" to "Today's $", "nominal" to "With COLAs", "aftertax" to "After tax", "discounted" to "Discounted").forEach { (id, name) -> RetChip(name, mode == id) { mode = id } }
        }
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Discount rate (real, ~TIPS)", Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
            RetChip("−0.25%") { quickSave("Saved. Recomputing…") { it.set("assumptions.ssDiscountRate", Math.round((a.discountRate - 0.0025) * 10000) / 10000.0) } }
            Text(RetFormat.pct(a.discountRate, 2), fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
            RetChip("+0.25%") { quickSave("Saved. Recomputing…") { it.set("assumptions.ssDiscountRate", Math.round((a.discountRate + 0.0025) * 10000) / 10000.0) } }
        }
        SsHint(a.afterTax)
    }
    d.people.filter { it.curves.isNotEmpty() }.forEach { x ->
        fun vals(c: RetSsCum) = when (mode) { "nominal" -> c.nominal; "aftertax" -> c.afterTax; "discounted" -> c.discounted; else -> c.real }
        fun be(b: RetSsBreakeven) = when (mode) { "nominal" -> b.nominal; "aftertax" -> b.afterTax; "discounted" -> b.discounted; else -> b.real }
        SsCard("${x.name}: benefits added up by age") {
            SsDecisionCurves(x.curves[0].ages, x.curves.map { "${it.label} · ${RetFormat.money(it.monthly)}/mo" to vals(it) },
                x.breakevens.mapNotNull { b -> be(b)?.let { it to "${b.early}→${b.late}: ${be1(it)}" } })
            SsTable(listOf("Earlier vs later", "Today's $", "With COLAs", "After tax", "Discounted", "Chance"),
                x.breakevens.map { b -> listOf("${b.early} vs ${b.late}", be1(b.real), be1(b.nominal), be1(b.afterTax), be1(b.discounted), RetFormat.pct(b.chancePastReal)) })
            SsHint("Where a later claim's line crosses an earlier one, waiting has paid off. Chance = living past the today's-dollars break-even, on the life table with health.")
        }
    }
}

@Composable
private fun SsLongevityTab(d: RetSsDecision) {
    d.people.filter { it.longevity.isNotEmpty() }.forEach { x ->
        SsCard("${x.name}: worth by how long you live") {
            x.waitWinsPast?.let { w ->
                Text("If ${if (x.name == "You") "you live" else x.name + " lives"} past ${be1(w)}, waiting until ${fa(x.recommendation.age)} wins — a ${RetFormat.pct(x.chanceLivePastWaitWins)} chance on the life table.",
                    fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = SideCarColors.Ok)
            }
            SsTable(listOf("Claim at") + x.deathAges.map { "Dies at $it" } + "Weighted",
                x.longevity.map { l -> listOf((if (l.best) "★ " else "") + l.label) + l.valueAtDeath.map { RetFormat.short(it) } + RetFormat.short(l.expected) }) { x.longevity[it].best }
            SsHint("Lifetime benefits in today's dollars, discounted at ${RetFormat.pct(d.assumptions.discountRate, 1)} real. ${d.assumptions.mortality}")
            x.breakevenRealYield?.takeIf { it > d.assumptions.discountRate }?.let { Text("Delaying stops paying only if real (TIPS) yields rise above ${RetFormat.pct(it, 1)}.", fontSize = 14.sp) }
            x.claimAndInvest?.let { ci ->
                Text("Claim early and invest the checks at ${RetFormat.pct(ci.`return`, 1)} real: delaying to 70 still catches up by ${be1(ci.catchUpAge62To70)}" +
                    (ci.catchUpEarlyToRecommended?.let { "; to ${fa(x.recommendation.age)} by ${be1(it)}." } ?: ".") + " " + ci.note, fontSize = 14.sp)
            }
        }
    }
}

@Composable
private fun SsImpactTab(d: RetSsDecision, married: Boolean) {
    val revealed = LocalRetReveal.current
    SsCard("Each claiming choice through the whole plan") {
        SsHint(d.planNote)
        SsTable(listOf(if (married) "You / spouse" else "Claim at", "Success", "vs plan", "Lifetime tax", "IRMAA yrs", "Bridge", "Conv. room", "2000 start", "Life-table", "Median left"),
            d.planGrid.map { o -> listOf((if (o.recommended) "★ " else "") + o.label + (if (o.planned) " (plan)" else ""), RetFormat.pct(o.success), RetFormat.pts(o.successDelta),
                RetFormat.short(o.lifetimeTax), o.irmaaYears.toString(), if (o.bridgeYears > 0) "${o.bridgeYears}y · ${RetFormat.pct(o.bridgePct)}" else "none",
                if (o.bridgeRoom > 0) RetFormat.short(o.bridgeRoom) else "", if (o.survives2000) "lasts" else "out at ${o.ruinAge2000 ?: ""}",
                RetFormat.short(o.expectedBenefits), if (revealed) RetFormat.short(o.medianEndWealth) else RetFormat.MASKED) }) { d.planGrid[it].recommended }
        SsHint("Bridge: years of withdrawals between retiring and the last claim, as a share of the portfolio at retirement. Conversion room: space to the top of each bridge year's bracket. 2000 start: retiring into 2000-2009 returns.")
    }
}

@Composable
private fun SsCoupleTab(d: RetSsDecision) {
    val c = d.couple ?: return
    val hi = d.people.firstOrNull { it.index == c.higherEarner }?.name ?: "The higher earner"
    SsCard("Spouse and survivor") {
        c.notes.forEach { SsBullet(it) }
        Text("The widow(er)'s check if $hi dies at 80", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
        SsTable(listOf("$hi claims at", "$hi's check", "Survivor's"), c.survivor.map { listOf((if (it.recommended) "★ " else "") + it.label, RetFormat.money(it.higherMonthly), RetFormat.money(it.widowMonthly)) }) { c.survivor[it].recommended }
        c.spousal?.let { Text(it.note, fontSize = 14.sp) }
        SsHint("Survivor benefit: 100% of the deceased's benefit with delayed credits, reduced if taken before the survivor's own survivor full retirement age; at least 82.5% of their full benefit if they claimed early.")
        if (c.combos.isNotEmpty()) {
            Text("Best pairs for the couple (life-table weighted, survivor included)", fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            SsTable(listOf("You / spouse", "Weighted"), c.combos.sortedByDescending { it.expected }.take(6).map { listOf("${fa(it.primaryAge)} / ${fa(it.spouseAge)}", RetFormat.short(it.expected)) })
        }
    }
}

@Composable
private fun SsRulesTab(d: RetSsDecision) {
    d.people.forEach { x ->
        val et = x.earningsTest ?: return@forEach
        SsCard("${x.name}: the earnings test") {
            Text(et.note, fontSize = 14.sp)
            SsTable(listOf("Claim at", "Withheld/yr", "Months", "Share", "After recompute"),
                et.rows.map { listOf(fa(it.claimAge), RetFormat.money(it.withheldPerYear), it.monthsWithheld.toString(), RetFormat.pct(it.factorBefore, 1), "${RetFormat.pct(it.factorAfterRecompute, 1)} (${RetFormat.money(it.monthlyAfterRecompute)})") })
        }
    }
    SsCard("Taxes, Medicare and the rules") {
        d.notes.forEach { SsBullet(it) }
        val a = d.assumptions
        SsHint("Assumptions: inflation ${RetFormat.pct(a.inflation, 1)}, discount rate ${RetFormat.pct(a.discountRate, 2)} real, invested checks ${RetFormat.pct(a.investReturn, 1)} real. ${a.afterTax} ${a.mortality}")
    }
}
