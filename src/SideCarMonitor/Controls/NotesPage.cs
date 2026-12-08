using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Notes tile's page on the kiosk (built in code), editing the master copy directly (<see cref="NoteStore"/>,
/// the Dropbox folder). Left: the current folder as big touch rows (‹ Up, folders, notes); hold a folder to rename
/// or delete it. Right: the note's title (edit it to rename) and the same Notion-style editor the desk and phone
/// use (<c>Assets/notes-editor.html</c>, WebView2), enlarged for the 7" screen. Saves name the version they started
/// from, so an edit made meanwhile on the phone or desk is merged rather than overwritten; changes made elsewhere
/// show up right away (the store's change stamp).
/// </summary>
public sealed partial class NotesPage : UserControl
{
    private const string EditorHost = "editor.sidecar", NotesHost = "notes.sidecar";
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    private NoteStore? _store;
    private string _folder = "";
    private (string Id, string Version)? _open;
    private bool _editorReady, _visible, _saving;
    private long _seen;
    private CancellationTokenSource? _watch;

    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly TextBlock _where = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _title = new() { PlaceholderText = "Untitled", BorderThickness = new Thickness(0) };
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly WebView2 _web = new();
    private readonly Grid _editorPane = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock _empty = new() { Text = "Pick a note, or make a new one.", TextWrapping = TextWrapping.Wrap };
    private readonly Button _delete;

    public event Action? HomeRequested;
    public event Action? SwitcherRequested;

    public NotesPage()
    {
        var gap = Res<double>("Gap");
        _where.FontSize = Res<double>("FontCaption");
        _where.Foreground = Res<Brush>("MutedText");
        _status.FontSize = Res<double>("FontCaption");
        _status.Foreground = Res<Brush>("MutedText");
        _title.FontSize = Res<double>("FontTitle");
        _title.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _empty.FontSize = Res<double>("FontBody");
        _empty.Foreground = Res<Brush>("MutedText");
        _empty.Margin = Res<Thickness>("PanelPadding");

        var root = new Grid { Background = Res<Brush>("KioskBackground"), Padding = Res<Thickness>("PagePadding"), RowSpacing = gap };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Header: Home, title, New note / New folder.
        var header = new Grid { ColumnSpacing = gap };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Home, and the tile switcher (saves the open note first, as leaving does), so it's at hand while editing
        // even when the on-screen keyboard covers the round tiles button.
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap };
        nav.Children.Add(Btn("", "Home", "PanelBorder", () => { Flush(); HomeRequested?.Invoke(); }));
        nav.Children.Add(Btn("", "Tiles", "TileSteel", () => { Flush(); SwitcherRequested?.Invoke(); }));
        header.Children.Add(nav);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Notes", FontSize = Res<double>("FontTitle"), FontWeight = FontWeights.SemiBold });
        titles.Children.Add(_where);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap };
        actions.Children.Add(Btn("", "Note", "TileMauve", NewNote));
        actions.Children.Add(Btn("", "Folder", "PanelBorder", NewFolder));
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);
        root.Children.Add(header);

        // Body: folder list | editor.
        var body = new Grid { ColumnSpacing = gap };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        body.Children.Add(new ScrollViewer { Content = _rows });

        _editorPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _editorPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var titleRow = new Grid { ColumnSpacing = gap };
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(_title);
        _delete = Btn("", "Delete", "PanelBorder", () => { });
        _delete.Flyout = ConfirmFlyout("Move this note to the trash?", "Delete", DeleteOpen);
        Grid.SetColumn(_delete, 1);
        titleRow.Children.Add(_delete);
        _editorPane.Children.Add(titleRow);
        Grid.SetRow(_status, 1);
        _editorPane.Children.Add(_status);
        Grid.SetRow(_web, 2);
        _editorPane.Children.Add(_web);
        var right = new Grid { Background = Res<Brush>("PanelBackground"), CornerRadius = Res<CornerRadius>("SmallCorner") };
        right.Children.Add(_empty);
        right.Children.Add(_editorPane);
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Content = root;

        _title.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { RenameFromTitle(); e.Handled = true; } };
        _title.LostFocus += (_, _) => RenameFromTitle();
    }

    private bool _started;

    public void Initialize(NoteStore? store) => _store = store;

    public void Show()
    {
        _visible = true;
        if (!_started) { _started = true; RestoreView(); _ = StartEditorAsync(); } // first open: the store is set and the page is on screen
        Draw();
        _watch?.Cancel();
        _watch = new CancellationTokenSource();
        _ = WatchAsync(_watch.Token);
    }

    /// <summary>Opens a note by id (a research brief from the Scheduled page), with its folder. Call after <see cref="Show"/>.</summary>
    public void OpenNote(string id)
    {
        if (_store?.Read(id) is not { } n) return;
        if (_open is { } o && o.Id != id) Flush();
        _folder = n.Info.Folder;
        Load(id, focus: false);
        Draw();
    }

    public void Hide()
    {
        _visible = false;
        _watch?.Cancel();
        Flush();
    }

    // ---- Where you left off (notes-view.json: the open note and the folder, reopened on the first open after a restart) ----

    private static readonly string ViewPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "notes-view.json");
    private string? _savedView;

    private sealed record ViewState(string? Note, string? Folder);

    /// <summary>Reopens the last note (and its folder), or the last folder; a note that's gone falls back to its folder, then All notes.</summary>
    private void RestoreView()
    {
        if (_store is null) return;
        try
        {
            if (!File.Exists(ViewPath)) return;
            var json = File.ReadAllText(ViewPath);
            _savedView = json;
            if (System.Text.Json.JsonSerializer.Deserialize<ViewState>(json) is not { } v) return;
            var folders = _store.List().Folders.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(v.Folder) && folders.Contains(v.Folder)) _folder = v.Folder;
            if (!string.IsNullOrEmpty(v.Note) && _store.Read(v.Note) is { } n)
            {
                if (string.IsNullOrEmpty(v.Folder) || !folders.Contains(v.Folder)) _folder = n.Info.Folder;
                Load(v.Note, focus: false); // shown once the editor is ready ("ready" reloads the open note)
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[notes] view not restored: {ex.Message}"); }
    }

    private void SaveView()
    {
        try
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new ViewState(_open?.Id, _folder));
            if (json == _savedView) return;
            _savedView = json;
            Directory.CreateDirectory(Path.GetDirectoryName(ViewPath)!);
            File.WriteAllText(ViewPath, json);
        }
        catch { } // only a convenience
    }

    // ---- List ----

    private void Draw()
    {
        _rows.Children.Clear();
        if (_store is null) { _rows.Children.Add(Muted("Notes aren't set up (notes.folder).")); return; }
        List<(string Path, bool Private)> folders;
        List<NoteStore.NoteInfo> notes;
        try { (folders, notes) = _store.List(); }
        catch (Exception ex) { _rows.Children.Add(Muted($"Can't read the notes folder: {ex.Message}")); return; }
        if (_folder.Length > 0 && !folders.Any(f => f.Path == _folder)) _folder = ""; // deleted elsewhere
        _where.Text = _folder.Length == 0 ? "All notes" : "Notes › " + _folder.Replace("/", " › ");
        SaveView();

        if (_folder.Length > 0)
        {
            var parent = _folder.Contains('/') ? _folder[.._folder.LastIndexOf('/')] : "";
            _rows.Children.Add(Row("", "Up", false, () => { _folder = parent; Draw(); }));
        }
        foreach (var f in folders.Where(f => Parent(f.Path) == _folder).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var path = f.Path;
            var row = Row(f.Private ? "" : "", Name(path), false, () => { _folder = path; Draw(); });
            row.ContextFlyout = FolderMenu(path);
            _rows.Children.Add(row);
        }
        foreach (var n in notes.Where(n => n.Folder == _folder).OrderByDescending(n => n.Modified))
        {
            var id = n.Id;
            _rows.Children.Add(Row("", n.Title, _open?.Id == id, () => Open(id)));
        }
        if (_rows.Children.Count == 0 || (_folder.Length > 0 && _rows.Children.Count == 1))
            _rows.Children.Add(Muted("Nothing here yet. Tap Note to make one."));
    }

    private static string Parent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
    private static string Name(string path) => path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;

    private MenuFlyout FolderMenu(string path)
    {
        var menu = new MenuFlyout();
        var rename = new MenuFlyoutItem { Text = "Rename", FontSize = Res<double>("FontBody") };
        rename.Click += async (_, _) =>
        {
            var name = await AskAsync("Rename folder", Name(path));
            if (string.IsNullOrWhiteSpace(name)) return;
            Try(() => _store!.RenameFolder(path, name));
            Draw();
        };
        var delete = new MenuFlyoutItem { Text = "Delete (if empty)", FontSize = Res<double>("FontBody") };
        delete.Click += (_, _) =>
        {
            Try(() => { if (!_store!.DeleteFolder(path, onlyIfEmpty: true)) Say("That folder still has notes in it."); });
            Draw();
        };
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        return menu;
    }

    // ---- Actions ----

    private void NewNote()
    {
        if (_store is null) return;
        Flush();
        NoteStore.NoteInfo? n = null;
        if (!Try(() => n = _store.Create(_folder, "Untitled", ""))) return;
        Draw();
        Open(n!.Id, focusTitle: true);
    }

    private async void NewFolder()
    {
        if (_store is null) return;
        var name = await AskAsync("New folder", "New folder");
        if (string.IsNullOrWhiteSpace(name)) return;
        string? path = null;
        if (Try(() => path = _store.NewFolder(_folder, name))) { _folder = path!; Draw(); }
    }

    private void RenameFromTitle()
    {
        if (_store is null || _open is not { } o) return;
        var wanted = _title.Text.Trim();
        var current = _store.Read(o.Id)?.Info.Title;
        if (current is null) return;
        if (wanted.Length == 0) { _title.Text = current; return; }
        if (NoteStore.Clean(wanted) == current) return;
        Try(() => { if (_store.Rename(o.Id, wanted) is { } n) { _title.Text = n.Title; _open = (o.Id, n.Version); } });
        Draw();
    }

    private void DeleteOpen()
    {
        if (_store is null || _open is not { } o) return;
        Flush();
        Try(() => _store.Delete(o.Id));
        Close();
        Draw();
    }

    // ---- Editor ----

    private async Task StartEditorAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async();
            var core = _web.CoreWebView2;
            var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
            core.SetVirtualHostNameToFolderMapping(EditorHost, assets, CoreWebView2HostResourceAccessKind.Allow);
            if (_store is not null) core.SetVirtualHostNameToFolderMapping(NotesHost, _store.Root, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.WebMessageReceived += (_, e) => Received(e.WebMessageAsJson);
            core.NavigationStarting += (sender, e) =>
            {
                if (e.Uri.StartsWith($"https://{EditorHost}/", StringComparison.OrdinalIgnoreCase)) return;
                e.Cancel = true; // links open in the browser, never inside the editor
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) _ = Windows.System.Launcher.LaunchUriAsync(u);
            };
            core.NewWindowRequested += (sender, e) => { e.Handled = true; if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u)) _ = Windows.System.Launcher.LaunchUriAsync(u); };
            _web.DefaultBackgroundColor = Microsoft.UI.ColorHelper.FromArgb(255, 0x0B, 0x0D, 0x10);
            core.Navigate($"https://{EditorHost}/notes-editor.html");
        }
        catch (Exception ex) { Say($"The editor couldn't start ({ex.Message})."); }
    }

    private void Received(string json)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(json); } catch { return; }
        string? S(string k) => msg?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        switch (S("type"))
        {
            case "ready":
                _editorReady = true;
                // Sized for the 7" kiosk: the editor's text to match the kiosk's body text.
                _ = _web.CoreWebView2.ExecuteScriptAsync($"document.body.style.zoom='{Res<double>("FontBody") / 16:0.##}'");
                if (_open is { } o) Load(o.Id, focus: false);
                break;
            case "changed":
                if (_open is { } open && S("doc") == open.Id) _ = SaveAsync(open.Id, S("markdown") ?? "");
                break;
            case "image":
                var reply = new JsonObject { ["type"] = "image", ["req"] = msg?["req"]?.DeepClone() };
                try
                {
                    if (_store is null || _open is not { } io) throw new InvalidOperationException("No note is open.");
                    reply["url"] = _store.SaveImage(io.Id, null, S("mime"), Convert.FromBase64String(S("data") ?? ""));
                }
                catch (Exception ex) { reply["error"] = ex.Message; }
                Post(reply);
                break;
            case "link":
                if (Uri.TryCreate(S("href"), UriKind.Absolute, out var link)) _ = Windows.System.Launcher.LaunchUriAsync(link);
                break;
        }
    }

    private void Open(string id, bool focusTitle = false)
    {
        if (_open?.Id == id) return;
        Flush();
        Load(id, focus: !focusTitle);
        Draw();
        if (focusTitle) { _title.Focus(FocusState.Programmatic); _title.SelectAll(); }
    }

    /// <summary>Shows the note's current text in the editor.</summary>
    private void Load(string id, bool focus)
    {
        if (_store?.Read(id) is not { } n) { Close(); return; }
        _open = (id, n.Info.Version);
        _title.Text = n.Info.Title;
        _status.Text = (n.Info.Folder.Length == 0 ? "Notes" : "Notes › " + n.Info.Folder.Replace("/", " › ")) + (n.Info.Private ? "  ·  private" : "");
        _empty.Visibility = Visibility.Collapsed;
        _editorPane.Visibility = Visibility.Visible;
        var folderUrl = n.Info.Folder.Length == 0 ? "" : string.Join('/', n.Info.Folder.Split('/').Select(Uri.EscapeDataString)) + "/";
        Post(new JsonObject { ["type"] = "load", ["doc"] = id, ["markdown"] = n.Body, ["focus"] = focus, ["assetBase"] = $"https://{NotesHost}/{folderUrl}" });
    }

    private async Task SaveAsync(string id, string markdown)
    {
        if (_store is null || _open is not { } o || o.Id != id) return;
        _saving = true;
        try
        {
            var store = _store;
            var r = await Task.Run(() => store.Save(id, markdown, o.Version, "kiosk")); // off the UI thread: Dropbox retries can wait
            if (r is null) { Close(); Draw(); return; }
            if (_open?.Id != id) return;
            _open = (id, r.Note.Version);
            if (r.Merged)
            {
                Load(id, focus: false); // changed elsewhere too: show the merged text
                Say(r.Conflicts > 0 ? $"Also changed elsewhere: merged, and {r.Conflicts} part(s) are marked ⚠ for you to pick." : "Also changed elsewhere: merged.");
            }
            else if (r.Conflict) { Load(id, focus: false); Say($"Also changed elsewhere: your edit was kept as \"{r.ConflictCopy?.Title}\"."); }
            else _status.Text = _status.Text.Split("  ·  Saved")[0] + $"  ·  Saved {DateTime.Now:h:mm tt}";
        }
        catch (Exception ex) { Say($"Couldn't save ({ex.Message})."); }
        finally { _saving = false; }
    }

    private void Close()
    {
        _open = null;
        _editorPane.Visibility = Visibility.Collapsed;
        _empty.Visibility = Visibility.Visible;
    }

    private void Flush() => Post(new JsonObject { ["type"] = "flush" });

    /// <summary>Saves the open note's pending edits now (the editor sends them back and they're saved as usual).</summary>
    public void SavePending() => Flush();

    private void Post(JsonObject msg)
    {
        if (_editorReady) _web.CoreWebView2?.PostWebMessageAsJson(msg.ToJsonString());
    }

    /// <summary>While the page is open: redraw when anything in the notes changes, and show a newer version of
    /// the open note (pending typing is saved first, so it merges instead of being lost).</summary>
    private async Task WatchAsync(CancellationToken ct)
    {
        if (_store is null) return;
        _seen = _store.Stamp;
        while (!ct.IsCancellationRequested)
        {
            var stamp = await _store.WaitForChangeAsync(_seen, TimeSpan.FromSeconds(25), ct);
            if (ct.IsCancellationRequested || stamp == _seen) continue;
            _seen = stamp;
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (!_visible) return;
                Draw();
                if (_open is not { } o || _saving) return;
                var now = _store.Read(o.Id);
                if (now is null) { Close(); return; }
                if (now.Info.Version == o.Version) return;
                Flush();
                await Task.Delay(700); // a flushed save merges and reloads by itself
                if (_open is { } still && still.Id == o.Id && !_saving && _store.Read(o.Id)?.Info.Version != still.Version) Load(o.Id, focus: false);
            });
        }
    }

    // ---- Small parts ----

    private Button Row(string glyph, string text, bool selected, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Res<double>("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button
        {
            Content = content, FontSize = Res<double>("FontBody"), MinHeight = Res<double>("TouchTarget"),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = selected ? Res<Brush>("TileMauve") : Res<Brush>("PanelBackground"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => onClick();
        return b;
    }

    private Button Btn(string glyph, string text, string brush, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Res<double>("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = content, FontSize = Res<double>("FontBody"), Height = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => onClick();
        return b;
    }

    private Flyout ConfirmFlyout(string text, string yes, Action onYes)
    {
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = Res<double>("Gap") };
        panel.Children.Add(new TextBlock { Text = text, FontSize = Res<double>("FontBody"), TextWrapping = TextWrapping.Wrap, MaxWidth = 600 });
        panel.Children.Add(Btn("", yes, "AlertBrush", () => { flyout.Hide(); onYes(); }));
        flyout.Content = panel;
        return flyout;
    }

    private async Task<string?> AskAsync(string title, string initial)
    {
        var box = new TextBox { Text = initial, FontSize = Res<double>("FontBody"), MinWidth = 500 };
        var d = new ContentDialog
        {
            Title = title, Content = box, PrimaryButtonText = "OK", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot,
        };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        return await d.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = Res<double>("FontBody"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = Res<Thickness>("PanelPadding"),
    };

    private bool Try(Action act)
    {
        try { act(); return true; }
        catch (Exception ex) { Say(ex.Message); return false; }
    }

    private void Say(string text) => _status.Text = text;
}
