using System.Globalization;
using System.IO;
using System.Text.Json;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project;

/// <summary>Conversation orchestration, independent of WPF controls and the model server lifecycle.</summary>
public sealed class ChatController : IDisposable, IAsyncDisposable
{
    private readonly IChatBackend _backend;
    private readonly IConversationStore _history;
    private readonly ChatJournal _journal;
    private readonly ApiMethodDispatcher _apiDispatcher;
    private readonly string _catalogPath;
    private readonly string? _behaviorPath;
    private readonly IChatProfileSource? _profileSource;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ChatSession? _session;
    private bool _disposed;
    private readonly object _disposeSync = new();
    private Task? _disposeTask;
    public string? Model => _session?.Model;
    public string? ConversationId => _session?.ConversationId;
    public event EventHandler<ApiMethodExecutedEventArgs>? ApiMethodExecuted;

    public ChatController(IChatBackend backend, IConversationStore history, ApiMethodDispatcher dispatcher,
        ChatJournal journal, string? catalogPath = null, string? behaviorPath = null, IChatProfileSource? profileSource = null)
    {
        _backend = backend; _history = history; _apiDispatcher = dispatcher; _journal = journal;
        _catalogPath = catalogPath ?? Path.Combine(AppContext.BaseDirectory, "commands.json");
        _behaviorPath = behaviorPath;
        _profileSource = profileSource;
        _apiDispatcher.MethodExecuted += OnMethodExecuted;
        _apiDispatcher.NotificationFailed += OnNotificationFailed;
    }

    private void OnMethodExecuted(object? sender, ApiMethodExecutedEventArgs e) => ApiMethodExecuted?.Invoke(this, e);
    private void OnNotificationFailed(Exception error) => _journal.Write("command_notification_failed", new { error = error.Message });
    public Task<string?> GenerateTitleAsync(string model, IReadOnlyList<ChatMessage> history, CancellationToken ct) =>
        ExclusiveAsync(() => new ChatTitleGenerator(_backend).GenerateAsync(model, history, ct), ct);
    public void Log(string kind, object? data = null) => _journal.Write(kind, data);
    public string? JournalError => _journal.LastError;

    private ChatSession Session => _session ?? throw new InvalidOperationException("История ещё не загружена.");
    private ChatSession CreateSession(string id) => new(_backend, _history, id, _catalogPath, _journal, _behaviorPath,
        _apiDispatcher, TryHandleTaskCreateFallbackAsync, FormatCommandResult, _profileSource);

    private static string FormatCommandResult(ApiMethodExecutedEventArgs execution)
    {
        if (execution.Name == "task.create") return FormatTaskCreateConfirmation(execution);
        var result = JsonSerializer.SerializeToElement(execution.Result);
        if (execution.Name == "schedule.create")
            return $"Событие «{result.GetProperty("title").GetString()}» добавлено в расписание. " +
                $"Начало: {result.GetProperty("start").GetDateTime().ToLocalTime():dd.MM.yyyy HH:mm}. ID {result.GetProperty("id")}." +
                (result.GetProperty("remind_minutes").ValueKind == JsonValueKind.Number
                    ? $" Напоминание за {result.GetProperty("remind_minutes").GetInt32()} мин." : "");
        var id = execution.Arguments.GetProperty("id").GetInt32();
        var kind = execution.Name == "schedule.delete" ? "Событие" : "Задача";
        var deletedText = execution.Name == "schedule.delete" ? "удалено" : "удалена";
        var missingText = execution.Name == "schedule.delete" ? "не найдено" : "не найдена";
        return result.TryGetProperty("deleted", out var deleted) && deleted.ValueKind == JsonValueKind.True
            ? $"{kind} ID {id} {deletedText}." : $"{kind} ID {id} {missingText}. Ничего не удалено.";
    }

    private async Task<T> ExclusiveAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(ct);
        try { ObjectDisposedException.ThrowIf(_disposed, this); ct.ThrowIfCancellationRequested(); return await action(); }
        finally { _gate.Release(); }
    }

    public Task InitializeAsync(CancellationToken ct) => ExclusiveAsync(async () =>
    {
        if (_session is not null) return true;
        await _history.InitializeAsync(ct);
        var chats = await _history.ListAsync(ct);
        var active = await _history.GetActiveAsync(ct);
        var chat = chats.FirstOrDefault(item => item.Id == active) ?? chats.FirstOrDefault() ?? await _history.CreateAsync(ct);
        _session = CreateSession(chat.Id);
        await _history.SetActiveAsync(chat.Id, ct);
        return true;
    }, ct);

    public Task SelectModelAsync(string model, CancellationToken ct) => ExclusiveAsync(async () =>
    { await Session.SelectModelAsync(model, ct); return true; }, ct);

    public Task OpenAsync(string id, CancellationToken ct) => ExclusiveAsync(async () =>
    {
        if (!(await _history.ListAsync(ct)).Any(item => item.Id == id)) throw new InvalidOperationException("Беседа больше не существует.");
        var session = CreateSession(id);
        if (Model is { } model) await session.SelectModelAsync(model, ct);
        await _history.SetActiveAsync(id, ct);
        _session = session;
        return true;
    }, ct);

    public Task CreateAsync(CancellationToken ct) => ExclusiveAsync(async () =>
    {
        var chat = await _history.CreateAsync(ct);
        var session = CreateSession(chat.Id);
        if (Model is { } model) await session.SelectModelAsync(model, ct);
        await _history.SetActiveAsync(chat.Id, ct);
        _session = session;
        return true;
    }, ct);

    public Task DeleteCurrentAsync(CancellationToken ct) => ExclusiveAsync(async () =>
    {
        var model = Model;
        await _history.ClearAsync(Session.ConversationId, ct);
        var chats = await _history.ListAsync(CancellationToken.None);
        var chat = chats.FirstOrDefault() ?? await _history.CreateAsync(CancellationToken.None);
        _session = CreateSession(chat.Id);
        if (model is not null) await _session.SelectModelAsync(model, CancellationToken.None);
        await _history.SetActiveAsync(chat.Id, CancellationToken.None);
        return true;
    }, ct);

    public Task<IReadOnlyList<SavedConversation>> ListAsync(CancellationToken ct) => _history.ListAsync(ct);
    public Task<IReadOnlyList<ChatMessage>> ReadAsync(string id, CancellationToken ct) => _history.ReadAsync(id, ct);
    public Task<IReadOnlyList<ChatMessage>> ReadCurrentAsync(CancellationToken ct) =>
        ExclusiveAsync(() => _history.ReadAsync(Session.ConversationId, ct), ct);
    public Task RenameAsync(string id, string title, CancellationToken ct) =>
        ExclusiveAsync(async () => { await _history.RenameAsync(id, title, ct); return true; }, ct);

    public Task<string> ReplyAsync(ChatRequest request, CancellationToken ct) =>
        ExclusiveAsync(() => Session.ReplyAsync(request, ct), ct);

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
        var reminderText = resultJson.ValueKind == JsonValueKind.Object &&
            resultJson.TryGetProperty("remind_at", out var reminder) && reminder.ValueKind == JsonValueKind.String
            ? $" Напоминание: {reminder.GetDateTime().ToLocalTime():dd.MM.yyyy HH:mm}." : "";
        return $"Задача «{title}» добавлена в базу.{deadlineText} Приоритет: {priority} ({priorityText}).{id}{reminderText}";
    }


    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            _disposed = true;
            return new ValueTask(_disposeTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _apiDispatcher.MethodExecuted -= OnMethodExecuted;
            _apiDispatcher.NotificationFailed -= OnNotificationFailed;
            if (_backend is IDisposable disposable) disposable.Dispose();
        }
        finally { _gate.Release(); }
    }
}
