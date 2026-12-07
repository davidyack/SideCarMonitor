package app.sidecarmonitor.ui

/** A ticker found in text: the characters to make tappable (a cashtag's "$" included) and the symbol. */
data class TickerSpan(val start: Int, val length: Int, val symbol: String)

/**
 * Finds stock tickers in free text (unit tested in TickerLinksTest). A mirror of the kiosk's SideCarTasks/TickerLinks.cs:
 * "$TSLA" cashtags always; "NASDAQ: NVDA" always; "(NVDA)" when known, or 2-5 letters that aren't a finance acronym,
 * a common word or the initials of the words just before it; a bare all-caps word (2-5 letters, optional ".B") only
 * when it's in the known set (from the kiosk's /api/stocks/symbols), not an acronym or common word, and the line isn't
 * shouting. Never inside URLs, e-mail addresses, `code` or [markdown link](text).
 */
object TickerLinks {
    val neverTickers: Set<String> = setOf(
        "I", "A", "IRA", "IRAS", "ETF", "ETFS", "CPA", "CD", "CDS", "SS", "SSA", "RMD", "RMDS", "QCD", "QCDS", "HSA", "IRMAA", "AGI", "MAGI",
        "LTCG", "STCG", "NIIT", "CEO", "CFO", "CTO", "COO", "AI", "US", "USA", "USD", "EUR", "GBP", "ET", "EST", "EDT", "PT", "PST", "PDT", "CT",
        "MT", "UTC", "GMT", "AM", "PM", "OK", "FRA", "PIA", "SSDI", "SSI", "LTC", "YTD", "MTD", "QTD", "TTM", "PE", "EPS", "ROI", "ROE", "ROA",
        "GDP", "CPI", "PPI", "PCE", "FOMC", "FED", "SEC", "IRS", "FDIC", "SIPC", "IPO", "M&A", "TBD", "FYI", "ASAP", "FAQ", "API", "URL",
        "PDF", "CSV", "JSON", "HTML", "HTTP", "UI", "UX", "IT", "HR", "PR", "QA", "KPI", "OKR", "ESG", "REIT", "REITS", "MLP", "MLPS",
        "ATM", "OTM", "ITM", "IV", "OI", "DTE", "NAV", "AUM", "APY", "APR", "YOY", "QOQ", "MOM", "EOD", "EOM", "EOY", "Q1", "Q2", "Q3", "Q4",
        "FY", "H1", "H2", "LLC", "INC", "LTD", "CO", "CORP", "NYSE", "NASDAQ", "AMEX", "OTC", "CBOE", "SP", "DJIA", "VAR", "CVAR", "DCA",
        "TLH", "RSU", "RSUS", "ESPP", "ISO", "NSO", "AMT", "W2", "K1", "SEP", "SIMPLE", "TSP", "FSA", "HDHP", "ACA", "COLA", "PMI", "HELOC",
        "LTV", "DTI", "FICO", "UK", "EU", "UN", "NATO", "OPEC", "NA", "N/A", "TV", "PC", "OS", "ID", "PIN", "SMS", "GPS", "EV", "EVS", "GPU",
        "CPU", "SAAS", "B2B", "B2C", "LLM", "GPT", "ML", "AR", "VR", "IOT", "CRM", "ERP", "MVP", "RD", "PMC", "CTC", "MCP", "SDK",
        "WSJ", "CNBC", "NYT", "FT",
    )

    val commonWords: Set<String> = setOf(
        "AN", "AS", "AT", "BE", "BY", "DO", "GO", "HE", "IF", "IN", "IS", "ME", "MY", "NO", "OF", "ON", "OR", "SO", "TO", "UP", "WE",
        "ALL", "AND", "ANY", "ARE", "BUT", "CAN", "DID", "FOR", "GET", "GOT", "HAS", "HAD", "HER", "HIM", "HIS", "HOW", "ITS", "LET",
        "MAY", "NEW", "NOT", "NOW", "OLD", "ONE", "OUR", "OUT", "OWN", "PUT", "SAY", "SEE", "SHE", "THE", "TOO", "TWO", "USE", "WAS",
        "WAY", "WHO", "WHY", "YES", "YET", "YOU", "BIG", "LOW", "HIGH", "KEY", "REAL", "SAFE", "FAST", "NEXT", "LAST", "BEST", "GOOD",
        "MOST", "MORE", "LESS", "ONLY", "JUST", "ALSO", "VERY", "MUST", "WILL", "WITH", "FROM", "THAT", "THIS", "THEY", "THEM", "THEN",
        "WHAT", "WHEN", "OPEN", "HOLD", "SELL", "BUY", "CASH", "PLAN", "NOTE", "LOVE", "LIFE", "HOME", "CAR", "CARS", "FUN", "PLAY",
        "TRUE", "FALSE", "NONE", "NULL", "STOP", "DONE", "WARN", "INFO", "HELP", "EDIT", "SAVE", "SEND", "RISK", "GAIN", "LOSS", "DATA",
        "WIN", "WINS", "NICE", "COST", "RUN", "TECH", "GROW", "HUGE", "BOTH", "EACH", "EVER", "MANY", "MUCH", "SOME", "SUCH", "WELL",
    )

    private const val SYM = "[A-Za-z]{1,5}(?:[.\\-][A-Za-z])?"
    private val excluded = Regex(
        "```[\\s\\S]*?(```|$)|`[^`\\n]*`|\\[[^\\]\\n]*]\\([^)\\s]*\\)|\\b(?:https?://|www\\.)[^\\s<>()]+|[\\w.+\\-]+@[\\w\\-]+\\.[\\w.\\-]+",
        RegexOption.IGNORE_CASE)
    private val cashtag = Regex("(?<![\\w$&/@#])\\$($SYM)(?![\\w&/])")
    private val exchange = Regex("\\b(?:NASDAQ|Nasdaq|NYSE(?:\\s?Arca|ARCA|\\s?American)?|AMEX|BATS|CBOE|Cboe|OTC|OTCMKTS|TSX)\\s*:\\s*([A-Z]{1,5}(?:[.\\-][A-Z])?)(?![\\w&/])")
    private val paren = Regex("\\(\\s*([A-Z]{1,5}(?:[.\\-][A-Z])?)\\s*\\)")
    private val bare = Regex("(?<![\\w$&/@#.\\-])([A-Z]{2,5}(?:[.\\-][A-Z])?)(?![\\w&/@]|[.\\-][A-Za-z0-9])")
    private val word = Regex("[A-Za-z][A-Za-z'&]*")

    /** Upper-cased, "-" class separators written as "." (BRK.B). */
    fun normalize(symbol: String): String = symbol.trim().trimStart('$').uppercase().replace('-', '.')

    /** The tickers in [text], in order, never overlapping. [known] is matched case-insensitively, "." and "-" alike. */
    fun find(text: String?, known: Collection<String>?): List<TickerSpan> {
        if (text.isNullOrEmpty()) return emptyList()
        val knownMap = HashMap<String, String>()
        known?.forEach { k -> if (k.isNotBlank()) { val up = k.trim().uppercase(); knownMap.putIfAbsent(normalize(up), up) } }
        val blocked = BooleanArray(text.length)
        for (m in excluded.findAll(text)) for (i in m.range) blocked[i] = true
        val taken = BooleanArray(text.length)
        val found = ArrayList<TickerSpan>()
        fun lookup(s: String) = knownMap[normalize(s)]
        fun canonical(s: String) = lookup(s) ?: normalize(s)
        fun add(start: Int, length: Int, symbol: String) {
            for (i in start until start + length) if (blocked[i] || taken[i]) return
            for (i in start until start + length) taken[i] = true
            found.add(TickerSpan(start, length, symbol))
        }
        for (m in cashtag.findAll(text)) add(m.range.first, m.value.length, canonical(m.groupValues[1]))
        for (m in exchange.findAll(text)) {
            val g = m.groups[1] ?: continue
            if (g.value in neverTickers) continue
            add(g.range.first, g.value.length, canonical(g.value))
        }
        for (m in paren.findAll(text)) {
            val g = m.groups[1] ?: continue
            val s = g.value
            if (s in neverTickers) continue
            val isKnown = lookup(s) != null
            if (!isKnown && (s.length < 2 || s in commonWords || isAcronymOfPrecedingWords(text, m.range.first, s))) continue
            add(g.range.first, s.length, canonical(s))
        }
        if (knownMap.isNotEmpty()) {
            for (m in bare.findAll(text)) {
                val g = m.groups[1] ?: continue
                val s = g.value
                if (s in neverTickers || s in commonWords) continue
                val k = lookup(s) ?: continue
                if (shouting(text, g.range.first)) continue
                add(g.range.first, s.length, k)
            }
        }
        return found.sortedBy { it.start }
    }

    /** "Required Minimum Distribution (RMD)": the letters are the initials of the words right before it. */
    fun isAcronymOfPrecedingWords(text: String, parenIndex: Int, symbol: String): Boolean {
        val letters = symbol.filter { it.isLetter() }
        val words = word.findAll(text.substring(0, parenIndex)).map { it.value }.toList()
        val meaningful = words.filter { it.length > 3 || it[0].isUpperCase() }
        for (list in listOf(words, meaningful)) {
            if (list.size < letters.length) continue
            val tail = list.takeLast(letters.length)
            if (tail.withIndex().all { (i, w) -> w[0].uppercaseChar() == letters[i] }) return true
        }
        if (words.isNotEmpty()) {
            val caps = words.last().filter { it.isUpperCase() }
            if (caps.length >= 2 && caps == letters) return true
        }
        return false
    }

    private fun shouting(text: String, index: Int): Boolean {
        val start = text.lastIndexOf('\n', maxOf(0, index - 1)) + 1
        var end = text.indexOf('\n', index)
        if (end < 0) end = text.length
        val words = word.findAll(text.substring(start, end)).map { it.value }.filter { it.length >= 2 }.toList()
        if (words.size < 4) return false
        val upper = words.count { w -> w.all { !it.isLetter() || it.isUpperCase() } }
        return upper * 10 >= words.size * 6
    }
}
