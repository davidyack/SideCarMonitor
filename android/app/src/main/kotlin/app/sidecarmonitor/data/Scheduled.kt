package app.sidecarmonitor.data

import kotlinx.serialization.Serializable

// Scheduled jobs: work SideCar scheduled for itself on the kiosk (GET /api/scheduled, ScheduledJobs.ToJson on the kiosk).

@Serializable
data class ScheduledJobRow(
    val id: String = "", val title: String = "", val status: String = "", val nextRunText: String? = null,
    val repeats: String = "", val deliverText: String = "", val toPhone: Boolean = false, val originalRequest: String = "",
    val instructions: String = "", val lastRun: String? = null, val lastRunText: String? = null, val lastStatus: String = "",
    val lastResult: String = "", val lastBody: String = "", val lastDeliveredTo: String = "", val lastRunId: String = "",
    // Research briefs (kind "brief"): the cadence line ("Weekly · Mon 8:00 AM") and the note the last run saved in
    // Notes › Agent briefs (kiosk id and path relative to the notes folder, which the phone's copy mirrors).
    val kind: String = "", val repeat: String = "", val topic: String? = null, val cadence: String? = null,
    val lastNoteId: String? = null, val lastNotePath: String? = null,
) {
    val isBrief: Boolean get() = kind == "brief"
}

/** A note to open on the Notes screen: by path (relative to the notes folder), else by id; else its folder opens. */
data class NoteFocus(val path: String?, val id: String?)

@Serializable
data class ScheduledInfo(val available: Boolean = false, val active: Int = 0, val max: Int = 20, val jobs: List<ScheduledJobRow> = emptyList())
