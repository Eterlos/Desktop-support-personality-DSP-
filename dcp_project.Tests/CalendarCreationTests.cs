using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project.Tests;

public sealed class CalendarCreationTests
{
    private static JsonElement Json(string value) => JsonSerializer.Deserialize<JsonElement>(value);

    [Theory]
    [InlineData("{\"title\":\"Без срока\"}")]
    [InlineData("{\"title\":\"Без срока\",\"deadline\":null}")]
    public async Task TaskWithoutDeadlineIsStoredAsNull(string arguments)
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        await new TaskCreateApiMethod(fixture.Database).ExecuteAsync(Json(arguments));
        var task = Assert.Single(await fixture.Database.GetTasksAsync());
        Assert.Null(task.DeadLineAtUTC); Assert.Null(task.RemindAtUTC);
    }

    [Fact]
    public async Task RelativeAndIndependentTaskRemindersRoundTripUtc()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var method = new TaskCreateApiMethod(fixture.Database);
        await method.ExecuteAsync(Json("""{"title":"Со сроком","deadline":"2030-01-02T15:00:00+03:00","remind_minutes":30}"""));
        await method.ExecuteAsync(Json("""{"title":"Без срока","remind_at":"2030-01-02T15:00:00+03:00"}"""));
        var tasks = await fixture.Database.GetTasksAsync();
        var timed = tasks.Single(task => task.Title == "Со сроком");
        Assert.Equal(TimeSpan.FromMinutes(30), timed.DeadLineAtUTC - timed.RemindAtUTC);
        var untimed = tasks.Single(task => task.Title == "Без срока");
        Assert.Null(untimed.DeadLineAtUTC); Assert.Equal(new DateTime(2030, 1, 2, 12, 0, 0, DateTimeKind.Utc), untimed.RemindAtUTC);
    }

    [Theory]
    [InlineData("{\"title\":\"x\",\"remind_minutes\":15}")]
    [InlineData("{\"title\":\"x\",\"deadline\":\"2030-01-01T10:00:00Z\",\"remind_minutes\":-1}")]
    [InlineData("{\"title\":\"x\",\"deadline\":\"2030-01-01T10:00:00Z\",\"remind_at\":\"2030-01-01T11:00:00Z\"}")]
    [InlineData("{\"title\":\"x\",\"deadline\":\"2030-01-01T10:00:00Z\",\"remind_minutes\":1,\"remind_at\":\"2030-01-01T09:00:00Z\"}")]
    public async Task InvalidRemindersNeverWriteATask(string arguments)
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        await Assert.ThrowsAsync<ChatBackendException>(() => new TaskCreateApiMethod(fixture.Database).ExecuteAsync(Json(arguments)));
        Assert.Empty(await fixture.Database.GetTasksAsync());
    }

    [Fact]
    public async Task ScheduleCreateListDeleteUseExistingScheduleTable()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var dispatcher = new ApiMethodDispatcher(); ApiMethodRegistration.RegisterAll(dispatcher, fixture.Database);
        await dispatcher.ExecuteAsync("schedule.create", Json("""{"title":"Встреча","start":"2030-01-02T15:00:00+03:00","end":"2030-01-02T16:00:00+03:00","remind_minutes":10}"""));
        var item = Assert.Single(await fixture.Database.GetScheduleAsync());
        Assert.Equal(new DateTime(2030, 1, 2, 12, 0, 0, DateTimeKind.Utc), item.StartsAtUTC);
        Assert.Equal(10, item.RemindMinutesTime); Assert.Empty(await fixture.Database.GetTasksAsync());
        var list = JsonSerializer.SerializeToElement(await dispatcher.ExecuteAsync("schedule.list", Json("""{"from":"2030-01-02T12:30:00Z","to":"2030-01-02T13:30:00Z"}""")));
        Assert.Equal(item.Id, Assert.Single(list.GetProperty("events").EnumerateArray()).GetProperty("id").GetInt32());
        await dispatcher.ExecuteAsync("schedule.delete", JsonSerializer.SerializeToElement(new { id = item.Id }));
        Assert.Empty(await fixture.Database.GetScheduleAsync());
    }

    [Theory]
    [InlineData("{\"title\":\"x\",\"start\":\"bad\"}")]
    [InlineData("{\"title\":\"x\",\"start\":\"2030-01-01T10:00:00Z\",\"end\":\"2030-01-01T09:00:00Z\"}")]
    [InlineData("{\"title\":\"x\",\"start\":\"2030-01-01T10:00:00Z\",\"remind_minutes\":-1}")]
    public async Task InvalidScheduleDoesNotWrite(string arguments)
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        await Assert.ThrowsAsync<ChatBackendException>(() => new ScheduleCreateApiMethod(fixture.Database).ExecuteAsync(Json(arguments)));
        Assert.Empty(await fixture.Database.GetScheduleAsync());
    }

    [Fact]
    public async Task ModelCreatesScheduleOnceAndRestoringHistoryDoesNotReplayIt()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var backend = new ScheduleBackend(); var dispatcher = new ApiMethodDispatcher(); ApiMethodRegistration.RegisterAll(dispatcher, fixture.Database);
        await using var controller = new ChatController(backend, new SqliteChatHistoryStore(fixture.Path), dispatcher, new ChatJournal("test", fixture.Folder));
        await controller.InitializeAsync(default); await controller.SelectModelAsync("local", default);
        var reply = await controller.ReplyAsync(new ChatRequest("Добавь встречу"), default);
        Assert.Contains("добавлено в расписание", reply); Assert.Equal(1, backend.Calls);
        Assert.Equal(reply, (await controller.ReadCurrentAsync(default)).Last().Content);
        await controller.OpenAsync(controller.ConversationId!, default);
        Assert.Single(await fixture.Database.GetScheduleAsync());
    }

    [WpfFact]
    public async Task ManualUiCreatesUntimedTaskAndAnEventWithReminder()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var window = new CalendarWindow(fixture.Database);
        try
        {
            ((TextBox)window.FindName("ManualTitle")).Text = "Без дедлайна из UI";
            ((CheckBox)window.FindName("ManualHasDeadline")).IsChecked = false;
            ((DatePicker)window.FindName("ManualDeadlinePicker")).SelectedDate = null;
            var taskButton = (Button)window.FindName("SaveTaskButton"); taskButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitButtonAsync(taskButton);
            Assert.Null(Assert.Single(await fixture.Database.GetTasksAsync()).DeadLineAtUTC);
            ((TextBox)window.FindName("EventTitle")).Text = "Встреча из UI";
            ((CheckBox)window.FindName("EventReminderEnabled")).IsChecked = true;
            ((TextBox)window.FindName("EventReminderMinutes")).Text = "30";
            var eventButton = (Button)window.FindName("SaveEventButton"); eventButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitButtonAsync(eventButton);
            var item = Assert.Single(await fixture.Database.GetScheduleAsync()); Assert.Equal(30, item.RemindMinutesTime);
            Assert.Equal("Встреча из UI", item.Title);
        }
        finally { window.Close(); }
    }

    private static async Task WaitButtonAsync(Button button)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!button.IsEnabled) await Task.Delay(10, timeout.Token);
    }
    private sealed class ScheduleBackend : IChatBackend
    {
        public int Calls { get; private set; }
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["local"]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken ct = default)
        { Calls++; return Task.FromResult("""{"text":"Готово","command":{"name":"schedule.create","arguments":{"title":"Встреча","start":"2030-01-01T10:00:00Z"}}}"""); }
    }
}
