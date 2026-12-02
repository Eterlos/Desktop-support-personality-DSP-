using System.ComponentModel;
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

namespace dcp_project;

public partial class ChatWindow : Window
{
    internal event EventHandler<ApiMethodExecutedEventArgs>? ApiMethodExecuted;

    private readonly LocalChatBackend _backend = new(LocalOllama.BaseUrl, jsonResponses: true);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ChatSession _session;
    private readonly ChatJournal _journal;
    private readonly ApiMethodDispatcher _apiDispatcher;
    private readonly Stopwatch _elapsed = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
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

        _session = new ChatSession(_backend, new MemoryChatHistoryStore(), conversationId,
            Path.Combine(AppContext.BaseDirectory, "commands.json"), _journal, apiDispatcher: _apiDispatcher,
            taskCreateFallback: TryHandleTaskCreateFallbackAsync);
        InitializeComponent();
        _timer.Tick += (_, _) => UpdateElapsed();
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
            UserInstructions.EnsureExists();
            CommandCatalog.Load(Path.Combine(AppContext.BaseDirectory, "commands.json"));
            await LocalOllama.EnsureRunningAsync(_lifetime.Token);
            var models = await LocalOllama.GetModelsAsync(_lifetime.Token);
            if (_shutdown) return;
            _updatingModels = true;
            try
            {
                ModelPicker.ItemsSource = models;
                ModelPicker.SelectedItem = models.Contains(_session.Model) ? _session.Model : models.Count == 1 ? models[0] : null;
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
        if (!_ready || _busy || _shutdown || string.IsNullOrWhiteSpace(MessageInput.Text)) return;
        var text = MessageInput.Text.Trim();
        _sending = SendAsync(text);
        await _sending;
    }

    private Task SendAsync(string text) => SendCoreAsync(text, false);

    private async Task SendCoreAsync(string text, bool greeting)
    {
        _busy = true;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _elapsed.Restart();
        UpdateElapsed();
        _timer.Start();
        UpdateButtons();
        if (!greeting)
        {
            MessageInput.Clear();
            AppendMessage(Environment.MachineName, text, false);
        }
        SetStatus(greeting ? "DSP готовит приветствие…" : "Модель отвечает…");
        try
        {
            _lastTaskCreateExecution = null;
            var reply = await _session.ReplyAsync(text, _request.Token);
            if (_shutdown) return;
            if (_lastTaskCreateExecution is not null)
            {
                reply = FormatTaskCreateConfirmation(_lastTaskCreateExecution);
            }
            else if (!greeting && TaskCreateFallback.IsExplicitCreateIntent(text))
            {
                reply = "Я не добавил задачу: название, дата или время не удалось безопасно разобрать. " +
                        "Напишите, например: «Добавь задачу \"Название\" на 07.12.2026 в 09:30, приоритет 1».";
            }
            AppendMessage("DSP", reply, true);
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

    private void UpdateElapsed()
    {
        var elapsed = _elapsed.Elapsed;
        ElapsedText.Text = $"Время запроса: {(long)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}.{elapsed.Milliseconds:000}";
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
        SendButton.IsEnabled = _ready && !_busy;
        MessageInput.IsEnabled = !_busy;
        ClearButton.IsEnabled = !_busy;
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

    private async Task ClearHistoryAsync()
    {
        try { await _session.ClearAsync(_lifetime.Token); if (!_shutdown) Transcript.Document.Blocks.Clear(); }
        catch (OperationCanceledException) when (_shutdown) { }
        catch (Exception exception) { if (!_shutdown) SetStatus(exception.Message); }
        finally { _busy = false; if (!_shutdown) UpdateButtons(); }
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
        try { await Task.WhenAll(_initialization, _sending); }
        finally { _backend.Dispose(); _lifetime.Dispose(); }
    }
}
