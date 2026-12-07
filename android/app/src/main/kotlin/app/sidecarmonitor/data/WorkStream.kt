package app.sidecarmonitor.data

import kotlinx.serialization.Serializable

// Workstream (CoWorkStream Personal on the kiosk PC), as served by GET /api/workstream. The kiosk shapes every card
// (Card.ToJson in Services/CoWorkStream.cs): group, verbs and options are decided there so all devices match.

@Serializable
data class WsOption(val id: String = "", val label: String = "", val description: String = "")

@Serializable
data class WsSource(val title: String = "", val url: String = "")

/** One of a card's verbs: the action sent to the kiosk, its label, and whether it needs a confirm step. */
@Serializable
data class WsVerb(val action: String = "", val label: String = "", val confirm: Boolean = false)

/** "Open in SideCar" for a card SideCar published: kind drill (value = the drill-down path), concern / stocks (Stocks
 * Insights), retirement (the Retirement tab, value = a section) or holding (value = the symbol); label = the button text. */
@Serializable
data class WsTarget(val kind: String = "", val value: String = "", val label: String = "")

@Serializable
data class WsCard(
    val id: String = "", val category: String = "", val categoryLabel: String = "", val group: String = "watch",
    val title: String = "", val body: String = "", val level: String = "", val alert: Boolean = false,
    val attribution: String = "", val status: String = "", val created: String = "",
    val options: List<WsOption> = emptyList(), val recommended: String = "", val sources: List<WsSource> = emptyList(),
    val suggestedRecovery: String = "", val target: String = "", val verbs: List<WsVerb> = emptyList(),
    val sidecarTarget: WsTarget? = null,
)

@Serializable
data class WorkStreamInfo(
    val available: Boolean = false, val connected: Boolean = false, val problem: String? = null, val lastRead: String? = null,
    val dashboard: Boolean = false, val items: List<WsCard> = emptyList(),
)

/** The home tile's numbers, from /api/summary. */
@Serializable
data class WorkStreamSummary(
    val waiting: Int = 0, val needsYou: Int = 0, val alert: Boolean = false, val connected: Boolean = false,
    val problem: String? = null, val top: String? = null,
)
