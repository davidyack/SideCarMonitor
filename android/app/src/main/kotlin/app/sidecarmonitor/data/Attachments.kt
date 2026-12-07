package app.sidecarmonitor.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.graphics.Matrix
import android.media.ExifInterface
import android.net.Uri
import android.util.Log
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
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

    private const val TAG = "SideCarAttach"

    /** Downscales a picture (from the gallery, the camera or another app) into a JPEG in app storage. Null if unreadable. */
    suspend fun prepare(context: Context, uri: Uri): File? = prepareOrError(context, uri).getOrNull()

    /**
     * Like [prepare], but says why it failed. ImageDecoder first (HEIC, AVIF, Ultra HDR, EXIF rotation applied, decoded
     * straight to at most [MAX_SIDE] px); if that can't read it, the picture is copied to a temp file (picker and cloud
     * providers can be slow or one-shot streams) and decoded from there, ImageDecoder then BitmapFactory.
     */
    suspend fun prepareOrError(context: Context, uri: Uri): Result<File> = withContext(Dispatchers.IO) {
        val resolver = context.contentResolver
        val direct = runCatching { decode(ImageDecoder.createSource(resolver, uri)) }
        val bitmap = direct.getOrNull() ?: run {
            Log.w(TAG, "ImageDecoder couldn't read the picture directly; copying it first", direct.exceptionOrNull())
            val tmp = try { copyToTemp(context, uri) } catch (e: Exception) {
                Log.w(TAG, "Couldn't open the picture", e)
                return@withContext Result.failure(IOException("Couldn't open that picture" + (e.message?.let { ": $it" } ?: "")))
            }
            try {
                runCatching { decode(ImageDecoder.createSource(tmp)) }
                    .onFailure { Log.w(TAG, "ImageDecoder couldn't read the copied picture; trying BitmapFactory", it) }
                    .getOrNull()
                    ?: runCatching { decodeWithBitmapFactory(tmp) }.onFailure { Log.w(TAG, "BitmapFactory couldn't read it either", it) }.getOrNull()
            } finally { tmp.delete() }
        } ?: return@withContext Result.failure(IOException("That picture's format can't be read on this phone"))
        try {
            val out = if (bitmap.config == Bitmap.Config.ARGB_8888) bitmap else bitmap.copy(Bitmap.Config.ARGB_8888, false) ?: bitmap
            val file = File(dir(context), "img-${UUID.randomUUID()}.jpg")
            val ok = file.outputStream().use { out.compress(Bitmap.CompressFormat.JPEG, 85, it) }
            if (out !== bitmap) out.recycle()
            if (!ok || file.length() == 0L) { file.delete(); throw IOException("Couldn't save the picture") }
            Result.success(file)
        } catch (e: Exception) {
            Log.w(TAG, "Couldn't save the picture", e)
            Result.failure(e)
        } finally { bitmap.recycle() }
    }

    /** Decodes in software (no hardware bitmaps), already scaled so the long side is at most [MAX_SIDE]. */
    private fun decode(source: ImageDecoder.Source): Bitmap = ImageDecoder.decodeBitmap(source) { decoder, info, _ ->
        decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
        val w = info.size.width; val h = info.size.height
        val long = maxOf(w, h)
        if (long > MAX_SIDE) {
            val scale = MAX_SIDE.toFloat() / long
            decoder.setTargetSize((w * scale).toInt().coerceAtLeast(1), (h * scale).toInt().coerceAtLeast(1))
        }
    }

    private fun copyToTemp(context: Context, uri: Uri): File {
        val tmp = File(File(context.cacheDir, "camera").apply { mkdirs() }, "pick-${UUID.randomUUID()}.tmp")
        val input = context.contentResolver.openInputStream(uri) ?: throw IOException("The app holding the picture didn't hand it over")
        input.use { i -> tmp.outputStream().use { o -> i.copyTo(o) } }
        if (tmp.length() == 0L) { tmp.delete(); throw IOException("The picture came through empty") }
        return tmp
    }

    /** The older path: sampled decode plus EXIF rotation by hand. */
    private fun decodeWithBitmapFactory(file: File): Bitmap? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.path, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return null
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= MAX_SIDE) sample *= 2
        val decoded = BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sample }) ?: return null
        val orientation = runCatching { ExifInterface(file.path).getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL) }
            .getOrDefault(ExifInterface.ORIENTATION_NORMAL)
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
        if (m.isIdentity) return decoded
        val out = Bitmap.createBitmap(decoded, 0, 0, decoded.width, decoded.height, m, true)
        if (out !== decoded) decoded.recycle()
        return out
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

    /**
     * A picture from a saved chat reopened from History: downloaded from the kiosk once (it keeps them 7 days) into app
     * storage, so it shows again later even after the kiosk dropped it. Null when the kiosk no longer has it;
     * throws IOException when the kiosk is out of reach.
     */
    suspend fun saved(context: Context, client: SideCarClient, id: String): String? = withContext(Dispatchers.IO) {
        if (!Regex("^att_[A-Za-z0-9]{6,32}$").matches(id)) return@withContext null
        val file = File(dir(context), "saved-$id.img")
        if (file.length() > 0) return@withContext file.absolutePath.also { file.setLastModified(System.currentTimeMillis()) }
        val bytes = client.savedAttachment(id) ?: return@withContext null
        val tmp = File(file.path + ".tmp")
        tmp.writeBytes(bytes)
        if (!tmp.renameTo(file)) { tmp.delete(); return@withContext null }
        file.absolutePath
    }

    /** Drops pictures older than a month that nothing in the outbox still needs (chat bubbles then show a blank). */
    fun prune(context: Context) {
        val needed = Outbox.items.value.flatMap { it.images }.toSet()
        val cutoff = System.currentTimeMillis() - KEEP_DAYS * 24 * 3600 * 1000
        dir(context).listFiles().orEmpty().filter { it.lastModified() < cutoff && it.absolutePath !in needed }.forEach { it.delete() }
        File(context.cacheDir, "camera").listFiles().orEmpty().filter { it.lastModified() < System.currentTimeMillis() - 24 * 3600 * 1000 }.forEach { it.delete() }
    }
}
