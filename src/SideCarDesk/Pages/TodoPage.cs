using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// To-do, like the phone: the weekly plan (drag to reorder a day or move to another day), Needs me and Done
/// one click away, the day's brief, Add, and a detail pane with everything the phone's task screen has
/// (question, deliverable with Accept/Dismiss, notes, history with Undo, edit, switches).
/// </summary>
public sealed class TodoPage(Desk desk) : DeskPage(desk)
{
    public override string Title => "To-do";

    private string _mode = "Week";
    private string? _weekStart;          // null = this week
    private string? _selectedId;

    private StackPanel _list = null!;
    private StackPanel _briefHost = null!;
    private TextBlock _weekLabel = null!;
    private StackPanel _weekNav = null!;
    private TextBox _addBox = null!;
    private Border _pane = null!;
    private StackPanel _paneContent = null!;
    private ColumnDefinition _paneColumn = null!;

    // Drag state: the task being dragged and the day it came from.
    private string? _dragId;

    protected override UIElement Build()
    {
        var root = new Grid { ColumnSpacing = 16, Padding = new Thickness(24, 4, 24, 16) };
        root.ColumnDefinitions.Add(new ColumnDefinition());
        _paneColumn = new ColumnDefinition { Width = new GridLength(0) };
        root.ColumnDefinitions.Add(_paneColumn);

        // ---- Left: toolbar + list ----
        var left = new Grid { RowSpacing = 12 };
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition());

        var toolbar = new Grid { ColumnSpacing = 16 };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition());
        var tabs = Tabs(["Week", "Needs me", "Done"], _mode, m => { _mode = m; _ = LoadListAsync(); });
        toolbar.Children.Add(tabs);

        _weekLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 15, Foreground = Res("MutedText"), Margin = new Thickness(8, 0, 0, 0) };
        _weekNav = Row(
            Btn("", () => { _weekStart = Shift(-7); _ = LoadListAsync(); }, glyph: ""),
            Btn("This week", () => { _weekStart = null; _ = LoadListAsync(); }),
            Btn("", () => { _weekStart = Shift(7); _ = LoadListAsync(); }, glyph: ""),
            _weekLabel);
        Grid.SetColumn(_weekNav, 1);
        toolbar.Children.Add(_weekNav);

        _addBox = new TextBox { PlaceholderText = "Add a to-do…", MinWidth = 220 };
        _addBox.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = AddAsync(); } };
        var add = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 460 };
        add.ColumnDefinitions.Add(new ColumnDefinition());
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        add.Children.Add(_addBox);
        var addBtn = Btn("Add", AddAsync, accent: true);
        Grid.SetColumn(addBtn, 1);
        add.Children.Add(addBtn);
        Grid.SetColumn(add, 2);
        toolbar.Children.Add(add);
        left.Children.Add(toolbar);

        _briefHost = new StackPanel { Spacing = 12 };
        _list = new StackPanel { Spacing = 12 };
        var scroll = new ScrollViewer { Content = Stack(12, _briefHost, _list), Padding = new Thickness(0, 0, 8, 0) };
        Grid.SetRow(scroll, 1);
        left.Children.Add(scroll);
        root.Children.Add(left);

        // ---- Right: detail pane ----
        _paneContent = new StackPanel { Spacing = 10 };
        _pane = new Border
        {
            Background = Res("PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 14, 18, 14), Visibility = Visibility.Collapsed,
            Child = new ScrollViewer { Content = _paneContent, Padding = new Thickness(0, 0, 10, 0) },
        };
        Grid.SetColumn(_pane, 1);
        root.Children.Add(_pane);
        return root;
    }

    private string Shift(int days)
    {
        var start = DateOnly.TryParse(_weekStart, out var d) ? d : DateOnly.FromDateTime(DateTime.Today);
        return start.AddDays(days).ToString("yyyy-MM-dd");
    }

    public override async Task LoadAsync()
    {
        await LoadListAsync();
        if (_selectedId is not null) await LoadDetailAsync(_selectedId);
    }

    // ---- Lists ------------------------------------------------------------------------------------

    private async Task LoadListAsync()
    {
        _weekNav.Visibility = _mode == "Week" ? Visibility.Visible : Visibility.Collapsed;
        var tasks = await Client.GetJsonAsync("/api/tasks");
        DrawBrief(tasks);
        if (_mode == "Week")
        {
            var week = await Client.GetJsonAsync("/api/tasks/week" + (_weekStart is null ? "" : $"?start={_weekStart}"));
            DrawWeek(week);
        }
        else
        {
            _list.Children.Clear();
            var key = _mode == "Done" ? "done" : "needsMe";
            var rows = Arr(tasks?["views"], key).ToList();
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(Heading(_mode == "Done" ? "Done lately" : "Needs me", 18));
            if (rows.Count == 0) panel.Children.Add(Muted(_mode == "Done" ? "Nothing done yet." : "Nothing needs you right now."));
            foreach (var t in rows) panel.Children.Add(TaskRow(t, day: null, draggable: false));
            _list.Children.Add(Card(panel));
        }
    }

    private void DrawBrief(JsonNode? tasks)
    {
        _briefHost.Children.Clear();
        if (Str(tasks, "brief") is not { Length: > 0 } brief) return;
        var sp = Stack(8, Heading("Today's to-do brief", 16), Body(brief),
            Actions(Btn("Dismiss", async () =>
            {
                if ((await Desk.Send("/api/tasks/brief/dismiss", null, "Dismiss brief")).Accepted) _briefHost.Children.Clear();
            })));
        _briefHost.Children.Add(Card(sp));
    }

    private void DrawWeek(JsonNode? w)
    {
        _list.Children.Clear();
        if (w is null) { _list.Children.Add(Muted("Loading…")); return; }
        _weekLabel.Text = Str(w, "weekLabel") ?? "";

        var earlier = Arr(w, "earlier").ToList();
        if (earlier.Count > 0) _list.Children.Add(DayCard("Earlier, still open", null, earlier, highlight: false, droppable: false, warn: true));

        // Mon–Sun in a 4-column grid, then No day in the last cell.
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (var i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // Past days only show while they still hold something (normally the midnight roll empties them).
        var days = Arr(w, "days").Where(d => !Flag(d, "isPast") || Arr(d, "tasks").Any()).ToList();
        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var title = Flag(day, "isToday") ? $"Today · {Str(day, "shortLabel")}" : $"{Str(day, "label")} · {Str(day, "shortLabel")}";
            var card = DayCard(title, Str(day, "date"), Arr(day, "tasks").ToList(), Flag(day, "isToday"), droppable: true, dim: Flag(day, "isPast"));
            Grid.SetRow(card, i / 4);
            Grid.SetColumn(card, i % 4);
            grid.Children.Add(card);
        }
        var noDay = DayCard("No day", null, Arr(w, "noDay").ToList(), highlight: false, droppable: false);
        if (days.Count / 4 + 1 > grid.RowDefinitions.Count) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(noDay, days.Count / 4);
        Grid.SetColumn(noDay, days.Count % 4);
        grid.Children.Add(noDay);
        _list.Children.Add(grid);
        _list.Children.Add(Muted("Drag a to-do to change its order or move it to another day. Click one for details."));
    }

    private Border DayCard(string title, string? date, List<JsonNode?> tasks, bool highlight, bool droppable, bool dim = false, bool warn = false)
    {
        var rows = new StackPanel { Spacing = 4, MinHeight = 40, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) }; // a background so drops land anywhere in the day
        foreach (var t in tasks) rows.Children.Add(TaskRow(t, date, draggable: date is not null || droppable));
        if (tasks.Count == 0) rows.Children.Add(Muted(highlight ? "Nothing left for today." : "—", 13));

        if (droppable && date is not null)
        {
            rows.AllowDrop = true;
            rows.DragOver += (_, e) =>
            {
                if (_dragId is null) return;
                e.AcceptedOperation = DataPackageOperation.Move;
                e.DragUIOverride.Caption = $"Move to {title}";
            };
            rows.Drop += async (_, e) =>
            {
                if (_dragId is not { } id) return;
                _dragId = null;
                var y = e.GetPosition(rows).Y;
                var ids = rows.Children.OfType<FrameworkElement>().Where(c => c.Tag is string).ToList();
                var index = ids.Count(c => c.TransformToVisual(rows).TransformPoint(new Windows.Foundation.Point(0, 0)).Y + c.ActualHeight / 2 < y);
                var order = ids.Select(c => (string)c.Tag).ToList();
                var old = order.IndexOf(id);
                if (old >= 0) { order.RemoveAt(old); if (old < index) index--; }
                order.Insert(Math.Clamp(index, 0, order.Count), id);
                var body = new JsonObject { ["date"] = date, ["ids"] = new JsonArray(order.Select(x => (JsonNode)x!).ToArray()) };
                if ((await Desk.Send("/api/tasks/order", body, "Reorder")).Accepted) await LoadListAsync();
            };
        }

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16,
            Foreground = highlight ? Res("AccentText") : warn ? Res("WarnBrush") : Ui.Text,
        });
        panel.Children.Add(rows);
        var card = Card(panel);
        card.VerticalAlignment = VerticalAlignment.Stretch;
        if (dim) card.Opacity = 0.7;
        if (highlight) card.BorderBrush = Res("AccentText");
        return card;
    }

    private static string Flags(JsonNode? t)
    {
        var flags = new List<string>();
        if (Str(t, "priority") is { } p && p != "Medium") flags.Add(p);
        if (Flag(t, "hard")) flags.Add("deadline");
        if (Str(t, "missedDeadline") is { } missed) flags.Add($"missed {missed}");
        if (Flag(t, "overdue") && Str(t, "dateLabel") is { } dl) flags.Add($"from {dl}");
        if (Int(t, "rolledDays") > 1) flags.Add($"moved {Int(t, "rolledDays")} days");
        if (Flag(t, "needsMe")) flags.Add("needs you");
        if (Flag(t, "question")) flags.Add("question");
        if (Flag(t, "revision")) flags.Add("revision to review");
        if (Int(t, "draftVersion") > 0) flags.Add($"draft v{Int(t, "draftVersion")}");
        if (Flag(t, "help")) flags.Add("assistant helping");
        return string.Join(" · ", flags);
    }

    private Border TaskRow(JsonNode? t, string? day, bool draggable)
    {
        var id = Str(t, "id") ?? "";
        var done = Str(t, "status") == "Done";
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());

        var check = new Button
        {
            Content = new FontIcon { Glyph = done ? "" : "", FontSize = 14 },
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Top,
        };
        ToolTipService.SetToolTip(check, done ? "Reopen" : "Mark done");
        check.Click += async (_, _) => await ActAsync(id, done ? "reopen" : "done", done ? "Reopen" : "Done");
        grid.Children.Add(check);

        var flags = Flags(t);
        var text = Line(Str(t, "title") ?? "", flags.Length > 0 ? flags : null,
            Flag(t, "needsMe") || Str(t, "missedDeadline") is not null ? "WarnBrush" : null, 14);
        if (done) text.Opacity = 0.6;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var row = new Border
        {
            Child = grid, Tag = id, Padding = new Thickness(4, 6, 6, 6), CornerRadius = new CornerRadius(4),
            Background = Res(id == _selectedId ? "PanelBorder" : "PanelBackground"),
            CanDrag = draggable && !done,
        };
        row.PointerEntered += (_, _) => { if (id != _selectedId) row.Background = Res("PanelBorder"); };
        row.PointerExited += (_, _) => { if (id != _selectedId) row.Background = Res("PanelBackground"); };
        row.Tapped += async (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement fe && IsInside(fe, check)) return;
            _selectedId = id;
            await LoadDetailAsync(id);
            if (_mode == "Week") await LoadListAsync(); // redraw the highlight
        };
        row.DragStarting += (_, e) =>
        {
            _dragId = id;
            e.Data.SetText(id);
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        row.DropCompleted += (_, _) => _dragId = null;
        return row;
    }

    private static bool IsInside(DependencyObject? e, DependencyObject ancestor)
    {
        for (; e is not null; e = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(e))
            if (e == ancestor) return true;
        return false;
    }

    private async Task AddAsync()
    {
        var title = _addBox.Text.Trim();
        if (title.Length == 0) return;
        var r = await Desk.Send("/api/tasks", new JsonObject { ["title"] = title }, "Add to-do", "Added.");
        if (!r.Accepted) return;
        _addBox.Text = "";
        await LoadListAsync();
        if (r.Body?["row"] is { } row && Str(row, "id") is { } id) { _selectedId = id; ShowDetail(r.Body); }
    }

    // ---- Detail pane --------------------------------------------------------------------------------

    private async Task LoadDetailAsync(string id)
    {
        try { ShowDetail(await Client.GetJsonAsync($"/api/tasks/{id}")); }
        catch (InvalidOperationException) { CloseDetail(); }
    }

    private void CloseDetail()
    {
        _selectedId = null;

        _pane.Visibility = Visibility.Collapsed;
        _paneColumn.Width = new GridLength(0);
        if (_mode == "Week") _ = LoadListAsync();
    }

    /// <summary>Runs one task action; the kiosk answers with the updated task, shown right away.</summary>
    private async Task ActAsync(string id, string action, string label, JsonObject? extra = null, string? done = null)
    {
        var body = extra ?? new JsonObject();
        body["action"] = action;
        var r = await Desk.Send($"/api/tasks/{id}/action", body, label, done);
        if (!r.Accepted) return;
        if (r.Ok && r.Body?["row"] is not null && id == _selectedId) ShowDetail(r.Body);
        await LoadListAsync();
    }

    private void ShowDetail(JsonNode? d)
    {

        if (d?["row"] is not { } t) { CloseDetail(); return; }
        var id = Str(t, "id") ?? "";
        _selectedId = id;
        _pane.Visibility = Visibility.Visible;
        _paneColumn.Width = new GridLength(480);
        var c = _paneContent;
        c.Children.Clear();

        // Header: title + close
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Heading(Str(t, "title") ?? "", 22));
        var close = Btn("", CloseDetail, glyph: "");
        close.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        c.Children.Add(head);

        var done = Str(t, "status") == "Done";
        var meta = new List<string> { $"{Str(t, "priority")} priority" };
        meta.Add(Str(t, "dateLabel") is { } dl ? (Flag(t, "hard") ? "Hard deadline " : "Target ") + dl + (Flag(t, "overdue") ? " (overdue)" : "") : "No date");
        if (done) meta.Add("Done");
        c.Children.Add(new TextBlock { Text = string.Join(" · ", meta), Foreground = Res(Flag(t, "overdue") ? "AlertBrush" : "MutedText"), TextWrapping = TextWrapping.Wrap });

        if (Str(d, "link") is { } link && (link.StartsWith("https://") || link.StartsWith("http://")))
            c.Children.Add(Link("↗ Open item" + (Str(d, "linkLabel") is { Length: > 0 } ll ? $" ({ll})" : ""), link));
        if (Str(d, "details") is { Length: > 0 } details) c.Children.Add(Body(details));

        // Main actions
        c.Children.Add(Actions(
            done ? Btn("Reopen", () => ActAsync(id, "reopen", "Reopen")) : Btn("Mark done", () => ActAsync(id, "done", "Done"), glyph: "", background: "TileEmerald"),
            Btn("Take a pass", async () =>
            {
                var r = await Desk.Send($"/api/tasks/{id}/action", new JsonObject { ["action"] = "take_pass" }, "Take a pass");
                if (r.Ok) Desk.Say("SideCar is taking a pass at it; the draft shows up here when it's done.");
            }, glyph: ""),
            Btn("Edit", () => EditAsync(d), glyph: ""),
            Str(t, "date") is not null ? Btn("Drop date", () => ActAsync(id, "drop_date", "Drop date")) : (UIElement)new Border()));

        var help = new ToggleSwitch { Header = "Let the assistant help", IsOn = Flag(t, "help") };
        help.Toggled += async (_, _) => await ActAsync(id, help.IsOn ? "help_on" : "help_off", "Assistant help");
        c.Children.Add(help);

        // Overdue decision / paused rolling
        if (Flag(d, "needsDecision"))
        {
            c.Children.Add(Card(Stack(6,
                Body(Flag(d, "rolloverPaused") ? "Overdue, and automatic moves are paused. What should happen?"
                    : $"Overdue, and it's already moved {Int(d, "rolloverCount")} times. What should happen?"),
                Muted("Pick a date with Edit, or:"),
                Actions(Btn("Drop the date", () => ActAsync(id, "drop_date", "Drop date")), Btn("Mark done", () => ActAsync(id, "done", "Done")))), "TileCrimson"));
        }
        else if (Flag(d, "rolloverPaused"))
            c.Children.Add(Actions(Btn("Resume automatic moves", () => ActAsync(id, "resume", "Resume"))));

        // Question from the assistant
        if (Str(d, "question") is { Length: > 0 } q)
        {
            var answer = new TextBox { PlaceholderText = "Your answer", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
            c.Children.Add(Card(Stack(8, Body($"Assistant asks: {q}"), answer,
                Actions(Btn("Send answer", async () =>
                {
                    if (answer.Text.Trim().Length == 0) return;
                    await ActAsync(id, "note", "Answer", new JsonObject { ["text"] = answer.Text.Trim() });
                }, accent: true))), "TileAmber"));
        }

        // Deliverable
        var deliverable = d?["deliverable"];
        c.Children.Add(Muted(deliverable is null ? "Deliverable (none yet)"
            : $"Deliverable v{Int(deliverable, "number")} · by {(Str(deliverable, "author") == "User" ? "you" : "the assistant")} · {Str(deliverable, "at")}"));
        if (deliverable is not null) c.Children.Add(Card(Body(Str(deliverable, "content") ?? "")));
        c.Children.Add(Actions(
            Btn(deliverable is null ? "Write one myself" : "Edit deliverable", async () =>
            {
                var text = await Desk.AskTextAsync("Deliverable", "Write it here", Str(deliverable, "content") ?? "", multiline: true, ok: "Save");
                if (text is not null) await ActAsync(id, "deliverable", "Save deliverable", new JsonObject { ["content"] = text });
            }),
            deliverable is not null ? Btn("Copy", () =>
            {
                var dp = new DataPackage();
                dp.SetText(Str(deliverable, "content") ?? "");
                Clipboard.SetContent(dp);
                Desk.Say("Copied.");
            }, glyph: "") : (UIElement)new Border()));
        if (Str(d, "pendingRevision") is { Length: > 0 } rev)
        {
            c.Children.Add(Card(Stack(8,
                Body("The assistant suggested a revision (yours is kept until you choose):"),
                Card(Body(rev)),
                Actions(Btn("Accept", () => ActAsync(id, "accept", "Accept revision"), background: "TileEmerald"),
                        Btn("Dismiss", () => ActAsync(id, "dismiss", "Dismiss revision")))), "TileAmber"));
        }

        // Notes and history
        c.Children.Add(Muted("Notes and activity"));
        var note = new TextBox { PlaceholderText = "Add a note", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60 };
        c.Children.Add(note);
        c.Children.Add(Actions(Btn("Add note", async () =>
        {
            if (note.Text.Trim().Length == 0) return;
            await ActAsync(id, "note", "Note", new JsonObject { ["text"] = note.Text.Trim() });
        })));
        foreach (var h in Arr(d, "history"))
        {
            var who = Str(h, "author") switch { "User" => "You", "Assistant" => "Assistant", _ => "SideCar" };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = $"{Str(h, "at")} · {who}: {Str(h, "text")}", FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = Str(h, "kind") == "Activity" ? Res("MutedText") : Ui.Text,
            });
            if (Flag(h, "canUndo") && Str(h, "id") is { } entry)
            {
                var undo = Btn("Undo", () => ActAsync(id, "undo", "Undo", new JsonObject { ["entryId"] = entry }));
                Grid.SetColumn(undo, 1);
                row.Children.Add(undo);
            }
            c.Children.Add(row);
        }
    }

    /// <summary>Edit title, details, priority, date and deadline kind (one "edit" action, version-checked).</summary>
    private async Task EditAsync(JsonNode? d)
    {
        if (d?["row"] is not { } t || Str(t, "id") is not { } id) return;
        var title = new TextBox { Header = "Title", Text = Str(t, "title") ?? "" };
        var details = new TextBox { Header = "Details", Text = Str(d, "details") ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 120 };
        var priority = new ComboBox { Header = "Priority", ItemsSource = new[] { "High", "Medium", "Low" }, SelectedItem = Str(t, "priority") ?? "Medium", MinWidth = 160 };
        var date = new CalendarDatePicker { Header = "Date", PlaceholderText = "No date", MinWidth = 200 };
        if (DateTime.TryParse(Str(t, "date"), out var current)) date.Date = current;
        var hard = new CheckBox { Content = "Hard deadline (never moves on its own)", IsChecked = Flag(t, "hard") };
        var clear = new CheckBox { Content = "No date" , IsChecked = Str(t, "date") is null };
        clear.Checked += (_, _) => date.IsEnabled = false;
        clear.Unchecked += (_, _) => date.IsEnabled = true;
        date.IsEnabled = clear.IsChecked != true;

        var dialog = new ContentDialog
        {
            Title = "Edit to-do", PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            XamlRoot = View.XamlRoot,
            Content = new ScrollViewer { Content = Stack(12, title, details, Row(priority, date), clear, hard), MaxHeight = 560 },
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var body = new JsonObject
        {
            ["expectedVersion"] = Int(d, "version"),
            ["title"] = title.Text.Trim(),
            ["details"] = details.Text,
            ["priority"] = priority.SelectedItem as string ?? "Medium",
            ["hardDeadline"] = hard.IsChecked == true,
        };
        if (clear.IsChecked == true) body["clearDate"] = true;
        else if (date.Date is { } picked) body["date"] = picked.ToString("yyyy-MM-dd");
        await ActAsync(id, "edit", "Edit", body, "Saved.");
    }
}
