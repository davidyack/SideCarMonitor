using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SideCarDesk.Pages;
using SideCarDesk.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SideCarDesk;

/// <summary>
/// Pictures and share actions in the chat. Pictures come from Ctrl+V, drag and drop (files, or an image out of a
/// browser) and the attach button; each is downscaled to a JPEG on disk at once (<see cref="ImageAttachments"/>),
/// shown above the box with a remove (x), uploaded to /api/attachments on send, and sent with the message's ids.
/// Links and text dropped on the chat just go into the box. When the message has a link or pictures, a row of quick
/// actions (Save to Notes, Make a to-do, Remind me…, Idea evidence, Send to PMCollab) posts it to /api/share/action.
/// </summary>
public sealed partial class MainWindow
{
    private readonly List<PendingImage> _pending = [];
    private int _preparing;
    private string _textBeforeDrop = "";
    private bool _sharing;

    private static readonly Regex UrlPattern = new(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase);

    private void SetUpAttachments()
    {
        // handledEventsToo: the text box handles drags of text itself, but pictures dropped on it should still attach.
        ChatPage.AddHandler(UIElement.DragOverEvent, new DragEventHandler(Chat_DragOver), true);
        ChatPage.AddHandler(UIElement.DropEvent, new DragEventHandler(Chat_Drop), true);
        BuildShareRow();
    }

    /// <summary>Clears pictures from earlier runs that no queued message needs any more.</summary>
    private void CleanUpAttachments(KioskClient client) =>
        ImageAttachments.Cleanup(client.Outbox.Items.SelectMany(i => i.Files ?? []).Concat(_pending.Select(p => p.File)));

    // ---- Adding pictures ------------------------------------------------------------------------

    private async Task AddImagesAsync(IEnumerable<Func<Task<PendingImage>>> makers)
    {
        foreach (var make in makers)
        {
            _preparing++;
            DrawAttachTray();
            try { _pending.Add(await make()); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Say($"Couldn't add the picture: {ex.Message}", error: true);
            }
            finally
            {
                _preparing--;
                DrawAttachTray();
            }
        }
    }

    private static Func<Task<PendingImage>> FromStorageFile(StorageFile file) => async () =>
    {
        // A file dragged out of a browser can be virtual (no path): read it as a stream.
        if (!string.IsNullOrEmpty(file.Path) && File.Exists(file.Path)) return await ImageAttachments.FromFileAsync(file.Path);
        using var s = await file.OpenReadAsync();
        return await ImageAttachments.FromStreamAsync(s);
    };

    private static bool IsImage(IStorageItem item) =>
        item is StorageFile f && (ImageAttachments.IsImageFile(f.Name) || f.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase));

    private async void Attach_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id)
            {
                SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
                ViewMode = Microsoft.Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            };
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" }) picker.FileTypeFilter.Add(ext);
            var picked = await picker.PickMultipleFilesAsync();
            if (picked is null || picked.Count == 0) return;
            await AddImagesAsync(picked.Select(p => (Func<Task<PendingImage>>)(() => ImageAttachments.FromFileAsync(p.Path))).ToList());
            ChatInput.Focus(FocusState.Programmatic);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Say($"Couldn't open the picture picker: {ex.Message}", error: true); }
    }

    /// <summary>Ctrl+V: a picture (or copied picture files) attaches; anything else pastes as text as usual.</summary>
    private async void ChatInput_Paste(object sender, TextControlPasteEventArgs e)
    {
        DataPackageView view;
        try { view = Clipboard.GetContent(); }
        catch (Exception) { return; }
        var files = view.Contains(StandardDataFormats.StorageItems);
        // Office and some apps put a picture of copied text on the clipboard too: text wins there.
        var bitmap = view.Contains(StandardDataFormats.Bitmap) && !view.Contains(StandardDataFormats.Text);
        if (!files && !bitmap) return;
        e.Handled = true;
        try
        {
            if (files)
            {
                var images = (await view.GetStorageItemsAsync()).Where(IsImage).Cast<StorageFile>().ToList();
                if (images.Count > 0) await AddImagesAsync(images.Select(FromStorageFile).ToList());
                else if (view.Contains(StandardDataFormats.Text)) InsertText(await view.GetTextAsync());
                else Say("Only pictures can be attached.", error: false);
                return;
            }
            var reference = await view.GetBitmapAsync();
            await AddImagesAsync([async () =>
            {
                using var s = await reference.OpenReadAsync();
                return await ImageAttachments.FromStreamAsync(s);
            }]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Say($"Couldn't paste that: {ex.Message}", error: true); }
    }

    private void Chat_DragOver(object sender, DragEventArgs e)
    {
        var v = e.DataView;
        if (!(v.Contains(StandardDataFormats.StorageItems) || v.Contains(StandardDataFormats.Bitmap) || v.Contains(StandardDataFormats.WebLink)
              || v.Contains(StandardDataFormats.Uri) || v.Contains(StandardDataFormats.Text))) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        if (e.DragUIOverride is { } ui) ui.Caption = "Add to the message";
        _textBeforeDrop = ChatInput.Text;
    }

    private async void Chat_Drop(object sender, DragEventArgs e)
    {
        var v = e.DataView;
        // Text dropped right on the box is inserted by the box itself.
        var boxTookIt = e.Handled || ChatInput.Text != _textBeforeDrop;
        var deferral = e.GetDeferral();
        try
        {
            if (v.Contains(StandardDataFormats.StorageItems))
            {
                var items = await v.GetStorageItemsAsync();
                var images = items.Where(IsImage).Cast<StorageFile>().ToList();
                if (images.Count > 0)
                {
                    if (boxTookIt) ChatInput.Text = _textBeforeDrop; // a browser image also carries its address as text
                    await AddImagesAsync(images.Select(FromStorageFile).ToList());
                    return;
                }
                if (items.Count > 0 && !v.Contains(StandardDataFormats.Text) && !v.Contains(StandardDataFormats.WebLink))
                {
                    Say("Only pictures can be attached (png, jpg, webp).", error: false);
                    return;
                }
            }
            if (v.Contains(StandardDataFormats.Bitmap))
            {
                if (boxTookIt) ChatInput.Text = _textBeforeDrop;
                var reference = await v.GetBitmapAsync();
                await AddImagesAsync([async () =>
                {
                    using var s = await reference.OpenReadAsync();
                    return await ImageAttachments.FromStreamAsync(s);
                }]);
                return;
            }
            string? link = v.Contains(StandardDataFormats.WebLink) ? (await v.GetWebLinkAsync())?.ToString()
                : v.Contains(StandardDataFormats.Uri) ? (await v.GetUriAsync())?.ToString() : null;
            var text = v.Contains(StandardDataFormats.Text) ? await v.GetTextAsync() : link;
            // An image address (e.g. dragged out of a browser): fetch the picture and attach it.
            if (ImageAttachments.IsImageUrl(link ?? text))
            {
                if (boxTookIt) ChatInput.Text = _textBeforeDrop;
                var url = (link ?? text)!;
                await AddImagesAsync([() => ImageAttachments.FromUrlAsync(url)]);
                return;
            }
            // Links and text just go into the message (the assistant looks links up itself).
            if (!boxTookIt && !string.IsNullOrWhiteSpace(text)) InsertText(text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Say($"Couldn't add that: {ex.Message}", error: true); }
        finally { deferral.Complete(); }
    }

    private void InsertText(string text)
    {
        var current = ChatInput.Text.TrimEnd();
        ChatInput.Text = current.Length > 0 ? $"{current} {text.Trim()}" : text.Trim();
        ChatInput.Focus(FocusState.Programmatic);
        ChatInput.SelectionStart = ChatInput.Text.Length;
    }

    // ---- The tray of waiting pictures -----------------------------------------------------------

    private void DrawAttachTray()
    {
        AttachTray.Children.Clear();
        foreach (var img in _pending)
        {
            var cell = new Grid { Width = 72, Height = 72 };
            cell.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Res("PanelBorder"),
                Child = new Image { Source = Thumb(img.Jpeg, 144), Stretch = Stretch.UniformToFill },
            });
            var remove = new Button
            {
                Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(5), MinWidth = 0, MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2),
                CornerRadius = new CornerRadius(12),
            };
            ToolTipService.SetToolTip(remove, "Remove");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove picture");
            remove.Click += (_, _) =>
            {
                _pending.Remove(img);
                ImageAttachments.Delete([img.File]);
                DrawAttachTray();
            };
            cell.Children.Add(remove);
            AttachTray.Children.Add(cell);
        }
        if (_preparing > 0)
            AttachTray.Children.Add(new ProgressRing { IsActive = true, Width = 28, Height = 28, Margin = new Thickness(22) });
        AttachTrayScroll.Visibility = AttachTray.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowShareRow();
    }

    /// <summary>Takes the waiting pictures for a message (the tray empties).</summary>
    private List<PendingImage> TakePending()
    {
        var list = _pending.ToList();
        _pending.Clear();
        DrawAttachTray();
        return list;
    }

    /// <summary>Puts pictures back in the tray when they couldn't be sent.</summary>
    private void RestorePending(IEnumerable<PendingImage> images)
    {
        _pending.InsertRange(0, images.Where(i => File.Exists(i.File) && !_pending.Contains(i)));
        DrawAttachTray();
    }

    /// <summary>A small picture from JPEG bytes (decoded at <paramref name="px"/> high; loads in the background).</summary>
    private static BitmapImage Thumb(byte[] jpeg, int px)
    {
        var bi = new BitmapImage { DecodePixelHeight = px };
        _ = LoadAsync();
        return bi;

        async Task LoadAsync()
        {
            try
            {
                using var s = new InMemoryRandomAccessStream();
                await s.WriteAsync(jpeg.AsBuffer());
                s.Seek(0);
                await bi.SetSourceAsync(s);
            }
            catch (Exception) { /* the thumbnail just stays empty */ }
        }
    }

    /// <summary>The pictures in a sent message's bubble; clicking one shows it large.</summary>
    private UIElement BubblePictures(IReadOnlyList<PendingImage> images)
    {
        var row = new WrapPanel { Gap = 6 };
        foreach (var img in images)
        {
            var image = new Image { Source = Thumb(img.Jpeg, 192), Height = 96, Stretch = Stretch.Uniform };
            var button = new Button { Content = image, Padding = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
            ToolTipService.SetToolTip(button, "Show larger");
            button.Click += async (_, _) =>
            {
                if (_desk is null) return;
                await _desk.ShowAsync("Picture", new Image { Source = Thumb(img.Jpeg, 1200), MaxHeight = 600, Stretch = Stretch.Uniform });
            };
            row.Children.Add(button);
        }
        return row;
    }

    // ---- Share actions ----------------------------------------------------------------------------

    private static readonly (string Label, string Action)[] ShareActions =
    [
        ("Save to Notes", "note"), ("Make a to-do", "todo"), ("Remind me…", "remind"), ("Idea evidence", "idea"), ("Send to PMCollab", "pmcollab"),
    ];

    private void BuildShareRow()
    {
        ShareRow.Children.Clear();
        foreach (var (label, action) in ShareActions)
        {
            var b = new Button { Content = label, Padding = new Thickness(10, 4, 10, 5), FontSize = 13 };
            b.Click += async (_, _) => await ShareAsync(action, label);
            ShareRow.Children.Add(b);
        }
    }

    private void ChatInput_TextChanged(object sender, TextChangedEventArgs e) => ShowShareRow();

    private void ShowShareRow() =>
        ShareRow.Visibility = _client is not null && (_pending.Count > 0 || UrlPattern.IsMatch(ChatInput.Text)) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Sends the message's link, text and pictures to /api/share/action. Pictures are uploaded first; when the kiosk
    /// is out of reach the whole action waits in the outbox (pictures on disk) and goes when it's back.
    /// </summary>
    private async Task ShareAsync(string action, string label)
    {
        if (_client is not { } client || _desk is null || _sharing) return;
        if (_preparing > 0) { Say("Still preparing a picture, one moment.", error: false); return; }
        var text = ChatInput.Text.Trim();
        var url = UrlPattern.Match(text) is { Success: true } m ? m.Value.TrimEnd('.', ',', ')', ';', '!', '?') : null;
        string? when = null;
        if (action == "remind")
        {
            when = await _desk.AskTextAsync("Remind me when?", "e.g. tomorrow 9am, Friday afternoon, in 2 hours", ok: "Remind me");
            if (string.IsNullOrWhiteSpace(when)) return;
        }
        if (action == "pmcollab" && !await _desk.ConfirmAsync("Send to PMCollab", "Send this to your PMCollab Brain as a signal?", "Send")) return;

        var body = new JsonObject { ["action"] = action };
        if (text.Length > 0) body["text"] = text;
        if (url is not null) body["url"] = url;
        if (when is not null) body["when"] = when;
        var images = _pending.ToList();

        _sharing = true;
        foreach (var b in ShareRow.Children.OfType<Button>()) b.IsEnabled = false;
        Say($"{label}…", error: false);
        try
        {
            var r = await client.PostAsync("/api/share/action", body, label, files: images.Select(i => i.File).ToList(), slow: true);
            if (!r.Accepted)
            {
                Say($"{label}: {r.Error ?? "the kiosk refused it"}", error: true);
                return;
            }
            Say(r.Queued ? $"{label}: saved, and it'll be sent when the kiosk is reachable." : Str(r.Body, "message") ?? "Done.", error: false);
            // Done (or safely waiting): the message and its pictures are used up.
            ChatInput.Text = "";
            _pending.RemoveAll(images.Contains);
            DrawAttachTray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Say($"{label}: {ex.Message}", error: true); }
        finally
        {
            _sharing = false;
            foreach (var b in ShareRow.Children.OfType<Button>()) b.IsEnabled = true;
        }
    }
}
