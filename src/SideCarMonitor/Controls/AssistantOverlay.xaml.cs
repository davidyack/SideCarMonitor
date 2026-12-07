using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>One line in the assistant conversation.</summary>
public sealed class ChatLine : INotifyPropertyChanged
{
    public ChatLine(bool fromUser, string text, bool local = false)
    {
        FromUser = fromUser;
        _text = text;
        IsLocal = local && !fromUser;
    }

    public bool FromUser { get; }
    /// <summary>A reply from the kiosk's local model (shows a small "Local" tag).</summary>
    public bool IsLocal { get; }
    public Visibility LocalVisibility => IsLocal ? Visibility.Visible : Visibility.Collapsed;
    public HorizontalAlignment Alignment => FromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public Brush Background => (Brush)Application.Current.Resources[FromUser ? "TileCobalt" : "PanelBorder"];

    private string _text;
    public string Text
    {
        get => _text;
        set { _text = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Floating mic button (lower-right, every page) and the voice panel it opens:
/// listen (or type) -> send to SideCarAgent -> show the reply as it streams -> speak it.
/// </summary>
public sealed partial class AssistantOverlay : UserControl
{
    private enum State { Idle, Starting, Listening, Thinking, Speaking }

    private static readonly TimeSpan AutoClose = TimeSpan.FromSeconds(60);

    private readonly ObservableCollection<ChatLine> _lines = [];
    private readonly DispatcherQueueTimer _idleTimer;
    private AgentHost? _agent;
    private VoiceService? _voice;
    private string? _notConfiguredReason;
    private CancellationTokenSource? _turnCts;
    private CancellationTokenSource? _listenCts;
    private ChatLine? _replyLine;
    private string? _replyId;
    private TaskCompletionSource<string>? _replyDone;
    private State _state;

    // Saved chats: the one on screen, whether it answers with the local model, and whether it has new turns
    // since the agent last wrapped it up (memory pass).
    private string _conversation = ChatStore.NewId();
    private bool _local;
    private bool _replyLocal;
    private bool _unended;
    private string? _pendingDelete;

    private static readonly string ViewFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "chat-view.json");

    private sealed record ChatView(string? Conversation, bool Local);

    /// <summary>True while the panel is open or the assistant is listening, thinking or speaking.</summary>
    public bool IsBusy => _state != State.Idle || Panel.Visibility == Visibility.Visible;

    public AssistantOverlay()
    {
        InitializeComponent();
        Conversation.ItemsSource = _lines;
        _idleTimer = DispatcherQueue.CreateTimer();
        _idleTimer.Interval = AutoClose;
        _idleTimer.IsRepeating = false;
        _idleTimer.Tick += (_, _) => { if (_state == State.Idle && HistoryPanel.Visibility != Visibility.Visible) ClosePanel(); };
        SetState(State.Idle);
    }

    /// <summary>Optional context for the agent, e.g. which task you're looking at (so "it" resolves).</summary>
    public Func<string?>? ContextProvider { get; set; }

    /// <summary>The header's Tiles button: the chat closes and the window opens its tile switcher.</summary>
    public event Action? TilesRequested;

    /// <summary>Wires up the agent and speech services. Call once from the window.</summary>
    public void Initialize(AgentHost? agent, VoiceService? voice, string? notConfiguredReason)
    {
        _agent = agent;
        _voice = voice;
        _notConfiguredReason = notConfiguredReason;
        RestoreView();
        UpdateModeUi();
        if (_agent is null) return;

        _agent.Delta += (id, text) =>
        {
            if (id != _replyId) return;
            LocalChip.Visibility = Visibility.Collapsed;
            _replyLine ??= AddLine(fromUser: false, "", _replyLocal);
            _replyLine.Text += text;
            ScrollToEnd();
        };
        _agent.Message += (id, text) =>
        {
            if (id != _replyId) return;
            if (string.IsNullOrWhiteSpace(text)) return;
            LocalChip.Visibility = Visibility.Collapsed;
            _replyLine ??= AddLine(fromUser: false, "", _replyLocal);
            _replyLine.Text = text; // final text replaces the streamed chunks
            // Not done yet: a reply can have several messages around tool calls. Idle ends the turn.
        };
        _agent.ToolStarted += (id, name) =>
        {
            if (id == _replyId && _state == State.Thinking)
                StatusText.Text = name == "get_local_weather" ? "Checking the weather…" : $"Using {name}…";
        };
        _agent.Idle += id => { if (id == _replyId) _replyDone?.TrySetResult(_replyLine?.Text ?? ""); };
        _agent.Error += (id, message) =>
        {
            if (id is not null && id != _replyId) return;
            if (_replyDone is not null) _replyDone.TrySetException(new InvalidOperationException(message));
            else AddLine(fromUser: false, message);
        };
    }

    // ---- Open / close ---------------------------------------------------------------

    private async void MicButton_Click(object sender, RoutedEventArgs e)
    {
        OpenPanel();
        _voiceConversation = true;
        await ListenAndRespondAsync();
    }

    /// <summary>Started by voice: after each spoken reply the mic reopens until you go quiet, say "that's all", or tap Stop.</summary>
    private bool _voiceConversation;

    private static readonly HashSet<string> EndPhrases = new(StringComparer.OrdinalIgnoreCase)
    {
        "thanks", "thank you", "thanks a lot", "thank you very much", "no thanks", "no thank you", "that's all", "that is all",
        "that's it", "that's all thanks", "that's all thank you", "that's it thanks", "never mind", "nevermind", "stop",
        "goodbye", "bye", "done", "i'm done", "all set", "i'm all set", "nothing", "nope", "no", "we're done", "cancel",
    };

    private static bool IsEndPhrase(string said)
    {
        var s = new string(said.ToLowerInvariant().Where(c => char.IsLetter(c) || c == ' ' || c == '\'').ToArray()).Trim();
        foreach (var prefix in new[] { "ok ", "okay ", "great ", "perfect ", "cool " }) if (s.StartsWith(prefix)) s = s[prefix.Length..].Trim();
        s = s.Replace(" sidecar", "").Trim();
        return EndPhrases.Contains(s);
    }

    private void OpenPanel()
    {
        Backdrop.Visibility = Visibility.Visible;
        Panel.Visibility = Visibility.Visible;
        MicButton.Visibility = Visibility.Collapsed;
        UpdateModeUi(); // Local may have become available (or not) since last time
        _idleTimer.Stop();
    }

    private void ClosePanel()
    {
        CancelTurn();
        _voiceConversation = false;
        // Let the agent wrap up: save a summary and any new facts, clear its working memory.
        // The chat itself stays: reopening the panel continues it.
        EndCurrent();
        HideHistory();
        Backdrop.Visibility = Visibility.Collapsed;
        Panel.Visibility = Visibility.Collapsed;
        MicButton.Visibility = Visibility.Visible;
        _idleTimer.Stop();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => ClosePanel();

    private void Tiles_Click(object sender, RoutedEventArgs e)
    {
        ClosePanel();
        TilesRequested?.Invoke();
    }
    private void Backdrop_Tapped(object sender, TappedRoutedEventArgs e) => ClosePanel();

    // ---- Talk / type / stop ---------------------------------------------------------

    private async void Talk_Click(object sender, RoutedEventArgs e)
    {
        // While listening, the button reads "Done": stop listening and send what was heard so far.
        if (_state == State.Listening) { _listenCts?.Cancel(); return; }
        _voiceConversation = true;
        await ListenAndRespondAsync();
    }

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendTypedAsync();

    private async void Input_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; await SendTypedAsync(); }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) { _voiceConversation = false; CancelTurn(); }

    private async Task SendTypedAsync()
    {
        var text = Input.Text.Trim();
        if (text.Length == 0 || _state is State.Starting or State.Thinking) return;
        Input.Text = "";
        _voiceConversation = false;
        CancelTurn();
        await RespondAsync(text);
    }

    private async Task ListenAndRespondAsync(bool followUp = false)
    {
        if (!Ready()) return;
        CancelTurn();
        var cts = _turnCts = new CancellationTokenSource();
        try
        {
            SetState(State.Listening);
            var hint = followUp ? "Go ahead\u2026 (or say \u201Cthat's all\u201D)" : MicHint();
            PartialText.Text = hint;
            PartialText.Visibility = Visibility.Visible;
            using var listenCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            _listenCts = listenCts;
            var heard = await _voice!.ListenOnceAsync(
                partial => DispatcherQueue.TryEnqueue(() => PartialText.Text = partial), listenCts.Token,
                followUp ? _voice.FollowUpTimeout : null);
            _listenCts = null;
            PartialText.Visibility = Visibility.Collapsed;

            if (cts.IsCancellationRequested) return;
            if (heard.Length == 0)
            {
                _voiceConversation = false;
                SetState(State.Idle, followUp ? "Tap Talk to continue." : "Didn't catch that. Tap Talk to try again.");
                return;
            }
            if (followUp && IsEndPhrase(heard))
            {
                _voiceConversation = false;
                AddLine(fromUser: true, heard);
                SetState(State.Idle, "Okay. Tap Talk anytime.");
                return;
            }
            await RespondAsync(heard);
        }
        catch (Exception ex)
        {
            PartialText.Visibility = Visibility.Collapsed;
            SetState(State.Idle, ex.Message);
        }
    }

    /// <summary>Sends text to the agent, streams the reply into the panel, then speaks it.</summary>
    private async Task RespondAsync(string text)
    {
        if (!Ready()) return;
        // Each reply gets its own cancel switch; a just-cancelled listen must not cancel this turn.
        var cts = _turnCts = new CancellationTokenSource();
        var spoke = false;
        AddLine(fromUser: true, text);
        try
        {
            if (!_agent!.IsRunning) SetState(State.Starting);
            await _agent.EnsureStartedAsync(cts.Token);

            SetState(State.Thinking);
            _replyLine = null;
            _replyDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = ContextProvider?.Invoke();
            var local = _replyLocal = _local && LocalAvailable;
            // First Local reply after a while: the model has to load first.
            if (local && _agent.Local is { Running: false, External: false })
                LocalChip.Visibility = Visibility.Visible;
            _unended = true;
            _replyId = await _agent.SendChatAsync(context is null ? text : $"{context}\n{text}", cts.Token,
                userText: text, conversation: _conversation, local: local);
            SaveView();
            var reply = await _replyDone.Task.WaitAsync(cts.Token);

            SetState(State.Speaking);
            await _voice!.SpeakAsync(reply, cts.Token);
            SetState(State.Idle);
            spoke = !cts.IsCancellationRequested;
        }
        catch (OperationCanceledException) { SetState(State.Idle); }
        catch (InvalidOperationException ex)
        {
            // e.g. the local model couldn't start: say so in the chat, like the agent's own errors.
            AddLine(fromUser: false, ex.Message);
            SetState(State.Idle, "Something went wrong.");
        }
        catch (Exception ex) { SetState(State.Idle, ex.Message); }
        finally
        {
            LocalChip.Visibility = Visibility.Collapsed;
            _replyId = null;
            _replyDone = null;
            if (_turnCts == cts) { _turnCts = null; cts.Dispose(); }
        }
        // Voice conversation: reopen the mic for your answer or follow-up (after a beat, so it doesn't hear itself).
        if (spoke && _voiceConversation && Panel.Visibility == Visibility.Visible)
        {
            await Task.Delay(350);
            if (_voiceConversation && _state == State.Idle && Panel.Visibility == Visibility.Visible) await ListenAndRespondAsync(followUp: true);
        }
    }

    private string MicHint() =>
        string.IsNullOrEmpty(_voice?.MicrophoneName) ? "" : $"Using {_voice.MicrophoneName}";

    private bool Ready()
    {
        if (_agent is not null && _voice is not null) return true;
        SetState(State.Idle, _notConfiguredReason ?? "The assistant isn't set up yet.");
        return false;
    }

    private void CancelTurn()
    {
        _turnCts?.Cancel();
        _turnCts = null;
        _ = _voice?.StopSpeakingAsync();
    }

    // ---- Saved chats ----------------------------------------------------------------

    private const int MaxLines = 60;

    /// <summary>Wraps up the chat on screen (the agent's memory pass) if it had turns since the last wrap-up.</summary>
    private void EndCurrent()
    {
        if (!_unended) return;
        _unended = false;
        if (_agent is not null) _ = _agent.EndConversationAsync(_conversation);
    }

    /// <summary>Shows a saved chat (or an empty new one) and makes it the current chat.</summary>
    private void ShowChat(string id, bool local)
    {
        _conversation = id;
        _local = local;
        _replyLine = null;
        _lines.Clear();
        var chat = _agent?.Chats.Get(id);
        if (chat is not null)
        {
            var lines = chat.Lines.Count > MaxLines ? chat.Lines.Skip(chat.Lines.Count - MaxLines) : chat.Lines;
            foreach (var l in lines)
                _lines.Add(new ChatLine(l.Role == "user", l.Text, l.Role != "user" && IsLocalModel(l.Model)));
        }
        ScrollToEnd();
        SaveView();
        UpdateModeUi();
    }

    /// <summary>The agent reports the local provider's model ("qwen", "local/qwen"); the cloud answers with model-router models.</summary>
    private static bool IsLocalModel(string? model) =>
        model is not null && (model.Contains("local", StringComparison.OrdinalIgnoreCase) || model.Contains("qwen", StringComparison.OrdinalIgnoreCase));

    private void StartNewChat()
    {
        CancelTurn();
        _voiceConversation = false;
        EndCurrent();
        ShowChat(ChatStore.NewId(), _local); // a new chat keeps the last Cloud/Local choice
        SetState(State.Idle);
    }

    private void NewChat_Click(object sender, RoutedEventArgs e) => StartNewChat();

    /// <summary>Opens the panel on a new chat with <paramref name="text"/> in the box, ready to edit and send (e.g. Ask
    /// on a Stocks concern). A turn in progress keeps its chat: the text is then only put in the box.</summary>
    public void OpenWithText(string text)
    {
        if (_state == State.Idle) StartNewChat();
        OpenPanel();
        Input.Text = text;
        Input.SelectionStart = Input.Text.Length;
        Input.Focus(FocusState.Programmatic);
    }

    private void RestoreView()
    {
        try
        {
            if (File.Exists(ViewFile) &&
                System.Text.Json.JsonSerializer.Deserialize<ChatView>(File.ReadAllText(ViewFile)) is { } v)
            {
                _local = v.Local;
                if (ChatStore.IsValidId(v.Conversation)) { ShowChat(v.Conversation!, v.Local); return; }
            }
        }
        catch (Exception) { /* unreadable: start fresh */ }
        SaveView();
    }

    private void SaveView()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewFile)!);
            File.WriteAllText(ViewFile, System.Text.Json.JsonSerializer.Serialize(new ChatView(_conversation, _local)));
        }
        catch (Exception) { /* not worth bothering anyone */ }
    }

    // ---- Cloud / Local --------------------------------------------------------------

    private bool LocalAvailable => _agent?.Local is { Available: true };

    private void Cloud_Click(object sender, RoutedEventArgs e) { _local = false; SaveView(); UpdateModeUi(); }

    private void Local_Click(object sender, RoutedEventArgs e)
    {
        if (!LocalAvailable) return;
        _local = true;
        SaveView();
        UpdateModeUi();
    }

    private void UpdateModeUi()
    {
        var available = LocalAvailable;
        var local = _local && available;
        var res = Application.Current.Resources;
        void Paint(Button b, bool on)
        {
            b.Background = on ? (Brush)res["TileCobalt"] : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            b.Foreground = on ? new SolidColorBrush(Microsoft.UI.Colors.White) : (Brush)res["MutedText"];
        }
        Paint(CloudButton, !local);
        Paint(LocalButton, local);
        LocalButton.IsEnabled = available;

        if (!available)
        {
            var why = _agent?.Local?.Describe() ?? "not set up on this kiosk";
            LocalNote.Text = $"Local is off: {why}.";
            LocalNote.Visibility = Visibility.Visible;
        }
        else if (local)
        {
            LocalNote.Text = $"Answering with the kiosk's own model ({_agent!.Local!.Describe()}).";
            LocalNote.Visibility = Visibility.Visible;
        }
        else LocalNote.Visibility = Visibility.Collapsed;
    }

    // ---- History ----------------------------------------------------------------------

    private void History_Click(object sender, RoutedEventArgs e)
    {
        BuildHistory();
        DeleteConfirm.Visibility = Visibility.Collapsed;
        HistoryPanel.Visibility = Visibility.Visible;
        _idleTimer.Stop();
    }

    private void HistoryClose_Click(object sender, RoutedEventArgs e) => HideHistory();

    private void HideHistory()
    {
        HistoryPanel.Visibility = Visibility.Collapsed;
        DeleteConfirm.Visibility = Visibility.Collapsed;
        _pendingDelete = null;
        if (_state == State.Idle && Panel.Visibility == Visibility.Visible) _idleTimer.Start();
    }

    private void BuildHistory()
    {
        HistoryList.Children.Clear();
        var res = Application.Current.Resources;
        double body = (double)res["FontBody"], caption = (double)res["FontCaption"], icon = (double)res["FontIcon"], touch = (double)res["TouchTarget"];
        var gap = (double)res["Gap"];

        var chats = _agent?.Chats.List() ?? [];
        if (chats.Count == 0)
        {
            HistoryList.Children.Add(new TextBlock
            {
                Text = "No saved chats yet. Everything you ask SideCar is kept here until you delete it.",
                FontSize = body, Foreground = (Brush)res["MutedText"], TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var c in chats)
        {
            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(c.Title) ? "Chat" : c.Title, FontSize = body,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap };
            meta.Children.Add(new TextBlock { Text = Relative(c.Updated), FontSize = caption, Foreground = (Brush)res["MutedText"], VerticalAlignment = VerticalAlignment.Center });
            if (c.Id == _conversation)
                meta.Children.Add(new TextBlock { Text = "· open now", FontSize = caption, Foreground = (Brush)res["AccentText"], VerticalAlignment = VerticalAlignment.Center });
            if (ChatStore.SourceLabel(c.Source) is { } from)
                meta.Children.Add(new Border
                {
                    Background = (Brush)res["TileInk"], CornerRadius = (CornerRadius)res["SmallCorner"], Padding = (Thickness)res["LabelPadding"],
                    Child = new TextBlock { Text = from, FontSize = caption, Foreground = (Brush)res["MutedText"] },
                });
            if (c.Local)
                meta.Children.Add(new Border
                {
                    Background = (Brush)res["TileInk"], CornerRadius = (CornerRadius)res["SmallCorner"], Padding = (Thickness)res["LabelPadding"],
                    Child = new TextBlock { Text = "Local", FontSize = caption, Foreground = (Brush)res["MutedText"] },
                });
            var preview = new TextBlock
            {
                Text = c.Preview, FontSize = caption, Foreground = (Brush)res["MutedText"],
                TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var text = new StackPanel { Spacing = (double)res["SmallGap"] };
            text.Children.Add(title);
            text.Children.Add(meta);
            text.Children.Add(preview);

            var open = new Button
            {
                Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = touch, Padding = (Thickness)res["RowPadding"], CornerRadius = (CornerRadius)res["SmallCorner"],
                BorderThickness = new Thickness(c.Id == _conversation ? 2 : 0),
                BorderBrush = (Brush)res["AccentText"],
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, "Open chat " + c.Title);
            var id = c.Id;
            var local = c.Local;
            open.Click += (_, _) => OpenChat(id, local);

            var delete = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = icon }, Width = touch, Height = touch, Padding = new Thickness(0),
                CornerRadius = (CornerRadius)res["SmallCorner"], VerticalAlignment = VerticalAlignment.Center,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(delete, "Delete chat " + c.Title);
            var chatTitle = c.Title;
            delete.Click += (_, _) =>
            {
                _pendingDelete = id;
                DeleteConfirmTitle.Text = chatTitle;
                DeleteConfirm.Visibility = Visibility.Visible;
            };

            var row = new Grid { ColumnSpacing = gap };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(open);
            Grid.SetColumn(delete, 1);
            row.Children.Add(delete);
            HistoryList.Children.Add(row);
        }
    }

    private void OpenChat(string id, bool local)
    {
        HideHistory();
        if (id == _conversation) return;
        CancelTurn();
        _voiceConversation = false;
        EndCurrent();
        ShowChat(id, local); // further messages continue it: the agent resumes that chat's session
        SetState(State.Idle);
    }

    private async void DeleteYes_Click(object sender, RoutedEventArgs e)
    {
        var id = _pendingDelete;
        _pendingDelete = null;
        DeleteConfirm.Visibility = Visibility.Collapsed;
        if (id is null || _agent is null) return;
        var wasCurrent = id == _conversation;
        if (wasCurrent)
        {
            CancelTurn();
            _voiceConversation = false;
            _unended = false; // gone for good: no memory pass for it
        }
        try { await _agent.DeleteConversationAsync(id); }
        catch (Exception ex) { SetState(State.Idle, ex.Message); }
        if (wasCurrent) { ShowChat(ChatStore.NewId(), _local); SetState(State.Idle); }
        BuildHistory();
    }

    private void DeleteNo_Click(object sender, RoutedEventArgs e)
    {
        _pendingDelete = null;
        DeleteConfirm.Visibility = Visibility.Collapsed;
    }

    private static string Relative(DateTime when)
    {
        var now = DateTime.Now;
        var ago = now - when;
        if (ago < TimeSpan.FromMinutes(1)) return "Just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} min ago";
        if (when.Date == now.Date) return $"{(int)ago.TotalHours} h ago";
        if (when.Date == now.Date.AddDays(-1)) return "Yesterday";
        if (ago < TimeSpan.FromDays(7)) return when.ToString("dddd");
        return when.Year == now.Year ? when.ToString("MMM d") : when.ToString("MMM d, yyyy");
    }

    // ---- UI helpers -----------------------------------------------------------------

    private ChatLine AddLine(bool fromUser, string text, bool local = false)
    {
        var line = new ChatLine(fromUser, text, local);
        _lines.Add(line);
        while (_lines.Count > MaxLines) _lines.RemoveAt(0);
        ScrollToEnd();
        return line;
    }

    private void ScrollToEnd()
    {
        if (_lines.Count > 0) Conversation.ScrollIntoView(_lines[^1]);
    }

    private void SetState(State state, string? message = null)
    {
        _state = state;
        (StatusIcon.Glyph, StatusText.Text) = state switch
        {
            State.Starting => ("", "Starting the assistant…"),
            State.Listening => ("", "Listening…"),
            State.Thinking => ("", "Thinking…"),
            State.Speaking => ("", "Speaking…"),
            _ => ("", message ?? "Tap Talk, or type below"),
        };
        TalkButtonText.Text = state == State.Listening ? "Done" : "Talk";
        StopButton.IsEnabled = state is State.Listening or State.Thinking or State.Speaking or State.Starting;

        if (state == State.Idle && Panel.Visibility == Visibility.Visible) _idleTimer.Start();
        else _idleTimer.Stop();
    }
}
