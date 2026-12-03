package app.sidecarmonitor.ui

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/** A tablet (or a big foldable open): 600dp and wider. The phone layouts are used below that. */
@Composable
fun isWide(): Boolean = LocalConfiguration.current.screenWidthDp >= 600

/** Room for two panes side by side (list + detail). */
@Composable
fun isTwoPane(): Boolean = LocalConfiguration.current.screenWidthDp >= 840

/** On a wide screen, keeps a phone-style page to a readable width, centered; on a phone it does nothing. */
@Composable
fun Readable(maxWidth: Dp = 1000.dp, content: @Composable () -> Unit) {
    if (!isWide()) { content(); return }
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
        Box(Modifier.widthIn(max = maxWidth)) { content() }
    }
}
