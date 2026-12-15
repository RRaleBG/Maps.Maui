using Maps.Maui.Models;
using Maps.Maui.Services;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using System.Text.Json;

namespace Maps.Maui.Views;

/// <summary>Native private messaging between company accounts; the dispatch history remains separate.</summary>
public sealed class PrivateMessagesPage : ContentPage
{
    private readonly MobileApiClient _api;
    private readonly MobileSessionStore _sessions;
    private readonly LiveConnectionService _live;
    private readonly CollectionView _contactsView;
    private readonly ContentView _body = new();
    private readonly VerticalStackLayout _conversation = new() { Spacing = 8, Padding = new Thickness(12) };
    private readonly ScrollView _conversationScroll;
    private readonly Entry _composer = new() { Placeholder = "Napišite poruku…", TextColor = Color.FromArgb("#F0FDF4"), PlaceholderColor = Color.FromArgb("#789B90") };
    private readonly Button _back = new() { Text = "‹ Nazad", IsVisible = false, BackgroundColor = Colors.Transparent, TextColor = Color.FromArgb("#5EEAD4"), Padding = new Thickness(8, 4) };
    private readonly Label _title = new() { Text = "Poruke", FontSize = 20, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#F0FDF4"), VerticalTextAlignment = TextAlignment.Center };
    private readonly Label _status = new() { TextColor = Color.FromArgb("#A7C8BE"), FontSize = 11 };
    private readonly Grid _composerBar = new();
    private List<MessageContact> _contacts = [];
    private List<DirectMessage> _messages = [];
    private MessageContact? _openContact;
    private Guid? _myUserId;
    private bool _loading;
    private readonly string _cacheFolder = Path.Combine(FileSystem.AppDataDirectory, "private-messages");
    private static readonly JsonSerializerOptions CacheOptions = new(JsonSerializerDefaults.Web);

    public PrivateMessagesPage(MobileApiClient api, MobileSessionStore sessions, LiveConnectionService live)
    {
        _api = api;
        _sessions = sessions;
        _live = live;
        Title = "Poruke";
        BackgroundColor = Color.FromArgb("#061B17");

        _contactsView = new CollectionView
        {
            SelectionMode = SelectionMode.Single,
            EmptyView = new Label { Text = "Nema drugih korisnika u sistemu.", TextColor = Color.FromArgb("#A7C8BE"), HorizontalTextAlignment = TextAlignment.Center, Margin = 24 },
            ItemTemplate = new DataTemplate(() =>
            {
                var name = new Label { FontSize = 15, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#F0FDF4") };
                name.SetBinding(Label.TextProperty, nameof(MessageContact.Name));
                var role = new Label { FontSize = 11, TextColor = Color.FromArgb("#5EEAD4") };
                role.SetBinding(Label.TextProperty, nameof(MessageContact.Role));
                var preview = new Label { FontSize = 12, TextColor = Color.FromArgb("#A7C8BE"), LineBreakMode = LineBreakMode.TailTruncation };
                preview.SetBinding(Label.TextProperty, nameof(MessageContact.LastText));
                var unread = new Label { FontSize = 11, FontAttributes = FontAttributes.Bold, TextColor = Color.FromArgb("#03251C"), BackgroundColor = Color.FromArgb("#10B981"), Padding = new Thickness(7, 3), HorizontalOptions = LayoutOptions.End };
                unread.SetBinding(Label.TextProperty, new Binding(nameof(MessageContact.Unread), stringFormat: "{0} nepročitano"));
                var stack = new VerticalStackLayout { Spacing = 3, Children = { name, role, preview, unread } };
                return new Border { BackgroundColor = Color.FromArgb("#102D26"), Stroke = Color.FromArgb("#31594D"), Padding = 12, Margin = new Thickness(12, 5), Content = stack };
            })
        };
        _contactsView.SelectionChanged += async (_, args) =>
        {
            if (args.CurrentSelection.FirstOrDefault() is MessageContact contact)
            {
                _contactsView.SelectedItem = null;
                await OpenConversationAsync(contact);
            }
        };
        _conversationScroll = new ScrollView { Content = _conversation };
        _back.Clicked += (_, _) => ShowContacts();

        var refresh = new ToolbarItem("Osveži", null, async () => await LoadContactsAsync());
        var dispatch = new ToolbarItem("Dispečing", null, async () =>
            await Navigation.PushModalAsync(new NavigationPage(new DispatchChatPage(_api, _live))));
        ToolbarItems.Add(refresh);
        ToolbarItems.Add(dispatch);

        var header = new HorizontalStackLayout
        {
            Spacing = 8,
            Padding = new Thickness(12, 8),
            Children = { _back, _title }
        };
        _composerBar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        _composerBar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _composerBar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        _composerBar.ColumnSpacing = 6;
        _composerBar.Padding = new Thickness(10);
        var attach = new Button { Text = "＋", BackgroundColor = Color.FromArgb("#16483B"), TextColor = Color.FromArgb("#D1FAE5"), WidthRequest = 42 };
        var send = new Button { Text = "Pošalji", BackgroundColor = Color.FromArgb("#10B981"), TextColor = Color.FromArgb("#03251C"), FontAttributes = FontAttributes.Bold };
        attach.Clicked += async (_, _) => await SendFileAsync();
        send.Clicked += async (_, _) => await SendAsync();
        _composerBar.Children.Add(_composer);
        _composerBar.Children.Add(attach);
        _composerBar.Children.Add(send);
        Grid.SetColumn(attach, 1);
        Grid.SetColumn(send, 2);
        var footer = new VerticalStackLayout { Spacing = 2, Children = { _status, _composerBar } };

        var layout = new Grid
        {
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) },
            Children = { header, _body, footer }
        };
        Grid.SetRow(_body, 1);
        Grid.SetRow(footer, 2);
        Content = layout;

        ShowContacts();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var session = await _sessions.GetAsync();
        _myUserId = session?.User.Id;
        _live.DirectMessageReceived += OnDirectMessageReceived;
        _live.DirectMessagesRead += OnDirectMessagesRead;
        if (_openContact is null) await LoadContactsAsync();
        else await LoadConversationAsync();
    }

    protected override void OnDisappearing()
    {
        _live.DirectMessageReceived -= OnDirectMessageReceived;
        _live.DirectMessagesRead -= OnDirectMessagesRead;
        base.OnDisappearing();
    }

    private void ShowContacts()
    {
        _openContact = null;
        _title.Text = "Poruke";
        _back.IsVisible = false;
        _composerBar.IsVisible = false;
        _body.Content = _contactsView;
    }

    private void ShowConversation()
    {
        _title.Text = _openContact?.Name ?? "Razgovor";
        _back.IsVisible = true;
        _composerBar.IsVisible = true;
        _body.Content = _conversationScroll;
    }

    private async Task LoadContactsAsync()
    {
        if (_loading) return;
        try
        {
            _loading = true;
            _status.Text = "Učitavanje kontakata…";
            _contacts = await _api.GetMessageContactsAsync() ?? [];
            await SaveCacheAsync("contacts.json", _contacts);
            _contactsView.ItemsSource = _contacts;
            _status.Text = $"{_contacts.Count} kontakata";
        }
        catch (Exception ex)
        {
            _contacts = await LoadCacheAsync<List<MessageContact>>("contacts.json") ?? [];
            _contactsView.ItemsSource = _contacts;
            _status.Text = _contacts.Count > 0
                ? "Bez veze · prikazana je sačuvana lista kontakata"
                : ex.Message;
        }
        finally { _loading = false; }
    }

    private async Task OpenConversationAsync(MessageContact contact)
    {
        _openContact = contact;
        _messages = [];
        ShowConversation();
        await LoadConversationAsync();
    }

    private async Task LoadConversationAsync()
    {
        var contact = _openContact;
        if (contact is null) return;
        try
        {
            var loaded = await _api.GetDirectConversationAsync(contact.UserId) ?? [];
            if (_openContact?.UserId != contact.UserId) return;
            _messages = loaded;
            await SaveCacheAsync($"conversation-{contact.UserId:N}.json", _messages);
            RenderMessages();
            if (_messages.Any(m => m.SenderUserId == contact.UserId && m.ReadAt is null))
                await _api.MarkDirectReadAsync(contact.UserId);
            _status.Text = $"{_messages.Count} poruka · osveženo {DateTime.Now:HH:mm}";
        }
        catch (Exception ex)
        {
            if (_openContact?.UserId != contact.UserId) return;
            _messages = await LoadCacheAsync<List<DirectMessage>>($"conversation-{contact.UserId:N}.json") ?? _messages;
            RenderMessages();
            _status.Text = _messages.Count > 0 ? "Bez veze · prikazane su sačuvane poruke" : ex.Message;
        }
    }

    private void RenderMessages()
    {
        _conversation.Children.Clear();
        foreach (var message in _messages.OrderBy(m => m.CreatedAt))
        {
            var mine = message.SenderUserId == _myUserId;
            var bubble = new VerticalStackLayout { Spacing = 5 };
            bubble.Children.Add(new Label
            {
                Text = mine ? "Vi" : message.SenderName ?? _openContact?.Name ?? "Korisnik",
                FontSize = 10,
                FontAttributes = FontAttributes.Bold,
                TextColor = Color.FromArgb("#5EEAD4")
            });
            if (!string.IsNullOrWhiteSpace(message.Text))
                bubble.Children.Add(new Label { Text = message.Text, FontSize = 14, TextColor = Color.FromArgb("#F0FDF4") });
            if (message.Attachment is { } attachment)
            {
                var open = new Button
                {
                    Text = $"Otvori prilog · {attachment.Name}",
                    FontSize = 12,
                    BackgroundColor = Color.FromArgb("#16483B"),
                    TextColor = Color.FromArgb("#D1FAE5"),
                    Padding = new Thickness(8, 5)
                };
                open.Clicked += async (_, _) => await OpenAttachmentAsync(message.Id, attachment.Name);
                bubble.Children.Add(open);
            }
            bubble.Children.Add(new Label
            {
                Text = message.CreatedAt.ToLocalTime().ToString("dd.MM. HH:mm") + (mine && message.ReadAt is not null ? " · pročitano" : string.Empty),
                FontSize = 10,
                TextColor = Color.FromArgb("#789B90"),
                HorizontalTextAlignment = TextAlignment.End
            });
            _conversation.Children.Add(new Border
            {
                BackgroundColor = mine ? Color.FromArgb("#16483B") : Color.FromArgb("#102D26"),
                Stroke = Color.FromArgb("#31594D"),
                Padding = 11,
                Margin = new Thickness(mine ? 40 : 0, 3, mine ? 0 : 40, 3),
                Content = bubble
            });
        }
        MainThread.BeginInvokeOnMainThread(async () => await _conversationScroll.ScrollToAsync(0, double.MaxValue, false));
    }

    private async Task SendAsync()
    {
        var text = _composer.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text) || _openContact is null) return;
        try
        {
            _composer.IsEnabled = false;
            await _api.SendDirectAsync(_openContact.UserId, text);
            _composer.Text = string.Empty;
            await LoadConversationAsync();
        }
        catch (Exception ex) { _status.Text = $"Poruka nije poslata: {ex.Message}"; }
        finally { _composer.IsEnabled = true; }
    }

    private async Task SendFileAsync()
    {
        var contact = _openContact;
        if (contact is null) return;
        try
        {
            var file = await FilePicker.Default.PickAsync();
            if (file is null) return;
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            var contentType = extension switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".pdf" => "application/pdf",
                _ => null
            };
            if (contentType is null)
            {
                await DisplayAlert("Prilog", "Dozvoljeni su JPG, PNG i PDF fajlovi.", "U redu");
                return;
            }

            await using var input = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length))) > 0)
            {
                if (memory.Length + read > 10 * 1024 * 1024)
                {
                    await DisplayAlert("Prilog", "Fajl ne sme biti veći od 10 MB.", "U redu");
                    return;
                }
                await memory.WriteAsync(buffer.AsMemory(0, read));
            }
            await _api.SendDirectFileAsync(contact.UserId, file.FileName, contentType, memory.ToArray(), _composer.Text);
            _composer.Text = string.Empty;
            await LoadConversationAsync();
        }
        catch (Exception ex) { _status.Text = $"Prilog nije poslat: {ex.Message}"; }
    }

    private async Task OpenAttachmentAsync(Guid messageId, string fileName)
    {
        try
        {
            var result = await _api.DownloadDirectAttachmentAsync(messageId);
            var safeName = new string(fileName.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
            var path = Path.Combine(FileSystem.CacheDirectory, string.IsNullOrWhiteSpace(safeName) ? "attachment" : safeName);
            await File.WriteAllBytesAsync(path, result.Bytes);
            await Launcher.Default.OpenAsync(new OpenFileRequest(fileName, new ReadOnlyFile(path)));
        }
        catch (Exception ex) { await DisplayAlert("Prilog", ex.Message, "Zatvori"); }
    }

    private async Task SaveCacheAsync<T>(string name, T value)
    {
        try
        {
            Directory.CreateDirectory(_cacheFolder);
            await File.WriteAllTextAsync(Path.Combine(_cacheFolder, name), JsonSerializer.Serialize(value, CacheOptions));
        }
        catch (IOException) { }
    }

    private async Task<T?> LoadCacheAsync<T>(string name)
    {
        try
        {
            var path = Path.Combine(_cacheFolder, name);
            return File.Exists(path)
                ? JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path), CacheOptions)
                : default;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { return default; }
    }

    private void OnDirectMessageReceived(DirectMessage message)
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            if (_myUserId is null) return;
            var other = message.SenderUserId == _myUserId ? message.RecipientUserId : message.SenderUserId;
            if (_openContact?.UserId == other && _messages.All(m => m.Id != message.Id))
            {
                _messages.Add(message);
                await SaveCacheAsync($"conversation-{other:N}.json", _messages);
                RenderMessages();
                if (message.SenderUserId != _myUserId)
                    await _api.MarkDirectReadAsync(other);
            }
            else
            {
                await LoadContactsAsync();
            }
        });
    }

    private void OnDirectMessagesRead(DirectMessagesRead read)
    {
        if (_openContact?.UserId == read.ReaderUserId)
            MainThread.BeginInvokeOnMainThread(async () => await LoadConversationAsync());
    }
}
