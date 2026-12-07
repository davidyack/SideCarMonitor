package app.sidecarmonitor.reminders

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import app.sidecarmonitor.MainActivity
import app.sidecarmonitor.R
import app.sidecarmonitor.data.WsCard
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.time.LocalDateTime
import java.time.OffsetDateTime
import java.time.ZoneId
import java.util.concurrent.TimeUnit

/** A card this phone caused (e.g. a Stocks concern sent to Workstream from here): its attribution and when it was sent. */
data class WsOwnSend(val attribution: String, val atMs: Long)

/** What one check does: the cards to notify (oldest first), the notifications to clear, and the state to keep. */
data class WsAlertPlan(val post: List<WsCard>, val clear: Set<String>, val seen: Map<String, Long>, val posted: Set<String>)

/**
 * Which Workstream cards get a phone notification (pure, unit tested). A card notifies once, the first time a live read
 * sees it, when it's a decision, an incident or an error/critical signal (the kiosk's `alert`). Not notified: scheduled
 * job results (ScheduledResults notifies the ones meant for the phone), cards this phone just caused, and on the very
 * first check anything older than 3 hours (no flood after install). A notification is cleared once its card is no longer
 * waiting. Nothing is posted or cleared from a stale list (CoWorkStream down: the kiosk serves its cached list).
 */
object WorkStreamAlertRules {
    const val SCHEDULED_ATTRIBUTION = "SideCar > scheduled job"
    const val INSIGHTS_ATTRIBUTION = "SideCar > portfolio insights"
    const val KEEP_MS = 7L * 24 * 3600 * 1000
    const val FIRST_RUN_RECENT_MS = 3L * 3600 * 1000
    private const val OWN_BEFORE_MS = 2L * 60 * 1000
    private const val OWN_AFTER_MS = 10L * 60 * 1000

    fun createdMs(card: WsCard): Long? =
        runCatching { OffsetDateTime.parse(card.created).toInstant().toEpochMilli() }.getOrNull()
            ?: runCatching { LocalDateTime.parse(card.created).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli() }.getOrNull()

    /** A card with the same attribution as something this phone sent, created around that time. */
    fun isOwn(card: WsCard, own: List<WsOwnSend>): Boolean {
        val at = createdMs(card) ?: return false
        return own.any { it.attribution == card.attribution && at >= it.atMs - OWN_BEFORE_MS && at <= it.atMs + OWN_AFTER_MS }
    }

    fun plan(cards: List<WsCard>, live: Boolean, seen: Map<String, Long>, posted: Set<String>,
             own: List<WsOwnSend>, nowMs: Long, firstRun: Boolean): WsAlertPlan {
        if (!live) return WsAlertPlan(emptyList(), emptySet(), seen, posted)
        val ids = cards.map { it.id }.filter { it.isNotBlank() }.toSet()
        val nextSeen = seen.toMutableMap()
        val post = mutableListOf<WsCard>()
        for (c in cards) {
            if (c.id.isBlank() || c.id in seen) continue
            nextSeen[c.id] = nowMs
            if (!c.alert || c.attribution == SCHEDULED_ATTRIBUTION || isOwn(c, own)) continue
            if (firstRun && (createdMs(c)?.let { nowMs - it > FIRST_RUN_RECENT_MS } != false)) continue
            post += c
        }
        val clear = posted - ids
        // Keep what's still waiting; forget the rest after 7 days (a card that comes back later notifies again).
        val kept = nextSeen.filter { (id, at) -> id in ids || nowMs - at < KEEP_MS }
        return WsAlertPlan(post.sortedBy { createdMs(it) ?: Long.MAX_VALUE }, clear, kept, (posted - clear) + post.map { it.id })
    }

    /** The notification's line: category · attribution · Recommended: option. */
    fun text(card: WsCard): String {
        val rec = card.options.firstOrNull { it.id == card.recommended }?.label?.takeIf { it.isNotBlank() }
        val level = card.level.takeIf { card.category == "signal" && it.isNotBlank() }
        return listOfNotNull(
            card.categoryLabel.ifBlank { card.category.replaceFirstChar { it.uppercase() } }.takeIf { it.isNotBlank() }?.let { if (level != null) "$it ($level)" else it },
            card.attribution.takeIf { it.isNotBlank() },
            rec?.let { "Recommended: $it" },
        ).joinToString(" · ")
    }

    /** The card's text without the markdown marks, cut short, for the expanded notification. */
    fun plainBody(body: String, max: Int = 400): String {
        val plain = body.replace(Regex("[*_`#>]+"), "").replace(Regex("\\[([^\\]]*)]\\([^)]*\\)"), "$1")
            .replace(Regex("\\n{3,}"), "\n\n").trim()
        return if (plain.length > max) plain.take(max).trimEnd() + "…" else plain
    }
}

/**
 * Phone side of Workstream: every 15 minutes and when the app opens, read the kiosk's /api/workstream live (never the
 * read cache) and post one notification per new decision, incident or error/critical signal (channel "Workstream").
 * Tapping it, or Open, opens the Workstream screen on that card; there's no Approve here, because decisions need the
 * app's confirm step. The notification is cleared once the card is no longer waiting. The watch mirrors it.
 */
object WorkStreamAlerts {
    private const val CHANNEL = "workstream"
    private const val WORK = "sidecar-workstream"
    private const val PREFS = "workstream-alerts"
    private const val NOTE_ID = 70_000
    private const val TAG = "ws:"
    private val mutex = Mutex()
    @Volatile private var appContext: Context? = null

    fun schedule(context: Context) {
        appContext = context.applicationContext
        val wm = WorkManager.getInstance(context)
        wm.enqueueUniquePeriodicWork(WORK, ExistingPeriodicWorkPolicy.KEEP,
            PeriodicWorkRequestBuilder<WorkStreamAlertWorker>(15, TimeUnit.MINUTES).build())
        wm.enqueueUniqueWork("$WORK-now", ExistingWorkPolicy.REPLACE, OneTimeWorkRequestBuilder<WorkStreamAlertWorker>().build())
    }

    /** This phone just put a card into Workstream (attribution as the kiosk sets it): don't notify it back. */
    fun noteOwnSend(attribution: String) {
        val ctx = appContext ?: return
        val prefs = ctx.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        val kept = prefs.getStringSet("own", emptySet()).orEmpty().filter { (it.substringBefore(' ').toLongOrNull() ?: 0) > now - 86_400_000 }
        prefs.edit().putStringSet("own", (kept + "$now $attribution").toSet()).apply()
    }

    /** The card was acted on in the app: its notification goes now rather than at the next check. */
    fun cancel(context: Context, id: String) = NotificationManagerCompat.from(context).cancel(TAG + id, NOTE_ID)

    internal suspend fun check(context: Context, cards: List<WsCard>, live: Boolean, available: Boolean) = mutex.withLock {
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        val seen = prefs.getStringSet("seen", emptySet()).orEmpty().mapNotNull { e ->
            val at = e.substringBefore(' ').toLongOrNull() ?: return@mapNotNull null
            e.substringAfter(' ', "").takeIf { it.isNotBlank() }?.let { it to at }
        }.toMap()
        val posted = prefs.getStringSet("posted", emptySet()).orEmpty()
        if (!available) {
            // Workstream turned off on the kiosk: nothing is waiting any more.
            posted.forEach { cancel(context, it) }
            prefs.edit().putStringSet("posted", emptySet()).apply()
            return@withLock
        }
        val own = prefs.getStringSet("own", emptySet()).orEmpty().mapNotNull { e ->
            e.substringBefore(' ').toLongOrNull()?.let { WsOwnSend(e.substringAfter(' ', ""), it) }
        }
        val plan = WorkStreamAlertRules.plan(cards, live, seen, posted, own, System.currentTimeMillis(), firstRun = !prefs.getBoolean("started", false))
        plan.clear.forEach { cancel(context, it) }
        plan.post.forEach { post(context, it) }
        prefs.edit()
            .putStringSet("seen", plan.seen.map { (id, at) -> "$at $id" }.toSet())
            .putStringSet("posted", plan.posted)
            .apply { if (live) putBoolean("started", true) }
            .apply()
    }

    private fun ensureChannel(context: Context) {
        val nm = context.getSystemService(NotificationManager::class.java)
        if (nm.getNotificationChannel(CHANNEL) == null)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Workstream", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Decisions, incidents and serious signals waiting for you in Workstream on the kiosk PC."
            })
    }

    private fun post(context: Context, card: WsCard) {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        ensureChannel(context)
        val intent = Intent(context, MainActivity::class.java)
            .putExtra(MainActivity.EXTRA_WORKSTREAM_CARD, card.id)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val open = PendingIntent.getActivity(context, NOTE_ID + (card.id.hashCode() and 0xffff), intent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val line = WorkStreamAlertRules.text(card)
        val body = WorkStreamAlertRules.plainBody(card.body)
        val n = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(card.title.ifBlank { "Workstream" })
            .setContentText(line)
            .setStyle(NotificationCompat.BigTextStyle().bigText(if (body.isBlank()) line else "$line\n\n$body"))
            .setSubText("Workstream")
            .setCategory(NotificationCompat.CATEGORY_EVENT)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setContentIntent(open)
            .addAction(0, "Open", open)   // never Approve here: decisions need the app's confirm step
            .build()
        NotificationManagerCompat.from(context).notify(TAG + card.id, NOTE_ID, n)
    }
}

class WorkStreamAlertWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val c = Reminders.client(applicationContext) ?: return Result.success() // not paired / kiosk unreachable: try next time
        val info = c.workStreamLive() ?: return Result.success()                 // live only: a saved copy never notifies
        WorkStreamAlerts.check(applicationContext, info.items, live = info.connected, available = info.available)
        return Result.success()
    }
}
