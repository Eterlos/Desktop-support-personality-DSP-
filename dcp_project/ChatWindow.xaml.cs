using System.ComponentModel;
using System.Windows.Automation;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Speech;

namespace dcp_project;

public partial class ChatWindow : Window
{
    internal event EventHandler<ApiMethodExecutedEventArgs>? ApiMethodExecuted;

    private readonly LocalChatBackend _backend = new(LocalOllama.BaseUrl, jsonResponses: true);
    private readonly CancellationTokenSource _lifetime = new();
    private ChatSession _session = null!;
    private readonly SqliteChatHistoryStore _history = new();
    private bool _updatingConversations;
    private readonly List<ChatAttachment> _attachments = [];
    private ModelInputCapabilities? _inputCapabilities;
    private string _capabilitiesError = "Сначала выберите модель.";
    private readonly ChatJournal _journal;
    private readonly ApiMethodDispatcher _apiDispatcher;
    private readonly Stopwatch _elapsed = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly SpeechRecognitionService _speech = new();
    private MicrophoneRecorder? _recorder;
    private Task _voiceTask = Task.CompletedTask;
    private bool _voiceRecording;
    private bool _voiceActive;
    private bool _updatingModels;
    private CancellationTokenSource? _request;
    private Task _initialization = Task.CompletedTask;
    private Task _sending = Task.CompletedTask;
    private bool _ready;
    private bool _busy;
    private bool _shutdown;
    private bool _greetingAttempted;
    private ApiMethodExecutedEventArgs? _lastTaskCreateExecution;

    public ChatWindow()
    {
        var conversationId = Guid.NewGuid().ToString();
        _journal = new ChatJournal(conversationId);

        var database = new DatabaseService();
        _apiDispatcher = new ApiMethodDispatcher();
        ApiMethodRegistration.RegisterAll(_apiDispatcher, database);
        _apiDispatcher.MethodExecuted += (_, args) =>
        {
            if (args.Name == "task.create") _lastTaskCreateExecution = args;
            ApiMethodExecuted?.Invoke(this, args);
        };

        InitializeComponent();
        RefreshMicrophones();
        CommandManager.AddPreviewExecutedHandler(MessageInput, MessageInput_PreviewExecuted);
        CommandManager.AddPreviewCanExecuteHandler(MessageInput, MessageInput_PreviewCanExecute);
        _timer.Tick += (_, _) =>
        {
            UpdateElapsed();
            if (_voiceRecording && _elapsed.Elapsed.TotalSeconds >= 60)
                _ = StopVoiceRecordingAsync();
        };
        Loaded += async (_, _) => await PrepareAsync();
    }

    internal Task PrepareAsync()
    {
        if (_shutdown || _busy || _ready) return _initialization;
        _initialization = InitializeAsync();
        return _initialization;
    }

    private async Task InitializeAsync()
    {
        _ready = false;
        _busy = true;
        UpdateButtons();
        SetStatus("Получение локальных моделей Ollama…");
        try
        {
            if (_session is null) await RestoreConversationsAsync();
            var session = _session ?? throw new InvalidOperationException("Не удалось открыть историю.");
            UserInstructions.EnsureExists();
            CommandCatalog.Load(Path.Combine(AppContext.BaseDirectory, "commands.json"));
            await LocalOllama.EnsureRunningAsync(_lifetime.Token);
            var models = await LocalOllama.GetModelsAsync(_lifetime.Token);
            if (_shutdown) return;
            _updatingModels = true;
            try
            {
                ModelPicker.ItemsSource = models;
                ModelPicker.SelectedItem = models.Contains(session.Model) ? session.Model : models.Count == 1 ? models[0] : null;
            }
            finally { _updatingModels = false; }
            if (ModelPicker.SelectedItem is string selected)
                await LoadModelAsync(selected);
            else SetStatus(models.Count == 0
                ? "Нет локальных моделей. Установите модель в Ollama и обновите список."
                : "Выберите локальную модель. История диалога сохраняется при переключении.");
            if (IsVisible) MessageInput.Focus();
        }
        catch (OperationCanceledException) when (_shutdown) { }
        catch (Exception exception)
        {
            if (!_shutdown) SetStatus($"Не удалось подключиться: {exception.Message}");
        }
        finally { _busy = false; if (!_shutdown) UpdateButtons(); }
    }

    private async Task LoadModelAsync(string model)
    {
        _ready = false;
        SetStatus($"Загрузка {model}…");
        await LocalOllama.PrepareModelAsync(model, _lifetime.Token);
        await _session.SelectModelAsync(model, _lifetime.Token);
        if (_shutdown) return;
        _inputCapabilities = null;
        try { _inputCapabilities = await LocalOllama.GetCapabilitiesAsync(model, _lifetime.Token); }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { _capabilitiesError = "Не удалось проверить возможности модели: " + exception.Message; }
        _ready = true;
        SetStatus($"Готово · {model}");
        await GreetOnceAsync();
    }

    private Task GreetOnceAsync()
    {
        if (_greetingAttempted || _shutdown) return Task.CompletedTask;
        _greetingAttempted = true;
        _sending = SendCoreAsync(ChatSession.GreetingRequest, true);
        return _sending;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _shutdown) return;
        _initialization = InitializeAsync();
        await _initialization;
    }

    private async void ModelPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingModels || _busy || _shutdown || ModelPicker.SelectedItem is not string model) return;
        _initialization = SwitchModelAsync(model);
        await _initialization;
    }

    private async Task SwitchModelAsync(string model)
    {
        _busy = true;
        UpdateButtons();
        try { await LoadModelAsync(model); }
        catch (OperationCanceledException) when (_shutdown) { }
        catch (Exception exception)
        {
            if (!_shutdown) SetStatus($"Не удалось выбрать модель: {exception.Message}");
        }
        finally { _busy = false; if (!_shutdown) UpdateButtons(); }
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _busy || _shutdown || string.IsNullOrWhiteSpace(MessageInput.Text) && _attachments.Count == 0) return;
        var text = string.IsNullOrWhiteSpace(MessageInput.Text) ? "Изучи приложенные файлы." : MessageInput.Text.Trim();
        _sending = SendAsync(text);
        await _sending;
    }

    private Task SendAsync(string text) => SendCoreAsync(text, false);

    private async Task SendCoreAsync(string text, bool greeting)
    {
        if (!greeting && _attachments.Any(item => item.Text is not null) && _inputCapabilities?.Text != true)
        { SetStatus("Поддержка текстовых вложений у текущей модели не подтверждена. Удалите вложения или выберите другую модель."); return; }
        if (!greeting && _attachments.Any(item => item.Image is not null) && _inputCapabilities?.Vision != true)
        { SetStatus("Текущая модель не поддерживает эти изображения. Удалите вложения или выберите vision-модель."); return; }
        var attachments = greeting ? Array.Empty<ChatAttachment>() : _attachments.ToArray();
        var attachedText = attachments.Length == 0 ? null : string.Join("\n\n", attachments.Select(item =>
            $"Файл: {item.Name}\n{item.Text ?? "[Изображение приложено к сообщению]"}"));
        var displayText = text + (attachments.Length == 0 ? "" : "\n\n📎 " + string.Join(" · ", attachments.Select(item => item.Name)));
        var images = attachments.Where(item => item.Image is not null).Select(item => item.Image!).ToArray();
        _busy = true;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _elapsed.Restart();
        UpdateElapsed();
        _timer.Start();
        UpdateButtons();
        if (!greeting)
        {
            MessageInput.Clear();
            _attachments.Clear(); UpdateAttachmentSummary();
            AppendMessage(Environment.MachineName, displayText, false);
        }
        SetStatus(greeting ? "DSP готовит приветствие…" : "Модель отвечает…");
        try
        {
            _lastTaskCreateExecution = null;
            var reply = await _session.ReplyAsync(text, _request.Token, attachedText, images.Length == 0 ? null : images, _inputCapabilities?.Vision == true, displayText);
            if (_shutdown) return;
            if (_lastTaskCreateExecution is not null)
            {
                reply = FormatTaskCreateConfirmation(_lastTaskCreateExecution);
            }
            else if (!greeting && attachments.Length == 0 && TaskCreateFallback.IsExplicitCreateIntent(text))
            {
                reply = "Я не добавил задачу: название, дата или время не удалось безопасно разобрать. " +
                        "Напишите, например: «Добавь задачу \"Название\" на 07.12.2026 в 09:30, приоритет 1».";
            }
            AppendMessage("DSP", reply, true);
            await RefreshConversationsAsync();
            SetStatus($"Готово · {_session.Model}");
        }
        catch (OperationCanceledException)
        {
            if (!_shutdown) { Append("Запрос отменён."); SetStatus("Запрос отменён. Можно написать снова."); }
        }
        catch (Exception exception)
        {
            if (!_shutdown) { Append($"Ошибка: {exception.Message}"); SetStatus("Ошибка запроса. Можно повторить."); }
        }
        finally
        {
            _elapsed.Stop();
            _timer.Stop();
            UpdateElapsed();
            _request.Dispose();
            _request = null;
            _busy = false;
            if (!_shutdown)
            {
                UpdateButtons(); MessageInput.Focus();
                if (_journal.LastError is { } error) Append(error);
            }
        }
    }

    private async Task<string?> TryHandleTaskCreateFallbackAsync(string text, CancellationToken cancellationToken)
    {
        if (!TaskCreateFallback.TryParse(text, out var request) || request is null)
            return null;

        _journal.Write("fallback_task_create", new { source = "explicit_user_request", arguments = request.Arguments });
        _journal.Write("command_started", new { name = "task.create", arguments = request.Arguments });
        var result = await _apiDispatcher.ExecuteAsync("task.create", request.Arguments, cancellationToken);
        _journal.Write("command_completed", new { name = "task.create", result });
        return FormatTaskCreateConfirmation(request.Title, request.DeadlineLocal, request.Priority, result);
    }

    private static string FormatTaskCreateConfirmation(ApiMethodExecutedEventArgs execution)
    {
        var title = execution.Arguments.TryGetProperty("title", out var titleElement) &&
                    titleElement.ValueKind == JsonValueKind.String
            ? titleElement.GetString() ?? "задача"
            : "задача";
        DateTimeOffset? deadline = null;
        if (execution.Arguments.TryGetProperty("deadline", out var deadlineElement) &&
            deadlineElement.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(deadlineElement.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsedDeadline))
            deadline = parsedDeadline.ToLocalTime();
        var priority = execution.Arguments.TryGetProperty("priority", out var priorityElement) &&
                       priorityElement.ValueKind == JsonValueKind.Number
            ? priorityElement.GetInt32()
            : 1;
        return FormatTaskCreateConfirmation(title, deadline, priority, execution.Result);
    }

    private static string FormatTaskCreateConfirmation(string title, DateTimeOffset? deadline, int priority, object? result)
    {
        var resultJson = result is null ? default : JsonSerializer.SerializeToElement(result);
        var id = resultJson.ValueKind == JsonValueKind.Object && resultJson.TryGetProperty("id", out var idElement)
            ? $" · ID {idElement}"
            : string.Empty;
        var deadlineText = deadline.HasValue
            ? $" Дедлайн: {deadline.Value.LocalDateTime:dd.MM.yyyy HH:mm} (местное время)."
            : " Без дедлайна.";
        var priorityText = priority switch
        {
            1 => "высокий",
            2 => "выше обычного",
            3 => "обычный",
            4 => "пониженный",
            _ => "низкий"
        };
        return $"Задача «{title}» добавлена в базу.{deadlineText} Приоритет: {priority} ({priorityText}).{id}";
    }

    private void MessageInput_PreviewCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        try
        {
            // TextBox normally refuses Paste when the clipboard contains only a bitmap/file list.
            if (!Clipboard.ContainsImage() && !Clipboard.ContainsFileDropList()) return;
            e.CanExecute = !_busy && !_shutdown;
            e.Handled = true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { e.CanExecute = false; e.Handled = true; }
    }

    private async void MessageInput_PreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        try
        {
            if (Clipboard.ContainsImage())
            {
                e.Handled = true;
                if (_busy || !_ready || _inputCapabilities is null) { SetStatus("Сначала дождитесь проверки модели."); return; }
                if (_inputCapabilities.Vision != true) { SetStatus("Эта модель не поддерживает изображения. Выберите vision-модель."); return; }
                if (_attachments.Count >= 4 || _attachments.Count(item => item.Image is not null) >= 2)
                { SetStatus("Достигнут лимит вложений: до четырёх файлов, до двух изображений."); return; }
                var image = Clipboard.GetImage();
                if (image is null) { SetStatus("Не удалось прочитать изображение из буфера обмена."); return; }
                _attachments.Add(ChatAttachment.FromClipboardImage(image, _inputCapabilities));
                UpdateAttachmentSummary();
                SetStatus("Изображение прикреплено. Добавьте вопрос и нажмите отправку.");
            }
            else if (Clipboard.ContainsFileDropList())
            {
                e.Handled = true;
                await AddAttachmentsAsync(Clipboard.GetFileDropList().Cast<string>().ToArray());
            }
            // Plain text uses the normal TextBox paste command, preserving the selection/caret.
        }
        catch (Exception exception) { e.Handled = true; if (!_shutdown) SetStatus($"Не удалось вставить: {exception.Message}"); }
    }

    private async void AutoTitle_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _busy || _shutdown || _session.Model is not string model) return;
        _sending = AutoTitleAsync(model);
        await _sending;
    }

    private async Task AutoTitleAsync(string model)
    {
        _busy = true;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _elapsed.Restart(); _timer.Start(); UpdateButtons();
        var renamed = 0;
        var failed = 0;
        var cancelled = false;
        try
        {
            var generator = new ChatTitleGenerator(_backend);
            var chats = await _history.ListAsync(_request.Token);
            for (var index = 0; index < chats.Count; index++)
            {
                _request.Token.ThrowIfCancellationRequested();
                SetStatus($"Названия бесед: {index + 1} из {chats.Count}…");
                try
                {
                    var history = await _history.ReadAsync(chats[index].Id, _request.Token);
                    var title = await generator.GenerateAsync(model, history, _request.Token);
                    _request.Token.ThrowIfCancellationRequested();
                    if (title is null) continue;
                    await _history.RenameAsync(chats[index].Id, title, _request.Token);
                    renamed++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    failed++;
                    _journal.Write("title_generation_failed", new { conversationId = chats[index].Id, error = exception.Message });
                }
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        catch (Exception exception) { failed++; if (!_shutdown) SetStatus($"Ошибка автонаименования: {exception.Message}"); }
        finally
        {
            _elapsed.Stop(); _timer.Stop(); UpdateElapsed();
            _request.Dispose(); _request = null;
            if (!_shutdown)
            {
                try { await RefreshConversationsAsync(); }
                catch (Exception exception) { failed++; _journal.Write("title_refresh_failed", new { error = exception.Message }); }
                SetStatus($"{(cancelled ? "Автонаименование остановлено." : "Автонаименование завершено.")} Названо: {renamed}. Ошибок: {failed}.");
            }
            _busy = false;
            if (!_shutdown) UpdateButtons();
        }
    }

    private void UpdateAttachmentSummary()
    {
        AttachmentSummary.Text = string.Join(" · ", _attachments.Select(item => item.Name));
        AttachmentStrip.Visibility = _attachments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Attachment_Click(object sender, RoutedEventArgs e) => AttachmentPopup.IsOpen = !AttachmentPopup.IsOpen;
    private void ClearAttachments_Click(object sender, RoutedEventArgs e) { _attachments.Clear(); UpdateAttachmentSummary(); }

    private async void PickAttachment_Click(object sender, RoutedEventArgs e)
    {
        AttachmentPopup.IsOpen = false;
        var image = ReferenceEquals(sender, ImageAttachmentButton);
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true,
            Filter = image ? "Изображения|*.png;*.jpg;*.jpeg" : "Текстовые файлы|" + string.Join(";", ChatAttachment.TextExtensions.Select(ext => "*" + ext)) };
        if (dialog.ShowDialog(this) == true) await AddAttachmentsAsync(dialog.FileNames);
    }

    private async Task AddAttachmentsAsync(string[] paths)
    {
        if (_busy || !_ready || _inputCapabilities is null) { SetStatus("Сначала дождитесь проверки модели."); return; }
        if (_attachments.Count + paths.Length > 4) { SetStatus("Можно приложить до четырёх файлов."); return; }
        _busy = true; UpdateButtons();
        try
        {
            var added = new List<ChatAttachment>();
            foreach (var path in paths) added.Add(await ChatAttachment.ReadAsync(path, _inputCapabilities, _lifetime.Token));
            if (_attachments.Concat(added).Sum(item => item.Text?.Length ?? 0) > ChatAttachment.MaxTextCharacters)
                throw new InvalidOperationException("Суммарный лимит вложений — 12 000 символов. Файлы не добавлены.");
            if (_attachments.Concat(added).Count(item => item.Image is not null) > 2)
                throw new InvalidOperationException("Можно приложить до двух изображений.");
            _attachments.AddRange(added); UpdateAttachmentSummary();
            SetStatus("Вложения готовы. Добавьте вопрос и нажмите отправку.");
        }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Не удалось прикрепить: {exception.Message}"); }
        finally { _busy = false; if (!_shutdown) UpdateButtons(); }
    }

    private void Attachment_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] paths && CanDropAttachments(paths)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private bool CanDropAttachments(string[] paths) => !_busy && _ready && _inputCapabilities is not null &&
        paths.Length > 0 && _attachments.Count + paths.Length <= 4 &&
        paths.All(path => File.Exists(path) && ChatAttachment.SupportsFormat(path, _inputCapabilities)) &&
        _attachments.Count(item => item.Image is not null) +
            paths.Count(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg") <= 2;

    private async void Attachment_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        if (!CanDropAttachments(paths))
        {
            e.Effects = DragDropEffects.None;
            SetStatus("Эти файлы сейчас недоступны: проверьте формат, возможности модели и число вложений.");
            return;
        }
        await AddAttachmentsAsync(paths);
    }

    private void MicrophoneSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        RefreshMicrophones();
        MicrophoneSettingsPopup.IsOpen = !MicrophoneSettingsPopup.IsOpen;
    }

    private void Conversation_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        var item = ItemsControl.ContainerFromElement(ConversationPicker, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item is not null) item.IsSelected = true;
        else e.Handled = true;
    }

    private void Conversation_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_busy || ConversationPicker.SelectedItem is null) e.Handled = true;
    }

    private string? PromptChatTitle(string current)
    {
        var input = new TextBox { Text = current, MaxLength = 120, Padding = new Thickness(8),
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(25,26,31)),
            Foreground = System.Windows.Media.Brushes.White, CaretBrush = System.Windows.Media.Brushes.White };
        var dialog = new Window { Title = "Переименовать беседу", Owner = this, Width = 380,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background,
            Foreground = Foreground, Resources = Resources, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Название беседы", Margin = new Thickness(0,0,0,8) });
        panel.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0,14,0,0) };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0,0,8,0) };
        var save = new Button { Content = "Сохранить", IsDefault = true };
        save.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; };
        buttons.Children.Add(cancel); buttons.Children.Add(save); panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    private sealed record AudioInputDevice(int Id, string Name);

    private void RefreshMicrophones()
    {
        var selected = MicrophonePicker.SelectedValue is int id ? id : -1;
        var devices = new List<AudioInputDevice> { new(-1, "Микрофон Windows по умолчанию") };
        try
        {
            for (var i = 0; i < NAudio.Wave.WaveInEvent.DeviceCount; i++)
                devices.Add(new(i, NAudio.Wave.WaveInEvent.GetCapabilities(i).ProductName));
        }
        catch (Exception exception) { SetStatus($"Не удалось получить список микрофонов: {exception.Message}"); }
        MicrophonePicker.ItemsSource = devices;
        MicrophonePicker.SelectedValue = devices.Any(item => item.Id == selected) ? selected : -1;
    }

    private void MicrophonePicker_DropDownOpened(object sender, EventArgs e) => RefreshMicrophones();

    private async void RenameChat_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _shutdown || _session is null) return;
        var title = PromptChatTitle((ConversationPicker.SelectedItem as SavedConversation)?.Title ?? "");
        if (title is null) return;
        title = title.Trim();
        if (title.Length == 0) { SetStatus("Введите название беседы."); return; }
        _busy = true;
        UpdateButtons();
        try
        {
            await _history.RenameAsync(_session.ConversationId, title, _lifetime.Token);
            await RefreshConversationsAsync();
            SetStatus("Название беседы сохранено.");
        }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Не удалось переименовать чат: {exception.Message}"); }
        finally { _busy = false; if (!_shutdown) UpdateButtons(); }
    }

    private async void Microphone_Click(object sender, RoutedEventArgs e)
    {
        if (_shutdown) return;
        if (_voiceRecording) { await StopVoiceRecordingAsync(); return; }
        if (_busy) return;
        _voiceTask = VoiceInputAsync();
        await _voiceTask;
    }

    private async Task StopVoiceRecordingAsync()
    {
        if (!_voiceRecording || _recorder is null) return;
        _voiceRecording = false;
        UpdateButtons();
        SetStatus("Распознавание русской речи…");
        try { await _recorder.StopAsync(); }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Ошибка микрофона: {exception.Message}"); }
    }

    private async Task VoiceInputAsync()
    {
        if (!_speech.IsInstalled && MessageBox.Show(this,
                "Для голосового ввода нужна локальная модель Whisper base (около 142 МиБ). " +
                "Скачать её сейчас? Интернет нужен только для установки. " +
                "После загрузки нажмите «Микрофон» ещё раз.",
                "Модель распознавания речи", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        MicrophoneSettingsPopup.IsOpen = false;
        _busy = true;
        _voiceActive = true;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _elapsed.Restart();
        _timer.Start();
        UpdateButtons();
        try
        {
            if (!_speech.IsInstalled)
            {
                SetStatus("Загрузка модели распознавания речи…");
                await _speech.InstallAsync(new Progress<string>(text =>
                {
                    if (!_shutdown && _voiceActive) SetStatus(text);
                }), _request.Token);
                SetStatus("Модель речи готова. Нажмите «Микрофон», чтобы начать запись.");
                return;
            }
            var recorder = new MicrophoneRecorder(deviceNumber: MicrophonePicker.SelectedValue is int id ? id : -1);
            recorder.Start();
            _recorder = recorder;
            _voiceRecording = true;
            _elapsed.Restart();
            UpdateButtons();
            SetStatus("Идёт запись (до 60 секунд). Нажмите кнопку записи повторно или «Стоп» для отмены.");
            await recorder.Completion.WaitAsync(_request.Token);
            _voiceRecording = false;
            UpdateButtons();
            SetStatus("Распознавание русской речи…");
            var text = await _speech.RecognizeAsync(recorder.FilePath, _request.Token);
            _request.Token.ThrowIfCancellationRequested();
            if (_shutdown) return;
            if (string.IsNullOrWhiteSpace(text)) SetStatus("Речь не распознана. Попробуйте говорить ближе к микрофону.");
            else
            {
                MessageInput.Text = string.IsNullOrWhiteSpace(MessageInput.Text) ? text : MessageInput.Text.TrimEnd() + " " + text;
                MessageInput.CaretIndex = MessageInput.Text.Length;
                SetStatus("Текст распознан. Проверьте его и нажмите «Отправить».");
            }
        }
        catch (OperationCanceledException) { if (!_shutdown) SetStatus("Голосовой ввод отменён. Текст не отправлен."); }
        catch (Exception exception)
        {
            if (!_shutdown) SetStatus($"Ошибка голосового ввода: {exception.Message}. Проверьте микрофон и доступ к нему в Windows.");
        }
        finally
        {
            _voiceRecording = false;
            if (_recorder is not null)
            {
                try { await _recorder.DisposeAsync(); }
                catch (Exception exception) { if (!_shutdown) SetStatus($"Ошибка остановки микрофона: {exception.Message}"); }
                _recorder = null;
            }
            _elapsed.Stop();
            _timer.Stop();
            UpdateElapsed();
            _voiceActive = false;
            _request.Dispose();
            _request = null;
            _busy = false;
            if (!_shutdown) { UpdateButtons(); MessageInput.Focus(); }
        }
    }

    private void UpdateElapsed()
    {
        var elapsed = _elapsed.Elapsed;
        ElapsedText.Text = $"{(_voiceRecording ? "Запись" : _voiceActive ? "Голосовой ввод" : "Время запроса")}: {(long)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}.{elapsed.Milliseconds:000}";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Hide_Click(object sender, RoutedEventArgs e) => Hide();

    private void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusIndicator.Fill = text.StartsWith("Готово", StringComparison.Ordinal)
            ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(75, 190, 132))
            : text.StartsWith("Ошибка", StringComparison.Ordinal) || text.StartsWith("Не удалось", StringComparison.Ordinal)
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(225, 91, 103))
                : text.StartsWith("Остановка", StringComparison.Ordinal) || text.StartsWith("Запрос отменён", StringComparison.Ordinal)
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(214, 169, 77))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(57, 160, 220));
    }

    private void BehaviorLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        e.Handled = true;
        BehaviorFileLink.Open();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1) DragMove();
    }

    private void Append(string text)
    {
        MarkdownChatRenderer.Append(Transcript.Document, "", text, false);
        Transcript.ScrollToEnd();
    }

    private void AppendMessage(string author, string text, bool markdown)
    {
        MarkdownChatRenderer.Append(Transcript.Document, author, text, markdown);
        Transcript.ScrollToEnd();
    }

    private void UpdateButtons()
    {
        AttachmentButton.IsEnabled = _ready && !_busy && (_inputCapabilities?.Text == true || _inputCapabilities?.Vision == true);
        AttachmentButton.ToolTip = _inputCapabilities is null ? _capabilitiesError : "Прикрепить файл";
        TextAttachmentButton.IsEnabled = _ready && !_busy && _inputCapabilities?.Text == true;
        TextAttachmentButton.ToolTip = _inputCapabilities is null ? _capabilitiesError : _inputCapabilities.Text ? "TXT, Markdown, JSON, CSV и исходники" : "Модель не поддерживает текстовый ввод.";
        ImageAttachmentButton.IsEnabled = _ready && !_busy && _inputCapabilities?.Vision == true;
        ImageAttachmentButton.ToolTip = _inputCapabilities is null ? _capabilitiesError : _inputCapabilities.Vision ? "PNG и JPEG" : "Эта модель не поддерживает изображения. Выберите vision-модель.";
        ClearAttachmentsButton.IsEnabled = !_busy;
        MicrophonePicker.IsEnabled = !_busy;
        MicrophoneSettingsButton.IsEnabled = !_busy;
        AutoTitleButton.IsEnabled = _ready && !_busy && _session is not null;
        MicrophoneButton.IsEnabled = !_busy || _voiceRecording;
        MicrophoneButton.Content = _voiceRecording ? "\uE73B" : "\uE720";
        MicrophoneButton.ToolTip = _voiceRecording ? "Завершить запись и распознать речь" : "Записать речь";
        AutomationProperties.SetName(MicrophoneButton, _voiceRecording ? "Завершить запись" : "Голосовой ввод");
        SendButton.IsEnabled = _ready && !_busy;
        MessageInput.IsEnabled = !_busy;
        ClearButton.IsEnabled = !_busy;
        ConversationPicker.IsEnabled = !_busy;
        ModelPicker.IsEnabled = !_busy;
        RefreshButton.IsEnabled = !_busy;
        CancelButton.IsEnabled = _request is not null;
    }

    private void MessageInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        Send_Click(sender, new RoutedEventArgs());
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_request is null) return;
        _journal.Write("stop_requested");
        _request.Cancel();
        CancelButton.IsEnabled = false;
        SetStatus("Остановка запроса…");
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        _sending = ClearHistoryAsync();
        await _sending;
    }

    private ChatSession CreateSession(string id) => new(_backend, _history, id,
        Path.Combine(AppContext.BaseDirectory, "commands.json"), _journal, apiDispatcher: _apiDispatcher,
        taskCreateFallback: TryHandleTaskCreateFallbackAsync);

    private async Task RefreshConversationsAsync()
    {
        _updatingConversations = true;
        try
        {
            ConversationPicker.ItemsSource = await _history.ListAsync(_lifetime.Token);
            ConversationPicker.SelectedValue = _session.ConversationId;
        }
        finally { _updatingConversations = false; }
    }

    private async Task RestoreConversationsAsync()
    {
        await _history.InitializeAsync(_lifetime.Token);
        var chats = await _history.ListAsync(_lifetime.Token);
        var activeId = await _history.GetActiveAsync(_lifetime.Token);
        var chat = chats.FirstOrDefault(item => item.Id == activeId) ?? chats.FirstOrDefault()
            ?? await _history.CreateAsync(_lifetime.Token);
        _session = CreateSession(chat.Id);
        await RenderHistoryAsync();
        await RefreshConversationsAsync();
    }

    private async Task RenderHistoryAsync()
    {
        _attachments.Clear(); UpdateAttachmentSummary();
        await _history.SetActiveAsync(_session.ConversationId, _lifetime.Token);
        var messages = await _history.ReadAsync(_session.ConversationId, _lifetime.Token);
        Transcript.Document.Blocks.Clear();
        foreach (var message in messages)
        {
            if (message.Content == ChatSession.GreetingRequest && message.Role == "user") continue;
            AppendMessage(message.Role == "assistant" ? "DSP" : Environment.MachineName,
                message.Role == "user" ? ChatAttachment.VisibleText(message) : message.Content, message.Role == "assistant");
        }
        _greetingAttempted = messages.Count > 0;
    }

    private async void ConversationPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingConversations || _busy || _shutdown ||
            ConversationPicker.SelectedItem is not SavedConversation chat || chat.Id == _session.ConversationId) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var model = _session.Model;
            _session = CreateSession(chat.Id);
            if (model is not null) await _session.SelectModelAsync(model, _lifetime.Token);
            await RenderHistoryAsync();
        }
        catch (Exception exception) { SetStatus($"Не удалось открыть чат: {exception.Message}"); }
        finally { _busy = false; UpdateButtons(); }
    }

    private async Task ClearHistoryAsync()
    {
        try
        {
            var model = _session.Model;
            var chat = await _history.CreateAsync(_lifetime.Token);
            _session = CreateSession(chat.Id);
            if (model is not null) await _session.SelectModelAsync(model, _lifetime.Token);
            await RenderHistoryAsync();
            await RefreshConversationsAsync();
        }
        catch (OperationCanceledException) when (_shutdown) { }
        catch (Exception exception) { if (!_shutdown) SetStatus(exception.Message); }
        finally { _busy = false; if (!_shutdown) UpdateButtons(); }
    }

    private async void DeleteChat_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _shutdown || _session is null) return;
        if (MessageBox.Show(this, "Удалить выбранную беседу без возможности восстановления?",
            "Удаление чата", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var model = _session.Model;
            await _history.ClearAsync(_session.ConversationId, _lifetime.Token);
            await RestoreConversationsAsync();
            if (model is not null) await _session.SelectModelAsync(model, _lifetime.Token);
        }
        catch (Exception exception) { SetStatus($"Не удалось удалить чат: {exception.Message}"); }
        finally { _busy = false; UpdateButtons(); }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_shutdown)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    internal void Shutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        _timer.Stop();
        _lifetime.Cancel();
        Close();
        _ = DisposeAfterRequestsAsync();
    }

    private async Task DisposeAfterRequestsAsync()
    {
        try { await Task.WhenAll(_initialization, _sending, _voiceTask); }
        finally { _backend.Dispose(); _lifetime.Dispose(); }
    }
}
