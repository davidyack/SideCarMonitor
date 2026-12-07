package app.sidecarmonitor.ui

/** One display block of Today's story: a paragraph or a bullet. */
data class StoryBlock(val bullet: Boolean, val text: String)

/**
 * The story as paragraphs (one per line; blank lines are spacing) and bullets (lines starting "- ", "* " or "• ", the
 * marker dropped). Mirrors the kiosk's InsightStory.Blocks (unit tested on both sides).
 */
fun storyBlocks(text: String?): List<StoryBlock> =
    (text ?: "").replace("\r\n", "\n").split('\n').map { it.trim() }.filter { it.isNotEmpty() }.map { line ->
        if (line.length > 2 && line[0] in "-*•" && line[1] == ' ') StoryBlock(true, line.substring(2).trim()) else StoryBlock(false, line)
    }
