package app.sidecarmonitor.ui

import app.sidecarmonitor.data.ActivityItem
import java.time.Duration
import java.time.Instant
import java.time.LocalDateTime
import java.time.OffsetDateTime
import java.time.ZoneId

/**
 * The Cameras tile's recent event: the newest camera event (not house, door, weather or system) that started within
 * the last 10 minutes, not cleared from Activity. Same rules as the kiosk and desk (SideCarTasks.CameraTileRules).
 */
internal object RecentCameraEvent {
    private val WINDOW: Duration = Duration.ofMinutes(10)
    private val SKEW: Duration = Duration.ofMinutes(2)
    private const val MAX_DESCRIPTION = 60

    fun startOf(a: ActivityItem): Instant? =
        runCatching { OffsetDateTime.parse(a.start).toInstant() }.getOrNull()
            ?: runCatching { LocalDateTime.parse(a.start).atZone(ZoneId.systemDefault()).toInstant() }.getOrNull()

    fun pick(activity: List<ActivityItem>, now: Instant = Instant.now()): ActivityItem? =
        activity.mapNotNull { a -> if (a.source != "camera" || a.cleared) null else startOf(a)?.let { a to it } }
            .filter { (_, at) -> val age = Duration.between(at, now); age <= WINDOW && age >= SKEW.negated() }
            .maxByOrNull { it.second }?.first

    /** "just now" or "3 min ago". */
    fun ago(a: ActivityItem, now: Instant = Instant.now()): String {
        val minutes = startOf(a)?.let { Duration.between(it, now).toMinutes() } ?: 0
        return if (minutes < 1) "just now" else "$minutes min ago"
    }

    /** The description's first sentence (clipped), else the label. */
    fun what(a: ActivityItem): String {
        var d = a.description?.trim().orEmpty()
        if (d.isEmpty()) return a.kind.ifBlank { "Motion" }
        val stop = d.indexOf(". ")
        if (stop > 0) d = d.substring(0, stop)
        d = d.trimEnd('.', ' ')
        return if (d.length > MAX_DESCRIPTION) d.substring(0, MAX_DESCRIPTION - 1).trimEnd() + "…" else d
    }
}
