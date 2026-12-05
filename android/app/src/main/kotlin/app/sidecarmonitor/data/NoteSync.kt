package app.sidecarmonitor.data

import android.content.Context
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.net.URLEncoder
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.concurrent.TimeUnit

/**
 * Keeps the phone's working copy of the notes ([NoteStore], `files/notes`) in step with the kiosk's master copy
 * (`/api/notes`), the same way as the desk app's NoteSync. A three-way sync, safe to stop and retry anywhere: for
 * each note (by id) and folder (by path) it compares the phone's copy, the kiosk's copy, and both as they were after
 * the last sync (`notes-sync.json`), and sends or fetches only what changed on one side.
 * - Changed here: saved with the version it started from. If it changed on the kiosk too, the kiosk merges both
 *   (paragraphs, then words) and the phone takes the merged text; only the same words changed two ways are kept side
 *   by side in the note, marked ⚠.
 * - Renamed / moved here: done on the kiosk; there: done here; both: the kiosk wins.
 * - Deleted here: deleted on the kiosk unless it changed there (then it comes back); deleted there: deleted here
 *   unless it changed here (then it's sent back).
 * - Folders are made on either side as needed and removed once empty; private flags and pasted images go along.
 * Runs through WorkManager (network required, retried with backoff): a few seconds after any edit, when Notes
 * opens, and every 2 minutes while it's open.
 */
object NoteSync {
    private const val DEVICE = "phone"

    private data class NoteState(val path: String, val version: String, val localHash: String)
    private data class LocalNote(val path: String, val hash: String)
    private data class RemoteNote(val path: String, val version: String)
    private class NoteResult(val state: NoteState?, val touched: Boolean)

    private val running = Mutex()
    @Volatile private var again = false

    private val _status = MutableStateFlow("Not synced yet")
    /** A short line for the Notes screen ("Synced with the kiosk 3:42 PM"). */
    val status: StateFlow<String> = _status

    private val _changes = MutableStateFlow(0)
    /** Bumped when a sync changed local files (the screen redraws and reloads the open note). */
    val changes: StateFlow<Int> = _changes

    private val _moved = MutableStateFlow<Pair<String, String>?>(null)
    /** The last note moved or renamed here by a sync (old path, new path), so an open note follows it. */
    val moved: StateFlow<Pair<String, String>?> = _moved

    private val _message = MutableStateFlow<String?>(null)
    /** Something that needs you (both versions of a part kept in a note). */
    val message: StateFlow<String?> = _message

    /** Syncs after [delaySeconds] (edits keep pushing it back), when there's a network. */
    fun syncSoon(context: Context, delaySeconds: Long = 3) {
        WorkManager.getInstance(context).enqueueUniqueWork("note-sync", ExistingWorkPolicy.REPLACE,
            OneTimeWorkRequestBuilder<NoteSyncWorker>()
                .setInitialDelay(delaySeconds, TimeUnit.SECONDS)
                .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 30, TimeUnit.SECONDS)
                .build())
    }

    /** One sync (another runs right after if one was asked for meanwhile). False = try again later (offline). */
    suspend fun sync(context: Context, client: SideCarClient): Boolean = withContext(Dispatchers.IO) {
        if (!running.tryLock()) { again = true; return@withContext true }
        try {
            val run = Run(context, client)
            do {
                again = false
                if (run.once()) _changes.value++
            } while (again)
            true
        } catch (e: IOException) {
            val last = loadState(context).optString("lastSync").takeIf { it.isNotEmpty() }
            _status.value = "Kiosk out of reach" + (last?.let { " · last synced ${ago(it)}" } ?: "") + " · changes sync when it's back"
            false
        } catch (e: Exception) {
            _status.value = "Sync problem: ${e.message}"
            true
        } finally { running.unlock() }
    }

    fun clearMessage() { _message.value = null }

    /**
     * While the Notes screen is open: waits on the kiosk (`/api/notes/wait`, a long poll answered as soon as anything
     * in its notes changes) and syncs right away, so edits from the desk or another PC show up within a second or two.
     * Runs until the calling coroutine is cancelled.
     */
    suspend fun watch(context: Context) = withContext(Dispatchers.IO) {
        val pairing = PairingStore(context).load() ?: return@withContext
        val client = SideCarClient(pairing)
        var seen = 0L
        var connected = false
        while (true) {
            kotlinx.coroutines.currentCoroutineContext().ensureActive() // left the Notes screen: stop
            try {
                if (!connected) { connected = client.connect(); if (!connected) { kotlinx.coroutines.delay(15_000); continue } }
                // Interruptible, so leaving the screen ends the wait at once.
                val (code, text) = kotlinx.coroutines.runInterruptible { client.live("GET", "/api/notes/wait?since=$seen") }
                val stamp = if (code < 400) runCatching { JSONObject(text).getLong("stamp") }.getOrNull() else null
                if (stamp == null) { kotlinx.coroutines.delay(60_000); continue } // an older kiosk: sync on open only
                if (stamp != seen) {
                    val first = seen == 0L
                    seen = stamp
                    if (!first) sync(context, client)
                }
            } catch (e: IOException) {
                connected = false
                kotlinx.coroutines.delay(15_000)
            }
        }
    }

    private fun ago(iso: String): String = runCatching {
        val at = LocalDateTime.parse(iso)
        at.format(DateTimeFormatter.ofPattern(if (at.toLocalDate() == java.time.LocalDate.now()) "h:mm a" else "MMM d h:mm a"))
    }.getOrDefault(iso)

    private fun stateFile(context: Context) = File(context.filesDir, "notes-sync.json")

    private fun loadState(context: Context): JSONObject =
        runCatching { JSONObject(stateFile(context).readText()) }.getOrDefault(JSONObject())

    /** One sync pass's working data. */
    private class Run(val context: Context, val client: SideCarClient) {
        val store = NoteStore(context)
        val root: File = store.root
        var notesState = mutableMapOf<String, NoteState>()
        var foldersState = mutableMapOf<String, Boolean>()

        init {
            val s = loadState(context)
            s.optJSONObject("notes")?.let { o ->
                o.keys().forEach { id -> o.optJSONObject(id)?.let { notesState[id] = NoteState(it.optString("path"), it.optString("version"), it.optString("localHash")) } }
            }
            s.optJSONObject("folders")?.let { o -> o.keys().forEach { foldersState[it] = o.optBoolean(it) } }
        }

        fun saveState() {
            val notes = JSONObject()
            notesState.forEach { (id, st) -> notes.put(id, JSONObject().put("path", st.path).put("version", st.version).put("localHash", st.localHash)) }
            val folders = JSONObject()
            foldersState.forEach { (p, own) -> folders.put(p, own) }
            val text = JSONObject().put("notes", notes).put("folders", folders).put("lastSync", LocalDateTime.now().toString()).toString()
            val tmp = File(stateFile(context).path + ".saving")
            tmp.writeText(text)
            if (!tmp.renameTo(stateFile(context))) { stateFile(context).writeText(text); tmp.delete() }
        }

        /** Returns true when local files changed. */
        fun once(): Boolean {
            val remote = listRemote() ?: run { _status.value = "The kiosk doesn't keep notes yet (update it)"; return false }
            val (rNotes, rFolders) = remote
            val (lNotes, lFolders) = scanLocal()
            var touched = false

            // 1. Folders new on one side, and private flags.
            for ((path, _) in lFolders.entries.sortedBy { it.key.length })
                if (path !in foldersState && path !in rFolders) { post("/api/notes/folder/new", JSONObject().put("path", path).put("ensure", true)); rFolders[path] = false }
            for ((path, _) in rFolders.entries.sortedBy { it.key.length })
                if (path !in foldersState && path !in lFolders) { full(path).mkdirs(); lFolders[path] = false; touched = true }
            for (path in lFolders.keys.intersect(rFolders.keys)) {
                val l = lFolders[path]!!; val r = rFolders[path]!!
                if (l == r) continue
                val was = foldersState[path]
                if ((was != null && l != was && r == was) || (was == null && l)) { // changed here (first sync: private wins)
                    post("/api/notes/folder/private", JSONObject().put("path", path).put("private", l)); rFolders[path] = l
                } else { store.setPrivate(full(path), r); lFolders[path] = r; touched = true }
            }

            // 2. Notes.
            val next = mutableMapOf<String, NoteState>()
            for (id in lNotes.keys + rNotes.keys + notesState.keys) {
                if (id in next) continue
                val res = syncNote(id, lNotes[id], rNotes[id], notesState[id])
                if (res.touched) touched = true
                res.state?.let { next[id] = it }
            }
            notesState = next

            // 3. Folders removed on one side, once empty.
            val after = listRemote()?.second ?: rFolders
            val localNow = scanLocal().second
            for (path in foldersState.keys.sortedByDescending { it.length }) {
                val hereL = path in localNow; val hereR = path in after
                if (!hereL && hereR) {
                    val r = post("/api/notes/folder/delete", JSONObject().put("path", path).put("onlyIfEmpty", true))
                    if (r?.optBoolean("deleted") == true) after.remove(path)
                } else if (hereL && !hereR) {
                    val dir = full(path)
                    if (dir.walkTopDown().none { it.isFile && it.extension == "md" }) {
                        runCatching { store.delete(dir, true); localNow.remove(path); touched = true }
                    }
                }
            }
            foldersState = localNow.filterKeys { it in after }.toMutableMap()
            saveState()
            _status.value = "Synced with the kiosk ${LocalDateTime.now().format(DateTimeFormatter.ofPattern("h:mm a"))}"
            return touched
        }

        fun syncNote(id: String, l: LocalNote?, r: RemoteNote?, was: NoteState?): NoteResult {
            if (l != null && r == null) {
                if (was != null && l.hash == was.localHash) { store.delete(full(l.path), false); return NoteResult(null, true) } // deleted there
                return createRemote(id, l) // new here (or changed here after it was deleted there)
            }
            if (r != null && l == null) {
                if (was != null && r.version == was.version) { post("/api/notes/$id/delete", JSONObject()); return NoteResult(null, false) } // deleted here
                return pull(id, r.path, null)
            }
            if (l == null || r == null) return NoteResult(null, false)

            var lp = l.path; val lh = l.hash
            var rp = r.path; var rv = r.version
            var touched = false

            // Where it lives.
            val movedHere = was != null && !same(lp, was.path)
            val movedThere = if (was == null) !same(lp, rp) else !same(rp, was.path)
            if (!same(lp, rp)) {
                if (movedHere && !movedThere) {
                    moveRemote(id, rp, lp)?.let { n -> rp = n.optString("path", rp); rv = n.optString("version", rv) }
                }
                if (!same(lp, rp)) { lp = moveLocal(lp, rp); touched = true }
            }

            // What it says. No record of an earlier sync and the files differ: maybe only the header differs.
            if (was == null && lh != rv) {
                val (code, text) = client.live("GET", "/api/notes/$id")
                if (code < 400 && runCatching { JSONObject(text).optString("body") }.getOrNull() == store.read(full(lp)).body)
                    return NoteResult(NoteState(lp, rv, lh), touched)
            }
            val changedHere = if (was == null) lh != rv else lh != was.localHash
            val changedThere = if (was == null) lh != rv else rv != was.version
            if (changedHere) {
                val body = store.read(full(lp)).body
                uploadImages(id, lp, body)
                val res = post("/api/notes/$id/save", JSONObject().put("body", body).put("baseVersion", was?.version ?: "unknown").put("device", DEVICE))
                if (res?.optBoolean("merged") == true) {
                    val parts = res.optInt("conflicts")
                    if (parts > 0) _message.value = "\"${File(lp).nameWithoutExtension}\" was also changed elsewhere. Everything was merged, but " +
                        (if (parts == 1) "one part was" else "$parts parts were") + " changed both ways: both versions are in the note, marked ⚠, for you to keep one."
                    return pull(id, res.optJSONObject("note")?.optString("path") ?: rp, lp, lh, was)
                }
                if (res?.optBoolean("conflict") == true) {
                    val copy = res.optJSONObject("conflictCopy")
                    if (copy != null) {
                        _message.value = "A note was also changed elsewhere, so your edit was kept as \"${copy.optString("title")}\"."
                        pull(copy.optString("id"), copy.optString("path"), null)
                    }
                    return pull(id, rp, lp, lh, was)
                }
                val v = res?.optJSONObject("note")?.optString("version")
                return if (v != null) NoteResult(NoteState(lp, v, hashOf(lp)), touched) else NoteResult(was, touched)
            }
            if (changedThere) return pull(id, rp, lp, lh, was)
            return NoteResult(NoteState(lp, rv, lh), touched)
        }

        fun createRemote(id: String, l: LocalNote): NoteResult {
            val note = store.read(full(l.path))
            val folder = folderOf(l.path)
            if (folder.isNotEmpty()) post("/api/notes/folder/new", JSONObject().put("path", folder).put("ensure", true))
            val res = post("/api/notes", JSONObject().put("id", id).put("folder", folder).put("title", File(l.path).nameWithoutExtension)
                .put("body", note.body).put("created", note.header.firstOrNull { it.first == "created" }?.second ?: JSONObject.NULL))
            val path = res?.optJSONObject("note")?.optString("path") ?: l.path
            val version = res?.optJSONObject("note")?.optString("version") ?: ""
            uploadImages(id, l.path, note.body)
            // A resend finds the note already there: make sure it has this text (the kiosk skips a save it already has).
            val saved = post("/api/notes/$id/save", JSONObject().put("body", note.body).put("baseVersion", version).put("device", DEVICE))
            if (saved?.optBoolean("conflict") == true || saved?.optBoolean("merged") == true) return pull(id, path, l.path, l.hash)
            var lp = l.path; var touched = false
            if (!same(lp, path)) { lp = moveLocal(lp, path); touched = true }
            return NoteResult(NoteState(lp, saved?.optJSONObject("note")?.optString("version") ?: version, hashOf(lp)), touched)
        }

        /** Takes the kiosk's copy into [remotePath]. Skipped (retried next round) if the note was edited since the scan. */
        fun pull(id: String, remotePath: String, localPath: String?, expectHash: String? = null, keep: NoteState? = null): NoteResult {
            val (code, text) = client.live("GET", "/api/notes/$id")
            if (code == 404) return NoteResult(null, false)
            if (code >= 400) throw IllegalStateException("couldn't read a note (HTTP $code)")
            if (localPath != null && expectHash != null && full(localPath).exists() && hashOf(localPath) != expectHash) { again = true; return NoteResult(keep, false) }
            val o = JSONObject(text)
            val n = o.getJSONObject("note")
            val version = n.optString("version")
            val path = n.optString("path", remotePath)
            val body = o.optString("body")
            val header = mutableListOf<Pair<String, String>>()
            o.optJSONObject("header")?.let { h -> h.keys().forEach { k -> header += k to h.optString(k) } }
            if (header.none { it.first == "id" }) header.add(0, "id" to id)

            var target = localPath
            if (target != null && !same(target, path)) target = moveLocal(target, path)
            var file = full(target ?: path)
            if (target == null && file.exists()) file = full(uniqueRel(path))
            file.parentFile?.mkdirs()
            store.save(NoteFile(file, id, header, body, 0), body)
            downloadImages(rel(file), body)
            return NoteResult(NoteState(rel(file), version, hashOf(rel(file))), true)
        }

        fun moveRemote(id: String, remotePath: String, localPath: String): JSONObject? {
            var note: JSONObject? = null
            val folder = folderOf(localPath)
            if (!folderOf(remotePath).equals(folder, ignoreCase = true)) {
                if (folder.isNotEmpty()) post("/api/notes/folder/new", JSONObject().put("path", folder).put("ensure", true))
                note = post("/api/notes/$id/move", JSONObject().put("folder", folder))?.optJSONObject("note")
            }
            val title = File(localPath).nameWithoutExtension
            if (File(note?.optString("path") ?: remotePath).nameWithoutExtension != title)
                note = post("/api/notes/$id/rename", JSONObject().put("title", title))?.optJSONObject("note") ?: note
            return note
        }

        // ---- Images ----

        fun imageLinks(body: String) = Regex("""\]\((assets/[^)\s]+)""").findAll(body).map { java.net.URLDecoder.decode(it.groupValues[1], "UTF-8") }.distinct().toList()

        fun uploadImages(id: String, notePath: String, body: String) {
            for (link in imageLinks(body)) {
                val f = File(full(notePath).parentFile, link)
                if (!f.exists()) continue
                val mime = when (f.extension.lowercase()) { "jpg", "jpeg" -> "image/jpeg"; "gif" -> "image/gif"; "webp" -> "image/webp"; "svg" -> "image/svg+xml"; else -> "image/png" }
                client.live("POST", "/api/notes/$id/image?name=${URLEncoder.encode(f.name, "UTF-8").replace("+", "%20")}", f.readBytes().toRequestBody(mime.toMediaType()))
            }
        }

        fun downloadImages(notePath: String, body: String) {
            val folder = folderOf(notePath)
            for (link in imageLinks(body)) {
                val f = File(full(notePath).parentFile, link)
                if (f.exists()) continue
                val bytes = client.liveBytes("/api/notes/file?path=${URLEncoder.encode(if (folder.isEmpty()) link else "$folder/$link", "UTF-8").replace("+", "%20")}") ?: continue
                f.parentFile?.mkdirs()
                f.writeBytes(bytes)
            }
        }

        // ---- Kiosk calls ----

        fun listRemote(): Pair<MutableMap<String, RemoteNote>, MutableMap<String, Boolean>>? {
            val (code, text) = client.live("GET", "/api/notes")
            if (code >= 400 && code != 404) throw IllegalStateException("the kiosk returned HTTP $code")
            val o = runCatching { JSONObject(text) }.getOrNull()
            if (code == 404 || o?.optBoolean("available") != true) return null
            val notes = mutableMapOf<String, RemoteNote>()
            val arr = o.optJSONArray("notes") ?: JSONArray()
            for (i in 0 until arr.length()) arr.getJSONObject(i).let { notes[it.getString("id")] = RemoteNote(it.optString("path"), it.optString("version")) }
            val folders = mutableMapOf<String, Boolean>()
            val fa = o.optJSONArray("folders") ?: JSONArray()
            for (i in 0 until fa.length()) fa.getJSONObject(i).let { folders[it.getString("path")] = it.optBoolean("own") }
            return notes to folders
        }

        fun post(path: String, body: JSONObject): JSONObject? {
            val (code, text) = client.live("POST", path, body.toString().toRequestBody("application/json".toMediaType()))
            if (code == 404) return null
            val o = runCatching { JSONObject(text) }.getOrNull()
            if (code >= 400) throw IllegalStateException(o?.optString("error")?.takeIf { it.isNotEmpty() } ?: "the kiosk returned HTTP $code")
            return o
        }

        // ---- Local files ----

        /** Local notes (id → path, hash) and folders (path → own private flag). Gives ids to files without one; a
         *  copied note (same id twice) keeps it where the last sync saw it, and the copy gets a new one. */
        fun scanLocal(): Pair<MutableMap<String, LocalNote>, MutableMap<String, Boolean>> {
            val notes = mutableMapOf<String, LocalNote>()
            val folders = mutableMapOf<String, Boolean>()
            fun walk(dir: File) {
                if (dir != root) folders[rel(dir)] = store.ownPrivate(dir)
                dir.listFiles().orEmpty().filter { it.isFile && it.extension == "md" }.forEach { f ->
                    runCatching {
                        val r = rel(f)
                        val note = store.read(f)
                        if (note.idIsNew) store.save(note, note.body)
                        val other = notes[note.id]
                        if (other != null) {
                            val thisKeeps = notesState[note.id]?.let { same(it.path, r) } == true
                            val loser = if (thisKeeps) other.path else r
                            notes[giveNewId(loser)] = LocalNote(loser, hashOf(loser))
                            if (!thisKeeps) return@runCatching
                        }
                        notes[note.id] = LocalNote(r, hashOf(r))
                    }
                }
                dir.listFiles().orEmpty().filter { it.isDirectory && !it.name.startsWith(".") && !it.name.equals(NoteStore.ASSETS, true) }.forEach { walk(it) }
            }
            walk(root)
            return notes to folders
        }

        fun giveNewId(r: String): String {
            val n = store.read(full(r))
            val fresh = NoteStore.newId()
            val i = n.header.indexOfFirst { it.first == "id" }
            if (i >= 0) n.header[i] = "id" to fresh else n.header.add(0, "id" to fresh)
            store.save(NoteFile(n.file, fresh, n.header, n.body, 0), n.body)
            return fresh
        }

        fun moveLocal(from: String, to: String): String {
            val src = full(from)
            if (!src.exists()) return from
            val targetRel = if (full(to).exists()) uniqueRel(to) else to
            val dst = full(targetRel)
            dst.parentFile?.mkdirs()
            for (link in imageLinks(src.readText())) { // bring the pasted images it uses
                val a = File(src.parentFile, link); val b = File(dst.parentFile, link)
                if (a.exists() && !b.exists()) { b.parentFile?.mkdirs(); a.copyTo(b) }
            }
            if (!src.renameTo(dst)) { src.copyTo(dst); src.delete() }
            _moved.value = src.path to dst.path
            return targetRel
        }

        fun uniqueRel(r: String): String {
            val folder = folderOf(r); val name = File(r).nameWithoutExtension
            var i = 2
            while (true) { val c = (if (folder.isEmpty()) "" else "$folder/") + "$name ${i++}.md"; if (!full(c).exists()) return c }
        }

        fun hashOf(r: String) = NoteStore.hash(full(r).readBytes())
        fun full(r: String) = if (r.isEmpty()) root else File(root, r)
        fun rel(f: File): String = f.relativeTo(root).invariantSeparatorsPath
        fun folderOf(r: String) = if (r.contains('/')) r.substringBeforeLast('/') else ""
        fun same(a: String, b: String) = a.equals(b, ignoreCase = true)
    }
}

class NoteSyncWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): androidx.work.ListenableWorker.Result {
        val pairing = PairingStore(applicationContext).load() ?: return androidx.work.ListenableWorker.Result.success()
        val client = SideCarClient(pairing)
        if (!client.connect()) return androidx.work.ListenableWorker.Result.retry()
        return if (NoteSync.sync(applicationContext, client)) androidx.work.ListenableWorker.Result.success() else androidx.work.ListenableWorker.Result.retry()
    }
}
