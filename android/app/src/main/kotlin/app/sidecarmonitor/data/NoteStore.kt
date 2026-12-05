package app.sidecarmonitor.data

import android.content.Context
import org.json.JSONObject
import java.io.File
import java.time.Instant
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.UUID

/** A folder or a note in the notes tree. */
data class NoteItem(val file: File, val isFolder: Boolean, val isPrivate: Boolean, val children: List<NoteItem> = emptyList()) {
    val name: String get() = if (isFolder) file.name else file.nameWithoutExtension
}

/** An open note: its header fields (id, created, ...) and the Markdown body the editor shows. */
/** [idIsNew]: the file had no id yet (made outside the app); [id] is new and not on disk until saved. */
class NoteFile(var file: File, val id: String, val header: MutableList<Pair<String, String>>, var body: String, var written: Long, val idIsNew: Boolean = false)

/**
 * The phone's working copy of the notes: Markdown files in real folders under the app's files (`notes/`), in the
 * same format as the desk app and the kiosk's master copy, kept in step by [NoteSync]. A short header (id, created)
 * at the top keeps a note's identity through renames and moves. A folder with `.folder.json` `{"private": true}` (or inside one) is private: the assistant won't see
 * it. Deleted items go to `.trash`; pasted images to an `assets` folder next to the note.
 */
class NoteStore(context: Context) {
    val root: File = File(context.filesDir, "notes").apply { mkdirs() }

    fun tree(): NoteItem = readFolder(root, false)

    private fun readFolder(dir: File, parentPrivate: Boolean): NoteItem {
        val private = parentPrivate || ownPrivate(dir)
        val entries = dir.listFiles().orEmpty()
        val folders = entries.filter { it.isDirectory && !skip(it) }.sortedBy { it.name.lowercase() }.map { readFolder(it, private) }
        val notes = entries.filter { it.isFile && it.extension == "md" }.sortedBy { it.name.lowercase() }.map { NoteItem(it, false, private) }
        return NoteItem(dir, true, private, folders + notes)
    }

    private fun skip(dir: File) = dir.name.startsWith(".") || dir.name.equals(ASSETS, ignoreCase = true)

    fun allNotes(folder: NoteItem = tree()): List<NoteItem> = folder.children.flatMap { if (it.isFolder) allNotes(it) else listOf(it) }

    /** Every folder (for Move to), with its path from the top. */
    fun allFolders(folder: NoteItem = tree(), prefix: String = ""): List<Pair<File, String>> =
        folder.children.filter { it.isFolder }.flatMap { listOf(it.file to prefix + it.name) + allFolders(it, prefix + it.name + " › ") }

    // ---- Private folders ----

    fun ownPrivate(dir: File): Boolean = runCatching {
        val f = File(dir, FOLDER_META)
        f.exists() && JSONObject(f.readText()).optBoolean("private")
    }.getOrDefault(false)

    fun isPrivate(dir: File): Boolean {
        var d: File? = dir
        while (d != null && d.path.length >= root.path.length) { if (ownPrivate(d)) return true; d = d.parentFile }
        return false
    }

    fun setPrivate(dir: File, value: Boolean) {
        val f = File(dir, FOLDER_META)
        if (value) f.writeText("{ \"private\": true }\n") else f.delete()
    }

    // ---- Notes ----

    fun read(file: File): NoteFile {
        val text = file.readText()
        val header = mutableListOf<Pair<String, String>>()
        var body = text
        val m = Regex("""\A---\r?\n(.*?)\r?\n---[ \t]*(\r?\n|\z)""", RegexOption.DOT_MATCHES_ALL).find(text)
        if (m != null) {
            m.groupValues[1].split('\n').forEach { line ->
                val i = line.indexOf(':')
                if (i > 0) header += line.substring(0, i).trim() to line.substring(i + 1).trim()
            }
            body = text.substring(m.range.last + 1)
        }
        val id = header.firstOrNull { it.first == "id" }?.second
        val note = NoteFile(file, id ?: newId(), header, body, file.lastModified(), idIsNew = id == null)
        if (id == null) { // made outside the app: give it an identity
            header.add(0, "id" to note.id)
            header.add(1, "created" to Instant.ofEpochMilli(file.lastModified()).toString())
        }
        return note
    }

    fun save(note: NoteFile, body: String) {
        note.body = body
        val text = buildString {
            append("---\n")
            note.header.forEach { (k, v) -> append(k).append(": ").append(v).append('\n') }
            append("---\n").append(body)
        }
        val tmp = File(note.file.path + ".saving")
        tmp.writeText(text)
        if (!tmp.renameTo(note.file)) { note.file.writeText(text); tmp.delete() }
        note.written = note.file.lastModified()
    }

    fun newNote(folder: File, title: String = "Untitled", body: String = ""): File {
        val file = unique(folder, clean(title), ".md")
        val id = newId()
        save(NoteFile(file, id, mutableListOf("id" to id, "created" to Instant.now().toString()), body, 0), body)
        return file
    }

    fun newFolder(parent: File, name: String = "New folder"): File = unique(parent, clean(name), "").apply { mkdirs() }

    fun rename(file: File, name: String, isFolder: Boolean): File {
        val wanted = clean(name)
        if (wanted == (if (isFolder) file.name else file.nameWithoutExtension)) return file
        val target = unique(file.parentFile!!, wanted, if (isFolder) "" else ".md")
        check(file.renameTo(target)) { "Couldn't rename it." }
        return target
    }

    /** Moves a note or folder into another folder. A note brings the pasted images it uses. */
    fun moveTo(file: File, folder: File, isFolder: Boolean): File {
        if (file.parentFile == folder) return file
        check(!(isFolder && (folder.path + "/").startsWith(file.path + "/"))) { "A folder can't go inside itself." }
        val target = unique(folder, if (isFolder) file.name else file.nameWithoutExtension, if (isFolder) "" else ".md")
        if (!isFolder) copyImages(file, file.parentFile!!, folder)
        check(file.renameTo(target)) { "Couldn't move it." }
        return target
    }

    private fun copyImages(note: File, from: File, to: File) {
        Regex("""\]\((assets/[^)\s]+)""").findAll(note.readText()).forEach { m ->
            val src = File(from, m.groupValues[1])
            val dst = File(to, m.groupValues[1])
            if (src.exists() && !dst.exists()) { dst.parentFile?.mkdirs(); src.copyTo(dst) }
        }
    }

    /** Moves a note or folder to `.trash` (kept, not erased). */
    fun delete(file: File, isFolder: Boolean) {
        val trash = File(root, TRASH).apply { mkdirs() }
        if (!isFolder) copyImages(file, file.parentFile!!, trash)
        val stamp = LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HHmmss"))
        check(file.renameTo(File(trash, "$stamp ${file.name}"))) { "Couldn't delete it." }
    }

    /** Saves a pasted image next to the note; returns the relative path for the Markdown. */
    fun saveImage(note: File, name: String, mime: String?, data: ByteArray): String {
        val ext = when (mime) {
            "image/png" -> "png"; "image/jpeg" -> "jpg"; "image/gif" -> "gif"; "image/webp" -> "webp"; "image/svg+xml" -> "svg"
            else -> name.substringAfterLast('.', "png").lowercase()
        }
        val dir = File(note.parentFile, ASSETS).apply { mkdirs() }
        val file = "${LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyyMMdd-HHmmss"))}-${UUID.randomUUID().toString().take(6)}.$ext"
        File(dir, file).writeBytes(data)
        return "$ASSETS/$file"
    }

    fun search(query: String): List<NoteItem> = allNotes().filter {
        it.name.contains(query, ignoreCase = true) || runCatching { it.file.readText() }.getOrDefault("").contains(query, ignoreCase = true)
    }

    /** "Notes › Work › Projects" for a note's folder. */
    fun where(note: File): String {
        val rel = note.parentFile!!.relativeTo(root).path
        return if (rel.isEmpty()) "Notes" else "Notes › " + rel.replace("/", " › ")
    }

    companion object {
        const val TRASH = ".trash"
        const val ASSETS = "assets"
        const val FOLDER_META = ".folder.json"

        /** The same hash the kiosk uses as a note's version (first 16 hex of SHA-256 of the file). */
        fun hash(data: ByteArray): String =
            java.security.MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }.take(16)

        fun newId() = "n_" + UUID.randomUUID().toString().replace("-", "").take(12)

        /** A name that's valid as a file name. */
        fun clean(name: String): String {
            val s = name.trim().map { if (it in "/\\:*?\"<>|" || it.code < 32) '-' else it }.joinToString("").trim('.', ' ')
            return if (s.isEmpty()) "Untitled" else s.take(120)
        }

        private fun unique(dir: File, name: String, ext: String): File {
            var f = File(dir, name + ext)
            var i = 2
            while (f.exists()) f = File(dir, "$name ${i++}$ext")
            return f
        }
    }
}
