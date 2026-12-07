package app.sidecarmonitor.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Same cases as the kiosk's WorkStreamCardsTests light-markdown tests (SideCarTasks.LightMarkdown), so the rules stay in step. */
class LightMarkdownTest {
    private fun italic(line: String): String? =
        MD_INLINE.findAll(line).map { it.groupValues[6].ifEmpty { it.groupValues[7] } }.firstOrNull { it.isNotEmpty() }

    @Test fun underscoreLineIsItalic() =
        assertEquals("SideCar > portfolio insights · tax · medium confidence", italic("_SideCar > portfolio insights · tax · medium confidence_"))

    @Test fun starIsItalicAndBoldStillBold() {
        assertEquals("important", italic("an *important* word"))
        assertEquals("bold", MD_INLINE.find("**bold** text")!!.groupValues[1])
    }

    @Test fun noItalicsInsideWordsOrMath() {
        listOf("call record_decision with the snake_case_name", "2 * 3 * 4 is 24", "a_b").forEach { assertEquals(it, null, italic(it)) }
    }

    @Test fun urlsKeepUnderscores() =
        assertEquals("https://example.com/a_b_c/d_e", MD_INLINE.find("see https://example.com/a_b_c/d_e here")!!.groupValues[5])

    @Test fun rules() {
        assertTrue(MD_RULE.matches("---"))
        assertTrue(MD_RULE.matches("  *** "))
        assertFalse(MD_RULE.matches("--- not a rule"))
    }
}
