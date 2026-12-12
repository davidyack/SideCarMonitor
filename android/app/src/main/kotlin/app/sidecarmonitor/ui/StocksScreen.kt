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
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material.icons.filled.Visibility
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Switch
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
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
import app.sidecarmonitor.data.stocksImportMissing
import app.sidecarmonitor.data.StHolding
import app.sidecarmonitor.data.StMover
import app.sidecarmonitor.data.StPortfolio
import app.sidecarmonitor.data.StPortfolioCard
import app.sidecarmonitor.data.StPositionFile
import app.sidecarmonitor.data.StQuoteInfo
import app.sidecarmonitor.data.StReview
import app.sidecarmonitor.data.StSecurity
import app.sidecarmonitor.data.StStats
import androidx.compose.ui.text.style.TextAlign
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
 * (total, today, gain, market, movers, concentration, cash / fixed income share, CD maturities) and a card per portfolio;
 * the header's + adds a portfolio (name plus Enter holdings / Import CSV / From screenshots / empty on one screen). A
 * portfolio: holdings with sort chips; every action under "…" (Add holding, Import CSV, From screenshots (several
 * pictures for a long list: thumbnails, then read one request each and merged on the kiosk; Add more on the review),
 * Rename, Delete). Holdings have kinds: stocks quote; cash, CDs / bonds and other carry a manual price "as of" a date.
 * A holding: price, ranges, volume, a 1D/1M/1Y/5Y chart and your position with Edit / Remove (a manual one: its price,
 * maturity and rate with Edit price / value). Privacy: the account totals (total and portfolio values, value lines) are masked until the eye reveals them for 5 min
 * after the last touch (FLAG_SECURE while shown; hidden again on leaving or backgrounding). Imports are parsed on the kiosk
 * (live only) and land on a review list; the reviewed rows and every other change go through the outbox.
 * Tablets (two panes): the landing on the left, the portfolio / holding / form on the right.
 */
@Composable
fun StocksScreen(vm: AppViewModel, onBack: () -> Unit, onWorkStream: (() -> Unit)? = null, focus: StocksFocus? = null, onFocused: () -> Unit = {}) {
    // Tabs: Insights (default) | Accounts | Retirement; the last one is remembered for the app session.
    var tab by remember { mutableStateOf(StocksTabMemory.last) }
    var refreshNote by remember { mutableStateOf<String?>(null) }
    var concernNote by remember { mutableStateOf<String?>(null) }
    val concernSending = remember { androidx.compose.runtime.mutableStateListOf<String>() }
    var pitchNote by remember { mutableStateOf<String?>(null) }
    var pitchRunning by remember { mutableStateOf(false) }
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
    // Privacy: the account totals (total and portfolio values, value lines) are masked until the eye is tapped (today, gains and per-holding values always show); they hide again 5 min after the last touch on these
    // screens (each touch or scroll restarts it), when you leave Stocks or the app goes to the background. Never saved;
    // while revealed the window is FLAG_SECURE so the app switcher's snapshot can't show them.
    var revealed by remember { mutableStateOf(false) }
    // The last touch is a plain holder, not state: touches while revealed must not recompose the whole screen.
    val lastTouch = remember { java.util.concurrent.atomic.AtomicLong(0L) }
    var newName by remember { mutableStateOf<String?>(null) } // a new portfolio's name while its import is read
    var parkedName by remember { mutableStateOf("Imported") } // the review's new-portfolio name
    // Drill-downs ("See options", Scenarios, Risk): the open document's path and where Back goes.
    var drillPath by rememberSaveable { mutableStateOf<String?>(null) }
    val drillStack = remember { mutableStateListOf<String>() }
    fun openDrill(path: String) { drillPath?.let { drillStack.add(it) }; drillPath = path }
    // "Update cost basis only": the next import review only sets basis on holdings already in the portfolio.
    var basisMode by remember { mutableStateOf(false) }
    // Leaving the portfolio or the tab drops it too (a basis review only ever ends by saving or Back).
    LaunchedEffect(portfolioId, tab) { if (form != "review" && form != "shots") basisMode = false }
    // One timer loop per reveal: conceals once 5 min have passed since the last touch.
    LaunchedEffect(revealed) {
        if (!revealed) return@LaunchedEffect
        while (true) {
            val left = lastTouch.get() + REVEAL_MS - System.currentTimeMillis()
            if (left <= 0) { revealed = false; break }
            delay(left.coerceAtMost(REVEAL_MS))
        }
    }
    val activity = context as? android.app.Activity
    DisposableEffect(revealed) {
        if (revealed) activity?.window?.addFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE)
        onDispose { activity?.window?.clearFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE) }
    }
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle) {
        val obs = androidx.lifecycle.LifecycleEventObserver { _, e -> if (e == androidx.lifecycle.Lifecycle.Event.ON_STOP) revealed = false }
        lifecycle.addObserver(obs)
        onDispose { lifecycle.removeObserver(obs) }
    }
    val reveal = remember(revealed) { RevealState(revealed) { lastTouch.set(System.currentTimeMillis()); revealed = !revealed } }

    LaunchedEffect(reload) {
        while (true) {
            val k = vm.kiosk
            if (k == null) loadError = "Not paired" else runCatching { k.stocks() }
                .onSuccess { info = it; loadError = null }
                .onFailure { loadError = "Can't reach the kiosk" }
            delay(60_000)
        }
    }
    // Tap-a-ticker's Open in Stocks / Scenarios: the symbol in its portfolio (else the first), once the landing has loaded.
    LaunchedEffect(focus, info) {
        val f = focus ?: return@LaunchedEffect
        val inf = info ?: return@LaunchedEffect
        if (f.symbol.isBlank()) {
            // Workstream's Open in SideCar: a tab and/or a drill-down, no holding.
            form = ""; symbol = null; portfolioId = null; message = null
            tab = when (f.tab) { "retirement" -> StocksTab.Retirement; "discover" -> StocksTab.Discover; else -> StocksTab.Insights }; StocksTabMemory.last = tab
        } else {
            val target = f.portfolioId?.takeIf { p -> inf.portfolios.any { it.id == p } } ?: inf.portfolios.firstOrNull()?.id
            if (target != null) { tab = StocksTab.Accounts; StocksTabMemory.last = tab; portfolioId = target; symbol = f.symbol; form = ""; message = null }
        }
        drillStack.clear()
        drillPath = f.drill
        onFocused()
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
        if (newName == null) parkedName = "Imported"
        newName = null
    }

    val pickCsv = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        // Cancelled: a "cost basis only" choice doesn't stick to the next import.
        if (uri == null) { basisMode = false; return@rememberLauncherForActivityResult }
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
            val r = vm.kiosk?.stocksImportCsv(text, basisMode) ?: StReview(error = "Not paired")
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
    var progress by remember { mutableStateOf<String?>(null) }
    fun clearShots() { shots.forEach { it.delete() }; shots.clear() }

    val pickImages = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(MAX_SHOTS)) { uris ->
        if (uris.isEmpty()) {
            // Cancelled with nothing waiting (no pictures, no review to add to): the basis-only choice is dropped.
            if (shots.isEmpty() && parked == null) basisMode = false
            return@rememberLauncherForActivityResult
        }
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
            if (base == null) parkedName = newName ?: "Imported"
            newName = null
            parked = null
            form = "review"
            message = stop
        }
    }

    val twoPane = isTwoPane()
    val back: () -> Unit = {
        when {
            drillPath != null -> drillPath = drillStack.removeLastOrNull()
            form == "shots" -> {
                if (!busy) {
                    clearShots()
                    if (parked != null) { review = parked; reviewTarget = parkedDest; parked = null; form = "review" } else { form = ""; basisMode = false }
                }
            }
            form.isNotEmpty() -> { form = ""; review = null; basisMode = false }
            symbol != null -> symbol = null
            portfolioId != null -> portfolioId = null
            else -> onBack()
        }
    }
    if (drillPath != null || form.isNotEmpty() || symbol != null || (portfolioId != null && !(twoPane && tab == StocksTab.Accounts))) androidx.activity.compose.BackHandler(onBack = back)

    fun refreshInsights() {
        val k = vm.kiosk ?: run { refreshNote = "Not paired"; return }
        scope.launch {
            refreshNote = "Asking the kiosk…"
            val why = k.stocksRefreshInsights()
            refreshNote = why ?: "Writing a new story: it shows here in a minute or two."
            if (why == null) { delay(5_000); reload++ }
        }
    }

    // Concerns: Send to Workstream is live only (a publish isn't retry-safe); Dismiss goes through the outbox.
    val concernActions = ConcernActions(
        send = { id ->
            val k = vm.kiosk
            if (k == null) concernNote = "Not paired"
            else if (id !in concernSending) scope.launch {
                concernSending.add(id)
                concernNote = "Sending to Workstream…"
                concernNote = k.stocksSendConcern(id) ?: "Sent to Workstream as a decision."
                concernSending.remove(id)
                reload++
            }
        },
        dismiss = { id ->
            val k = vm.kiosk
            if (k == null) concernNote = "Not paired"
            else scope.launch {
                val r = k.stocksWrite("/api/stocks/insights/concerns/${java.net.URLEncoder.encode(id, "UTF-8")}/dismiss",
                    kotlinx.serialization.json.buildJsonObject { put("device", kotlinx.serialization.json.JsonPrimitive("phone")) }, "Dismiss concern")
                concernNote = when (r) {
                    is Outbox.Result.Sent -> { reload++; "Dismissed for 30 days (it comes back sooner if the numbers change)." }
                    is Outbox.Result.Offline -> "Dismissed · saved on the phone, it goes to the kiosk when it's back in reach"
                    is Outbox.Result.Refused -> "Couldn't dismiss: ${r.reason}"
                }
            }
        },
        ask = { c -> vm.openChatWith(concernAskText(c), emptyList()) },
        open = { sym, pid ->
            val target = pid?.takeIf { p -> info?.portfolios?.any { it.id == p } == true } ?: info?.portfolios?.firstOrNull()?.id
            if (target != null) { tab = StocksTab.Accounts; StocksTabMemory.last = tab; portfolioId = target; symbol = sym; form = ""; message = null }
        },
        note = concernNote, sending = concernSending.toSet(),
        setRate = { t, rate ->
            val k = vm.kiosk
            if (k == null) concernNote = "Not paired"
            else scope.launch {
                val body = kotlinx.serialization.json.buildJsonObject {
                    put("rate", kotlinx.serialization.json.JsonPrimitive(rate))
                    put("device", kotlinx.serialization.json.JsonPrimitive("phone"))
                }
                val r = k.stocksWrite("/api/stocks/portfolios/${enc(t.portfolioId)}/holdings/${enc(t.symbol)}/update", body, "Set interest rate")
                val pct = "%.2f".format(rate).trimEnd('0').trimEnd('.')
                concernNote = when (r) {
                    is Outbox.Result.Sent -> { reload++; "Saved: ${t.name} pays $pct%." }
                    is Outbox.Result.Offline -> "Saved on the phone: ${t.name} $pct% goes to the kiosk when it's back in reach"
                    is Outbox.Result.Refused -> "Couldn't set the rate: ${r.reason}"
                }
            }
        },
        drill = { p -> openDrill(p) },
        drillRun = { a ->
            when (a["kind"]?.str()) {
                "drill" -> a["path"]?.str()?.let { openDrill(it) }
                "ask" -> vm.openChatWith(a["text"]?.str() ?: "", emptyList())
                "post" -> vm.kiosk?.let { k -> scope.launch { concernNote = k.drillPost(a["path"]?.str() ?: return@launch, (a["body"] as? kotlinx.serialization.json.JsonObject) ?: buildJsonObject { }); reload++ } }
            }
        },
    )

    // Pitch now / Build now are live only (never queued): the kiosk answers with what it started or why not.
    fun runLive(path: String, body: kotlinx.serialization.json.JsonObject) {
        val k = vm.kiosk ?: run { pitchNote = "Not paired"; return }
        if (pitchRunning) return
        scope.launch {
            pitchRunning = true; pitchNote = "Asking the kiosk…"
            val reply = k.drillPost(path, body)
            pitchRunning = false; pitchNote = reply
            android.widget.Toast.makeText(context, reply, android.widget.Toast.LENGTH_LONG).show()
            delay(3_000); reload++
        }
    }
    val pitchActions = PitchActions(
        pitchNow = { pid -> runLive("/api/stocks/pitches/run", buildJsonObject { put("portfolio", pid) }) },
        buildOptions = { runLive("/api/stocks/options-ideas/run", buildJsonObject { }) },
        retirement = { form = ""; symbol = null; portfolioId = null; tab = StocksTab.Retirement; StocksTabMemory.last = tab; message = null },
        note = pitchNote, running = pitchRunning,
        drill = { p -> openDrill(p) },
        // A tranche on a pitch goes through the outbox (its fillId makes a resend harmless).
        fill = { pitchId, body, label ->
            val k = vm.kiosk
            if (k == null) pitchNote = "Not paired"
            else scope.launch {
                pitchNote = when (val r = k.stocksWrite("/api/stocks/pitches/${enc(pitchId)}/fills", body, label)) {
                    is Outbox.Result.Sent -> { reload++; "$label: saved." }
                    is Outbox.Result.Offline -> "$label: saved on the phone; it goes to the kiosk when it's back in reach."
                    is Outbox.Result.Refused -> "$label: ${r.reason}"
                }
            }
        },
    )

    val landing: @Composable () -> Unit = {
        StocksLanding(info, loadError, stale != null, message, portfolioId, tab, onTab = { tab = it; StocksTabMemory.last = it },
            refreshNote = refreshNote, onRefreshInsights = { refreshInsights() }, onWorkStream = onWorkStream, concernActions = concernActions,
            pitchActions = pitchActions,
            onBack = onBack, onRefresh = { reload++ },
            onOpen = { portfolioId = it; symbol = null; form = ""; message = null },
            onAdd = { form = "newPortfolio"; message = null },
            retirement = { RetirementPanel(vm, revealed = revealed, onInteract = { lastTouch.set(System.currentTimeMillis()) }, modifier = Modifier.fillMaxSize()) },
            discover = { DiscoverTab(vm) { p -> openDrill(p) } })
    }
    val right: @Composable () -> Unit = {
        val p = portfolio?.takeIf { it.id == portfolioId }
        when {
            // Add a portfolio: its name and the ways to fill it, all on this one screen.
            form == "newPortfolio" -> AddPortfolioForm(busy, message, back,
                onEnter = { name, empty ->
                    val id = StockFormat.newPortfolioId()
                    write("/api/stocks/portfolios", buildJsonObject { put("name", name); put("id", id) }, "Created $name") {
                        portfolioId = id; symbol = null; form = if (empty) "" else "addHolding"
                    }
                },
                onImportCsv = { name -> newName = name; parkedName = name; portfolioId = null; form = ""; importCsv() },
                onImportImage = { name -> newName = name; parkedName = name; portfolioId = null; form = ""; clearShots(); parked = null; shotsTarget = null; launchPicker() })
            form == "addChoice" && portfolioId != null -> AddChoiceForm(p?.name ?: "the portfolio", busy, message, back,
                onEnter = { form = "addHolding"; message = null },
                onImportCsv = { newName = null; basisMode = false; form = ""; importCsv() },
                onImportImage = { newName = null; basisMode = false; form = ""; importImage() },
                onBasisCsv = { newName = null; basisMode = true; form = ""; importCsv() },
                onBasisImage = { newName = null; basisMode = true; form = ""; importImage() })
            form == "accountSettings" && portfolioId != null -> {
                val card = info?.portfolios?.firstOrNull { it.id == portfolioId }
                AccountSettingsForm(p?.name ?: card?.name ?: "Account", p?.account ?: card?.account, busy, message, back,
                    onRetirement = { form = ""; symbol = null; portfolioId = null; tab = StocksTab.Retirement; StocksTabMemory.last = tab; message = null }) { on, level ->
                    val id = portfolioId!!
                    write("/api/stocks/portfolios/${enc(id)}/settings", buildJsonObject { put("optionsEnabled", on); put("optionsLevel", level) },
                        if (on) "Options on (level $level)" else "Options off") { form = "" }
                }
            }
            form == "rename" && p != null -> NameForm("Rename portfolio", p.name, "Rename", busy, message, back) { name ->
                write("/api/stocks/portfolios/${p.id}/rename", buildJsonObject { put("name", name) }, "Renamed to $name") { form = "" }
            }
            form == "addHolding" && portfolioId != null -> HoldingForm(vm, null, busy, message, back) { body, sym ->
                write("/api/stocks/portfolios/$portfolioId/holdings", body, "Added $sym") { form = "" }
            }
            form == "editHolding" && portfolioId != null && p?.holdings?.firstOrNull { it.symbol == symbol } != null ->
                HoldingForm(vm, p.holdings.first { it.symbol == symbol }, busy, message, back) { body, sym ->
                    val manual = p.holdings.first { it.symbol == symbol }.manual
                    write("/api/stocks/portfolios/$portfolioId/holdings/${enc(symbol!!)}/update", body, "Saved $sym") {
                        form = ""; if (manual) symbol = null // a renamed manual holding can get a new key
                    }
                }
            form == "shots" -> ShotsScreen(shots, parked?.rows?.size, busy, progress, message, back,
                onAdd = launchPicker, onRemove = { f -> if (!busy) { shots.remove(f); f.delete() } }, onRead = { readShots() })
            form == "review" && review != null -> ReviewScreen(review!!, reviewTarget, parkedName, info?.portfolios.orEmpty(), busy, message, back,
                onAddMore = { rows, dest, name ->
                    parked = review!!.copy(rows = rows); parkedDest = dest; parkedName = name
                    clearShots(); message = null; form = "shots"; launchPicker()
                },
                basisMode = basisMode,
                onMissing = { target, rows -> vm.kiosk?.stocksImportMissing(target, rows) }) { target, name, rows, replace, remove ->
                if (basisMode) {
                    val into = target ?: portfolioId ?: run { message = "Pick the portfolio to update"; return@ReviewScreen }
                    write("/api/stocks/portfolios/$into/holdings/bulk", buildJsonObject { put("mode", "basis"); put("rows", buildJsonArray { rows.forEach { add(it) } }) },
                        "Updated cost basis (shares unchanged)") { form = ""; review = null; basisMode = false; portfolioId = into; symbol = null }
                    return@ReviewScreen
                }
                val id = target ?: StockFormat.newPortfolioId()
                val body = buildJsonObject {
                    if (target == null) put("name", name) else put("mode", if (replace) "replace" else "add")
                    put("rows", buildJsonArray { rows.forEach { add(it) } })
                    // Held holdings the import left out that you ticked to remove (replace mode only).
                    if (target != null && replace && remove.isNotEmpty()) put("remove", buildJsonArray { remove.forEach { add(kotlinx.serialization.json.JsonPrimitive(it)) } })
                }
                write("/api/stocks/portfolios/$id/holdings/bulk", body, "Saved ${rows.size} holding${if (rows.size == 1) "" else "s"}") {
                    form = ""; review = null; portfolioId = id; symbol = null
                }
            }
            symbol != null && portfolioId != null -> HoldingDetail(vm, symbol!!, p?.holdings?.firstOrNull { it.symbol == symbol }, message, back,
                allValue = info?.totals?.value,
                onMonitor = { s, on ->
                    write("/api/stocks/portfolios/$portfolioId/holdings/${enc(s)}/monitor", buildJsonObject { put("monitor", on) },
                        if (on) "Monitoring $s: SideCar writes its position file and tells you in Workstream when something matters" else "Stopped monitoring $s")
                },
                onNote = { s, text ->
                    write("/api/stocks/position/${enc(s)}/note", buildJsonObject { put("text", text); put("device", "phone") }, "Note saved: the monitor will follow it")
                },
                onEdit = { form = "editHolding"; message = null },
                onScenarios = { s -> openDrill("/api/stocks/scenarios/${enc(s)}?portfolio=${enc(portfolioId!!)}") },
                onRating = { s -> openDrill(discoverPath(s)) },
                onRemove = { s -> write("/api/stocks/portfolios/$portfolioId/holdings/${enc(s)}/delete", buildJsonObject { }, "Removed $s") { symbol = null } })
            portfolioId != null -> PortfolioDetail(p, info?.portfolios?.firstOrNull { it.id == portfolioId }, message, busy, back,
                spyPct = info?.insights?.market?.spyPct ?: p?.insights?.spyPct,
                onOpen = { symbol = it; message = null },
                onAdd = { form = "addChoice"; message = null },
                onImportCsv = { basisMode = false; importCsv() }, onImportImage = { basisMode = false; importImage() },
                onRename = { form = "rename"; message = null },
                onSettings = { form = "accountSettings"; message = null },
                onDelete = { id, name -> write("/api/stocks/portfolios/$id/delete", buildJsonObject { }, "Deleted $name") { portfolioId = null } })
            else -> Text(if (info?.portfolios.isNullOrEmpty()) "Add a portfolio to start." else "Tap a portfolio to open it here.",
                Modifier.padding(24.dp), color = SideCarColors.Muted)
        }
    }

    CompositionLocalProvider(LocalReveal provides reveal) {
        // Every touch (or scroll) anywhere on Stocks restarts the 5 min while the amounts show; nothing is consumed.
        Box(Modifier.fillMaxSize().pointerInput(Unit) {
            awaitPointerEventScope { while (true) { awaitPointerEvent(PointerEventPass.Initial); lastTouch.set(System.currentTimeMillis()) } }
        }) {
            // Insights and Retirement get the whole screen; Accounts on a big tablet is list + detail side by side.
            if (twoPane && tab == StocksTab.Accounts) Row(Modifier.fillMaxSize()) {
                Box(Modifier.weight(1f)) { landing() }
                Box(Modifier.weight(1.2f).fillMaxHeight().background(SideCarColors.Panel)) { right() }
            } else if (form.isNotEmpty() || portfolioId != null) right() else landing()
            // A drill-down covers the Stocks screen until Back.
            drillPath?.let { dp ->
                DrillScreen(vm, dp, onBack = back, onOpen = { openDrill(it) },
                    onRetirement = { drillPath = null; drillStack.clear(); tab = StocksTab.Retirement; StocksTabMemory.last = tab },
                    onImportBasis = { pid -> drillPath = null; drillStack.clear(); tab = StocksTab.Accounts; StocksTabMemory.last = tab; portfolioId = pid; symbol = null; form = "addChoice"; message = "Update cost basis only: pick a cost-basis export or screenshots" })
            }
        }
    }
}

private const val REVEAL_MS = 300_000L

/** A left-out holding's name: its symbol, or for a made-up key (FI-…, CASH…, OT-…) its name. */
private fun missingLabel(m: app.sidecarmonitor.data.StMissing): String =
    if (m.symbol.startsWith("FI-") || m.symbol.startsWith("CASH") || m.symbol.startsWith("OT-")) m.name?.takeIf { it.isNotBlank() } ?: m.symbol else m.symbol

/** Whether this screen shows dollar amounts right now, and the eye's toggle. */
internal class RevealState(val on: Boolean, val toggle: () -> Unit)

internal val LocalReveal = compositionLocalOf { RevealState(false) {} }

/** An account total (all portfolios, or one portfolio's value): masked until revealed. */
@Composable
internal fun total(v: Double?): String = if (v == null) "--" else if (LocalReveal.current.on) StockFormat.money(v) else StockFormat.MASKED

/** A per-holding dollar amount (value, cost, cash, CD value): always shown. */
private fun acct(v: Double?): String = StockFormat.money(v)

/** A change or gain / loss: arrow, dollars and percent (always shown). */
private fun acctChange(v: Double?, pct: Double?): String = if (v == null) "--" else StockFormat.change(v, pct)

/** The eye: tap to show the amounts for 5 minutes (48 dp, like every touch target here). */
@Composable
internal fun EyeButton() {
    val r = LocalReveal.current
    IconButton(onClick = r.toggle, modifier = Modifier.size(48.dp)) {
        Icon(if (r.on) Icons.Filled.VisibilityOff else Icons.Filled.Visibility, if (r.on) "Hide account totals" else "Show account totals for 5 minutes",
            tint = if (r.on) SideCarColors.Amber else Color.White)
    }
}

/** The landing's header: Back, "Stocks", a compact + (Add portfolio), the eye, the tile switcher. */
@Composable
private fun StocksHeader(onBack: () -> Unit, onAdd: (() -> Unit)?) {
    Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = onBack, modifier = Modifier.size(56.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
        Text("Stocks", fontSize = 24.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
        if (onAdd != null) IconButton(onClick = onAdd, modifier = Modifier.padding(start = 4.dp).size(48.dp)) { Icon(Icons.Filled.Add, "Add portfolio") }
        Spacer(Modifier.weight(1f))
        EyeButton()
        TileSwitcherButton()
    }
}

private fun enc(s: String) = java.net.URLEncoder.encode(s, "UTF-8").replace("+", "%20")

internal fun upDown(v: Double?): Color = when {
    v == null -> SideCarColors.Muted
    v > 0 -> SideCarColors.Ok
    v < 0 -> SideCarColors.Alert
    else -> SideCarColors.Muted
}

/** A menu entry under "…": a label and what it does. */
private class MenuAction(val label: String, val danger: Boolean = false, val onClick: () -> Unit)

@Composable
private fun SubHeader(title: String, onBack: () -> Unit, menu: List<MenuAction> = emptyList()) {
    var open by remember { mutableStateOf(false) }
    Row(Modifier.fillMaxWidth().padding(8.dp), verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = onBack, modifier = Modifier.size(56.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back") }
        Text(title, Modifier.weight(1f), fontSize = 22.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        EyeButton()
        if (menu.isNotEmpty()) Box {
            IconButton(onClick = { open = true }, modifier = Modifier.size(48.dp)) { Icon(Icons.Filled.MoreVert, "Portfolio actions") }
            DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
                menu.forEach { a ->
                    DropdownMenuItem(text = { Text(a.label, fontSize = 16.sp, color = if (a.danger) SideCarColors.Alert else Color.White) },
                        onClick = { open = false; a.onClick() }, modifier = Modifier.heightIn(min = 48.dp))
                }
            }
        }
        if (!isTwoPane()) TileSwitcherButton()
    }
}

@Composable
internal fun Chip(label: String, selected: Boolean = false, color: Color = SideCarColors.Panel, enabled: Boolean = true, onClick: () -> Unit) {
    Text(label, Modifier.background(if (selected) SideCarColors.Cobalt else if (enabled) color else SideCarColors.PanelBorder)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 14.dp, vertical = 12.dp), fontSize = 15.sp,
        color = if (enabled) Color.White else SideCarColors.Muted)
}

@Composable
internal fun Note(text: String?) {
    if (text != null) Text(text, Modifier.padding(horizontal = 16.dp, vertical = 4.dp), color = SideCarColors.Amber, fontSize = 14.sp)
}

/** "as of 10:42" from the kiosk's ISO time. */
internal fun asOf(iso: String?): String? {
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
    tab: StocksTab, onTab: (StocksTab) -> Unit, refreshNote: String?, onRefreshInsights: () -> Unit, onWorkStream: (() -> Unit)?,
    concernActions: ConcernActions? = null, pitchActions: PitchActions? = null,
    onBack: () -> Unit, onRefresh: () -> Unit, onOpen: (String) -> Unit, onAdd: () -> Unit,
    retirement: @Composable () -> Unit = { RetirementTab() },
    discover: @Composable () -> Unit = {},
) {
    Column(Modifier.fillMaxSize()) {
        // The + (Add portfolio) belongs on Accounts; the eye is always there.
        StocksHeader(onBack, onAdd.takeIf { info?.available == true && tab == StocksTab.Accounts })
        StocksTabRow(tab, onTab)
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
        Spacer(Modifier.height(8.dp))
        when {
            info == null || !info.available -> {}
            tab == StocksTab.Insights -> InsightsTab(info, refreshNote, onRefreshInsights, onWorkStream, concernActions, pitchActions)
            tab == StocksTab.Retirement -> retirement()
            tab == StocksTab.Discover -> discover()
            else -> Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                info.portfolios.forEach { p -> PortfolioCard(p, p.id == selected) { onOpen(p.id) } }
                if (info.portfolios.isEmpty()) Text("No accounts yet. Tap + next to Stocks to add one: enter holdings, or import a CSV or screenshots from your broker.", color = SideCarColors.Muted)
                Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Chip("Refresh", onClick = onRefresh)
                }
                Text(listOfNotNull(info.insights.source ?: "Tradier market data", asOf(info.asOf)).joinToString(" · "), fontSize = 12.sp, color = SideCarColors.Muted)
                Spacer(Modifier.heightIn(min = 96.dp)) // room above the mic button
            }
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
                Text(if (p.priced > 0) total(p.value) else "--", fontSize = 22.sp)
                Text(acctChange(p.dayChange.takeIf { p.priced > 0 }, p.dayChangePct), color = if (selected) Color.White else upDown(p.dayChange), fontSize = 14.sp)
                if (p.gain != null) Text("Gain " + acctChange(p.gain, p.gainPct), color = if (selected) Color.White else upDown(p.gain), fontSize = 13.sp)
            }
            // The portfolio's value line is an account total: drawn only while revealed.
            val line = p.sparkline.filterNotNull()
            if (line.size >= 2 && LocalReveal.current.on) StockLine(line, if (line.last() >= line.first()) SideCarColors.Ok else SideCarColors.Alert, Modifier.width(120.dp).height(56.dp))
        }
        Text("${p.holdingsCount} holding${if (p.holdingsCount == 1) "" else "s"}" +
            (if (p.topMovers.isNotEmpty()) " · " + p.topMovers.joinToString("  ") { "${it.symbol} ${StockFormat.pct(it.changePct)}" } else ""),
            fontSize = 13.sp, color = if (selected) Color.White else SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun PortfolioDetail(
    p: StPortfolio?, card: StPortfolioCard?, message: String?, busy: Boolean, onBack: () -> Unit, spyPct: Double?,
    onOpen: (String) -> Unit, onAdd: () -> Unit, onImportCsv: () -> Unit, onImportImage: () -> Unit,
    onRename: () -> Unit, onDelete: (String, String) -> Unit, onSettings: () -> Unit = {},
) {
    var sort by rememberSaveable { mutableStateOf("value") }
    var confirmDelete by remember { mutableStateOf(false) }
    // Every portfolio action is under "…" in the header (touch-sized items); Delete still asks first.
    val menu = if (busy) emptyList() else listOf(
        MenuAction("Add holding", onClick = onAdd),
        MenuAction("Import CSV", onClick = onImportCsv),
        MenuAction("From screenshots", onClick = onImportImage),
        MenuAction("Rename", onClick = onRename),
        MenuAction("Account settings", onClick = onSettings),
        MenuAction("Delete portfolio", danger = true) { confirmDelete = true },
    )
    Column(Modifier.fillMaxSize()) {
        SubHeader(p?.name ?: card?.name ?: "Portfolio", onBack, if (p != null) menu else emptyList())
        Note(message)
        if (busy) Note("Working…")
        if (p == null) { Text("Loading the account…", Modifier.padding(16.dp), color = SideCarColors.Muted); return@Column }
        // Drilled down: insights shrink to one line (today vs the S&P, this account's day and unrealized G/L).
        AccountStrip(p, spyPct)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp).padding(top = 8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            AccountSummary(p)
            p.concentration.forEach { Text("⚠ ${it.symbol} is ${StockFormat.weight(it.weight, 0)} of this account", fontSize = 14.sp, color = SideCarColors.Amber) }
            LargeFundNotes(p.largeFunds, ofThisAccount = true)
            val line = p.sparkline.filterNotNull()
            if (line.size >= 2 && LocalReveal.current.on) StockLine(line, if (line.last() >= line.first()) SideCarColors.Ok else SideCarColors.Alert, Modifier.fillMaxWidth().height(80.dp))
            val yields = p.insights?.income?.holdings.orEmpty().associateBy { it.symbol }
            Text("Holdings (${p.holdings.size})", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("value" to "Market value", "day" to "Day %", "gain" to "G/L %", "gaind" to "G/L $", "cost" to "Cost basis", "weight" to "Weight",
                    "yield" to "Yield", "rating" to "Rating", "symbol" to "Symbol").forEach { (k, label) -> Chip(label, sort == k) { sort = k } }
            }
            val holdings = when (sort) {
                "day" -> p.holdings.sortedByDescending { it.changePct ?: Double.NEGATIVE_INFINITY }
                "gain" -> p.holdings.sortedByDescending { it.gainPct ?: Double.NEGATIVE_INFINITY }
                "gaind" -> p.holdings.sortedByDescending { it.gain ?: Double.NEGATIVE_INFINITY }
                "cost" -> p.holdings.sortedByDescending { it.costBasis ?: -1.0 }
                "weight" -> p.holdings.sortedByDescending { it.weight ?: -1.0 }
                "yield" -> p.holdings.sortedByDescending { yields[it.symbol]?.yieldPct ?: -1.0 }
                "symbol" -> p.holdings.sortedBy { it.symbol }
                "rating" -> p.holdings.sortedByDescending { it.rating?.score ?: Double.NEGATIVE_INFINITY }
                else -> p.holdings.sortedByDescending { it.value ?: -1.0 }
            }
            if (holdings.isEmpty()) {
                Text("No holdings yet. Add them by hand, or import a CSV or screenshots from your broker.", color = SideCarColors.Muted)
                Chip("+ Add holdings", color = SideCarColors.Cobalt, enabled = !busy, onClick = onAdd)
            }
            holdings.forEach { h -> HoldingRow(h, yields[h.symbol]?.yieldPct) { onOpen(h.symbol) } }
            AccountPanels(p, onOpen)
            Text(listOfNotNull("Tradier market data", asOf(p.asOf), p.problem).joinToString(" · "), fontSize = 12.sp, color = SideCarColors.Muted)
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

/** A holding: symbol + name and kind badge; shares × price; market value, day %, weight; cost basis, unrealized G/L, yield. */
@Composable
private fun HoldingRow(h: StHolding, yieldPct: Double?, onClick: () -> Unit) {
    Column(Modifier.fillMaxWidth().heightIn(min = 64.dp).background(SideCarColors.Panel).clickable(onClick = onClick).padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(2.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(h.title + if (h.monitor) "  ◉" else "", Modifier.weight(1f), fontSize = 16.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (h.kind != "stock") Text(StockFormat.kindLabel(h.kind), Modifier.background(SideCarColors.PanelBorder).padding(horizontal = 6.dp, vertical = 2.dp), fontSize = 11.sp, color = SideCarColors.Muted)
            h.rating?.let { r ->
                RatingChip(r.rating, small = true)
                r.wasNote?.let { Text(it, fontSize = 11.sp, color = SideCarColors.Muted, maxLines = 1) }
            }
            NumText(acct(h.value), size = 16.sp, weight = FontWeight.SemiBold)
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            val left = if (h.manual) StockFormat.manualLine(h)
                else listOfNotNull(h.description, "${StockFormat.shares(h.shares)} × ${StockFormat.money(h.last)}").joinToString(" · ")
            Text(left, Modifier.weight(1f), fontSize = 13.sp, color = if (h.matured) SideCarColors.Amber else SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (!h.manual) NumText(StockFormat.arrowPct(h.changePct), size = 13.sp, color = upDown(h.changePct))
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            NumText(listOfNotNull("Wt " + StockFormat.weight(h.weight), h.costBasis?.let { "Cost " + StockFormat.whole(it) }, yieldPct?.let { "Yld " + StockFormat.weight(it, 2) }).joinToString("  "),
                Modifier.weight(1f), size = 12.sp, color = SideCarColors.Muted, align = TextAlign.Start)
            if (h.gain != null) NumText("G/L " + StockFormat.signedWhole(h.gain) + " (" + StockFormat.pct(h.gainPct) + ")", size = 12.sp, color = upDown(h.gain))
        }
    }
}

@Composable
private fun HoldingDetail(
    vm: AppViewModel, symbol: String, held: StHolding?, message: String?, onBack: () -> Unit, allValue: Double?,
    onMonitor: (String, Boolean) -> Unit, onNote: (String, String) -> Unit,
    onEdit: () -> Unit, onRemove: (String) -> Unit, onScenarios: (String) -> Unit = {}, onRating: (String) -> Unit = {},
) {
    if (held != null && held.manual) {
        ManualHoldingDetail(held, message, onBack, onEdit, onRemove) {
            if (held.kind == "fixed") MonitorSection(vm, held, onMonitor, onNote)
        }
        return
    }
    var range by rememberSaveable { mutableStateOf("1m") }
    var quote by remember(symbol) { mutableStateOf<StQuoteInfo?>(null) }
    var chart by remember(symbol) { mutableStateOf<StChart?>(null) }
    var loadingChart by remember { mutableStateOf(false) }
    var confirmRemove by remember { mutableStateOf(false) }
    var stats by remember(symbol) { mutableStateOf<StStats?>(null) }
    LaunchedEffect(symbol) { quote = vm.kiosk?.stocksQuote(symbol) }
    LaunchedEffect(symbol) { stats = vm.kiosk?.stocksStats(symbol) }
    LaunchedEffect(symbol, range) { loadingChart = true; chart = vm.kiosk?.stocksChart(symbol, range); loadingChart = false }
    val q = quote?.quote
    Column(Modifier.fillMaxSize()) {
        SubHeader(symbol, onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(listOfNotNull(q?.description ?: held?.description, stats?.sector, q?.exchange?.takeIf { it.isNotBlank() }).joinToString(" · "), fontSize = 15.sp, color = SideCarColors.Muted)
            NumText(StockFormat.money(q?.last ?: held?.last), size = 30.sp, weight = FontWeight.SemiBold, align = TextAlign.Start)
            val change = q?.change ?: held?.change
            val pct = q?.changePct ?: held?.changePct
            NumText(StockFormat.change(change, pct) + " today", color = upDown(change), size = 16.sp, align = TextAlign.Start)
            if (held != null) Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                Chip("Scenarios: exit · trim · hold · add · double", color = SideCarColors.Cobalt) { onScenarios(symbol) }
                held.riskShare?.let { rs -> Text("${"%.1f".format(rs)}% of the risk", fontSize = 13.sp,
                    color = if (rs >= 8 && rs >= 2 * (held.weight ?: 0.0)) SideCarColors.Amber else SideCarColors.Muted) }
            }
            held?.rating?.let { r ->
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Chip("SideCar Rating: " + (r.rating?.takeIf { it.isNotBlank() && it != "Not rated" } ?: "Not rated yet"), color = SideCarColors.Steel) { onRating(symbol) }
                    r.wasNote?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Muted) }
                }
                r.why?.takeIf { it.isNotBlank() }?.let { Text(it, fontSize = 13.sp, color = SideCarColors.Muted, lineHeight = 18.sp) }
            }
            if (quote != null && q == null) Note(quote?.error ?: "No quote")

            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("1d" to "1D", "1m" to "1M", "1y" to "1Y", "5y" to "5Y").forEach { (k, label) -> Chip(label, range == k) { range = k } }
            }
            val pts = chart?.points.orEmpty()
            Box(Modifier.fillMaxWidth().height(240.dp).background(SideCarColors.Background).padding(8.dp)) {
                if (pts.size >= 2) InteractiveChart(pts, chart?.prevClose ?: q?.prevClose, held?.costPerShare, range, Modifier.fillMaxSize())
                else Text(if (loadingChart) "Loading the chart…" else chart?.problem ?: "No chart data for this range", Modifier.align(Alignment.Center), color = SideCarColors.Muted)
            }

            if (q != null) {
                Stat("Day range", "${StockFormat.num(q.low)} – ${StockFormat.num(q.high)}")
                Stat("Open / previous close", "${StockFormat.num(q.open)} / ${StockFormat.num(q.prevClose)}")
                Stat("Volume (avg)", "${StockFormat.volume(q.volume)} (${StockFormat.volume(q.averageVolume)})")
                if (q.bid != null || q.ask != null) Stat("Bid / ask", "${StockFormat.num(q.bid)} / ${StockFormat.num(q.ask)}")
            }
            KeyStats(stats, q)

            if (held != null) {
                PositionCard(held, held.value?.let { v -> allValue?.takeIf { it > 0 }?.let { v / it * 100 } })
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Chip("Edit", color = SideCarColors.Cobalt, onClick = onEdit)
                    Chip("Remove", color = SideCarColors.Crimson) { confirmRemove = true }
                }
                MonitorSection(vm, held, onMonitor, onNote)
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

/** Cash, a CD / bond or other: no quote or chart; the price you or the import set ("as of"), maturity and rate. */
@Composable
private fun ManualHoldingDetail(h: StHolding, message: String?, onBack: () -> Unit, onEdit: () -> Unit, onRemove: (String) -> Unit,
                                extra: @Composable () -> Unit = {}) {
    var confirmRemove by remember { mutableStateOf(false) }
    Column(Modifier.fillMaxSize()) {
        SubHeader(h.title, onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(StockFormat.manualLine(h), fontSize = 14.sp, color = SideCarColors.Muted)
            if (h.matured) Text("⚠ ${h.maturityNote ?: "Matured — update or remove"}", fontSize = 16.sp, color = SideCarColors.Amber, fontWeight = FontWeight.SemiBold)
            Text("Market value", fontSize = 12.sp, color = SideCarColors.Muted)
            NumText(acct(h.value), size = 30.sp, weight = FontWeight.SemiBold, align = TextAlign.Start)
            when (h.kind) {
                "cash" -> {
                    Stat("Amount", acct(h.value))
                    // Its interest rate as set (and when), else what the cash findings assume or "Not set".
                    val asOf = h.rateAsOf?.let { runCatching { java.time.LocalDate.parse(it).format(java.time.format.DateTimeFormatter.ofPattern("MMM d", java.util.Locale.US)) }.getOrNull() }
                    Stat("Interest", StockFormat.apy(h.rate)?.let { it + (asOf?.let { d -> " · as of $d" } ?: "") }
                        ?: when {
                            h.rateNote == "money-market fund" -> "Money-market fund"
                            h.rateNote?.endsWith("assumed") == true -> "Not set (sweep: ~0.5% assumed)"
                            else -> "Not set"
                        })
                    h.rate?.takeIf { it > 0 }?.let { r -> Stat("Interest a year", acct((h.value ?: h.shares) * r / 100)) }
                }
                "fixed" -> {
                    Stat("Face value", acct(h.faceValue ?: h.shares))
                    Stat("Price", h.price?.let { StockFormat.par(it) } ?: "Not set")
                    // Cost is stored per $1 of face: shown as % of par like the price ("99.50% of par").
                    Stat("Average cost", h.costPerShare?.let { StockFormat.parCost(it) } ?: "Not known")
                    Stat("Rate", h.rate?.let { "${StockFormat.shares(it)}%" } ?: "--")
                    Stat("Maturity", h.maturity ?: "--")
                    if (!h.matured && h.maturityNote != null) Stat("", h.maturityNote)
                    if (h.costBasis != null) Stat("Cost basis", acct(h.costBasis))
                    if (h.gain != null) Stat("Unrealized G/L", acctChange(h.gain, h.gainPct), upDown(h.gain))
                    h.rate?.let { r -> Stat("Annual coupon", StockFormat.money((h.faceValue ?: h.shares) * r / 100)) }
                    if (!h.symbol.startsWith("FI-")) Stat("CUSIP", h.symbol)
                }
                else -> {
                    Stat("Shares", StockFormat.shares(h.shares))
                    Stat("Price", h.price?.let { StockFormat.money(it) } ?: "Not set")
                    Stat("Average cost", h.costPerShare?.let { StockFormat.money(it) } ?: "Not known")
                    if (h.gain != null) Stat("Unrealized G/L", acctChange(h.gain, h.gainPct), upDown(h.gain))
                }
            }
            if (h.weight != null) Stat("Weight", "%.1f%%".format(h.weight))
            if (!h.note.isNullOrBlank()) Stat("Note", h.note)
            Text("No day change: the price is what you or the import set. Update it when your statement changes.", fontSize = 13.sp, color = SideCarColors.Muted)
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                Chip(if (h.kind == "cash") "Edit amount / rate" else "Edit price / value", color = SideCarColors.Cobalt, onClick = onEdit)
                Chip("Remove", color = SideCarColors.Crimson) { confirmRemove = true }
            }
            extra()
            Spacer(Modifier.heightIn(min = 96.dp))
        }
    }
    if (confirmRemove) AlertDialog(
        onDismissRequest = { confirmRemove = false },
        title = { Text("Remove ${h.title}?") },
        text = { Text("It's removed from this portfolio in SideCar (nothing changes at your broker).") },
        confirmButton = { TextButton(onClick = { confirmRemove = false; onRemove(h.symbol) }) { Text("Remove") } },
        dismissButton = { TextButton(onClick = { confirmRemove = false }) { Text("Cancel") } },
        containerColor = SideCarColors.Panel,
    )
}

/** The Monitor switch and, when on, the position file (thesis, key dates, your notes, recent looks) with Add a note. */
@Composable
private fun MonitorSection(vm: AppViewModel, h: StHolding, onMonitor: (String, Boolean) -> Unit, onNote: (String, String) -> Unit) {
    var file by remember(h.symbol, h.monitor) { mutableStateOf<StPositionFile?>(null) }
    var loaded by remember(h.symbol, h.monitor) { mutableStateOf(false) }
    var noteOpen by remember { mutableStateOf(false) }
    var noteText by rememberSaveable(h.symbol) { mutableStateOf("") }
    LaunchedEffect(h.symbol, h.monitor) { if (h.monitor) { file = vm.kiosk?.stocksPosition(h.symbol); loaded = true } }
    Column(Modifier.fillMaxWidth().padding(top = 12.dp).background(SideCarColors.Panel).padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text("Monitor", fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                Text(if (h.monitor) "On: watching this position" else "Off", fontSize = 13.sp, color = SideCarColors.Muted)
            }
            Switch(checked = h.monitor, enabled = h.canMonitor || h.monitor, onCheckedChange = { onMonitor(h.symbol, it) })
        }
        if (!h.monitor) {
            Text(if (h.kind == "fixed") "Turn on for maturity reminders and a place in the weekly portfolio note."
                 else "Turn on and SideCar watches it like a portfolio manager: unusual moves for this stock, filings, earnings and key dates, with advice in Workstream only when it matters.",
                fontSize = 13.sp, color = SideCarColors.Muted)
            return@Column
        }
        val f = file
        when {
            !loaded -> Text("Loading the position file…", fontSize = 13.sp, color = SideCarColors.Muted)
            f == null -> Text("Couldn't load the position file.", fontSize = 13.sp, color = SideCarColors.Muted)
            !f.exists -> Text(if (h.kind == "fixed") "Watching the maturity date." else "The position file is being written (the monitor's next turn).", fontSize = 13.sp, color = SideCarColors.Muted)
            else -> {
                @Composable fun Section(title: String, text: String) {
                    if (text.isBlank()) return
                    Text(title, fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                    Text(text, fontSize = 14.sp)
                }
                if (f.userNotes.isNotEmpty()) {
                    Text("Your notes (the monitor follows these)", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                    f.userNotes.asReversed().take(6).forEach { n -> Text("${n.at.take(10)}: ${n.text}", fontSize = 14.sp, color = SideCarColors.Amber) }
                }
                Section("Thesis", f.thesis)
                Section("What matters", f.whatMatters)
                Section("What would change the view", f.whatWouldChange)
                Section("Key dates", f.keyDates.joinToString("\n") { if (it.date.isNotBlank()) "${it.date}: ${it.what}" else it.what })
                Section("Levels", f.levels)
                Section("Sensitivity", java.math.BigDecimal(f.sensitivity).setScale(2, java.math.RoundingMode.HALF_UP).stripTrailingZeros().toPlainString() + if (f.sensitivityWhy.isNotBlank()) " · ${f.sensitivityWhy}" else "")
                Section("Next check", f.nextCheck)
                f.lastReviewed?.let { Text("Last reviewed ${it.take(16).replace('T', ' ')}" + if (f.reviewed.isNotBlank()) ": ${f.reviewed}" else "", fontSize = 12.sp, color = SideCarColors.Muted) }
                if (f.log.isNotEmpty()) {
                    Text("Recent looks", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
                    f.log.take(5).forEach { l ->
                        Text("${l.at.take(16).replace('T', ' ')} · ${l.reason}" + (if (l.published != "none") " · sent ${l.published}" else "") + ": ${l.summary}", fontSize = 12.sp, color = SideCarColors.Muted)
                    }
                }
            }
        }
        Chip("Add a note", color = SideCarColors.Cobalt) { noteOpen = true }
    }
    if (noteOpen) AlertDialog(
        onDismissRequest = { noteOpen = false },
        title = { Text("Note for the ${h.title} monitor") },
        text = {
            OutlinedTextField(noteText, { noteText = it }, Modifier.fillMaxWidth(), minLines = 2,
                placeholder = { Text("e.g. I hold it for the dividend") })
        },
        confirmButton = { TextButton(enabled = noteText.isNotBlank(), onClick = { noteOpen = false; onNote(h.symbol, noteText.trim()); noteText = "" }) { Text("Save note") } },
        dismissButton = { TextButton(onClick = { noteOpen = false }) { Text("Cancel") } },
        containerColor = SideCarColors.Panel,
    )
}

/** Add a portfolio: its name and every way to fill it on this one screen. */
@Composable
private fun AddPortfolioForm(busy: Boolean, message: String?, onBack: () -> Unit,
                             onEnter: (name: String, empty: Boolean) -> Unit, onImportCsv: (String) -> Unit, onImportImage: (String) -> Unit) {
    var name by rememberSaveable { mutableStateOf("") }
    val n = name.trim().ifEmpty { "Portfolio" }
    Column(Modifier.fillMaxSize()) {
        SubHeader("Add portfolio", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            OutlinedTextField(name, { name = it.take(60) }, Modifier.fillMaxWidth(), label = { Text("Name (e.g. Brokerage, Roth IRA)") }, singleLine = true)
            Text("Then", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            BigChoice("Enter holdings", "Stocks, ETFs, cash, CDs and bonds, or anything with a price", SideCarColors.Cobalt, !busy) { onEnter(n, false) }
            BigChoice("Import CSV", "A positions file from Fidelity, Schwab, Vanguard or any broker", SideCarColors.Panel, !busy) { onImportCsv(n) }
            BigChoice("From screenshots", "Pictures of your holdings list, several for a long one", SideCarColors.Panel, !busy) { onImportImage(n) }
            BigChoice("Create it empty", null, SideCarColors.Panel, !busy) { onEnter(n, true) }
        }
    }
}

/** Add inside a portfolio: enter a holding, import a CSV, or read screenshots. */
@Composable
private fun AddChoiceForm(name: String, busy: Boolean, message: String?, onBack: () -> Unit,
                          onEnter: () -> Unit, onImportCsv: () -> Unit, onImportImage: () -> Unit,
                          onBasisCsv: () -> Unit = {}, onBasisImage: () -> Unit = {}) {
    Column(Modifier.fillMaxSize()) {
        SubHeader("Add to $name", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            BigChoice("Enter a holding", "A stock or ETF, cash, a CD or bond, or anything with a price", SideCarColors.Cobalt, !busy, onEnter)
            BigChoice("Import CSV", "A positions file from your broker", SideCarColors.Panel, !busy, onImportCsv)
            BigChoice("From screenshots", "Pictures of your holdings list", SideCarColors.Panel, !busy, onImportImage)
            Text("Update cost basis only (shares never change)", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            BigChoice("Cost basis from a file", "A cost-basis, lot-detail or unrealized gain/loss export (CSV)", SideCarColors.Panel, !busy, onBasisCsv)
            BigChoice("Cost basis from screenshots", "Pictures of your broker's cost-basis page", SideCarColors.Panel, !busy, onBasisImage)
        }
    }
}

@Composable
private fun BigChoice(title: String, detail: String?, color: Color, enabled: Boolean, onClick: () -> Unit) {
    Column(Modifier.fillMaxWidth().heightIn(min = 56.dp).background(if (enabled) color else SideCarColors.PanelBorder)
        .clickable(enabled = enabled, onClick = onClick).padding(horizontal = 16.dp, vertical = 12.dp)) {
        Text(title, fontSize = 17.sp, fontWeight = FontWeight.SemiBold)
        if (detail != null) Text(detail, fontSize = 13.sp, color = if (color == SideCarColors.Cobalt) Color.White else SideCarColors.Muted)
    }
}

@Composable
internal fun Stat(label: String, value: String, color: Color = Color.White) {
    Row(Modifier.fillMaxWidth().padding(vertical = 2.dp)) {
        Text(label, Modifier.weight(1f), fontSize = 14.sp, color = SideCarColors.Muted)
        Text(value, fontSize = 15.sp, color = color)
    }
}

/** The options approval levels as brokers grant them (each includes the ones above it). */
private val OPTION_LEVELS = listOf(
    1 to "Covered calls & cash-secured puts",
    2 to "+ Long calls / puts",
    3 to "+ Spreads",
    4 to "+ Naked",
)

/**
 * An account's settings: options trading on / off and the approval level (used by the weekly options ideas), with the
 * owner and tax type from Retirement shown read-only ("Set in Retirement" when it isn't tagged there).
 */
@Composable
private fun AccountSettingsForm(name: String, account: app.sidecarmonitor.data.StAccountSettings?, busy: Boolean, message: String?, onBack: () -> Unit,
                                onRetirement: () -> Unit, onSave: (enabled: Boolean, level: Int) -> Unit) {
    var enabled by rememberSaveable(account?.optionsEnabled) { mutableStateOf(account?.optionsEnabled ?: false) }
    var level by rememberSaveable(account?.optionsLevel) { mutableStateOf((account?.optionsLevel ?: 1).coerceIn(1, 4)) }
    Column(Modifier.fillMaxSize()) {
        SubHeader("Account settings", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text(name, fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
            if (account == null) Text("This kiosk doesn't have account settings yet (it needs an update).", fontSize = 14.sp, color = SideCarColors.Muted)
            Row(Modifier.fillMaxWidth().heightIn(min = 56.dp).background(SideCarColors.Panel).clickable(enabled = !busy) { enabled = !enabled }.padding(horizontal = 16.dp),
                verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Options trading enabled", fontSize = 16.sp)
                    Text("Weekly options ideas only use accounts with this on", fontSize = 13.sp, color = SideCarColors.Muted)
                }
                Switch(checked = enabled, onCheckedChange = { enabled = it }, enabled = !busy)
            }
            Text("Approval level", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            OPTION_LEVELS.forEach { (n, label) ->
                Row(Modifier.fillMaxWidth().heightIn(min = 52.dp).background(SideCarColors.Panel).clickable(enabled = enabled && !busy) { level = n }.padding(horizontal = 8.dp),
                    verticalAlignment = Alignment.CenterVertically) {
                    androidx.compose.material3.RadioButton(selected = level == n, onClick = { level = n }, enabled = enabled && !busy)
                    Text("Level $n · $label", fontSize = 15.sp, color = if (enabled) Color.White else SideCarColors.Muted)
                }
            }
            Text("From Retirement", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold, modifier = Modifier.padding(top = 4.dp))
            Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(horizontal = 16.dp, vertical = 10.dp)) {
                Stat("Owner", account?.owner ?: "--")
                Stat("Tax type", account?.taxLabel ?: account?.taxType ?: "--")
            }
            if (account != null && !account.tagged) BigChoice("Not tagged — Set in Retirement", "Owner and tax type come from the Retirement tab", SideCarColors.Panel, true, onRetirement)
            if (account?.employerPlan == true) Text("401(k)-style account: skipped by weekly pitches", fontSize = 13.sp, color = SideCarColors.Muted)
            Chip(if (busy) "Saving…" else "Save", color = SideCarColors.Cobalt, enabled = !busy && account != null) { onSave(enabled, level) }
            Text("SideCar never trades: options ideas are suggestions in Workstream.", fontSize = 12.sp, color = SideCarColors.Muted)
        }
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

/**
 * Add (no [existing]) or edit a holding of any kind: Stock / ETF (symbol search as you type; the kiosk refuses one that
 * doesn't quote), Cash (name, amount), CD / Bond (name, CUSIP, face value, price % of par or value, rate, maturity,
 * total cost) or Other (symbol or name, shares, price per share or value, cost). Manual prices are "as of" today.
 */
@Composable
private fun HoldingForm(vm: AppViewModel, existing: StHolding?, busy: Boolean, message: String?, onBack: () -> Unit,
                        onSave: (kotlinx.serialization.json.JsonObject, String) -> Unit) {
    val madeUpKey = existing != null && existing.manual && (existing.symbol.startsWith("FI-") || existing.symbol.startsWith("OT-") || existing.symbol.startsWith("CASH"))
    var kind by rememberSaveable { mutableStateOf(existing?.kind ?: "stock") }
    var sym by rememberSaveable { mutableStateOf(if (madeUpKey) "" else existing?.symbol ?: "") }
    var name by rememberSaveable { mutableStateOf(existing?.name ?: "") }
    var shares by rememberSaveable { mutableStateOf(existing?.takeIf { it.kind == "stock" || it.kind == "other" }?.shares?.let { StockFormat.shares(it) } ?: "") }
    var amount by rememberSaveable { mutableStateOf(existing?.takeIf { it.kind == "cash" }?.shares?.let { StockFormat.shares(it) } ?: "") }
    var face by rememberSaveable { mutableStateOf(existing?.takeIf { it.kind == "fixed" }?.shares?.let { StockFormat.shares(it) } ?: "") }
    var price by rememberSaveable { mutableStateOf(existing?.price?.let { StockFormat.shares(it) } ?: "") }
    var value by rememberSaveable { mutableStateOf("") }
    var cost by rememberSaveable { mutableStateOf(existing?.takeIf { it.kind != "fixed" }?.costPerShare?.let { StockFormat.shares(it) } ?: "") }
    var total by rememberSaveable { mutableStateOf(existing?.takeIf { it.kind == "fixed" }?.costBasis?.let { StockFormat.shares(it) } ?: "") }
    var rate by rememberSaveable { mutableStateOf(existing?.rate?.let { StockFormat.shares(it) } ?: "") }
    var pays by rememberSaveable { mutableStateOf(existing?.couponFrequency ?: "") }
    var maturity by rememberSaveable { mutableStateOf(existing?.maturity ?: "") }
    var acquired by rememberSaveable { mutableStateOf(existing?.acquired ?: "") }
    var results by remember { mutableStateOf<List<StSecurity>>(emptyList()) }
    var lookupNote by remember { mutableStateOf<String?>(null) }
    var picked by remember { mutableStateOf(existing != null) }
    if (existing == null && kind == "stock") LaunchedEffect(sym) {
        if (picked || sym.isBlank()) { results = emptyList(); return@LaunchedEffect }
        delay(350)
        val r = vm.kiosk?.stocksLookup(sym.trim())
        results = r?.results.orEmpty(); lookupNote = r?.error
    }
    fun num(s: String) = if (s.isBlank()) null else StockFormat.parse(s)
    fun okNum(s: String) = s.isBlank() || (StockFormat.parse(s) ?: -1.0) >= 0
    fun okDate(s: String) = s.isBlank() || runCatching { java.time.LocalDate.parse(s.trim()) }.isSuccess
    val numbersOk = listOf(shares, amount, face, price, value, cost, total, rate).all(::okNum) && okDate(acquired) && okDate(maturity)
    val valid = numbersOk && when (kind) {
        "cash" -> (num(amount) ?: 0.0) > 0 && (num(rate) ?: 0.0) <= 25
        "fixed" -> (num(face) ?: 0.0) > 0 && (sym.isNotBlank() || name.isNotBlank()) && (existing != null || num(price) != null || num(value) != null)
        "other" -> (num(shares) ?: 0.0) > 0 && (sym.isNotBlank() || name.isNotBlank()) && (existing != null || num(price) != null || num(value) != null)
        else -> sym.isNotBlank() && (num(shares) ?: 0.0) > 0
    }
    @Composable
    fun Field(v: String, set: (String) -> Unit, label: String, number: Boolean = true, error: Boolean = false) =
        OutlinedTextField(v, set, Modifier.fillMaxWidth(), label = { Text(label) }, singleLine = true, isError = error,
            keyboardOptions = if (number) KeyboardOptions(keyboardType = KeyboardType.Decimal) else KeyboardOptions.Default)
    Column(Modifier.fillMaxSize()) {
        SubHeader(if (existing == null) "Add holding" else "Edit ${existing.title}", onBack)
        Note(message)
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("What is it?", fontSize = 13.sp, color = SideCarColors.Muted, fontWeight = FontWeight.SemiBold)
            Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("stock" to "Stock / ETF", "cash" to "Cash", "fixed" to "CD / Bond", "other" to "Other").forEach { (k, label) -> Chip(label, kind == k) { kind = k } }
            }
            when (kind) {
                "cash" -> {
                    Field(name, { name = it.take(120) }, "Name (e.g. Cash, Sweep, SPAXX)", number = false)
                    Field(amount, { amount = it }, "Amount")
                    Field(rate, { rate = it }, "Interest rate, APY % (optional)", error = (num(rate) ?: 0.0) > 25)
                    Text("Cash, core cash, sweep, savings or a money market fund: the amount, as of today, and its interest rate from your statement if you know it (the cash findings use it).",
                        fontSize = 13.sp, color = SideCarColors.Muted)
                }
                "fixed" -> {
                    Field(name, { name = it.take(120) }, "Name (e.g. Bank of X CD 4.5% 03/15/2027)", number = false)
                    Field(sym, { sym = it.uppercase().take(15) }, "CUSIP (optional)", number = false)
                    Field(face, { face = it }, "Face value")
                    Field(price, { price = it }, "Price (% of par, e.g. 99.85)")
                    Field(value, { value = it }, "Or current value")
                    Field(rate, { rate = it }, "Rate % (optional)")
                    Field(maturity, { maturity = it }, "Maturity, YYYY-MM-DD", number = false, error = !okDate(maturity))
                    Text("Pays interest", fontSize = 13.sp, color = SideCarColors.Muted)
                    Row(Modifier.horizontalScroll(rememberScrollState()), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        listOf("" to "Auto (by term)", "monthly" to "Monthly", "quarterly" to "Quarterly", "semiannual" to "Semiannual", "annual" to "Annual", "maturity" to "At maturity")
                            .forEach { (id, label) -> Chip(label, pays == id, color = if (pays == id) SideCarColors.Cobalt else SideCarColors.Panel) { pays = id } }
                    }
                    Field(total, { total = it }, "Total cost (optional)")
                    Text("Value = face × price / 100. Past its maturity it's flagged so you can update or remove it.", fontSize = 13.sp, color = SideCarColors.Muted)
                }
                "other" -> {
                    Field(sym, { sym = it.uppercase().take(15) }, "Symbol (optional, e.g. VTSAX)", number = false)
                    Field(name, { name = it.take(120) }, "Name", number = false)
                    Field(shares, { shares = it }, "Shares")
                    Field(price, { price = it }, "Price per share")
                    Field(value, { value = it }, "Or current value")
                    Field(cost, { cost = it }, "Cost per share (optional)")
                    Field(acquired, { acquired = it }, "Acquired, YYYY-MM-DD (optional)", number = false, error = !okDate(acquired))
                    Text("For anything that doesn't quote (mutual funds, say): shares × your price, as of today.", fontSize = 13.sp, color = SideCarColors.Muted)
                }
                else -> {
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
                    Field(shares, { shares = it }, "Shares")
                    Field(cost, { cost = it }, "Cost per share (optional)")
                    Field(acquired, { acquired = it }, "Acquired, YYYY-MM-DD (optional)", number = false, error = !okDate(acquired))
                    Text("A new symbol is checked on the kiosk: one that doesn't quote is refused (pick Other for mutual funds).", fontSize = 13.sp, color = SideCarColors.Muted)
                }
            }
            Chip("Save", color = SideCarColors.Cobalt, enabled = valid && !busy) {
                val keepKey = if (existing != null && madeUpKey && sym.isBlank()) existing.symbol else null
                val body = buildJsonObject {
                    put("kind", kind)
                    when (kind) {
                        "cash" -> {
                            put("amount", num(amount)!!)
                            put("name", name.trim().ifEmpty { "Cash" })
                            put("rate", num(rate))
                            existing?.let { put("symbol", it.symbol) }
                        }
                        "fixed" -> {
                            put("faceValue", num(face)!!)
                            num(price)?.let { put("price", it) }
                            num(value)?.let { put("value", it) }
                            if (name.isNotBlank()) put("name", name.trim()) else put("name", JsonNull)
                            put("rate", num(rate))
                            if (maturity.isNotBlank()) put("maturity", maturity.trim()) else put("maturity", JsonNull)
                            put("couponFrequency", pays)
                            num(total)?.let { put("totalCost", it) }
                            (sym.trim().ifEmpty { keepKey })?.let { put("symbol", it) }
                        }
                        "other" -> {
                            put("shares", num(shares)!!)
                            num(price)?.let { put("price", it) }
                            num(value)?.let { put("value", it) }
                            if (name.isNotBlank()) put("name", name.trim()) else put("name", JsonNull)
                            put("costPerShare", num(cost))
                            if (acquired.isNotBlank()) put("acquired", acquired.trim()) else put("acquired", JsonNull)
                            (sym.trim().ifEmpty { keepKey })?.let { put("symbol", it) }
                        }
                        else -> {
                            put("symbol", sym.trim())
                            put("shares", num(shares)!!)
                            put("costPerShare", num(cost))
                            if (acquired.isNotBlank()) put("acquired", acquired.trim()) else put("acquired", JsonNull)
                        }
                    }
                }
                val label = when (kind) { "cash" -> name.trim().ifEmpty { "Cash" }; "stock" -> sym.trim(); else -> sym.trim().ifEmpty { name.trim() } }
                onSave(body, label)
            }
        }
    }
}

private const val MAX_SHOTS = 10

private class EditRow(val original: app.sidecarmonitor.data.StReviewRow) {
    var include by mutableStateOf(original.include)
    var kind by mutableStateOf(original.kind.ifBlank { if (original.isCash) "cash" else "stock" })
    var symbol by mutableStateOf(original.symbol)
    var shares by mutableStateOf(original.shares?.let { StockFormat.shares(it) } ?: "")
    var cost by mutableStateOf(original.costPerShare?.let { StockFormat.shares(it) } ?: "")
    var price by mutableStateOf(original.price?.takeIf { original.kind == "fixed" || original.kind == "other" }?.let { StockFormat.shares(it) } ?: "")
    val description = original.description
    val flag = original.flag
    val account = original.account

    /** Tap the kind to change it: Stock → Cash → CD/Bond → Other. */
    fun nextKind() {
        val kinds = listOf("stock", "cash", "fixed", "other")
        kind = kinds[(kinds.indexOf(kind) + 1) % kinds.size]
        if (kind == "other" && price.isBlank()) original.price?.let { price = StockFormat.shares(it) }
        if (kind == "cash" && shares.isBlank()) original.value?.let { shares = StockFormat.shares(it) }
    }

    /** The row as edited, to send back to the kiosk when more screenshots are merged in. */
    fun edited(): app.sidecarmonitor.data.StReviewRow {
        val sh = StockFormat.parse(shares)
        val c = StockFormat.parse(cost)
        val changed = sh != original.shares || c != original.costPerShare
        return original.copy(include = include, symbol = symbol.trim().uppercase(), shares = sh, costPerShare = c,
            totalCost = if (changed) null else original.totalCost, kind = kind, isCash = kind == "cash",
            price = StockFormat.parse(price) ?: original.price)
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
 * The import review: tick the rows to keep, fix kind / symbol / shares (amount, face value) / cost / price, pick the
 * portfolio, then save (outbox). Cash, CDs and anything that doesn't quote are kept with the file's price ("as of"
 * today). Saving into an existing portfolio updates holdings it already has (a re-import doesn't double them) unless
 * you switch that off. For screenshots, Add more sets this review aside (rows as edited) and picks more pictures.
 */
@Composable
private fun ReviewScreen(
    review: StReview, target: String?, initialName: String, portfolios: List<StPortfolioCard>, busy: Boolean, message: String?, onBack: () -> Unit,
    onAddMore: (rows: List<app.sidecarmonitor.data.StReviewRow>, dest: String?, name: String) -> Unit,
    basisMode: Boolean = false,
    onMissing: suspend (target: String, rows: List<kotlinx.serialization.json.JsonObject>) -> List<app.sidecarmonitor.data.StMissing>?,
    onSave: (target: String?, name: String, rows: List<kotlinx.serialization.json.JsonObject>, replace: Boolean, remove: List<String>) -> Unit,
) {
    val rows = remember(review) { mutableStateListOf<EditRow>().apply { addAll(review.rows.map(::EditRow)) } }
    var dest by remember(review) { mutableStateOf(target) }
    var name by remember(review) { mutableStateOf(initialName) }
    var replace by remember(review) { mutableStateOf(true) }
    // "Not in this import": the target's holdings this replace-mode import leaves out, asked of the kiosk live; each
    // can be ticked to remove (unticked by default). Hidden when the kiosk can't be asked.
    var missing by remember(review) { mutableStateOf<List<app.sidecarmonitor.data.StMissing>>(emptyList()) }
    val removeTicked = remember(review) { mutableStateListOf<String>() }
    fun saveable(r: EditRow): Boolean {
        if (!r.include || (StockFormat.parse(r.shares) ?: 0.0) <= 0) return false
        if (r.kind == "stock" && (r.symbol.isBlank() || r.symbol.contains(' '))) return false
        if ((r.kind == "fixed" || r.kind == "other") && StockFormat.parse(r.price) == null) return false
        return true
    }
    fun bodyOf(r: EditRow) = buildJsonObject {
        val s = r.symbol.trim()
        if (s.isNotEmpty() && !s.contains(' ')) put("symbol", s)
        put("shares", StockFormat.parse(r.shares)!!)
        put("kind", r.kind)
        if (r.kind != "cash") StockFormat.parse(r.cost)?.takeIf { it >= 0 }?.let { put("costPerShare", it) }
        if (r.kind == "fixed" || r.kind == "other") put("price", StockFormat.parse(r.price)!!)
        if (r.kind != "stock") {
            val d = r.description?.takeIf { it.isNotBlank() && it != "--" } ?: if (r.kind == "cash") "Cash" else null
            d?.let { put("name", it) }
            if (r.kind == "fixed") { r.original.maturity?.let { put("maturity", it) }; r.original.rate?.let { put("rate", it) } }
            // A cash row's APY when the file or picture had one (none = the kiosk keeps the rate it knows).
            if (r.kind == "cash") r.original.rate?.let { put("rate", it) }
        }
        r.account?.let { put("note", "Imported from $it") }
        // Cost-basis exports: the earliest acquired date, the lots and the file's total cost.
        r.original.acquired?.let { put("acquired", it) }
        r.original.lots?.takeIf { it.isNotEmpty() }?.let { put("lots", it) }
        if (basisMode) { r.original.totalCost?.let { put("totalCost", it) }; r.description?.let { put("description", it) } }
    }
    val tickedBodies = rows.filter(::saveable).map(::bodyOf)
    val missingKey = dest?.takeIf { replace }?.let { it to tickedBodies.toString() }
    LaunchedEffect(missingKey) {
        val key = missingKey ?: run { missing = emptyList(); return@LaunchedEffect }
        delay(600) // typing in a row restarts this: ask once the edits settle
        val found = onMissing(key.first, tickedBodies).orEmpty()
        missing = found
        removeTicked.retainAll(found.map { it.symbol }.toSet())
    }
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
            else Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Update holdings already in it to these amounts (don't add to them)", Modifier.weight(1f), fontSize = 14.sp)
                Switch(replace, { replace = it })
            }
            rows.forEach { r ->
                Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(8.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        Checkbox(r.include, { r.include = it }, colors = CheckboxDefaults.colors(checkedColor = SideCarColors.Cobalt))
                        Chip(StockFormat.kindLabel(r.kind), r.kind != "stock") { r.nextKind() }
                        OutlinedTextField(r.symbol, { r.symbol = it.uppercase().take(15) }, Modifier.weight(1f), label = { Text(if (r.kind == "fixed") "CUSIP" else "Symbol") }, singleLine = true)
                    }
                    Row(Modifier.padding(start = 48.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        OutlinedTextField(r.shares, { r.shares = it }, Modifier.weight(1f),
                            label = { Text(when (r.kind) { "cash" -> "Amount"; "fixed" -> "Face"; else -> "Shares" }) }, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
                        if (r.kind != "cash") OutlinedTextField(r.cost, { r.cost = it }, Modifier.weight(1f), label = { Text(if (r.kind == "fixed") "Cost/$1" else "Cost/sh") }, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
                        if (r.kind == "fixed" || r.kind == "other") OutlinedTextField(r.price, { r.price = it }, Modifier.weight(1f),
                            label = { Text(if (r.kind == "fixed") "% of par" else "Price") }, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
                    }
                    val terms = if (r.kind == "fixed") listOfNotNull(r.original.rate?.let { "${StockFormat.shares(it)}%" }, r.original.maturity?.let { "matures $it" }).joinToString(" · ").ifEmpty { null } else if (r.kind == "cash") StockFormat.apy(r.original.rate) else null
                    val worth = if (r.kind == "cash" || r.kind == "fixed") r.original.value?.let { "Value " + acct(it) } else null
                    val sub = listOfNotNull(r.description, terms, worth, r.account, if (manyPictures && r.original.picture > 0) "Picture ${r.original.picture}" else null, r.flag).joinToString(" · ")
                    if (sub.isNotBlank()) Text(sub, Modifier.padding(start = 48.dp), fontSize = 13.sp,
                        color = if (r.flag != null && r.flag != "No cost basis") SideCarColors.Amber else SideCarColors.Muted, maxLines = 3, overflow = TextOverflow.Ellipsis)
                }
            }
            Text("Cash is saved as its amount, CDs and bonds as face value × price (% of par), Other at the price shown, as of today. Tap a kind to change it.",
                fontSize = 13.sp, color = SideCarColors.Muted)
            if (isImage) Chip("Add more screenshots", enabled = !busy) { onAddMore(rows.map { it.edited() }, dest, name) }
            val showMissing = dest != null && replace && missing.isNotEmpty()
            if (showMissing) {
                Column(Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(8.dp)) {
                    Text("Not in this import: " + missing.joinToString(", ") { missingLabel(it) } + " — remove?",
                        fontSize = 14.sp, color = SideCarColors.Amber, fontWeight = FontWeight.SemiBold)
                    Text("Sold or moved since the last import? Tick the ones to remove; unticked ones stay as they are.", fontSize = 13.sp, color = SideCarColors.Muted)
                    missing.forEach { m ->
                        Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
                            Checkbox(m.symbol in removeTicked, { on -> if (on) { if (m.symbol !in removeTicked) removeTicked.add(m.symbol) } else removeTicked.remove(m.symbol) },
                                colors = CheckboxDefaults.colors(checkedColor = SideCarColors.Crimson))
                            Column(Modifier.weight(1f)) {
                                Text(missingLabel(m),
                                    fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(listOfNotNull(StockFormat.kindLabel(m.kind), m.name?.takeIf { it.isNotBlank() }, m.value?.let { acct(it) }).joinToString(" · "),
                                    fontSize = 13.sp, color = SideCarColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            }
                        }
                    }
                }
            }
            val ticked = rows.filter(::saveable)
            val removing = if (showMissing) removeTicked.filter { s -> missing.any { it.symbol == s } } else emptyList()
            Chip("Save ${ticked.size} holding${if (ticked.size == 1) "" else "s"}" + if (removing.isNotEmpty()) " · remove ${removing.size}" else "", color = SideCarColors.Emerald,
                enabled = ticked.isNotEmpty() && !busy && (dest != null || name.isNotBlank())) {
                onSave(dest, name.trim(), ticked.map(::bodyOf), replace, removing)
            }
            Spacer(Modifier.heightIn(min = 96.dp))
        }
    }
}
