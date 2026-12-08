using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Notes tile: folders and notes on the left, the open note on the right in the Notion-style editor
/// (Milkdown Crepe, <c>Assets/notes-editor.html</c>, shared with the phone) hosted in WebView2. Notes are a local
/// working copy of Markdown files (<see cref="NoteStore"/>) that <see cref="NoteSync"/> keeps in step with the
/// kiosk's master copy; edits save as you type, and changes from the kiosk (or other devices) show up.
/// </summary>
public sealed class NotesPage(Desk desk) : DeskPage(desk)
{
    private const string EditorHost = "editor.sidecar", NotesHost = "notes.sidecar";

    private readonly NoteStore _store = desk.Notes?.Store ?? new NoteStore();
    private readonly TextBlock _sync = Muted("", 12);
    private bool _hooked;
    private readonly TreeView _tree = new() { SelectionMode = TreeViewSelectionMode.Single, CanDragItems = true, AllowDrop = true, CanReorderItems = true };
    private readonly TextBox _search = new() { PlaceholderText = "Search notes" };
    private readonly TextBox _title = new() { FontSize = 28, BorderThickness = new Thickness(0), Background = null, PlaceholderText = "Untitled", Padding = new Thickness(88, 16, 24, 4) };
    private readonly TextBlock _status = Muted("", 13);
    private readonly WebView2 _web = new();
    private readonly Grid _editorPane = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _empty = Muted("Pick a note on the left, or make a new one.", 16);
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _redrawSoon;
    private NoteFile? _note;
    // Notes open earlier: a save the editor flushes while switching notes arrives after the switch.
    private readonly Dictionary<string, NoteFile> _recent = [];
    private bool _editorReady, _drawn;
    private readonly ColumnDefinition _treeColumn = new() { Width = new GridLength(320) };
    private Button _showTree = null!;
    private UIElement _left = null!;

    public override string Title => "Notes";

    protected override UIElement Build()
    {
        _tree.ItemInvoked += (_, e) => { if (e.InvokedItem is TreeViewNode n) Invoke(n); };
        _tree.Expanding += (_, e) => { if (e.Node.Content is NoteItem i) _expanded.Add(i.Path); };
        _tree.Collapsed += (_, e) => { if (e.Node.Content is NoteItem i) _expanded.Remove(i.Path); };
        _tree.DragItemsCompleted += (_, e) => Dropped(e);
        _tree.RightTapped += TreeRightTapped;
        _search.TextChanged += (_, _) => Draw();
        _title.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { RenameFromTitle(); e.Handled = true; } };
        _title.LostFocus += (_, _) => RenameFromTitle();

        _showTree = Btn("", () => ShowTree(true), "");
        var left = new Grid { Padding = new Thickness(16, 8, 8, 16), RowSpacing = 8, Background = Res("PanelBackground") };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // The ‹ button folds the panel away for a wide editor; › at the editor's top left brings it back.
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(Row(Btn("Note", () => NewNote(FolderForNew()), "", accent: true), Btn("Folder", () => NewFolder(FolderForNew()), "")));
        var hide = Btn("", () => ShowTree(false), "");
        ToolTipService.SetToolTip(hide, "Hide the folders");
        Grid.SetColumn(hide, 1);
        top.Children.Add(hide);
        left.Children.Add(top);
        Grid.SetRow(_search, 1);
        left.Children.Add(_search);
        var treeScroll = new ScrollViewer { Content = _tree };
        Grid.SetRow(treeScroll, 2);
        left.Children.Add(treeScroll);
        _sync.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(_sync, 3);
        left.Children.Add(_sync);

        _editorPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _editorPane.Children.Add(_title);
        _status.Margin = new Thickness(90, 0, 24, 4);
        Grid.SetRow(_status, 1);
        _editorPane.Children.Add(_status);
        Grid.SetRow(_web, 2);
        _editorPane.Children.Add(_web);

        var right = new Grid { Background = Res("DeskBackground") };
        _empty.Margin = new Thickness(32);
        right.Children.Add(_empty);
        right.Children.Add(_editorPane);

        ToolTipService.SetToolTip(_showTree, "Show the folders");
        _showTree.Margin = new Thickness(12, 12, 0, 0);
        _showTree.HorizontalAlignment = HorizontalAlignment.Left;
        _showTree.VerticalAlignment = VerticalAlignment.Top;
        _showTree.Visibility = Visibility.Collapsed;
        right.Children.Add(_showTree);

        var root = new Grid();
        root.ColumnDefinitions.Add(_treeColumn);
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        _left = left;
        root.Children.Add(left);
        root.Children.Add(right);
        _ = StartEditorAsync();
        return root;
    }

    private void ShowTree(bool show)
    {
        _treeColumn.Width = new GridLength(show ? 320 : 0);
        _left.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        _showTree.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
    }

    public override Task LoadAsync()
    {
        if (!_drawn) { RestoreView(); Watch(); _drawn = true; }
        HookSync();
        if (_focus is not null) _ = FocusAsync();
        else _ = Desk.Notes?.SyncAsync();
        return Task.CompletedTask;
    }

    // ---- Open a given note (a research brief from the Scheduled page or a "Brief ready" toast) ----

    private (string? Id, string? Path)? _focus;

    /// <summary>Opens this note once the page loads: by its kiosk id, else its path relative to the notes folder. A
    /// brief that hasn't synced yet is waited for (one sync); if it's still not there, its folder opens instead.</summary>
    public void Focus(string? id, string? relPath) => _focus = (id, relPath);

    private async Task FocusAsync()
    {
        if (_focus is not { } f) return;
        _focus = null;
        var path = Find(f.Id, f.Path);
        if (path is null)
        {
            try { if (Desk.Notes is { } sync) await sync.SyncAsync(); } catch (Exception) { }
            path = Find(f.Id, f.Path);
        }
        if (path is not null) { ExpandTo(path); Draw(); Open(path); return; }
        var folder = f.Path is { } p && p.Contains('/') ? Abs(p[..p.LastIndexOf('/')]) : null;
        if (folder is not null && Directory.Exists(folder)) { ExpandTo(folder); _expanded.Add(folder); Draw(); Select(folder); }
        Desk.Say("That note hasn't reached this PC yet; it will show in Notes once it syncs.");
    }

    private string? Find(string? id, string? relPath)
    {
        try
        {
            if (!string.IsNullOrEmpty(relPath) && !relPath.Contains("..") && Abs(relPath) is var hint && File.Exists(hint)
                && (string.IsNullOrEmpty(id) || SafeId(hint) == id)) return hint;
            if (!string.IsNullOrEmpty(id)) return NoteStore.AllNotes(_store.Tree()).Select(i => i.Path).FirstOrDefault(p => SafeId(p) == id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    public override void Hidden() => Post(new JsonObject { ["type"] = "flush" });

    // ---- Tree ----

    private void Draw()
    {
        _tree.RootNodes.Clear();
        var q = _search.Text.Trim();
        if (q.Length > 0)
        {
            foreach (var n in _store.Search(q)) _tree.RootNodes.Add(new TreeViewNode { Content = n });
            return;
        }
        foreach (var c in _store.Tree().Children) _tree.RootNodes.Add(NodeFor(c));
        if (_tree.RootNodes.Count == 0) _tree.RootNodes.Add(new TreeViewNode { Content = "No notes yet. Make one with + Note." });
        Select(_note?.Path);
    }

    private TreeViewNode NodeFor(NoteItem item)
    {
        var node = new TreeViewNode { Content = item, IsExpanded = item.IsFolder && _expanded.Contains(item.Path) };
        foreach (var c in item.Children) node.Children.Add(NodeFor(c));
        return node;
    }

    private void Select(string? path)
    {
        if (path is null) return;
        foreach (var n in Walk(_tree.RootNodes))
            if (n.Content is NoteItem i && string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)) { _tree.SelectedNode = n; return; }
    }

    private static IEnumerable<TreeViewNode> Walk(IList<TreeViewNode> nodes) => nodes.SelectMany(n => Walk(n.Children).Prepend(n));

    private void Invoke(TreeViewNode node)
    {
        if (node.Content is not NoteItem item) return;
        if (item.IsFolder) { node.IsExpanded = !node.IsExpanded; if (_note is null) SaveView(item.Path); }
        else Open(item.Path);
    }

    // ---- Where you left off (notes-view.json: the open note's id and its folder, or the last folder) ----

    private static readonly string ViewPath = Path.Combine(PairingStore.Folder, "notes-view.json");
    private string? _savedView;

    private sealed record ViewState(string? Note, string? Folder, string? Path);

    private string Rel(string path) => SamePath(path, _store.Root) ? "" : Path.GetRelativePath(_store.Root, path).Replace('\\', '/');
    private string Abs(string rel) => rel.Length == 0 ? _store.Root : Path.Combine(_store.Root, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Remembers the open note (id, its folder and where it was), or the folder you were in when no note is open.</summary>
    private void SaveView(string? folder = null)
    {
        try
        {
            var state = _note is { } n
                ? new ViewState(n.Id, Rel(Path.GetDirectoryName(n.Path)!), Rel(n.Path))
                : new ViewState(null, folder is null ? null : Rel(folder), null);
            var json = JsonSerializer.Serialize(state);
            if (json == _savedView) return;
            _savedView = json;
            File.WriteAllText(ViewPath, json);
        }
        catch { } // only a convenience
    }

    /// <summary>
    /// First open: reopens the last note (found by id, so a rename or move elsewhere doesn't lose it) and its folder, or
    /// the last folder; a note that's gone falls back to its folder, then the plain tree.
    /// </summary>
    private void RestoreView()
    {
        string? note = null, folder = null;
        try
        {
            if (File.Exists(ViewPath) && JsonSerializer.Deserialize<ViewState>(_savedView = File.ReadAllText(ViewPath)) is { } v)
            {
                if (!string.IsNullOrEmpty(v.Note))
                {
                    if (!string.IsNullOrEmpty(v.Path) && Abs(v.Path) is var hint && File.Exists(hint) && SafeId(hint) == v.Note) note = hint;
                    else note = NoteStore.AllNotes(_store.Tree()).Select(i => i.Path).FirstOrDefault(p => SafeId(p) == v.Note);
                }
                if (note is null && v.Folder is { } f && Directory.Exists(Abs(f))) folder = Abs(f);
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[notes] view not restored: {ex.Message}"); }

        if (note is not null) ExpandTo(note);
        else if (folder is not null && !SamePath(folder, _store.Root)) { ExpandTo(folder); _expanded.Add(folder); }
        Draw();
        if (note is not null) Open(note);
        else if (folder is not null) Select(folder);
    }

    private string? SafeId(string path)
    {
        try { return _store.Read(path).Id; } catch { return null; }
    }

    /// <summary>New notes and folders go in the selected folder, or the selected note's folder.</summary>
    private string FolderForNew() => _tree.SelectedNode?.Content is NoteItem i
        ? i.IsFolder ? i.Path : Path.GetDirectoryName(i.Path)!
        : _store.Root;

    private void ExpandTo(string path)
    {
        for (var d = Path.GetDirectoryName(path); d is not null && d.Length > _store.Root.Length; d = Path.GetDirectoryName(d)) _expanded.Add(d);
    }

    // Drag a note or folder onto a folder to move it there (dropped on a note: into that note's folder).
    private void Dropped(TreeViewDragItemsCompletedEventArgs e)
    {
        if (e.DropResult != Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move) return;
        foreach (var o in e.Items)
        {
            if (o is not TreeViewNode { Content: NoteItem item } node) continue;
            var parent = node.Parent?.Content as NoteItem;
            var folder = parent is null ? _store.Root : parent.IsFolder ? parent.Path : Path.GetDirectoryName(parent.Path)!;
            Try(() =>
            {
                var moved = _store.MoveTo(item.Path, folder, item.IsFolder);
                ExpandTo(moved);
                if (!item.IsFolder && _note is not null && SamePath(_note.Path, item.Path)) _note.Path = moved;
                else if (item.IsFolder && _note is not null && _note.Path.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase))
                    _note.Path = moved + _note.Path[item.Path.Length..];
            });
        }
        Draw();
    }

    private void TreeRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var container = Ancestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        var item = container is null ? null : _tree.NodeFromContainer(container)?.Content as NoteItem;
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action act)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }
        var folder = item is null ? _store.Root : item.IsFolder ? item.Path : Path.GetDirectoryName(item.Path)!;
        Add("New note", "", () => NewNote(folder));
        Add("New folder", "", () => NewFolder(folder));
        if (item is not null)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Rename", "", () => _ = RenameAsync(item));
            if (item.IsFolder)
            {
                var own = _store.IsOwnPrivate(item.Path);
                if (own) Add("Not private", "", () => { _store.SetPrivate(item.Path, false); Draw(); });
                else if (!item.IsPrivate) Add("Mark private (the assistant won't see it)", "", () => { _store.SetPrivate(item.Path, true); Draw(); });
            }
            Add("Show in File Explorer", "", () => System.Diagnostics.Process.Start("explorer.exe", item.IsFolder ? $"\"{item.Path}\"" : $"/select,\"{item.Path}\""));
            menu.Items.Add(new MenuFlyoutSeparator());
            Add("Delete", "", () => _ = DeleteAsync(item));
        }
        menu.ShowAt(_tree, e.GetPosition(_tree));
        e.Handled = true;
    }

    private static T? Ancestor<T>(DependencyObject? d) where T : DependencyObject
    {
        for (; d is not null; d = VisualTreeHelper.GetParent(d)) if (d is T t) return t;
        return null;
    }

    // ---- Actions ----

    private void NewNote(string folder)
    {
        string path = "";
        if (!Try(() => path = _store.NewNote(folder))) return;
        ExpandTo(path);
        _search.Text = "";
        Draw();
        Open(path, focusTitle: true);
    }

    private void NewFolder(string parent)
    {
        string path = "";
        if (!Try(() => path = _store.NewFolder(parent))) return;
        ExpandTo(path);
        _expanded.Add(path);
        Draw();
        var item = new NoteItem { Path = path, IsFolder = true };
        _ = RenameAsync(item);
    }

    private async Task RenameAsync(NoteItem item)
    {
        var name = await Desk.AskTextAsync(item.IsFolder ? "Rename folder" : "Rename note", "Name", item.Name, ok: "Rename");
        if (string.IsNullOrWhiteSpace(name) || name == item.Name) return;
        Flush();
        Try(() =>
        {
            var moved = _store.Rename(item.Path, name, item.IsFolder);
            if (item.IsFolder) { if (_expanded.Remove(item.Path)) _expanded.Add(moved); }
            if (_note is null) return;
            if (!item.IsFolder && SamePath(_note.Path, item.Path)) { _note.Path = moved; _title.Text = Path.GetFileNameWithoutExtension(moved); }
            else if (item.IsFolder && _note.Path.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase)) _note.Path = moved + _note.Path[item.Path.Length..];
        });
        Draw();
    }

    private void RenameFromTitle()
    {
        if (_note is null) return;
        var current = Path.GetFileNameWithoutExtension(_note.Path);
        var wanted = _title.Text.Trim();
        if (wanted.Length == 0) { _title.Text = current; return; }
        if (NoteStore.Clean(wanted) == current) return;
        Try(() => _note.Path = _store.Rename(_note.Path, wanted, false));
        _title.Text = Path.GetFileNameWithoutExtension(_note.Path);
        Draw();
    }

    private async Task DeleteAsync(NoteItem item)
    {
        var what = item.IsFolder ? $"the folder \"{item.Name}\" and everything in it" : $"\"{item.Name}\"";
        if (!await Desk.ConfirmAsync("Delete", $"Move {what} to the trash? (The kiosk keeps it in its notes {NoteStore.Trash} folder.)", "Delete")) return;
        var closing = _note is not null && (SamePath(_note.Path, item.Path) || _note.Path.StartsWith(item.Path + "\\", StringComparison.OrdinalIgnoreCase));
        if (closing) Close();
        if (Try(() => _store.Delete(item.Path, item.IsFolder))) Desk.Say($"Moved {item.Name} to the trash.");
        Draw();
    }

    private bool Try(Action act)
    {
        try { act(); return true; }
        catch (Exception ex) { Desk.Say($"Notes: {ex.Message}", error: true); return false; }
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- Editor ----

    private async Task StartEditorAsync()
    {
        try
        {
            // Keep WebView2's profile with the app's data, not next to the exe.
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk", "WebView2"));
            await _web.EnsureCoreWebView2Async();
            var core = _web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(EditorHost, Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(NotesHost, _store.Root, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDevToolsEnabled = System.Diagnostics.Debugger.IsAttached;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.WebMessageReceived += (_, e) => Received(e.WebMessageAsJson);
            // Ctrl+0..9 (the rail's tile shortcuts) typed inside the editor never reach the window, so the page hands them over.
            await core.AddScriptToExecuteOnDocumentCreatedAsync(TileKeysScript);
            // Links open in the browser, never inside the editor.
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri.StartsWith($"https://{EditorHost}/", StringComparison.OrdinalIgnoreCase)) return;
                e.Cancel = true;
                Desk.OpenUrl(e.Uri);
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; Desk.OpenUrl(e.Uri); };
            _web.DefaultBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0x0B, 0x0D, 0x10);
            core.Navigate($"https://{EditorHost}/notes-editor.html");
        }
        catch (Exception ex)
        {
            Desk.Say($"Notes: the editor couldn't start ({ex.Message}). Is the WebView2 runtime installed?", error: true);
        }
    }

    private const string TileKeysScript = """
        document.addEventListener('keydown', (e) => {
          const m = /^Digit([0-9])$/.exec(e.code || '');
          if (!m || !e.ctrlKey || e.altKey || e.shiftKey || e.metaKey || !window.chrome?.webview) return;
          e.preventDefault();
          e.stopPropagation();
          window.chrome.webview.postMessage({ type: 'tile', n: Number(m[1]) });
        }, true);
        """;

    private void Received(string json)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(json); } catch { return; }
        switch (Str(msg, "type"))
        {
            case "tile": // Ctrl+0..9 in the editor: save what's pending (leaving the page flushes too), then switch
                Flush();
                Desk.TileShortcut?.Invoke((int?)msg?["n"] ?? -1);
                break;
            case "ready":
                _editorReady = true;
                if (_note is not null) SendLoad(false);
                break;
            case "changed":
                var doc = Str(msg, "doc") ?? "";
                if (_note is not null && doc == _note.Id) SaveFromEditor(_note, Str(msg, "markdown") ?? "");
                else if (_recent.TryGetValue(doc, out var earlier) && File.Exists(earlier.Path)) SaveFromEditor(earlier, Str(msg, "markdown") ?? "");
                break;
            case "image":
                var reply = new JsonObject { ["type"] = "image", ["req"] = msg?["req"]?.DeepClone() };
                try
                {
                    if (_note is null) throw new InvalidOperationException("No note is open.");
                    reply["url"] = _store.SaveImage(_note.Path, Str(msg, "name") ?? "image", Str(msg, "mime"), Convert.FromBase64String(Str(msg, "data") ?? ""));
                }
                catch (Exception ex) { reply["error"] = ex.Message; }
                Post(reply);
                break;
            case "link":
                var href = Str(msg, "href");
                if (href is not null && !href.Contains(':') && _note is not null) // a relative link to a file next to the note
                {
                    var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(_note.Path)!, Uri.UnescapeDataString(href).Replace('/', '\\')));
                    if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) Open(target);
                    else if (File.Exists(target)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
                }
                else Desk.OpenUrl(href);
                break;
        }
    }

    private void Open(string path, bool focusTitle = false)
    {
        if (_note is not null && SamePath(_note.Path, path)) return;
        Flush();
        if (_note is not null) _recent[_note.Id] = _note;
        try { _note = _store.Read(path); }
        catch (Exception ex) { Desk.Say($"Notes: {ex.Message}", error: true); return; }
        _title.Text = Path.GetFileNameWithoutExtension(path);
        _status.Text = Folder(path);
        _empty.Visibility = Visibility.Collapsed;
        _editorPane.Visibility = Visibility.Visible;
        Select(path);
        SaveView();
        if (_editorReady) SendLoad(!focusTitle);
        if (focusTitle) { _title.Focus(FocusState.Programmatic); _title.SelectAll(); }
    }

    private void Close()
    {
        var folder = _note is null ? null : Path.GetDirectoryName(_note.Path);
        _note = null;
        SaveView(folder);
        _editorPane.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Visible;
    }

    private string Folder(string path)
    {
        var rel = Path.GetRelativePath(_store.Root, Path.GetDirectoryName(path)!);
        var where = rel == "." ? "Notes" : "Notes › " + rel.Replace("\\", " › ");
        return _store.IsPrivate(Path.GetDirectoryName(path)!) ? where + "  ·  🔒 private" : where;
    }

    private void SendLoad(bool focus) => Post(new JsonObject
    {
        ["type"] = "load", ["doc"] = _note!.Id, ["markdown"] = _note.Body, ["focus"] = focus,
        ["assetBase"] = $"https://{NotesHost}/{_store.RelativeFolderUrl(_note.Path)}",
    });

    private void Flush() => Post(new JsonObject { ["type"] = "flush" });

    private void SaveFromEditor(NoteFile note, string markdown)
    {
        var current = note == _note;
        try
        {
            // Changed on disk since we read it (another editor, a sync): keep both rather than overwrite.
            if (File.Exists(note.Path) && File.GetLastWriteTimeUtc(note.Path) != note.WrittenUtc)
            {
                var copy = _store.NewNote(Path.GetDirectoryName(note.Path)!, Path.GetFileNameWithoutExtension(note.Path) + " (conflict)", markdown);
                Desk.Say($"\"{Path.GetFileNameWithoutExtension(note.Path)}\" changed outside the app, so your edit was saved as \"{Path.GetFileNameWithoutExtension(copy)}\".", error: true);
                if (current) { _note = null; Open(copy); }
                Draw();
                return;
            }
            _store.Save(note, markdown);
            if (current) _status.Text = $"{Folder(note.Path)}  ·  Saved {DateTime.Now:h:mm tt}";
        }
        catch (Exception ex) { Desk.Say($"Notes: couldn't save ({ex.Message})", error: true); }
    }

    private void Post(JsonObject msg)
    {
        if (_editorReady) _web.CoreWebView2?.PostWebMessageAsJson(msg.ToJsonString());
    }

    // ---- Sync with the kiosk ----

    private void HookSync()
    {
        if (_hooked || Desk.Notes is not { } sync) return;
        _hooked = true;
        _sync.Text = sync.Status;
        sync.StatusChanged += () => Desk.Ui.TryEnqueue(() => _sync.Text = sync.Status);
        sync.Changed += () => Desk.Ui.TryEnqueue(OutsideChange);
        sync.Conflict += message => Desk.Ui.TryEnqueue(() => Desk.Say(message, error: true));
        // Renamed or moved by a sync: keep the open note open at its new place.
        sync.Moved += (from, to) => Desk.Ui.TryEnqueue(() =>
        {
            foreach (var n in _recent.Values.Where(n => SamePath(n.Path, from))) n.Path = to;
            if (_note is null || !SamePath(_note.Path, from)) return;
            _note.Path = to;
            _title.Text = Path.GetFileNameWithoutExtension(to);
            _status.Text = Folder(to);
        });
    }

    // ---- Changes made outside the app (File Explorer, another editor) ----

    private void Watch()
    {
        _watcher = new FileSystemWatcher(_store.Root) { IncludeSubdirectories = true, EnableRaisingEvents = true };
        FileSystemEventHandler changed = (_, e) => { if (!e.FullPath.Contains($"\\{NoteStore.Trash}") && !e.FullPath.EndsWith(".saving")) Desk.Ui.TryEnqueue(Soon); };
        _watcher.Created += changed;
        _watcher.Deleted += changed;
        _watcher.Changed += changed;
        _watcher.Renamed += (s, e) => changed(s, e);
    }

    private void Soon()
    {
        if (_redrawSoon is null)
        {
            _redrawSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _redrawSoon.Tick += (_, _) => { _redrawSoon.Stop(); OutsideChange(); };
        }
        _redrawSoon.Stop();
        _redrawSoon.Start();
    }

    private void OutsideChange()
    {
        if (_note is not null)
        {
            if (!File.Exists(_note.Path)) Close();
            else if (File.GetLastWriteTimeUtc(_note.Path) != _note.WrittenUtc)
            {
                // Edited elsewhere: show the new text.
                try { _note = _store.Read(_note.Path); SendLoad(false); } catch { }
            }
        }
        Draw();
    }
}
