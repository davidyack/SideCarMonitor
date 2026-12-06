package app.sidecarmonitor.ui

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Image
import androidx.compose.material3.Icon
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import app.sidecarmonitor.data.Attachments
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** A square thumbnail of a picture file in app storage (a grey placeholder while loading or if it's gone). */
@Composable
fun ImageThumb(path: String, size: Dp, modifier: Modifier = Modifier) {
    val bitmap by produceState<android.graphics.Bitmap?>(null, path) {
        value = withContext(Dispatchers.IO) { Attachments.thumbnail(path, 256) }
    }
    Box(modifier.size(size).clip(RoundedCornerShape(10.dp)).background(Color(0xFF333333)), contentAlignment = Alignment.Center) {
        val b = bitmap
        if (b != null) Image(b.asImageBitmap(), null, Modifier.size(size), contentScale = ContentScale.Crop)
        else Icon(Icons.Filled.Image, null, tint = Color(0xFF8A8A8A))
    }
}

/** A thumbnail with a remove (x) button in its corner (48 dp touch area). */
@Composable
fun RemovableThumb(path: String, size: Dp, onRemove: () -> Unit) {
    Box(Modifier.size(size + 12.dp)) {
        ImageThumb(path, size, Modifier.align(Alignment.BottomStart))
        Box(Modifier.align(Alignment.TopEnd).size(32.dp).clickable(onClick = onRemove), contentAlignment = Alignment.Center) {
            Box(Modifier.size(24.dp).clip(CircleShape).background(Color(0xE0000000)).padding(3.dp), contentAlignment = Alignment.Center) {
                Icon(Icons.Filled.Close, "Remove picture", tint = Color.White)
            }
        }
    }
}
