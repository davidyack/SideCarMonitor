package app.sidecarmonitor.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Same cases as the kiosk's TickerLinksTests (SideCarTasks), so the two rules stay in step. */
class TickerLinksTest {
    private val known = listOf("NVDA", "SPY", "QQQ", "VTI", "AAPL", "BRK.B", "WES", "ET", "IT", "ALL", "O", "VIX", "CD")
    private fun syms(text: String, k: Collection<String> = known) = TickerLinks.find(text, k).map { it.symbol }

    @Test fun cashtagsAlwaysCount() {
        val text = "Watching \$TSLA and \$pltr today."
        val spans = TickerLinks.find(text, emptyList())
        assertEquals(listOf("TSLA", "PLTR"), spans.map { it.symbol })
        assertEquals("\$TSLA", text.substring(spans[0].start, spans[0].start + spans[0].length))
    }

    @Test fun dollarAmountsAreNotCashtags() = assertEquals(emptyList<String>(), syms("It cost \$5 and \$12.50, about \$1.2M.", emptyList()))

    @Test fun bareKnownSymbols() = assertEquals(listOf("NVDA", "SPY", "WES"), syms("NVDA beat SPY today; WES is flat."))

    @Test fun bareUnknownCapsAreNot() = assertEquals(emptyList<String>(), syms("The FOO report and BAR team said ZZZ."))

    @Test fun financeAcronymsNever() {
        assertEquals(emptyList<String>(), syms("Move it to the IRA, ask a CPA about the RMD, QCD and HSA; the CD matures at 9 AM ET. IT said OK."))
        assertEquals(emptyList<String>(), syms("Your MAGI, AGI, IRMAA, LTCG, NIIT, YTD, MTD, FRA, PIA, SSDI, LTC and P/E look fine. AI and US too."))
    }

    @Test fun commonWordsAndSingleLetters() {
        assertEquals(emptyList<String>(), syms("We want ALL of it. O well."))
        assertEquals(listOf("ALL", "O"), syms("Allstate (ALL) and Realty Income (\$O)."))
    }

    @Test fun parenthesized() {
        assertEquals(listOf("PLTR"), syms("Palantir (PLTR) rallied.", emptyList()))
        assertEquals(emptyList<String>(), syms("Total Addressable Market (TAM) and an Exchange Traded Note (ETN).", emptyList()))
        assertEquals(emptyList<String>(), syms("Options (A) and (B).", emptyList()))
    }

    @Test fun exchangePrefixes() = assertEquals(listOf("NVDA", "BRK.B"), syms("NASDAQ: NVDA and NYSE:BRK.B", emptyList()))

    @Test fun classSuffix() = assertEquals(listOf("BRK.B", "BRK.B"), syms("BRK.B and BRK-B"))

    @Test fun urlsCodeAndLinksSkipped() {
        assertEquals(emptyList<String>(), syms("See https://example.com/NVDA/SPY and `SPY` or [NVDA news](https://x.com/a) mail spy@SPY.com"))
        assertEquals(listOf("QQQ"), syms("[link](https://x.com/SPY) then QQQ"))
    }

    @Test fun shouting() {
        assertEquals(emptyList<String>(), syms("WHY SPY AND QQQ ARE MOVING TODAY"))
        assertEquals(listOf("NVDA"), syms("WHY \$NVDA IS MOVING TODAY"))
    }

    @Test fun partialWords() = assertEquals(emptyList<String>(), syms("spy nvda SPYX xSPY S&P 500 AT&T"))

    @Test fun acronyms() {
        assertTrue(TickerLinks.isAcronymOfPrecedingWords("Required Minimum Distribution (RMD)", 30, "RMD"))
        assertFalse(TickerLinks.isAcronymOfPrecedingWords("Nvidia (NVDA)", 7, "NVDA"))
    }
}
