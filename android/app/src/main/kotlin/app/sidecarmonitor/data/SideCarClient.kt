package app.sidecarmonitor.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.put
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.X509TrustManager

// ---- What the kiosk sends back -------------------------------------------------------------

@Serializable
data class KioskStatus(
    val weather: JsonObject? = null,
    val weatherSummary: String = "",
    val cameras: List<CameraInfo> = emptyList(),
    val activity: List<ActivityItem> = emptyList(),
)

@Serializable
/** [battery]: a battery camera, woken only on request (a page left open never wakes it). */
data class CameraInfo(val index: Int, val name: String, val live: Boolean, val battery: Boolean = false)

/** A camera picture from the kiosk and when it was taken (battery cameras: possibly a while ago). */
class CameraPicture(val bytes: ByteArray, val at: java.time.OffsetDateTime?)

@Serializable
data class ActivityItem(
    val camera: String,
    val kind: String,
    val start: String,
    val active: Boolean,
    val duration: String,
    val id: String = "",
    /** Pictures the kiosk took when it happened: 1 = start, 2 = when it became a person or vehicle. */
    val snapshots: List<Int> = emptyList(),
    /** The decision model's label for the picture, e.g. "Delivery · FYI" (empty until judged). */
    val ai: String = "",
    val attention: String = "",
    /** "camera", "door" (doors, locks, garage, alarms), "house" (automations), "weather" (weather alerts) or "sidecar" (SideCar's own actions). */
    val source: String = "camera",
    val alert: Boolean = false,
    /** Shown in Activity by default (the kiosk's one rule); routine events hide behind "Show all". Older kiosks don't send it. */
    val worth: Boolean = true,
    /** Cleared from the feed (still shown in History). */
    val cleared: Boolean = false,
    /** One line of context, e.g. a weather alert's "from NW, average 11 mph; forecast had gusts of 9 mph". */
    val detail: String = "",
    /** What the picture shows in words, one sentence per person, animal or vehicle (arrives after the label; null until then). */
    val description: String? = null,
)

@Serializable
data class HomeDevice(val name: String, val domain: String, val state: String, val area: String, val on: Boolean)

@Serializable
data class HomeScript(val tool: String, val name: String)

/** The kiosk's Home Assistant view: devices by room, scripts, recent actions, and whether SideCar's control is paused. */
@Serializable
data class HomeInfo(
    val available: Boolean = false,
    val paused: String? = null,
    val lightsOn: Int = 0,
    val lights: Int = 0,
    val devices: List<HomeDevice> = emptyList(),
    val scripts: List<HomeScript> = emptyList(),
    val recent: List<String> = emptyList(),
)

@Serializable
data class LiPost(
    val id: String, val author: String = "", val authorUrl: String = "", val headline: String = "", val age: String = "",
    val context: String = "", val text: String = "", val link: String = "", val promoted: Boolean = false,
    val signal: Boolean = false, val yours: String? = null, val score: Double = 0.0,
    /** You shared it to SideCar ("Shared by you"); [postLink]: the link is the post itself (comments can be analyzed). */
    val shared: Boolean = false, val postLink: Boolean = false, val analysis: String = "",
)

@Serializable
data class LinkedInInfo(
    val available: Boolean = false, val running: Boolean = false, val needsAttention: Boolean = false,
    val lastRun: String? = null, val lastRunResult: String = "", val digest: String = "",
    val signal: List<LiPost> = emptyList(), val noise: List<LiPost> = emptyList(),
    val podcast: LiPodcast = LiPodcast(),
    val health: String = "", val sources: List<LiSource> = emptyList(),
)

@Serializable
data class LiPodcast(
    val status: String = "", val at: String? = null, val seconds: Double = 0.0, val posts: Int = 0,
    val cleared: Boolean = false, val candidates: Int = 0, val hasNews: Boolean = false,
    /** A written briefing exists (View can show it); its audio is recorded (Play starts at once). */
    val text: Boolean = false, val audio: Boolean = false,
    /** Where each paragraph starts (seconds) and the posts it covers, for "Now discussing". */
    val segments: List<PodSegment> = emptyList(),
) {
    fun postsAt(seconds: Double): List<String> = segments.lastOrNull { it.start <= seconds + 0.3 }?.posts.orEmpty()
}

/** One run of a written briefing paragraph: text ([t]) or a post reference ([p], where its icon goes). */
@Serializable
data class BriefingPart(val t: String? = null, val p: String? = null)

/** A written briefing for View: paragraphs, and the details of every post they refer to (decoded per feed). */
@Serializable
data class BriefingTextInfo(
    val at: String? = null, val cleared: Boolean = false, val hasNews: Boolean = false, val available: Boolean = false,
    val paragraphs: List<List<BriefingPart>> = emptyList(),
    val posts: Map<String, kotlinx.serialization.json.JsonElement> = emptyMap(),
)

@Serializable
data class PodSegment(val start: Double = 0.0, val posts: List<String> = emptyList())

@Serializable
data class LiPerson(val url: String, val name: String = "", val headline: String = "", val summary: String = "", val posts: List<LiPost> = emptyList())

@Serializable
data class ReminderItem(val id: String, val text: String, val dueText: String = "", val repeats: String = "", val snoozes: Int = 0)

@Serializable
data class RemindersInfo(val available: Boolean = false, val due: List<ReminderItem> = emptyList())

@Serializable
data class XPost(
    val id: String, val author: String = "", val username: String = "", val authorId: String = "", val text: String = "",
    val created: String = "", val likes: Int = 0, val reposts: Int = 0, val replies: Int = 0, val repost: Boolean = false,
    val link: String = "", val signal: Boolean = false, val yours: String? = null, val saved: Boolean = false, val analysis: String = "",
)

@Serializable
data class XAccountInfo(val id: String = "", val name: String = "", val username: String = "", val seen: Int = 0, val signal: Int = 0, val noise: Int = 0)

@Serializable
data class XInfo(
    val available: Boolean = false, val busy: Boolean = false, val lastUpdate: String? = null, val lastResult: String = "", val postsRead: Int = 0,
    val signal: List<XPost> = emptyList(), val noise: List<XPost> = emptyList(), val saved: List<XPost> = emptyList(),
    val listCandidates: List<XAccountInfo> = emptyList(), val noisy: List<XAccountInfo> = emptyList(),
    val podcast: LiPodcast = LiPodcast(), val health: String = "",
)

@Serializable
data class IdeaEvidence(val source: String = "", val author: String = "", val quote: String = "", val link: String = "", val at: String = "")

@Serializable
data class IdeaInfo(
    val id: String = "", val kind: String = "", val kindLabel: String = "", val title: String = "", val pitch: String = "", val why: String = "",
    val whoPays: String = "", val smallest: String = "", val effort: String = "", val score: Int = 0, val status: String = "",
    val pmcollab: Boolean = false, val sources: Int = 0, val evidence: List<IdeaEvidence> = emptyList(), val signal: String? = null,
    /** Score change over the last 7 days, the latest re-scoring line and research note, and recent score history. */
    val trend: Int = 0, val lastChange: String = "", val research: String = "", val history: List<IdeaScore> = emptyList(),
    val bothFeeds: Boolean = false, val evidenceCount: Int = 0,
    val deferred: Boolean = false, val deferredAt: String? = null, val deferScore: Int = 0,
    /** "Matured since you deferred it: ..." when it came back on its own (shown for two weeks). */
    val matured: String? = null,
    /** Sent to PMCollab (off the main list, in filter=sent), when, and the questions asked about it (Ask), oldest first. */
    val sent: Boolean = false, val sentAt: String? = null, val qa: List<IdeaQa> = emptyList(),
    /** Revenue plays (kind pmcollab-revenue): how it makes money, time to first revenue, human effort; what "why" means. */
    val revenue: Boolean = false, val revenueModel: String = "", val firstRevenue: String = "", val humanEffort: String = "",
    val whyLabel: String = "",
)

@Serializable
data class IdeaQa(val at: String = "", val question: String = "", val answer: String = "")

@Serializable
data class IdeaScore(val at: String = "", val score: Int = 0, val reason: String = "")

@Serializable
data class IdeasInfo(val available: Boolean = false, val busy: Boolean = false, val lastResult: String = "", val ideas: List<IdeaInfo> = emptyList(),
                     val pmcollab: Boolean = false, val deferredCount: Int = 0, val sentCount: Int = 0)

@Serializable
data class MailItem(val id: String = "", val from: String = "", val subject: String = "", val received: String = "", val folder: String = "",
                    val why: String = "", val summary: String = "", val flag: Boolean = false, val link: String = "",
                    val canReturn: Boolean = false, val returned: Boolean = false)

/** A digest line's Actions for one message: unsubscribe links (open the page / a mail draft; never sent for you) and the thread size. */
@Serializable
data class MailItemActions(val unsubscribeUrl: String = "", val unsubscribeMailto: String = "", val link: String = "", val threadCount: Int = 0, val error: String? = null)

@Serializable
data class MailThread(val subject: String = "", val count: Int = 0, val summary: String = "")

@Serializable
data class MailDigest(val id: String = "", val at: String = "", val title: String = "", val counts: String = "", val text: String = "", val status: String = "", val sorted: Int = 0,
                      val kept: Int = 0, val audio: Boolean = false, val items: List<MailItem> = emptyList(), val order: List<String> = emptyList())

@Serializable
data class MailInfo(val available: Boolean = false, val trial: Boolean = false, val busy: Boolean = false, val lastResult: String = "", val catchUp: String = "", val progress: String = "", val catchingUp: Boolean = false,
                    /** Open digests under 40 messages nobody has heard: Combine regroups them into ~50. */
                    val smallDigests: Int = 0,
                    val folders: List<String> = emptyList(), val digests: List<MailDigest> = emptyList())

@Serializable
data class FeedSummary(val signal: Int = 0, val newest: String? = null)

@Serializable
data class HouseSummary(val paused: String? = null, val lightsOn: Int = 0, val lights: Int = 0, val locks: Int = 0, val unlocked: List<String> = emptyList())

@Serializable
data class HomeSummary(val x: FeedSummary? = null, val linkedin: FeedSummary? = null, val house: HouseSummary? = null, val weatherNext: String? = null,
                       val workstream: WorkStreamSummary? = null, val stocks: StocksSummary? = null)

@Serializable
data class LiSource(val author: String = "", val headline: String = "", val authorUrl: String = "", val posts: Int = 0, val signal: Int = 0, val ads: Int = 0, val suppressed: Boolean = false)

@Serializable
data class MeetingInfo(
    val key: String = "", val calendar: String = "", val subject: String = "", val start: String = "", val end: String = "",
    val location: String = "", val organizer: String = "", val joinUrl: String = "", val showAs: String = "", val response: String = "",
    val worthPrep: Boolean = false, val prep: String = "",
)

@Serializable
data class MeetingsInfo(val available: Boolean = false, val leadMinutes: Int = 30, val meetings: List<MeetingInfo> = emptyList())

@Serializable
data class ForecastInfo(
    val updated: String = "", val station: String = "", val highlights: List<String> = emptyList(), val hours: List<String> = emptyList(),
    val days: List<String> = emptyList(), val error: String? = null,
    val hourly: List<ForecastHour> = emptyList(), val daily: List<ForecastDay> = emptyList(),
)

@Serializable
data class ForecastHour(val time: String = "", val icon: String = "", val temp: String = "", val conditions: String = "", val rain: String = "", val wind: String = "")

@Serializable
data class ForecastDay(
    val day: String = "", val date: String = "", val icon: String = "", val conditions: String = "", val high: String = "", val low: String = "",
    val highC: Double? = null, val lowC: Double? = null, val rain: String = "", val sunrise: String? = null, val sunset: String? = null,
)

@Serializable
data class CalEventInfo(
    val calendar: String = "", val subject: String = "", val start: String = "", val end: String = "", val allDay: Boolean = false,
    val showAs: String = "", val location: String = "", val joinUrl: String = "", val organizer: String = "", val webLink: String = "",
)

@Serializable
data class CalDay(val available: Boolean = false, val date: String = "", val calendars: List<String> = emptyList(), val events: List<CalEventInfo> = emptyList())

@Serializable
data class BriefInfo(val available: Boolean = false, val kind: String = "", val title: String = "", val at: String = "", val text: String = "", val dismissed: Boolean = false)

/** What the kiosk made of something shared to SideCar (POST /api/share/analyze). */
@Serializable
data class ShareAnalysis(val kind: String = "other", val title: String = "", val summary: String = "", val suggested: List<String> = emptyList(), val url: String? = null)

/** What a 404 means on a write: the kiosk is older than the phone app. */
const val NOT_ON_KIOSK = "The kiosk doesn't know this yet (it needs an update)"

/** Saved chats on the kiosk (GET /api/chats); [savedAt] is set when this is the read cache's copy (kiosk out of reach). */
@Serializable
data class ChatSummary(val id: String, val title: String = "", val created: String? = null, val updated: String? = null,
                       val count: Int = 0, val local: Boolean = false, val preview: String = "",
                       /** "car" / "watch" when the chat started in Car mode or on the watch (a badge in History); null otherwise. */
                       val source: String? = null)
@Serializable
data class LocalModelInfo(val available: Boolean = false, val name: String = "", val running: Boolean = false)
@Serializable
data class ChatsInfo(val chats: List<ChatSummary> = emptyList(), val local: LocalModelInfo = LocalModelInfo(),
                     @kotlinx.serialization.Transient val savedAt: Long? = null)
@Serializable
data class SavedChatLine(val role: String = "", val text: String = "", val at: String? = null, val model: String? = null,
                         val attachments: List<String>? = null)
/** One saved chat (GET /api/chats/{id}). */
@Serializable
data class SavedChat(val id: String, val title: String = "", val local: Boolean = false, val lines: List<SavedChatLine> = emptyList(),
                     val source: String? = null)

/** One message from the agent over the chat WebSocket. */
data class ChatEvent(val type: String, val id: String?, val text: String?, val name: String?, val message: String?)

/**
 * Talks to the kiosk gateway over HTTPS. Trust comes from pinning: the kiosk's self-signed certificate
 * is accepted only if its SHA-256 matches the fingerprint from the pairing QR code, and every request
 * carries the pairing key. Tries the home address first, then Tailscale.
 */
class SideCarClient(private val pairing: Pairing) {
    // coerceInputValues: a null (or unknown enum value) the kiosk sends for a field the app treats as required uses that
    // field's default instead of throwing and crashing the screen.
    private val json = Json { ignoreUnknownKeys = true; coerceInputValues = true }
    private val client: OkHttpClient
    @Volatile private var base: String = pairing.addresses.first()

    init {
        val pin = PinnedTrustManager(pairing.cert)
        val ssl = SSLContext.getInstance("TLS").apply { init(null, arrayOf(pin), null) }
        client = OkHttpClient.Builder()
            .sslSocketFactory(ssl.socketFactory, pin)
            // The certificate itself is pinned, so the IP/hostname in the URL doesn't need to match it.
            .hostnameVerifier { _, _ -> true }
            .connectTimeout(4, TimeUnit.SECONDS)
            .readTimeout(90, TimeUnit.SECONDS)
            .pingInterval(20, TimeUnit.SECONDS)
            .addInterceptor { chain ->
                chain.proceed(chain.request().newBuilder().header("Authorization", "Bearer ${pairing.key}").build())
            }
            // Short outages: reads fall back to the last saved copy instead of failing (see OfflineCache).
            .addInterceptor(OfflineCache.interceptor)
            .build()
    }

    /** Which address is in use, for display ("Home" or "Tailscale"). */
    val connectionLabel: String
        get() = if (base.contains("://100.")) "via Tailscale" else "on home Wi-Fi"

    /** Finds an address that answers, trying each in order. */
    suspend fun connect(): Boolean = withContext(Dispatchers.IO) {
        for (address in pairing.addresses) {
            val ok = runCatching {
                client.newCall(Request.Builder().url("$address/api/ping").build()).execute().use { it.isSuccessful }
            }.getOrDefault(false)
            if (ok) { base = address; return@withContext true }
        }
        false
    }

    suspend fun status(): KioskStatus = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/status").build()).use { json.decodeFromString(it.body.string()) }
    }

    suspend fun snapshot(index: Int): ByteArray = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/cameras/$index/snapshot").build()).use { it.body.bytes() }
    }

    suspend fun home(): HomeInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/home").build()).use { json.decodeFromString(it.body.string()) }
    }

    /**
     * Any write to the kiosk goes through the outbox: saved first, sent with an Idempotency-Key, kept and retried if
     * the kiosk can't be reached. Returns null when it was sent or is waiting to send, or the kiosk's reason when it
     * refused.
     */
    private suspend fun postJson(path: String, body: kotlinx.serialization.json.JsonObject): String? =
        Outbox.post(this, path, body.toString(), labelFor(path))

    /** One attempt at a write: Sent, Offline (retry later) or Refused (the kiosk said no; don't retry). */
    suspend fun postRaw(path: String, body: String, key: String): Outbox.Result = withContext(Dispatchers.IO) {
        val req = Request.Builder().url("$base$path").header("Idempotency-Key", key)
            .post(body.toRequestBody("application/json".toMediaType())).build()
        try {
            client.newCall(req).execute().use { r ->
                val text = r.body.string()
                when {
                    r.isSuccessful -> Outbox.Result.Sent(text)
                    r.code >= 500 || r.code == 408 || r.code == 429 -> Outbox.Result.Offline("Kiosk returned HTTP ${r.code}")
                    else -> Outbox.Result.Refused(runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                        ?: if (r.code == 404) NOT_ON_KIOSK else "The kiosk refused it (HTTP ${r.code})")
                }
            }
        } catch (e: java.io.IOException) { Outbox.Result.Offline(e.message ?: "Can't reach the kiosk") }
    }

    /** Uploads a picture (POST /api/attachments, raw bytes). Sent's body is `{ "id": "att_...", "kind": "image" }`. */
    suspend fun uploadAttachment(file: java.io.File, key: String): Outbox.Result = withContext(Dispatchers.IO) {
        val type = when (file.extension.lowercase()) { "png" -> "image/png"; "webp" -> "image/webp"; else -> "image/jpeg" }
        try {
            val req = Request.Builder().url("$base/api/attachments?name=" + java.net.URLEncoder.encode(file.name, "UTF-8"))
                .header("Idempotency-Key", key)
                .post(file.readBytes().toRequestBody(type.toMediaType())).build()
            uploadClient.newCall(req).execute().use { r ->
                val text = r.body.string()
                when {
                    r.isSuccessful -> Outbox.Result.Sent(text)
                    r.code >= 500 || r.code == 408 || r.code == 429 -> Outbox.Result.Offline("Kiosk returned HTTP ${r.code}")
                    r.code == 404 -> Outbox.Result.Refused("The kiosk can't take pictures yet (it needs an update)")
                    else -> Outbox.Result.Refused(runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                        ?: "The kiosk refused the picture (HTTP ${r.code})")
                }
            }
        } catch (e: java.io.FileNotFoundException) { Outbox.Result.Refused("The picture is no longer on the phone") }
        catch (e: java.io.IOException) { Outbox.Result.Offline(e.message ?: "Can't reach the kiosk") }
    }

    private val uploadClient: OkHttpClient by lazy { client.newBuilder().writeTimeout(60, TimeUnit.SECONDS).build() }
    private val analyzeClient: OkHttpClient by lazy {
        client.newBuilder().apply { interceptors().remove(OfflineCache.interceptor) }.readTimeout(150, TimeUnit.SECONDS).build()
    }

    /**
     * Works out what something shared to SideCar is (POST /api/share/analyze, an agent turn: up to ~90 s). Throws
     * IOException when the kiosk can't be reached and IllegalStateException with a readable reason otherwise.
     */
    suspend fun shareAnalyze(text: String?, url: String?, attachments: List<String>): ShareAnalysis = withContext(Dispatchers.IO) {
        val body = buildJsonObject {
            if (!text.isNullOrBlank()) put("text", text)
            if (!url.isNullOrBlank()) put("url", url)
            if (attachments.isNotEmpty()) put("attachments", kotlinx.serialization.json.JsonArray(attachments.map { kotlinx.serialization.json.JsonPrimitive(it) }))
        }.toString()
        val req = Request.Builder().url("$base/api/share/analyze").post(body.toRequestBody("application/json".toMediaType())).build()
        analyzeClient.newCall(req).execute().use { r ->
            val t = r.body.string()
            when {
                r.isSuccessful -> json.decodeFromString<ShareAnalysis>(t)
                r.code == 404 -> throw IllegalStateException("The kiosk can't look at shared things yet (it needs an update).")
                else -> throw IllegalStateException(runCatching { json.parseToJsonElement(t).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                    ?: "The kiosk couldn't work it out (HTTP ${r.code})")
            }
        }
    }

    // Note sync needs the kiosk's live answers: no read cache (a saved copy would look like the kiosk's state).
    private val liveClient: OkHttpClient by lazy {
        client.newBuilder().apply { interceptors().remove(OfflineCache.interceptor) }.build()
    }

    /** A live request for note sync: (HTTP status, body text). Throws IOException when the kiosk can't be reached. */
    fun live(method: String, path: String, body: okhttp3.RequestBody? = null): Pair<Int, String> {
        val req = Request.Builder().url("$base$path").method(method, body).build()
        liveClient.newCall(req).execute().use { r -> return r.code to r.body.string() }
    }

    /**
     * A camera's picture: [thumb] ~640 px for grids. Battery cameras answer with their last picture unless [fresh]
     * (which wakes them, a few seconds). Null when there's none yet. Throws IOException when the kiosk is out of reach.
     */
    suspend fun cameraPicture(index: Int, thumb: Boolean, fresh: Boolean = false): CameraPicture? = withContext(Dispatchers.IO) {
        val url = "$base/api/cameras/$index/snapshot?size=${if (thumb) "thumb" else "full"}" + (if (fresh) "&fresh=1" else "")
        liveClient.newCall(Request.Builder().url(url).build()).execute().use { r ->
            if (!r.isSuccessful) return@withContext null
            CameraPicture(r.body.bytes(), r.header("X-Snapshot-At")?.let { runCatching { java.time.OffsetDateTime.parse(it) }.getOrNull() })
        }
    }

    /** Where a camera's live video (FLV) streams from, and a data source that reaches it through the pinned connection. */
    fun cameraLiveUrl(index: Int, hd: Boolean): String = "$base/api/cameras/$index/live" + (if (hd) "?hd=1" else "")
    fun videoDataSource(): androidx.media3.datasource.DataSource.Factory =
        androidx.media3.datasource.okhttp.OkHttpDataSource.Factory(liveClient)

    // ---- Briefing View (read the briefing instead of hearing it); [feed] is "x" or "linkedin" ----

    /** Writes the briefing's text if there's no current one (no audio). Returns at once; poll [briefingText]. */
    suspend fun briefingTextPrepare(feed: String) = withContext(Dispatchers.IO) {
        runCatching { live("POST", "/api/$feed/podcast/text", "{}".toRequestBody("application/json".toMediaType())) }
    }

    suspend fun briefingText(feed: String): BriefingTextInfo? = withContext(Dispatchers.IO) {
        runCatching { live("GET", "/api/$feed/podcast/text") }.getOrNull()?.takeIf { it.first < 400 }?.let { json.decodeFromString<BriefingTextInfo>(it.second) }
    }

    /**
     * Tag one post (reading view, "Now discussing", a post's ⋯ menu): a "LinkedIn/X Followup: ..." to-do linked to that
     * post, with [note] as a note on it. Sent with an Idempotency-Key; out of reach, it waits in the outbox. Returns what to show.
     */
    suspend fun briefingTagPost(feed: String, postId: String, note: String = ""): String = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("id", postId); put("text", note) }.toString()
        val key = Outbox.newId()
        try {
            client.newCall(Request.Builder().url("$base/api/$feed/podcast/tag-post").header("Idempotency-Key", key)
                .post(body.toRequestBody("application/json".toMediaType())).build()).execute().use { r ->
                val text = r.body.string()
                if (!r.isSuccessful) "Couldn't save the follow-up (HTTP ${r.code})"
                else runCatching { json.parseToJsonElement(text).jsonObject["reply"]?.jsonPrimitive?.content }.getOrNull() ?: "Saved a follow-up to-do"
            }
        } catch (e: java.io.IOException) {
            Outbox.queuePost("/api/$feed/podcast/tag-post", body, if (feed == "x") "X tag" else "LinkedIn tag", key)
            "Tag saved; it'll reach the kiosk when it's back in reach"
        }
    }

    fun xPostFrom(e: kotlinx.serialization.json.JsonElement): XPost? = runCatching { json.decodeFromJsonElement<XPost>(e) }.getOrNull()
    fun liPostFrom(e: kotlinx.serialization.json.JsonElement): LiPost? = runCatching { json.decodeFromJsonElement<LiPost>(e) }.getOrNull()

    /** Live raw bytes (a note's image), or null if the kiosk doesn't have it. Throws IOException when out of reach. */
    fun liveBytes(path: String): ByteArray? {
        liveClient.newCall(Request.Builder().url("$base$path").build()).execute().use { r ->
            return if (r.isSuccessful) r.body.bytes() else null
        }
    }

    // ---- Saved chats ----

    /** The saved chats and what Local is. Null when the kiosk doesn't have chats yet (404). Throws when out of reach and nothing is saved. */
    suspend fun chats(): ChatsInfo? = withContext(Dispatchers.IO) {
        client.newCall(Request.Builder().url("$base/api/chats").build()).execute().use { r ->
            if (r.code == 404) return@withContext null
            if (!r.isSuccessful) throw IllegalStateException("Kiosk returned HTTP ${r.code}")
            json.decodeFromString<ChatsInfo>(r.body.string()).copy(savedAt = r.header("X-SideCar-Saved-At")?.toLongOrNull())
        }
    }

    /** One saved chat's lines (the read cache's copy when out of reach). Null when it's gone. */
    suspend fun chat(id: String): SavedChat? = withContext(Dispatchers.IO) {
        client.newCall(Request.Builder().url("$base/api/chats/$id").build()).execute().use { r ->
            if (r.code == 404) return@withContext null
            if (!r.isSuccessful) throw IllegalStateException("Kiosk returned HTTP ${r.code}")
            json.decodeFromString<SavedChat>(r.body.string())
        }
    }

    /**
     * A picture from a saved chat (GET /api/attachments/{id}; the kiosk keeps them 7 days), live (not the read cache:
     * the phone keeps its own copy). Null once the kiosk no longer has it; throws IOException when out of reach.
     */
    suspend fun savedAttachment(id: String): ByteArray? = withContext(Dispatchers.IO) {
        liveClient.newCall(Request.Builder().url("$base/api/attachments/$id").build()).execute().use { r ->
            when {
                r.isSuccessful -> r.body.bytes()
                r.code == 404 -> null
                else -> throw java.io.IOException("Kiosk returned HTTP ${r.code}")
            }
        }
    }

    /** Deletes a saved chat for good (live, never queued). Null when done, else why not. */
    suspend fun deleteChat(id: String): String? = withContext(Dispatchers.IO) {
        try {
            val (code, text) = live("POST", "/api/chats/$id/delete", "{}".toRequestBody("application/json".toMediaType()))
            when {
                code < 400 -> null
                code == 404 -> NOT_ON_KIOSK
                else -> runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                    ?: "The kiosk couldn't delete it (HTTP $code)"
            }
        } catch (e: java.io.IOException) { "The kiosk is out of reach, so the chat can't be deleted right now." }
    }

    /**
     * A chat message answered as one turn (no live connection needed): queued chat messages, Car mode and the watch.
     * [source] ("car" / "watch") marks a new [conversation] started outside the chat screen (a badge in History).
     * Throws IOException to retry later.
     */
    suspend fun ask(text: String, key: String, attachments: List<String> = emptyList(), conversation: String? = null,
                    source: String? = null): String = withContext(Dispatchers.IO) {
        val body = buildJsonObject {
            put("text", text)
            if (conversation != null) put("conversation", conversation)
            if (conversation != null && source != null) put("source", source)
            if (attachments.isNotEmpty()) put("attachments", kotlinx.serialization.json.JsonArray(attachments.map { kotlinx.serialization.json.JsonPrimitive(it) }))
        }.toString()
        when (val r = postRaw("/api/ask", body, key)) {
            is Outbox.Result.Sent -> json.parseToJsonElement(r.body).jsonObject["reply"]?.jsonPrimitive?.content ?: ""
            is Outbox.Result.Offline -> throw java.io.IOException(r.reason)
            is Outbox.Result.Refused -> throw IllegalStateException(r.reason)
        }
    }

    private fun labelFor(path: String) = when {
        path.startsWith("/api/tasks") -> "To-do change"
        path.startsWith("/api/reminders") -> "Reminder"
        path.startsWith("/api/home") -> "House control"
        path.startsWith("/api/linkedin") -> "LinkedIn action"
        path.startsWith("/api/x") -> "X action"
        path.startsWith("/api/ideas") -> "Idea action"
        path.startsWith("/api/mail/todo") -> "To-do from mail"
        path.startsWith("/api/mail") -> "Mail action"
        path.startsWith("/api/calendar") -> "Calendar change"
        path.startsWith("/api/brief") -> "Brief"
        path.startsWith("/api/activity") -> "Activity"
        path.startsWith("/api/share") -> "Shared item"
        path.startsWith("/api/stocks") -> "Portfolio change"
        else -> "Change"
    }

    /** A task write: sent with a key; if the kiosk can't be reached it's kept in the outbox and this throws [Queued]. */
    private fun taskPost(path: String, body: String, label: String, expectTask: Boolean): TaskDetail? {
        val key = Outbox.newId()
        val req = Request.Builder().url("$base$path").header("Idempotency-Key", key)
            .post(body.toRequestBody("application/json".toMediaType())).build()
        try {
            if (!expectTask) { client.newCall(req).execute().close(); return null }
            return callOrRule(req)
        } catch (e: java.io.IOException) {
            Outbox.queuePost(path, body, label, key)
            throw Queued()
        }
    }

    /** The action is saved on the phone and will reach the kiosk when it's back in reach. */
    class Queued : IllegalStateException("Saved. It'll go to the kiosk as soon as it's back in reach.")

    suspend fun linkedIn(): LinkedInInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/linkedin").build()).use { json.decodeFromString(it.body.string()) }
    }

    suspend fun linkedInLabel(id: String, signal: Boolean) =
        postJson("/api/linkedin/label", buildJsonObject { put("id", id); put("signal", signal) })

    suspend fun linkedInRun() = postJson("/api/linkedin/run", buildJsonObject { })

    suspend fun linkedInPodcastPrepare() = postJson("/api/linkedin/podcast", buildJsonObject { })
    suspend fun linkedInPodcastClear() = postJson("/api/linkedin/podcast/clear", buildJsonObject { })

    /** Tag: what you said after tapping Tag (may be empty) and where the episode was; returns SideCar's short confirmation. */
    suspend fun linkedInPodcastInterrupt(text: String, positionSeconds: Double): String = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("text", text); put("position", positionSeconds) }.toString()
            .toRequestBody("application/json".toMediaType())
        val key = Outbox.newId()
        try {
            call(Request.Builder().url("$base/api/linkedin/podcast/tag").header("Idempotency-Key", key).post(body).build()).use {
                json.parseToJsonElement(it.body.string()).jsonObject["reply"]?.jsonPrimitive?.content ?: "Saved"
            }
        } catch (e: java.io.IOException) {
            Outbox.queuePost("/api/linkedin/podcast/tag", buildJsonObject { put("text", text); put("position", positionSeconds) }.toString(), "LinkedIn tag", key)
            "Tag saved; it'll reach the kiosk when it's back in reach"
        }
    }

    /** Downloads the episode's audio (WAV) through the pinned connection. */
    suspend fun linkedInPodcastAudio(): ByteArray = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/linkedin/podcast/audio").build()).use { it.body.bytes() }
    }

    suspend fun mail(): MailInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/mail").build()).use { json.decodeFromString(it.body.string()) }
    }
    suspend fun mailDigestAudio(id: String): ByteArray = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/mail/digest/$id/audio").build()).use { it.body.bytes() }
    }
    suspend fun mailArchive(id: String, archived: Boolean) = postJson("/api/mail/digest/$id/archive", buildJsonObject { put("archived", archived) })
    suspend fun mailToInbox(id: String) = postJson("/api/mail/item/inbox", buildJsonObject { put("id", id) })
    /**
     * A digest line's Actions for one message (GET /api/mail/item/{id}/actions): List-Unsubscribe links, the Outlook link
     * and the conversation's size. Null when the kiosk can't be reached (the read cache may still answer).
     */
    suspend fun mailItemActions(id: String): MailItemActions? = withContext(Dispatchers.IO) {
        runCatching {
            call(Request.Builder().url("$base/api/mail/item/${java.net.URLEncoder.encode(id, "UTF-8").replace("+", "%20")}/actions").build())
                .use { if (it.isSuccessful) json.decodeFromString<MailItemActions>(it.body.string()) else null }
        }.getOrNull()
    }
    /**
     * Summarize the whole thread (POST /api/mail/item/{id}/thread: a background agent turn on the kiosk, up to a few
     * minutes the first time, cached there until a new reply). Live only, sent once, never queued. (thread, null) or (null, what to show).
     */
    suspend fun mailThread(id: String): Pair<MailThread?, String?> = withContext(Dispatchers.IO) {
        val enc = java.net.URLEncoder.encode(id, "UTF-8").replace("+", "%20")
        try {
            askClient.newCall(Request.Builder().url("$base/api/mail/item/$enc/thread").post("{}".toRequestBody("application/json".toMediaType())).build()).execute().use { r ->
                val text = r.body.string()
                if (r.isSuccessful) runCatching { json.decodeFromString<MailThread>(text) }.getOrNull()?.takeIf { it.summary.isNotBlank() }?.let { it to null }
                    ?: (null to "The kiosk didn't send a summary.")
                else null to (runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                    ?: if (r.code == 404) NOT_ON_KIOSK else "The kiosk returned HTTP ${r.code}")
            }
        } catch (e: java.net.SocketTimeoutException) {
            null to "No answer yet; it may still be writing. Try again in a minute."
        } catch (e: java.io.IOException) {
            null to "Summarizing a thread needs the kiosk, and it can't be reached right now."
        }
    }
    suspend fun mailStop() = postJson("/api/mail/stop", buildJsonObject { })
    suspend fun mailRun() = postJson("/api/mail/run", buildJsonObject { })
    suspend fun mailCombine() = postJson("/api/mail/combine", buildJsonObject { })
    /**
     * A digest line's To-do: a to-do (on today) for the messages the line covers. Through the outbox, so offline it's
     * kept and sent later: Sent carries {"ok", "id", "title"}, Refused the kiosk's reason.
     */
    suspend fun mailTodo(digest: String, items: List<String>, text: String, details: String? = null): Outbox.Result {
        val body = buildJsonObject {
            put("digest", digest)
            put("items", kotlinx.serialization.json.JsonArray(items.map { kotlinx.serialization.json.JsonPrimitive(it) }))
            put("text", text)
            if (details != null) put("details", details)
        }
        return Outbox.send(this, "/api/mail/todo", body.toString(), labelFor("/api/mail/todo"))
    }

    suspend fun linkedInPerson(url: String): LiPerson = withContext(Dispatchers.IO) {
        val u = "$base/api/linkedin/person?url=" + java.net.URLEncoder.encode(url, "UTF-8")
        call(Request.Builder().url(u).build()).use { json.decodeFromString(it.body.string()) }
    }

    suspend fun linkedInRefresh(url: String) = postJson("/api/linkedin/person/refresh", buildJsonObject { put("url", url) })

    /** Reminders that are due now (they nag until handled). */
    suspend fun clearActivity() = postJson("/api/activity/clear", buildJsonObject { })

    // ---- X ----
    suspend fun x(): XInfo = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/x").build()).use { json.decodeFromString(it.body.string()) } }
    suspend fun xUpdate() = postJson("/api/x/update", buildJsonObject { })
    suspend fun xLabel(id: String, signal: Boolean) = postJson("/api/x/label", buildJsonObject { put("id", id); put("signal", signal) })
    suspend fun xSave(id: String) = postJson("/api/x/save", buildJsonObject { put("id", id) })
    suspend fun xUnfollow(authorId: String) = postJson("/api/x/unfollow", buildJsonObject { put("authorId", authorId) })
    suspend fun xAnalyze(id: String): String = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("id", id) }.toString().toRequestBody("application/json".toMediaType())
        call(Request.Builder().url("$base/api/x/analyze").post(body).build()).use {
            json.parseToJsonElement(it.body.string()).jsonObject["analysis"]?.jsonPrimitive?.content ?: ""
        }
    }
    suspend fun xPodcastPrepare() = postJson("/api/x/podcast", buildJsonObject { })
    suspend fun xPodcastClear() = postJson("/api/x/podcast/clear", buildJsonObject { })
    suspend fun xPodcastAudio(): ByteArray = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/x/podcast/audio").build()).use { it.body.bytes() } }
    suspend fun xPodcastInterrupt(text: String, positionSeconds: Double): String = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("text", text); put("position", positionSeconds) }.toString().toRequestBody("application/json".toMediaType())
        val key = Outbox.newId()
        try {
            call(Request.Builder().url("$base/api/x/podcast/tag").header("Idempotency-Key", key).post(body).build()).use {
                json.parseToJsonElement(it.body.string()).jsonObject["reply"]?.jsonPrimitive?.content ?: "Saved"
            }
        } catch (e: java.io.IOException) {
            Outbox.queuePost("/api/x/podcast/tag", buildJsonObject { put("text", text); put("position", positionSeconds) }.toString(), "X tag", key)
            "Tag saved; it'll reach the kiosk when it's back in reach"
        }
    }

    suspend fun summary(): HomeSummary = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/summary").build()).use { json.decodeFromString(it.body.string()) } }

    // ---- Workstream (CoWorkStream on the kiosk PC) ----
    /** The waiting cards (through the read cache, so a short outage shows the saved list). */
    suspend fun workStream(): WorkStreamInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/workstream").build()).use { json.decodeFromString(it.body.string()) }
    }

    /** The waiting cards read live (no read cache), for notifications: null when the kiosk can't be reached or refuses. */
    suspend fun workStreamLive(): WorkStreamInfo? = withContext(Dispatchers.IO) {
        runCatching { live("GET", "/api/workstream") }.getOrNull()?.takeIf { it.first in 200..299 }
            ?.let { runCatching { json.decodeFromString<WorkStreamInfo>(it.second) }.getOrNull() }
    }

    /**
     * A verb on a card, sent live and never queued: a stale approve could act on something that changed meanwhile.
     * Null when done, else what to show (the card stays).
     */
    suspend fun workStreamAction(id: String, action: String, option: String? = null, note: String? = null): String? = withContext(Dispatchers.IO) {
        val body = buildJsonObject {
            put("action", action); put("device", "phone")
            if (option != null) put("option", option)
            if (!note.isNullOrBlank()) put("note", note)
        }.toString().toRequestBody("application/json".toMediaType())
        try {
            val (code, text) = live("POST", "/api/workstream/${java.net.URLEncoder.encode(id, "UTF-8")}/action", body)
            val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
            val error = o?.get("error")?.let { runCatching { it.jsonPrimitive.content }.getOrNull() }
            when {
                code < 400 && o?.get("ok")?.jsonPrimitive?.content == "true" -> null
                error != null -> error
                code == 404 -> NOT_ON_KIOSK
                else -> "The kiosk returned HTTP $code"
            }
        } catch (e: java.io.IOException) { "Kiosk out of reach, try again" }
    }

    // ---- Scheduled jobs (work SideCar scheduled for itself on the kiosk) ----
    /** The jobs (through the read cache, so a short outage shows the saved list). Cancel goes through the Outbox. */
    suspend fun scheduled(): ScheduledInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/scheduled").build()).use { json.decodeFromString(it.body.string()) }
    }

    // ---- Stocks (market data and your portfolios from the kiosk; the Tradier token stays there) ----
    /** The landing page: totals, insights and a card per portfolio (through the read cache: offline shows the saved copy). */
    suspend fun stocks(): StocksInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/stocks").build()).use { json.decodeFromString(it.body.string()) }
    }

    suspend fun stocksPortfolio(id: String): StPortfolio = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/stocks/portfolios/${enc(id)}").build()).use { json.decodeFromString(it.body.string()) }
    }

    /** One symbol's quote, or null when it doesn't quote (or the kiosk is out of reach with nothing saved). */
    suspend fun stocksQuote(symbol: String): StQuoteInfo? = withContext(Dispatchers.IO) {
        runCatching { call(Request.Builder().url("$base/api/stocks/quote/${enc(symbol)}").build()).use { json.decodeFromString<StQuoteInfo>(it.body.string()) } }.getOrNull()
    }

    /** A monitored symbol's position file, or null when the kiosk can't be reached (and nothing is saved). */
    suspend fun stocksPosition(symbol: String): StPositionFile? = withContext(Dispatchers.IO) {
        runCatching { call(Request.Builder().url("$base/api/stocks/position/${enc(symbol)}").build()).use { json.decodeFromString<StPositionFile>(it.body.string()) } }.getOrNull()
    }

    /** Chart points for range 1d, 1m, 1y or 5y (cached on the kiosk and here). */
    suspend fun stocksChart(symbol: String, range: String): StChart? = withContext(Dispatchers.IO) {
        runCatching { call(Request.Builder().url("$base/api/stocks/chart/${enc(symbol)}?range=$range").build()).use { json.decodeFromString<StChart>(it.body.string()) } }.getOrNull()
    }

    /** Symbol / company search for Add holding (live). */
    suspend fun stocksLookup(q: String): StLookup = withContext(Dispatchers.IO) {
        try {
            val (code, text) = live("GET", "/api/stocks/lookup?q=${enc(q)}")
            if (code == 404 && !text.contains("error")) StLookup(error = NOT_ON_KIOSK) else json.decodeFromString(text)
        } catch (e: java.io.IOException) { StLookup(error = "Kiosk out of reach") }
        catch (e: kotlinx.serialization.SerializationException) { StLookup(error = "The kiosk sent something unexpected") }
    }

    /** Key stats for a holding page (market cap, P/E, yield, beta, next earnings / ex-dividend); null from an older kiosk. */
    suspend fun stocksStats(symbol: String): StStats? = withContext(Dispatchers.IO) {
        runCatching {
            call(Request.Builder().url("$base/api/stocks/stats/${enc(symbol)}").build()).use { r ->
                if (r.isSuccessful) json.decodeFromString<StStats>(r.body.string()) else null
            }
        }.getOrNull()
    }

    /** Tap-a-ticker: the symbols that count as tickers when written bare (held, monitored, watched, known funds, the
     *  market strip). Through the read cache; empty from an older kiosk or when nothing is saved. */
    suspend fun stockSymbols(): Set<String> = withContext(Dispatchers.IO) {
        runCatching {
            call(Request.Builder().url("$base/api/stocks/symbols").build()).use { r ->
                if (!r.isSuccessful) return@use emptySet()
                json.parseToJsonElement(r.body.string()).jsonObject["symbols"]?.let { it as? kotlinx.serialization.json.JsonArray }
                    ?.mapNotNull { (it as? kotlinx.serialization.json.JsonPrimitive)?.content }?.toSet() ?: emptySet()
            }
        }.getOrDefault(emptySet())
    }

    /** Tap-a-ticker's card for one symbol (through the read cache: offline shows the last one saved). The document, or why not. */
    suspend fun stockBrief(symbol: String): Pair<JsonObject?, String?> = withContext(Dispatchers.IO) {
        try {
            call(Request.Builder().url("$base/api/stocks/brief/${enc(symbol)}").build()).use { r ->
                val o = runCatching { json.parseToJsonElement(r.body.string()).jsonObject }.getOrNull()
                when {
                    r.isSuccessful && o != null -> o to null
                    r.code == 404 && o?.get("error") == null -> null to "The kiosk needs an update for this"
                    else -> null to (o?.get("error")?.jsonPrimitive?.content ?: "The kiosk refused (${r.code})")
                }
            }
        } catch (e: java.io.IOException) { null to "Kiosk out of reach (and this one isn't saved on the phone)" }
    }

    /** Discover (Worth a look, your watchlist, recently viewed) through the read cache: offline shows the saved copy.
     *  A 404 means Discover is off on the kiosk (its error) or the kiosk needs an update. */
    suspend fun stocksDiscover(): StDiscover = withContext(Dispatchers.IO) {
        try {
            client.newCall(Request.Builder().url("$base/api/stocks/discover").build()).execute().use { r ->
                val text = r.body.string()
                when {
                    r.isSuccessful -> json.decodeFromString<StDiscover>(text)
                    else -> {
                        val err = runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                        StDiscover(ok = false, error = err ?: if (r.code == 404) NOT_ON_KIOSK else "The kiosk refused (${r.code})")
                    }
                }
            }
        } catch (e: java.io.IOException) { StDiscover(ok = false, error = "Can't reach the kiosk") }
        catch (e: kotlinx.serialization.SerializationException) { StDiscover(ok = false, error = "The kiosk sent something unexpected") }
    }

    /** Refresh ideas on Discover: live only (never the outbox). Returns the kiosk's message, or why not. */
    suspend fun stocksDiscoverRefresh(): String = withContext(Dispatchers.IO) {
        runCatching {
            val (code, text) = live("POST", "/api/stocks/discover/refresh", "{\"device\":\"phone\"}".toRequestBody("application/json".toMediaType()))
            val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
            when {
                code in 200..299 -> o?.get("message")?.jsonPrimitive?.content ?: "Looking for ideas: they show here in a few minutes."
                code == 404 && o?.get("error") == null -> "The kiosk needs an update for this"
                else -> o?.get("error")?.jsonPrimitive?.content ?: "The kiosk refused ($code)"
            }
        }.getOrElse { "Can't reach the kiosk: try again when it's back" }
    }

    /** Refresh insights: the kiosk rewrites Today's story now. Live only (never the outbox): null when started, else why not. */
    suspend fun stocksRefreshInsights(): String? = withContext(Dispatchers.IO) {
        runCatching {
            val (code, text) = live("POST", "/api/stocks/insights/refresh", "{}".toRequestBody("application/json".toMediaType()))
            when {
                code in 200..299 -> null
                code == 404 && !text.contains("error") -> "The kiosk needs an update for Refresh insights"
                else -> runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull() ?: "The kiosk refused ($code)"
            }
        }.getOrElse { "Can't reach the kiosk" }
    }

    /** Send a Stocks concern to Workstream (a decision card). Live only, never queued (a publish isn't retry-safe):
     *  null when sent, "Already in Workstream." when it was, else why not. */
    suspend fun stocksSendConcern(id: String): String? = withContext(Dispatchers.IO) {
        runCatching {
            val (code, text) = live("POST", "/api/stocks/insights/concerns/${enc(id)}/send", "{\"device\":\"phone\"}".toRequestBody("application/json".toMediaType()))
            val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
            // The card this makes is the phone's own doing: Workstream notifications skip it.
            if (code in 200..299 && o?.get("alreadySent")?.jsonPrimitive?.content != "true")
                app.sidecarmonitor.reminders.WorkStreamAlerts.noteOwnSend(app.sidecarmonitor.reminders.WorkStreamAlertRules.INSIGHTS_ATTRIBUTION)
            when {
                code in 200..299 && o?.get("alreadySent")?.jsonPrimitive?.content == "true" -> "Already in Workstream."
                code in 200..299 && o?.get("uncertain")?.jsonPrimitive?.content == "true" -> "Workstream was slow to answer; check it there (it won't be sent again)."
                code in 200..299 -> null
                code == 404 && !text.contains("error") -> "The kiosk needs an update for this"
                else -> o?.get("error")?.jsonPrimitive?.content ?: "The kiosk refused ($code)"
            }
        }.getOrElse { "Can't reach the kiosk" }
    }

    /** A Stocks drill-down document (Scenarios, Ladder options, Year-end tax, Risk, Missing basis): a GET through the
     *  read cache, so the last one shows offline. Returns the document or why not. */
    suspend fun drill(path: String): Pair<JsonObject?, String?> = withContext(Dispatchers.IO) {
        try {
            call(Request.Builder().url("$base$path").build()).use { r ->
                val text = r.body.string()
                val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
                when {
                    r.isSuccessful && o != null -> o to null
                    r.code == 404 && o?.get("error") == null -> null to "The kiosk needs an update for this view"
                    else -> null to (o?.get("error")?.jsonPrimitive?.content ?: "The kiosk refused (${r.code})")
                }
            }
        } catch (e: java.io.IOException) { null to "Can't reach the kiosk (and this view isn't saved on the phone yet)" }
    }

    /** A drill-down action (Send to Workstream, a reminder, research, realized gains, tolerance, basis): live only,
     *  never queued (sends and reminders aren't retry-safe). Returns the kiosk's message, or why not. */
    suspend fun drillPost(path: String, body: JsonObject): String = withContext(Dispatchers.IO) {
        runCatching {
            val withDevice = JsonObject(body + ("device" to kotlinx.serialization.json.JsonPrimitive("phone")))
            val (code, text) = live("POST", path, withDevice.toString().toRequestBody("application/json".toMediaType()))
            val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
            when {
                code in 200..299 -> o?.get("message")?.jsonPrimitive?.content ?: "Done."
                code == 404 && o?.get("error") == null -> "The kiosk needs an update for this"
                else -> o?.get("error")?.jsonPrimitive?.content ?: "The kiosk refused ($code)"
            }
        }.getOrElse { "Can't reach the kiosk: try again when it's back" }
    }

    /** A portfolio change through the outbox (Idempotency-Key; kept and retried when the kiosk is out of reach). */
    suspend fun stocksWrite(path: String, body: JsonObject, label: String): Outbox.Result = Outbox.send(this, path, body.toString(), label)

    /** Parses a positions CSV on the kiosk for review (live only; nothing is saved). */
    suspend fun stocksImportCsv(csv: String, basis: Boolean = false): StReview = withContext(Dispatchers.IO) {
        try {
            analyzeClient.newCall(Request.Builder().url("$base/api/stocks/import/csv" + (if (basis) "?basis=1" else ""))
                .post(csv.toRequestBody("text/csv; charset=utf-8".toMediaType())).build()).execute().use { r -> review(r.code, r.body.string()) }
        } catch (e: java.io.IOException) { StReview(error = "Importing needs the kiosk: it's out of reach, try again") }
    }

    /**
     * Uploads one screenshot (already downscaled by [Attachments.prepare]) and has the kiosk read the holdings (live only).
     * [existing] is the review so far (rows as edited) and [firstPicture] this picture's number: the kiosk merges the
     * picture into it (repeats from overlapping screenshots dropped, the same symbol with different shares flagged) and
     * returns the whole review, so a long list sent one picture at a time shows real progress.
     */
    suspend fun stocksImportImage(file: java.io.File, existing: List<StReviewRow> = emptyList(), firstPicture: Int = 0): StReview = withContext(Dispatchers.IO) {
        val offline = StReview(error = "Importing needs the kiosk: it's out of reach, try again", offline = true)
        val id = try { Attachments.upload(this@SideCarClient, file) }
            catch (e: java.io.IOException) { return@withContext offline }
            catch (e: IllegalStateException) { return@withContext StReview(error = e.message ?: "The kiosk refused the picture") }
        try {
            val body = buildJsonObject {
                put("attachment", id) // an older kiosk reads just this one
                put("attachments", kotlinx.serialization.json.buildJsonArray { add(kotlinx.serialization.json.JsonPrimitive(id)) })
                put("existing", json.encodeToJsonElement(kotlinx.serialization.builtins.ListSerializer(StReviewRow.serializer()), existing))
                if (firstPicture > 0) put("firstPicture", firstPicture)
            }.toString().toRequestBody("application/json".toMediaType())
            analyzeClient.newCall(Request.Builder().url("$base/api/stocks/import/image").post(body).build()).execute().use { r -> review(r.code, r.body.string()) }
        } catch (e: java.io.IOException) { offline }
    }

    private fun review(code: Int, text: String): StReview {
        val r = runCatching { json.decodeFromString<StReview>(text) }.getOrNull()
        return when {
            r != null && (r.ok || r.error != null) -> r
            code == 404 -> StReview(error = NOT_ON_KIOSK)
            else -> StReview(error = "The kiosk returned HTTP $code")
        }
    }

    private fun enc(s: String) = java.net.URLEncoder.encode(s, "UTF-8").replace("+", "%20")

    // ---- Retirement planner (docs/retirement-planner.md; UI in ui/RetirementScreen.kt) ----
    // Reads go through the read cache (offline shows the saved copy, savedAt set); the profile save goes through the
    // outbox; what-if, write-a-report and recompute are live only, sent once and never queued.

    /** The plan, its state and the advisor report. */
    suspend fun retirement(): RetirementInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/retirement").build()).use { r ->
            json.decodeFromString<RetirementInfo>(r.body.string()).copy(savedAt = r.header("X-SideCar-Saved-At")?.toLongOrNull())
        }
    }

    /** The profile (raw JSON, edited in place) plus the Stocks portfolios to link (no values: those are totals). */
    suspend fun retirementProfile(): RetProfileInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/retirement/profile").build()).use { r ->
            json.decodeFromString<RetProfileInfo>(r.body.string()).copy(savedAt = r.header("X-SideCar-Saved-At")?.toLongOrNull())
        }
    }

    /** Saves the profile through the outbox ({profile, device}); Sent's body is {ok, problems, updated}. */
    suspend fun retirementSaveProfile(profile: JsonObject): Outbox.Result =
        Outbox.send(this, "/api/retirement/profile", buildJsonObject { put("profile", profile); put("device", "phone") }.toString(), "Retirement profile")

    /** Quick start ({married, birthYear, birthMonth, spouseBirthYear, spouseBirthMonth, retireAge, spending, income, ...}), through the outbox. */
    suspend fun retirementQuickStart(input: JsonObject): Outbox.Result =
        Outbox.send(this, "/api/retirement/quickstart", JsonObject(input + ("device" to kotlinx.serialization.json.JsonPrimitive("phone"))).toString(), "Retirement quick start")

    /** An "Improve your plan" item: skip (use the estimate) or unskip, through the outbox. */
    suspend fun retirementImprove(item: String, action: String): Outbox.Result =
        Outbox.send(this, "/api/retirement/improve", buildJsonObject { put("item", item); put("action", action); put("device", "phone") }.toString(), "Retirement checklist")

    /** The year-by-year budget: "seed" starts one from the kiosk's typical template, "simple" goes back to two numbers. Through the outbox. */
    suspend fun retirementBudget(action: String): Outbox.Result =
        Outbox.send(this, "/api/retirement/budget", buildJsonObject { put("action", action); put("device", "phone") }.toString(), "Retirement budget")

    /** "Get on track" → Make it my plan: a lever's changes and / or the target success rate, through the outbox. */
    suspend fun retirementAdopt(changes: JsonObject?, targetSuccess: Double?): Outbox.Result =
        Outbox.send(this, "/api/retirement/adopt", buildJsonObject {
            if (changes != null) put("changes", changes)
            if (targetSuccess != null) put("targetSuccess", targetSuccess)
            put("device", "phone")
        }.toString(), "Retirement plan")

    /** A what-if (any subset of ScenarioChanges), live only. (result, null) or (null, what to show). */
    suspend fun retirementWhatIf(changes: JsonObject): Pair<RetScenario?, String?> = withContext(Dispatchers.IO) {
        try {
            val (code, text) = live("POST", "/api/retirement/whatif", changes.toString().toRequestBody("application/json".toMediaType()))
            if (code in 200..299) runCatching { json.decodeFromString<RetScenario>(text) to null }.getOrElse { null to "The kiosk sent something unexpected" }
            else null to (runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                ?: if (code == 404) NOT_ON_KIOSK else "The kiosk returned HTTP $code")
        } catch (e: java.io.IOException) { null to "Kiosk out of reach" }
    }

    /** POST /api/retirement/report (write a fresh advisor report) or /recompute, live only. Null when started, else what to show. */
    suspend fun retirementStart(what: String): String? = withContext(Dispatchers.IO) {
        try {
            val (code, text) = live("POST", "/api/retirement/$what", "{}".toRequestBody("application/json".toMediaType()))
            val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
            when {
                code in 200..299 && o?.get("ok")?.jsonPrimitive?.content != "false" -> null
                o?.get("error") != null -> o["error"]!!.jsonPrimitive.content
                code == 404 -> NOT_ON_KIOSK
                else -> "The kiosk returned HTTP $code"
            }
        } catch (e: java.io.IOException) { "Kiosk out of reach, try again" }
    }

    /**
     * Reads a my Social Security statement (pictures already uploaded with [uploadAttachment]) on the kiosk:
     * POST /api/retirement/ss-import, live only, nothing saved. (the result object for the review, null) or (null, what to show).
     */
    suspend fun retirementSsImport(attachments: List<String>, person: Int): Pair<JsonObject?, String?> = withContext(Dispatchers.IO) {
        try {
            val body = buildJsonObject {
                put("attachments", kotlinx.serialization.json.JsonArray(attachments.map { kotlinx.serialization.json.JsonPrimitive(it) }))
                put("person", person)
            }.toString().toRequestBody("application/json".toMediaType())
            val slow = liveClient.newBuilder().readTimeout(5, java.util.concurrent.TimeUnit.MINUTES).callTimeout(6, java.util.concurrent.TimeUnit.MINUTES).build()
            slow.newCall(Request.Builder().url("$base/api/retirement/ss-import").post(body).build()).execute().use { r ->
                val text = r.body.string()
                val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull()
                when {
                    r.code in 200..299 && o?.get("result") is JsonObject -> o["result"]!!.jsonObject to null
                    r.code == 404 -> null to NOT_ON_KIOSK
                    else -> null to (o?.get("error")?.jsonPrimitive?.content ?: "The kiosk returned HTTP ${r.code}")
                }
            }
        } catch (e: java.io.IOException) { null to "Kiosk out of reach: reading a statement needs the kiosk" }
    }

    // ---- Idea radar ----
    suspend fun ideas(filter: String): IdeasInfo = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/ideas?filter=$filter").build()).use { json.decodeFromString(it.body.string()) }
    }
    suspend fun ideaAction(id: String, action: String) = postJson("/api/ideas/$id/action", buildJsonObject { put("action", action) })

    private val askClient: OkHttpClient by lazy {
        client.newBuilder().apply { interceptors().remove(OfflineCache.interceptor) }.readTimeout(7, TimeUnit.MINUTES).build()
    }

    /**
     * Ask about one idea (POST /api/ideas/{id}/ask, a user agent turn that may research: up to a few minutes). Sent once,
     * never queued: the answer is the point. Returns (reply, null) or (null, what to show).
     */
    suspend fun ideaAsk(id: String, question: String): Pair<String?, String?> = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("question", question) }.toString().toRequestBody("application/json".toMediaType())
        try {
            askClient.newCall(Request.Builder().url("$base/api/ideas/$id/ask").post(body).build()).execute().use { r ->
                val o = runCatching { json.parseToJsonElement(r.body.string()).jsonObject }.getOrNull()
                val reply = o?.get("reply")?.jsonPrimitive?.content
                if (r.isSuccessful && !reply.isNullOrBlank()) reply to null
                else null to (o?.get("error")?.jsonPrimitive?.content ?: if (r.code == 404) NOT_ON_KIOSK else "The kiosk returned HTTP ${r.code}")
            }
        } catch (e: java.net.SocketTimeoutException) {
            null to "No answer yet; it may still arrive. Reopen Ask in a minute."
        } catch (e: java.io.IOException) {
            null to "Can't reach the kiosk right now."
        }
    }

    /**
     * Analyze a LinkedIn post and its comments (POST /api/linkedin/analyze-post: the kiosk reads up to 50 comments in its
     * signed-in browser, then a background agent turn; a few minutes). [id] is a kept post's id (from a post card).
     * Sent once, never queued. Returns (analysis, null) or (null, what to show).
     */
    suspend fun linkedInAnalyzePost(url: String?, id: String? = null): Pair<String?, String?> = withContext(Dispatchers.IO) {
        val body = buildJsonObject { url?.let { put("url", it) }; id?.let { put("id", it) } }.toString().toRequestBody("application/json".toMediaType())
        try {
            askClient.newCall(Request.Builder().url("$base/api/linkedin/analyze-post").post(body).build()).execute().use { r ->
                val o = runCatching { json.parseToJsonElement(r.body.string()).jsonObject }.getOrNull()
                val analysis = o?.get("analysis")?.jsonPrimitive?.content
                if (r.isSuccessful && !analysis.isNullOrBlank()) analysis to null
                else null to (o?.get("error")?.jsonPrimitive?.content ?: if (r.code == 404) NOT_ON_KIOSK else "The kiosk returned HTTP ${r.code}")
            }
        } catch (e: java.net.SocketTimeoutException) {
            null to "No analysis yet; the kiosk may still be working on it. Try again in a minute (it's kept once done)."
        } catch (e: java.io.IOException) {
            null to "Analyzing needs the kiosk, and it's out of reach right now."
        }
    }

    // ---- Meetings, forecast, LinkedIn suppress ----
    suspend fun meetings(): MeetingsInfo = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/meetings").build()).use { json.decodeFromString(it.body.string()) } }
    suspend fun forecast(): ForecastInfo = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/weather/forecast").build()).use { json.decodeFromString(it.body.string()) } }
    suspend fun linkedInSuppress(author: String, suppressed: Boolean) =
        postJson("/api/linkedin/suppress", buildJsonObject { put("author", author); put("suppressed", suppressed) })

    // ---- Calendar ----
    suspend fun calendarDay(date: String): CalDay = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/calendar/day?date=$date").build()).use { json.decodeFromString(it.body.string()) }
    }
    suspend fun calendarAdd(calendar: String, subject: String, start: String, minutes: Int) =
        postJson("/api/calendar/add", buildJsonObject { put("calendar", calendar); put("subject", subject); put("start", start); put("minutes", minutes) })

    // ---- Briefs ----
    suspend fun brief(): BriefInfo = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/brief").build()).use { json.decodeFromString(it.body.string()) } }
    suspend fun briefDismiss() = postJson("/api/brief/dismiss", buildJsonObject { })
    /** Weekly plan drop: [ids] is the day's new order (top first); tasks from other days move to [date] (null = no day). */
    suspend fun taskOrder(date: String?, ids: List<String>) = postJson("/api/tasks/order", buildJsonObject {
        put("date", date ?: "")
        put("ids", kotlinx.serialization.json.JsonArray(ids.map { kotlinx.serialization.json.JsonPrimitive(it) }))
    })
    suspend fun taskBriefDismiss() = postJson("/api/tasks/brief/dismiss", buildJsonObject { })
    suspend fun briefMake() = postJson("/api/brief/make", buildJsonObject { })
    suspend fun briefAudio(): ByteArray = withContext(Dispatchers.IO) { call(Request.Builder().url("$base/api/brief/audio").build()).use { it.body.bytes() } }

    suspend fun dueReminders(): List<ReminderItem> = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/reminders").build()).use {
            json.decodeFromString<RemindersInfo>(it.body.string()).due
        }
    }

    /** done | todo | cancel | snooze (minutes; -1 = tomorrow 9 AM). Returns the error, or null. */
    suspend fun reminderAction(id: String, action: String, minutes: Int = 60) =
        postJson("/api/reminders/$id/action", buildJsonObject { put("action", action); put("minutes", minutes) })

    // House control is sent once, live: never queued, so nothing switches hours after you asked. Returns the error or null.
    suspend fun homeSet(d: HomeDevice, on: Boolean) =
        homeOnce("/api/home/set", buildJsonObject { put("name", d.name); put("domain", d.domain); put("on", on) })

    suspend fun homeScript(s: HomeScript) = homeOnce("/api/home/script", buildJsonObject { put("tool", s.tool) })

    suspend fun homeResume() = homeOnce("/api/home/resume", buildJsonObject { })

    private suspend fun homeOnce(path: String, body: kotlinx.serialization.json.JsonObject): String? =
        when (val r = Outbox.sendOnce(this, path, body.toString())) {
            is Outbox.Result.Sent -> null
            is Outbox.Result.Refused -> r.reason
            is Outbox.Result.Offline -> "Couldn't reach the kiosk (${r.reason}). House control isn't queued; try again."
        }

    /** A picture the kiosk took when an activity event happened. */
    suspend fun eventSnapshot(id: String, n: Int): ByteArray = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/events/$id/snapshot/$n").build()).use { it.body.bytes() }
    }

    /** Sends a 16 kHz mono WAV recording; returns what was said. */
    suspend fun listen(wav: ByteArray): String = withContext(Dispatchers.IO) {
        val req = Request.Builder().url("$base/api/listen").post(wav.toRequestBody("audio/wav".toMediaType())).build()
        call(req).use { json.parseToJsonElement(it.body.string()).jsonObject["text"]?.jsonPrimitive?.content ?: "" }
    }

    /** The kiosk's MAI voice reading [text], as a WAV file. */
    suspend fun speak(text: String): ByteArray = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("text", text) }.toString().toRequestBody("application/json".toMediaType())
        call(Request.Builder().url("$base/api/speak").post(body).build()).use { it.body.bytes() }
    }

    // ---- To-do list ------------------------------------------------------------------------

    suspend fun tasks(): TasksPayload = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/tasks").build()).use { json.decodeFromString(it.body.string()) }
    }

    suspend fun week(start: String?): WeekPlan = withContext(Dispatchers.IO) {
        val q = start?.let { "?start=$it" } ?: ""
        call(Request.Builder().url("$base/api/tasks/week$q").build()).use { json.decodeFromString(it.body.string()) }
    }

    /** Runs an action on any task by id (not just the open one). */
    suspend fun taskActionById(id: String, action: String, extra: Map<String, Any?> = emptyMap()) = taskAction(id, action, extra)

    suspend fun task(id: String): TaskDetail = withContext(Dispatchers.IO) {
        call(Request.Builder().url("$base/api/tasks/$id").build()).use { json.decodeFromString(it.body.string()) }
    }

    suspend fun addTask(title: String, pinToday: Boolean): TaskDetail = withContext(Dispatchers.IO) {
        val body = buildJsonObject { put("title", title); put("pinToday", pinToday) }.toString()
        taskPost("/api/tasks", body, "New to-do: ${title.take(40)}", expectTask = true)!!
    }

    /** Any task action: done, reopen, pin, unpin, help_on, help_off, drop_date, resume, accept, dismiss,
     *  undo (entryId), note (text), deliverable (content), edit (fields + expectedVersion), take_pass. */
    suspend fun taskAction(id: String, action: String, extra: Map<String, Any?> = emptyMap()): TaskDetail? =
        withContext(Dispatchers.IO) {
            val body = buildJsonObject {
                put("action", action)
                extra.forEach { (k, v) ->
                    when (v) {
                        is String -> put(k, v)
                        is Boolean -> put(k, v)
                        is Int -> put(k, v)
                        null -> {}
                        else -> put(k, v.toString())
                    }
                }
            }.toString()
            taskPost("/api/tasks/$id/action", body, "To-do: ${action.replace('_', ' ')}", expectTask = action != "take_pass")
        }

    /** Returns the task, or throws with the kiosk's reason (e.g. "This task changed since you opened it"). */
    private fun callOrRule(req: Request): TaskDetail {
        client.newCall(req).execute().use { r ->
            val text = r.body.string()
            if (r.code == 409 || r.code == 400) {
                val msg = runCatching { json.parseToJsonElement(text).jsonObject["error"]?.jsonPrimitive?.content }.getOrNull()
                throw IllegalStateException(msg ?: "The kiosk refused that change")
            }
            if (!r.isSuccessful) throw IllegalStateException("Kiosk returned HTTP ${r.code}")
            return json.decodeFromString(text)
        }
    }

    /** Opens the chat WebSocket. Send with [ChatConnection.send]; events arrive on [ChatConnection.events]. */
    fun openChat(): ChatConnection = ChatConnection()

    inner class ChatConnection {
        private var socket: WebSocket? = null
        /** Completes when the WebSocket is open (true) or failed (false). */
        private val opened = kotlinx.coroutines.CompletableDeferred<Boolean>()

        val events: Flow<ChatEvent> = callbackFlow {
            val ws = client.newWebSocket(Request.Builder().url(base.replace("https://", "wss://") + "/api/chat").build(),
                object : WebSocketListener() {
                    override fun onMessage(webSocket: WebSocket, text: String) {
                        val o = runCatching { json.parseToJsonElement(text).jsonObject }.getOrNull() ?: return
                        fun s(k: String) = (o[k] as? JsonElement)?.let { runCatching { it.jsonPrimitive.content }.getOrNull() }
                        trySend(ChatEvent(s("type") ?: "", s("id"), s("text"), s("name"), s("message")))
                    }

                    override fun onOpen(webSocket: WebSocket, response: Response) { opened.complete(true) }

                    override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                        opened.complete(false)
                        trySend(ChatEvent("error", null, null, null, "Lost connection to the kiosk: ${t.message}"))
                        close()
                    }

                    override fun onClosed(webSocket: WebSocket, code: Int, reason: String) { close() }
                })
            socket = ws
            awaitClose { ws.close(1000, "bye") }
        }

        /**
         * A chat message; [conversation] is the saved chat it belongs to and [local] picks the kiosk's local model.
         * [source] ("watch") marks a conversation started outside the chat screen (a badge in History).
         */
        fun send(text: String, attachments: List<String> = emptyList(), conversation: String? = null, local: Boolean = false,
                 source: String? = null) =
            socket?.send(buildJsonObject {
                put("type", "chat"); put("text", text)
                if (attachments.isNotEmpty()) put("attachments", kotlinx.serialization.json.JsonArray(attachments.map { kotlinx.serialization.json.JsonPrimitive(it) }))
                if (conversation != null) { put("conversation", conversation); put("model", if (local) "local" else "cloud") }
                if (conversation != null && source != null) put("source", source)
            }.toString()) ?: false

        /** Sends once the connection is open (a typed message can otherwise go out before it is). */
        suspend fun sendWhenOpen(text: String, attachments: List<String> = emptyList(), conversation: String? = null, local: Boolean = false): Boolean {
            val ok = kotlinx.coroutines.withTimeoutOrNull(15_000) { opened.await() } ?: false
            return ok && send(text, attachments, conversation, local)
        }

        /** Ends a saved chat on the kiosk (its memory pass). */
        fun endConversation(conversation: String? = null) = socket?.send(buildJsonObject {
            put("type", "end_conversation"); if (conversation != null) put("conversation", conversation)
        }.toString()) ?: false
    }

    private fun call(req: Request): Response {
        val r = client.newCall(req).execute()
        if (!r.isSuccessful) { r.close(); throw IllegalStateException("Kiosk returned HTTP ${r.code}") }
        return r
    }
}

/** Accepts only the kiosk certificate whose SHA-256 matches the paired fingerprint. */
private class PinnedTrustManager(pinHex: String) : X509TrustManager {
    private val pin = pinHex.uppercase()

    override fun checkServerTrusted(chain: Array<out X509Certificate>, authType: String) {
        val leaf = chain.firstOrNull() ?: throw CertificateException("No certificate")
        val hash = MessageDigest.getInstance("SHA-256").digest(leaf.encoded).joinToString("") { "%02X".format(it) }
        if (hash != pin) throw CertificateException("Kiosk certificate doesn't match the paired one")
    }

    override fun checkClientTrusted(chain: Array<out X509Certificate>, authType: String) =
        throw CertificateException("Not used")

    override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
}
