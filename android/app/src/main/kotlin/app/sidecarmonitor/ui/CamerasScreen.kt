package app.sidecarmonitor.ui

import android.graphics.BitmapFactory
import android.view.TextureView
import androidx.activity.compose.BackHandler
import androidx.annotation.OptIn
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.VideoSize
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.source.DefaultMediaSourceFactory
import app.sidecarmonitor.UiState
import app.sidecarmonitor.data.CameraInfo
import app.sidecarmonitor.data.SideCarClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.time.format.DateTimeFormatter

/** True while live camera video is on screen (the chat button hides so it doesn't cover the picture). */
var watchingCameraLive by mutableStateOf(false)
    private set

/**
 * The Cameras tile: a grid of pictures (small thumbnails from the kiosk's shared cache; wired cameras refresh every
 * 10 s, battery cameras show their last picture and are never woken by this page). Tap a camera for live video.
 */
@Composable
fun CamerasScreen(state: UiState, kiosk: SideCarClient?, onBack: () -> Unit) {
    var open by rememberSaveable { mutableStateOf<Int?>(null) }
    var reload by remember { mutableIntStateOf(0) } // after live view, battery pictures load again
    val cameras = state.status?.cameras.orEmpty()
    val watching = open?.let { i -> cameras.firstOrNull { it.index == i } }
    if (watching != null && kiosk != null) {
        BackHandler { open = null; reload++ }
        CameraLive(watching, kiosk) { open = null; reload++ }
        return
    }
    Column(Modifier.fillMaxSize()) {
        PageHeader("Cameras", onBack)
        if (kiosk == null) { Text("Not paired with the kiosk.", Modifier.padding(16.dp), color = SideCarColors.Muted); return@Column }
        LazyVerticalGrid(
            columns = GridCells.Adaptive(minSize = 320.dp),
            contentPadding = PaddingValues(12.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            items(cameras, key = { it.index }) { cam -> CameraTile(cam, kiosk, reload) { open = cam.index } }
        }
    }
}

@Composable
private fun CameraTile(cam: CameraInfo, kiosk: SideCarClient, reload: Int, onOpen: () -> Unit) {
    var image by remember { mutableStateOf<ImageBitmap?>(null) }
    var caption by remember { mutableStateOf("") }
    var none by remember { mutableStateOf(false) }
    val clock = DateTimeFormatter.ofPattern("h:mm a")
    LaunchedEffect(cam.index, reload) {
        while (true) {
            runCatching { kiosk.cameraPicture(cam.index, thumb = true) }.onSuccess { p ->
                if (p == null) none = true
                else {
                    BitmapFactory.decodeByteArray(p.bytes, 0, p.bytes.size)?.let { image = it.asImageBitmap() }
                    none = false
                    val at = p.at?.atZoneSameInstant(java.time.ZoneId.systemDefault())
                    caption = when {
                        at == null -> ""
                        cam.battery -> "picture from " + (if (at.toLocalDate() == java.time.LocalDate.now()) at.format(clock) else at.format(DateTimeFormatter.ofPattern("MMM d h:mm a")))
                        else -> at.format(DateTimeFormatter.ofPattern("h:mm:ss a"))
                    }
                }
            }
            if (cam.battery) break // never wake a battery camera from the grid
            delay(10_000)
        }
    }
    Column(Modifier.clip(RoundedCornerShape(8.dp)).clickable(onClick = onOpen)) {
        Box(Modifier.fillMaxWidth().aspectRatio(16f / 9f).background(Color.Black), contentAlignment = Alignment.Center) {
            image?.let { Image(it, cam.name, Modifier.fillMaxSize(), contentScale = ContentScale.Fit) }
            if (none) Text("No picture yet\nTap to watch live", color = SideCarColors.Muted, fontSize = 15.sp)
            Box(Modifier.size(52.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.45f)), contentAlignment = Alignment.Center) {
                Icon(Icons.Filled.PlayArrow, "Watch live", tint = Color.White, modifier = Modifier.size(34.dp))
            }
        }
        Row(Modifier.padding(top = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(10.dp).clip(CircleShape).background(if (cam.live) SideCarColors.Ok else SideCarColors.Muted))
            Spacer(Modifier.width(8.dp))
            Text(cam.name, fontSize = 18.sp)
            if (cam.battery) Text("  ·  battery", fontSize = 13.sp, color = SideCarColors.Muted)
            Spacer(Modifier.weight(1f))
            Text(caption, fontSize = 13.sp, color = SideCarColors.Muted)
        }
    }
}

/**
 * Live video from one camera through the kiosk (`/api/cameras/{i}/live`, FLV). The smaller stream by default, HD
 * on request; pinch to zoom, double-tap to reset. Leaving stops the stream (the kiosk also stops a battery camera
 * after 10 minutes).
 */
@OptIn(UnstableApi::class)
@Composable
private fun CameraLive(cam: CameraInfo, kiosk: SideCarClient, onBack: () -> Unit) {
    val context = LocalContext.current
    var hd by rememberSaveable { mutableStateOf(false) }
    var attempt by remember { mutableIntStateOf(0) }
    var status by remember(hd, attempt) { mutableStateOf<String?>(if (cam.battery) "Waking the camera…" else "Connecting…") }
    var failed by remember(hd, attempt) { mutableStateOf(false) }
    var aspect by remember { mutableFloatStateOf(16f / 9f) }
    var scale by remember { mutableFloatStateOf(1f) }
    var offset by remember { mutableStateOf(Offset.Zero) }

    val player = remember(hd, attempt) {
        ExoPlayer.Builder(context)
            .setMediaSourceFactory(DefaultMediaSourceFactory(kiosk.videoDataSource()))
            // Live: start as soon as there's a little video, keep the delay short.
            .setLoadControl(DefaultLoadControl.Builder().setBufferDurationsMs(500, 3000, 250, 500).build())
            .build().apply {
                volume = 0f
                setMediaItem(MediaItem.fromUri(kiosk.cameraLiveUrl(cam.index, hd)))
                playWhenReady = true
                prepare()
            }
    }
    DisposableEffect(player) {
        val listener = object : Player.Listener {
            override fun onRenderedFirstFrame() { status = null }
            override fun onVideoSizeChanged(size: VideoSize) {
                if (size.width > 0 && size.height > 0) aspect = size.width * size.pixelWidthHeightRatio / size.height
            }
            override fun onPlayerError(error: PlaybackException) { status = "The video stopped (${error.errorCodeName})."; failed = true }
            override fun onPlaybackStateChanged(state: Int) {
                if (state == Player.STATE_ENDED) { status = "The video ended (time limit)."; failed = true }
            }
        }
        player.addListener(listener)
        onDispose { player.removeListener(listener); player.release() }
    }
    // Leaving a battery camera: it's awake now, so refresh its picture for the grid.
    DisposableEffect(Unit) {
        watchingCameraLive = true
        onDispose {
            watchingCameraLive = false
            if (cam.battery) CoroutineScope(Dispatchers.IO).launch { runCatching { kiosk.cameraPicture(cam.index, thumb = true, fresh = true) } }
        }
    }

    Column(Modifier.fillMaxSize().background(Color.Black)) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(4.dp)) {
            IconButton(onClick = onBack, Modifier.size(52.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back to cameras", tint = Color.White) }
            Text(cam.name, fontSize = 20.sp, color = Color.White)
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { hd = !hd; scale = 1f; offset = Offset.Zero }) { Text(if (hd) "HD on" else "HD off", fontSize = 16.sp) }
        }
        Box(
            Modifier.weight(1f).fillMaxWidth()
                .pointerInput(Unit) {
                    detectTransformGestures { _, pan, zoom, _ ->
                        scale = (scale * zoom).coerceIn(1f, 5f)
                        offset = if (scale == 1f) Offset.Zero else offset + pan
                    }
                }
                .pointerInput(Unit) { detectTapGestures(onDoubleTap = { scale = 1f; offset = Offset.Zero }) },
            contentAlignment = Alignment.Center,
        ) {
            AndroidView(
                factory = { TextureView(it) },
                update = { player.setVideoTextureView(it) },
                modifier = Modifier.fillMaxWidth().aspectRatio(aspect)
                    .graphicsLayer(scaleX = scale, scaleY = scale, translationX = offset.x, translationY = offset.y),
            )
            status?.let { s ->
                Column(horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier.clip(RoundedCornerShape(10.dp)).background(Color.Black.copy(alpha = 0.6f)).padding(16.dp)) {
                    Text(s, color = Color.White, fontSize = 16.sp)
                    if (failed) TextButton(onClick = { attempt++ }) { Text("Retry", fontSize = 16.sp) }
                }
            }
        }
    }
}
