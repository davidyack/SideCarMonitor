package app.sidecarmonitor.ui

import app.sidecarmonitor.data.ActivityItem
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.time.Instant

class RecentCameraEventTest {
    private val now = Instant.parse("2026-12-06T14:00:00Z")
    private fun ev(id: String, minutesAgo: Long, source: String = "camera", cleared: Boolean = false) = ActivityItem(
        camera = "Front", kind = "Person", start = now.minusSeconds(minutesAgo * 60).toString().replace("Z", "+00:00"),
        active = false, duration = "", id = id, source = source, cleared = cleared)

    @Test fun newestRecentCameraEventWins() {
        assertEquals("b", RecentCameraEvent.pick(listOf(ev("a", 8), ev("b", 3), ev("c", 1, source = "door")), now)?.id)
    }

    @Test fun clearedEventsNeverShow() {
        assertEquals("a", RecentCameraEvent.pick(listOf(ev("a", 8), ev("b", 3, cleared = true)), now)?.id)
        assertNull(RecentCameraEvent.pick(listOf(ev("a", 8, cleared = true), ev("b", 3, cleared = true)), now))
    }
}
