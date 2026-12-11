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

    private readonly ChatController _chat;
    private readonly CancellationTokenSource _lifetime = new();
    private bool _updatingConversations;
    private readonly List<ChatAttachment> _attachments = [];
    private ModelInputCapabilities? _inputCapabilities;
    private string _capabilitiesError = "Сначала выберите модель.";
    private readonly Stopwatch _elapsed = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly VoiceInputService _voice;
    private readonly UserContextStore? _userContext;
    private UserContextWindow? _contextWindow;
    private Task _voiceTask = Task.CompletedTask;
    private ChatOperation _operation = ChatOperation.Idle;
    private bool _busy => _operation != ChatOperation.Idle;
    private bool _voiceRecording => _operation == ChatOperation.Recording;
    private bool _voiceActive => _operation is ChatOperation.Recording or ChatOperation.Transcribing or ChatOperation.InstallingVoice;
    private bool _updatingModels;
    private CancellationTokenSource? _request;
    private Task _initialization = Task.CompletedTask;
    private Task _sending = Task.CompletedTask;
    private Task? _cleanup;
    private bool _ready;
    private bool _shutdown;
    private bool _greetingAttempted;

    public ChatWindow(ChatController chat, VoiceInputService voice, UserContextStore? userContext = null)
    {
        _chat = chat;
        _voice = voice;
        _userContext = userContext;
        _chat.ApiMethodExecuted += OnApiMethodExecuted;
        InitializeComponent();
        UserContextButton.IsEnabled = userContext is not null;
        RefreshMicrophones();
        CommandManager.AddPreviewExecutedHandler(MessageInput, MessageInput_PreviewExecuted);
        CommandManager.AddPreviewCanExecuteHandler(MessageInput, MessageInput_PreviewCanExecute);
        _timer.Tick += (_, _) => UpdateElapsed();
        Loaded += async (_, _) => await PrepareAsync();
    }

    internal Task PrepareAsync()
    {
        if (_shutdown || _busy || _ready) return _initialization;
        _initialization = InitializeAsync();
        return _initialization;
    }

    private void UserContext_Click(object sender, RoutedEventArgs e)
    {
        if (_userContext is null) return;
        MicrophoneSettingsPopup.IsOpen = false;
        if (_contextWindow is null)
        {
            _contextWindow = new UserContextWindow(_userContext) { Owner = this };
            _contextWindow.Closed += (_, _) => _contextWindow = null;
        }
        _contextWindow.Show(); _contextWindow.Activate();
    }

    private async Task InitializeAsync()
    {
        _ready = false;
        _operation = ChatOperation.LoadingModel;
        UpdateButtons();
        SetStatus("Получение локальных моделей Ollama…");
        try
        {
            if (_chat.ConversationId is null) await RestoreConversationsAsync();
            UserInstructions.EnsureExists();
            CommandCatalog.Load(Path.Combine(AppContext.BaseDirectory, "commands.json"));
            await LocalOllama.EnsureRunningAsync(_lifetime.Token);
            var models = await LocalOllama.GetModelsAsync(_lifetime.Token);
            if (_shutdown) return;
            _updatingModels = true;
            try
            {
                ModelPicker.ItemsSource = models;
                ModelPicker.SelectedItem = models.Contains(_chat.Model) ? _chat.Model : models.Count == 1 ? models[0] : null;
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
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
    }

    private async Task LoadModelAsync(string model)
    {
        _ready = false;
        SetStatus($"Загрузка {model}…");
        await LocalOllama.PrepareModelAsync(model, _lifetime.Token);
        await _chat.SelectModelAsync(model, _lifetime.Token);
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
        _operation = ChatOperation.LoadingModel;
        UpdateButtons();
        try { await LoadModelAsync(model); }
        catch (OperationCanceledException) when (_shutdown) { }
        catch (Exception exception)
        {
            if (!_shutdown) SetStatus($"Не удалось выбрать модель: {exception.Message}");
        }
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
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
        _operation = ChatOperation.Generating;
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
            var request = new ChatRequest(text, attachedText, images.Length == 0 ? null : images,
                _inputCapabilities?.Vision == true, displayText);
            var reply = await _chat.ReplyAsync(request, _request.Token);
            if (_shutdown) return;
            AppendMessage("DSP", reply, true);
            await RefreshConversationsAsync();
            SetStatus($"Готово · {_chat.Model}");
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
            _operation = ChatOperation.Idle;
            if (!_shutdown)
            {
                UpdateButtons(); MessageInput.Focus();
                if (_chat.JournalError is { } error) Append(error);
            }
        }
    }

    private void OnApiMethodExecuted(object? sender, ApiMethodExecutedEventArgs e)
    {
        if (!_shutdown) ApiMethodExecuted?.Invoke(this, e);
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
        AutoTitleButton.IsEnabled = _ready && !_busy && _chat.ConversationId is not null;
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
        _chat.Log("stop_requested");
        _request.Cancel();
        _operation = ChatOperation.Stopping;
        UpdateButtons();
        CancelButton.IsEnabled = false;
        SetStatus("Остановка запроса…");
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

    internal void Shutdown() => _ = ShutdownAsync();

    internal Task ShutdownAsync() => _cleanup ??= ShutdownCoreAsync();

    private async Task ShutdownCoreAsync()
    {
        if (_shutdown) return;
        _shutdown = true;
        _timer.Stop();
        _lifetime.Cancel();
        Close();
        try { await DisposeAfterRequestsAsync(); }
        catch (Exception error) { _chat.Log("shutdown_error", new { error = error.Message }); }
    }

    private async Task DisposeAfterRequestsAsync()
    {
        try { await Task.WhenAll(_initialization, _sending, _voiceTask); }
        finally
        {
            try { await _voice.DisposeAsync(); }
            finally
            {
                _chat.ApiMethodExecuted -= OnApiMethodExecuted;
                try { await _chat.DisposeAsync(); }
                finally { _lifetime.Dispose(); }
            }
        }
    }
}
