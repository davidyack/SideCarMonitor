using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Pages;
using SideCarDesk.Services;

namespace SideCarDesk;

/// <summary>
/// Saved chats: every chat is a conversation on the kiosk ("chat_" + 12 hex, made here), shared with the kiosk and
/// phone. The current one and its Cloud | Local choice are remembered in %LOCALAPPDATA%\SideCarDesk\chat-view.json,
/// so a restart continues it; History lists /api/chats to reopen or delete one.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly string ChatViewPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk", "chat-view.json");

    private string _conversation = NewConversationId();
    private bool _local;
    /// <summary>The chat on screen has lines (so switching away ends it on the kiosk: its memory pass).</summary>
    private bool _chatHasLines;
    private bool _localAvailable = true;
    private string _localName = "";
    private int _loadSerial;

    private static string NewConversationId() => "chat_" + Guid.NewGuid().ToString("N")[..12];

    private static bool IsConversationId(string? id) =>
        id is { Length: >= 13 and <= 37 } && id.StartsWith("chat_", StringComparison.Ordinal) && id[5..].All(char.IsAsciiLetterOrDigit);

    private void LoadChatView()
    {
        try
        {
            if (File.Exists(ChatViewPath) && JsonNode.Parse(File.ReadAllText(ChatViewPath)) is JsonObject o)
            {
                if (IsConversationId(Str(o, "conversation"))) _conversation = Str(o, "conversation")!;
                _local = o["local"] is JsonValue v && v.TryGetValue<bool>(out var l) && l;
            }
        }
        catch (Exception) { /* a damaged file just means a fresh chat */ }
        ShowModelToggle();
    }

    private void SaveChatView()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ChatViewPath)!);
            File.WriteAllText(ChatViewPath, new JsonObject { ["conversation"] = _conversation, ["local"] = _local }.ToJsonString());
        }
        catch (Exception) { }
    }

    /// <summary>Reads the chat's lines from the kiosk (or the saved copy when it's out of reach) into the chat panel.</summary>
    private async Task LoadConversationAsync()
    {
        if (_client is null) return;
        var id = _conversation;
        var serial = ++_loadSerial;
        JsonNode? chat = null;
        try { chat = await _client.GetJsonAsync($"/api/chats/{id}"); }
        catch (InvalidOperationException) { /* 404: not saved yet (a new chat) or deleted elsewhere */ }
        catch (KioskOfflineException) { /* nothing saved here either */ }
        catch (Exception ex) { Say($"Couldn't load the chat: {ex.Message}", true); }
        // Something else happened meanwhile (another chat opened, or a message was sent): leave the screen alone.
        if (serial != _loadSerial || id != _conversation || !SendButton.IsEnabled) return;
        ChatList.Children.Clear();
        _chatHasLines = false;
        if (chat is null) return;
        foreach (var line in chat["lines"] as JsonArray ?? [])
        {
            var text = Str(line, "text") ?? "";
            var fromUser = Str(line, "role") == "user";
            var ids = (line?["attachments"] as JsonArray ?? []).Select(a => a is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
            if (text.Length == 0 && ids.Count == 0) continue;
            var (body, _) = AddBubble(text, fromUser, local: !fromUser && IsLocalModel(Str(line, "model")));
            if (ids.Count > 0 && body.Parent is StackPanel content) _ = AddSavedPicturesAsync(content, body, ids);
            _chatHasLines = true;
        }
    }

    /// <summary>The agent names the kiosk's own model "local/..." (Qwen); anything else is the cloud.</summary>
    private static bool IsLocalModel(string? model) =>
        model is not null && (model.Contains("local", StringComparison.OrdinalIgnoreCase) || model.Contains("qwen", StringComparison.OrdinalIgnoreCase));

    /// <summary>Pictures in a saved chat come from the kiosk (kept 7 days); older ones just say so.</summary>
    private async Task AddSavedPicturesAsync(StackPanel content, TextBlock body, List<string> ids)
    {
        if (_client is null) return;
        var images = new List<PendingImage>();
        foreach (var id in ids)
        {
            try { images.Add(new PendingImage("", await _client.GetBytesAsync($"/api/attachments/{Uri.EscapeDataString(id)}"))); }
            catch (Exception) { }
        }
        var index = content.Children.IndexOf(body);
        if (index < 0) return;
        if (images.Count > 0) content.Children.Insert(index, BubblePictures(images));
        if (images.Count < ids.Count)
        {
            var gone = ids.Count - images.Count;
            content.Children.Insert(index, new TextBlock
            {
                Text = gone == 1 ? "(a picture that's no longer kept)" : $"({gone} pictures that are no longer kept)",
                FontSize = 12, Foreground = Res("MutedText"),
            });
        }
    }

    /// <summary>Ends the chat on screen on the kiosk (its memory pass) if it had lines; it stays saved.</summary>
    private async Task EndCurrentConversationAsync()
    {
        if (!_chatHasLines || _client is null) return;
        var id = _conversation;
        try
        {
            if (_chat is not { IsOpen: true })
            {
                if (_chat is not null) await _chat.DisposeAsync();
                _chat = await _client.OpenChatAsync();
                _ = ReadChatAsync(_chat);
            }
            await _chat.EndConversationAsync(id);
        }
        catch (Exception) { /* out of reach: the kiosk ends idle conversations itself */ }
    }

    /// <summary>A reply in progress is let go (its events are ignored) and voice stops, before showing another chat.</summary>
    private void LeaveCurrentTurn()
    {
        _voice?.Cancel();
        EndReply(null);
    }

    /// <summary>New chat: a fresh id; the Cloud | Local choice carries over.</summary>
    private async Task StartNewChatAsync(bool endOld = true)
    {
        LeaveCurrentTurn();
        if (endOld) await EndCurrentConversationAsync();
        ++_loadSerial;
        _conversation = NewConversationId();
        _chatHasLines = false;
        ChatList.Children.Clear();
        SaveChatView();
    }

    private async Task OpenSavedChatAsync(string id, bool local)
    {
        if (id == _conversation) { await LoadConversationAsync(); return; }
        LeaveCurrentTurn();
        await EndCurrentConversationAsync();
        _conversation = id;
        _chatHasLines = false;
        if (_localAvailable) _local = local;
        ShowModelToggle();
        SaveChatView();
        ChatList.Children.Clear();
        await LoadConversationAsync();
        ChatInput.Focus(FocusState.Programmatic);
    }

    // ---- Cloud | Local ----------------------------------------------------------------------------

    private void ModelToggle_Click(object sender, RoutedEventArgs e)
    {
        var wantLocal = ReferenceEquals(sender, LocalToggle);
        if (wantLocal && !_localAvailable) wantLocal = false;
        if (wantLocal != _local)
        {
            _local = wantLocal;
            SaveChatView();
        }
        ShowModelToggle();
    }

    private void ShowModelToggle()
    {
        var local = _local && _localAvailable;
        CloudToggle.IsChecked = !local;
        LocalToggle.IsChecked = local;
        LocalToggle.IsEnabled = _localAvailable;
        var why = _localName is { Length: > 0 } n ? n : "not set up on the kiosk";
        ToolTipService.SetToolTip(LocalToggle, _localAvailable
            ? $"Replies from the kiosk's own model{(_localName.Length > 0 ? $" ({_localName})" : "")}"
            : $"Local isn't available: {why}");
        LocalNote.Text = _localAvailable ? (local ? "Answered on the kiosk" : "") : $"Local isn't available: {why}";
    }

    /// <summary>What Local is (or why it's unavailable), from /api/chats; also returns the list.</summary>
    private async Task<JsonArray?> ReadChatsAsync()
    {
        if (_client is null) return null;
        var node = await _client.GetJsonAsync("/api/chats");
        if (node?["local"] is JsonObject l)
        {
            _localAvailable = l["available"] is JsonValue v && v.TryGetValue<bool>(out var a) && a;
            _localName = Str(l, "name") ?? "";
            if (_localName == "off") _localName = "it's turned off on the kiosk";
            ShowModelToggle();
        }
        return node?["chats"] as JsonArray;
    }

    /// <summary>When the chat opens: what Local is, and the chat's lines (unless a reply is on its way).</summary>
    private async Task RefreshChatPanelAsync()
    {
        try { await ReadChatsAsync(); }
        catch (Exception) { /* an older kiosk without /api/chats: Cloud only, as before */ }
        if (SendButton.IsEnabled && _voice is null) await LoadConversationAsync();
    }

    // ---- History ----------------------------------------------------------------------------------

    private async void HistoryFlyout_Opening(object sender, object e)
    {
        HistoryList.Children.Clear();
        HistoryState.Text = "Loading…";
        HistoryState.Visibility = Visibility.Visible;
        JsonArray? chats;
        try { chats = await ReadChatsAsync(); }
        catch (InvalidOperationException) { HistoryState.Text = "The kiosk doesn't keep chats yet (it needs an update)."; return; }
        catch (KioskOfflineException) { HistoryState.Text = "The kiosk is out of reach and no chat list is saved here yet."; return; }
        catch (Exception ex) { HistoryState.Text = $"Couldn't read the chats: {ex.Message}"; return; }
        if (_client?.Link == Link.Offline) HistoryState.Text = "Kiosk out of reach · the saved list";
        else HistoryState.Visibility = Visibility.Collapsed;
        if (chats is null || chats.Count == 0)
        {
            HistoryState.Text = "No saved chats yet.";
            HistoryState.Visibility = Visibility.Visible;
            return;
        }
        foreach (var c in chats) if (c is not null) HistoryList.Children.Add(HistoryRow(c));
    }

    private UIElement HistoryRow(JsonNode c)
    {
        var id = Str(c, "id") ?? "";
        var local = c["local"] is JsonValue lv && lv.TryGetValue<bool>(out var l) && l;
        var title = Str(c, "title") is { Length: > 0 } t ? t : "Chat";
        var when = When(c, "updated") is { } u ? Fluent.Ago(u) : "";

        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        // Where it started outside a chat screen: "Car" (phone Car mode) or "Watch".
        if (Str(c, "source") is { Length: > 0 } source)
        {
            var from = LocalBadge();
            ((TextBlock)from.Child).Text = char.ToUpperInvariant(source[0]) + source[1..];
            Grid.SetColumn(from, 1);
            head.Children.Add(from);
        }
        if (local)
        {
            var badge = LocalBadge();
            Grid.SetColumn(badge, 2);
            head.Children.Add(badge);
        }
        var ago = new TextBlock { Text = when, FontSize = 12, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(ago, 3);
        head.Children.Add(ago);

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(head);
        if (Str(c, "preview") is { Length: > 0 } preview)
            text.Children.Add(new TextBlock { Text = preview, FontSize = 12, Foreground = Res("MutedText"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });

        var open = new Button
        {
            Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 6, 10, 8), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(id == _conversation ? 1 : 0), BorderBrush = Res("AccentText"),
        };
        ToolTipService.SetToolTip(open, id == _conversation ? "The chat you're in" : "Continue this chat");
        open.Click += async (_, _) =>
        {
            HistoryFlyout.Hide();
            if (IsConversationId(id)) await OpenSavedChatAsync(id, local);
        };

        var delete = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(delete, "Delete this chat");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, $"Delete {title}");
        delete.Click += async (_, _) =>
        {
            HistoryFlyout.Hide();
            await DeleteChatAsync(id);
        };

        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(open);
        Grid.SetColumn(delete, 1);
        row.Children.Add(delete);
        return row;
    }

    /// <summary>Deletes a chat for good on the kiosk: asked first, sent once live (never queued).</summary>
    private async Task DeleteChatAsync(string id)
    {
        if (_client is null || _desk is null || !IsConversationId(id)) return;
        if (!await _desk.ConfirmAsync("Delete chat", "Delete this chat for good? It can't be undone.", "Delete")) return;
        try
        {
            var (status, body) = await _client.PostOnceAsync($"/api/chats/{id}/delete", new JsonObject(), TimeSpan.FromSeconds(30));
            if (status is < 200 or > 299 || Str(body, "error") is { Length: > 0 })
            {
                Say($"Couldn't delete the chat: {Str(body, "error") ?? (status == 404 ? "the kiosk needs an update" : $"HTTP {status}")}", true);
                return;
            }
        }
        catch (KioskOfflineException) { Say("Can't reach the kiosk, so the chat wasn't deleted. Try again when it's back.", true); return; }
        catch (Exception ex) { Say($"Couldn't delete the chat: {ex.Message}", true); return; }
        ReadCache.Remove($"/api/chats/{id}");
        if (id == _conversation) await StartNewChatAsync(endOld: false);
        Say("Chat deleted.", false);
    }

    private static Border LocalBadge() => new()
    {
        Child = new TextBlock { Text = "Local", FontSize = 11, Foreground = Res("AccentText") },
        BorderBrush = Res("AccentText"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 0, 5, 1), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
    };
}
