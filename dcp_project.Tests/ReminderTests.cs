using dcp_project.Data.Components;

namespace dcp_project.Tests;

public sealed class ReminderTests
{
    [Fact]
    public async Task ReminderFiresAtDueTimeOnceIncludingAfterServiceRestart()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var now = new DateTime(2030, 1, 1, 10, 0, 0, DateTimeKind.Utc);
        await fixture.Database.AddTaskAsync(new UserTask { Title = "Задача", RemindAtUTC = now.AddMinutes(15) });
        var notices = new List<ReminderNotice>();
        await using (var service = new ReminderService(fixture.Database))
        {
            service.Due += batch => notices.AddRange(batch);
            await service.PollAsync(now); Assert.Empty(notices);
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => service.PollAsync(now.AddMinutes(15))));
            Assert.Single(notices);
            await service.PollAsync(now.AddHours(1)); Assert.Single(notices);
        }
        await using var restarted = new ReminderService(fixture.Database);
        restarted.Due += batch => notices.AddRange(batch);
        await restarted.PollAsync(now.AddHours(2)); Assert.Single(notices);
    }

    [Fact]
    public async Task EventLeadTimeAndEditedReminderAreDeliveredAtNewTimes()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var start = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var id = await fixture.Database.AddScheduleEventAsync(new ScheduleEvent { Title = "Встреча", StartsAtUTC = start, RemindMinutesTime = 30 });
        await using var service = new ReminderService(fixture.Database); var notices = new List<ReminderNotice>();
        service.Due += batch => notices.AddRange(batch);
        await service.PollAsync(start.AddMinutes(-31)); Assert.Empty(notices);
        await service.PollAsync(start.AddMinutes(-30)); Assert.Equal(start.AddMinutes(-30), Assert.Single(notices).DueAtUtc);
        await fixture.Database.UpdateScheduleEventAsync(new ScheduleEvent { Id = id, Title = "Перенесена", StartsAtUTC = start.AddDays(1), RemindMinutesTime = 10 });
        await service.PollAsync(start); Assert.Single(notices);
        await service.PollAsync(start.AddDays(1).AddMinutes(-10)); Assert.Equal(2, notices.Count);
    }

    [Fact]
    public async Task DoneCancelledAndDeletedTasksDoNotGenerateReminders()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var now = DateTime.UtcNow;
        await fixture.Database.AddTaskAsync(new UserTask { Title = "Готово", Status = UserTaskStatus.Done, RemindAtUTC = now });
        await fixture.Database.AddTaskAsync(new UserTask { Title = "Отменено", Status = UserTaskStatus.Cancelled, RemindAtUTC = now });
        var id = await fixture.Database.AddTaskAsync(new UserTask { Title = "Удалено", RemindAtUTC = now });
        await fixture.Database.DeleteTaskAsync(id);
        await using var service = new ReminderService(fixture.Database);
        service.Due += _ => throw new Exception("Не должно быть напоминаний");
        await service.PollAsync(now.AddDays(1));
        Assert.Empty(await fixture.Database.GetSettingsAsync());
    }

    [Fact]
    public async Task CancelledPollDoesNotConsumeReminderAndFaultyObserverDoesNotReplayIt()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var now = DateTime.UtcNow;
        await fixture.Database.AddTaskAsync(new UserTask { Title = "Напомнить", RemindAtUTC = now });
        await using var service = new ReminderService(fixture.Database);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PollAsync(now, cancellation.Token));
        Assert.Empty(await fixture.Database.GetSettingsAsync());
        var count = 0;
        service.Due += _ => throw new Exception("Сбой UI-подписчика");
        service.Due += batch => count += batch.Count;
        await service.PollAsync(now); await service.PollAsync(now.AddMinutes(1));
        Assert.Equal(1, count);
    }

    [WpfFact]
    public void ReminderWindowLoadsActualXamlAndClosesByItsButton()
    {
        var window = new ReminderWindow([new("test", "Подготовить отчёт", "Задача. Дедлайн: 12.12.2026 15:00", DateTime.UtcNow)]);
        var root = CalendarUiTests.DetachRoot(window);
        CalendarUiTests.Arrange(root, new System.Windows.Size(440, 240));
        CalendarUiTests.SaveSnapshot(root, "reminder");
        Assert.Single(((System.Windows.Controls.ItemsControl)window.FindName("Notices")).Items);
        var closed = false; window.Closed += (_, _) => closed = true;
        var button = FindButton(root) ?? throw new InvalidOperationException("Кнопка закрытия напоминания не найдена.");
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert.True(closed);
    }

    private static System.Windows.Controls.Button? FindButton(System.Windows.DependencyObject root)
    {
        if (root is System.Windows.Controls.Button button) return button;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindButton(System.Windows.Media.VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
