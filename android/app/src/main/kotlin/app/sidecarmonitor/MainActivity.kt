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
        if (savedInstanceState == null) handleShare(intent)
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

                val micPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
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
                    androidx.compose.runtime.CompositionLocalProvider(app.sidecarmonitor.ui.LocalTileSwitcher provides { switcherOpen = true }) {
                    Box(Modifier.fillMaxSize().padding(end = if (chatDocked) 460.dp else 0.dp).safeDrawingPadding()) {
                        @Composable
                        fun taskDetail(onBack: () -> Unit) =
                            TaskDetailScreen(state, vm::taskAction, dictate = { vm.dictate(state.openTask?.row?.id) }, stopDictate = vm::stopDictation, onBack = onBack)
                        @Composable
                        fun taskList(detail: (@Composable () -> Unit)? = null) = when (screen) {
                            Screen.Tasks -> TasksScreen(state, onOpen = vm::openTask, onAdd = vm::addTask,
                                onWeek = { vm.loadWeek(0); screen = Screen.Week }, onDismissBrief = vm::dismissTaskBrief, initialTab = tasksTab) { vm.loadWeek(); screen = Screen.Week }
                            else -> WeekScreen(state.week, state.taskMessage, onOrder = vm::orderDay, onToggleDone = vm::toggleDone,
                                onOpen = vm::openTask, onWeek = vm::shiftWeek,
                                needsMe = state.tasks?.views?.needsMe?.size ?: 0,
                                onList = { tab -> tasksTab = tab; screen = Screen.Tasks },
                                onAdd = { title -> vm.addTask(title, true); vm.loadWeek() }, detail = detail) { screen = Screen.Home }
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
                            Screen.Notes -> app.sidecarmonitor.ui.NotesScreen { screen = Screen.Home }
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
                                    Screen.Settings -> SettingsScreen(state, onScan = ::scan, onUnpair = vm::unpair) { screen = Screen.Home }
                                    else -> {}
                                }
                            }
                        }
                        if (!state.assistantOpen && screen != Screen.Car && screen != Screen.LinkedIn && screen != Screen.X && !app.sidecarmonitor.ui.watchingCameraLive) MicFab({ vm.openAssistant(startListening = false) }, Modifier.align(Alignment.BottomEnd).padding(20.dp))
                    }
                    }
                    if (switcherOpen) app.sidecarmonitor.ui.TileSwitcherSheet(screen, recentScreens, onDismiss = { switcherOpen = false }) { to ->
                        // Same as the home tile: To-do opens this week's plan. A to-do left open isn't carried along.
                        switcherOpen = false
                        if (app.sidecarmonitor.ui.switcherPage(to) != app.sidecarmonitor.ui.switcherPage(screen)) {
                            if (state.openTask != null) vm.closeTask()
                            if (to == Screen.Week) vm.loadWeek(0)
                            screen = to
                        }
                    }
                    if (state.assistantOpen) {
                        val chat = @Composable {
                            app.sidecarmonitor.ui.ChatScreen(state, onSend = vm::sendText,
                                onVoice = { on -> if (on) talk() else vm.setVoiceMode(false) },
                                onStop = { vm.stopTurn() }, onNewChat = vm::newChat, onClose = vm::closeAssistant,
                                onApprove = vm::approveOutbox, onDiscard = vm::discardOutbox,
                                onAddImages = vm::addImages, onRemoveImage = vm::removePendingImage, onDraftTaken = vm::consumeChatDraft,
                                onLocal = vm::setChatLocal, loadChats = vm::chats, openChat = vm::openSavedChat, deleteChat = vm::deleteSavedChat)
                        }
                        if (chatDocked) Box(Modifier.align(Alignment.CenterEnd).fillMaxHeight().width(460.dp).background(SideCarColors.Panel).safeDrawingPadding()) { chat() }
                        else chat()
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
    }
    override fun onStop() { super.onStop(); vm.stopPolling() }
}
