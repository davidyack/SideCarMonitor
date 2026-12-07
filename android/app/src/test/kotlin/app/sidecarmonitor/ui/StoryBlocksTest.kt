package app.sidecarmonitor.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class StoryBlocksTest {
    @Test fun paragraphsAndBullets() {
        val b = storyBlocks("Stocks fell hard.\n\n- NVDA -6% on export curbs\n* Treasuries rallied\nWatch the Fed.")
        assertEquals(4, b.size)
        assertFalse(b[0].bullet)
        assertTrue(b[1].bullet)
        assertEquals("NVDA -6% on export curbs", b[1].text)
        assertEquals("Treasuries rallied", b[2].text)
        assertFalse(b[3].bullet)
    }

    @Test fun aNegativeNumberIsNotABullet() {
        assertFalse(storyBlocks("-2.1% today")[0].bullet)
        assertEquals(0, storyBlocks(null).size)
    }
}
