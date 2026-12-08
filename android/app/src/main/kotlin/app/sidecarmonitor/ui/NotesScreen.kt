package app.sidecarmonitor.ui

import android.annotation.SuppressLint
import android.content.Intent
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.util.Base64
import android.webkit.JavascriptInterface
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.MenuOpen
import androidx.compose.material.icons.automirrored.filled.NoteAdd
import androidx.compose.material.icons.filled.CreateNewFolder
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Folder
import androidx.compose.material.icons.filled.FolderOpen
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TextField
import androidx.compose.material3.TextFieldDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.SnapshotStateList
import androidx.compose.runtime.toMutableStateList
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import app.sidecarmonitor.data.NoteFile
import app.sidecarmonitor.data.NoteItem
import app.sidecarmonitor.data.NoteStore
import app.sidecarmonitor.data.NoteSync
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File

/**
 * The Notes tile: folders and notes, and the open note in the Notion-style editor (`assets/notes-editor.html`,
 * the same one the desk app uses) in a WebView. Tablet: the tree beside the editor, foldable away with ‹ / ›.
 * Phone: the tree, then the note full screen. Notes are a local working copy of Markdown files ([NoteStore]) that
 * [NoteSync] keeps in step with the kiosk's master copy; edits save as you type and sync a few seconds later.
 */
@Composable
fun NotesScreen(focus: app.sidecarmonitor.data.NoteFocus? = null, onFocused: () -> Unit = {}, onBack: () -> Unit) {
    val context = LocalContext.current
    val store = remember { NoteStore(context) }
    var version by remember { mutableIntStateOf(0) } // bumped after every change, to redraw the tree
    // Notes reopens where you left off: the last open note (found by path, else by id), else the last folder opened.
    val prefs = remember { context.getSharedPreferences("notes", android.content.Context.MODE_PRIVATE) }
    // Starts with nothing open: finding the last note reads files (and may scan every note), so it's resolved off the
    // main thread below. `restored` stays true across rotation, so a rotated screen keeps what it had.
    val expanded = rememberSaveable(saver = listSaver()) { mutableListOf<String>().toMutableStateList() }
    var openPath by rememberSaveable { mutableStateOf<String?>(null) }
    var restored by rememberSaveable { mutableStateOf(false) }
    var showTree by rememberSaveable { mutableStateOf(true) }
    var message by remember { mutableStateOf<String?>(null) }
    // Saved only once restored, so the empty start can't wipe where you left off.
    LaunchedEffect(openPath, restored) { if (restored) withContext(Dispatchers.IO) { rememberOpen(store, prefs, openPath) } }
    LaunchedEffect(Unit) {
        if (!restored) {
            val (folders, note) = withContext(Dispatchers.IO) {
                val note = runCatching { lastNote(store, prefs) }.getOrNull()
                runCatching { lastFolders(store, prefs, note) }.getOrDefault(emptyList()) to note?.path
            }
            folders.forEach { if (it !in expanded) expanded.add(it) }
            if (openPath == null) openPath = note
            restored = true
        }
        // A folder you open becomes "the last folder"; the open folders are kept too, so the tree looks the same next time.
        var before = expanded.toList()
        androidx.compose.runtime.snapshotFlow { expanded.toList() }.collect { now ->
            val added = now.lastOrNull { it !in before }
            before = now
            val edit = prefs.edit().putStringSet("expanded", now.mapNotNull { relativeTo(store, File(it)) }.toSet())
            if (added != null) relativeTo(store, File(added))?.let { edit.putString("lastFolder", it) }
            edit.apply()
        }
    }
    val twoPane = isTwoPane()
    val refresh: () -> Unit = { version++; NoteSync.syncSoon(context) }
    val syncStatus by NoteSync.status.collectAsState()
    val syncChanges by NoteSync.changes.collectAsState()
    val syncMoved by NoteSync.moved.collectAsState()
    val syncMessage by NoteSync.message.collectAsState()
    // Sync when Notes opens, then whenever the kiosk says something changed, while it's open.
    LaunchedEffect(Unit) { NoteSync.syncSoon(context, 0); NoteSync.watch(context) }
    LaunchedEffect(syncChanges) { if (syncChanges > 0) version++ }
    LaunchedEffect(syncMoved) {
        val (from, to) = syncMoved ?: return@LaunchedEffect
        if (openPath == from) openPath = to
    }
    LaunchedEffect(syncMessage) { syncMessage?.let { message = it; NoteSync.clearMessage() } }
    // Open a given note (a "Brief ready" notification or a brief's Open note): once restored, wait for a sync to bring it
    // in (up to ~20 s), found by path, else by id; if it still isn't here, its folder opens instead.
    LaunchedEffect(focus, restored) {
        val f = focus ?: return@LaunchedEffect
        if (!restored) return@LaunchedEffect
        var found: File? = null
        for (i in 0 until 10) {
            found = withContext(Dispatchers.IO) { runCatching { findNote(store, f) }.getOrNull() }
            if (found != null) break
            if (i == 0) NoteSync.syncSoon(context, 0)
            kotlinx.coroutines.delay(2_000)
        }
        val note = found
        if (note != null) {
            var d = note.parentFile
            while (d != null && d.path.length > store.root.path.length) { if (d.path !in expanded) expanded.add(d.path); d = d.parentFile }
            openPath = note.path
            showTree = true
        } else {
            val folder = f.path?.substringBeforeLast('/', "")?.takeIf { it.isNotEmpty() }?.let { File(store.root, it) }
            if (folder != null && folder.isDirectory && folder.path !in expanded) expanded.add(folder.path)
            openPath = null
            message = "That note hasn't reached this phone yet; it will show here once Notes syncs."
        }
        onFocused()
    }
    fun attempt(act: () -> Unit) = runCatching(act).onFailure { message = "Notes: ${it.message}" }.isSuccess

    val tree: @Composable (Modifier) -> Unit = { m ->
        NotesTree(store, version, expanded, openPath, m,
            onOpen = { openPath = it.path },
            onChanged = refresh,
            onMoved = { from, to -> if (openPath == from.path) openPath = to.path else openPath?.let { if (it.startsWith(from.path + "/")) openPath = to.path + it.removePrefix(from.path) } },
            onDeleted = { f -> openPath?.let { if (it == f.path || it.startsWith(f.path + "/")) openPath = null } },
            onHide = if (twoPane) ({ showTree = false }) else null,
            attempt = ::attempt, syncStatus = syncStatus)
    }
    val editor: @Composable (Modifier) -> Unit = { m ->
        val path = openPath
        if (path == null) Text(if (restored) "Pick a note, or make a new one." else "", m.padding(32.dp), color = SideCarColors.Muted, fontSize = 16.sp)
        else NoteEditor(store, File(path), m, syncChanges,
            showTreeButton = twoPane && !showTree, onShowTree = { showTree = true },
            onBack = if (twoPane) null else ({ openPath = null }),
            onRenamed = { openPath = it.path; refresh() },
            onOpenNote = { openPath = it.path },
            onMessage = { message = it })
    }

    BackHandler(enabled = !twoPane && openPath != null) { openPath = null }
    Column(Modifier.fillMaxSize()) {
        if (twoPane || openPath == null) PageHeader("Notes", onBack)
        message?.let { Text(it, Modifier.fillMaxWidth().background(SideCarColors.Panel).padding(12.dp), color = SideCarColors.Amber, fontSize = 14.sp) }
        if (twoPane) Row(Modifier.fillMaxSize()) {
            if (showTree) tree(Modifier.width(340.dp).fillMaxHeight().background(SideCarColors.Panel))
            editor(Modifier.weight(1f).fillMaxHeight())
        } else if (openPath == null) tree(Modifier.fillMaxSize())
        else editor(Modifier.fillMaxSize())
    }
}

/** A path inside the notes folder ("Work/Plans.md"), or null outside it. */
private fun relativeTo(store: NoteStore, f: File): String? {
    val root = store.root.canonicalPath
    val p = runCatching { f.canonicalPath }.getOrNull() ?: return null
    return if (p.startsWith(root + File.separator)) p.substring(root.length + 1) else null
}

/** A note asked for by path (relative to the notes folder; never outside it), else by its id. */
private fun findNote(store: NoteStore, f: app.sidecarmonitor.data.NoteFocus): File? {
    val rel = f.path?.takeIf { it.isNotBlank() && !it.contains("..") && it.endsWith(".md") }
    if (rel != null) {
        val byPath = File(store.root, rel)
        if (byPath.isFile && (f.id == null || runCatching { store.read(byPath).id }.getOrNull() == f.id)) return byPath
    }
    val id = f.id ?: return null
    return store.allNotes().map { it.file }.firstOrNull { file -> runCatching { store.read(file).id }.getOrNull() == id }
}

/** The note that was open last time: by its saved path, else found again by its id (moved or renamed elsewhere). */
private fun lastNote(store: NoteStore, prefs: android.content.SharedPreferences): File? {
    val path = prefs.getString("lastNotePath", null) ?: return null
    val id = prefs.getString("lastNote", null)
    val byPath = File(store.root, path)
    if (byPath.isFile && (id == null || runCatching { store.read(byPath).id }.getOrNull() == id)) return byPath
    if (id == null) return null
    return runCatching { store.allNotes().map { it.file }.firstOrNull { f -> runCatching { store.read(f).id }.getOrNull() == id } }.getOrNull()
}

/** The folders to show open: the ones open last time, plus the last folder (or the last note's folder) and its parents. */
private fun lastFolders(store: NoteStore, prefs: android.content.SharedPreferences, lastNote: File?): List<String> {
    val out = prefs.getStringSet("expanded", emptySet()).orEmpty().map { File(store.root, it) }.filter { it.isDirectory }.map { it.path }.toMutableList()
    val focus = lastNote?.parentFile ?: prefs.getString("lastFolder", null)?.let { File(store.root, it) }
    var d = focus
    while (d != null && d.isDirectory && d.path.length > store.root.path.length) { if (d.path !in out) out.add(d.path); d = d.parentFile }
    return out
}

/** Saves the open note (its id and path) and its folder; no note open keeps the folder as where to come back to. */
private fun rememberOpen(store: NoteStore, prefs: android.content.SharedPreferences, openPath: String?) {
    val edit = prefs.edit()
    if (openPath == null) edit.remove("lastNote").remove("lastNotePath")
    else {
        val f = File(openPath)
        val rel = relativeTo(store, f)
        if (rel == null) edit.remove("lastNote").remove("lastNotePath")
        else {
            val id = runCatching { store.read(f) }.getOrNull()?.takeIf { !it.idIsNew }?.id
            edit.putString("lastNotePath", rel)
            if (id != null) edit.putString("lastNote", id) else edit.remove("lastNote")
            f.parentFile?.let { relativeTo(store, it) }.let { if (it != null) edit.putString("lastFolder", it) else edit.remove("lastFolder") }
        }
    }
    edit.apply()
}

private fun listSaver() = androidx.compose.runtime.saveable.listSaver<SnapshotStateList<String>, String>(
    save = { it.toList() }, restore = { it.toMutableStateList() })

// ---- Tree ----

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun NotesTree(
    store: NoteStore, version: Int, expanded: SnapshotStateList<String>, openPath: String?, modifier: Modifier,
    onOpen: (File) -> Unit, onChanged: () -> Unit, onMoved: (File, File) -> Unit, onDeleted: (File) -> Unit,
    onHide: (() -> Unit)?, attempt: (() -> Unit) -> Boolean, syncStatus: String,
) {
    var query by rememberSaveable { mutableStateOf("") }
    var menuFor by remember { mutableStateOf<NoteItem?>(null) }
    var renaming by remember { mutableStateOf<NoteItem?>(null) }
    var moving by remember { mutableStateOf<NoteItem?>(null) }
    var deleting by remember { mutableStateOf<NoteItem?>(null) }
    // Rows to show: the tree flattened (open folders' contents indented under them), or search results.
    val rows = remember(version, query, expanded.toList()) {
        if (query.isNotBlank()) store.search(query.trim()).map { it to 0 }
        else buildList {
            fun add(item: NoteItem, depth: Int) {
                add(item to depth)
                if (item.isFolder && item.file.path in expanded) item.children.forEach { add(it, depth + 1) }
            }
            store.tree().children.forEach { add(it, 0) }
        }
    }
    // New notes and folders go in the folder of the open note, or the top.
    val target = openPath?.let { File(it).parentFile } ?: store.root
    fun reveal(f: File) { var d = f.parentFile; while (d != null && d.path.length > store.root.path.length) { if (d.path !in expanded) expanded.add(d.path); d = d.parentFile } }

    Column(modifier.padding(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            IconButton(onClick = { var f: File? = null; if (attempt { f = store.newNote(target) }) { reveal(f!!); onChanged(); onOpen(f!!) } }, Modifier.size(52.dp)) {
                Icon(Icons.AutoMirrored.Filled.NoteAdd, "New note") }
            IconButton(onClick = { var f: File? = null; if (attempt { f = store.newFolder(target) }) { reveal(f!!); onChanged(); renaming = NoteItem(f!!, true, false) } }, Modifier.size(52.dp)) {
                Icon(Icons.Filled.CreateNewFolder, "New folder") }
            OutlinedTextField(query, { query = it }, Modifier.weight(1f).padding(horizontal = 4.dp), placeholder = { Text("Search") }, singleLine = true)
            if (onHide != null) IconButton(onClick = onHide, Modifier.size(52.dp)) { Icon(Icons.AutoMirrored.Filled.MenuOpen, "Hide the folders") }
        }
        if (rows.isEmpty()) Text(if (query.isBlank()) "No notes yet. Tap the note button to make one." else "Nothing matches.",
            Modifier.padding(16.dp), color = SideCarColors.Muted)
        LazyColumn(Modifier.weight(1f).fillMaxWidth()) {
            items(rows, key = { it.first.file.path }) { (item, depth) ->
                val open = item.file.path == openPath
                Box {
                    Row(
                        Modifier.fillMaxWidth().heightIn(min = 52.dp)
                            .background(if (open) SideCarColors.Cobalt.copy(alpha = 0.35f) else Color.Transparent)
                            .combinedClickable(
                                onClick = {
                                    if (!item.isFolder) onOpen(item.file)
                                    else if (item.file.path in expanded) expanded.remove(item.file.path) else expanded.add(item.file.path)
                                },
                                onLongClick = { menuFor = item })
                            .padding(start = (8 + depth * 20).dp, end = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Icon(
                            when {
                                !item.isFolder -> Icons.Filled.Description
                                item.isPrivate -> Icons.Filled.Lock
                                item.file.path in expanded -> Icons.Filled.FolderOpen
                                else -> Icons.Filled.Folder
                            }, null, Modifier.size(22.dp), tint = if (item.isFolder) SideCarColors.Amber else SideCarColors.Muted)
                        Spacer(Modifier.width(10.dp))
                        Text(item.name, fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    DropdownMenu(expanded = menuFor == item, onDismissRequest = { menuFor = null }) {
                        val folder = if (item.isFolder) item.file else item.file.parentFile!!
                        @Composable fun pick(text: String, act: () -> Unit) = DropdownMenuItem(text = { Text(text) }, onClick = { menuFor = null; act() })
                        pick("New note here") { var f: File? = null; if (attempt { f = store.newNote(folder) }) { reveal(f!!); onChanged(); onOpen(f!!) } }
                        pick("New folder here") { var f: File? = null; if (attempt { f = store.newFolder(folder) }) { reveal(f!!); onChanged(); renaming = NoteItem(f!!, true, false) } }
                        pick("Rename") { renaming = item }
                        pick("Move to…") { moving = item }
                        if (item.isFolder) {
                            if (store.ownPrivate(item.file)) pick("Not private") { store.setPrivate(item.file, false); onChanged() }
                            else if (!item.isPrivate) pick("Mark private (the assistant won't see it)") { store.setPrivate(item.file, true); onChanged() }
                        }
                        pick("Delete") { deleting = item }
                    }
                }
            }
        }
        Text(syncStatus, Modifier.padding(8.dp), color = SideCarColors.Muted, fontSize = 12.sp)
    }

    renaming?.let { item ->
        var name by remember(item) { mutableStateOf(item.name) }
        AlertDialog(onDismissRequest = { renaming = null }, title = { Text(if (item.isFolder) "Rename folder" else "Rename note") },
            text = { OutlinedTextField(name, { name = it }, singleLine = true) },
            confirmButton = { TextButton(onClick = {
                renaming = null
                var f: File? = null
                if (attempt { f = store.rename(item.file, name, item.isFolder) }) {
                    if (item.isFolder && expanded.remove(item.file.path)) expanded.add(f!!.path)
                    onMoved(item.file, f!!); onChanged()
                }
            }) { Text("Rename") } },
            dismissButton = { TextButton(onClick = { renaming = null }) { Text("Cancel") } })
    }
    moving?.let { item ->
        val folders = remember(item) { listOf(store.root to "Notes (top)") + store.allFolders().filter { (f, _) -> !(item.isFolder && (f.path + "/").startsWith(item.file.path + "/")) } }
        AlertDialog(onDismissRequest = { moving = null }, title = { Text("Move \"${item.name}\" to") },
            text = {
                LazyColumn(Modifier.heightIn(max = 420.dp)) {
                    items(folders) { (f, label) ->
                        Text(label, Modifier.fillMaxWidth().combinedClickable(onClick = {
                            moving = null
                            var moved: File? = null
                            if (attempt { moved = store.moveTo(item.file, f, item.isFolder) }) { reveal(moved!!); onMoved(item.file, moved!!); onChanged() }
                        }).padding(vertical = 14.dp), fontSize = 16.sp)
                    }
                }
            },
            confirmButton = { TextButton(onClick = { moving = null }) { Text("Cancel") } })
    }
    deleting?.let { item ->
        AlertDialog(onDismissRequest = { deleting = null }, title = { Text("Delete") },
            text = { Text("Move ${if (item.isFolder) "the folder \"${item.name}\" and everything in it" else "\"${item.name}\""} to the trash?") },
            confirmButton = { TextButton(onClick = { deleting = null; if (attempt { store.delete(item.file, item.isFolder) }) { onDeleted(item.file); onChanged() } }) { Text("Delete") } },
            dismissButton = { TextButton(onClick = { deleting = null }) { Text("Cancel") } })
    }
}

// ---- Editor ----

/** The editor page and what it says back: kept for the life of the screen, so switching notes doesn't reload it. */
private class EditorBridge(val store: NoteStore) {
    var web: WebView? = null
    var ready = false
    var note: NoteFile? = null
    val recent = mutableMapOf<String, NoteFile>() // a flushed save can arrive just after switching notes
    var onSaved: (String) -> Unit = {}
    var onMessage: (String) -> Unit = {}
    var onLink: (String) -> Unit = {}
    private val main = Handler(Looper.getMainLooper())

    fun send(msg: JSONObject) { if (ready) web?.evaluateJavascript("window.sidecar.receive(${JSONObject.quote(msg.toString())})", null) }

    fun load(n: NoteFile) {
        note?.let { recent[it.id] = it }
        note = n
        send(JSONObject().put("type", "load").put("doc", n.id).put("markdown", n.body).put("assetBase", "file://${n.file.parentFile!!.path}/"))
    }

    @JavascriptInterface
    fun post(json: String) = main.post {
        val msg = runCatching { JSONObject(json) }.getOrNull() ?: return@post
        when (msg.optString("type")) {
            "ready" -> { ready = true; note?.let { load(it) } }
            "changed" -> {
                val doc = msg.optString("doc")
                val n = if (note?.id == doc) note else recent[doc]
                if (n != null && n.file.exists()) save(n, msg.optString("markdown"))
            }
            "image" -> {
                val reply = JSONObject().put("type", "image").put("req", msg.opt("req"))
                runCatching {
                    val n = note ?: error("No note is open.")
                    reply.put("url", store.saveImage(n.file, msg.optString("name"), msg.optString("mime"), Base64.decode(msg.optString("data"), Base64.DEFAULT)))
                }.onFailure { reply.put("error", it.message) }
                send(reply)
            }
            "link" -> onLink(msg.optString("href"))
        }
    }

    private fun save(n: NoteFile, markdown: String) {
        runCatching {
            // Changed on disk since we read it (a sync later): keep both rather than overwrite.
            if (n.file.lastModified() != n.written) {
                val copy = store.newNote(n.file.parentFile!!, n.file.nameWithoutExtension + " (conflict)", markdown)
                onMessage("\"${n.file.nameWithoutExtension}\" changed elsewhere, so your edit was saved as \"${copy.nameWithoutExtension}\".")
                return
            }
            store.save(n, markdown)
            if (n === note) onSaved(java.time.LocalTime.now().format(java.time.format.DateTimeFormatter.ofPattern("h:mm a")))
        }.onFailure { onMessage("Notes: couldn't save (${it.message})") }
    }
}

@SuppressLint("SetJavaScriptEnabled")
@Composable
private fun NoteEditor(
    store: NoteStore, file: File, modifier: Modifier, syncChanges: Int, showTreeButton: Boolean, onShowTree: () -> Unit,
    onBack: (() -> Unit)?, onRenamed: (File) -> Unit, onOpenNote: (File) -> Unit, onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    val bridge = remember { EditorBridge(store) }
    var saved by remember { mutableStateOf<String?>(null) }
    var title by remember(file.path) { mutableStateOf(file.nameWithoutExtension) }
    bridge.onSaved = { saved = it; NoteSync.syncSoon(context) }
    bridge.onMessage = onMessage
    bridge.onLink = { href ->
        val note = bridge.note
        if (!href.contains(':') && note != null) { // a relative link to a note or file next to this one
            val target = File(note.file.parentFile, Uri.decode(href)).canonicalFile
            if (target.extension == "md" && target.exists()) onOpenNote(target)
        } else runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(href))) }
    }
    // Load the note when it changes (renames keep the same note open).
    androidx.compose.runtime.LaunchedEffect(file.path) {
        if (bridge.note?.file?.path == file.path) return@LaunchedEffect
        runCatching { store.read(file) }.onSuccess { saved = null; bridge.load(it) }.onFailure { onMessage("Notes: ${it.message}") }
    }
    // A sync brought a newer version of the open note: show it.
    LaunchedEffect(syncChanges) {
        val n = bridge.note ?: return@LaunchedEffect
        if (n.file.exists() && n.file.lastModified() != n.written) runCatching { store.read(n.file) }.onSuccess { bridge.load(it) }
    }
    DisposableEffect(Unit) {
        onDispose {
            // Save what's pending, then let the page go.
            bridge.send(JSONObject().put("type", "flush"))
            val web = bridge.web
            Handler(Looper.getMainLooper()).postDelayed({ web?.destroy() }, 500)
        }
    }
    fun renameFromTitle() {
        val n = bridge.note ?: return
        if (title.isBlank()) { title = n.file.nameWithoutExtension; return }
        if (NoteStore.clean(title) == n.file.nameWithoutExtension) return
        runCatching { store.rename(n.file, title, false) }.onSuccess { n.file = it; title = it.nameWithoutExtension; onRenamed(it) }
            .onFailure { onMessage("Notes: ${it.message}") }
    }

    Column(modifier.background(SideCarColors.Background)) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(start = 4.dp, top = 4.dp, end = 8.dp)) {
            if (onBack != null) IconButton(onClick = onBack, Modifier.size(52.dp)) { Icon(Icons.AutoMirrored.Filled.ArrowBack, "Back to notes") }
            if (showTreeButton) IconButton(onClick = onShowTree, Modifier.size(52.dp)) { Icon(Icons.Filled.Menu, "Show the folders") }
            TextField(title, { title = it },
                Modifier.weight(1f).onFocusChanged { if (!it.isFocused) renameFromTitle() },
                textStyle = TextStyle(fontSize = 26.sp), singleLine = true, placeholder = { Text("Untitled", fontSize = 26.sp) },
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done), keyboardActions = KeyboardActions(onDone = { renameFromTitle() }),
                colors = TextFieldDefaults.colors(focusedContainerColor = Color.Transparent, unfocusedContainerColor = Color.Transparent,
                    focusedIndicatorColor = Color.Transparent, unfocusedIndicatorColor = Color.Transparent))
            // One pane hides the Notes header, so the tile switcher sits here; the note's pending edits are saved first.
            if (onBack != null) TileSwitcherButton { bridge.send(JSONObject().put("type", "flush")); renameFromTitle() }
        }
        Text(store.where(file) + (if (store.isPrivate(file.parentFile!!)) "  ·  private" else "") + (saved?.let { "  ·  Saved $it" } ?: ""),
            Modifier.padding(start = 20.dp, bottom = 4.dp), color = SideCarColors.Muted, fontSize = 13.sp)
        AndroidView(
            factory = { ctx ->
                WebView(ctx).apply {
                    setBackgroundColor(android.graphics.Color.parseColor("#0B0D10"))
                    settings.javaScriptEnabled = true
                    settings.domStorageEnabled = true
                    settings.allowFileAccess = true // the editor page and the notes' pasted images are local files
                    addJavascriptInterface(bridge, "SideCarHost")
                    webViewClient = object : WebViewClient() {
                        // Links open in the browser, never inside the editor.
                        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest): Boolean {
                            runCatching { ctx.startActivity(Intent(Intent.ACTION_VIEW, request.url)) }
                            return true
                        }
                    }
                    bridge.web = this
                    loadUrl("file:///android_asset/notes-editor.html")
                }
            },
            modifier = Modifier.weight(1f).fillMaxWidth(),
        )
    }
}
