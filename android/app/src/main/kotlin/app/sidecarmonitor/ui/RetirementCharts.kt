package app.sidecarmonitor.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextMeasurer
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.drawText
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.data.RetBucket
import app.sidecarmonitor.data.RetBucketPlan
import app.sidecarmonitor.data.RetFan
import app.sidecarmonitor.data.RetFormat
import app.sidecarmonitor.data.RetGlide
import app.sidecarmonitor.data.RetRmd
import app.sidecarmonitor.data.RetRuinBin
import app.sidecarmonitor.data.RetSs
import app.sidecarmonitor.data.RetSsCurve
import app.sidecarmonitor.data.RetSsOption
import app.sidecarmonitor.data.RetYear
import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow

// Canvas charts for the retirement planner. Every chart takes a tap (a bar, a year, a cell) and the screen shows the
// detail in a small card under it. Wealth charts (the fan, balances) draw their shape but mask the dollar axis labels
// until revealed; income, spending, tax and benefit axes always show.

/** Series colors, picked to stay apart on the near-black background (and for common color-vision differences). */
internal object RetColors {
    val Work = Color(0xFF4C8DFF)
    val Ss = Color(0xFF00C2B8)
    val Pension = Color(0xFFA98BDB)
    val Rmd = Color(0xFFE0A030)
    val Taxable = Color(0xFF7CC8F2)
    val Pretax = Color(0xFFE5826A)
    val Roth = Color(0xFF3DD68C)
    val Other = Color(0xFF9AA5B1)
    val Conversion = Color(0xFFE85D9E)
    val Spend = Color(0xFFF2F2F2)
    val Tax = Color(0xFFFF5A5F)
    val Grid = Color(0xFF232A31)
    val Fan = Color(0xFF4C8DFF)
    val Good = Color(0xFF3DD68C)
    val Bad = Color(0xFFFF5A5F)
    val Hsa = Color(0xFFB5E36A)
    val Cash = Color(0xFF9AA5B1)
    val Us = Color(0xFF4C8DFF)
    val Intl = Color(0xFF00C2B8)
    val Bonds = Color(0xFFE0A030)

    fun bucket(type: String): Color = when (type) {
        "pretax" -> Pretax; "roth" -> Roth; "taxable" -> Taxable; "hsa" -> Hsa; else -> Cash
    }

    /** Success colors: ≥ 85% good, ≥ 70% borderline, else at risk. */
    fun success(v: Double): Color = when { v >= 0.85 -> SideCarColors.Ok; v >= 0.70 -> SideCarColors.Amber; else -> SideCarColors.Alert }
}

/** One stacked series of the income chart. */
internal class RetSeries(val label: String, val color: Color, val value: (RetYear) -> Double)

internal val retIncomeSeries = listOf(
    RetSeries("Wages + business", RetColors.Work) { it.work },
    RetSeries("Social Security", RetColors.Ss) { it.ss },
    RetSeries("Pensions", RetColors.Pension) { it.pensions },
    RetSeries("RMDs", RetColors.Rmd) { it.rmd },
    RetSeries("Taxable", RetColors.Taxable) { it.wdTaxable },
    RetSeries("Pre-tax", RetColors.Pretax) { it.wdPretax },
    RetSeries("Roth", RetColors.Roth) { it.wdRoth },
    RetSeries("Cash + HSA", RetColors.Other) { it.wdCash + it.wdHsa },
    RetSeries("Roth conversion", RetColors.Conversion) { it.conversion },
)

/** A round number at or above [v] (1, 2, 2.5, 5 × 10^n). */
internal fun retNiceCeil(v: Double): Double {
    if (v <= 0 || !v.isFinite()) return 1.0
    val e = floor(log10(v))
    val f = v / 10.0.pow(e)
    val n = when { f <= 1 -> 1.0; f <= 2 -> 2.0; f <= 2.5 -> 2.5; f <= 5 -> 5.0; else -> 10.0 }
    return n * 10.0.pow(e)
}

private val AxisLeft = 46.dp
private val AxisBottom = 20.dp
private val AxisTop = 8.dp

/** Draws [s] at (x, y): [align] -1 starts at x, 0 centers on x, 1 ends at x; vertically centered on y. */
private fun DrawScope.label(tm: TextMeasurer, s: String, x: Float, y: Float, color: Color = SideCarColors.Muted, align: Int = 0, sizeSp: Int = 10, bold: Boolean = false) {
    val r = tm.measure(s, TextStyle(color = color, fontSize = sizeSp.sp, fontWeight = if (bold) FontWeight.SemiBold else null))
    val dx = when (align) { -1 -> 0f; 0 -> -r.size.width / 2f; else -> -r.size.width.toFloat() }
    drawText(r, topLeft = Offset(x + dx, y - r.size.height / 2f))
}

/** Y axis grid lines and labels (0, ¼, ½, ¾, max); [masked] draws "•••" instead of amounts. */
private fun DrawScope.yAxis(tm: TextMeasurer, max: Double, top: Float, bottom: Float, left: Float, masked: Boolean, fmt: (Double) -> String = RetFormat::short) {
    for (i in 0..4) {
        val v = max * i / 4
        val y = bottom - (bottom - top) * i / 4
        drawLine(RetColors.Grid, Offset(left, y), Offset(size.width, y), 1f)
        label(tm, if (masked && i > 0) "•••" else fmt(v), left - 6.dp.toPx(), y, align = 1)
    }
}

/** X labels: the primary's age every [every] entries. */
private fun DrawScope.xAges(tm: TextMeasurer, ages: List<Int>, left: Float, step: Float, bottom: Float, every: Int = 5) {
    ages.forEachIndexed { i, a -> if (a % every == 0 || i == 0) label(tm, a.toString(), left + step * (i + 0.5f), bottom + 10.dp.toPx()) }
}

/** Maps a tap's x to an index in [n] equal columns right of the axis. */
private fun Modifier.tapColumn(n: Int, onSelect: (Int) -> Unit) = pointerInput(n) {
    detectTapGestures { o ->
        val left = AxisLeft.toPx()
        if (n > 0 && o.x >= left) onSelect(((o.x - left) / (size.width - left) * n).toInt().coerceIn(0, n - 1))
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun RetLegend(items: List<Pair<String, Color>>, lines: List<Pair<String, Color>> = emptyList()) {
    FlowRow(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        items.forEach { (name, c) ->
            Row(verticalAlignment = Alignment.CenterVertically) {
                Canvas(Modifier.size(12.dp)) { drawRect(c) }
                Text(" $name", fontSize = 12.sp, color = SideCarColors.Muted)
            }
        }
        lines.forEach { (name, c) ->
            Row(verticalAlignment = Alignment.CenterVertically) {
                Canvas(Modifier.size(width = 16.dp, height = 12.dp)) { drawLine(c, Offset(0f, size.height / 2), Offset(size.width, size.height / 2), 2.5.dp.toPx()) }
                Text(" $name", fontSize = 12.sp, color = SideCarColors.Muted)
            }
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Success gauge

/** A 270° arc: the success value, the confidence band (low..high) as an outer ring, ticks at 70% and 85%. */
@Composable
internal fun SuccessGauge(success: Double, low: Double, high: Double, modifier: Modifier = Modifier) {
    val color = RetColors.success(success)
    Box(modifier.size(168.dp).semantics { contentDescription = "Success ${RetFormat.pct(success)}, range ${RetFormat.pct(low)} to ${RetFormat.pct(high)}" },
        contentAlignment = Alignment.Center) {
        Canvas(Modifier.size(168.dp)) {
            val stroke = 16.dp.toPx()
            val inset = 14.dp.toPx() + stroke / 2
            val arcSize = Size(size.width - inset * 2, size.height - inset * 2)
            val tl = Offset(inset, inset)
            drawArc(RetColors.Grid, 135f, 270f, false, tl, arcSize, style = Stroke(stroke, cap = StrokeCap.Round))
            drawArc(color, 135f, (270 * success.coerceIn(0.0, 1.0)).toFloat(), false, tl, arcSize, style = Stroke(stroke, cap = StrokeCap.Round))
            // Confidence band on an outer ring.
            val ring = 5.dp.toPx()
            val o = inset - stroke / 2 - 6.dp.toPx()
            val oSize = Size(size.width - o * 2, size.height - o * 2)
            val lo = low.coerceIn(0.0, 1.0); val hi = max(lo, high.coerceIn(0.0, 1.0))
            drawArc(Color.White.copy(alpha = 0.55f), (135 + 270 * lo).toFloat(), max(2.0, 270 * (hi - lo)).toFloat(), false, Offset(o, o), oSize, style = Stroke(ring, cap = StrokeCap.Round))
            // Threshold ticks.
            val c = Offset(size.width / 2, size.height / 2)
            for (t in listOf(0.70, 0.85)) {
                val a = Math.toRadians(135 + 270 * t)
                val r1 = arcSize.width / 2 - stroke / 2 - 2.dp.toPx(); val r2 = arcSize.width / 2 + stroke / 2 + 2.dp.toPx()
                drawLine(SideCarColors.Background, Offset(c.x + (r1 * kotlin.math.cos(a)).toFloat(), c.y + (r1 * kotlin.math.sin(a)).toFloat()),
                    Offset(c.x + (r2 * kotlin.math.cos(a)).toFloat(), c.y + (r2 * kotlin.math.sin(a)).toFloat()), 2.dp.toPx())
            }
        }
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(RetFormat.pct(success), fontSize = 38.sp, fontWeight = FontWeight.SemiBold, color = color)
            Text("success", fontSize = 13.sp, color = SideCarColors.Muted)
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Income vs spending

/** Stacked income sources per year with the spending line (everything but tax) and the tax line. */
@Composable
internal fun IncomeChart(years: List<RetYear>, retireYear: Int, selected: Int?, onSelect: (Int) -> Unit, modifier: Modifier = Modifier) {
    val tm = rememberTextMeasurer()
    Column(modifier) {
        Canvas(Modifier.fillMaxWidth().height(240.dp).tapColumn(years.size, onSelect)
            .semantics { contentDescription = "Income by source and spending per year; tap a year for its numbers" }) {
            if (years.isEmpty()) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val maxV = retNiceCeil(years.maxOf { y -> max(retIncomeSeries.sumOf { it.value(y) }, max(y.outflow, y.tax)) })
            yAxis(tm, maxV, top, bottom, left, masked = false)
            val step = (size.width - left) / years.size
            val gap = min(step * 0.2f, 3.dp.toPx())
            fun yOf(v: Double) = (bottom - (bottom - top) * (v / maxV)).toFloat()
            years.forEachIndexed { i, y ->
                val x = left + step * i
                if (i == selected) drawRect(Color.White.copy(alpha = 0.10f), Offset(x, top), Size(step, bottom - top))
                var acc = 0.0
                for (s in retIncomeSeries) {
                    val v = s.value(y); if (v <= 0) continue
                    val y0 = yOf(acc); val y1 = yOf(acc + v)
                    drawRect(if (s.label == "Roth conversion") s.color.copy(alpha = 0.55f) else s.color, Offset(x + gap / 2, y1), Size(step - gap, y0 - y1))
                    acc += v
                }
                if (y.shortfall > 0) drawCircle(SideCarColors.Alert, 3.dp.toPx(), Offset(x + step / 2, bottom - 3.dp.toPx()))
            }
            // Retirement marker.
            val ri = years.indexOfFirst { it.year == retireYear }
            if (ri > 0) {
                val rx = left + step * ri
                drawLine(Color.White.copy(alpha = 0.5f), Offset(rx, top), Offset(rx, bottom), 1.dp.toPx(), pathEffect = PathEffect.dashPathEffect(floatArrayOf(6f, 6f)))
                label(tm, "Retire", rx + 4.dp.toPx(), top + 6.dp.toPx(), Color.White, align = -1)
            }
            fun line(values: List<Double>, c: Color, dashed: Boolean) {
                val p = Path()
                values.forEachIndexed { i, v -> val px = left + step * (i + 0.5f); if (i == 0) p.moveTo(px, yOf(v)) else p.lineTo(px, yOf(v)) }
                drawPath(p, c, style = Stroke(2.5.dp.toPx(), join = StrokeJoin.Round, pathEffect = if (dashed) PathEffect.dashPathEffect(floatArrayOf(10f, 6f)) else null))
            }
            line(years.map { it.outflow }, RetColors.Spend, false)
            line(years.map { it.tax }, RetColors.Tax, true)
            xAges(tm, years.map { it.ages.firstOrNull() ?: 0 }, left, step, bottom)
        }
        RetLegend(retIncomeSeries.map { it.label to it.color }, listOf("Spending" to RetColors.Spend, "Tax" to RetColors.Tax))
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Wealth fan

/**
 * Investable assets in today's dollars: 10-90th and 25-75th percentile bands and the median. Dollar labels are masked
 * unless [revealed]. [overlay] (a what-if's median) is drawn dashed amber.
 */
@Composable
internal fun FanChart(fan: RetFan, revealed: Boolean, selected: Int?, onSelect: (Int) -> Unit, modifier: Modifier = Modifier, overlay: List<Double>? = null) {
    val tm = rememberTextMeasurer()
    val n = fan.years.size
    Column(modifier) {
        Canvas(Modifier.fillMaxWidth().height(220.dp).tapColumn(n, onSelect)
            .semantics { contentDescription = "Projected investable wealth, 10th to 90th percentile; tap a year" }) {
            if (n < 2 || fan.p50.size < n) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val maxV = retNiceCeil(max((fan.p90.takeIf { it.size >= n } ?: fan.p50).max(), overlay?.maxOrNull() ?: 0.0))
            yAxis(tm, maxV, top, bottom, left, masked = !revealed)
            val step = (size.width - left) / n
            fun px(i: Int) = left + step * (i + 0.5f)
            fun py(v: Double) = (bottom - (bottom - top) * (v.coerceAtLeast(0.0) / maxV)).toFloat()
            fun band(lo: List<Double>, hi: List<Double>, alpha: Float) {
                if (lo.size < n || hi.size < n) return
                val p = Path()
                for (i in 0 until n) if (i == 0) p.moveTo(px(i), py(hi[i])) else p.lineTo(px(i), py(hi[i]))
                for (i in n - 1 downTo 0) p.lineTo(px(i), py(lo[i]))
                p.close()
                drawPath(p, RetColors.Fan.copy(alpha = alpha))
            }
            band(fan.p10, fan.p90, 0.22f)
            band(fan.p25, fan.p75, 0.38f)
            val m = Path(); for (i in 0 until n) if (i == 0) m.moveTo(px(i), py(fan.p50[i])) else m.lineTo(px(i), py(fan.p50[i]))
            drawPath(m, Color.White, style = Stroke(2.5.dp.toPx(), join = StrokeJoin.Round))
            if (overlay != null && overlay.size >= 2) {
                val o = Path(); val k = min(n, overlay.size)
                for (i in 0 until k) if (i == 0) o.moveTo(px(i), py(overlay[i])) else o.lineTo(px(i), py(overlay[i]))
                drawPath(o, SideCarColors.Amber, style = Stroke(2.5.dp.toPx(), join = StrokeJoin.Round, pathEffect = PathEffect.dashPathEffect(floatArrayOf(12f, 8f))))
            }
            if (selected != null && selected in 0 until n) drawLine(Color.White.copy(alpha = 0.6f), Offset(px(selected), top), Offset(px(selected), bottom), 1.dp.toPx())
            xAges(tm, fan.ages, left, step, bottom)
        }
        RetLegend(listOf("10–90th percentile" to RetColors.Fan.copy(alpha = 0.35f), "25–75th" to RetColors.Fan.copy(alpha = 0.6f)),
            listOfNotNull("Median" to Color.White, if (overlay != null) "What-if median" to SideCarColors.Amber else null))
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Tax buckets

/** One 100% bar split by account type, then a row per type: percentage always, dollars masked unless [revealed]. */
@Composable
internal fun TaxBucketBars(buckets: List<RetBucket>, revealed: Boolean) {
    val shown = buckets.filter { it.pct > 0 || it.value > 0 }
    Canvas(Modifier.fillMaxWidth().height(22.dp).semantics { contentDescription = shown.joinToString { "${it.label} ${it.pct}%" } }) {
        val total = shown.sumOf { it.pct }.takeIf { it > 0 } ?: return@Canvas
        var x = 0f
        shown.forEach { b ->
            val w = (size.width * b.pct / total).toFloat()
            drawRect(RetColors.bucket(b.type), Offset(x, 0f), Size(max(0f, w - 2f), size.height))
            x += w
        }
    }
    shown.forEach { b ->
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Canvas(Modifier.size(12.dp)) { drawRect(RetColors.bucket(b.type)) }
            Text("  ${b.label}", Modifier.weight(1f), fontSize = 14.sp)
            Text(String.format(java.util.Locale.US, "%.1f%%", b.pct), fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            Text(if (revealed) RetFormat.money(b.value) else RetFormat.MASKED, Modifier.padding(start = 12.dp), fontSize = 14.sp, color = SideCarColors.Muted)
        }
    }
}

/** A horizontal stacked bar of US / international / bonds / cash percentages. */
@Composable
internal fun RetMixBar(us: Double, intl: Double, bonds: Double, cash: Double, modifier: Modifier = Modifier) {
    Canvas(modifier.fillMaxWidth().height(16.dp)) {
        val parts = listOf(us to RetColors.Us, intl to RetColors.Intl, bonds to RetColors.Bonds, cash to RetColors.Cash)
        val total = parts.sumOf { it.first }.takeIf { it > 0 } ?: return@Canvas
        var x = 0f
        parts.forEach { (v, c) -> val w = (size.width * v / total).toFloat(); drawRect(c, Offset(x, 0f), Size(max(0f, w - 1f), size.height)); x += w }
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Social Security

/** Primary claiming age (rows) × spouse claiming age (columns), colored by after-tax legacy vs your current choice. */
@Composable
internal fun SsHeatmap(ss: RetSs, selected: RetSsOption?, onSelect: (RetSsOption) -> Unit, modifier: Modifier = Modifier) {
    val tm = rememberTextMeasurer()
    val rows = ss.grid.map { it.primaryAge }.distinct().sorted()
    val cols = ss.grid.map { it.spouseAge }.distinct().sorted()
    val maxAbs = ss.grid.maxOfOrNull { abs(it.legacyDelta) }?.takeIf { it > 0 } ?: 1.0
    val cellLeft = 34.dp; val cellTop = 20.dp
    Canvas(modifier.fillMaxWidth().height((20 + 34 * rows.size).dp)
        .semantics { contentDescription = "Social Security claiming ages compared; tap a cell" }
        .pointerInput(ss.grid.size) {
            detectTapGestures { o ->
                val cw = (size.width - cellLeft.toPx()) / cols.size; val ch = 34.dp.toPx()
                val c = ((o.x - cellLeft.toPx()) / cw).toInt(); val r = ((o.y - cellTop.toPx()) / ch).toInt()
                if (c in cols.indices && r in rows.indices) ss.grid.firstOrNull { it.primaryAge == rows[r] && it.spouseAge == cols[c] }?.let(onSelect)
            }
        }) {
        if (rows.isEmpty() || cols.isEmpty()) return@Canvas
        val l = cellLeft.toPx(); val t = cellTop.toPx()
        val cw = (size.width - l) / cols.size; val ch = 34.dp.toPx()
        cols.forEachIndexed { c, a -> label(tm, RetFormat.age(a), l + cw * (c + 0.5f), t / 2) }
        rows.forEachIndexed { r, a -> label(tm, RetFormat.age(a), l - 6.dp.toPx(), t + ch * (r + 0.5f), align = 1) }
        for (o in ss.grid) {
            val r = rows.indexOf(o.primaryAge); val c = cols.indexOf(o.spouseAge)
            val f = (abs(o.legacyDelta) / maxAbs).toFloat().coerceIn(0f, 1f)
            val base = if (o.legacyDelta >= 0) RetColors.Good else RetColors.Bad
            val tl = Offset(l + cw * c + 1, t + ch * r + 1)
            drawRect(base.copy(alpha = 0.12f + 0.75f * f), tl, Size(cw - 2, ch - 2))
            val isCurrent = o.primaryAge == ss.currentPrimary && o.spouseAge == ss.currentSpouse
            val isBest = o.primaryAge == ss.bestPrimary && o.spouseAge == ss.bestSpouse
            if (isCurrent) drawRect(Color.White, tl, Size(cw - 2, ch - 2), style = Stroke(2.dp.toPx()))
            if (o == selected) drawRect(SideCarColors.Amber, tl, Size(cw - 2, ch - 2), style = Stroke(3.dp.toPx()))
            val k = o.legacyDelta / 1000
            val txt = if (isBest) "★" else if (abs(k) < 0.5) "0" else (if (k > 0) "+" else "−") + String.format(java.util.Locale.US, "%.0f", abs(k))
            if (cw > 22.dp.toPx()) label(tm, txt, tl.x + (cw - 2) / 2, tl.y + (ch - 2) / 2, Color.White, sizeSp = if (cw > 34.dp.toPx()) 11 else 9, bold = isBest)
        }
    }
}

/** Cumulative benefits by age for claiming at 62 / FRA / 70, with the break-even ages marked. Returns nothing: the screen lists them. */
@Composable
internal fun SsCurves(curves: List<RetSsCurve>, modifier: Modifier = Modifier) {
    val tm = rememberTextMeasurer()
    val colors = listOf(RetColors.Pretax, RetColors.Ss, RetColors.Work, RetColors.Pension)
    val n = curves.minOfOrNull { min(it.ages.size, it.cumulative.size) } ?: 0
    Column(modifier) {
        Canvas(Modifier.fillMaxWidth().height(200.dp).semantics { contentDescription = "Cumulative Social Security benefits by claiming age" }) {
            if (n < 2) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val maxV = retNiceCeil(curves.maxOf { c -> c.cumulative.take(n).maxOrNull() ?: 0.0 })
            yAxis(tm, maxV, top, bottom, left, masked = false)
            val step = (size.width - left) / n
            fun px(i: Int) = left + step * (i + 0.5f)
            fun py(v: Double) = (bottom - (bottom - top) * (v / maxV)).toFloat()
            curves.forEachIndexed { ci, c ->
                val p = Path()
                for (i in 0 until n) if (i == 0) p.moveTo(px(i), py(c.cumulative[i])) else p.lineTo(px(i), py(c.cumulative[i]))
                drawPath(p, colors[ci % colors.size], style = Stroke(2.5.dp.toPx(), join = StrokeJoin.Round))
            }
            for (be in retSsBreakEvens(curves)) {
                val i = curves[0].ages.indexOf(be.age).takeIf { it in 0 until n } ?: continue
                drawCircle(Color.White, 4.dp.toPx(), Offset(px(i), py(be.value)))
            }
            xAges(tm, curves[0].ages.take(n), left, step, bottom)
        }
        RetLegend(curves.mapIndexed { i, c -> "${c.label} · ${RetFormat.money(c.monthly)}/mo" to colors[i % colors.size] })
    }
}

/**
 * The claiming decision's cumulative curves (one per claiming age, in the chosen way of counting) with dashed crossover
 * markers at the break-even ages ([markers]: age to label).
 */
@Composable
internal fun SsDecisionCurves(ages: List<Int>, series: List<Pair<String, List<Double>>>, markers: List<Pair<Double, String>>, modifier: Modifier = Modifier) {
    val tm = rememberTextMeasurer()
    val colors = listOf(RetColors.Tax, RetColors.Rmd, RetColors.Roth, RetColors.Work, RetColors.Pension)
    val n = (series.minOfOrNull { it.second.size } ?: 0).coerceAtMost(ages.size)
    Column(modifier) {
        Canvas(Modifier.fillMaxWidth().height(220.dp).semantics { contentDescription = "Cumulative Social Security benefits by claiming age with break-even ages" }) {
            if (n < 2) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val maxV = retNiceCeil(series.maxOf { c -> c.second.take(n).maxOrNull() ?: 0.0 })
            yAxis(tm, maxV, top, bottom, left, masked = false)
            val step = (size.width - left) / n
            fun px(i: Float) = left + step * (i + 0.5f)
            fun py(v: Double) = (bottom - (bottom - top) * (v / maxV)).toFloat()
            series.forEachIndexed { ci, c ->
                val p = Path()
                for (i in 0 until n) if (i == 0) p.moveTo(px(0f), py(c.second[0])) else p.lineTo(px(i.toFloat()), py(c.second[i]))
                drawPath(p, colors[ci % colors.size], style = Stroke(2.5.dp.toPx(), join = StrokeJoin.Round))
            }
            markers.forEachIndexed { mi, m ->
                // Values are at the end of each age year: an exact age sits one step before its own index.
                val x = px((m.first - ages[0] - 1).toFloat())
                if (x < left || x > size.width) return@forEachIndexed
                drawLine(Color.White.copy(alpha = 0.7f), Offset(x, top), Offset(x, bottom), 1.5.dp.toPx(), pathEffect = PathEffect.dashPathEffect(floatArrayOf(8f, 8f)))
                drawText(tm, m.second, Offset(x + 4.dp.toPx(), top + (mi % 3) * 14.dp.toPx()), TextStyle(color = Color.White, fontSize = 10.sp, fontWeight = FontWeight.SemiBold))
            }
            xAges(tm, ages.take(n), left, step, bottom)
        }
        RetLegend(series.mapIndexed { i, c -> c.first to colors[i % colors.size] })
    }
}

internal class RetBreakEven(val later: String, val earlier: String, val age: Int, val value: Double)

/** Where each later claim's cumulative benefits catch up with an earlier one. */
internal fun retSsBreakEvens(curves: List<RetSsCurve>): List<RetBreakEven> {
    val out = mutableListOf<RetBreakEven>()
    val sorted = curves.sortedBy { it.claimAge }
    for (i in sorted.indices) for (j in i + 1 until sorted.size) {
        val a = sorted[i]; val b = sorted[j]
        val n = minOf(a.cumulative.size, b.cumulative.size, a.ages.size)
        val k = (0 until n).firstOrNull { b.cumulative[it] > 0 && b.cumulative[it] >= a.cumulative[it] } ?: continue
        out += RetBreakEven(b.label, a.label, a.ages[k], b.cumulative[k])
    }
    return out
}

// ---------------------------------------------------------------------------------------------------------------
// Bars: RMDs, ruin ages, cash ladder

/** Required minimum distributions per year (QCD part in teal). */
@Composable
internal fun RmdBars(rmds: List<RetRmd>, selected: Int?, onSelect: (Int) -> Unit) {
    val tm = rememberTextMeasurer()
    Column {
        Canvas(Modifier.fillMaxWidth().height(180.dp).tapColumn(rmds.size, onSelect).semantics { contentDescription = "Required minimum distributions by year; tap a bar" }) {
            if (rmds.isEmpty()) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val maxV = retNiceCeil(rmds.maxOf { it.amount })
            yAxis(tm, maxV, top, bottom, left, masked = false)
            val step = (size.width - left) / rmds.size; val gap = min(step * 0.25f, 4.dp.toPx())
            fun py(v: Double) = (bottom - (bottom - top) * (v / maxV)).toFloat()
            rmds.forEachIndexed { i, r ->
                val x = left + step * i
                if (i == selected) drawRect(Color.White.copy(alpha = 0.10f), Offset(x, top), Size(step, bottom - top))
                drawRect(RetColors.Rmd, Offset(x + gap / 2, py(r.amount)), Size(step - gap, bottom - py(r.amount)))
                if (r.qcd > 0) drawRect(RetColors.Ss, Offset(x + gap / 2, py(min(r.qcd, r.amount))), Size(step - gap, bottom - py(min(r.qcd, r.amount))))
            }
            xAges(tm, rmds.map { it.age }, left, step, bottom)
        }
        RetLegend(listOf("RMD" to RetColors.Rmd, "Given as QCD" to RetColors.Ss))
    }
}

/** When a failed path first runs short, by the primary's age (share of all paths). */
@Composable
internal fun RuinHistogram(bins: List<RetRuinBin>) {
    val tm = rememberTextMeasurer()
    Canvas(Modifier.fillMaxWidth().height(130.dp).semantics { contentDescription = "Age at first shortfall across simulated futures" }) {
        if (bins.isEmpty()) return@Canvas
        val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
        val maxV = retNiceCeil(bins.maxOf { it.share } * 100) / 100
        yAxis(tm, maxV, top, bottom, left, masked = false) { RetFormat.pct(it, if (maxV < 0.05) 1 else 0) }
        val step = (size.width - left) / bins.size; val gap = min(step * 0.2f, 3.dp.toPx())
        bins.forEachIndexed { i, b ->
            val h = ((bottom - top) * (b.share / maxV)).toFloat()
            drawRect(SideCarColors.Alert.copy(alpha = 0.8f), Offset(left + step * i + gap / 2, bottom - h), Size(step - gap, h))
        }
        xAges(tm, bins.map { it.age }, left, step, bottom)
    }
}

/** The cash bucket / CD ladder: each year's need split into guaranteed income, covered from cash, and the rest. */
@Composable
internal fun LadderTimeline(bucket: RetBucketPlan, selected: Int?, onSelect: (Int) -> Unit) {
    val tm = rememberTextMeasurer()
    val ladder = bucket.ladder
    Column {
        Canvas(Modifier.fillMaxWidth().height(170.dp).tapColumn(ladder.size, onSelect).semantics { contentDescription = "Cash bucket coverage by year; tap a year" }) {
            if (ladder.isEmpty()) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val maxV = retNiceCeil(ladder.maxOf { it.need })
            yAxis(tm, maxV, top, bottom, left, masked = false)
            val step = (size.width - left) / ladder.size; val gap = min(step * 0.25f, 6.dp.toPx())
            fun h(v: Double) = ((bottom - top) * (v / maxV)).toFloat()
            ladder.forEachIndexed { i, y ->
                val x = left + step * i + gap / 2; val w = step - gap
                if (i == selected) drawRect(Color.White.copy(alpha = 0.10f), Offset(left + step * i, top), Size(step, bottom - top))
                drawRect(RetColors.Other, Offset(x, bottom - h(y.need)), Size(w, h(y.need)), style = Stroke(1.5.dp.toPx()))
                var acc = 0f
                val g = h(y.guaranteed); drawRect(RetColors.Ss, Offset(x, bottom - g), Size(w, g)); acc += g
                val c = h(y.covered); drawRect(SideCarColors.Amber, Offset(x, bottom - acc - c), Size(w, c))
                label(tm, y.year.toString(), left + step * (i + 0.5f), bottom + 10.dp.toPx())
            }
        }
        RetLegend(listOf("Guaranteed income" to RetColors.Ss, "From cash / CDs" to SideCarColors.Amber, "From the portfolio" to RetColors.Other))
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Allocation vs glide path

/** Stock share by age: the glide path (dashed) and the plan's projected mix (solid), with today's point. */
@Composable
internal fun GlideChart(glide: List<RetGlide>, plan: List<Pair<Int, Double>>, nowStock: Double) {
    val tm = rememberTextMeasurer()
    Column {
        Canvas(Modifier.fillMaxWidth().height(170.dp).semantics { contentDescription = "Stock share by age: glide path and your plan" }) {
            val ages = (glide.map { it.age } + plan.map { it.first }).distinct().sorted()
            if (ages.size < 2) return@Canvas
            val left = AxisLeft.toPx(); val top = AxisTop.toPx(); val bottom = size.height - AxisBottom.toPx()
            val a0 = ages.first(); val a1 = ages.last()
            fun px(a: Int) = left + (size.width - left) * (a - a0) / max(1, a1 - a0).toFloat()
            fun py(p: Double) = (bottom - (bottom - top) * (p / 100)).toFloat()
            yAxis(tm, 100.0, top, bottom, left, masked = false) { "${it.toInt()}%" }
            if (plan.size >= 2) {
                val p = Path(); plan.forEachIndexed { i, (a, v) -> if (i == 0) p.moveTo(px(a), py(v)) else p.lineTo(px(a), py(v)) }
                drawPath(p, RetColors.Us, style = Stroke(2.5.dp.toPx(), join = StrokeJoin.Round))
            }
            if (glide.size >= 2) {
                val g = Path(); glide.forEachIndexed { i, pt -> if (i == 0) g.moveTo(px(pt.age), py(pt.stockPct)) else g.lineTo(px(pt.age), py(pt.stockPct)) }
                drawPath(g, Color.White, style = Stroke(2.dp.toPx(), pathEffect = PathEffect.dashPathEffect(floatArrayOf(10f, 8f))))
            }
            plan.firstOrNull()?.let { (a, _) -> drawCircle(SideCarColors.Amber, 5.dp.toPx(), Offset(px(a), py(nowStock))) }
            for (a in ages) if (a % 5 == 0) label(tm, a.toString(), px(a), bottom + 10.dp.toPx())
        }
        RetLegend(listOf("Today" to SideCarColors.Amber), listOf("Your plan" to RetColors.Us, "Glide path" to Color.White))
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Small pieces

/** A bar centered on zero: positive to the right in green, negative to the left in red. */
@Composable
internal fun RetDeltaBar(delta: Double, maxAbs: Double, modifier: Modifier = Modifier) {
    Canvas(modifier.height(14.dp)) {
        val mid = size.width / 2
        val w = if (maxAbs <= 0) 0f else (abs(delta) / maxAbs * mid).toFloat().coerceAtMost(mid)
        drawRect(if (delta >= 0) RetColors.Good else RetColors.Bad, Offset(if (delta >= 0) mid else mid - w, 0f), Size(w, size.height))
        drawLine(SideCarColors.Muted, Offset(mid, 0f), Offset(mid, size.height), 1.dp.toPx())
    }
}

/** A 0-1 meter with an optional marker (e.g. the 85% target). */
@Composable
internal fun RetMeter(value: Double, color: Color, modifier: Modifier = Modifier, marker: Double? = null) {
    Canvas(modifier.fillMaxWidth().height(10.dp)) {
        drawRoundRect(RetColors.Grid, cornerRadius = CornerRadius(5.dp.toPx()))
        drawRoundRect(color, size = Size((size.width * value.coerceIn(0.0, 1.0)).toFloat(), size.height), cornerRadius = CornerRadius(5.dp.toPx()))
        marker?.let { m -> val x = (size.width * m.coerceIn(0.0, 1.0)).toFloat(); drawLine(Color.White, Offset(x, -2f), Offset(x, size.height + 2f), 2.dp.toPx()) }
    }
}

/** Horizontal bars comparing a few amounts (e.g. current vs sustainable spending); all always shown. */
@Composable
internal fun RetCompareBars(items: List<Triple<String, Double, Color>>) {
    val maxV = items.maxOfOrNull { it.second }?.takeIf { it > 0 } ?: 1.0
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        items.forEach { (name, v, c) ->
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(name, Modifier.weight(0.38f), fontSize = 13.sp, color = SideCarColors.Muted)
                Box(Modifier.weight(0.42f)) { Canvas(Modifier.fillMaxWidth().height(14.dp)) { drawRect(c, size = Size((size.width * v / maxV).toFloat(), size.height)) } }
                Text(RetFormat.money(v), Modifier.weight(0.3f).padding(start = 8.dp), fontSize = 14.sp, fontWeight = FontWeight.SemiBold)
            }
        }
    }
}
