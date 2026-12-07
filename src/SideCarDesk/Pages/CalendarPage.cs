using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The clock tile's page (the phone's Day view): one day from both calendars with previous / today / next,
/// Join and Open, Add appointment / Block time, meeting prep notes, the latest brief (Play / Dismiss / Make one
/// now), and reminders with Done / Snooze / To-do / Cancel.
/// </summary>
public sealed class CalendarPage(Desk desk) : DeskPage(desk)
{
    private readonly StackPanel _root = new() { Margin = new Thickness(24, 8, 24, 24), Spacing = 14, MaxWidth = 1100 };
    private readonly TextBlock _dayLabel = Heading("", 22);
    private readonly StackPanel _brief = new() { Spacing = 8 };
    private readonly StackPanel _day = new() { Spacing = 8 };
    private readonly StackPanel _prep = new() { Spacing = 8 };
    private readonly StackPanel _reminders = new() { Spacing = 8 };
    private DateTime _date = DateTime.Today;
    private List<string> _calendars = [];

    public override string Title => "Calendar";

    protected override UIElement Build()
    {
        var nav = new Grid { ColumnSpacing = 8 };
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nav.ColumnDefinitions.Add(new ColumnDefinition());
        nav.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var move = Row(
            Btn("", () => Go(_date.AddDays(-1)), ""),
            Btn("Today", () => Go(DateTime.Today)),
            Btn("", () => Go(_date.AddDays(1)), ""));
        nav.Children.Add(move);
        _dayLabel.VerticalAlignment = VerticalAlignment.Center;
        _dayLabel.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(_dayLabel, 1);
        nav.Children.Add(_dayLabel);
        var add = Row(
            Btn("Add appointment", () => AddAsync(block: false), "", accent: true),
            Btn("Block time", () => AddAsync(block: true), ""));
        Grid.SetColumn(add, 2);
        nav.Children.Add(add);

        _root.Children.Add(_brief);
        _root.Children.Add(nav);
        _root.Children.Add(_day);
        _root.Children.Add(_prep);
        _root.Children.Add(_reminders);
        return new ScrollViewer { Content = _root };
    }

    private async Task Go(DateTime date)
    {
        _date = date.Date;
        await LoadDayAsync();
    }

    public override async Task LoadAsync()
    {
        await Task.WhenAll(LoadDayAsync(), LoadBriefAsync(), LoadPrepAsync(), LoadRemindersAsync());
    }

    // ---- The day ----

    private async Task LoadDayAsync()
    {
        _dayLabel.Text = _date == DateTime.Today ? $"Today · {_date:dddd, MMMM d}" : _date.ToString("dddd, MMMM d");
        var day = await Client.GetJsonAsync($"/api/calendar/day?date={_date:yyyy-MM-dd}");
        _day.Children.Clear();
        if (!Flag(day, "available")) { _day.Children.Add(Muted("Calendars aren't set up on the kiosk.")); return; }
        _calendars = Arr(day, "calendars").Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList();
        if (day?["problems"] is JsonObject problems && problems.Count > 0)
            _day.Children.Add(new TextBlock
            {
                Text = string.Join("  ·  ", problems.Select(p => $"{p.Key}: {p.Value}")), TextWrapping = TextWrapping.Wrap,
                Foreground = Res("WarnBrush"),
            });
        var events = Arr(day, "events").Where(e => e is not null).Select(e => e!)
            .OrderByDescending(e => Flag(e, "allDay")).ThenBy(e => When(e, "start")).ToList();
        if (events.Count == 0) _day.Children.Add(Muted("Nothing on the calendar."));
        foreach (var e in events) _day.Children.Add(EventCard(e));
    }

    private static UIElement EventCard(JsonNode e)
    {
        var now = DateTime.Now;
        var start = When(e, "start");
        var end = When(e, "end");
        var allDay = Flag(e, "allDay");
        var time = allDay ? "All day" : $"{start:h:mm tt} – {end:h:mm tt}";
        var detail = string.Join(" · ", new[]
        {
            Str(e, "calendar"), Str(e, "location"), Str(e, "organizer") is { Length: > 0 } o ? $"by {o}" : null,
            Str(e, "showAs") is { } show && show is not ("busy" or "Busy") ? show : null,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var happening = !allDay && start <= now && end > now;
        grid.Children.Add(new TextBlock { Text = time, Foreground = Res(happening ? "AccentText" : "MutedText"), FontSize = 15 });
        var main = Line(Str(e, "subject") ?? "(no subject)", detail, size: 16);
        Grid.SetColumn(main, 1);
        grid.Children.Add(main);
        var acts = Row();
        if (Str(e, "joinUrl") is { Length: > 0 } join) acts.Children.Add(Btn("Join", () => Desk.OpenUrl(join), "", background: "TileCobalt"));
        if (Str(e, "webLink") is { Length: > 0 } web) acts.Children.Add(Btn("Open", () => Desk.OpenUrl(web), ""));
        Grid.SetColumn(acts, 2);
        grid.Children.Add(acts);
        var card = Card(grid);
        if (end < now) card.Opacity = 0.6;
        return card;
    }

    private async Task AddAsync(bool block)
    {
        if (_calendars.Count == 0) { Desk.Say("No calendars are signed in on the kiosk.", error: true); return; }
        var calendar = new ComboBox { ItemsSource = _calendars, SelectedIndex = 0, Header = "Calendar", MinWidth = 260 };
        var subject = new TextBox { Header = "Subject", Text = block ? "Busy" : "", PlaceholderText = block ? "Busy" : "What is it?" };
        var date = new CalendarDatePicker { Header = "Date", Date = new DateTimeOffset(_date) };
        var startDefault = _date == DateTime.Today ? DateTime.Now.AddMinutes(30 - DateTime.Now.Minute % 30).TimeOfDay : TimeSpan.FromHours(9);
        var time = new TimePicker { Header = "Start", Time = new TimeSpan(startDefault.Hours, startDefault.Minutes, 0), MinuteIncrement = 5 };
        var minutes = new NumberBox { Header = "Minutes", Value = block ? 60 : 30, Minimum = 5, Maximum = 600, SmallChange = 15, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var form = Stack(10, calendar, subject, Row(date, time), minutes);
        var dialog = new ContentDialog
        {
            Title = block ? "Block time" : "Add appointment", Content = form, PrimaryButtonText = "Add", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = View.XamlRoot,
        };
        if (await dialog.ShowOneAsync() != ContentDialogResult.Primary) return;
        var day = (date.Date ?? new DateTimeOffset(_date)).Date;
        var start = day + time.Time;
        var body = new JsonObject
        {
            ["calendar"] = calendar.SelectedItem as string ?? _calendars[0],
            ["subject"] = subject.Text.Trim() is { Length: > 0 } s ? s : "Busy",
            ["start"] = start.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["minutes"] = double.IsNaN(minutes.Value) ? 30 : (int)minutes.Value,
        };
        if ((await Desk.Send("/api/calendar/add", body, block ? "Block time" : "Add appointment", "Added to your calendar.")).Accepted)
        {
            _date = day;
            await LoadDayAsync();
        }
    }

    // ---- Meeting prep ----

    private async Task LoadPrepAsync()
    {
        var meetings = await Client.GetJsonAsync("/api/meetings");
        _prep.Children.Clear();
        var withPrep = Arr(meetings, "meetings").Where(m => Str(m, "prep") is { Length: > 0 }).ToList();
        if (withPrep.Count == 0) return;
        _prep.Children.Add(Heading("Meeting prep", 18));
        foreach (var m in withPrep)
        {
            var panel = Line(Str(m, "subject") ?? "", $"{When(m, "start"):ddd h:mm tt} · {Str(m, "calendar")}", size: 16);
            panel.Children.Add(new TextBlock { Text = Str(m, "prep"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Margin = new Thickness(0, 8, 0, 0) });
            if (Str(m, "joinUrl") is { Length: > 0 } join) panel.Children.Add(Actions(Btn("Join", () => Desk.OpenUrl(join), "", background: "TileCobalt")));
            _prep.Children.Add(Card(panel));
        }
    }

    // ---- The latest brief ----

    private async Task LoadBriefAsync()
    {
        var b = await Client.GetJsonAsync("/api/brief");
        _brief.Children.Clear();
        if (!Flag(b, "available"))
        {
            _brief.Children.Add(Actions(Btn("Make a brief now", MakeBriefAsync, "")));
            return;
        }
        var at = Str(b, "at") ?? "";
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Heading(Str(b, "title") ?? "Brief", 20));
        panel.Children.Add(Muted($"{When(b, "at"):ddd h:mm tt}{(Flag(b, "dismissed") ? " · read" : "")}", 13));
        var text = new TextBlock { Text = Str(b, "text") ?? "", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 15 };
        // Unread: show it all; read: fold it away.
        if (Flag(b, "dismissed"))
            panel.Children.Add(new Expander { Header = "Show the brief", Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        else panel.Children.Add(text);
        var acts = Actions(
            Btn("Play", () => Desk.Player.PlayAsync($"brief:{at}", Str(b, "title") ?? "Brief", () => Client.GetBytesAsync("/api/brief/audio")), "", accent: true),
            Btn("Make a new one", MakeBriefAsync, ""));
        if (!Flag(b, "dismissed"))
        {
            var dismiss = Btn("Dismiss", async () =>
            {
                if ((await Desk.Send("/api/brief/dismiss", null, "Dismiss brief")).Accepted) await LoadBriefAsync();
            }, "");
            dismiss.Margin = new Thickness(0, 0, 8, 6);
            acts.Children.Insert(1, dismiss);
        }
        panel.Children.Add(acts);
        _brief.Children.Add(Card(panel, Flag(b, "dismissed") ? null : "PanelBackground"));
    }

    private async Task MakeBriefAsync()
    {
        await Desk.Send("/api/brief/make", null, "Make a brief", "The assistant is writing a brief; it shows here in a minute or two.");
    }

    // ---- Reminders ----

    private async Task LoadRemindersAsync()
    {
        var r = await Client.GetJsonAsync("/api/reminders");
        _reminders.Children.Clear();
        if (!Flag(r, "available")) return;
        var due = Arr(r, "due").ToList();
        var upcoming = Arr(r, "upcoming").ToList();
        _reminders.Children.Add(Heading("Reminders", 18));
        if (due.Count + upcoming.Count == 0) { _reminders.Children.Add(Muted("No reminders. Ask SideCar to remind you of something.")); return; }
        foreach (var x in due) _reminders.Children.Add(ReminderCard(x!, isDue: true));
        foreach (var x in upcoming) _reminders.Children.Add(ReminderCard(x!, isDue: false));
    }

    private UIElement ReminderCard(JsonNode r, bool isDue)
    {
        var id = Str(r, "id") ?? "";
        var detail = string.Join(" · ", new[]
        {
            isDue ? $"Due {Str(r, "dueText")}" : Str(r, "dueText"), Str(r, "repeats"),
            Int(r, "snoozes") > 0 ? $"snoozed {Int(r, "snoozes")}×" : null,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Line(Str(r, "text") ?? "", detail, isDue ? "WarnBrush" : null, 16));
        var snooze = new MenuFlyout();
        foreach (var (label, minutes) in new[] { ("10 minutes", 10), ("1 hour", 60), ("Tomorrow", -1) })
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await ReminderAsync(id, "snooze", minutes, "Snoozed.");
            snooze.Items.Add(item);
        }
        var acts = Row(
            Btn("Done", () => ReminderAsync(id, "done", 60, "Done."), "", background: isDue ? "TileEmerald" : null),
            new DropDownButton { Content = "Snooze", Flyout = snooze },
            Btn("To-do", () => ReminderAsync(id, "todo", 60, "Added to your to-dos."), ""),
            Btn("Cancel", async () =>
            {
                if (await Desk.ConfirmAsync("Cancel this reminder?", Str(r, "text") ?? "", "Cancel reminder"))
                    await ReminderAsync(id, "cancel", 60, "Reminder cancelled.");
            }, ""));
        acts.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(acts, 1);
        grid.Children.Add(acts);
        return Card(grid);
    }

    private async Task ReminderAsync(string id, string action, int minutes, string done)
    {
        var body = new JsonObject { ["action"] = action, ["minutes"] = minutes };
        if ((await Desk.Send($"/api/reminders/{id}/action", body, "Reminder", done)).Accepted) await LoadRemindersAsync();
    }
}
