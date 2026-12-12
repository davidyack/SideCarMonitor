package app.sidecarmonitor.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.doubleOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

/**
 * Stocks drill-downs on the phone and tablet ("See options" on a concern, Scenarios on a holding, the risk view): the
 * kiosk's drill-down document (Services/StocksDrilldowns.cs) rendered block by block — stats, text, tables (scroll
 * sideways), bar and range charts, cards, choices, a slider, inputs, sources — with its actions: posts are live only
 * (never the outbox; sends and reminders aren't retry-safe), Ask opens the chat, Retirement opens that tab. The GET goes
 * through the read cache, so the last view shows offline. Tablets (≥ 840dp) lay the blocks out in two columns.
 */
@Composable
fun DrillScreen(vm: AppViewModel, path: String, onBack: () -> Unit, onOpen: (String) -> Unit, onRetirement: () -> Unit, onImportBasis: (String) -> Unit) {
    var current by remember(path) { mutableStateOf(path) }
    var doc by remember(path) { mutableStateOf<JsonObject?>(null) }
    var error by remember(path) { mutableStateOf<String?>(null) }
    var note by remember { mutableStateOf<String?>(null) }
    var reload by remember { mutableStateOf(0) }
    val inputs = remember(path) { mutableStateMapOf<String, String>() }
    val chartRanges = remember(path) { mutableStateMapOf<String, String>() }
    val scope = rememberCoroutineScope()
    LaunchedEffect(current, reload) {
        val k = vm.kiosk ?: run { error = "Not paired"; return@LaunchedEffect }
        while (true) {
            val (d, e) = k.drill(current)
            if (d != null) { doc = d; error = null } else error = e
            // While the analyst researches, look again every 20 s.
            if (d?.get("status")?.str() != "writing") break
            delay(20_000)
        }
    }
    fun run(a: JsonObject) {
        when (a["kind"]?.str()) {
            "ask" -> vm.openChatWith(a["text"]?.str() ?: "", emptyList())
            "drill" -> a["path"]?.str()?.let(onOpen)
            "retirement" -> onRetirement()
            "importbasis" -> (a["body"] as? JsonObject)?.get("portfolio")?.str()?.let(onImportBasis)
            "post" -> {
                val k = vm.kiosk ?: run { note = "Not paired"; return }
                scope.launch {
                    note = "Working…"
                    note = k.drillPost(a["path"]?.str() ?: return@launch, (a["body"] as? JsonObject) ?: JsonObject(emptyMap()))
                    reload++
                }
            }
        }
    }
    val ctx = DrillCtx(current, inputs, ::run, { key, value -> current = withParam(current, key, value) }, vm.kiosk, chartRanges)
    Column(Modifier.fillMaxSize().background(SideCarColors.Background)) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Chip("‹ Back") { onBack() }
            Column(Modifier.weight(1f)) {
                Text(doc?.get("title")?.str() ?: "Options", fontSize = 18.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
                doc?.get("subtitle")?.str()?.takeIf { it.isNotBlank() }?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted, maxLines = 1) }
            }
        }
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            note?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Amber) }
            error?.let { Text(it, fontSize = 14.sp, color = SideCarColors.Amber) }
            val d = doc
            if (d == null) { if (error == null) Text("Working out the options…", color = SideCarColors.Muted); return@Column }
            (d["actions"] as? JsonArray)?.takeIf { it.isNotEmpty() }?.let { DrillActions(it, ctx) }
            val blocks = (d["blocks"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
            if (isTwoPane()) {
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(10.dp)) { blocks.filterIndexed { i, _ -> i % 2 == 0 }.forEachIndexed { i, b -> DrillBlock(b, i * 2, ctx) } }
                    Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(10.dp)) { blocks.filterIndexed { i, _ -> i % 2 == 1 }.forEachIndexed { i, b -> DrillBlock(b, i * 2 + 1, ctx) } }
                }
            } else blocks.forEachIndexed { i, b -> DrillBlock(b, i, ctx) }
            (d["actions"] as? JsonArray)?.takeIf { it.isNotEmpty() }?.let { DrillActions(it, ctx) }
            d["disclaimer"]?.str()?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted) }
        }
    }
}

/** What a block needs: the document's path, input values, how to run an action and how to change a query parameter. */
class DrillCtx(val path: String, val inputs: MutableMap<String, String>, val run: (JsonObject) -> Unit, val setParam: (String, String) -> Unit,
               /** For "chart" blocks: where the prices come from, and each chart's chosen range (kept across reloads). */
               val kiosk: app.sidecarmonitor.data.SideCarClient? = null, val chartRanges: MutableMap<String, String> = mutableMapOf())

internal fun JsonElement.str(): String? = (this as? JsonPrimitive)?.takeIf { it.isString || it.content != "null" }?.content
private fun JsonElement?.num(): Double = (this as? JsonPrimitive)?.doubleOrNull ?: 0.0

internal fun withParam(path: String, key: String, value: String): String {
    val i = path.indexOf('?')
    val base = if (i < 0) path else path.substring(0, i)
    val parts = (if (i < 0) "" else path.substring(i + 1)).split('&').filter { it.isNotBlank() && !it.substringBefore('=').equals(key, true) }.toMutableList()
    parts += java.net.URLEncoder.encode(key, "UTF-8") + "=" + java.net.URLEncoder.encode(value, "UTF-8")
    return base + "?" + parts.joinToString("&")
}

private fun toneColor(t: String?): Color = when (t) {
    "up" -> SideCarColors.Ok; "down" -> SideCarColors.Alert; "warn" -> SideCarColors.Amber; "accent" -> SideCarColors.Cobalt; "muted" -> SideCarColors.Muted; else -> Color.White
}

@Composable
fun DrillActions(actions: JsonArray, ctx: DrillCtx, scroll: Boolean = true) {
    // Inside something that already scrolls sideways (a table row), a second horizontal scroller is measured with an
    // infinite width and crashes Compose, so those rows lay their buttons out plainly.
    Row(if (scroll) Modifier.horizontalScroll(rememberScrollState()) else Modifier, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        actions.mapNotNull { it as? JsonObject }.forEach { a ->
            val label = a["label"]?.str() ?: ""
            val primary = (a["primary"] as? JsonPrimitive)?.booleanOrNull == true && !label.startsWith("In Workstream")
            Chip(label, color = if (primary) SideCarColors.Cobalt else SideCarColors.Panel) { ctx.run(a) }
        }
    }
}

/** One drill-down block (also the Insights risk card's content). */
@Composable
fun DrillBlock(b: JsonObject, index: Int, ctx: DrillCtx) {
    val warn = b["tone"]?.str() == "warn"
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        if (warn) Box(Modifier.fillMaxWidth().height(2.dp).background(SideCarColors.Amber))
        b["title"]?.str()?.takeIf { it.isNotBlank() }?.let { Text(it.uppercase(), fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = SideCarColors.Muted) }
        when (b["type"]?.str()) {
            "stats" -> {
                val items = (b["items"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
                items.chunked(if (isWide()) 3 else 2).forEach { row ->
                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        row.forEach { s ->
                            Column(Modifier.weight(1f)) {
                                Text(s["label"]?.str() ?: "", fontSize = 12.sp, color = SideCarColors.Muted)
                                Text(s["value"]?.str() ?: "", fontSize = 16.sp, color = toneColor(s["tone"]?.str()), lineHeight = 20.sp)
                            }
                        }
                        repeat((if (isWide()) 3 else 2) - row.size) { Box(Modifier.weight(1f)) }
                    }
                }
            }
            "text" -> {
                Text(b["body"]?.str() ?: "", fontSize = 14.sp, lineHeight = 19.sp, color = if (b["tone"]?.str() in listOf("warn", "muted")) toneColor(b["tone"]?.str()) else Color.White)
                b["note"]?.str()?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted) }
                (b["actions"] as? JsonArray)?.takeIf { it.isNotEmpty() }?.let { DrillActions(it, ctx) }
            }
            "status" -> Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                if (b["state"]?.str() == "writing") CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                Text(b["text"]?.str() ?: "", fontSize = 14.sp, color = if (b["state"]?.str() == "error") SideCarColors.Amber else SideCarColors.Muted)
            }
            "cards" -> (b["items"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }.forEach { c ->
                Row(Modifier.fillMaxWidth().background(SideCarColors.PanelBorder.copy(alpha = 0.45f))) {
                    Box(Modifier.width(4.dp).heightIn(min = 40.dp).background(toneColor(c["tone"]?.str() ?: "accent")))
                    Column(Modifier.weight(1f).padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text((if (c["star"] != null) "★ " else "") + (c["title"]?.str() ?: ""), Modifier.weight(1f), fontSize = 15.sp, fontWeight = FontWeight.SemiBold)
                            c["badge"]?.str()?.let { Text(it, Modifier.background(SideCarColors.PanelBorder).padding(horizontal = 6.dp, vertical = 2.dp), fontSize = 11.sp, color = Color.White) }
                        }
                        (c["lines"] as? JsonArray).orEmpty().forEach { l ->
                            val t = l.str() ?: ""
                            Text(t, fontSize = 13.sp, lineHeight = 18.sp, color = if (t.startsWith("⚠")) SideCarColors.Amber else SideCarColors.Muted)
                        }
                        (c["actions"] as? JsonArray)?.takeIf { it.isNotEmpty() }?.let { DrillActions(it, ctx) }
                    }
                }
            }
            "table" -> {
                val cols = (b["columns"] as? JsonArray).orEmpty().map { it.str() ?: "" }
                val rows = (b["rows"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
                val widths = cols.indices.map { i -> (maxOf(cols[i].length, rows.maxOfOrNull { ((it["cells"] as? JsonArray)?.getOrNull(i)?.str() ?: "").length } ?: 0) * 6.6).coerceIn(44.0, 260.0).dp }
                Column(Modifier.horizontalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) { cols.forEachIndexed { i, c -> Text(c, Modifier.width(widths[i]), fontSize = 11.sp, color = SideCarColors.Muted) } }
                    rows.forEach { r ->
                        val star = r["star"] != null
                        val tone = r["tone"]?.str()
                        Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                            val cells = (r["cells"] as? JsonArray).orEmpty()
                            cols.indices.forEach { i ->
                                Text((if (i == 0 && star) "★ " else "") + (cells.getOrNull(i)?.str() ?: ""), Modifier.width(widths[i]), fontSize = 13.sp,
                                    fontWeight = if (star) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (star) SideCarColors.Cobalt else if (tone == "warn" || tone == "muted") toneColor(tone) else Color.White)
                            }
                            (r["actions"] as? JsonArray)?.takeIf { it.isNotEmpty() }?.let { DrillActions(it, ctx, scroll = false) }
                        }
                    }
                }
                b["note"]?.str()?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted) }
            }
            "bars" -> {
                val items = (b["items"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
                val max = items.maxOfOrNull { maxOf(it["a"].num(), it["b"].num()) } ?: 0.0
                val legend = (b["legend"] as? JsonArray).orEmpty().map { it.str() ?: "" }
                if (legend.size == 2) Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text("■ ${legend[0]}", fontSize = 12.sp, color = SideCarColors.Cobalt); Text("■ ${legend[1]}", fontSize = 12.sp, color = SideCarColors.Ok)
                }
                items.forEach { it2 ->
                    Column {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(it2["label"]?.str() ?: "", Modifier.width(96.dp), fontSize = 13.sp)
                            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                                BarTrack(it2["a"].num(), max, it2["tone"]?.str()?.let(::toneColor) ?: SideCarColors.Cobalt)
                                if (it2["b"] is JsonPrimitive && (it2["b"] as JsonPrimitive).content != "null") BarTrack(it2["b"].num(), max, SideCarColors.Ok)
                            }
                        }
                        Text((it2["aText"]?.str() ?: "") + (it2["bText"]?.str()?.let { " → $it" } ?: "") + (it2["note"]?.str()?.takeIf { it.isNotBlank() }?.let { " · $it" } ?: ""),
                            Modifier.padding(start = 96.dp), fontSize = 11.sp, color = SideCarColors.Muted)
                    }
                }
                b["note"]?.str()?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted) }
            }
            "ranges" -> {
                val items = (b["items"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
                val lo = items.minOfOrNull { minOf(it["lo"].num(), if (it["now"] is JsonPrimitive) it["now"].num() else Double.MAX_VALUE) } ?: 0.0
                var hi = items.maxOfOrNull { maxOf(it["hi"].num(), it["now"].num()) } ?: 1.0
                if (hi <= lo) hi = lo + 1
                fun f(v: Double) = ((v - lo) / (hi - lo)).coerceIn(0.0, 1.0).toFloat()
                items.forEach { r ->
                    Column {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Text(r["label"]?.str() ?: "", Modifier.width(80.dp), fontSize = 13.sp, fontWeight = if (r["tone"]?.str() == "accent") FontWeight.SemiBold else FontWeight.Normal)
                            val tone = toneColor(r["tone"]?.str() ?: "accent")
                            val l = f(r["lo"].num()); val h = f(r["hi"].num()); val m = f(r["mid"].num())
                            val now = if (r["now"] is JsonPrimitive) f(r["now"].num()) else null
                            Canvas(Modifier.weight(1f).height(18.dp)) {
                                val y = size.height / 2
                                drawLine(SideCarColors.PanelBorder, Offset(0f, y), Offset(size.width, y), 3f)
                                drawLine(tone.copy(alpha = 0.6f), Offset(l * size.width, y), Offset(h * size.width, y), size.height * 0.55f)
                                drawLine(Color.White, Offset(m * size.width, 0f), Offset(m * size.width, size.height), 4f)
                                now?.let { drawLine(SideCarColors.Amber, Offset(it * size.width, size.height * 0.2f), Offset(it * size.width, size.height * 0.8f), 4f) }
                            }
                        }
                        Text(r["text"]?.str() ?: "", Modifier.padding(start = 80.dp), fontSize = 11.sp, color = SideCarColors.Muted)
                    }
                }
                Text("Band = P10 to P90 · white = median · amber = today's value", fontSize = 11.sp, color = SideCarColors.Muted)
                b["note"]?.str()?.let { Text(it, fontSize = 12.sp, color = SideCarColors.Muted) }
            }
            "chart" -> DrillChart(b, ctx)
            "sources" -> {
                val uri = LocalUriHandler.current
                (b["items"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }.forEach { s ->
                    val url = s["url"]?.str() ?: ""
                    Text("• " + (s["title"]?.str() ?: url), Modifier.padding(vertical = 2.dp).let { m -> if (url.startsWith("https://") || url.startsWith("http://")) m.then(Modifier.background(Color.Transparent)) else m },
                        fontSize = 13.sp, color = SideCarColors.Cobalt)
                    if (url.startsWith("https://") || url.startsWith("http://")) Chip("Open") { runCatching { uri.openUri(url) } }
                }
            }
            "choices" -> {
                val param = b["param"]?.str() ?: ""
                val post = b["post"]?.str()
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    (b["items"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }.forEach { c ->
                        val id = c["id"]?.str() ?: ""
                        val sel = (c["selected"] as? JsonPrimitive)?.booleanOrNull == true
                        Chip(c["label"]?.str() ?: id, selected = sel, color = if (sel) SideCarColors.Cobalt else SideCarColors.Panel) {
                            if (!post.isNullOrBlank()) ctx.run(JsonObject(mapOf("kind" to JsonPrimitive("post"), "path" to JsonPrimitive(post), "body" to JsonObject(mapOf("value" to JsonPrimitive(id))))))
                            else ctx.setParam(param, id)
                        }
                    }
                }
            }
            "slider" -> {
                val param = b["param"]?.str() ?: ""
                val unit = b["unit"]?.str() ?: ""
                val min = b["min"].num().toFloat(); val max = maxOf(b["max"].num().toFloat(), min + 0.01f); val step = b["step"].num().toFloat().takeIf { it > 0 } ?: 1f
                var v by remember(ctx.path) { mutableStateOf(b["value"].num().toFloat()) }
                fun show(x: Float) = if (unit == "$") "$" + "%,.0f".format(x) else "%.2f".format(x).trimEnd('0').trimEnd('.') + unit
                Text("${b["label"]?.str() ?: ""}: ${show(v)}", fontSize = 13.sp, color = SideCarColors.Muted)
                Slider(v, { v = (Math.round(it / step) * step) }, valueRange = min..max,
                    steps = (((max - min) / step).toInt() - 1).coerceIn(0, 200), onValueChangeFinished = { ctx.setParam(param, v.toString()) })
            }
            "input" -> {
                val fields = (b["fields"] as? JsonArray).orEmpty().mapNotNull { it as? JsonObject }
                fields.forEach { f ->
                    val key = "$index|${f["key"]?.str()}"
                    val value = ctx.inputs[key] ?: (f["value"]?.str() ?: "")
                    OutlinedTextField(value, { ctx.inputs[key] = it.take(40) }, Modifier.fillMaxWidth(), singleLine = true,
                        label = { Text(f["label"]?.str() ?: "") }, placeholder = { Text(f["hint"]?.str() ?: "", color = SideCarColors.Muted) })
                }
                (b["action"] as? JsonObject)?.let { act ->
                    Chip(act["label"]?.str() ?: "Save", color = SideCarColors.Cobalt) {
                        val body = ((act["body"] as? JsonObject)?.toMutableMap() ?: mutableMapOf()).also { m ->
                            fields.forEach { f -> val k = f["key"]?.str() ?: return@forEach; ctx.inputs["$index|$k"]?.trim()?.takeIf { it.isNotEmpty() }?.let { m[k] = JsonPrimitive(it) } }
                        }
                        ctx.run(JsonObject(act.toMutableMap().also { it["body"] = JsonObject(body) }))
                    }
                }
            }
        }
    }
}

@Composable
private fun BarTrack(v: Double, max: Double, color: Color) {
    val frac = if (max > 0) (v / max).coerceIn(0.0, 1.0).toFloat() else 0f
    Box(Modifier.fillMaxWidth().height(8.dp).background(SideCarColors.PanelBorder)) {
        Box(Modifier.fillMaxWidth(frac.coerceAtLeast(0.002f)).height(8.dp).background(color))
    }
}

/**
 * A "chart" block: range chips (1D 1M 6M YTD 1Y 5Y) and the price chart from GET /api/stocks/chart/{symbol}?range=…, drawn
 * with the holding page's [InteractiveChart], plus the move over the range. The chosen range lives in [DrillCtx.chartRanges]
 * so a reload of the document (research finished, an action posted) keeps it.
 */
@Composable
private fun DrillChart(b: JsonObject, ctx: DrillCtx) {
    val symbol = b["symbol"]?.str() ?: return
    val ranges = (b["ranges"] as? JsonArray).orEmpty().mapNotNull { it.str() }.ifEmpty { listOf("1D", "1M", "6M", "YTD", "1Y", "5Y") }
    val range = ctx.chartRanges[symbol] ?: b["range"]?.str() ?: "1Y"
    val cost = (b["cost"] as? JsonPrimitive)?.doubleOrNull
    var chart by remember(symbol, range) { mutableStateOf<app.sidecarmonitor.data.StChart?>(null) }
    var loading by remember(symbol, range) { mutableStateOf(true) }
    LaunchedEffect(symbol, range) {
        loading = true
        chart = ctx.kiosk?.stocksChart(symbol, range.lowercase())
        loading = false
    }
    Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        ranges.forEach { r -> Chip(r, selected = r.equals(range, true)) { ctx.chartRanges[symbol] = r } }
    }
    val pts = chart?.points.orEmpty()
    val key = range.lowercase()
    if (pts.size >= 2) {
        val ref = if (key == "1d") chart?.prevClose ?: pts.first().p else pts.first().p
        val move = if (ref != 0.0) (pts.last().p - ref) / ref * 100 else null
        move?.let { Text("Range: " + "%+.2f%%".format(it), fontSize = 14.sp, color = if (it > 0) SideCarColors.Ok else if (it < 0) SideCarColors.Alert else SideCarColors.Muted) }
    }
    Box(Modifier.fillMaxWidth().height(240.dp).background(SideCarColors.Background).padding(8.dp)) {
        if (pts.size >= 2) InteractiveChart(pts, chart?.prevClose, cost, key, Modifier.fillMaxSize())
        else Text(if (loading) "Loading the chart…" else chart?.problem ?: "No chart data for this range", Modifier.align(Alignment.Center), color = SideCarColors.Muted)
    }
}
