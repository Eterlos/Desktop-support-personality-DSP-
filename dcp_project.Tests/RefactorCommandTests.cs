using System.IO;
using System.Text.Json;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project.Tests;

public sealed class RefactorCommandTests
{
    [Theory]
    [InlineData("{\"title\":\"task\",\"deadline\":\"not-a-date\"}")]
    [InlineData("{\"title\":\"task\",\"deadline\":123}")]
    [InlineData("{\"title\":\"task\",\"priority\":6}")]
    [InlineData("{\"title\":\"task\",\"priority\":1.5}")]
    [InlineData("{\"title\":\"task\",\"priority\":99999999999999999999999999999}")]
    [InlineData("{\"title\":\"task\",\"unknown\":true}")]
    [InlineData("{\"title\":\"   \"}")]
    [InlineData("null")]
    public async Task InvalidTaskDoesNotWriteAnything(string input)
    {
        using var fixture = new Fixture();
        await fixture.Database.InitializeAsync();
        using var json = JsonDocument.Parse(input);
        await Assert.ThrowsAsync<ChatBackendException>(() => new TaskCreateApiMethod(fixture.Database).ExecuteAsync(json.RootElement));
        Assert.Empty(await fixture.Database.GetTasksAsync());
    }

    [Fact]
    public async Task PreCancelledDispatcherDoesNotWriteOrNotify()
    {
        using var fixture = new Fixture();
        await fixture.Database.InitializeAsync();
        var dispatcher = new ApiMethodDispatcher();
        dispatcher.Register(new TaskCreateApiMethod(fixture.Database));
        var notifications = 0;
        dispatcher.MethodExecuted += (_, _) => notifications++;
        using var json = JsonDocument.Parse("""{"title":"cancelled"}""");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => dispatcher.ExecuteAsync("task.create", json.RootElement, cancellation.Token));
        Assert.Empty(await fixture.Database.GetTasksAsync()); Assert.Equal(0, notifications);
    }

    [Fact]
    public async Task BrokenUiSubscriberDoesNotChangeCommittedResultOrBlockOtherSubscribers()
    {
        using var fixture = new Fixture(); await fixture.Database.InitializeAsync();
        var dispatcher = new ApiMethodDispatcher(); dispatcher.Register(new TaskCreateApiMethod(fixture.Database));
        dispatcher.MethodExecuted += (_, _) => throw new Exception("broken window");
        var received = 0; var failures = 0;
        dispatcher.MethodExecuted += (_, _) => received++;
        dispatcher.NotificationFailed += _ => { failures++; throw new Exception("broken logger"); };
        using var json = JsonDocument.Parse("""{"title":"saved"}""");
        var result = JsonSerializer.SerializeToElement(await dispatcher.ExecuteAsync("task.create", json.RootElement));
        Assert.True(result.GetProperty("id").GetInt32() > 0);
        Assert.Single(await fixture.Database.GetTasksAsync()); Assert.Equal(1, received); Assert.Equal(1, failures);
    }

    [Theory]
    [InlineData("{\"id\":0}")]
    [InlineData("{\"id\":-1}")]
    [InlineData("{\"id\":1.5}")]
    [InlineData("{\"id\":99999999999}")]
    public async Task DeleteRejectsInvalidIds(string input)
    {
        using var fixture = new Fixture(); await fixture.Database.InitializeAsync();
        using var json = JsonDocument.Parse(input);
        await Assert.ThrowsAsync<ChatBackendException>(() => new TaskDeleteApiMethod(fixture.Database).ExecuteAsync(json.RootElement));
    }

    [Theory]
    [InlineData("{\"from\":\"not-a-date\"}")]
    [InlineData("{\"from\":\"2030-01-02T00:00:00Z\",\"to\":\"2030-01-01T00:00:00Z\"}")]
    public async Task ListRejectsInvalidRanges(string input)
    {
        using var fixture = new Fixture(); await fixture.Database.InitializeAsync();
        using var json = JsonDocument.Parse(input);
        await Assert.ThrowsAsync<ChatBackendException>(() => new TaskListApiMethod(fixture.Database).ExecuteAsync(json.RootElement));
    }

    internal sealed class Fixture : IDisposable
    {
        public string Folder { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dsp-refactor-" + Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(Folder, "test.db");
        public DatabaseService Database { get; }
        public Fixture() { Directory.CreateDirectory(Folder); Database = new DatabaseService(Path); }
        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var file in Directory.GetFiles(Folder)) File.Delete(file);
            Directory.Delete(Folder);
        }
    }
}
