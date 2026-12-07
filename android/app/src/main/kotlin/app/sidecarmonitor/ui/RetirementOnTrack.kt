package app.sidecarmonitor.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.RetCaveat
import app.sidecarmonitor.data.RetFormat
import app.sidecarmonitor.data.RetOnTrack
import app.sidecarmonitor.data.RetScenario
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonObject

// "Get on track" on the phone's Overview, right under the success gauge (engine: OnTrack.cs, computed with the plan on the
// kiosk): the target (70 / 80 / 90% or your own level), what success means, the estimates to confirm first, why it's X%,
// the recommended balanced plan and each lever alone. Try it = a live what-if; Make it my plan = an inline confirm, then
// POST /api/retirement/adopt through the outbox (onAdopt in RetirementPanel).

/** [onAdopt] (changes or null, target or null, what to say when sent); [onOpen] opens a profile section for an estimate. */
@Composable
internal fun OnTrackCard(
    o: RetOnTrack, vm: AppViewModel,
    onAdopt: (JsonObject?, Double?, String) -> Unit,
    onOpen: (String, String?, String) -> Unit,
) {
    val scope = rememberCoroutineScope()
    val tried = remember { mutableStateMapOf<String, RetScenario>() }
    val tryErrors = remember { mutableStateMapOf<String, String>() }
    val trying = remember { mutableStateMapOf<String, Boolean>() }
    var confirm by rememberSaveable { mutableStateOf<String?>(null) }
    var help by rememberSaveable { mutableStateOf(false) }
    var own by rememberSaveable { mutableStateOf(false) }

    fun tryIt(id: String, changes: JsonObject) {
        val k = vm.kiosk ?: run { tryErrors[id] = "Not paired"; return }
        scope.launch {
            trying[id] = true
            tryErrors.remove(id)
            val (r, e) = k.retirementWhatIf(changes)
            trying.remove(id)
            if (r != null) tried[id] = r else tryErrors[id] = e ?: "Couldn't run that"
        }
    }

    @Composable
    fun Actions(id: String, changes: JsonObject, canAdopt: Boolean, adoptText: String) {
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            RetButton(if (trying[id] == true) "Trying…" else "Try it", SideCarColors.PanelBorder, enabled = trying[id] != true) { tryIt(id, changes) }
            if (canAdopt) RetButton("Make it my plan", SideCarColors.Cobalt) { confirm = id }
        }
        if (confirm == id) {
            Column(Modifier.fillMaxWidth().border(2.dp, SideCarColors.Amber).padding(10.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(adoptText.ifBlank { "Update your plan with this change?" } + " The plan recomputes on the kiosk.", fontSize = 14.sp)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    RetButton("Yes, update my plan", SideCarColors.Cobalt) { confirm = null; tried.clear(); onAdopt(changes, null, "Saved to your plan. Recomputing…") }
                    RetButton("Cancel", SideCarColors.PanelBorder) { confirm = null }
                }
            }
        }
        tryErrors[id]?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Alert) }
        tried[id]?.let { w ->
            Text("Tried on 2,000 futures: success ${RetFormat.pct(w.success)} (${RetFormat.pts(w.successDelta)}) · sustainable ${RetFormat.money(w.sustainableSpending)} (${RetFormat.delta(w.sustainableDelta)}) · lifetime tax ${RetFormat.delta(w.lifetimeTaxDelta)}" +
                (w.ruinAge?.let { " · typical path runs out at $it" } ?: ""), fontSize = 13.sp, color = SideCarColors.Muted)
        }
    }

    val accent = if (o.onTrack) SideCarColors.Ok else SideCarColors.Amber
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).border(2.dp, accent).padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        Text(if (o.onTrack) "On track" else "Get on track", fontSize = 18.sp, fontWeight = FontWeight.SemiBold, color = accent)
        if (!o.available) {
            Text("Worked out with the full plan on the kiosk; it appears after the next recompute.", fontSize = 14.sp, color = SideCarColors.Muted)
            return@Column
        }
        Text(o.headline, fontSize = 16.sp, lineHeight = 22.sp)

        // Target: 70 / 80 / 90 or the confidence you're comfortable with.
        val presets = listOf(0.70, 0.80, 0.90)
        val custom = presets.none { kotlin.math.abs(it - o.target) < 0.005 }
        Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Target", fontSize = 14.sp, color = SideCarColors.Muted)
            presets.forEach { t ->
                RetChip(RetFormat.pct(t), selected = kotlin.math.abs(o.target - t) < 0.005) {
                    if (kotlin.math.abs(o.target - t) >= 0.005) onAdopt(null, t, "Target set to ${RetFormat.pct(t)}. Recomputing…")
                }
            }
            RetChip(if (custom) "My level: ${RetFormat.pct(o.target)}" else "My own level", selected = custom || own) { own = !own }
        }
        if (own) {
            var pick by remember { mutableFloatStateOf((o.target * 100).toFloat()) }
            Text("The success rate I'm comfortable with: ${pick.toInt()}%", fontSize = 14.sp)
            Slider(value = pick, onValueChange = { pick = it }, valueRange = 50f..95f, steps = 44)
            RetButton("Save this target", SideCarColors.Cobalt) { own = false; onAdopt(null, pick.toInt() / 100.0, "Target set to ${pick.toInt()}%. Recomputing…") }
        }
        RetChip(if (help) "Hide: what does success mean?" else "What does success mean?", selected = false) { help = !help }
        if (help) {
            Text(o.whatSuccessMeans, fontSize = 14.sp, lineHeight = 20.sp)
            Text(o.targetNote, fontSize = 13.sp, color = SideCarColors.Muted)
        }

        if (o.onTrack) {
            o.caveat?.let { CaveatBox(it, onOpen) }
            Text(o.note, fontSize = 12.sp, color = SideCarColors.Muted)
            return@Column
        }

        o.caveat?.takeIf { it.confirmFirst }?.let { CaveatBox(it, onOpen) }

        if (o.diagnosis.isNotEmpty()) {
            Column(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.35f)).padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("Why it's ${RetFormat.pct(o.success)}", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                o.diagnosis.forEach { d ->
                    Text(d.title, fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
                    Text(d.detail, fontSize = 13.sp, lineHeight = 18.sp, color = SideCarColors.Muted)
                }
            }
        }

        o.balanced?.let { b ->
            val bc = if (b.reaches) SideCarColors.Ok else SideCarColors.Amber
            Column(Modifier.fillMaxWidth().border(2.dp, bc).padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(if (b.reaches) "Recommended path" else "The gentler levers combined", Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = bc)
                    Text("${RetFormat.pct(b.success)} (${RetFormat.pts(b.success - o.success)})", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = RetColors.success(b.success))
                }
                b.steps.forEach { Row { Text("•  ", fontSize = 14.sp, color = SideCarColors.Muted); Text(it, fontSize = 14.sp, lineHeight = 20.sp) } }
                val end = if (LocalRetReveal.current) RetFormat.money(b.medianEndWealth) else RetFormat.MASKED
                Text("Median left at the end $end · lifetime tax ${RetFormat.money(b.lifetimeTax)} (${RetFormat.delta(b.lifetimeTaxDelta)} vs now)" +
                    (if (b.reaches) "" else " · short of ${RetFormat.pct(o.target)}"), fontSize = 13.sp, color = SideCarColors.Muted)
                Text("The smallest combination of small changes that gets there, each step weighed by how hard it is.", fontSize = 12.sp, color = SideCarColors.Muted)
                Actions("balanced", b.changes, true, b.adoptText)
            }
        }

        o.caveat?.takeIf { !it.confirmFirst }?.let { CaveatBox(it, onOpen) }

        Text("Or one lever on its own", fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
        o.levers.forEach { l ->
            Column(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.25f)).padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Row(verticalAlignment = Alignment.Top) {
                    Column(Modifier.weight(1f)) {
                        Text(l.title, fontSize = 12.sp, color = SideCarColors.Muted)
                        Text(l.summary, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, lineHeight = 20.sp)
                    }
                    Column(horizontalAlignment = Alignment.End) {
                        Text(RetFormat.pct(l.success), fontSize = 18.sp, fontWeight = FontWeight.SemiBold, color = RetColors.success(l.success))
                        Text(RetFormat.pts(l.successDelta), fontSize = 12.sp, color = SideCarColors.Muted)
                    }
                }
                if (l.notEnough) Text("Not enough on its own", Modifier.background(SideCarColors.Alert).padding(horizontal = 8.dp, vertical = 3.dp), fontSize = 12.sp, color = Color.White, fontWeight = FontWeight.SemiBold)
                if (l.detail.isNotBlank()) Text(l.detail, fontSize = 13.sp, lineHeight = 18.sp, color = SideCarColors.Muted)
                if (l.options.size > 1) Text(l.options.joinToString(" · ") { "${it.label} ${RetFormat.pct(it.success)}" + if (it.chosen) " ✓" else "" }, fontSize = 12.sp, color = SideCarColors.Muted)
                if (l.changes.isNotEmpty()) Actions(l.id, l.changes, l.canAdopt, l.adoptText)
            }
        }
        Text(o.note, fontSize = 12.sp, color = SideCarColors.Muted)
    }
}

@Composable
private fun CaveatBox(c: RetCaveat, onOpen: (String, String?, String) -> Unit) {
    Column(Modifier.fillMaxWidth().border(2.dp, SideCarColors.Amber).padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(if (c.confirmFirst) "Confirm these first" else "Estimates in this answer", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = SideCarColors.Amber)
        Text(c.text, fontSize = 14.sp, lineHeight = 20.sp)
        c.items.forEach { x ->
            RetButton("Confirm ${x.label} (${RetFormat.pct(x.low)}–${RetFormat.pct(x.high)})", SideCarColors.Cobalt) { onOpen(x.section, x.id, "Confirm ${x.label}") }
        }
    }
}
