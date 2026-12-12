package app.sidecarmonitor

import android.Manifest
import android.content.pm.PackageManager
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.width
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import app.sidecarmonitor.ui.ActivityScreen
import app.sidecarmonitor.ui.AssistantPanel
import app.sidecarmonitor.ui.CamerasScreen
import app.sidecarmonitor.ui.HomeScreen
import app.sidecarmonitor.ui.HouseScreen
import app.sidecarmonitor.ui.LinkedInScreen
import app.sidecarmonitor.ui.MicFab
import app.sidecarmonitor.ui.PairScreen
import app.sidecarmonitor.ui.Screen
import app.sidecarmonitor.ui.SettingsScreen
import app.sidecarmonitor.ui.SideCarColors
import app.sidecarmonitor.ui.SideCarTheme
import app.sidecarmonitor.ui.TaskDetailScreen
import app.sidecarmonitor.ui.TasksScreen
import app.sidecarmonitor.ui.WeekScreen
import app.sidecarmonitor.ui.WeatherScreen
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning

class MainActivity : ComponentActivity() {
    private val vm: AppViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        // Reminders nag through notifications: ask once for permission, then check every 15 minutes and on open.
        if (android.os.Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 7)
        app.sidecarmonitor.reminders.Reminders.schedule(this)
        app.sidecarmonitor.reminders.WeatherAlerts.schedule(this)
        app.sidecarmonitor.reminders.ScheduledResults.schedule(this)
        app.sidecarmonitor.reminders.WorkStreamAlerts.schedule(this)
        app.sidecarmonitor.reminders.MarketAlerts.schedule(this)
        if (savedInstanceState == null) { handleShare(intent); handleWorkStream(intent); handleMarketMove(intent); handleNote(intent) }
        setContent {
            SideCarTheme {
              // Surface sets the default text/icon color (white) for everything inside.
              androidx.compose.material3.Surface(Modifier.fillMaxSize(), color = SideCarColors.Background, contentColor = androidx.compose.ui.graphics.Color.White) {
                val state by vm.state.collectAsStateWithLifecycle()
                var screen by rememberSaveable { mutableStateOf(Screen.Home) }
                var tasksTab by rememberSaveable { mutableStateOf("needsMe") } // which list the week's chips open
                var pairError by rememberSaveable { mutableStateOf<String?>(null) }
                // Tile switcher (the grid button in page headers): open or not, and the pages visited, newest first.
                var switcherOpen by rememberSaveable { mutableStateOf(false) }
                val recentScreens = androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateListOf<Screen>() }
                androidx.compose.runtime.LaunchedEffect(screen) {
                    val page = app.sidecarmonitor.ui.switcherPage(screen)
                    if (page != Screen.Home) { recentScreens.remove(page); recentScreens.add(0, page); if (recentScreens.size > 8) recentScreens.removeAt(recentScreens.lastIndex) }
                }
                // Tap-a-ticker: the kiosk's ticker set (read cache, refreshed every 10 minutes), the open card and where
                // Open in Stocks / Scenarios lands.
                var tickerSymbols by androidx.compose.runtime.remember { mutableStateOf<Set<String>>(emptySet()) }
                var tickerOpen by rememberSaveable { mutableStateOf<String?>(null) }
                var stocksFocus by androidx.compose.runtime.remember { mutableStateOf<app.sidecarmonitor.ui.StocksFocus?>(null) }
                androidx.compose.runtime.LaunchedEffect(state.paired) {
                    while (state.paired) {
                        vm.kiosk?.let { k -> val s = k.stockSymbols(); if (s.isNotEmpty()) tickerSymbols = s }
                        kotlinx.coroutines.delay(10 * 60_000L)
                    }
                }
                val tickerHost = androidx.compose.runtime.remember(tickerSymbols) { app.sidecarmonitor.ui.TickerHost(tickerSymbols) { tickerOpen = it } }
                // A Workstream notification was tapped: its card opens on the Workstream screen.
                val wsFocus by workStreamFocus
                androidx.compose.runtime.LaunchedEffect(wsFocus) {
                    if (wsFocus != null) {
                        if (state.assistantOpen) vm.closeAssistant()
                        if (state.openTask != null) vm.closeTask()
                        switcherOpen = false
                        screen = Screen.WorkStream
                    }
                }
                // A market move notification was tapped: Stocks opens on the Insights tab.
                val marketOpen by marketMoveFocus
                androidx.compose.runtime.LaunchedEffect(marketOpen) {
                    if (marketOpen) {
                        if (state.assistantOpen) vm.closeAssistant()
                        if (state.openTask != null) vm.closeTask()
                        switcherOpen = false
                        stocksFocus = app.sidecarmonitor.ui.StocksFocus("", null, tab = "insights")
                        screen = Screen.Stocks
                        marketMoveFocus.value = false
                    }
                }

                // A "Brief ready" notification (or a brief's Open note on the Scheduled screen): Notes opens on that note.
                val noteOpen by noteFocus
                androidx.compose.runtime.LaunchedEffect(noteOpen) {
                    if (noteOpen != null) {
                        if (state.assistantOpen) vm.closeAssistant()
                        if (state.openTask != null) vm.closeTask()
                        switcherOpen = false
                        screen = Screen.Notes
                    }
                }

                // Chat pictures. The launchers live here, not in the chat, so the answer still arrives when the chat was
                // closed, moved (docked/full screen) or the app was recreated while the picker or camera was open.
                var cameraUri by rememberSaveable { mutableStateOf<String?>(null) }
                var switcherFromChat by rememberSaveable { mutableStateOf(false) }
                val pickPhotos = rememberLauncherForActivityResult(
                    ActivityResultContracts.PickMultipleVisualMedia(app.sidecarmonitor.data.Attachments.MAX_COUNT)) { uris ->
                    vm.addImages(uris)
                }
                val takePhoto = rememberLauncherForActivityResult(ActivityResultContracts.TakePicture()) { ok ->
                    val uri = cameraUri
                    if (ok && uri != null) vm.addImages(listOf(android.net.Uri.parse(uri)))
                    cameraUri = null
                }
                val micPermission =rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
                    if (granted) vm.openAssistant(startListening = true) else vm.openAssistant(startListening = false)

                }
                fun talk() {
                    if (ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED)
                        vm.openAssistant(startListening = true)
                    else micPermission.launch(Manifest.permission.RECORD_AUDIO)
                }
                fun scan() {
                    // Google's code scanner: no camera permission needed in the app.
                    val options = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
                    GmsBarcodeScanning.getClient(this, options).startScan()
                        .addOnSuccessListener { code ->
                            pairError = if (vm.pair(code.rawValue ?: "")) null else "That isn't a SideCar pairing code."
                            if (pairError == null) screen = Screen.Home
                        }
                        .addOnFailureListener { pairError = "Scanner problem: ${it.message}" }
                }

                Box(Modifier.fillMaxSize().background(SideCarColors.Background)) {
                    if (!state.paired) {
                        Box(Modifier.safeDrawingPadding()) { PairScreen(pairError, ::scan) }
                        return@Box
                    }
                    BackHandler(enabled = state.assistantOpen || screen != Screen.Home) {
                        when {
                            state.assistantOpen -> vm.closeAssistant()
                            state.openTask != null -> { vm.closeTask(); if (screen == Screen.Week) vm.loadWeek() }
                            screen == Screen.Tasks -> screen = Screen.Week // lists open from the week
                            screen == Screen.Week -> screen = Screen.Home
                            else -> screen = Screen.Home
                        }
                    }
                    val wide = app.sidecarmonitor.ui.isWide()
                    val twoPane = app.sidecarmonitor.ui.isTwoPane()
                    // Tablet: the chat docks on the right and the page keeps working beside it.
                    val chatDocked = wide && state.assistantOpen
                    androidx.compose.runtime.CompositionLocalProvider(app.sidecarmonitor.ui.LocalTileSwitcher provides { switcherOpen = true }, app.sidecarmonitor.ui.LocalTickers provides tickerHost) {
                    Box(Modifier.fillMaxSize().padding(end = if (chatDocked) 460.dp else 0.dp).safeDrawingPadding()) {
                        @Composable
                        fun taskDetail(onBack: () -> Unit) =
                            TaskDetailScreen(state, vm::taskAction, dictate = { vm.dictate(state.openTask?.row?.id) }, stopDictate = vm::stopDictation,
                                onRefresh = { state.openTask?.row?.id?.let(vm::openTask) }, onBack = onBack)
                        @Composable
                        fun taskList(detail: (@Composable () -> Unit)? = null) = when (screen) {
                            Screen.Tasks -> TasksScreen(state, onOpen = vm::openTask, onAdd = vm::addTask,
                                onWeek = { vm.loadWeek(0); screen = Screen.Week }, onDismissBrief = vm::dismissTaskBrief, initialTab = tasksTab) { vm.loadWeek(); screen = Screen.Week }
                            else -> WeekScreen(state.week, state.taskMessage, onOrder = vm::orderDay, onToggleDone = vm::toggleDone,
                                onOpen = vm::openTask, onWeek = vm::shiftWeek,
                                needsMe = state.tasks?.views?.needsMe?.size ?: 0,
                                onList = { tab -> tasksTab = tab; screen = Screen.Tasks },
                                onAdd = { title -> vm.addTask(title, true) }, detail = detail) { screen = Screen.Home }
                        }
                        val closeTask = { vm.closeTask(); if (screen == Screen.Week) vm.loadWeek() }
                        when (screen) {
                            Screen.Home -> HomeScreen(state, vm, onOpen = { if (it == Screen.Week) vm.loadWeek(0); screen = it }, onTalk = { vm.openAssistant(startListening = false) })
                            // Tablet: the week (or list) on the left and the open to-do on the right.
                            Screen.Tasks, Screen.Week ->
                                // The week draws its own right pane, so it can turn into day targets while you drag.
                                if (twoPane && screen == Screen.Week) taskList(detail = {
                                    if (state.openTask != null) taskDetail(closeTask)
                                    else Text("Tap a to-do to open it here.", Modifier.padding(24.dp), color = SideCarColors.Muted)
                                })
                                else if (twoPane) Row(Modifier.fillMaxSize()) {
                                    Box(Modifier.weight(1.1f)) { taskList() }
                                    Box(Modifier.weight(1f).fillMaxSize().background(SideCarColors.Panel)) {
                                        if (state.openTask != null) taskDetail(closeTask)
                                        else Text("Tap a to-do to open it here.", Modifier.padding(24.dp), color = SideCarColors.Muted)
                                    }
                                }
                                else if (state.openTask != null) taskDetail(closeTask)
                                else taskList()
                            Screen.Activity -> ActivityScreen(state, vm::snapshot, vm::eventSnapshot, vm::clearActivity) { screen = Screen.Home }
                            Screen.Notes -> app.sidecarmonitor.ui.NotesScreen(focus = noteOpen, onFocused = { noteFocus.value = null }) { screen = Screen.Home }
                            Screen.WorkStream -> app.sidecarmonitor.ui.WorkStreamScreen(vm, focusId = wsFocus, onFocused = { workStreamFocus.value = null },
                                onOpenTarget = { t ->
                                    // Open in SideCar: the card's source on Stocks (a drill-down, Insights, Retirement or a holding).
                                    stocksFocus = when (t.kind) {
                                        "drill" -> app.sidecarmonitor.ui.StocksFocus("", null, drill = t.value)
                                        "holding" -> app.sidecarmonitor.ui.StocksFocus(t.value, null)
                                        "retirement" -> app.sidecarmonitor.ui.StocksFocus("", null, tab = "retirement")
                                        else -> app.sidecarmonitor.ui.StocksFocus("", null, tab = "insights")
                                    }
                                    screen = Screen.Stocks
                                }) { screen = Screen.Home }
                            Screen.Stocks -> app.sidecarmonitor.ui.StocksScreen(vm, onBack = { screen = Screen.Home }, onWorkStream = { screen = Screen.WorkStream },
                                focus = stocksFocus, onFocused = { stocksFocus = null })
                            // The rest are single pages: kept to a readable width on a tablet.
                            else -> app.sidecarmonitor.ui.Readable(if (screen == Screen.Cameras || screen == Screen.Mail) 1400.dp else 1000.dp) {
                                when (screen) {
                                    Screen.Cameras -> CamerasScreen(state, vm.kiosk) { screen = Screen.Home }
                                    Screen.Weather -> WeatherScreen(state, vm) { screen = Screen.Home }
                                    Screen.House -> HouseScreen(vm) { screen = Screen.Home }
                                    Screen.X -> app.sidecarmonitor.ui.XScreen(vm) { screen = Screen.Home }
                                    Screen.Day -> app.sidecarmonitor.ui.DayScreen(vm) { screen = Screen.Home }
                                    Screen.Ideas -> app.sidecarmonitor.ui.IdeasScreen(vm) { screen = Screen.Home }
                                    Screen.Mail -> app.sidecarmonitor.ui.MailScreen(vm) { screen = Screen.Home }
                                    Screen.Car -> app.sidecarmonitor.ui.CarScreen(vm) { screen = Screen.Home }
                                    Screen.LinkedIn -> LinkedInScreen(vm) { screen = Screen.Home }
                                    Screen.Settings -> SettingsScreen(state, vm, onScan = ::scan, onUnpair = vm::unpair,
                                        onOpenNote = { noteFocus.value = it }) { screen = Screen.Home }
                                    else -> {}
                                }
                            }
                        }
                        if (!state.assistantOpen && screen != Screen.Car && screen != Screen.LinkedIn && screen != Screen.X && !app.sidecarmonitor.ui.watchingCameraLive) MicFab({ vm.openAssistant(startListening = false) }, Modifier.align(Alignment.BottomEnd).padding(20.dp))
                    }
                    }
                    if (switcherOpen) app.sidecarmonitor.ui.TileSwitcherSheet(screen, recentScreens, app.sidecarmonitor.ui.offHomeTiles, onDismiss = { switcherOpen = false; switcherFromChat = false }) { to ->
                        // Same as the home tile: To-do opens this week's plan. A to-do left open isn't carried along.
                        // Opened from the chat: the chat closes (docked or full screen) and the page shows.
                        switcherOpen = false
                        if (switcherFromChat) { switcherFromChat = false; vm.closeAssistant() }
                        if (app.sidecarmonitor.ui.switcherPage(to) != app.sidecarmonitor.ui.switcherPage(screen)) {
                            if (state.openTask != null) vm.closeTask()
                            if (to == Screen.Week) vm.loadWeek(0)
                            screen = to
                        }
                    }
                    tickerOpen?.let { sym ->
                        fun goStocks(f: app.sidecarmonitor.ui.StocksFocus) {
                            // A full-screen chat closes so Stocks shows; a docked one stays beside it.
                            if (state.assistantOpen && !chatDocked) vm.closeAssistant()
                            if (state.openTask != null) vm.closeTask()
                            stocksFocus = f
                            screen = Screen.Stocks
                        }
                        app.sidecarmonitor.ui.TickerSheet(sym, vm.kiosk, onDismiss = { tickerOpen = null },
                            onOpenStocks = { s, pid -> goStocks(app.sidecarmonitor.ui.StocksFocus(s, pid)) },
                            onScenarios = { s, pid -> goStocks(app.sidecarmonitor.ui.StocksFocus(s, pid,
                                "/api/stocks/scenarios/" + android.net.Uri.encode(s) + "?portfolio=" + android.net.Uri.encode(pid))) },
                            onAsk = { text -> vm.openChatWith(text, emptyList()) },
                            onFullPage = { path -> goStocks(app.sidecarmonitor.ui.StocksFocus("", null, drill = path, tab = "discover")) })
                    }
                    if (state.assistantOpen) {
                        // One place in the tree for both layouts, so the chat keeps its state when it docks or undocks.
                        val chatBox = if (chatDocked) Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(460.dp).background(SideCarColors.Panel).safeDrawingPadding()
                            else Modifier.fillMaxSize()
                        Box(chatBox) {
                            androidx.compose.runtime.CompositionLocalProvider(app.sidecarmonitor.ui.LocalTileSwitcher provides { switcherFromChat = true; switcherOpen = true }, app.sidecarmonitor.ui.LocalTickers provides tickerHost) {
                            app.sidecarmonitor.ui.ChatScreen(state, onSend = vm::sendText,
                                onVoice = { on -> if (on) talk() else vm.setVoiceMode(false) },
                                onStop = { vm.stopTurn() }, onNewChat = vm::newChat, onClose = vm::closeAssistant,
                                onApprove = vm::approveOutbox, onDiscard = vm::discardOutbox,
                                onPickPhotos = {
                                    runCatching { pickPhotos.launch(androidx.activity.result.PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) }
                                        .onFailure { android.util.Log.w("SideCarAttach", "Couldn't open the photo picker", it) }
                                },
                                onTakePhoto = {
                                    val file = app.sidecarmonitor.data.Attachments.cameraFile(this@MainActivity)
                                    val uri = androidx.core.content.FileProvider.getUriForFile(this@MainActivity, packageName + ".files", file)
                                    cameraUri = uri.toString()
                                    runCatching { takePhoto.launch(uri) }.onFailure { android.util.Log.w("SideCarAttach", "Couldn't open the camera", it) }
                                },
                                onRemoveImage = vm::removePendingImage, onAttachErrorSeen = vm::clearAttachError, onDraftTaken = vm::consumeChatDraft,
                                onLocal = vm::setChatLocal, loadChats = vm::chats, openChat = vm::openSavedChat, deleteChat = vm::deleteSavedChat)
                            }
                        }
                    }
                }
              }
            }
        }
    }

    override fun onStart() { super.onStart(); vm.startPolling(); vm.flushOutbox() }

    override fun onNewIntent(intent: android.content.Intent) {
        super.onNewIntent(intent)
        if (intent.getBooleanExtra("openChat", false)) vm.openAssistant(startListening = false)
        handleShare(intent)
        handleWorkStream(intent)
        handleMarketMove(intent)
        handleNote(intent)
    }

    /** Set when a "Brief ready" notification opened the app: the note to show on Notes (cleared once it's open). */
    private val noteFocus = mutableStateOf<app.sidecarmonitor.data.NoteFocus?>(null)

    private fun handleNote(intent: android.content.Intent?) {
        intent ?: return
        val path = intent.getStringExtra(EXTRA_NOTE_PATH)
        val id = intent.getStringExtra(EXTRA_NOTE_ID)
        if (path == null && id == null) return
        intent.removeExtra(EXTRA_NOTE_PATH); intent.removeExtra(EXTRA_NOTE_ID)
        noteFocus.value = app.sidecarmonitor.data.NoteFocus(path, id)
    }

    /** Set when a market move notification opened the app: show Stocks on Insights (cleared once shown). */
    private val marketMoveFocus = mutableStateOf(false)

    private fun handleMarketMove(intent: android.content.Intent?) {
        if (intent?.getBooleanExtra(EXTRA_STOCKS_INSIGHTS, false) != true) return
        intent.removeExtra(EXTRA_STOCKS_INSIGHTS)
        marketMoveFocus.value = true
    }

    /** Set when a Workstream notification opened the app: the card to show (cleared once the screen has it). */
    private val workStreamFocus = mutableStateOf<String?>(null)

    private fun handleWorkStream(intent: android.content.Intent?) {
        val id = intent?.getStringExtra(EXTRA_WORKSTREAM_CARD) ?: return
        intent.removeExtra(EXTRA_WORKSTREAM_CARD)
        workStreamFocus.value = id
    }

    /** The share sheet's Ask SideCar: the chat opens with the shared text and pictures, ready for your question. */
    private fun handleShare(intent: android.content.Intent?) {
        intent ?: return
        val images = intent.getStringArrayListExtra(EXTRA_SHARE_IMAGES)
        val text = intent.getStringExtra(EXTRA_SHARE_TEXT)
        if (images == null && text == null) return
        intent.removeExtra(EXTRA_SHARE_IMAGES); intent.removeExtra(EXTRA_SHARE_TEXT)
        vm.openChatWith(text.orEmpty(), images.orEmpty())
    }

    companion object {
        const val EXTRA_SHARE_TEXT = "shareText"
        const val EXTRA_SHARE_IMAGES = "shareImages"
        const val EXTRA_WORKSTREAM_CARD = "workstreamCard"
        const val EXTRA_STOCKS_INSIGHTS = "stocksInsights"
        const val EXTRA_NOTE_PATH = "notePath"
        const val EXTRA_NOTE_ID = "noteId"
    }
    override fun onStop() { super.onStop(); vm.stopPolling() }
}
