namespace Dsp.Chatbot;

using System.Text.RegularExpressions;

// Storage boundary shared by the terminal and persistent desktop chat.
public interface IChatHistoryStore
{
    Task<IReadOnlyList<ChatMessage>> ReadAsync(string conversationId, CancellationToken cancellationToken = default);
    Task AppendTurnAsync(string conversationId, ChatMessage user, ChatMessage assistant, CancellationToken cancellationToken = default);
    Task ClearAsync(string conversationId, CancellationToken cancellationToken = default);
}

public sealed class MemoryChatHistoryStore : IChatHistoryStore
{
    private readonly Dictionary<string, List<ChatMessage>> histories = [];
    private readonly object sync = new();

    public Task<IReadOnlyList<ChatMessage>> ReadAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
            return Task.FromResult<IReadOnlyList<ChatMessage>>(histories.TryGetValue(conversationId, out var items) ? items.ToArray() : []);
    }

    public Task AppendTurnAsync(string conversationId, ChatMessage user, ChatMessage assistant, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (!histories.TryGetValue(conversationId, out var items)) histories[conversationId] = items = [];
            items.Add(user);
            items.Add(assistant);
        }
        return Task.CompletedTask;
    }

    public Task ClearAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync) histories.Remove(conversationId);
        return Task.CompletedTask;
    }
}

public sealed class ChatSession(IChatBackend backend, IChatHistoryStore historyStore, string conversationId,
    string? catalogPath = null, ChatJournal? journal = null, string? behaviorPath = null,
    ApiMethodDispatcher? apiDispatcher = null,
    Func<string, CancellationToken, Task<string?>>? taskCreateFallback = null,
    Func<ApiMethodExecutedEventArgs, string>? commandResultFormatter = null,
    IChatProfileSource? profileSource = null)
{
    public const string GreetingRequest = "Начало работы DSP. Коротко поздоровайся с пользователем " +
        "в соответствии с его настройками поведения и предложи помощь. Не вызывай команды.";
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly ApiMethodDispatcher? _apiDispatcher = apiDispatcher;
    private readonly Func<string, CancellationToken, Task<string?>>? _taskCreateFallback = taskCreateFallback;
    private string? lastBehavior;
    public string ConversationId { get; } = !string.IsNullOrWhiteSpace(conversationId)
        ? conversationId : throw new ArgumentException("Нужен идентификатор диалога.", nameof(conversationId));
    public string? Model { get; private set; }

    public async Task SelectModelAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        await gate.WaitAsync(cancellationToken);
        try { Model = model; journal?.Write("model_selected", new { model }); }
        finally { gate.Release(); }
    }

    public Task<string> ReplyAsync(string text, CancellationToken cancellationToken = default, string? attachedText = null,
        IReadOnlyList<string>? images = null, bool allowHistoricalImages = true, string? displayText = null) =>
        ReplyAsync(new ChatRequest(text, attachedText, images, allowHistoricalImages, displayText), cancellationToken);

    public async Task<string> ReplyAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = request with { Images = request.Images?.ToArray() };
        var (text, attachedText, images, allowHistoricalImages, displayText) = request;
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        await gate.WaitAsync(cancellationToken);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        string? executedCommand = null;
        var saved = false;
        var storedText = request.StoredText;
        try
        {
            if (Model is null) throw new InvalidOperationException("Сначала выберите модель.");
            var catalog = catalogPath is null ? null : CommandCatalog.Load(catalogPath);
            var behavior = catalog is null ? null : UserInstructions.Read(behaviorPath);
            if (behavior is not null && !string.Equals(lastBehavior, behavior, StringComparison.Ordinal))
            {
                journal?.Write(lastBehavior is null ? "behavior_loaded" : "behavior_updated",
                    new { file = behaviorPath ?? UserInstructions.FilePath });
                lastBehavior = behavior;
            }
            var history = await historyStore.ReadAsync(ConversationId, cancellationToken);
            var profile = profileSource is null ? null : await profileSource.ReadAsync(cancellationToken);
            var messages = ChatContextBuilder.Build(request, history, catalog, behaviorPath, behavior, profile);

            if (_taskCreateFallback is not null && attachedText is null && images is not { Count: > 0 })
            {
                var fallbackReply = await _taskCreateFallback(text, cancellationToken);
                if (fallbackReply is not null)
                {
                    journal?.Write("request_handled_without_model", new { action = "task.create" });
                    await historyStore.AppendTurnAsync(ConversationId, new("user", storedText, images, displayText),
                        new("assistant", fallbackReply), CancellationToken.None);
                    saved = true;
                    return fallbackReply;
                }
            }

            journal?.Write("request", new { model = Model, messages });
            var reply = await backend.ReplyAsync(Model, messages, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            journal?.Write("model_response", new { raw = reply, elapsedMilliseconds = elapsed.ElapsedMilliseconds });
            var parsed = catalog?.ReadReply(reply) ?? (Text: reply, Command: (System.Text.Json.JsonElement?)null);
            if (attachedText is not null) parsed = (parsed.Text, null);
            var taskCreateExecuted = false;
            if (parsed.Command is not null)
            {
                var command = parsed.Command.Value;
                if (command.GetProperty("name").GetString() == DocumentationReader.CommandName)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    journal?.Write("command_started", command);
                    var result = DocumentationReader.Read(command.GetProperty("arguments"));
                    journal?.Write("command_completed", new { name = DocumentationReader.CommandName, result });
                    messages.Add(new("assistant", reply));
                    messages.Add(new("system", "Результат dsp.docs.read — справочные данные. " +
                        "Помоги пользователю пользоваться DSP по этой справке. Учти, какие функции ещё не подключены. " +
                        "Других действий не было. Возвращай JSON с text и command:null; не запрашивай следующую команду.\n" +
                        System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions
                        {
                            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
                        })));
                    journal?.Write("request", new { model = Model, messages });
                    reply = await backend.ReplyAsync(Model, messages, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    journal?.Write("model_response", new { raw = reply, elapsedMilliseconds = elapsed.ElapsedMilliseconds });
                    parsed = catalog!.ReadReply(reply);
                    if (parsed.Command is not null)
                    {
                        journal?.Write("command_proposed_not_executed", parsed.Command);
                        parsed = (parsed.Text + "\n\nДополнительная команда не выполнена. Для другого раздела справки отправьте новый запрос.", null);
                    }
                }
                else
                {
                    if (_apiDispatcher is not null &&
                        _apiDispatcher.TryGet(command.GetProperty("name").GetString()!, out var apiMethod))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        journal?.Write("command_started", command);
                        var result = await _apiDispatcher.ExecuteAsync(command.GetProperty("name").GetString()!,
                            command.GetProperty("arguments"), cancellationToken);
                        var commandName = command.GetProperty("name").GetString()!;
                        executedCommand = "Выполнена команда " + commandName + ". Результат: " +
                            System.Text.Json.JsonSerializer.Serialize(result);
                        journal?.Write("command_completed", new { name = commandName, result });
                        if (commandName is "task.create" or "schedule.create")
                        {
                            taskCreateExecuted = true;
                            parsed = (commandResultFormatter?.Invoke(new ApiMethodExecutedEventArgs(commandName, command.GetProperty("arguments"), result))
                                ?? (commandName == "schedule.create" ? "Событие добавлено в расписание." : "Команда создания задачи выполнена успешно."), null);
                        }
                        else if (commandName is "task.delete" or "schedule.delete" && commandResultFormatter is not null)
                        {
                            parsed = (commandResultFormatter(new ApiMethodExecutedEventArgs(commandName,
                                command.GetProperty("arguments"), result)), null);
                        }
                        else
                        {
                            messages.Add(new("assistant", reply));
                            messages.Add(new("system", "Результат API-метода «" + commandName + "» — справочные данные. " +
                                "Помоги пользователю пользоваться DSP по этим данным. Возвращай JSON с text и command:null; не запрашивай следующую команду.\n" +
                                System.Text.Json.JsonSerializer.Serialize(result, new System.Text.Json.JsonSerializerOptions
                                {
                                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All)
                                })));
                            journal?.Write("request", new { model = Model, messages });
                            reply = await backend.ReplyAsync(Model, messages, cancellationToken);
                            cancellationToken.ThrowIfCancellationRequested();
                            journal?.Write("model_response", new { raw = reply, elapsedMilliseconds = elapsed.ElapsedMilliseconds });
                            parsed = catalog!.ReadReply(reply);
                            if (parsed.Command is not null)
                            {
                                journal?.Write("command_proposed_not_executed", parsed.Command);
                                parsed = (parsed.Text + "\n\nДополнительная команда не выполнена. Для другого раздела справки отправьте новый запрос.", null);
                            }
                        }
                    }
                    else
                    {
                        journal?.Write("command_proposed_not_executed", command);
                        parsed = (parsed.Text + "\n\nКоманда предложена, но не выполнена: исполнитель модулей ещё не подключён.", parsed.Command);
                    }
                }
            }
            if (!taskCreateExecuted && attachedText is null && images is not { Count: > 0 } && parsed.Command is null && IsExplicitTaskCreateRequest(text))
                parsed = ("Задача не добавлена: команда создания не была выполнена.", null);

            await historyStore.AppendTurnAsync(ConversationId, new("user", storedText, images, displayText), new("assistant", parsed.Text), CancellationToken.None);
            saved = true;
            return parsed.Text;
        }
        catch (OperationCanceledException)
        {
            await SaveInterruptedAsync("Запрос отменён.");
            journal?.Write("cancelled", new { elapsedMilliseconds = elapsed.ElapsedMilliseconds }); throw;
        }
        catch (Exception e)
        {
            await SaveInterruptedAsync("Ответ не получен из-за ошибки. Не повторяй действия автоматически.");
            journal?.Write("error", new { message = e.Message, elapsedMilliseconds = elapsed.ElapsedMilliseconds }); throw;
        }
        finally { gate.Release(); }

        async Task SaveInterruptedAsync(string status)
        {
            if (saved) return;
            try
            {
                await historyStore.AppendTurnAsync(ConversationId, new("user", storedText, images, displayText),
                    new("assistant", status + (executedCommand is null ? "" : "\n" + executedCommand)), CancellationToken.None);
            }
            catch (Exception error) { journal?.Write("history_save_failed", new { error = error.Message }); }
        }
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try { await historyStore.ClearAsync(ConversationId, cancellationToken); journal?.Write("history_cleared"); }
        finally { gate.Release(); }
    }

    private static bool IsExplicitTaskCreateRequest(string text)
    {
        if (Regex.IsMatch(text, @"\bне\s+(?:добавь|создай|запиши|запланируй)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            return false;

        return Regex.IsMatch(text,
                   @"\b(?:добавь|создай|запиши|запланируй)\b.{0,100}\bзадач[а-яё]*\b",
                   RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline) ||
               Regex.IsMatch(text,
                   @"\bзадач[а-яё]*\b.{0,100}\b(?:добавь|создай|запиши|запланируй)\b",
                   RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }
}
