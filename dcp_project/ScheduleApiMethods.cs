using System.Text.Json;
using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Data.Components;

namespace dcp_project;

public sealed class ScheduleCreateApiMethod(DatabaseService database) : IApiMethod
{
    public string Name => "schedule.create";
    public string Description => "Создать разовое событие расписания: название, начало, необязательный конец и напоминание за N минут.";
    public JsonElement ArgumentsSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string" }, description = new { type = "string" },
            start = new { type = "string", description = "Начало ISO 8601 с часовым поясом" },
            end = new { type = new[] { "string", "null" }, description = "Необязательное окончание ISO 8601" },
            remind_minutes = new { type = new[] { "integer", "null" }, minimum = 0, maximum = CalendarInput.MaxReminderMinutes }
        },
        required = new[] { "title", "start" }, additionalProperties = false
    });
    public async Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommandArguments.Validate(arguments, ArgumentsSchema);
        var title = arguments.GetProperty("title").GetString()!.Trim();
        if (title.Length == 0) throw new ChatBackendException("Введите название события.");
        var start = CalendarInput.ReadDate(arguments, "start", required: true)!.Value;
        var end = CalendarInput.ReadDate(arguments, "end");
        if (end < start) throw new ChatBackendException("Конец события не может быть раньше начала.");
        var minutes = CalendarInput.ReadReminderMinutes(arguments);
        _ = CalendarInput.ReminderAt(start, minutes);
        var item = new ScheduleEvent
        {
            Title = title,
            OtherDescription = arguments.TryGetProperty("description", out var description) ? description.GetString() : null,
            StartsAtUTC = start, EndsAtUTC = end, RemindMinutesTime = minutes
        };
        cancellationToken.ThrowIfCancellationRequested();
        var id = await database.AddScheduleEventAsync(item);
        return new { id, title, start, end, remind_minutes = minutes };
    }
}

public sealed class ScheduleListApiMethod(DatabaseService database) : IApiMethod
{
    public string Name => "schedule.list";
    public string Description => "Получить события расписания, при необходимости в диапазоне from/to (ISO 8601).";
    public JsonElement ArgumentsSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object", properties = new { from = new { type = "string" }, to = new { type = "string" } },
        additionalProperties = false
    });
    public async Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommandArguments.Validate(arguments, ArgumentsSchema);
        var from = CalendarInput.ReadDate(arguments, "from"); var to = CalendarInput.ReadDate(arguments, "to");
        if (from > to) throw new ChatBackendException("Начало диапазона позже конца.");
        var events = await database.GetScheduleAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return new { events = events.Where(e => (!from.HasValue || (e.EndsAtUTC ?? e.StartsAtUTC) >= from) &&
                (!to.HasValue || e.StartsAtUTC <= to)).Select(e => new
            { id = e.Id, title = e.Title, description = e.OtherDescription, start = e.StartsAtUTC, end = e.EndsAtUTC,
                remind_minutes = e.RemindMinutesTime, repeat_rule = e.RepeatRule }).ToArray() };
    }
}

public sealed class ScheduleDeleteApiMethod(DatabaseService database) : IApiMethod
{
    public string Name => "schedule.delete";
    public string Description => "Удалить событие расписания по ID.";
    public JsonElement ArgumentsSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object", properties = new { id = new { type = "integer", minimum = 1 } },
        required = new[] { "id" }, additionalProperties = false
    });
    public async Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommandArguments.Validate(arguments, ArgumentsSchema);
        if (!arguments.GetProperty("id").TryGetInt32(out var id) || id <= 0)
            throw new ChatBackendException("id должен быть положительным Int32.");
        cancellationToken.ThrowIfCancellationRequested();
        return new { id, deleted = await database.DeleteScheduleEventAsync(id) };
    }
}
