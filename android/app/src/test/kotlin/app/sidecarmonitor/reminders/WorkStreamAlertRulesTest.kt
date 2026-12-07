package app.sidecarmonitor.reminders

import app.sidecarmonitor.data.WsCard
import app.sidecarmonitor.data.WsOption
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

class WorkStreamAlertRulesTest {
    private val now = Instant.parse("2026-12-06T14:00:00Z").toEpochMilli()
    private val hour = 3_600_000L

    private fun card(id: String, minutesAgo: Long = 5, category: String = "decision", alert: Boolean = true, attribution: String = "agent > x") =
        WsCard(id = id, category = category, categoryLabel = category.replaceFirstChar { it.uppercase() }, title = "Card $id",
            alert = alert, attribution = attribution,
            created = Instant.ofEpochMilli(now - minutesAgo * 60_000).toString().replace("Z", "+00:00"))

    private fun plan(cards: List<WsCard>, seen: Map<String, Long> = emptyMap(), posted: Set<String> = emptySet(),
                     own: List<WsOwnSend> = emptyList(), live: Boolean = true, firstRun: Boolean = false) =
        WorkStreamAlertRules.plan(cards, live, seen, posted, own, now, firstRun)

    @Test fun newAlertCardsNotifyOnceOldestFirst() {
        val p = plan(listOf(card("b", 2), card("a", 30)))
        assertEquals(listOf("a", "b"), p.post.map { it.id })
        assertEquals(setOf("a", "b"), p.posted)
        val again = plan(listOf(card("b", 2), card("a", 30)), seen = p.seen, posted = p.posted)
        assertTrue(again.post.isEmpty())
        assertTrue(again.clear.isEmpty())
    }

    @Test fun onlyDecisionsIncidentsAndSeriousSignals() {
        val p = plan(listOf(card("d"), card("i", category = "incident"), card("s", category = "signal", alert = true),
            card("info", category = "signal", alert = false), card("draft", category = "draft", alert = false)))
        assertEquals(setOf("d", "i", "s"), p.post.map { it.id }.toSet())
        assertTrue("non-alert cards are still marked seen", "info" in p.seen && "draft" in p.seen)
    }

    @Test fun scheduledJobCardsAreLeftToScheduledResults() {
        assertTrue(plan(listOf(card("j", attribution = WorkStreamAlertRules.SCHEDULED_ATTRIBUTION))).post.isEmpty())
    }

    @Test fun cardsThePhoneCausedDontNotify() {
        val sentAt = now - 6 * 60_000
        val own = listOf(WsOwnSend(WorkStreamAlertRules.INSIGHTS_ATTRIBUTION, sentAt))
        val mine = card("mine", 5, attribution = WorkStreamAlertRules.INSIGHTS_ATTRIBUTION)
        val otherSource = card("other", 5)
        val muchLater = card("later", 1, attribution = WorkStreamAlertRules.INSIGHTS_ATTRIBUTION).copy(
            created = Instant.ofEpochMilli(sentAt + 2 * hour).toString())
        val p = plan(listOf(mine, otherSource, muchLater), own = own)
        assertEquals(setOf("other", "later"), p.post.map { it.id }.toSet())
    }

    @Test fun firstRunOnlyNotifiesRecentCards() {
        val p = plan(listOf(card("new", 30), card("old", 5 * 60), card("noDate").copy(created = "")), firstRun = true)
        assertEquals(listOf("new"), p.post.map { it.id })
        assertEquals(setOf("new", "old", "noDate"), p.seen.keys)
    }

    @Test fun staleListNeitherPostsNorClears() {
        val p = plan(listOf(card("x")), seen = mapOf("y" to now), posted = setOf("y"), live = false)
        assertTrue(p.post.isEmpty())
        assertTrue(p.clear.isEmpty())
        assertEquals(setOf("y"), p.posted)
    }

    @Test fun cardNoLongerWaitingClearsItsNotification() {
        val p = plan(listOf(card("a")), seen = mapOf("a" to now, "gone" to now), posted = setOf("a", "gone"))
        assertEquals(setOf("gone"), p.clear)
        assertEquals(setOf("a"), p.posted)
    }

    @Test fun seenIdsArePrunedAfterSevenDaysUnlessStillWaiting() {
        val old = now - 8 * 24 * hour
        val p = plan(listOf(card("waiting")), seen = mapOf("waiting" to old, "gone" to old, "recent" to now - hour))
        assertEquals(setOf("waiting", "recent"), p.seen.keys)
        assertFalse(p.post.any { it.id == "waiting" })
    }

    @Test fun textNamesCategoryAttributionAndRecommendedOption() {
        val c = card("a", attribution = "SideCar > portfolio insights").copy(
            options = listOf(WsOption("keep", "Keep it"), WsOption("trim", "Trim to 10%")), recommended = "trim")
        assertEquals("Decision · SideCar > portfolio insights · Recommended: Trim to 10%", WorkStreamAlertRules.text(c))
        val signal = card("s", category = "signal").copy(level = "critical", attribution = "")
        assertEquals("Signal (critical)", WorkStreamAlertRules.text(signal))
    }

    @Test fun plainBodyDropsMarkdownAndCuts() {
        assertEquals("Bold and link", WorkStreamAlertRules.plainBody("**Bold** and [link](https://x.test)"))
        assertEquals(11, WorkStreamAlertRules.plainBody("a".repeat(50), max = 10).length)
    }
}
