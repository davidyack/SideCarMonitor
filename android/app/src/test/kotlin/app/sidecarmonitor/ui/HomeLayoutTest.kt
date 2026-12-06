package app.sidecarmonitor.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class HomeLayoutTest {
    private fun s(id: String, size: TileSize = TileSize.Small, hidden: Boolean = false) = TileSpec(id, size, hidden)
    private fun Placement.pos() = Triple(id, col, row)

    @Test fun smallTilesFillRowsLeftToRight() {
        val p = HomeLayout.pack(listOf(s("a"), s("b"), s("c"), s("d")), 3)
        assertEquals(listOf(Triple("a", 0, 0), Triple("b", 1, 0), Triple("c", 2, 0), Triple("d", 0, 1)), p.map { it.pos() })
        assertEquals(2, HomeLayout.rows(p))
    }

    @Test fun largeTileWithSmallsBesideIt() {
        val p = HomeLayout.pack(listOf(s("L", TileSize.Large), s("a"), s("b"), s("c")), 3)
        assertEquals(listOf(Triple("L", 0, 0), Triple("a", 2, 0), Triple("b", 2, 1), Triple("c", 0, 2)), p.map { it.pos() })
    }

    @Test fun tallTileHoleIsFilledByALaterSmall() {
        // a b T / W W T / c
        val p =HomeLayout.pack(listOf(s("a"), s("b"), s("T", TileSize.Tall), s("W", TileSize.Wide), s("c")), 3)
        assertEquals(Triple("W", 0, 1), p.first { it.id == "W" }.pos())
        assertEquals(Triple("c", 0, 2), p.first { it.id == "c" }.pos())
        val p2 = HomeLayout.pack(listOf(s("W", TileSize.Wide), s("T", TileSize.Tall), s("W2", TileSize.Wide), s("c")), 3)
        // W W T / W2 W2 T  then c on row 2
        assertEquals(Triple("W2", 0, 1), p2.first { it.id == "W2" }.pos())
        assertEquals(Triple("c", 0, 2), p2.first { it.id == "c" }.pos())
        val p3 = HomeLayout.pack(listOf(s("W", TileSize.Wide), s("x"), s("T", TileSize.Tall), s("c")), 3)
        // W W x / T c .  : T goes to (0,1), c fills (1,1)
        assertEquals(Triple("T", 0, 1), p3.first { it.id == "T" }.pos())
        assertEquals(Triple("c", 1, 1), p3.first { it.id == "c" }.pos())
        // T W W / T a .  : the Small after the Wide goes up beside the tall tile, not below it.
        val p4 = HomeLayout.pack(listOf(s("T", TileSize.Tall), s("W", TileSize.Wide), s("a")), 3)
        assertEquals(Triple("a", 1, 1), p4.first { it.id == "a" }.pos())
    }

    @Test fun noOverlapsAndWidthCapped() {
        val tiles = listOf(s("L", TileSize.Large), s("T", TileSize.Tall), s("W", TileSize.Wide), s("a"), s("L2", TileSize.Large), s("b"), s("T2", TileSize.Tall))
        for (cols in 1..6) {
            val p = HomeLayout.pack(tiles, cols)
            assertEquals(tiles.size, p.size)
            val cells = HashSet<Pair<Int, Int>>()
            p.forEach { pl ->
                assertTrue(pl.col + pl.w <= cols)
                for (x in pl.col until pl.col + pl.w) for (y in pl.row until pl.row + pl.h) assertTrue("overlap at $x,$y ($cols cols)", cells.add(x to y))
            }
        }
    }

    @Test fun defaultsPackWithoutHoles() {
        assertEquals(7, HomeLayout.rows(HomeLayout.pack(HomeLayout.phoneDefault, 3)))
        assertEquals(5, HomeLayout.rows(HomeLayout.pack(HomeLayout.portraitDefault, 4)))
        assertEquals(3, HomeLayout.rows(HomeLayout.pack(HomeLayout.landscapeDefault, 6)))
        listOf(HomeLayout.phoneDefault, HomeLayout.portraitDefault, HomeLayout.landscapeDefault).forEach { d ->
            assertEquals(HomeLayout.allIds.toSet(), d.map { it.id }.toSet())
        }
        val phone = HomeLayout.pack(HomeLayout.phoneDefault, 3).associateBy { it.id }
        assertEquals(Triple("clock", 0, 0), phone.getValue("clock").pos())
        assertEquals(Triple("weather", 2, 0), phone.getValue("weather").pos())
        assertEquals(Triple("house", 2, 1), phone.getValue("house").pos())
        assertEquals(Triple("cameras", 0, 2), phone.getValue("cameras").pos())
    }

    @Test fun mergeAppendsNewTilesAndKeepsUnknownOnes() {
        val saved = listOf(s("b", TileSize.Large), s("gone"), s("a", hidden = true))
        val defaults = listOf(s("a"), s("b"), s("c", TileSize.Wide))
        val full = HomeLayout.merge(saved, defaults)
        assertEquals(listOf("b", "gone", "a", "c"), full.map { it.id })
        assertEquals(TileSize.Wide, full.last().size)
        assertEquals(defaults, HomeLayout.merge(null, defaults))
        // Not hidden and available only; "gone" keeps its spot in the saved list.
        assertEquals(listOf("b", "c"), HomeLayout.visible(full, setOf("a", "b", "c")).map { it.id })
    }

    @Test fun moveForwardBackwardAndAroundAbsentTiles() {
        val full = listOf(s("a"), s("b"), s("off"), s("c"), s("d"))
        assertEquals(listOf("b", "a", "off", "c", "d"), HomeLayout.move(full, "a", "b").map { it.id })
        assertEquals(listOf("a", "b", "off", "d", "c"), HomeLayout.move(full, "d", "c").map { it.id })
        assertEquals(listOf("b", "off", "c", "a", "d"), HomeLayout.move(full, "a", "c").map { it.id })
        assertEquals(listOf("d", "a", "b", "off", "c"), HomeLayout.move(full, "d", "a").map { it.id })
        assertEquals(full, HomeLayout.move(full, "a", "missing"))
        assertEquals(listOf("b", "off", "c", "d", "a"), HomeLayout.moveToEnd(full, "a").map { it.id })
    }

    @Test fun sizeCycleAndCellLookup() {
        assertEquals(TileSize.Wide, TileSize.Small.next())
        assertEquals(TileSize.Small, TileSize.Large.next())
        val p = HomeLayout.pack(listOf(s("L", TileSize.Large), s("a")), 3)
        assertEquals("L", HomeLayout.at(p, 1, 1)?.id)
        assertEquals("a", HomeLayout.at(p, 2, 0)?.id)
        assertNull(HomeLayout.at(p, 2, 1))
    }

    @Test fun encodeDecodeRoundTrip() {
        val full = listOf(s("clock", TileSize.Large), s("x", hidden = true), s("todo", TileSize.Tall))
        assertEquals(full, HomeLayout.decode(HomeLayout.encode(full)))
        assertNull(HomeLayout.decode(""))
        assertNull(HomeLayout.decode(null))
        assertEquals(listOf(s("a")), HomeLayout.decode("a:Small,b:Huge,:Small,a:Wide"))
    }
}
