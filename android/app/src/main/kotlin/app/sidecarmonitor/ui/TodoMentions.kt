package app.sidecarmonitor.ui

/**
 * "@SideCar" in to-do notes, the phone's copy of the kiosk's SideCarTasks.TodoMentions display rules: where the
 * mentions are (to highlight them), the "@…" word being typed (to offer the chip) and inserting the mention. The
 * kiosk decides what actually runs.
 */
object TodoMentions {
    const val TAG = "@SideCar"

    private val mention = Regex("""(?<![\w@.])@sidecar(?!\w)""", RegexOption.IGNORE_CASE)

    fun hasMention(text: String?): Boolean = !text.isNullOrEmpty() && mention.containsMatchIn(text)

    /** Start and length of each mention. */
    fun spans(text: String?): List<Pair<Int, Int>> =
        if (text.isNullOrEmpty()) emptyList() else mention.findAll(text).map { it.range.first to (it.range.last - it.range.first + 1) }.toList()

    /** The "@…" word at [caret] that could still become "@SideCar" (start, length), else null. */
    fun partialAt(text: String?, caret: Int): Pair<Int, Int>? {
        if (text.isNullOrEmpty()) return null
        val c = caret.coerceIn(0, text.length)
        var start = c
        while (start > 0 && !text[start - 1].isWhitespace() && text[start - 1] != '@') start--
        if (start == 0 || text[start - 1] != '@') return null
        start--
        if (start > 0 && (text[start - 1].isLetterOrDigit() || text[start - 1] in ".@_")) return null
        var end = c
        while (end < text.length && text[end].isLetterOrDigit()) end++
        val word = text.substring(start, end)
        return if (word.length < TAG.length && TAG.startsWith(word, ignoreCase = true)) start to word.length else null
    }

    /** The chip: replaces the partial word with "@SideCar ", or puts it at the start once. Returns text and caret. */
    fun insert(text: String?, caret: Int): Pair<String, Int> {
        val t = text ?: ""
        partialAt(t, caret)?.let { (start, len) ->
            return t.substring(0, start) + TAG + " " + t.substring(start + len).trimStart() to start + TAG.length + 1
        }
        if (hasMention(t)) return t to caret.coerceIn(0, t.length)
        val rest = t.trimStart()
        return TAG + " " + rest to TAG.length + 1 + rest.length
    }
}
