package app.sidecarmonitor

import app.sidecarmonitor.data.Outbox
import app.sidecarmonitor.data.Attachments
import app.sidecarmonitor.data.OfflineCache
import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import app.sidecarmonitor.data.ChatEvent
import app.sidecarmonitor.data.KioskStatus
import app.sidecarmonitor.data.Pairing
import app.sidecarmonitor.data.PairingStore
import app.sidecarmonitor.data.SideCarClient
import app.sidecarmonitor.data.TaskDetail
import app.sidecarmonitor.data.TasksPayload
import app.sidecarmonitor.data.TaskRow
import app.sidecarmonitor.data.WeekPlan
import app.sidecarmonitor.data.VoicePlayer
import app.sidecarmonitor.data.VoiceRecorder
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout

enum class AssistantState { Idle, Connecting, Listening, Thinking, Speaking }

@kotlinx.serialization.Serializable
data class ChatLine(val fromUser: Boolean, val text: String, val tools: List<String> = emptyList(), val error: Boolean = false,
                    /** Set while the message waits in the outbox (the kiosk was out of reach). */
                    val outboxId: String? = null,
                    /** Pictures sent with the message (downscaled files in app storage). */
                    val images: List<String> = emptyList(),
                    /** A reply written by the kiosk's local model (shown as a small "Local" label). */
                    val local: Boolean = false)

/** What files/chat-history.json keeps: the current chat (its kiosk id, Cloud or Local, and its lines). */
@kotlinx.serialization.Serializable
data class ChatHistory(val conversation: String = "", val local: Boolean = false, val lines: List<ChatLine> = emptyList())

/** A new saved-chat id, made on the phone: "chat_" + 12 lowercase hex. */
fun newConversationId(): String = "chat_" + java.util.UUID.randomUUID().toString().replace("-", "").take(12)

data class UiState(
    val paired: Boolean = false,
    val connected: Boolean = false,
    val connectionLabel: String = "",
    val status: KioskStatus? = null,
    val lastError: String? = null,
    val assistantOpen: Boolean = false,
    val assistant: AssistantState = AssistantState.Idle,
    val assistantNote: String = "Tap Talk, or type below",
    /** Voice mode in the chat: listen, answer out loud, listen again. Typed chats aren't spoken. */
    val voiceMode: Boolean = false,
    /** Writes and messages waiting to reach the kiosk (see Outbox). */
    val outbox: List<Outbox.Item> = emptyList(),
    val micLevel: Float = 0f,
    val lines: List<ChatLine> = emptyList(),
    /** Pictures waiting above the chat's message box (sent with the next message). */
    val pendingImages: List<String> = emptyList(),
    /** Pictures being downscaled for the chat right now, and why the last one couldn't be added (shown above the box). */
    val attaching: Int = 0,
    val attachError: String? = null,
    /** Text to put in the chat's message box (from the share sheet's Ask SideCar); the chat takes it once. */
    val chatDraft: String? = null,
    /** The saved chat on the kiosk that messages go to (New chat makes a new one; History opens an old one). */
    val conversation: String = newConversationId(),
    /** This chat answers with the kiosk's local model instead of the cloud. */
    val chatLocal: Boolean = false,
    /** What Local is on the kiosk (from /api/chats); null until known. */
    val localModel: app.sidecarmonitor.data.LocalModelInfo? = null,
    val tasks: TasksPayload? = null,
    val openTask: TaskDetail? = null,
    val taskMessage: String? = null,
    val taskBusy: Boolean = false,
    val week: WeekPlan? = null,
    val weekOffset: Int = 0,
)

/**
 * The phone app's brain: pairing, polling the kiosk for status, and the voice assistant loop
 * (record → kiosk transcribes → agent replies over WebSocket → kiosk speaks it in the MAI voice).
 */
class AppViewModel(app: Application) : AndroidViewModel(app) {
    private val store = PairingStore(app)
    private val recorder = VoiceRecorder()
    private val player = VoicePlayer(app)
    private var client: SideCarClient? = null
    private var chat: SideCarClient.ChatConnection? = null
    private var chatJob: Job? = null
    private var turnJob: Job? = null
    private var pollJob: Job? = null

    // Reply tracking for the current turn
    private var replyId: String? = null
    private var replyText = StringBuilder()
    private var replyDone: CompletableDeferred<String>? = null

    // Sentence-by-sentence speech: how much of the reply has been queued for speaking, and the queue.
    private var spokenUpTo = 0
    private var sentences: Channel<String>? = null
    private var acceptedId: CompletableDeferred<String>? = null

    private val _state = MutableStateFlow(UiState())
    val state: StateFlow<UiState> = _state.asStateFlow()
    /** Activity items cleared from this phone (by id, or camera + start for old items without one). */
    private val locallyCleared = java.util.Collections.synchronizedSet(mutableSetOf<String>())

    init {
        Outbox.init(app)
        // The chat keeps its history (across closing it and app restarts) until you start a New chat.
        val historyFile = java.io.File(app.filesDir, "chat-history.json")
        val historyJson = kotlinx.serialization.json.Json { ignoreUnknownKeys = true }
        runCatching {
            val text = historyFile.readText()
            // Older app versions kept just the list of lines.
            val saved = if (text.trimStart().startsWith("[")) ChatHistory(lines = historyJson.decodeFromString(kotlinx.serialization.builtins.ListSerializer(ChatLine.serializer()), text))
                else historyJson.decodeFromString(ChatHistory.serializer(), text)
            _state.update { it.copy(lines = saved.lines, chatLocal = saved.local,
                conversation = saved.conversation.takeIf { id -> Regex("^chat_[0-9a-f]{12}$").matches(id) } ?: it.conversation) }
        }
        viewModelScope.launch {
            _state.map { ChatHistory(it.conversation, it.chatLocal, it.lines) }.distinctUntilChanged().collect { h ->
                runCatching { historyFile.writeText(historyJson.encodeToString(ChatHistory.serializer(), h)) }
            }
        }
        OfflineCache.init(app)
        runCatching { Attachments.prune(app) }
        store.load()?.let { usePairing(it) }
        viewModelScope.launch { Outbox.items.collect { items -> _state.update { it.copy(outbox = items) } } }
        // Replies to queued messages: into the chat (the question bubble stops showing "waiting").
        viewModelScope.launch { Outbox.answered.collect(::onAnswer) }
        Outbox.consumeAnswers().forEach(::onAnswer)
        // Network back: send whatever is waiting.
        val cm = app.getSystemService(android.net.ConnectivityManager::class.java)
        cm?.registerDefaultNetworkCallback(object : android.net.ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: android.net.Network) { flushOutbox() }
        })
    }

    /** Sends whatever is waiting in the outbox (on network back, app open, Retry now), and syncs the notes. */
    fun flushOutbox() {
        if (client != null) app.sidecarmonitor.data.NoteSync.syncSoon(getApplication(), 0)
        viewModelScope.launch {
            val c = client ?: return@launch
            if (Outbox.items.value.isEmpty()) return@launch
            runCatching { c.connect(); Outbox.flush(c) }
        }
    }

    fun approveOutbox(id: String) { Outbox.approve(id); flushOutbox() }
    fun discardOutbox(id: String) {
        Outbox.discard(id)
        _state.update { s -> s.copy(lines = s.lines.map { if (it.outboxId == id) it.copy(text = it.text + "  (not sent)", outboxId = null) else it }) }
    }

    private fun onAnswer(a: Outbox.Answer) = _state.update { s ->
        // A reply for another saved chat stays there (it's in History on the kiosk).
        if (a.conversation != null && a.conversation != s.conversation) return@update s
        val lines = s.lines.map { if (it.outboxId == a.id) it.copy(text = if (it.text.startsWith("\uD83C\uDFA4")) a.question else it.text, outboxId = null) else it }.toMutableList()
        if (lines.none { it.fromUser && it.text == a.question }) lines += ChatLine(true, a.question)
        lines += ChatLine(false, a.reply)
        s.copy(lines = lines.takeLast(200))
    }

    // ---- Pairing ----------------------------------------------------------------------------

    /** Returns false if the QR code isn't a SideCar pairing code. */
    fun pair(qr: String): Boolean {
        val p = Pairing.parse(qr) ?: return false
        store.save(p)
        usePairing(p)
        return true
    }

    fun unpair() {
        store.clear()
        pollJob?.cancel(); chatJob?.cancel()
        client = null; chat = null
        _state.value = UiState()
    }

    private fun usePairing(p: Pairing) {
        client = SideCarClient(p)
        _state.update { it.copy(paired = true) }
        startPolling()
    }

    // ---- Status polling ---------------------------------------------------------------------

    fun startPolling() {
        if (pollJob?.isActive == true || client == null) return
        pollJob = viewModelScope.launch {
            while (isActive) {
                refreshOnce()
                delay(if (_state.value.connected) 15_000 else 5_000)
            }
        }
    }

    fun stopPolling() { pollJob?.cancel(); pollJob = null }

    suspend fun refreshOnce() {
        val c = client ?: return
        try {
            if (!_state.value.connected && !c.connect()) {
                // Out of reach: still show the last saved status and to-dos instead of blanks.
                val s = runCatching { c.status() }.getOrNull()?.let(::withLocalClears)
                val tasks = runCatching { c.tasks() }.getOrNull()
                _state.update { it.copy(connected = false, lastError = "Can't reach the kiosk", status = s ?: it.status, tasks = tasks ?: it.tasks) }
                return
            }
            val s = withLocalClears(c.status())
            val tasks = runCatching { c.tasks() }.getOrNull()
            val open = _state.value.openTask?.let { o -> runCatching { c.task(o.row.id) }.getOrNull() }
            _state.update {
                it.copy(connected = true, connectionLabel = c.connectionLabel, status = s, lastError = null,
                    tasks = tasks ?: it.tasks,
                    // Don't replace the open task while an action is in flight.
                    openTask = if (it.taskBusy || it.openTask == null) it.openTask else (open ?: it.openTask))
            }
        } catch (e: Exception) {
            _state.update { it.copy(connected = false, lastError = e.message) }
        }
    }

    suspend fun snapshot(index: Int): ByteArray? = runCatching { client?.snapshot(index) }.getOrNull()

    /** Clears the Activity feed on the kiosk (History keeps everything), then refreshes. */
    fun clearActivity() {
        // Hidden at once; a refresh that lands before the kiosk has applied the clear can't bring them back.
        val now = _state.value.status?.activity.orEmpty()
        locallyCleared += now.map(::activityKey)
        _state.update { s -> s.copy(status = s.status?.let(::withLocalClears)) }
        viewModelScope.launch { client?.clearActivity(); refreshOnce() }
    }

    private fun activityKey(a: app.sidecarmonitor.data.ActivityItem) = a.id.ifBlank { a.camera + "|" + a.start }
    private fun withLocalClears(s: KioskStatus): KioskStatus =
        if (locallyCleared.isEmpty()) s
        else s.copy(activity = s.activity.map { if (!it.cleared && activityKey(it) in locallyCleared) it.copy(cleared = true) else it })

    /** The paired kiosk connection, for screens that call it directly (X, calendar, briefs). */
    val kiosk: app.sidecarmonitor.data.SideCarClient? get() = client

    /** Briefing Tag for X: save an "X Followup: ..." to-do linked to the post; what you say next becomes its note. */
    suspend fun xInterrupt(positionSeconds: Double, onHeard: (String) -> Unit): String {
        val c = client ?: return "Not connected"
        val wav = app.sidecarmonitor.data.VoiceRecorder().record()
        val said = runCatching { c.listen(wav) }.getOrDefault("") // nothing heard: still tag, just without a note
        if (said.isNotBlank()) onHeard(said)
        return runCatching { c.xPodcastInterrupt(said, positionSeconds) }.getOrElse { "Couldn't save that: ${it.message}" }
    }

    // ---- LinkedIn (read and sorted by the kiosk) ----
    suspend fun linkedIn(): app.sidecarmonitor.data.LinkedInInfo? = runCatching { client?.linkedIn() }.getOrNull()
    suspend fun linkedInLabel(id: String, signal: Boolean): String? = client?.linkedInLabel(id, signal) ?: "Not connected"
    suspend fun linkedInRun(): String? = client?.linkedInRun() ?: "Not connected"
    suspend fun linkedInPodcastPrepare(): String? = client?.linkedInPodcastPrepare() ?: "Not connected"
    suspend fun linkedInPodcastClear(): String? = client?.linkedInPodcastClear() ?: "Not connected"

    /** Briefing Tag for LinkedIn: save a "LinkedIn Followup: ..." to-do linked to the post; what you say next becomes its note. */
    suspend fun podcastInterrupt(positionSeconds: Double, onHeard: (String) -> Unit): String {
        val c = client ?: return "Not connected"
        val wav = app.sidecarmonitor.data.VoiceRecorder().record()
        val said = runCatching { c.listen(wav) }.getOrDefault("") // nothing heard: still tag, just without a note
        if (said.isNotBlank()) onHeard(said)
        return runCatching { c.linkedInPodcastInterrupt(said, positionSeconds) }.getOrElse { "Couldn't save that: ${it.message}" }
    }
    suspend fun linkedInPodcastAudio(): ByteArray? = runCatching { client?.linkedInPodcastAudio() }.getOrNull()
    suspend fun linkedInPerson(url: String): app.sidecarmonitor.data.LiPerson? = runCatching { client?.linkedInPerson(url) }.getOrNull()
    suspend fun linkedInRefresh(url: String): String? = client?.linkedInRefresh(url) ?: "Not connected"

    // ---- House (Home Assistant through the kiosk) ----
    suspend fun home(): app.sidecarmonitor.data.HomeInfo? = runCatching { client?.home() }.getOrNull()
    suspend fun homeSet(d: app.sidecarmonitor.data.HomeDevice, on: Boolean): String? = client?.homeSet(d, on) ?: "Not connected"
    suspend fun homeScript(s: app.sidecarmonitor.data.HomeScript): String? = client?.homeScript(s) ?: "Not connected"
    suspend fun homeResume(): String? = client?.homeResume() ?: "Not connected"

    private val eventPictures = java.util.concurrent.ConcurrentHashMap<String, ByteArray>()

    /** Event pictures never change, so they're cached for the session. */
    suspend fun eventSnapshot(id: String, n: Int): ByteArray? = eventPictures["$id-$n"]
        ?: runCatching { client?.eventSnapshot(id, n) }.getOrNull()?.also { eventPictures["$id-$n"] = it }

    // ---- To-do list -------------------------------------------------------------------------

    fun openTask(id: String) {
        if (id.startsWith("pending-")) { _state.update { it.copy(taskMessage = "Still saving that to-do. Try again in a moment.") }; return }
        viewModelScope.launch {
            val c = client ?: return@launch
            try { _state.update { it.copy(openTask = c.task(id), taskMessage = null) } }
            catch (e: Exception) { _state.update { it.copy(taskMessage = e.message) } }
        }
    }

    fun closeTask() = _state.update { it.copy(openTask = null, taskMessage = null) }

    // ---- Weekly plan --------------------------------------------------------------------------

    fun loadWeek(offset: Int = _state.value.weekOffset) {
        viewModelScope.launch {
            val c = client ?: return@launch
            val start = java.time.LocalDate.now().plusWeeks(offset.toLong()).toString()
            try { _state.update { it.copy(week = lookingAhead(c, c.week(start)), weekOffset = offset, taskMessage = null) } }
            catch (e: Exception) { _state.update { it.copy(taskMessage = e.message) } }
        }
    }

    fun shiftWeek(delta: Int) = loadWeek(_state.value.weekOffset + delta)

    /**
     * The plan looks ahead, never back: days already gone this week are replaced by next week's, so there are
     * always 7 days from today (Wednesday means next Wednesday once this one is past). Anything still open on a
     * gone day (the midnight roll normally moves it) is shown as overdue. The kiosk's endpoint is Monday-based,
     * so next week is fetched too.
     */
    private suspend fun lookingAhead(c: app.sidecarmonitor.data.SideCarClient, w: app.sidecarmonitor.data.WeekPlan): app.sidecarmonitor.data.WeekPlan {
        val past = w.days.filter { it.isPast }
        if (past.isEmpty()) return w
        val ahead = w.days.filter { !it.isPast }
        val coming = if (ahead.isEmpty()) emptyList() else runCatching {
            c.week(java.time.LocalDate.parse(w.weekStart).plusDays(7).toString()).days.take(7 - ahead.size)
        }.getOrDefault(emptyList())
        val days = ahead + coming
        val fmt = java.time.format.DateTimeFormatter.ofPattern("MMM d")
        val label = days.takeIf { it.isNotEmpty() }?.let { "${java.time.LocalDate.parse(it.first().date).format(fmt)} – ${java.time.LocalDate.parse(it.last().date).format(fmt)}" } ?: w.weekLabel
        return w.copy(days = days, weekLabel = label, earlier = w.earlier + past.flatMap { it.tasks })
    }

    /** Drag-and-drop: a day sets a flexible target date (your explicit reschedule); null clears the day. */
    /** A drop in the weekly plan: shown at once, then saved on the kiosk (through the outbox). */
    fun orderDay(date: String?, ids: List<String>) {
        _state.update { s ->
            val w = s.week ?: return@update s
            val all = (w.days.flatMap { it.tasks } + w.noDay + w.earlier).associateBy { it.id }
            val moved = ids.mapNotNull { all[it] }.map { it.copy(date = date) }
            fun keep(list: List<TaskRow>) = list.filter { it.id !in ids }
            s.copy(week = w.copy(
                days = w.days.map { d -> if (d.date == date) d.copy(tasks = moved) else d.copy(tasks = keep(d.tasks)) },
                noDay = if (date == null) moved else keep(w.noDay),
                earlier = keep(w.earlier),
            ))
        }
        viewModelScope.launch {
            val c = client ?: return@launch
            val error = c.taskOrder(date, ids)
            _state.update { it.copy(taskMessage = error) }
            // Still waiting in the outbox: a reload now would show the saved (old) plan and undo the drop on screen.
            if (error == null && app.sidecarmonitor.data.Outbox.items.value.any { it.path == "/api/tasks/order" }) return@launch
            loadWeek()
            runCatching { c.tasks() }.getOrNull()?.let { t -> _state.update { it.copy(tasks = t) } }
        }
    }

    fun moveTaskToDay(taskId: String, date: String?) {
        viewModelScope.launch {
            val c = client ?: return@launch
            try {
                val extra: Map<String, Any?> = if (date == null) mapOf("clearDate" to true) else mapOf("date" to date, "hardDeadline" to false)
                c.taskActionById(taskId, "edit", extra)
                _state.update { it.copy(taskMessage = null) }
            } catch (e: Exception) {
                _state.update { it.copy(taskMessage = e.message) }
            }
            loadWeek()
            runCatching { c.tasks() }.getOrNull()?.let { t -> _state.update { it.copy(tasks = t) } }
        }
    }

    fun toggleDone(row: TaskRow) {
        viewModelScope.launch {
            val c = client ?: return@launch
            try { c.taskActionById(row.id, if (row.status == "Done") "reopen" else "done") }
            catch (e: Exception) { _state.update { it.copy(taskMessage = e.message) } }
            loadWeek()
        }
    }

    /** Dismiss the to-do list's daily brief (hidden right away; the outbox makes sure the kiosk hears it). */
    fun dismissTaskBrief() {
        _state.update { s -> s.copy(tasks = s.tasks?.copy(brief = null)) }
        viewModelScope.launch { client?.taskBriefDismiss() }
    }

    /**
     * Adds a to-do. It shows at once (in today's day of the weekly plan, and in Today when dated today), then the
     * plan and lists are reloaded once the kiosk has it, so it never waits for a revisit. Offline it stays shown
     * and goes with the outbox.
     */
    fun addTask(title: String, pinToday: Boolean) {
        if (title.isBlank()) return
        val clean = title.trim()
        val temp = TaskRow(id = "pending-" + java.util.UUID.randomUUID().toString().take(8), title = clean,
            date = if (pinToday) java.time.LocalDate.now().toString() else null, dateLabel = if (pinToday) "Today" else null)
        _state.update { s ->
            val w = s.week
            val week = when {
                w == null -> null
                pinToday && w.days.any { it.isToday } -> w.copy(days = w.days.map { d -> if (d.isToday) d.copy(tasks = d.tasks + temp) else d })
                !pinToday -> w.copy(noDay = w.noDay + temp)
                else -> w
            }
            val tasks = s.tasks?.let { t ->
                if (pinToday) t.copy(views = t.views.copy(today = t.views.today + temp))
                else t.copy(views = t.views.copy(upcoming = t.views.upcoming + temp))
            }
            s.copy(week = week, tasks = tasks, taskMessage = null)
        }
        viewModelScope.launch {
            val c = client ?: run { dropPendingTask(temp.id, "Not paired with the kiosk, so the to-do wasn't added."); return@launch }
            try {
                c.addTask(clean, pinToday)
                val tasks = runCatching { c.tasks() }.getOrNull()
                _state.update { it.copy(tasks = tasks ?: it.tasks, taskMessage = null) }
                if (_state.value.week != null) loadWeek()
            } catch (e: SideCarClient.Queued) {
                _state.update { it.copy(taskMessage = e.message) } // stays shown; the outbox sends it
            } catch (e: Exception) {
                dropPendingTask(temp.id, e.message) // refused: it isn't coming, so the temporary row goes
            }
        }
    }

    /** Takes a refused to-do's temporary row out of the weekly plan and the lists again, with why. */
    private fun dropPendingTask(id: String, message: String?) {
        _state.update { s ->
            val week = s.week?.let { w ->
                w.copy(days = w.days.map { d -> d.copy(tasks = d.tasks.filterNot { it.id == id }) }, noDay = w.noDay.filterNot { it.id == id })
            }
            val tasks = s.tasks?.let { t ->
                t.copy(views = t.views.copy(today = t.views.today.filterNot { it.id == id }, upcoming = t.views.upcoming.filterNot { it.id == id }))
            }
            s.copy(week = week, tasks = tasks, taskMessage = message)
        }
    }

    /** Runs a task action on the kiosk (as you) and shows the saved result, or why it was refused. */
    fun taskAction(action: String, extra: Map<String, Any?> = emptyMap()) {
        val id = _state.value.openTask?.row?.id ?: return
        viewModelScope.launch {
            val c = client ?: return@launch
            _state.update { it.copy(taskBusy = true, taskMessage = null) }
            try {
                val updated = c.taskAction(id, action, extra)
                val msg = if (action == "take_pass") "The assistant is taking a pass. Check back in a minute." else null
                _state.update { it.copy(openTask = updated ?: it.openTask, tasks = c.tasks(), taskMessage = msg) }
            } catch (e: Exception) {
                // Refused (e.g. changed since you opened it): show why and reload the latest.
                val latest = runCatching { c.task(id) }.getOrNull()
                _state.update { it.copy(taskMessage = e.message, openTask = latest ?: it.openTask) }
            } finally {
                _state.update { it.copy(taskBusy = false) }
            }
        }
    }

    // ---- Voice assistant --------------------------------------------------------------------

    fun openAssistant(startListening: Boolean) {
        _state.update { it.copy(assistantOpen = true) }
        refreshLocalModel()
        if (startListening) talk()
    }

    /** The chat's mic button: on starts voice mode (or, while listening, means "Done"); off goes back to typing. */
    fun setVoiceMode(on: Boolean) {
        if (on) talk()
        else { stopTurn(); _state.update { it.copy(voiceMode = false) }; setAssistant(AssistantState.Idle, "Ask anything") }
    }

    /** New chat: the agent wraps up the old one (summary and facts) and the screen starts empty. */
    fun newChat() {
        stopTurn()
        endCurrentChat()
        // Keeps the last Cloud / Local choice.
        _state.update { it.copy(lines = emptyList(), voiceMode = false, conversation = newConversationId()) }
    }

    /** Leaving the current chat (New chat, or opening another from History): the kiosk does its memory pass. */
    private fun endCurrentChat() {
        val s = _state.value
        if (s.lines.isNotEmpty()) chat?.endConversation(s.conversation)
    }

    // ---- Saved chats (History) and Cloud / Local -------------------------------------------------

    /** Asks the kiosk what Local is (for the Cloud | Local switch). */
    fun refreshLocalModel() {
        viewModelScope.launch {
            val info = runCatching { client?.chats() }.getOrNull() ?: return@launch
            _state.update { it.copy(localModel = info.local) }
        }
    }

    /** The saved chats for History (the read cache's copy when the kiosk is out of reach; see [ChatsInfo.savedAt]). */
    suspend fun chats(): Result<app.sidecarmonitor.data.ChatsInfo?> {
        val c = client ?: return Result.failure(IllegalStateException("Not paired"))
        return runCatching { c.chats() }.onSuccess { info ->
            if (info != null && info.savedAt == null) _state.update { it.copy(localModel = info.local) }
        }
    }

    /** Cloud or Local for this chat (saved with it on the kiosk on the next message). */
    fun setChatLocal(local: Boolean) {
        if (local && _state.value.localModel?.available != true) return
        _state.update { it.copy(chatLocal = local) }
    }

    /** Opens a saved chat from History: its lines on screen, and the next messages continue it. Null when done, else why not. */
    suspend fun openSavedChat(id: String): String? {
        val c = client ?: return "Not paired"
        if (id == _state.value.conversation && _state.value.lines.isNotEmpty()) return null
        val saved = try { c.chat(id) } catch (e: Exception) { return "Couldn't open that chat: ${e.message ?: "the kiosk is out of reach"}" }
            ?: return "That chat is gone."
        // Pictures come from the kiosk (kept there 7 days) and are kept on the phone; older ones say "Picture (expired)".
        val app = getApplication<Application>()
        val pictures: Map<String, String?> = coroutineScope {
            saved.lines.flatMap { it.attachments.orEmpty() }.distinct().takeLast(40).map { id ->
                async { id to runCatching { Attachments.saved(app, c, id) ?: EXPIRED }.getOrNull() }
            }.map { it.await() }.toMap()
        }
        stopTurn()
        endCurrentChat()
        val lines = saved.lines.mapNotNull { l ->
            val ids = l.attachments.orEmpty()
            val shown = ids.mapNotNull { pictures[it]?.takeIf { p -> p != EXPIRED } }
            val expired = ids.count { pictures[it] == EXPIRED }
            val unreachable = ids.size - shown.size - expired
            val notes = listOfNotNull(
                when (expired) { 0 -> null; 1 -> "\uD83D\uDDBC Picture (expired)"; else -> "\uD83D\uDDBC $expired pictures (expired)" },
                when (unreachable) { 0 -> null; 1 -> "\uD83D\uDCF7 A picture (kiosk out of reach)"; else -> "\uD83D\uDCF7 $unreachable pictures (kiosk out of reach)" })
            val text = (notes + l.text).filter { it.isNotBlank() }.joinToString("\n")
            if (text.isBlank() && shown.isEmpty()) null
            else ChatLine(fromUser = l.role == "user", text = text, images = shown, local = l.role != "user" && isLocalModel(l.model))
        }
        _state.update { it.copy(lines = lines.takeLast(200), conversation = saved.id, voiceMode = false,
            chatLocal = saved.local && it.localModel?.available != false) }
        return null
    }

    /** Deletes a saved chat for good (live). If it's the one on screen, a new empty chat starts. Null when done, else why not. */
    suspend fun deleteSavedChat(id: String): String? {
        val c = client ?: return "Not paired"
        val error = c.deleteChat(id)
        if (error == null && id == _state.value.conversation) {
            stopTurn()
            _state.update { it.copy(lines = emptyList(), voiceMode = false, conversation = newConversationId()) }
        }
        return error
    }

    private companion object { const val EXPIRED = "\u0000expired" }

    private fun isLocalModel(model: String?) = model != null && (model.startsWith("local", ignoreCase = true) || model.contains("qwen", ignoreCase = true))

    // ---- Chat pictures -------------------------------------------------------------------------

    /**
     * Pictures picked in the chat (gallery or camera): downscaled now and kept until sent (at most 4). Opens the chat
     * if it isn't (the picker's answer can arrive after the app was recreated). Problems show above the message box.
     */
    fun addImages(uris: List<android.net.Uri>) {
        if (uris.isEmpty()) return
        _state.update { it.copy(assistantOpen = true, attachError = null) }
        viewModelScope.launch {
            var skipped = 0
            for ((i, uri) in uris.withIndex()) {
                // Pictures still being prepared (an earlier pick) count too, so two quick picks can't pass the limit.
                if (_state.value.let { it.pendingImages.size + it.attaching } >= Attachments.MAX_COUNT) { skipped = uris.size - i; break }
                _state.update { it.copy(attaching = it.attaching + 1) }
                val r = try { Attachments.prepareOrError(getApplication(), uri) } finally { _state.update { it.copy(attaching = (it.attaching - 1).coerceAtLeast(0)) } }
                r.onSuccess { f -> _state.update { it.copy(pendingImages = it.pendingImages + f.absolutePath) } }
                r.onFailure { e ->
                    android.util.Log.w("SideCarAttach", "Couldn't attach a picture", e)
                    _state.update { it.copy(attachError = "Couldn't add that picture: ${e.message ?: "it can't be read"}") }
                }
            }
            if (skipped > 0) _state.update { it.copy(attachError = "Up to ${Attachments.MAX_COUNT} pictures per message, so $skipped ${if (skipped == 1) "was" else "were"} left out") }
        }
    }

    fun clearAttachError() = _state.update { it.copy(attachError = null) }

    fun removePendingImage(path: String) = _state.update { it.copy(pendingImages = it.pendingImages - path) }

    /** The share sheet's Ask SideCar: opens the chat with the shared text in the box and the pictures attached. */
    fun openChatWith(text: String, images: List<String>) {
        _state.update {
            it.copy(assistantOpen = true, chatDraft = text,
                pendingImages = (it.pendingImages + images).distinct().take(Attachments.MAX_COUNT))
        }
    }

    fun consumeChatDraft() = _state.update { it.copy(chatDraft = null) }

    fun closeAssistant() {
        stopTurn()
        // The conversation stays open until New chat, so the history you see is what SideCar remembers.
        _state.update { it.copy(assistantOpen = false, assistant = AssistantState.Idle, voiceMode = false) }
    }

    /** Started by voice: after each spoken reply the mic reopens until you go quiet, say "that's all", or tap Stop. */
    private var voiceConversation = false

    private val endPhrases = setOf(
        "thanks", "thank you", "thanks a lot", "thank you very much", "no thanks", "no thank you", "that's all", "that is all",
        "that's it", "that's all thanks", "that's all thank you", "that's it thanks", "never mind", "nevermind", "stop",
        "goodbye", "bye", "done", "i'm done", "all set", "i'm all set", "nothing", "nope", "no", "we're done", "cancel",
    )

    private fun isEndPhrase(said: String): Boolean {
        var s = said.lowercase().filter { it.isLetter() || it == ' ' || it == '\'' || it == '’' }.replace('’', '\'').trim()
        for (prefix in listOf("ok ", "okay ", "great ", "perfect ", "cool ")) if (s.startsWith(prefix)) s = s.removePrefix(prefix).trim()
        return s.replace(" sidecar", "").trim() in endPhrases
    }

    /** Listen, then answer. Tapping Talk while listening means "Done": send what was heard. */
    fun talk() {
        if (_state.value.assistant == AssistantState.Listening) { recorder.stop(); return } // "Done"
        voiceConversation = true
        _state.update { it.copy(voiceMode = true) }
        listenAndRespond(followUp = false)
    }

    private fun listenAndRespond(followUp: Boolean) {
        stopTurn(keepConversation = true)
        turnJob = viewModelScope.launch {
            val c = client ?: return@launch
            try {
                setAssistant(AssistantState.Listening, if (followUp) "Go ahead… (or say “that's all”)" else "Listening…")
                val wav = recorder.record(onLevel = { level -> _state.update { it.copy(micLevel = level) } }, noSpeechMs = if (followUp) 8_000 else 8_000)
                _state.update { it.copy(micLevel = 0f) }
                if (wav.isEmpty()) {
                    voiceConversation = false
                    _state.update { it.copy(voiceMode = false) }
                    setAssistant(AssistantState.Idle, if (followUp) "Tap Talk to continue." else "Didn't catch that. Tap Talk to try again.")
                    return@launch
                }
                setAssistant(AssistantState.Thinking, "Thinking…")
                val heard = try { c.listen(wav) } catch (e: java.io.IOException) {
                    // Out of reach: keep the recording; it's transcribed and answered when the kiosk is back.
                    val item = Outbox.queueAsk("", Outbox.saveAudio(wav), conversation = _state.value.conversation)
                    addLine(ChatLine(true, "\uD83C\uDFA4 Voice message", outboxId = item.id))
                    voiceConversation = false
                    _state.update { it.copy(voiceMode = false) }
                    setAssistant(AssistantState.Idle, "Waiting to send: the kiosk is out of reach")
                    return@launch
                }
                if (heard.isBlank()) { voiceConversation = false; setAssistant(AssistantState.Idle, "Didn't catch that. Tap Talk to try again."); return@launch }
                if (followUp && isEndPhrase(heard)) {
                    voiceConversation = false
                    _state.update { it.copy(voiceMode = false) }
                    addLine(ChatLine(true, heard))
                    setAssistant(AssistantState.Idle, "Okay. Tap Talk anytime.")
                    return@launch
                }
                respond(heard)
                // Hands-free: reopen the mic for your answer or follow-up (after a beat, so it doesn't hear itself).
                if (voiceConversation && _state.value.assistantOpen) {
                    kotlinx.coroutines.delay(350)
                    if (voiceConversation && _state.value.assistantOpen) listenAndRespond(followUp = true)
                }
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                voiceConversation = false
                _state.update { it.copy(voiceMode = false) }
                showError(e.message ?: "Something went wrong")
            }
        }
    }

    /** Dictation for text fields (notes, answers): record, transcribe on the kiosk, return the words ("" if none). */
    suspend fun dictate(taskId: String? = null, onLevel: (Float) -> Unit = {}): String {
        val c = client ?: return ""
        val wav = recorder.record(onLevel = onLevel)
        if (wav.isEmpty()) return ""
        return try { c.listen(wav) } catch (e: java.io.IOException) {
            // Out of reach: the recording is kept and added to this to-do as a note when the kiosk is back.
            if (taskId != null) {
                Outbox.queueVoiceNote(taskId, Outbox.saveAudio(wav))
                _state.update { it.copy(taskMessage = "Saved your recording. It'll be added as a note when the kiosk is back in reach.") }
            }
            ""
        }
    }

    fun stopDictation() = recorder.stop()

    fun sendText(text: String) {
        val images = _state.value.pendingImages
        if (text.isBlank() && images.isEmpty()) return
        voiceConversation = false
        _state.update { it.copy(voiceMode = false, pendingImages = emptyList()) }
        stopTurn()
        turnJob = viewModelScope.launch {
            try { respond(text.trim(), images) }
            catch (e: kotlinx.coroutines.CancellationException) { throw e }
            catch (e: Exception) { showError(e.message ?: "Something went wrong") }
        }
    }

    fun stopTurn(keepConversation: Boolean = false) {
        if (!keepConversation) voiceConversation = false
        recorder.stop()
        player.stop()
        turnJob?.cancel()
        turnJob = null
        if (_state.value.assistant != AssistantState.Idle) setAssistant(AssistantState.Idle, "Tap Talk, or type below")
    }

    private suspend fun respond(text: String, images: List<String> = emptyList()) {
        val c = client ?: return
        addLine(ChatLine(true, text, images = images))
        // The chat this message belongs to, and Cloud / Local, as they were when it was sent.
        val conversation = _state.value.conversation
        val local = _state.value.chatLocal && _state.value.localModel?.available != false
        replyLocal = local
        // If you're looking at a task, "it" means that task.
        val context = _state.value.openTask?.row?.let { "[Context: the user is looking at task ${it.id} \"${it.title}\"]\n" } ?: ""
        fun queueForLater() {
            // Out of reach: the message (and its pictures) waits in the outbox and is answered when the kiosk is back.
            chatJob?.cancel(); chat = null
            val item = Outbox.queueAsk(context + text, images = images, conversation = conversation) // answered with Cloud
            _state.update { s ->
                val lines = s.lines.toMutableList()
                val i = lines.indexOfLast { it.fromUser && it.text == text && it.images == images }
                if (i >= 0) lines[i] = lines[i].copy(outboxId = item.id)
                s.copy(lines = lines)
            }
            setAssistant(AssistantState.Idle, "Waiting to send: the kiosk is out of reach")
        }
        var attachmentIds = emptyList<String>()
        if (images.isNotEmpty()) {
            setAssistant(AssistantState.Thinking, if (images.size == 1) "Sending the picture…" else "Sending ${images.size} pictures…")
            try { attachmentIds = Attachments.uploadAll(c, images) }
            catch (e: java.io.IOException) { queueForLater(); return }
            catch (e: IllegalStateException) { showError("Couldn't send the picture: ${e.message}"); return }
        }
        setAssistant(AssistantState.Thinking, "Thinking…")
        val connection = ensureChat()

        replyText = StringBuilder()
        replyId = null
        acceptedId = CompletableDeferred()
        replyDone = CompletableDeferred()
        if (!connection.sendWhenOpen(context + text, attachmentIds, conversation, local)) { queueForLater(); return }

        coroutineScope {
            // Speak while the reply is still streaming: each finished sentence is synthesized by the kiosk
            // (in parallel, ahead of time) and played in order. Much faster than waiting for the whole reply.
            val queue = Channel<String>(Channel.UNLIMITED)
            sentences = queue
            spokenUpTo = 0
            val audio = Channel<Deferred<ByteArray>>(Channel.UNLIMITED)
            val producer = launch {
                for (s in queue) audio.send(async(Dispatchers.IO) { c.speak(s) })
                audio.close()
            }
            val speaker = launch {
                var failed: String? = null
                for (clip in audio) {
                    try {
                        val wav = clip.await()
                        setAssistant(AssistantState.Speaking, "Speaking\u2026")
                        player.play(wav)
                    } catch (e: kotlinx.coroutines.CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        failed = e.message // keep going with the next sentence; the text is on screen
                    }
                }
                if (failed != null) setAssistant(AssistantState.Idle, "Couldn't play part of the reply: $failed")
            }

            withTimeout(180_000) {
                replyId = acceptedId!!.await()
                replyDone!!.await()
            }
            viewModelScope.launch { refreshOnce() }
            queueSentences(final = true)
            queue.close()
            producer.join()
            speaker.join()
            sentences = null
            if (_state.value.assistant != AssistantState.Idle) setAssistant(AssistantState.Idle, "Tap Talk, or type below")
        }
    }

    /** Queues the newly finished sentences of the streaming reply for speech (all of the rest when [final]). */
    private fun queueSentences(final: Boolean) {
        val q = sentences ?: return
        if (!_state.value.voiceMode) return // typed chats aren't spoken
        val text = replyText.toString()
        if (spokenUpTo > text.length) return
        var end = spokenUpTo
        if (final) end = text.length
        else {
            for (i in spokenUpTo until text.length - 1) {
                val ch = text[i]
                if ((ch == '.' || ch == '!' || ch == '?' || ch == '\n') && text[i + 1].isWhitespace() && i + 1 - spokenUpTo >= 8) end = i + 1
            }
        }
        if (end <= spokenUpTo) return
        val piece = text.substring(spokenUpTo, end).trim()
        spokenUpTo = end
        if (piece.any { it.isLetterOrDigit() }) q.trySend(piece)
    }

    private fun ensureChat(): SideCarClient.ChatConnection {
        chat?.let { if (chatJob?.isActive == true) return it }
        val connection = client!!.openChat()
        chat = connection
        chatJob = viewModelScope.launch { connection.events.collect(::onChatEvent) }
        return connection
    }

    private fun onChatEvent(e: ChatEvent) {
        when (e.type) {
            "accepted" -> if (acceptedId?.isActive == true) {
                replyId = e.id // set right away so the first reply chunks aren't dropped
                acceptedId?.complete(e.id ?: "")
            }
            "delta" -> if (e.id == replyId && e.text != null) {
                replyText.append(e.text)
                upsertReply(replyText.toString())
                queueSentences(final = false)
            }
            "message" -> if (e.id == replyId && !e.text.isNullOrBlank()) {
                // A turn can have several messages around tool calls; keep the latest full text.
                // Only re-sync speech if the full text still starts with what was already spoken.
                val spokenPrefix = replyText.substring(0, spokenUpTo.coerceAtMost(replyText.length))
                replyText = StringBuilder(e.text)
                if (!e.text.startsWith(spokenPrefix)) spokenUpTo = e.text.length // don't repeat or garble
                upsertReply(e.text)
            }
            "tool" -> if (e.id == replyId) {
                val label = toolLabel(e.name ?: "")
                setAssistant(AssistantState.Thinking, "$label\u2026")
                _state.update { s ->
                    val lines = s.lines.toMutableList()
                    if (lines.isNotEmpty() && !lines.last().fromUser) lines[lines.size - 1] = lines.last().copy(tools = lines.last().tools + label)
                    else lines += ChatLine(false, "", listOf(label), local = replyLocal)
                    s.copy(lines = lines)
                }
            }
            "idle" -> if (e.id == replyId) replyDone?.complete(replyText.toString())
            "error" -> {
                val msg = e.message ?: "The assistant had a problem"
                if (replyDone?.isActive == true) replyDone?.completeExceptionally(IllegalStateException(msg))
                else setAssistant(AssistantState.Idle, msg)
                if (e.id == null) { chatJob?.cancel(); chat = null } // connection-level problem: reconnect next time
            }
        }
    }

    /** What a tool call looks like in the chat ("Searching the web"). */
    private fun toolLabel(name: String) = when {
        name == "starting_local_model" -> "Starting the local model"
        name == "web_search" -> "Searching the web"
        name.startsWith("calendar") -> "Checking your calendars"
        name.startsWith("task") -> "Looking at your to-dos"
        name.startsWith("reminder") -> "Working on reminders"
        name.startsWith("home") -> "Talking to the house"
        name.contains("weather") -> "Checking the weather"
        name == "flight_search" -> "Searching flights"
        name.contains("camera") || name.contains("event") -> "Checking the cameras"
        else -> "Working"
    }

    private fun upsertReply(text: String) = _state.update { s ->
        val lines = s.lines.toMutableList()
        if (lines.isNotEmpty() && !lines.last().fromUser) lines[lines.size - 1] = lines.last().copy(text = text)
        else lines += ChatLine(false, text, local = replyLocal)
        s.copy(lines = lines)
    }

    /** Whether the reply being received comes from the local model (set when the message is sent). */
    private var replyLocal = false

    /** A failure shows up in the conversation (not just the status line), so a send never silently disappears. */
    private fun showError(message: String) {
        setAssistant(AssistantState.Idle, message)
        addLine(ChatLine(false, message, error = true))
    }

    private fun addLine(line: ChatLine) = _state.update { it.copy(lines = (it.lines + line).takeLast(200)) }

    private fun setAssistant(a: AssistantState, note: String) =
        _state.update { it.copy(assistant = a, assistantNote = note) }

    override fun onCleared() {
        recorder.stop(); player.stop()
    }
}
