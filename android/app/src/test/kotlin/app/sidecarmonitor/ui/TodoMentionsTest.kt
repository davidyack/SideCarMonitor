package app.sidecarmonitor.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Same cases as the kiosk's TodoMentionsTests (SideCarTasks), so the two rules stay in step. */
class TodoMentionsTest {
    @Test fun detectsTheMentionAsAWordOfItsOwn() {
        assertTrue(TodoMentions.hasMention("@SideCar find three flights under \$400"))
        assertTrue(TodoMentions.hasMention("Hey @SIDECAR, what's the status?"))
        assertTrue(TodoMentions.hasMention("can you look (@SideCar)"))
        assertFalse(TodoMentions.hasMention("mail me at me@sidecar.app"))
        assertFalse(TodoMentions.hasMention("@sidecarbot do it"))
        assertFalse(TodoMentions.hasMention("SideCar should look at this"))
    }

    @Test fun spans() = assertEquals(listOf(4 to 8), TodoMentions.spans("Hey @sidecar, go"))

    @Test fun chipShowsWhileTypingAnAtWordThatCouldBecomeSideCar() {
        assertEquals(5, TodoMentions.partialAt("find @", 6)?.first)
        assertEquals(0, TodoMentions.partialAt("@si", 3)?.first)
        assertEquals(4, TodoMentions.partialAt("hi (@Side", 9)?.first)
        assertNull(TodoMentions.partialAt("me@si", 5))
        assertNull(TodoMentions.partialAt("@SideCar", 8))
        assertNull(TodoMentions.partialAt("@bob", 4))
        assertNull(TodoMentions.partialAt("no mention", 10))
    }

    @Test fun chipInsertsTheMention() {
        assertEquals("find flights @SideCar " to 22, TodoMentions.insert("find flights @si", 16))
        assertEquals("@SideCar draft a reply" to 22, TodoMentions.insert("draft a reply", 0))
        assertEquals("@SideCar " to 9, TodoMentions.insert("", 0))
        assertEquals("@SideCar go" to 3, TodoMentions.insert("@SideCar go", 3))
    }
}
