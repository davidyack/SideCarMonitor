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
import java.time.Duration
import java.util.concurrent.TimeUnit

/**
 * Phone side of big market moves: every 15 minutes (with the other checks) and whenever the app opens, read the
 * kiosk's Activity feed and post one notification per new market move alert (Source "stocks") from the last 3 hours:
 * the portfolio well beyond its usual daily range, the S&P ±2%, a VIX spike, a big holding's unusual move, a market-wide
 * halt. The kiosk decides (MarketAlertRules) and writes the text in percentages only, never a total; the phone just
 * relays it. A tap opens Stocks on the Insights tab; the watch mirrors the notification.
 */
object MarketAlerts {
    private const val CHANNEL = "market"
    private const val WORK = "sidecar-market"
    private val RECENT: Duration = Duration.ofHours(3)

    fun schedule(context: Context) {
        val wm = WorkManager.getInstance(context)
        wm.enqueueUniquePeriodicWork(WORK, ExistingPeriodicWorkPolicy.KEEP,
            PeriodicWorkRequestBuilder<MarketAlertWorker>(15, TimeUnit.MINUTES).build())
        wm.enqueueUniqueWork("$WORK-now", ExistingWorkPolicy.REPLACE, OneTimeWorkRequestBuilder<MarketAlertWorker>().build())
    }

    private fun ensureChannel(context: Context) {
        val nm = context.getSystemService(NotificationManager::class.java)
        if (nm.getNotificationChannel(CHANNEL) == null)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "Market moves", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Big market moves: your portfolio well beyond its usual day, the S&P 500 ±2%, a VIX spike, a big holding's unusual move."
            })
    }

    internal fun post(context: Context, id: String, title: String, detail: String) {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        ensureChannel(context)
        val intent = Intent(context, MainActivity::class.java)
            .putExtra(MainActivity.EXTRA_STOCKS_INSIGHTS, true)
            .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
        val open = PendingIntent.getActivity(context, 60_000 + (id.hashCode() and 0x7fff), intent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(title)
            .setContentText(detail)
            .setStyle(NotificationCompat.BigTextStyle().bigText(detail))
            .setSubText("Market move")
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setAutoCancel(true)
            .setTimeoutAfter(RECENT.toMillis())   // stale market news clears itself
            .setContentIntent(open)
            .build()
        NotificationManagerCompat.from(context).notify(60_000 + (id.hashCode() and 0x7fff), n)
    }
}

class MarketAlertWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val c = Reminders.client(applicationContext) ?: return Result.success() // not paired / kiosk unreachable: try next time
        val activity = runCatching { c.status().activity }.getOrNull() ?: return Result.success()
        val prefs = applicationContext.getSharedPreferences("market-alerts", Context.MODE_PRIVATE)
        val notified = prefs.getStringSet("notified", emptySet()).orEmpty()
        val fresh = activity.filter { it.source == "stocks" && it.id.isNotBlank() && WeatherAlerts.isRecent(it.start) }
        // Oldest first, so they stack in the order they happened.
        for (a in fresh.filter { it.id !in notified }.reversed()) MarketAlerts.post(applicationContext, a.id, a.kind, a.detail)
        // Remember only what's still recent, so the set doesn't grow forever.
        prefs.edit().putStringSet("notified", fresh.map { it.id }.toSet()).apply()
        return Result.success()
    }
}
