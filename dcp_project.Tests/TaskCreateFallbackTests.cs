using dcp_project;

namespace dcp_project.Tests;

public sealed class TaskCreateFallbackTests
{
    [Fact]
    public void ParsesExplicitTaskRequestUsingLocalTimeAndPriority()
    {
        const string input = "И добавь задачу на 07.12.2026 «Прийти на пары» на 09:30 приоритет = 1";

        var parsed = TaskCreateFallback.TryParse(input, out var request);

        Assert.True(parsed);
        Assert.NotNull(request);
        Assert.Equal("Прийти на пары", request.Title);
        Assert.Equal(1, request.Priority);
        Assert.Equal(new DateTime(2026, 12, 7, 9, 30, 0), request.DeadlineLocal!.Value.DateTime);
        Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(request.DeadlineLocal.Value.DateTime),
            request.DeadlineLocal.Value.Offset);
        Assert.True(DateTimeOffset.TryParse(request.Arguments.GetProperty("deadline").GetString(),
            out var serializedDeadline));
        Assert.Equal(request.DeadlineLocal.Value, serializedDeadline);
    }

    [Fact]
    public void DoesNotGuessAnUnquotedTaskTitle()
    {
        const string input = "Добавь задачу на 07.12.2026 в 09:30 приоритет 1";

        Assert.False(TaskCreateFallback.TryParse(input, out _));
    }

    [Fact]
    public void DoesNotTreatNegatedRequestAsAnInstruction()
    {
        Assert.False(TaskCreateFallback.IsExplicitCreateIntent("Не добавь задачу «Тест»"));
    }
}
