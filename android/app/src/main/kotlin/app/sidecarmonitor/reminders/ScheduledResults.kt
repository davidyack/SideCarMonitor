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
import java.util.concurrent.TimeUnit

/**
 * Results of scheduled jobs that should reach the phone (deliver "workstream+phone"): every 15 minutes and when the app
 * opens, read the kiosk's /api/scheduled and post one notification per new result from the last 3 hours (each run has
 * its own lastRunId). The full result is in Workstream on the kiosk.
 */
object ScheduledResults {
    private const val CHANNEL = "sidecar-results"
    private const val WORK = "sidecar-scheduled"

    fun schedule(context: Context) {
        val wm = WorkManager.getInstance(context)
        wm.enqueueUniquePeriodicWork(WORK, ExistingPeriodicWorkPolicy.KEEP,
            PeriodicWorkRequestBuilder<ScheduledResultWorker>(15, TimeUnit.MINUTES).build())
        wm.enqueueUniqueWork("$WORK-now", ExistingWorkPolicy.REPLACE, OneTimeWorkRequestBuilder<ScheduledResultWorker>().build())
    }

    private fun ensureChannel(context: Context) {
        val nm = context.getSystemService(NotificationManager::class.java)
        if (nm.getNotificationChannel(CHANNEL) == null)
            nm.createNotificationChannel(NotificationChannel(CHANNEL, "SideCar results", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Results of work you asked SideCar to do later (scheduled jobs)."
            })
    }

    internal fun post(context: Context, runId: String, title: String, detail: String) {
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        ensureChannel(context)
        val open = PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val n = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentTitle(title)
            .setContentText(detail)
            .setStyle(NotificationCompat.BigTextStyle().bigText(detail))
            .setSubText("Scheduled job")
            .setAutoCancel(true)
            .setContentIntent(open)
            .build()
        NotificationManagerCompat.from(context).notify(60_000 + (runId.hashCode() and 0x7fff), n)
    }
}

class ScheduledResultWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        val c = Reminders.client(applicationContext) ?: return Result.success() // not paired / kiosk unreachable: try next time
        val jobs = runCatching { c.scheduled().jobs }.getOrNull() ?: return Result.success()
        val prefs = applicationContext.getSharedPreferences("scheduled-results", Context.MODE_PRIVATE)
        val notified = prefs.getStringSet("notified", emptySet()).orEmpty()
        val fresh = jobs.filter {
            it.toPhone && it.lastRunId.isNotBlank() && it.lastStatus in setOf("ok", "late") &&
                it.lastRun != null && WeatherAlerts.isRecent(it.lastRun)
        }
        for (j in fresh.filter { it.lastRunId !in notified })
            ScheduledResults.post(applicationContext, j.lastRunId, j.lastResult.ifBlank { j.title }, j.lastBody.ifBlank { "Open Workstream on SideCar for the result." })
        prefs.edit().putStringSet("notified", fresh.map { it.lastRunId }.toSet()).apply()
        return Result.success()
    }
}
