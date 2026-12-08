using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SideCarDesk.Services;

namespace SideCarDesk.Pages;

/// <summary>WinUI allows only one open ContentDialog per window; a second ShowAsync throws (and can end the app).
/// Every desk dialog goes through <see cref="ShowOneAsync"/>, which waits for the open one to close first.</summary>
public static class Dialogs
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ContentDialogResult> ShowOneAsync(this ContentDialog dialog)
    {
        await Gate.WaitAsync();
        try { return await dialog.ShowAsync(); }
        finally { Gate.Release(); }
    }
}

/// <summary>What pages get from the window: the kiosk client, the audio player, messages, dialogs, navigation.</summary>
public sealed class Desk(KioskClient client, AudioPlayer player, DispatcherQueue ui, Func<XamlRoot> root,
    Action<string, bool> say, Action<string> open)
{
    public KioskClient Client { get; } = client;
    public AudioPlayer Player { get; } = player;
    public DispatcherQueue Ui { get; } = ui;
    /// <summary>The notes working copy and its sync with the kiosk (runs while the app is open).</summary>
    public NoteSync? Notes { get; set; }

    /// <summary>A short message at the top of the window (errors stay until closed).</summary>
    public void Say(string text, bool error = false) => say(text, error);

    /// <summary>Opens another page by its tile name ("To-do", "Mail", ...), or "" for home, "Chat" for the chat.</summary>
    public void Open(string page) => open(page);

    /// <summary>Workstream's "Open in SideCar" on a card SideCar published: (kind, value) from the card's
    /// <c>sidecarTarget</c> (drill / concern / stocks / retirement / holding); the window opens Stocks there.</summary>
    public Action<string, string>? OpenInSideCar { get; set; }

    /// <summary>Opens the Notes page on a note synced from the kiosk: (kiosk note id, path relative to the notes folder,
    /// e.g. "Agent briefs/AI chips — Dec 8, 2026.md"); either may be null. A research brief's Open note.</summary>
    public Action<string?, string?>? OpenNote { get; set; }

    /// <summary>Opens the chat with this text in the box, ready to edit and send (e.g. Ask on a Stocks concern).</summary>
    public Action<string>? AskInChat { get; set; }

    /// <summary>The window, for file pickers.</summary>
    public Microsoft.UI.WindowId WindowId { get; init; }

    /// <summary>The window's Ctrl+0..9 tile shortcut (0 = Home), for pages whose WebView2 keeps those keys from the window.</summary>
    public Action<int>? TileShortcut { get; set; }

    /// <summary>
    /// Sends a write and reports the outcome: an error message if refused, "Saved — it'll be sent when the
    /// kiosk is reachable" if queued, or <paramref name="done"/> if given. Returns true unless refused.
    /// </summary>
    public async Task<PostResult> Send(string path, JsonNode? body, string label, string? done = null, bool queue = true)
    {
        var r = await Client.PostAsync(path, body, label, queue);
        if (r.Queued) Say($"{label}: saved, and it'll be sent when the kiosk is reachable.");
        else if (!r.Ok || r.Error is not null) Say($"{label}: {r.Error ?? "the kiosk refused it"}", error: true);
        else if (done is not null) Say(done);
        return r;
    }

    public async Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        var d = new ContentDialog
        {
            Title = title, Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = yes, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, XamlRoot = root(),
        };
        return await d.ShowOneAsync() == ContentDialogResult.Primary;
    }

    /// <summary>A large dialog with any content, a main button (true when it's pressed) and Close.</summary>
    public async Task<bool> DialogAsync(string title, UIElement content, string primary, double width = 1200)
    {
        var d = new ContentDialog
        {
            Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close, XamlRoot = root(),
        };
        d.Resources["ContentDialogMaxWidth"] = width;
        d.Resources["ContentDialogMaxHeight"] = 1400.0;
        return await d.ShowOneAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Like <see cref="DialogAsync"/> with an optional second button (null = none): Primary, Secondary or None (closed).</summary>
    public async Task<ContentDialogResult> DialogChoiceAsync(string title, UIElement content, string primary, string? secondary, double width = 1200)
    {
        var d = new ContentDialog
        {
            Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close, XamlRoot = root(),
        };
        if (secondary is not null) d.SecondaryButtonText = secondary;
        d.Resources["ContentDialogMaxWidth"] = width;
        d.Resources["ContentDialogMaxHeight"] = 1400.0;
        return await d.ShowOneAsync();
    }

    /// <summary>Asks for a line (or several) of text. Null when cancelled.</summary>
    public async Task<string?> AskTextAsync(string title, string placeholder, string initial = "", bool multiline = false, string ok = "OK")
    {
        var box = new TextBox
        {
            Text = initial, PlaceholderText = placeholder, AcceptsReturn = multiline, TextWrapping = TextWrapping.Wrap,
            MinWidth = 420, Height = multiline ? 160 : double.NaN,
        };
        var d = new ContentDialog
        {
            Title = title, Content = box, PrimaryButtonText = ok, CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary, XamlRoot = root(),
        };
        return await d.ShowOneAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    /// <summary>Shows any content in a dialog with a Close button (details, long text).</summary>
    public async Task ShowAsync(string title, UIElement content)
    {
        var d = new ContentDialog
        {
            Title = title, CloseButtonText = "Close", XamlRoot = root(),
            Content = new ScrollViewer { Content = content, MaxHeight = 640 },
        };
        d.Resources["ContentDialogMaxWidth"] = 900.0;
        await d.ShowOneAsync();
    }

    public static void OpenUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u)) _ = Windows.System.Launcher.LaunchUriAsync(u);
    }
}
