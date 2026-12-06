package app.sidecarmonitor.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.media.ExifInterface
import android.net.Uri
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

/**
 * Pictures you send to SideCar (chat images, shared images). Each one is downscaled on the phone (long side at most
 * [MAX_SIDE] px, JPEG quality 85, EXIF rotation applied) and kept as a file in the app's storage, so it survives the
 * outbox (sent when the kiosk is back in reach) and the chat bubble can show it. Uploaded with POST /api/attachments;
 * the upload's Idempotency-Key comes from the file name, so sending the same file twice gives back the same id.
 */
object Attachments {
    const val MAX_SIDE = 1600
    const val MAX_COUNT = 4
    private const val KEEP_DAYS = 30L
    private val uploaded = ConcurrentHashMap<String, String>() // file path -> kiosk attachment id

    fun dir(context: Context): File = File(context.filesDir, "attachments").apply { mkdirs() }

    /** A file in the cache the camera app can write a photo into (shared through the FileProvider). */
    fun cameraFile(context: Context): File = File(File(context.cacheDir, "camera").apply { mkdirs() }, "photo-${UUID.randomUUID()}.jpg")

    /** Downscales a picture (from the gallery, the camera or another app) into a JPEG in app storage. Null if unreadable. */
    suspend fun prepare(context: Context, uri: Uri): File? = withContext(Dispatchers.IO) {
        runCatching {
            val resolver = context.contentResolver
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            resolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) } ?: return@runCatching null
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return@runCatching null
            var sample = 1
            while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= MAX_SIDE) sample *= 2
            val decoded = resolver.openInputStream(uri)?.use {
                BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample })
            } ?: return@runCatching null
            val orientation = runCatching {
                resolver.openInputStream(uri)?.use { ExifInterface(it).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL) }
            }.getOrNull() ?: ExifInterface.ORIENTATION_NORMAL
            val long = maxOf(decoded.width, decoded.height)
            val scale = if (long > MAX_SIDE) MAX_SIDE.toFloat() / long else 1f
            val m = Matrix()
            if (scale < 1f) m.postScale(scale, scale)
            when (orientation) {
                ExifInterface.ORIENTATION_ROTATE_90 -> m.postRotate(90f)
                ExifInterface.ORIENTATION_ROTATE_180 -> m.postRotate(180f)
                ExifInterface.ORIENTATION_ROTATE_270 -> m.postRotate(270f)
                ExifInterface.ORIENTATION_FLIP_HORIZONTAL -> m.postScale(-1f, 1f)
                ExifInterface.ORIENTATION_FLIP_VERTICAL -> m.postScale(1f, -1f)
                ExifInterface.ORIENTATION_TRANSPOSE -> { m.postRotate(90f); m.postScale(-1f, 1f) }
                ExifInterface.ORIENTATION_TRANSVERSE -> { m.postRotate(270f); m.postScale(-1f, 1f) }
            }
            val out = if (m.isIdentity) decoded else Bitmap.createBitmap(decoded, 0, 0, decoded.width, decoded.height, m, true)
            val file = File(dir(context), "img-${UUID.randomUUID()}.jpg")
            file.outputStream().use { out.compress(Bitmap.CompressFormat.JPEG, 85, it) }
            if (out !== decoded) out.recycle()
            decoded.recycle()
            file
        }.getOrNull()
    }

    /** A small bitmap of a prepared picture for thumbnails (null if the file is gone). */
    fun thumbnail(path: String, size: Int): Bitmap? = runCatching {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(path, bounds)
        if (bounds.outWidth <= 0) return null
        var sample = 1
        while (minOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= size) sample *= 2
        BitmapFactory.decodeFile(path, BitmapFactory.Options().apply { inSampleSize = sample })
    }.getOrNull()

    /** The upload's Idempotency-Key: the same file always gets the same key (and so the same id back from the kiosk). */
    fun keyFor(file: File) = "att-" + file.nameWithoutExtension

    /**
     * Uploads one picture. Returns the attachment id. Throws IOException when the kiosk can't be reached (try again
     * later) and IllegalStateException when the kiosk refused it (e.g. an older kiosk without picture support).
     */
    suspend fun upload(client: SideCarClient, file: File): String {
        uploaded[file.absolutePath]?.let { return it }
        if (!file.exists()) throw IllegalStateException("The picture is no longer on the phone")
        return when (val r = client.uploadAttachment(file, keyFor(file))) {
            is Outbox.Result.Sent -> {
                val id = runCatching {
                    kotlinx.serialization.json.Json.parseToJsonElement(r.body).let { (it as kotlinx.serialization.json.JsonObject)["id"] }
                        ?.let { (it as kotlinx.serialization.json.JsonPrimitive).content }
                }.getOrNull()
                if (id.isNullOrBlank()) throw IllegalStateException("The kiosk didn't return an id for the picture")
                uploaded[file.absolutePath] = id
                id
            }
            is Outbox.Result.Offline -> throw java.io.IOException(r.reason)
            is Outbox.Result.Refused -> throw IllegalStateException(r.reason)
        }
    }

    suspend fun uploadAll(client: SideCarClient, paths: List<String>): List<String> = paths.map { upload(client, File(it)) }

    /** Drops pictures older than a month that nothing in the outbox still needs (chat bubbles then show a blank). */
    fun prune(context: Context) {
        val needed = Outbox.items.value.flatMap { it.images }.toSet()
        val cutoff = System.currentTimeMillis() - KEEP_DAYS * 24 * 3600 * 1000
        dir(context).listFiles().orEmpty().filter { it.lastModified() < cutoff && it.absolutePath !in needed }.forEach { it.delete() }
        File(context.cacheDir, "camera").listFiles().orEmpty().filter { it.lastModified() < System.currentTimeMillis() - 24 * 3600 * 1000 }.forEach { it.delete() }
    }
}
