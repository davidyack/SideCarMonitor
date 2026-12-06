package app.sidecarmonitor.ui

/**
 * Home tile layout rules (pure Kotlin, unit tested in `HomeLayoutTest`): tile sizes, the saved order/size/hidden
 * list per device and orientation, merging it with this release's tiles, moving a tile, and packing the tiles
 * into a column grid. The Compose side is `HomeGrid.kt`.
 */
enum class TileSize(val w: Int, val h: Int, val label: String) {
    Small(1, 1, "1×1"), Wide(2, 1, "2×1"), Tall(1, 2, "1×2"), Large(2, 2, "2×2");

    /** The next size for the cycle button: Small → Wide → Tall → Large → Small. */
    fun next(): TileSize = entries[(ordinal + 1) % entries.size]
}

data class TileSpec(val id: String, val size: TileSize, val hidden: Boolean = false)

data class Placement(val id: String, val col: Int, val row: Int, val w: Int, val h: Int)

object HomeLayout {
    /** Home tile ids. The clock tile opens the Day view; "todo" opens the week. */
    val allIds = listOf("clock", "weather", "cameras", "house", "activity", "todo", "x", "linkedin", "car",
        "workstream", "stocks", "mail", "ideas", "notes", "settings")

    /** Phone (3 columns): close to the old phone column (clock big, cameras and to-do wide, the rest three across). */
    val phoneDefault = listOf(
        TileSpec("clock", TileSize.Large), TileSpec("weather", TileSize.Small), TileSpec("house", TileSize.Small),
        TileSpec("cameras", TileSize.Wide), TileSpec("activity", TileSize.Small),
        TileSpec("todo", TileSize.Wide), TileSpec("x", TileSize.Small),
        TileSpec("linkedin", TileSize.Small), TileSpec("car", TileSize.Small), TileSpec("workstream", TileSize.Small),
        TileSpec("stocks", TileSize.Small), TileSpec("mail", TileSize.Small), TileSpec("ideas", TileSize.Small),
        TileSpec("notes", TileSize.Small), TileSpec("settings", TileSize.Small),
    )

    /** Tablet portrait (4 columns): the old five rows. */
    val portraitDefault = listOf(
        TileSpec("clock", TileSize.Wide), TileSpec("weather", TileSize.Wide),
        TileSpec("cameras", TileSize.Wide), TileSpec("house", TileSize.Small), TileSpec("activity", TileSize.Small),
        TileSpec("todo", TileSize.Wide), TileSpec("workstream", TileSize.Small), TileSpec("linkedin", TileSize.Small),
        TileSpec("stocks", TileSize.Small), TileSpec("x", TileSize.Small), TileSpec("car", TileSize.Small), TileSpec("mail", TileSize.Small),
        TileSpec("ideas", TileSize.Small), TileSpec("notes", TileSize.Small), TileSpec("settings", TileSize.Small),
    )

    /** Tablet landscape (6 columns): the old three rows. */
    val landscapeDefault = listOf(
        TileSpec("clock", TileSize.Wide), TileSpec("weather", TileSize.Small), TileSpec("cameras", TileSize.Wide), TileSpec("house", TileSize.Small),
        TileSpec("todo", TileSize.Small), TileSpec("activity", TileSize.Small), TileSpec("workstream", TileSize.Small),
        TileSpec("linkedin", TileSize.Small), TileSpec("stocks", TileSize.Small), TileSpec("x", TileSize.Small),
        TileSpec("mail", TileSize.Small), TileSpec("ideas", TileSize.Small), TileSpec("notes", TileSize.Small),
        TileSpec("car", TileSize.Small), TileSpec("settings", TileSize.Small),
    )

    fun defaultFor(columns: Int): List<TileSpec> = when {
        columns >= 6 -> landscapeDefault
        columns >= 4 -> portraitDefault
        else -> phoneDefault
    }

    /**
     * The full list to show and edit: the saved one in its order (tiles this release doesn't know are kept, so a
     * later release can still use them), then tiles that are new since it was saved, at their default size.
     */
    fun merge(saved: List<TileSpec>?, defaults: List<TileSpec>): List<TileSpec> {
        if (saved == null) return defaults
        val known = saved.map { it.id }.toSet()
        return saved + defaults.filter { it.id !in known }
    }

    /** What the grid shows: not hidden, and present right now (e.g. Stocks is skipped while it's off on the kiosk). */
    fun visible(full: List<TileSpec>, available: Set<String>): List<TileSpec> =
        full.filter { !it.hidden && it.id in available }

    /**
     * Moves [dragId] to [targetId]'s place in the full list. Dragging forward lands after the target, backward
     * before it, so dropping on a neighbour swaps them. Tiles not on screen keep their place relative to the rest.
     */
    fun move(full: List<TileSpec>, dragId: String, targetId: String): List<TileSpec> {
        if (dragId == targetId) return full
        val from = full.indexOfFirst { it.id == dragId }
        val to = full.indexOfFirst { it.id == targetId }
        if (from < 0 || to < 0) return full
        val list = full.toMutableList()
        val item = list.removeAt(from)
        val target = list.indexOfFirst { it.id == targetId }
        list.add(if (from < to) target + 1 else target, item)
        return list
    }

    /** Moves [dragId] to the end of the full list (dropped below the last tile). */
    fun moveToEnd(full: List<TileSpec>, dragId: String): List<TileSpec> {
        val item = full.firstOrNull { it.id == dragId } ?: return full
        return full.filter { it.id != dragId } + item
    }

    fun update(full: List<TileSpec>, id: String, change: (TileSpec) -> TileSpec): List<TileSpec> =
        full.map { if (it.id == id) change(it) else it }

    /**
     * Dense first-fit packing: each tile, in order, goes into the first spot (top to bottom, left to right) where it
     * fits, so a tall or large tile doesn't leave holes that later small tiles could fill. Widths are capped at
     * [columns].
     */
    fun pack(tiles: List<TileSpec>, columns: Int): List<Placement> {
        val cols = columns.coerceAtLeast(1)
        val taken = ArrayList<BooleanArray>()
        fun free(c: Int, r: Int, w: Int, h: Int): Boolean {
            for (y in r until r + h) {
                val row = taken.getOrNull(y) ?: continue
                for (x in c until c + w) if (row[x]) return false
            }
            return true
        }
        val out = ArrayList<Placement>(tiles.size)
        for (t in tiles) {
            val w = t.size.w.coerceAtMost(cols)
            val h = t.size.h
            var r = 0
            var placed = false
            while (!placed) {
                for (c in 0..cols - w) {
                    if (free(c, r, w, h)) {
                        while (taken.size < r + h) taken.add(BooleanArray(cols))
                        for (y in r until r + h) for (x in c until c + w) taken[y][x] = true
                        out.add(Placement(t.id, c, r, w, h))
                        placed = true
                        break
                    }
                }
                r++
            }
        }
        return out
    }

    fun rows(placements: List<Placement>): Int = placements.maxOfOrNull { it.row + it.h } ?: 0

    /** The tile covering a cell, if any. */
    fun at(placements: List<Placement>, col: Int, row: Int): Placement? =
        placements.firstOrNull { col >= it.col && col < it.col + it.w && row >= it.row && row < it.row + it.h }

    /** Saved form: `id:Size:h` joined by commas (h = hidden). Unreadable entries are skipped. */
    fun encode(full: List<TileSpec>): String =
        full.joinToString(",") { "${it.id}:${it.size.name}${if (it.hidden) ":h" else ""}" }

    fun decode(text: String?): List<TileSpec>? {
        if (text.isNullOrBlank()) return null
        val list = text.split(',').mapNotNull { part ->
            val bits = part.trim().split(':')
            val id = bits.getOrNull(0)?.takeIf { it.isNotBlank() } ?: return@mapNotNull null
            val size = TileSize.entries.firstOrNull { it.name == bits.getOrNull(1) } ?: return@mapNotNull null
            TileSpec(id, size, bits.getOrNull(2) == "h")
        }.distinctBy { it.id }
        return list.ifEmpty { null }
    }
}
