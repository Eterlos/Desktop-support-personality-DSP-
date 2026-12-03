using System.IO;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project.Tests;

public sealed class ChatPersistenceTests
{
    [Fact]
    public async Task ReopeningPreservesExactMessagesActiveChatAndIsolation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dsp-chat-{Guid.NewGuid()}.db");
        try
        {
            var store = new SqliteChatHistoryStore(path);
            await store.InitializeAsync();
            var first = await store.CreateAsync();
            var second = await store.CreateAsync();
            await store.AppendTurnAsync(first.Id, new("user", "Меня зовут Андрей"), new("assistant", "Запомнил."));
            await store.SetActiveAsync(first.Id);

            var reopened = new SqliteChatHistoryStore(path);
            await reopened.InitializeAsync();
            Assert.Equal(first.Id, await reopened.GetActiveAsync());
            var messages = await reopened.ReadAsync(first.Id);
            Assert.Equal(new ChatMessage("user", "Меня зовут Андрей"), messages[0]);
            Assert.Equal(new ChatMessage("assistant", "Запомнил."), messages[1]);
            Assert.Empty(await reopened.ReadAsync(second.Id));
            Assert.Contains(await reopened.ListAsync(), item => item.Id == first.Id && item.Title == "Меня зовут Андрей");

            await reopened.RenameAsync(first.Id, "Мои планы");
            await reopened.AppendTurnAsync(first.Id, new("user", "Продолжим"), new("assistant", "Хорошо"));
            var afterRename = new SqliteChatHistoryStore(path);
            Assert.Contains(await afterRename.ListAsync(), item => item.Id == first.Id && item.Title == "Мои планы");
            await Assert.ThrowsAsync<ArgumentException>(() => afterRename.RenameAsync(first.Id, "   "));

            await reopened.ClearAsync(first.Id);
            Assert.Empty(await reopened.ReadAsync(first.Id));
            Assert.Single(await reopened.ListAsync());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RestoredHistoryDoesNotExecuteOldRequestsAndReachesModel()
    {
        var store = new MemoryChatHistoryStore();
        await store.AppendTurnAsync("chat", new("user", "Создай задачу"), new("assistant", "Задача создана."));
        var backend = new RecordingBackend();
        var calls = new List<string>();
        var session = new ChatSession(backend, store, "chat", taskCreateFallback: (text, _) =>
        {
            calls.Add(text);
            return Task.FromResult<string?>(null);
        });
        await session.SelectModelAsync("local-model");
        Assert.Empty(calls);
        Assert.Empty(backend.Messages);
        await session.ReplyAsync("Что мы обсуждали?");
        Assert.Equal(new[] { "Что мы обсуждали?" }, calls);
        Assert.Contains(backend.Messages, message => message.Content == "Задача создана.");
    }

    [Fact]
    public async Task ContextLimitKeepsOriginalRecentTurnsWithoutSummarizing()
    {
        var store = new MemoryChatHistoryStore();
        await store.AppendTurnAsync("chat", new("user", new string('x', 24000)), new("assistant", "старый ответ"));
        await store.AppendTurnAsync("chat", new("user", "Свежий факт"), new("assistant", "Точный ответ"));
        var backend = new RecordingBackend();
        var session = new ChatSession(backend, store, "chat");
        await session.SelectModelAsync("local-model");
        await session.ReplyAsync("Продолжим");
        Assert.DoesNotContain(backend.Messages, message => message.Content == "старый ответ");
        Assert.Contains(backend.Messages, message => message.Content == "Свежий факт");
        Assert.Equal(6, (await store.ReadAsync("chat")).Count);
    }

    [Fact]
    public async Task CancelledRequestIsSavedAsInterruptedAndNeverRetriedOnRead()
    {
        var store = new MemoryChatHistoryStore();
        var backend = new CancelledBackend();
        var session = new ChatSession(backend, store, "chat");
        await session.SelectModelAsync("local-model");
        await Assert.ThrowsAsync<OperationCanceledException>(() => session.ReplyAsync("Мой вопрос"));
        var history = await store.ReadAsync("chat");
        Assert.Equal("Мой вопрос", history[0].Content);
        Assert.Equal("Запрос отменён.", history[1].Content);
        await store.ReadAsync("chat");
        Assert.Equal(1, backend.Calls);
    }

    private sealed class CancelledBackend : IChatBackend
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new OperationCanceledException();
        }
    }

    private sealed class RecordingBackend : IChatBackend
    {
        public IReadOnlyList<ChatMessage> Messages { get; private set; } = [];
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["local-model"]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages,
            CancellationToken cancellationToken = default)
        {
            Messages = messages.ToArray();
            return Task.FromResult("Ответ");
        }
    }
}
