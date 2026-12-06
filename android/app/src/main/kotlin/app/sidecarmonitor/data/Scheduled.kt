package app.sidecarmonitor.data

import kotlinx.serialization.Serializable

// Scheduled jobs: work SideCar scheduled for itself on the kiosk (GET /api/scheduled, ScheduledJobs.ToJson on the kiosk).

@Serializable
data class ScheduledJobRow(
    val id: String = "", val title: String = "", val status: String = "", val nextRunText: String? = null,
    val repeats: String = "", val deliverText: String = "", val toPhone: Boolean = false, val originalRequest: String = "",
    val instructions: String = "", val lastRun: String? = null, val lastRunText: String? = null, val lastStatus: String = "",
    val lastResult: String = "", val lastBody: String = "", val lastDeliveredTo: String = "", val lastRunId: String = "",
)

@Serializable
data class ScheduledInfo(val available: Boolean = false, val active: Int = 0, val max: Int = 20, val jobs: List<ScheduledJobRow> = emptyList())
