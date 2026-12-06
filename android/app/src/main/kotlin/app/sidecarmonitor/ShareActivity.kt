package app.sidecarmonitor

import android.app.Application
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewModelScope
import app.sidecarmonitor.data.Attachments
import app.sidecarmonitor.data.NoteStore
import app.sidecarmonitor.data.NoteSync
import app.sidecarmonitor.data.OfflineCache
import app.sidecarmonitor.data.Outbox
import app.sidecarmonitor.data.PairingStore
import app.sidecarmonitor.data.ShareAnalysis
import app.sidecarmonitor.data.SideCarClient
import app.sidecarmonitor.ui.Fluent
import app.sidecarmonitor.ui.ShareScreen
import app.sidecarmonitor.ui.SideCarTheme
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.io.File

/**
 * SideCar in Android's share menu (links, text and pictures, one or several). Shows what was shared, asks the kiosk
 * what it is (POST /api/share/analyze) and offers actions, the kiosk's suggestions first. Opens in the sharing app's
 * task, so finishing goes straight back to where you were.
 */
class ShareActivity : ComponentActivity() {
    private val model: ShareModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        model.start(intent)
        setContent {
            SideCarTheme {
                androidx.compose.material3.Surface(Modifier.fillMaxSize(), color = Fluent.Page, contentColor = Fluent.Text) {
                    val state by model.state.collectAsStateWithLifecycle()
                    androidx.compose.runtime.LaunchedEffect(state.finished) { if (state.finished) finish() }
                    ShareScreen(state, onAction = model::act, onClose = ::finish, onAsk = ::askSideCar, onAnalyzePost = model::analyzePost)
                }
            }
        }
    }

    /** Ask SideCar: the app's chat opens with the shared text in the box and the pictures attached. */
    private fun askSideCar() {
        val s = model.state.value
        startActivity(Intent(this, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
            .putExtra(MainActivity.EXTRA_SHARE_TEXT, s.chatText())
            .putStringArrayListExtra(MainActivity.EXTRA_SHARE_IMAGES, ArrayList(s.images)))
        finish()
    }
}

data class ShareUi(
    val text: String = "",
    val subject: String? = null,
    val url: String? = null,
    val images: List<String> = emptyList(),
    val preparing: Boolean = true,
    /** Pictures beyond the first four aren't used. */
    val droppedImages: Int = 0,
    val paired: Boolean = false,
    val analyzing: Boolean = false,
    val analysis: ShareAnalysis? = null,
    /** Why there's no analysis (offline, an older kiosk, an error). */
    val note: String? = null,
    /** The action being done right now. */
    val working: String? = null,
    val result: String? = null,
    val resultOk: Boolean = true,
    val finished: Boolean = false,
    /** "Analyze post and comments" (LinkedIn links): running, its result, or why it couldn't. */
    val postAnalyzing: Boolean = false,
    val postAnalysis: String? = null,
    val postAnalysisError: String? = null,
) {
    /** A LinkedIn post link (linkedin.com/posts/, /feed/update/, /pulse/ or a lnkd.in short link): its comments can be analyzed. */
    val isLinkedInPost: Boolean get() = linkUrl?.let {
        Regex("""^https?://((www\.|[a-z]{2}\.)?linkedin\.com/(posts|feed/update|pulse)/|lnkd\.in/)""", RegexOption.IGNORE_CASE).containsMatchIn(it)
    } == true

    val title: String get() = analysis?.title?.takeIf { it.isNotBlank() } ?: subject?.takeIf { it.isNotBlank() }
        ?: text.lineSequence().firstOrNull { it.isNotBlank() && it.trim() != url }?.trim()?.take(90)
        ?: url ?: if (images.size > 1) "${images.size} pictures" else "A picture"

    val linkUrl: String? get() = analysis?.url?.takeIf { it.isNotBlank() } ?: url

    /** What goes in the chat box for Ask SideCar. */
    fun chatText(): String = listOfNotNull(subject?.takeIf { it.isNotBlank() && !text.contains(it) }, text.takeIf { it.isNotBlank() })
        .joinToString("\n").trim()
}

class ShareModel(app: Application) : AndroidViewModel(app) {
    private val _state = MutableStateFlow(ShareUi())
    val state: StateFlow<ShareUi> = _state
    private var started = false
    private var client: SideCarClient? = null
    private var reachable = false

    fun start(intent: Intent?) {
        if (started) return
        started = true
        val ctx = getApplication<Application>()
        Outbox.init(ctx)
        OfflineCache.init(ctx)
        val text = intent?.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()?.trim().orEmpty()
        val subject = intent?.getStringExtra(Intent.EXTRA_SUBJECT)?.trim()
        val url = Regex("""https?://\S+""").find(text)?.value?.trimEnd('.', ',', ')', ']', '>', '"', '\'')
        val uris = streams(intent)
        val pairing = PairingStore(ctx).load()
        client = pairing?.let { SideCarClient(it) }
        _state.value = ShareUi(text = text, subject = subject, url = url, paired = pairing != null, preparing = uris.isNotEmpty(),
            droppedImages = (uris.size - Attachments.MAX_COUNT).coerceAtLeast(0))
        viewModelScope.launch {
            // Shared pictures are only readable while this screen is open: copy (downscaled) into app storage first.
            val images = uris.take(Attachments.MAX_COUNT).mapNotNull { Attachments.prepare(ctx, it)?.absolutePath }
            _state.update { it.copy(images = images, preparing = false) }
            analyze()
        }
    }

    private fun streams(intent: Intent?): List<Uri> {
        intent ?: return emptyList()
        return when (intent.action) {
            Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra(Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
            Intent.ACTION_SEND -> listOfNotNull(intent.getParcelableExtra(Intent.EXTRA_STREAM, Uri::class.java))
            else -> emptyList()
        } // anything that isn't a picture is skipped when it's prepared
    }

    /** Live: skipped when the kiosk is out of reach (the actions still work through the outbox). */
    private suspend fun analyze() {
        val c = client ?: run { _state.update { it.copy(note = "This phone isn't paired with the kiosk yet. Save to Notes still works.") }; return }
        val s = _state.value
        if (s.text.isBlank() && s.images.isEmpty()) { _state.update { it.copy(note = "Nothing to look at was shared.") }; return }
        _state.update { it.copy(analyzing = true) }
        try {
            reachable = c.connect()
            if (!reachable) {
                _state.update { it.copy(analyzing = false, note = "The kiosk is out of reach. Actions are saved and sent when it's back.") }
                return
            }
            val ids = Attachments.uploadAll(c, s.images)
            val a = c.shareAnalyze(s.text.ifBlank { s.subject }, s.url, ids)
            _state.update { it.copy(analyzing = false, analysis = a) }
        } catch (e: java.io.IOException) {
            _state.update { it.copy(analyzing = false, note = "Couldn't reach the kiosk to look at it. The actions still work.") }
        } catch (e: Exception) {
            _state.update { it.copy(analyzing = false, note = e.message ?: "The kiosk couldn't work out what this is.") }
        }
    }

    /**
     * Analyze post and comments: the kiosk reads the post's comments and the assistant sums them up (a minute or two).
     * Live only: it needs the kiosk, so offline it says so instead of queueing.
     */
    fun analyzePost() {
        val s = _state.value
        if (s.postAnalyzing || s.working != null) return
        val c = client ?: run { _state.update { it.copy(postAnalysisError = "Pair this phone with the kiosk first (Settings in the SideCar app).") }; return }
        _state.update { it.copy(postAnalyzing = true, postAnalysisError = null) }
        viewModelScope.launch {
            if (!reachable) reachable = runCatching { c.connect() }.getOrDefault(false)
            if (!reachable) {
                _state.update { it.copy(postAnalyzing = false, postAnalysisError = "Analyzing needs the kiosk, and it's out of reach right now. Try again when you're back in reach.") }
                return@launch
            }
            val (analysis, error) = c.linkedInAnalyzePost(s.linkUrl)
            _state.update { it.copy(postAnalyzing = false, postAnalysis = analysis, postAnalysisError = error) }
        }
    }

    /** Runs an action: "note" here on the phone, the rest on the kiosk through the outbox. */
    fun act(action: String, whenText: String?) {
        if (_state.value.working != null) return
        _state.update { it.copy(working = action, result = null) }
        viewModelScope.launch {
            val (ok, message) = try {
                if (action == "note") saveNote() else sendAction(action, whenText)
            } catch (e: Exception) { false to (e.message ?: "Something went wrong") }
            _state.update { it.copy(working = null, result = message, resultOk = ok) }
            if (ok) { delay(1600); _state.update { it.copy(finished = true) } }
        }
    }

    private suspend fun sendAction(action: String, whenText: String?): Pair<Boolean, String> {
        val c = client ?: return false to "Pair this phone with the kiosk first (Settings in the SideCar app)."
        val s = _state.value
        val body = buildJsonObject {
            put("action", action)
            put("title", s.title)
            // After Analyze post and comments, the analysis is what's saved (with the link).
            val text = s.postAnalysis?.let { a ->
                "Post and comments analysis:\n$a" + (s.text.takeIf { it.isNotBlank() && it.trim() != s.linkUrl }?.let { "\n\n$it" } ?: "")
            } ?: s.text
            if (text.isNotBlank()) put("text", text)
            s.linkUrl?.let { put("url", it) }
            s.analysis?.summary?.takeIf { it.isNotBlank() }?.let { put("summary", it) }
            s.analysis?.kind?.let { put("kind", it) }
            if (!whenText.isNullOrBlank()) put("when", whenText.trim())
        }.toString()
        if (!reachable) reachable = runCatching { c.connect() }.getOrDefault(false)
        return when (val r = Outbox.send(c, "/api/share/action", body, "Share: ${actionLabel(action)}", s.images)) {
            is Outbox.Result.Sent -> true to (runCatching {
                (kotlinx.serialization.json.Json.parseToJsonElement(r.body) as kotlinx.serialization.json.JsonObject)["message"]
                    ?.let { (it as kotlinx.serialization.json.JsonPrimitive).content }
            }.getOrNull()?.takeIf { it.isNotBlank() } ?: "Done")
            is Outbox.Result.Offline -> true to "Saved. It'll go to the kiosk as soon as it's back in reach."
            is Outbox.Result.Refused -> false to r.reason
        }
    }

    /** Save to Notes: a note in the Inbox folder (title, summary, link, the shared text, the pictures); synced to the kiosk. */
    private suspend fun saveNote(): Pair<Boolean, String> = withContext(Dispatchers.IO) {
        val ctx = getApplication<Application>()
        val s = _state.value
        val store = NoteStore(ctx)
        val inbox = File(store.root, "Inbox").apply { mkdirs() }
        val file = store.newNote(inbox, s.title)
        val note = store.read(file)
        val body = buildString {
            s.analysis?.summary?.takeIf { it.isNotBlank() }?.let { append(it.trim()).append("\n\n") }
            s.linkUrl?.let { append(it).append("\n\n") }
            s.postAnalysis?.let { append("## Post and comments analysis\n\n").append(it.trim()).append("\n\n") }
            val rest = s.text.takeIf { it.isNotBlank() && it.trim() != s.linkUrl }
            if (rest != null) append(rest.lines().joinToString("\n") { "> $it" }).append("\n\n")
            for (path in s.images) {
                val f = File(path)
                if (!f.exists()) continue
                val rel = store.saveImage(file, f.name, "image/jpeg", f.readBytes())
                append("![](").append(rel).append(")\n\n")
            }
            append("_Shared from the phone · ").append(java.time.LocalDateTime.now().format(java.time.format.DateTimeFormatter.ofPattern("MMM d, h:mm a"))).append("_\n")
        }
        store.save(note, body)
        NoteSync.syncSoon(ctx, 0)
        true to "Saved to Notes › Inbox"
    }

    companion object {
        fun actionLabel(action: String) = when (action) {
            "todo" -> "Make a to-do"; "remind" -> "Remind me"; "calendar" -> "Add to calendar"; "idea" -> "Idea evidence"
            "pmcollab" -> "Send to PMCollab"; "note" -> "Save to Notes"; "ask" -> "Ask SideCar"; else -> action
        }
    }
}
