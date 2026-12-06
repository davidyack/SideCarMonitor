package app.sidecarmonitor.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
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
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import app.sidecarmonitor.AppViewModel
import app.sidecarmonitor.data.OfflineCache
import app.sidecarmonitor.data.Outbox
import app.sidecarmonitor.data.StChart
import app.sidecarmonitor.data.StHolding
import app.sidecarmonitor.data.StMover
import app.sidecarmonitor.data.StPortfolio
import app.sidecarmonitor.data.StPortfolioCard
import app.sidecarmonitor.data.StQuoteInfo
import app.sidecarmonitor.data.StReview
import app.sidecarmonitor.data.StSecurity
import app.sidecarmonitor.data.StockFormat
import app.sidecarmonitor.data.StocksInfo
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put

/**
 * Stocks: your portfolios with market data from the kiosk (the Tradier token never leaves it). Landing: Insights
 * (total, today, gain, market, movers, concentration) and a card per portfolio with a month sparkline. A portfolio:
 * holdings with sort chips, Add holding (search as you type), Import CSV, From screenshot (several pictures for a long
 * list: thumbnails, then read one request each and merged on the kiosk; Add more on the review), Rename, Delete. A holding:
 * price, ranges, volume, a 1D/1M/1Y/5Y chart and your position with Edit / Remove. Imports are parsed on the kiosk
 * (live only) and land on a review list; the reviewed rows and every other change go through the outbox.
 * Tablets (two panes): the landing on the left, the portfolio / holding / form on the right.
 */
@Composable
fun StocksScreen(vm: AppViewModel, onBack: () -> Unit) {
    var info by remember { mutableStateOf<StocksInfo?>(null) }
    var loadError by remember { mutableStateOf<String?>(null) }
    var portfolioId by rememberSaveable { mutableStateOf<String?>(null) }
    var symbol by rememberSaveable { mutableStateOf<String?>(null) }
    // "" none, "newPortfolio", "rename", "addHolding", "editHolding", "review"
    var form by rememberSaveable { mutableStateOf("") }
    var portfolio by remember { mutableStateOf<StPortfolio?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    var reload by remember { mutableStateOf(0) }
    var review by remember { mutableStateOf<StReview?>(null) }
    var reviewTarget by remember { mutableStateOf<String?>(null) } // null = a new portfolio
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val stale by OfflineCache.staleSince.collectAsState()

    LaunchedEffect(reload) {
        while (true) {
            val k = vm.kiosk
            if (k == null) loadError = "Not paired" else runCatching { k.stocks() }
                .onSuccess { info = it; loadError = null }
                .onFailure { loadError = "Can't reach the kiosk" }
            delay(60_000)
        }
    }
    LaunchedEffect(portfolioId, reload) {
        val id = portfolioId ?: run { portfolio = null; return@LaunchedEffect }
        while (true) {
            vm.kiosk?.let { k -> runCatching { k.stocksPortfolio(id) }.onSuccess { portfolio = it }.onFailure { if (portfolio?.id != id) portfolio = null } }
            delay(60_000)
        }
    }

    /** A change through the outbox: sent now, or kept and sent when the kiosk is back. */
    fun write(path: String, body: kotlinx.serialization.json.JsonObject, done: String, after: () -> Unit = {}) {
        val k = vm.kiosk ?: run { message = "Not paired"; return }
        scope.launch {
            busy = true
            val r = k.stocksWrite(path, body, "Portfolio change")
            busy = false
            when (r) {
                is Outbox.Result.Sent -> { message = done; after(); reload++ }
                is Outbox.Result.Offline -> { message = "$done · saved on the phone, it goes to the kiosk when it's back in reach"; after() }
                is Outbox.Result.Refused -> message = "Couldn't do that: ${r.reason}"
            }
        }
    }

    fun startReview(target: String?, r: StReview) {
        if (r.error != null) { message = r.error; return }
        review = r; reviewTarget = target; form = "review"; message = null
    }

    val pickCsv = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        val target = portfolioId
        scope.launch {
            busy = true; message = "Reading the file on the kiosk…"
            val text = runCatching {
                kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                    context.contentResolver.openInputStream(uri)?.use { s ->
                        val bytes = s.readNBytes(2 * 1024 * 1024 + 1)
                        if (bytes.size > 2 * 1024 * 1024) null else String(bytes, Charsets.UTF_8)
                    }
                }
            }.getOrNull()
            if (text == null) { busy = false; message = "Couldn't open that file (it must be a CSV under 2 MB)"; return@launch }
            val r = vm.kiosk?.stocksImportCsv(text) ?: StReview(error = "Not paired")
            busy = false
            startReview(target, r)
        }
    }
    // Screenshots: a long holdings list takes several. They wait on the "shots" screen (thumbnails, remove) until Read,
    // then go one request each (real progress); the kiosk merges each into the review so far.
    val shots = remember { mutableStateListOf<java.io.File>() }
    var shotsTarget by remember { mutableStateOf<String?>(null) }
    var parked by remember { mutableStateOf<StReview?>(null) } // a review set aside to add more screenshots to
    var parkedDest by remember { mutableStateOf<String?>(null) }
    var parkedName by remember { mutableStateOf("Imported") }
    var progress by remember { mutableStateOf<String?>(null) }
    fun clearShots() { shots.forEach { it.delete() }; shots.clear() }

    val pickImages = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(MAX_SHOTS)) { uris ->
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        scope.launch {
            busy = true; progress = "Getting the pictures ready…"
            var failed = 0
            var dropped = 0
            for (uri in uris) {
                if (shots.size >= MAX_SHOTS) { dropped++; continue }
                val file = app.sidecarmonitor.data.Attachments.prepare(context, uri)
                if (file == null) failed++ else shots.add(file)
            }
            busy = false; progress = null
            message = listOfNotNull(
                if (failed > 0) "Couldn't open $failed picture${if (failed == 1) "" else "s"}" else null,
                if (dropped > 0) "That's the most at once ($MAX_SHOTS): read these, then Add more on the review" else null,
            ).joinToString(" · ").ifEmpty { null }
            if (shots.isNotEmpty() || parked != null) form = "shots"
        }
    }
    val launchPicker = { runCatching { pickImages.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }; Unit }
    val importCsv = { pickCsv.launch(arrayOf("text/*", "text/csv", "text/comma-separated-values", "application/csv", "application/vnd.ms-excel", "application/octet-stream")) }
    val importImage = { clearShots(); parked = null; shotsTarget = portfolioId; launchPicker() }

    /** Reads the waiting screenshots one at a time, each merged by the kiosk into the review so far. */
    fun readShots() {
        val k = vm.kiosk ?: run { message = "Not paired"; return }
        scope.launch {
            busy = true; message = null
            val base = parked
            var current: StReview? = base
            var existing = base?.rows.orEmpty()
            var picture = (existing.maxOfOrNull { it.picture } ?: 0) + 1
            val warnings = mutableListOf<String>()
            var stop: String? = null
            val list = shots.toList()
            for ((i, f) in list.withIndex()) {
                progress = if (list.size == 1) "Reading the screenshot on the kiosk…" else "Reading picture ${i + 1} of ${list.size} on the kiosk…"
                val r = k.stocksImportImage(f, existing, picture)
                when {
                    r.offline -> { stop = "${r.error}. The pictures not read yet are still here."; break }
                    r.error == app.sidecarmonitor.data.NOT_ON_KIOSK -> { stop = r.error; break }
                    r.error != null -> warnings += "Picture $picture couldn't be read: ${r.error}"
                    r.pictures == null && existing.isNotEmpty() -> { stop = "The kiosk needs an update to read several screenshots into one import"; break }
                    else -> { current = r; existing = r.rows; warnings += r.warnings }
                }
                shots.remove(f); f.delete()
                picture++
            }
            busy = false; progress = null
            val result = current
            if (result == null || (result === base && shots.isNotEmpty())) {
                message = stop ?: warnings.joinToString(" ").ifEmpty { null }
                return@launch
            }
            review = result.copy(warnings = warnings.distinct())
            reviewTarget = if (base != null) parkedDest else shotsTarget
            if (base == null) parkedName = "Imported"
            parked = null
            form = "review"
            message = stop
        }
    }

    val twoPane = isTwoPane()
    val back: () -> Unit = {
        when {
            form == "shots" -> {
                if (!busy) {
                    clearShots()
                    if (parked != null) { review = parked; reviewTarget = parkedDest; parked = null; form = "review" } else form = ""
                }
            }
            form.isNotEmpty() -> { form = ""; review = null }
            symbol != null -> symbol = null
            portfolioId != null -> portfolioId = null
            else -> onBack()
        }
    }
    if (form.isNotEmpty() || symbol != null || (portfolioId != null && !twoPane)) androidx.activity.compose.BackHandler(onBack = back)

    val landing: @Composable () -> Unit = {
        StocksLanding(info, loadError, stale != null, message, portfolioId, onBack = onBack, onRefresh = { reload++ },
            onOpen = { portfolioId = it; symbol = null; form = ""; message = null },
            onAdd = { form = "newPortfolio"; message = null },
            onImportCsv = { portfolioId = null; importCsv() }, onImportImage = { portfolioId = null; importImage() })
    }
    val right: @Composable () -> Unit = {
        val p = portfolio?.takeIf { it.id == portfolioId }
        when {
            form == "newPortfolio" -> NameForm("New portfolio", "", "Create", busy, message, back) { name ->
                val id = StockFormat.newPortfolioId()
                write("/api/stocks/portfolios", buildJsonObject { put("name", name); put("id", id) }, "Created $name") { form = ""; portfolioId = id }
            }
            form == "rename" && p != null -> NameForm("Rename portfolio", p.name, "Rename", busy, message, back) { name ->
                write("/api/stocks/portfolios/${p.id}/rename", buildJsonObject { put("name", name) }, "Renamed to $name") { form = "" }
            }
            form == "addHolding" && portfolioId != null -> HoldingForm(vm, null, busy, message, back) { body, sym ->
                write("/api/stocks/portfolios/$portfolioId/holdings", body, "Added $sym") { form = "" }
            }
            form == "editHolding" && portfolioId != null && p?.holdings?.firstOrNull { it.symbol == symbol } != null ->
                HoldingForm(vm, p.holdings.first { it.symbol == symbol }, busy, message, back) { body, sym ->
                    write("/api/stocks/portfolios/$portfolioId/holdings/${enc(symbol!!)}/update", body, "Saved $sym") { form = "" }
                }
            form == "shots" -> ShotsScreen(shots, parked?.rows?.size, busy, progress, message, back,
                onAdd = launchPicker, onRemove = { f -> if (!busy) { shots.remove(f); f.delete() } }, onRead = { readShots() })
            form == "review" && review != null -> ReviewScreen(review!!, reviewTarget, parkedName, info?.portfolios.orEmpty(), busy, message, back,
                onAddMore = { rows, dest, name ->
                    parked = review!!.copy(rows = rows); parkedDest = dest; parkedName = name
                    clearShots(); message = null; form = "shots"; launchPicker()
                }) { target, name, rows ->
                val id = target ?: StockFormat.newPortfolioId()
                val body = buildJsonObject {
                    if (target == null) put("name", name)
                    put("rows", buildJsonArray { rows.forEach { add(it) } })
                }
                write("/api/stocks/portfolios/$id/holdings/bulk", body, "Saved ${rows.size} holding${if (rows.size == 1) "" else "s"}") {
                    form = ""; review = null; portfolioId = id; symbol = null
                }
            }
            symbol != null && portfolioId != null -> HoldingDetail(vm, symbol!!, p?.holdings?.firstOrNull { it.symbol == symbol }, message, back,
                onEdit = { form = "editHolding"; message = null },
                onRemove = { s -> write("/api/stocks/portfolios/$portfolioId/holdings/${enc(s)}/delete", buildJsonObject { }, "Removed $s") { symbol = null } })
            portfolioId != null -> PortfolioDetail(p, info?.portfolios?.firstOrNull { it.id == portfolioId }, message, busy, back,
                onOpen = { symbol = it; message = null },
                onAdd = { form = "addHolding"; message = null },
                onImportCsv = importCsv, onImportImage = importImage,
                onRename = { form = "rename"; message = null },
                onDelete = { id, name -> write("/api/stocks/portfolios/$id/delete", buildJsonObject { }, "Deleted $name") { portfolioId = null } })
            else -> Text(if (info?.portfolios.isNullOrEmpty()) "Add a portfolio to start." else "Tap a portfolio to open it here.",
                Modifier.padding(24.dp), color = SideCarColors.Muted)
        }
    }

    if (twoPane) Row(Modifier.fillMaxSize()) {
        Box(Modifier.weight(1f)) { landing() }
        Box(Modifier.weight(1.2f).fillMaxHeight().background(SideCarColors.Panel)) { right() }
    } else if (form.isNotEmpty() || portfolioId != null) right() else landing()
}

private fun enc(s: String) = java.net.URLEncoder.encode(s, "UTF-8").replace("+", "%20")

private fun upDown(v: Double?): Color = when {
    v == null -> SideCarColors.Muted
    v > 0 -> SideCarColors.Ok
    v < 0 -> SideCarColors.Alert
    else -> SideCarColors.Muted
}

@Composable
private fun SubHeader(title: String, onBack: () -> Unit) {
    Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = onBack, modifier = Modifier.size(56.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
        Text(title, Modifier.weight(1f), fontSize = 22.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        if (!isTwoPane()) TileSwitcherButton()
    }
}

@Composable
private fun Chip(label: String, selected: Boolean = false, color: Color = SideCarColors.Panel, enabled: Boolean = true, onClick: () -> Unit) {
    Text(label, Modifier.background(if (selected) SideCarColors.Cobalt else if (enabled) color else SideCarColors.PanelBorder)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 14.dp, vertical = 12.dp), fontSize = 15.sp,
        color = if (enabled) Color.White else SideCarColors.Muted)
}

@Composable
private fun Note(text: String?) {
    if (text != null) Text(text, Modifier.padding(horizontal = 16.dp, vertical = 4.dp), color = SideCarColors.Amber, fontSize = 14.sp)
}

/** "as of 10:42" from the kiosk's ISO time. */
private fun asOf(iso: String?): String? {
    if (iso.isNullOrBlank()) return null
    val t = runCatching { java.time.OffsetDateTime.parse(iso).atZoneSameInstant(java.time.ZoneId.systemDefault()).toLocalDateTime() }
        .recoverCatching { java.time.LocalDateTime.parse(iso) }.getOrNull() ?: return null
    val today = java.time.LocalDate.now()
    return "as of " + if (t.toLocalDate() == today) t.format(java.time.format.DateTimeFormatter.ofPattern("h:mm a"))
        else t.format(java.time.format.DateTimeFormatter.ofPattern("MMM d, h:mm a"))
}

/** A line through the values (nulls skipped), scaled to the box; [baseline] (e.g. yesterday's close) as a dashed line. */
@Composable
fun StockLine(values: List<Double>, color: Color, modifier: Modifier, baseline: Double? = null, strokeDp: Float = 2f) {
    Canvas(modifier) {
        if (values.size < 2) return@Canvas
        val all = values + listOfNotNull(baseline)
        val min = all.min()
        val max = all.max()
        val span = if (max - min > 0) max - min else maxOf(1.0, kotlin.math.abs(max) * 0.01)
        fun y(v: Double) = (size.height * (1 - (v - min) / span)).toFloat()
        val path = Path()
        values.forEachIndexed { i, v ->
            val x = size.width * i / (values.size - 1)
            if (i == 0) path.moveTo(x, y(v)) else path.lineTo(x, y(v))
        }
        if (baseline != null) drawLine(SideCarColors.Muted, Offset(0f, y(baseline)), Offset(size.width, y(baseline)), 1.dp.toPx(),
            pathEffect = PathEffect.dashPathEffect(floatArrayOf(8f, 8f)))
        drawPath(path, color, style = Stroke(width = strokeDp.dp.toPx(), join = StrokeJoin.Round))
    }
}

@Composable
private fun StocksLanding(
    info: StocksInfo?, loadError: String?, savedCopy: Boolean, message: String?, selected: String?,
    onBack: () -> Unit, onRefresh: () -> Unit, onOpen: (String) -> Unit, onAdd: () -> Unit,
    onImportCsv: () -> Unit, onImportImage: () -> Unit,
) {
    Column(Modifier.fillMaxSize()) {
        PageHeader("Stocks", onBack)
        val why = when {
            info == null -> loadError ?: "Loading…"
            !info.available -> info.problem ?: "Stocks is turned off on the kiosk"
            savedCopy -> "Kiosk out of reach · showing saved data" + (asOf(info.asOf)?.let { " $it" } ?: "")
            !info.hasToken -> "The kiosk has no Tradier token: portfolios work, prices don't"
            info.problem != null -> info.problem
            else -> null
        }
        Note(why)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (info != null && info.available) {
                Insights(info)
                info.portfolios.forEach { p -> PortfolioCard(p, p.id == selected) { onOpen(p.id) } }
                if (info.portfolios.isEmpty()) Text("No portfolios yet. Add one, or import a CSV or screenshot from your broker.", color = SideCarColors.Muted)
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Chip("+ Add portfolio", color = SideCarColors.Cobalt, onClick = onAdd)
                    Chip("Import CSV", onClick = onImportCsv)
                    Chip("From screenshot", onClick = onImportImage)
                    Chip("Refresh", onClick = onRefresh)
                }
            }
            Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
        }
    }
}

@Composable
private fun Insights(info: StocksInfo) {
    val t = info.totals
    Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text("Insights", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
        Text(if (t.priced > 0) StockFormat.money(t.value) else "--", fontSize = 30.sp, fontWeight = FontWeight.SemiBold)
        Text("Today " + StockFormat.change(t.dayChange.takeIf { t.priced > 0 }, t.dayChangePct), color = upDown(t.dayChange), fontSize = 16.sp)
        if (t.gain != null) Text("Gain " + StockFormat.change(t.gain, t.gainPct) + if (t.costCovered < t.priced) " · ${t.costCovered} of ${t.priced} with cost" else "",
            color = upDown(t.gain), fontSize = 15.sp)
        val market = info.market?.let { m ->
            m.description.ifBlank { m.state } + (if (m.nextChange.isNotBlank() && m.nextState.isNotBlank()) " · ${m.nextState} at ${m.nextChange} ET" else "")
        }
        Text(listOfNotNull(market, asOf(info.asOf), if (t.unpriced > 0) "${t.unpriced} without a price" else null).joinToString(" · "),
            fontSize = 13.sp, color = SideCarColors.Muted)
        if (info.insights.up.isNotEmpty() || info.insights.down.isNotEmpty()) {
            Text("Top movers", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 6.dp))
            (info.insights.up + info.insights.down).forEach { MoverLine(it) }
        }
        info.insights.concentration.forEach { c ->
            Text("⚠ ${c.symbol} is ${"%.0f".format(c.weight)}% of ${c.portfolio ?: "everything"}", fontSize = 14.sp, color = SideCarColors.Amber)
        }
    }
}

@Composable
private fun MoverLine(m: StMover) {
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(m.symbol, Modifier.width(72.dp), fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
        Text(m.description ?: "", Modifier.weight(1f), fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
        Text(StockFormat.pct(m.changePct), color = upDown(m.changePct), fontSize = 15.sp)
    }
}

@Composable
private fun PortfolioCard(p: StPortfolioCard, selected: Boolean, onClick: () -> Unit) {
    Column(Modifier.fillMaxWidth().background(if (selected) SideCarColors.Cobalt else SideCarColors.Panel).clickable(onClick = onClick).padding(14.dp),
        verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(p.name, fontSize = 18.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(if (p.priced > 0) StockFormat.money(p.value) else "--", fontSize = 22.sp)
                Text(StockFormat.change(p.dayChange.takeIf { p.priced > 0 }, p.dayChangePct), color = if (selected) Color.White else upDown(p.dayChange), fontSize = 14.sp)
                if (p.gain != null) Text("Gain " + StockFormat.change(p.gain, p.gainPct), color = if (selected) Color.White else upDown(p.gain), fontSize = 13.sp)
            }
            val line = p.sparkline.filterNotNull()
            if (line.size >= 2) StockLine(line, if (line.last() >= line.first()) SideCarColors.Ok else SideCarColors.Alert, Modifier.width(120.dp).height(56.dp))
        }
        Text("${p.holdingsCount} holding${if (p.holdingsCount == 1) "" else "s"}" +
            (if (p.topMovers.isNotEmpty()) " · " + p.topMovers.joinToString("  ") { "${it.symbol} ${StockFormat.pct(it.changePct)}" } else ""),
            fontSize = 13.sp, color = if (selected) Color.White else SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun PortfolioDetail(
    p: StPortfolio?, card: StPortfolioCard?, message: String?, busy: Boolean, onBack: () -> Unit,
    onOpen: (String) -> Unit, onAdd: () -> Unit, onImportCsv: () -> Unit, onImportImage: () -> Unit,
    onRename: () -> Unit, onDelete: (String, String) -> Unit,
) {
    var sort by rememberSaveable { mutableStateOf("value") }
    var confirmDelete by remember { mutableStateOf(false) }
    Column(Modifier.fillMaxSize()) {
        SubHeader(p?.name ?: card?.name ?: "Portfolio", onBack)
        Note(message)
        if (busy) Note("Working…")
        if (p == null) { Text("Loading…", Modifier.padding(16.dp), color = SideCarColors.Muted); return@Column }
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            val priced = p.holdings.any { it.value != null }
            Text(if (priced) StockFormat.money(p.value) else "--", fontSize = 28.sp, fontWeight = FontWeight.SemiBold)
            Text("Today " + StockFormat.change(p.dayChange.takeIf { priced }, p.dayChangePct), color = upDown(p.dayChange), fontSize = 15.sp)
            if (p.gain != null) Text("Gain " + StockFormat.change(p.gain, p.gainPct), color = upDown(p.gain), fontSize = 15.sp)
            p.concentration.forEach { Text("⚠ ${it.symbol} is ${"%.0f".format(it.weight)}% of this portfolio", fontSize = 14.sp, color = SideCarColors.Amber) }
            val line = p.sparkline.filterNotNull()
            if (line.size >= 2) StockLine(line, if (line.last() >= line.first()) SideCarColors.Ok else SideCarColors.Alert, Modifier.fillMaxWidth().height(80.dp))
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("value" to "Value", "day" to "Today", "gain" to "Gain", "weight" to "Weight", "symbol" to "A–Z").forEach { (k, label) ->
                    Chip(label, sort == k) { sort = k }
                }
            }
            val holdings = when (sort) {
                "day" -> p.holdings.sortedByDescending { it.changePct ?: Double.NEGATIVE_INFINITY }
                "gain" -> p.holdings.sortedByDescending { it.gainPct ?: Double.NEGATIVE_INFINITY }
                "weight" -> p.holdings.sortedByDescending { it.weight ?: -1.0 }
                "symbol" -> p.holdings.sortedBy { it.symbol }
                else -> p.holdings.sortedByDescending { it.value ?: -1.0 }
            }
            if (holdings.isEmpty()) Text("No holdings yet.", color = SideCarColors.Muted)
            holdings.forEach { h -> HoldingRow(h) { onOpen(h.symbol) } }
            Row(Modifier.horizontalScroll(rememberScrollState()).padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Chip("+ Add holding", color = SideCarColors.Cobalt, enabled = !busy, onClick = onAdd)
                Chip("Import CSV", enabled = !busy, onClick = onImportCsv)
                Chip("From screenshot", enabled = !busy, onClick = onImportImage)
            }
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Chip("Rename", enabled = !busy, onClick = onRename)
                Chip("Delete portfolio", color = SideCarColors.Crimson, enabled = !busy) { confirmDelete = true }
            }
            Text(listOfNotNull(asOf(p.asOf), p.problem).joinToString(" · "), fontSize = 13.sp, color = SideCarColors.Muted)
            Spacer(Modifier.heightIn(min = 96.dp))
        }
    }
    if (confirmDelete && p != null) AlertDialog(
        onDismissRequest = { confirmDelete = false },
        title = { Text("Delete ${p.name}?") },
        text = { Text("Its ${p.holdings.size} holding${if (p.holdings.size == 1) "" else "s"} are removed from SideCar (nothing changes at your broker).") },
        confirmButton = { TextButton(onClick = { confirmDelete = false; onDelete(p.id, p.name) }) { Text("Delete") } },
        dismissButton = { TextButton(onClick = { confirmDelete = false }) { Text("Cancel") } },
        containerColor = SideCarColors.Panel,
    )
}

@Composable
private fun HoldingRow(h: StHolding, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 60.dp).background(SideCarColors.Panel).clickable(onClick = onClick).padding(12.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        Column(Modifier.weight(1f)) {
            Text(h.symbol, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
            Text(listOfNotNull(h.description, "${StockFormat.shares(h.shares)} sh", h.weight?.let { "%.1f%%".format(it) }).joinToString(" · "),
                fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Column(horizontalAlignment = Alignment.End) {
            Text(StockFormat.money(h.value), fontSize = 16.sp)
            Text(StockFormat.pct(h.changePct).ifBlank { "--" }, fontSize = 13.sp, color = upDown(h.changePct))
            if (h.gainPct != null) Text("Gain " + StockFormat.pct(h.gainPct), fontSize = 12.sp, color = upDown(h.gainPct))
        }
    }
}

@Composable
private fun HoldingDetail(
    vm: AppViewModel, symbol: String, held: StHolding?, message: String?, onBack: () -> Unit,
    onEdit: () -> Unit, onRemove: (String) -> Unit,
) {
    var range by rememberSaveable { mutableStateOf("1m") }
    var quote by remember(symbol) { mutableStateOf<StQuoteInfo?>(null) }
    var chart by remember(symbol) { mutableStateOf<StChart?>(null) }
    var loadingChart by remember { mutableStateOf(false) }
    var confirmRemove by remember { mutableStateOf(false) }
    LaunchedEffect(symbol) { quote = vm.kiosk?.stocksQuote(symbol) }
    LaunchedEffect(symbol, range) { loadingChart = true; chart = vm.kiosk?.stocksChart(symbol, range); loadingChart = false }
    val q = quote?.quote
    Column(Modifier.fillMaxSize()) {
        SubHeader(symbol, onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(q?.description ?: held?.description ?: "", fontSize = 15.sp, color = SideCarColors.Muted)
            Text(StockFormat.money(q?.last ?: held?.last), fontSize = 30.sp, fontWeight = FontWeight.SemiBold)
            val change = q?.change ?: held?.change
            val pct = q?.changePct ?: held?.changePct
            Text(StockFormat.change(change, pct), color = upDown(change), fontSize = 16.sp)
            if (quote != null && q == null) Note(quote?.error ?: "No quote")

            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("1d" to "1D", "1m" to "1M", "1y" to "1Y", "5y" to "5Y").forEach { (k, label) -> Chip(label, range == k) { range = k } }
            }
            val pts = chart?.points.orEmpty().map { it.p }
            Box(Modifier.fillMaxWidth().height(200.dp).background(SideCarColors.Background)) {
                if (pts.size >= 2) StockLine(pts, if (pts.last() >= (if (range == "1d") chart?.prevClose ?: pts.first() else pts.first())) SideCarColors.Ok else SideCarColors.Alert,
                    Modifier.fillMaxSize().padding(8.dp), baseline = if (range == "1d") chart?.prevClose else null)
                else Text(if (loadingChart) "Loading…" else chart?.problem ?: "No chart data", Modifier.align(Alignment.Center), color = SideCarColors.Muted)
            }
            chart?.points?.takeIf { it.size >= 2 }?.let { p ->
                Row(Modifier.fillMaxWidth()) {
                    Text(p.first().t.replace('T', ' '), Modifier.weight(1f), fontSize = 12.sp, color = SideCarColors.Muted)
                    Text("${StockFormat.num(pts.min())} – ${StockFormat.num(pts.max())}", fontSize = 12.sp, color = SideCarColors.Muted)
                    Text(p.last().t.replace('T', ' '), Modifier.weight(1f), fontSize = 12.sp, color = SideCarColors.Muted, textAlign = androidx.compose.ui.text.style.TextAlign.End)
                }
            }

            if (q != null) {
                Stat("Day range", "${StockFormat.num(q.low)} – ${StockFormat.num(q.high)}")
                Stat("52-week range", "${StockFormat.num(q.week52Low)} – ${StockFormat.num(q.week52High)}")
                Stat("Open / prev close", "${StockFormat.num(q.open)} / ${StockFormat.num(q.prevClose)}")
                Stat("Volume (avg)", "${StockFormat.volume(q.volume)} (${StockFormat.volume(q.averageVolume)})")
                if (q.bid != null || q.ask != null) Stat("Bid / ask", "${StockFormat.num(q.bid)} / ${StockFormat.num(q.ask)}")
            }

            if (held != null) {
                Text("Your position", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 8.dp))
                Stat("Shares", StockFormat.shares(held.shares))
                Stat("Value", StockFormat.money(held.value))
                Stat("Today", StockFormat.change(held.dayChange, held.changePct), upDown(held.dayChange))
                Stat("Cost per share", held.costPerShare?.let { StockFormat.money(it) } ?: "Not known")
                if (held.costBasis != null) Stat("Cost basis", StockFormat.money(held.costBasis))
                if (held.gain != null) Stat("Gain", StockFormat.change(held.gain, held.gainPct), upDown(held.gain))
                if (held.weight != null) Stat("Weight", "%.1f%%".format(held.weight))
                if (held.acquired != null) Stat("Acquired", held.acquired)
                if (!held.note.isNullOrBlank()) Stat("Note", held.note)
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Chip("Edit", color = SideCarColors.Cobalt, onClick = onEdit)
                    Chip("Remove", color = SideCarColors.Crimson) { confirmRemove = true }
                }
            }
            Spacer(Modifier.heightIn(min = 96.dp))
        }
    }
    if (confirmRemove) AlertDialog(
        onDismissRequest = { confirmRemove = false },
        title = { Text("Remove $symbol?") },
        text = { Text("It's removed from this portfolio in SideCar (nothing changes at your broker).") },
        confirmButton = { TextButton(onClick = { confirmRemove = false; onRemove(symbol) }) { Text("Remove") } },
        dismissButton = { TextButton(onClick = { confirmRemove = false }) { Text("Cancel") } },
        containerColor = SideCarColors.Panel,
    )
}

@Composable
private fun Stat(label: String, value: String, color: Color = Color.White) {
    Row(Modifier.fillMaxWidth().padding(vertical = 2.dp)) {
        Text(label, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
        Text(value, fontSize = 15.sp, color = color)
    }
}

@Composable
private fun NameForm(title: String, initial: String, action: String, busy: Boolean, message: String?, onBack: () -> Unit, onSave: (String) -> Unit) {
    var name by rememberSaveable { mutableStateOf(initial) }
    Column(Modifier.fillMaxSize()) {
        SubHeader(title, onBack)
        Note(message)
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            OutlinedTextField(name, { name = it.take(60) }, Modifier.fillMaxWidth(), label = { Text("Name") }, singleLine = true)
            Chip(action, color = SideCarColors.Cobalt, enabled = !busy && name.isNotBlank()) { onSave(name.trim()) }
        }
    }
}

/** Add (no [existing]) or edit a holding. Add searches symbols and company names as you type. */
@Composable
private fun HoldingForm(vm: AppViewModel, existing: StHolding?, busy: Boolean, message: String?, onBack: () -> Unit,
                        onSave: (kotlinx.serialization.json.JsonObject, String) -> Unit) {
    var sym by rememberSaveable { mutableStateOf(existing?.symbol ?: "") }
    var shares by rememberSaveable { mutableStateOf(existing?.shares?.let { StockFormat.shares(it) } ?: "") }
    var cost by rememberSaveable { mutableStateOf(existing?.costPerShare?.let { StockFormat.shares(it) } ?: "") }
    var acquired by rememberSaveable { mutableStateOf(existing?.acquired ?: "") }
    var results by remember { mutableStateOf<List<StSecurity>>(emptyList()) }
    var lookupNote by remember { mutableStateOf<String?>(null) }
    var picked by remember { mutableStateOf(existing != null) }
    if (existing == null) LaunchedEffect(sym) {
        if (picked || sym.isBlank()) { results = emptyList(); return@LaunchedEffect }
        delay(350)
        val r = vm.kiosk?.stocksLookup(sym.trim())
        results = r?.results.orEmpty(); lookupNote = r?.error
    }
    val sharesNum = StockFormat.parse(shares)
    val costNum = if (cost.isBlank()) null else StockFormat.parse(cost)
    val dateOk = acquired.isBlank() || runCatching { java.time.LocalDate.parse(acquired.trim()) }.isSuccess
    val valid = sym.isNotBlank() && sharesNum != null && sharesNum > 0 && (cost.isBlank() || (costNum != null && costNum >= 0)) && dateOk
    Column(Modifier.fillMaxSize()) {
        SubHeader(if (existing == null) "Add holding" else "Edit ${existing.symbol}", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            OutlinedTextField(sym, { sym = it.uppercase().take(15); picked = false }, Modifier.fillMaxWidth(),
                label = { Text(if (existing == null) "Symbol or company" else "Symbol") }, singleLine = true)
            if (existing == null) {
                Note(lookupNote)
                results.forEach { s ->
                    Row(Modifier.fillMaxWidth().heightIn(min = 52.dp).background(SideCarColors.PanelBorder)
                        .clickable { sym = s.symbol; picked = true; results = emptyList() }.padding(horizontal = 12.dp, vertical = 10.dp),
                        horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Text(s.symbol, Modifier.width(80.dp), fontWeight = FontWeight.SemiBold)
                        Text(listOf(s.description, s.type).filter { it.isNotBlank() }.joinToString(" · "), Modifier.weight(1f), fontSize = 13.sp,
                            color = SideCarColors.Muted, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
            OutlinedTextField(shares, { shares = it }, Modifier.fillMaxWidth(), label = { Text("Shares") }, singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
            OutlinedTextField(cost, { cost = it }, Modifier.fillMaxWidth(), label = { Text("Cost per share (optional)") }, singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
            OutlinedTextField(acquired, { acquired = it }, Modifier.fillMaxWidth(), label = { Text("Acquired, YYYY-MM-DD (optional)") }, singleLine = true,
                isError = !dateOk)
            Chip("Save", color = SideCarColors.Cobalt, enabled = valid && !busy) {
                val body = buildJsonObject {
                    put("symbol", sym.trim())
                    put("shares", sharesNum!!)
                    if (costNum != null) put("costPerShare", costNum) else put("costPerShare", JsonNull)
                    if (acquired.isNotBlank()) put("acquired", acquired.trim()) else put("acquired", JsonNull)
                }
                onSave(body, sym.trim().uppercase())
            }
            Text("A new symbol is checked on the kiosk: one that doesn't quote is refused.", fontSize = 13.sp, color = SideCarColors.Muted)
        }
    }
}

private const val MAX_SHOTS = 10

private class EditRow(val original: app.sidecarmonitor.data.StReviewRow) {
    var include by mutableStateOf(original.include)
    var symbol by mutableStateOf(original.symbol)
    var shares by mutableStateOf(original.shares?.let { StockFormat.shares(it) } ?: "")
    var cost by mutableStateOf(original.costPerShare?.let { StockFormat.shares(it) } ?: "")
    val description = original.description
    val flag = original.flag
    val account = original.account

    /** The row as edited, to send back to the kiosk when more screenshots are merged in. */
    fun edited(): app.sidecarmonitor.data.StReviewRow {
        val sh = StockFormat.parse(shares)
        val c = StockFormat.parse(cost)
        val changed = sh != original.shares || c != original.costPerShare
        return original.copy(include = include, symbol = symbol.trim().uppercase(), shares = sh, costPerShare = c,
            totalCost = if (changed) null else original.totalCost)
    }
}

/** Screenshots waiting to be read: thumbnails with remove, Add more (the photo picker, several at once), Read. */
@Composable
private fun ShotsScreen(
    shots: List<java.io.File>, addingTo: Int?, busy: Boolean, progress: String?, message: String?, onBack: () -> Unit,
    onAdd: () -> Unit, onRemove: (java.io.File) -> Unit, onRead: () -> Unit,
) {
    Column(Modifier.fillMaxSize()) {
        SubHeader(if (addingTo != null) "Add screenshots" else "Screenshots to read", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (addingTo != null) Text("Adding to the review of $addingTo row${if (addingTo == 1) "" else "s"}.", fontSize = 14.sp, color = SideCarColors.Muted)
            Text("One screenshot per screen of your holdings list. Overlaps are fine: repeated rows are dropped.", fontSize = 14.sp, color = SideCarColors.Muted)
            if (progress != null) Text(progress, fontSize = 15.sp, color = SideCarColors.Amber)
            if (shots.isEmpty()) Text("No pictures yet.", color = SideCarColors.Muted)
            else Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                shots.forEachIndexed { i, f ->
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        RemovableThumb(f.absolutePath, 96.dp) { onRemove(f) }
                        Text("${i + 1}", fontSize = 13.sp, color = SideCarColors.Muted)
                    }
                }
            }
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Chip(if (shots.size == 1) "Read 1 picture" else "Read ${shots.size} pictures", color = SideCarColors.Emerald,
                    enabled = shots.isNotEmpty() && !busy, onClick = onRead)
                Chip(if (shots.isEmpty()) "Pick screenshots" else "Add more", enabled = !busy && shots.size < MAX_SHOTS, onClick = onAdd)
                Chip(if (addingTo != null) "Back to review" else "Cancel", enabled = !busy, onClick = onBack)
            }
            Spacer(Modifier.heightIn(min = 96.dp))
        }
    }
}

/**
 * The import review: tick the rows to keep, fix symbol / shares / cost, pick the portfolio, then save (outbox).
 * For screenshots, Add more sets this review aside (rows as edited) and picks more pictures to merge in.
 */
@Composable
private fun ReviewScreen(
    review: StReview, target: String?, initialName: String, portfolios: List<StPortfolioCard>, busy: Boolean, message: String?, onBack: () -> Unit,
    onAddMore: (rows: List<app.sidecarmonitor.data.StReviewRow>, dest: String?, name: String) -> Unit,
    onSave: (target: String?, name: String, rows: List<kotlinx.serialization.json.JsonObject>) -> Unit,
) {
    val rows = remember(review) { mutableStateListOf<EditRow>().apply { addAll(review.rows.map(::EditRow)) } }
    var dest by remember(review) { mutableStateOf(target) }
    var name by remember(review) { mutableStateOf(initialName) }
    val isImage = review.format.startsWith("Screenshot")
    val manyPictures = review.rows.map { it.picture }.filter { it > 0 }.distinct().size > 1
    Column(Modifier.fillMaxSize()) {
        SubHeader("Review import", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("${review.format} · ${rows.size} row${if (rows.size == 1) "" else "s"}" + (if (!review.checked) " · symbols not checked" else ""),
                fontSize = 14.sp, color = SideCarColors.Muted)
            review.warnings.forEach { Text(it, fontSize = 14.sp, color = SideCarColors.Amber) }
            Text("Save into", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Chip("New portfolio", dest == null) { dest = null }
                portfolios.forEach { p -> Chip(p.name, dest == p.id) { dest = p.id } }
            }
            if (dest == null) OutlinedTextField(name, { name = it.take(60) }, Modifier.fillMaxWidth(), label = { Text("New portfolio's name") }, singleLine = true)
            rows.forEach { r ->
                Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(8.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        Checkbox(r.include, { r.include = it }, colors = CheckboxDefaults.colors(checkedColor = SideCarColors.Cobalt))
                        OutlinedTextField(r.symbol, { r.symbol = it.uppercase().take(15) }, Modifier.weight(1f), label = { Text("Symbol") }, singleLine = true)
                        OutlinedTextField(r.shares, { r.shares = it }, Modifier.weight(1f), label = { Text("Shares") }, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
                        OutlinedTextField(r.cost, { r.cost = it }, Modifier.weight(1f), label = { Text("Cost/sh") }, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
                    }
                    val sub = listOfNotNull(r.description, r.account, if (manyPictures && r.original.picture > 0) "Picture ${r.original.picture}" else null, r.flag).joinToString(" · ")
                    if (sub.isNotBlank()) Text(sub, Modifier.padding(start = 48.dp), fontSize = 13.sp,
                        color = if (r.flag != null && r.flag != "No cost basis") SideCarColors.Amber else SideCarColors.Muted, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
            if (isImage) Chip("Add more screenshots", enabled = !busy) { onAddMore(rows.map { it.edited() }, dest, name) }
            val ticked = rows.filter { it.include && it.symbol.isNotBlank() && (StockFormat.parse(it.shares) ?: 0.0) > 0 }
            Chip("Save ${ticked.size} holding${if (ticked.size == 1) "" else "s"}", color = SideCarColors.Emerald,
                enabled = ticked.isNotEmpty() && !busy && (dest != null || name.isNotBlank())) {
                onSave(dest, name.trim(), ticked.map { r ->
                    buildJsonObject {
                        put("symbol", r.symbol.trim())
                        put("shares", StockFormat.parse(r.shares)!!)
                        StockFormat.parse(r.cost)?.takeIf { it >= 0 }?.let { put("costPerShare", it) }
                        r.account?.let { put("note", "Imported from $it") }
                    }
                })
            }
            Spacer(Modifier.heightIn(min = 96.dp))
        }
    }
}
