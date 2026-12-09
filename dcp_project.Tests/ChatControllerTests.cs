using System.IO;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project.Tests;

public sealed class ChatControllerTests
{
    [Fact]
    public async Task DeleteOfMissingTaskUsesActualResultAndDoesNotAskModelToInventConfirmation()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var dispatcher = new ApiMethodDispatcher(); ApiMethodRegistration.RegisterAll(dispatcher, fixture.Database);
        using var controller = new ChatController(new FakeBackend("{\"text\":\"Удалено!\",\"command\":{\"name\":\"task.delete\",\"arguments\":{\"id\":42}}}"),
            new SqliteChatHistoryStore(fixture.Path), dispatcher, new ChatJournal("test", fixture.Folder));
        await controller.InitializeAsync(default); await controller.SelectModelAsync("local", default);
        var reply = await controller.ReplyAsync(new ChatRequest("Удали задачу 42"), default);
        Assert.Equal("Задача ID 42 не найдена. Ничего не удалено.", reply);
        Assert.Equal(reply, (await controller.ReadCurrentAsync(default)).Last().Content);
    }

    [Theory]
    [InlineData("Добавь задачу \"Подготовка\"")]
    [InlineData("Нужна новая задача")]
    public async Task TaskConfirmationMatchesPersistedAndVisibleReply(string input)
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var dispatcher = new ApiMethodDispatcher(); ApiMethodRegistration.RegisterAll(dispatcher, fixture.Database);
        using var controller = new ChatController(new FakeBackend(), new SqliteChatHistoryStore(fixture.Path), dispatcher,
            new ChatJournal("test", fixture.Folder));
        await controller.InitializeAsync(default); await controller.SelectModelAsync("local", default);
        var reply = await controller.ReplyAsync(new ChatRequest(input), default);
        Assert.StartsWith("Задача «", reply);
        Assert.Equal(reply, (await controller.ReadCurrentAsync(default)).Last().Content);
        Assert.Single(await fixture.Database.GetTasksAsync());
    }

    [Fact]
    public async Task CreateSwitchDeleteKeepsModelAndConversationIsolation()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        using var controller = new ChatController(new FakeBackend("Ответ"), new SqliteChatHistoryStore(fixture.Path),
            new ApiMethodDispatcher(), new ChatJournal("test", fixture.Folder));
        await controller.InitializeAsync(default); await controller.SelectModelAsync("local", default);
        var first = controller.ConversationId!;
        await controller.ReplyAsync(new ChatRequest("Привет"), default);
        await controller.CreateAsync(default);
        Assert.NotEqual(first, controller.ConversationId); Assert.Equal("local", controller.Model);
        Assert.Empty(await controller.ReadCurrentAsync(default));
        await controller.OpenAsync(first, default);
        Assert.Equal(2, (await controller.ReadCurrentAsync(default)).Count);
        await controller.DeleteCurrentAsync(default);
        Assert.NotEqual(first, controller.ConversationId); Assert.Equal("local", controller.Model);
        Assert.Single(await controller.ListAsync(default));
    }

    [Fact]
    public async Task SwitchingWaitsForActiveReplyAndDoesNotSaveItInAnotherChat()
    {
        using var fixture = new RefactorCommandTests.Fixture();
        var backend = new BlockingBackend();
        using var controller = new ChatController(backend, new SqliteChatHistoryStore(fixture.Path),
            new ApiMethodDispatcher(), new ChatJournal("test", fixture.Folder));
        await controller.InitializeAsync(default); await controller.SelectModelAsync("local", default);
        var first = controller.ConversationId!;
        var reply = controller.ReplyAsync(new ChatRequest("Вопрос"), default);
        await backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var create = controller.CreateAsync(default);
        Assert.False(create.IsCompleted);
        backend.Release.SetResult();
        await reply; await create;
        Assert.Empty(await controller.ReadCurrentAsync(default));
        Assert.Equal(2, (await controller.ReadAsync(first, default)).Count);
    }

    private sealed class FakeBackend(string reply = "{\"text\":\"OK\",\"command\":{\"name\":\"task.create\",\"arguments\":{\"title\":\"Подготовка\"}}}") : IChatBackend
    {
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["local"]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken ct = default) => Task.FromResult(reply);
    }
    private sealed class BlockingBackend : IChatBackend
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["local"]);
        public async Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken ct = default)
        { Started.SetResult(); await Release.Task.WaitAsync(ct); return "Ответ"; }
    }
}
