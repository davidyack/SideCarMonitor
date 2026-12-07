using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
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

        // A to-do added while the kiosk was out of reach shows as "waiting to send"; reload once the outbox delivers it.
        Client.Sent += (item, _) =>
        {
            if (item.Path is not ("/api/tasks" or "/api/tasks/order")) return;
            left.DispatcherQueue.TryEnqueue(async () =>
            {
                if (left.XamlRoot is null) return; // not on screen: the next visit loads anyway
                try { await LoadListAsync(); } catch { }
            });
        };

        // Like the phone: the box adds to today, and stays ready for the next one. Ctrl+N jumps to it.
        _addBox = new TextBox { PlaceholderText = "Add a to-do for today", MinWidth = 240 };
        _addBox.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = AddAsync(); } };
        ToolTipService.SetToolTip(_addBox, "Ctrl+N");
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
        var listArea = BuildListArea(Stack(12, _briefHost, _list));
        Grid.SetRow((FrameworkElement)listArea, 1);
        left.Children.Add(listArea);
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

        var newTodo = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.N, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        newTodo.Invoked += (_, e) => { e.Handled = true; _addBox.Focus(FocusState.Keyboard); };
        root.KeyboardAccelerators.Add(newTodo);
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

    private int _loadSeq;

    private async Task LoadListAsync()
    {
        // Loads can overlap (the minute refresh, an add's reload): only the newest one draws, so an older answer
        // that arrives late can't hide a to-do that was just added.
        var seq = ++_loadSeq;
        _weekNav.Visibility = _mode == "Week" ? Visibility.Visible : Visibility.Collapsed;
        var tasks = await Client.GetJsonAsync("/api/tasks");
        if (seq != _loadSeq) return;
        DrawBrief(tasks);
        if (_mode == "Week")
        {
            var week = await Client.GetJsonAsync("/api/tasks/week" + (_weekStart is null ? "" : $"?start={_weekStart}"));
            // Late in the week, the coming days are in next week: load it too so they're always drop targets.
            JsonNode? next = null;
            var ahead = Arr(week, "days").Count(d => !Flag(d, "isPast"));
            if (ahead is > 0 and < 7 && DateOnly.TryParse(Str(week, "weekStart"), out var monday))
                next = await Client.GetJsonAsync($"/api/tasks/week?start={monday.AddDays(7):yyyy-MM-dd}");
            if (seq != _loadSeq) return;
            DrawWeek(week, next);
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

    // ---- Weekly plan, dragged like the phone ---------------------------------------------------
    //
    // One list of days: today first, then overdue, the rest of the week, No day yet, and the days already past.
    // Press a to-do and move the mouse: every day collapses to its header so any day is in reach; hold over a day
    // for a moment and it opens, with a blue line where the to-do will land. Dropping on a closed day puts it
    // last; No day yet clears its date. Past days and Earlier don't take drops. The list scrolls near the edges.

    private sealed class DaySection
    {
        public required string Key;            // yyyy-MM-dd, "" = No day yet, "earlier"
        public required bool Accepts;
        public required string Title;
        public required Border Card;
        public required StackPanel Rows;
        public required TextBlock Count;
        public required List<JsonNode?> Tasks;
    }

    private readonly List<DaySection> _sections = [];
    private string? _todayKey;           // the kiosk's today (its clock can be past midnight before this PC's)
    private string TodayKey => _todayKey ?? DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd");
    private Grid _listArea = null!;
    private ScrollViewer _scroll = null!;
    private Canvas _overlay = null!;
    private TextBlock _hint = null!;

    // The press, and the drag once the mouse has moved far enough.
    private string? _pressId;
    private Border? _pressRow;
    private bool _pressDraggable;
    private Windows.Foundation.Point _pressAt, _grab, _pointer;
    private bool _dragging;
    private DaySection? _hover;
    private DateTime _hoverSince;
    private string? _expanded;
    private Border? _floater;
    private readonly Border _dropLine = new() { Height = 3, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 2, 0, 2) };
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dragTimer;

    private UIElement BuildListArea(UIElement content)
    {
        _scroll = new ScrollViewer { Content = content, Padding = new Thickness(0, 0, 8, 0) };
        _overlay = new Canvas { IsHitTestVisible = false };
        _listArea = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _listArea.Children.Add(_scroll);
        _listArea.Children.Add(_overlay);
        _listArea.PointerMoved += ListPointerMoved;
        _listArea.PointerReleased += ListPointerReleased;
        _listArea.PointerCaptureLost += (_, _) => { if (_pressId is not null) EndPress(drop: false); };
        _listArea.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Escape && _dragging) EndPress(drop: false); };
        _dropLine.Background = Res("AccentText");
        return _listArea;
    }

    private void DrawWeek(JsonNode? w, JsonNode? next = null)
    {
        _list.Children.Clear();
        _sections.Clear();
        if (w is null) { _list.Children.Add(Muted("Loading…")); return; }
        _weekLabel.Text = Str(w, "weekLabel") ?? "";

        _hint = Muted("Drag a to-do to move it: days fold up while you drag; hold over a day to open it and drop it in place. Click one for details.", 13);
        _list.Children.Add(_hint);

        var days = Arr(w, "days").ToList();
        var ahead = days.Where(d => !Flag(d, "isPast")).ToList();
        var past = days.Where(d => Flag(d, "isPast")).ToList();
        string DayTitle(JsonNode? d) => Flag(d, "isToday") ? $"Today · {Str(d, "label")} {Str(d, "shortLabel")}" : $"{Str(d, "label")} · {Str(d, "shortLabel")}";

        if (ahead.FirstOrDefault(d => Flag(d, "isToday")) is { } today)
        {
            _todayKey = Str(today, "date");
            AddSection(Str(today, "date")!, true, DayTitle(today), Arr(today, "tasks").ToList(), "Drop a to-do here", "TileEmerald");
        }
        // Days already gone aren't shown (the plan looks ahead: Wednesday means next Wednesday once it's past);
        // anything still open on one (the midnight roll normally moves it) is listed as overdue.
        if (Arr(w, "earlier").Concat(past.SelectMany(d => Arr(d, "tasks"))).ToList() is { Count: > 0 } earlier)
            AddSection("earlier", false, "Earlier (overdue)", earlier, "", "TileCrimson");
        foreach (var d in ahead.Where(d => !Flag(d, "isToday")))
            AddSection(Str(d, "date")!, true, DayTitle(d), Arr(d, "tasks").ToList(), "Drop a to-do here", null);
        // The coming days from next week, so there's always a full week ahead to drop into.
        var coming = Arr(next, "days").Take(7 - ahead.Count).ToList();
        if (coming.Count > 0)
        {
            _list.Children.Add(new TextBlock { Text = $"Next week · {Str(next, "weekLabel")}", Foreground = Res("MutedText"), Margin = new Thickness(0, 8, 0, 0) });
            foreach (var d in coming)
                AddSection(Str(d, "date")!, true, DayTitle(d), Arr(d, "tasks").ToList(), "Drop a to-do here", null);
        }
        AddSection("", true, "No day yet", Arr(w, "noDay").ToList(), "Drop here to clear a to-do's day", null);
    }

    private void AddSection(string key, bool accepts, string title, List<JsonNode?> tasks, string emptyText, string? accent)
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16,
            Foreground = accent is null ? Ui.Text : Res(accent == "TileEmerald" ? "OkBrush" : "AlertBrush"),
        });
        var count = new TextBlock
        {
            Text = tasks.Count == 0 ? "Empty" : $"{tasks.Count} to-do{(tasks.Count == 1 ? "" : "s")}",
            Foreground = Res("MutedText"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(count, 1);
        header.Children.Add(count);

        TextBox? dayBox = null;
        if (accepts && _mode == "Week")
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var plus = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 13 }, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(8, -4, 0, -4),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(plus, key.Length == 0 ? "Add a to-do with no day" : $"Add a to-do to {title}");
            Grid.SetColumn(plus, 2);
            header.Children.Add(plus);
            dayBox = new TextBox { PlaceholderText = $"Add to {title.Split(" · ")[0]}… (Enter to add, Esc to close)", Visibility = Visibility.Collapsed };
            var box = dayBox;
            plus.Click += (_, _) => { box.Visibility = Visibility.Visible; box.Focus(FocusState.Programmatic); };
            box.KeyDown += async (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Escape) { e.Handled = true; box.Text = ""; box.Visibility = Visibility.Collapsed; }
                else if (e.Key == Windows.System.VirtualKey.Enter && box.Text.Trim() is { Length: > 0 } t)
                {
                    e.Handled = true;
                    box.IsEnabled = false;
                    try { if (await AddToDayAsync(t, key, title)) box.Text = ""; }
                    finally { box.IsEnabled = true; }
                }
            };
            box.LostFocus += (_, _) => { if (box.Text.Trim().Length == 0) box.Visibility = Visibility.Collapsed; };
        }

        var rows = new StackPanel { Spacing = 4 };
        foreach (var t in tasks) rows.Children.Add(TaskRow(t, key, draggable: accepts || key == "earlier"));
        if (tasks.Count == 0 && emptyText.Length > 0) rows.Children.Add(Muted(emptyText, 13));

        var card = Card(dayBox is null ? Stack(8, header, rows) : Stack(8, header, dayBox, rows));
        if (accent is not null) { card.BorderBrush = Res(accent); card.BorderThickness = new Thickness(1, 1, 1, 1); }
        _list.Children.Add(card);
        _sections.Add(new DaySection { Key = key, Accepts = accepts, Title = title, Card = card, Rows = rows, Count = count, Tasks = tasks });
    }

    // ---- Pointer handling: press on a row, capture on the list, drag after a few pixels ----

    private void RowPointerPressed(Border row, string id, bool draggable, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(_overlay);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _pressId = id;
        _pressRow = row;
        _pressDraggable = draggable && _mode == "Week";
        _pressAt = _pointer = pt.Position;
        _grab = e.GetCurrentPoint(row).Position;
        _listArea.CapturePointer(e.Pointer); // the list owns the drag, so rows can fold away under it
        e.Handled = true;
    }

    private void ListPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressId is null) return;
        _pointer = e.GetCurrentPoint(_overlay).Position;
        if (!_dragging)
        {
            if (!_pressDraggable || Math.Abs(_pointer.X - _pressAt.X) + Math.Abs(_pointer.Y - _pressAt.Y) < 6) return;
            StartDrag();
        }
        UpdateDrag();
    }

    private async void ListPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pressId is not { } id) return;
        if (_dragging) { EndPress(drop: true); return; }
        EndPress(drop: false);
        // A click: open the to-do.
        _selectedId = id;
        await LoadDetailAsync(id);
        if (_mode == "Week") await LoadListAsync(); // redraw the highlight
    }

    private void StartDrag()
    {
        _dragging = true;
        _expanded = null; // every day folds, the one you started in too, so all of them are in reach (like the phone)
        _hover = null;
        var title = (_pressRow?.Child as Grid)?.Children.OfType<StackPanel>().FirstOrDefault()?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
        _floater = new Border
        {
            Background = Res("TileCobalt"), CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10),
            Width = Math.Max(240, (_pressRow?.ActualWidth ?? 400) - 20), Opacity = 0.95,
            Child = Row(new FontIcon { Glyph = "", FontSize = 14, Foreground = White },
                        new TextBlock { Text = title, Foreground = White, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis }),
        };
        _overlay.Children.Add(_floater);
        _scroll.ChangeView(null, 0, null, disableAnimation: true); // folded, the whole week fits: start from the top
        _hint.Text = "Hold over a day to open it, then drop where it belongs. Let go outside the list to cancel.";
        ApplyFold();
        _dragTimer ??= Desk.Ui.CreateTimer();
        _dragTimer.Interval = TimeSpan.FromMilliseconds(30);
        _dragTimer.Tick -= DragTick;
        _dragTimer.Tick += DragTick;
        _dragTimer.Start();
    }

    private void UpdateDrag()
    {
        if (_floater is null) return;
        Canvas.SetLeft(_floater, Math.Max(0, _pointer.X - Math.Min(_grab.X, _floater.Width - 20)));
        Canvas.SetTop(_floater, _pointer.Y - _grab.Y);
        var hover = _sections.FirstOrDefault(s => BoundsOf(s.Card).Contains(_pointer));
        if (hover != _hover)
        {
            if (_hover is not null) _hover.Card.Background = Res("PanelBackground");
            _hover = hover;
            _hoverSince = DateTime.Now;
            if (hover is { Accepts: true }) hover.Card.Background = Res("PanelBorder");
        }
        PlaceDropLine();
    }

    private void DragTick(object? sender, object e)
    {
        if (!_dragging) { _dragTimer?.Stop(); return; }
        // Hold over a closed day for a moment: open it.
        if (_hover is { Accepts: true } h && h.Key != _expanded && DateTime.Now - _hoverSince > TimeSpan.FromMilliseconds(350))
        {
            _expanded = h.Key;
            ApplyFold();
            _scroll.UpdateLayout();
            UpdateDrag();
        }
        // Scroll near the top or bottom edge.
        const double edge = 60;
        var step = _pointer.Y < edge ? -18 : _pointer.Y > _overlay.ActualHeight - edge ? 18 : 0;
        if (step != 0)
        {
            _scroll.ChangeView(null, Math.Clamp(_scroll.VerticalOffset + step, 0, _scroll.ScrollableHeight), null, disableAnimation: true);
            UpdateDrag();
        }
    }

    /// <summary>While dragging, every day but the open one shows just its header and count.</summary>
    private void ApplyFold()
    {
        _briefHost.Visibility = _dragging ? Visibility.Collapsed : Visibility.Visible;
        foreach (var s in _sections)
        {
            var open = !_dragging || s.Key == _expanded;
            s.Rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            s.Count.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
            s.Card.Padding = open ? new Thickness(16, 12, 16, 12) : new Thickness(16, 8, 16, 8);
            s.Card.Opacity = _dragging && !s.Accepts ? 0.5 : 1;
            foreach (var r in s.Rows.Children.OfType<Border>().Where(r => r.Tag is string))
                r.Opacity = _dragging && (string)r.Tag == _pressId ? 0.3 : 1;
        }
    }

    /// <summary>Where the to-do would land in the open day under the mouse: before the first row whose middle is below it.</summary>
    private int InsertIndex(DaySection s) =>
        s.Key != _expanded ? OthersIn(s).Count
            : s.Rows.Children.OfType<Border>().Count(r => r.Tag is string id && id != _pressId && CenterY(r) < _pointer.Y);

    private List<string> OthersIn(DaySection s) =>
        s.Tasks.Select(t => Str(t, "id") ?? "").Where(id => id.Length > 0 && id != _pressId).ToList();

    private void PlaceDropLine()
    {
        (_dropLine.Parent as Panel)?.Children.Remove(_dropLine);
        if (_hover is not { Accepts: true } h || h.Key != _expanded) return;
        var index = InsertIndex(h);
        var rows = h.Rows.Children.OfType<Border>().Where(r => r.Tag is string id && id != _pressId).ToList();
        var at = index < rows.Count ? h.Rows.Children.IndexOf(rows[index]) : h.Rows.Children.Count;
        h.Rows.Children.Insert(at, _dropLine);
    }

    private async void EndPress(bool drop)
    {
        var id = _pressId;
        var target = _hover;
        var index = target is { Accepts: true } t ? InsertIndex(t) : -1;
        _pressId = null;
        _pressRow = null;
        var wasDragging = _dragging;
        _dragging = false;
        _dragTimer?.Stop();
        (_dropLine.Parent as Panel)?.Children.Remove(_dropLine);
        if (_floater is not null) { _overlay.Children.Remove(_floater); _floater = null; }
        if (_hover is not null) _hover.Card.Background = Res("PanelBackground");
        _hover = null;
        _expanded = null;
        _listArea.ReleasePointerCaptures();
        if (!wasDragging) return;
        ApplyFold();
        _hint.Text = "Drag a to-do to move it: days fold up while you drag; hold over a day to open it and drop it in place. Click one for details.";
        if (!drop || id is null || target is not { Accepts: true }) return;

        var order = OthersIn(target);
        order.Insert(Math.Clamp(index, 0, order.Count), id);
        var before = target.Tasks.Select(x => Str(x, "id") ?? "").ToList();
        if (order.SequenceEqual(before)) return;
        var body = new JsonObject { ["ids"] = new JsonArray(order.Select(x => (JsonNode)x!).ToArray()) };
        if (target.Key.Length > 0) body["date"] = target.Key; // no date = No day yet (clears the day)
        var moved = SectionOf(id) != target;
        if ((await Desk.Send("/api/tasks/order", body, moved ? $"Move to {target.Title}" : "Reorder")).Accepted) await LoadListAsync();
    }

    private DaySection? SectionOf(string id) => _sections.FirstOrDefault(s => s.Tasks.Any(t => Str(t, "id") == id));

    private Windows.Foundation.Rect BoundsOf(FrameworkElement e) =>
        e.TransformToVisual(_overlay).TransformBounds(new Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));

    private double CenterY(FrameworkElement e) => BoundsOf(e) is var b ? b.Y + b.Height / 2 : 0;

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
        if (Flag(t, "sidecarWorking")) flags.Add("SideCar working…");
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
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = Str(t, "title") ?? "", TextWrapping = TextWrapping.Wrap, FontSize = 14 });
        if (flags.Length > 0)
            text.Children.Add(new TextBlock
            {
                Text = flags, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                Foreground = Res(Flag(t, "needsMe") || Str(t, "missedDeadline") is not null ? "WarnBrush" : "MutedText"),
            });
        if (done) text.Opacity = 0.6;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var row = new Border
        {
            Child = grid, Tag = id, Padding = new Thickness(4, 6, 6, 6), CornerRadius = new CornerRadius(4),
            Background = Res(id == _selectedId ? "PanelBorder" : "PanelBackground"),
        };
        row.PointerEntered += (_, _) => { if (id != _selectedId && !_dragging) row.Background = Res("PanelBorder"); };
        row.PointerExited += (_, _) => { if (id != _selectedId) row.Background = Res("PanelBackground"); };
        row.PointerPressed += (_, e) => RowPointerPressed(row, id, draggable && !done, e);
        return row;
    }

    private async Task AddAsync()
    {
        var title = _addBox.Text.Trim();
        if (title.Length == 0) return;
        _addBox.IsEnabled = false;
        try
        {
            if (!await AddToDayAsync(title, TodayKey, "Today")) return;
            _addBox.Text = "";
        }
        finally { _addBox.IsEnabled = true; _addBox.Focus(FocusState.Programmatic); }
    }

    /// <summary>Adds a to-do to a day ("" = No day yet). The gateway adds to today; another day is a follow-up
    /// move with the day's order (the new one last), the same call a drag makes.</summary>
    private async Task<bool> AddToDayAsync(string title, string day, string dayTitle)
    {
        var today = TodayKey;
        var label = day.Length == 0 ? "No day yet" : day == today ? "Today" : dayTitle.Split(" · ")[0];
        var r = await Desk.Send("/api/tasks", new JsonObject { ["title"] = title, ["pinToday"] = day.Length > 0 },
            "Add to-do", day == today ? "Added to today." : null);
        if (!r.Accepted) return false;
        if (r.Queued)
        {
            // Waiting in the outbox: show it now (a reload would only find the saved list without it); it lands on
            // today, or No day yet. The list reloads when the outbox gets it through (Client.Sent).
            ShowAdded(day.Length == 0 ? "" : today, null, title);
            if (day.Length > 0 && day != today) Desk.Say($"Saved for when the kiosk is back; it will land on today, so drag it to {label} then.");
            return true;
        }
        ShowAdded(day, r.Body?["row"], title); // right away; the reload below confirms it
        if (day.Length > 0 && day != today)
        {
            if (r.Body?["row"] is { } row && Str(row, "id") is { } id)
            {
                var ids = (_sections.FirstOrDefault(s => s.Key == day)?.Tasks ?? []).Select(x => Str(x, "id") ?? "").Where(x => x.Length > 0).Append(id).Distinct();
                await Desk.Send("/api/tasks/order", new JsonObject { ["date"] = day, ["ids"] = new JsonArray(ids.Select(x => (JsonNode)x!).ToArray()) },
                    $"Move to {label}", $"Added to {label}.");
            }
        }
        else if (day.Length == 0) Desk.Say("Added to No day yet.");
        try { await LoadListAsync(); }
        catch (Exception ex) when (ex is Services.KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException or HttpRequestException) { }
        return true;
    }

    /// <summary>Puts a just-added to-do at the end of its day (or a "waiting to send" line when it's still in the outbox).</summary>
    private void ShowAdded(string day, JsonNode? row, string title)
    {
        if (_mode != "Week" || _sections.FirstOrDefault(x => x.Key == day) is not { } section) return;
        if (section.Tasks.Count == 0) section.Rows.Children.Clear(); // the "Drop a to-do here" line
        if (row is not null && Str(row, "id") is { } id)
        {
            if (section.Tasks.Any(t => Str(t, "id") == id)) return;
            section.Tasks.Add(row);
            section.Rows.Children.Add(TaskRow(row, day, draggable: true));
        }
        else
            section.Rows.Children.Add(new TextBlock
            {
                Text = $"{title}  ·  waiting to send", FontSize = 14, TextWrapping = TextWrapping.Wrap, Opacity = 0.7, Margin = new Thickness(32, 4, 0, 4),
            });
        section.Count.Text = $"{section.Rows.Children.Count} to-do{(section.Rows.Children.Count == 1 ? "" : "s")}";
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

        // SideCar is on one of your @SideCar notes: say so, and look again shortly for its reply.
        if (Flag(t, "sidecarWorking"))
        {
            c.Children.Add(Card(Body("SideCar is working on your @SideCar note…"), "TileMauve"));
            PollWhileWorking(id);
        }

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
        var note = new TextBox
        {
            PlaceholderText = "Add a note (type @SideCar to have SideCar work on it)", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60,
        };
        c.Children.Add(note);
        // Typing "@" offers the mention; picking it asks SideCar to work on this to-do when the note is added.
        var chip = Btn("@SideCar · ask SideCar to work on this", () =>
        {
            var (text, at) = SideCarTasks.TodoMentions.Insert(note.Text, note.SelectionStart);
            note.Text = text;
            note.SelectionStart = at;
            note.Focus(FocusState.Programmatic);
        }, background: "TileMauve");
        chip.Visibility = Visibility.Collapsed;
        note.TextChanged += (_, _) => chip.Visibility =
            SideCarTasks.TodoMentions.PartialAt(note.Text, note.SelectionStart) is null ? Visibility.Collapsed : Visibility.Visible;
        note.KeyDown += (_, e) =>
        {
            // Tab or Enter picks the suggestion while it shows.
            if (chip.Visibility != Visibility.Visible || e.Key is not (Windows.System.VirtualKey.Tab or Windows.System.VirtualKey.Enter)) return;
            var (text, at) = SideCarTasks.TodoMentions.Insert(note.Text, note.SelectionStart);
            note.Text = text;
            note.SelectionStart = at;
            e.Handled = true;
        };
        c.Children.Add(chip);
        c.Children.Add(Actions(Btn("Add note", async () =>
        {
            if (note.Text.Trim().Length == 0) return;
            var mention = SideCarTasks.TodoMentions.HasMention(note.Text);
            await ActAsync(id, "note", "Note", new JsonObject { ["text"] = note.Text.Trim() },
                done: mention ? "Note added. SideCar is working on your @SideCar note." : null);
        })));
        foreach (var h in Arr(d, "history"))
        {
            var reply = Str(h, "replyTo") is not null;
            var who = Str(h, "author") switch { "User" => "You", "Assistant" => reply ? "SideCar (reply to your @SideCar note)" : "Assistant", _ => "SideCar" };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var line = new TextBlock
            {
                FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Foreground = Str(h, "kind") == "Activity" ? Res("MutedText") : Ui.Text,
            };
            line.Inlines.Add(new Run { Text = $"{Str(h, "at")} · " });
            line.Inlines.Add(new Run { Text = who, FontWeight = reply ? FontWeights.SemiBold : FontWeights.Normal });
            line.Inlines.Add(new Run { Text = ": " });
            AddMentionRuns(line.Inlines, Str(h, "text") ?? "");
            if (Str(h, "mention") switch
                {
                    SideCarTasks.TodoMentions.Queued => "  · SideCar will start shortly",
                    SideCarTasks.TodoMentions.Working => "  · SideCar is working on it…",
                    SideCarTasks.TodoMentions.Failed => "  · SideCar couldn't finish",
                    _ => null,
                } is { } state)
                line.Inlines.Add(new Run { Text = state, Foreground = Res("MutedText") });
            // SideCar's replies to your @SideCar notes get a mauve edge.
            row.Children.Add(!reply ? line : new Border
            {
                BorderBrush = Res("TileMauve"), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(8, 0, 0, 0), Child = line,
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

    /// <summary>Note text with every "@SideCar" in the accent colour.</summary>
    private static void AddMentionRuns(InlineCollection inlines, string text)
    {
        var at = 0;
        foreach (var (index, length) in SideCarTasks.TodoMentions.Spans(text))
        {
            if (index > at) inlines.Add(new Run { Text = text[at..index] });
            inlines.Add(new Run { Text = text.Substring(index, length), Foreground = Res("AccentText"), FontWeight = FontWeights.SemiBold });
            at = index + length;
        }
        if (at < text.Length) inlines.Add(new Run { Text = text[at..] });
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _workingTimer;

    /// <summary>While SideCar works on an @SideCar note, reload the open to-do every 10 s until its reply is in.</summary>
    private void PollWhileWorking(string id)
    {
        _workingTimer ??= Desk.Ui.CreateTimer();
        _workingTimer.Interval = TimeSpan.FromSeconds(10);
        _workingTimer.IsRepeating = false;
        _workingTimer.Tick -= WorkingTick;
        _workingTimer.Tick += WorkingTick;
        _workingTimer.Stop();
        _workingTimer.Start();
    }

    private void WorkingTick(object? sender, object e)
    {
        if (_selectedId is { } id && View.XamlRoot is not null) _ = LoadDetailAsync(id);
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
        if (await dialog.ShowOneAsync() != ContentDialogResult.Primary) return;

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
