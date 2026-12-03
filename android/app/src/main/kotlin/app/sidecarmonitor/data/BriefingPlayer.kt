package app.sidecarmonitor.data

import android.content.Context
import android.net.Uri
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.exoplayer.ExoPlayer
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeout
import java.io.File
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

/**
 * Plays a downloaded briefing or digest (the kiosk's WAV files) with the same calls the screens used on
 * MediaPlayer. Built on ExoPlayer: some tablets' MediaPlayer (the Lenovo's) won't prepare these files and
 * silently does nothing. Use it from the main thread.
 */
class BriefingPlayer private constructor(private val exo: ExoPlayer) {
    private var onDone: (() -> Unit)? = null

    init {
        exo.addListener(object : Player.Listener {
            override fun onPlaybackStateChanged(state: Int) { if (state == Player.STATE_ENDED) { exo.playWhenReady = false; onDone?.invoke() } }
        })
    }

    val duration: Int get() = exo.duration.takeIf { it != C.TIME_UNSET }?.toInt() ?: 0
    val currentPosition: Int get() = exo.currentPosition.toInt()
    val isPlaying: Boolean get() = exo.playWhenReady && exo.playbackState != Player.STATE_ENDED

    fun start() { if (exo.playbackState == Player.STATE_ENDED) exo.seekTo(0); exo.play() }
    fun pause() = exo.pause()
    fun stop() = exo.pause()
    fun seekTo(ms: Int) = exo.seekTo(ms.toLong())
    fun release() = exo.release()
    fun setOnCompletionListener(done: () -> Unit) { onDone = done }

    companion object {
        /** Opens [file] and waits until it's ready to play; throws if it can't be played. */
        suspend fun open(context: Context, file: File): BriefingPlayer {
            val exo = ExoPlayer.Builder(context).build()
            exo.setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_SPEECH).build(), false)
            exo.setMediaItem(MediaItem.fromUri(Uri.fromFile(file)))
            try {
                withTimeout(20_000) {
                    suspendCancellableCoroutine<Unit> { cont ->
                        val l = object : Player.Listener {
                            override fun onPlaybackStateChanged(state: Int) {
                                if (state == Player.STATE_READY && cont.isActive) { exo.removeListener(this); cont.resume(Unit) }
                            }
                            override fun onPlayerError(error: PlaybackException) {
                                if (cont.isActive) { exo.removeListener(this); cont.resumeWithException(error) }
                            }
                        }
                        exo.addListener(l)
                        exo.prepare()
                        cont.invokeOnCancellation { exo.removeListener(l) }
                    }
                }
            } catch (e: Throwable) { exo.release(); throw e }
            return BriefingPlayer(exo)
        }
    }
}
