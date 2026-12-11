using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Data.Components;

namespace dcp_project;

/// <summary>
/// API-метод: создание задачи в БД через DatabaseService.AddTaskAsync.
/// </summary>
public sealed class TaskCreateApiMethod : IApiMethod
{
    private readonly DatabaseService _db;

    public TaskCreateApiMethod(DatabaseService db)
    {
        _db = db;
    }

    public string Name => "task.create";

    public string Description =>
        "Создать задачу с необязательным дедлайном, приоритетом 1-5 и напоминанием за N минут или в отдельное время.";

    public JsonElement ArgumentsSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            title = new { type = "string", description = "Название задачи" },
            description = new { type = "string", description = "Дополнительное описание задачи" },
            deadline = new { type = new[] { "string", "null" }, description = "Дедлайн ISO 8601 со смещением; пропустите или null, если дедлайн не нужен" },
            remind_minutes = new { type = new[] { "integer", "null" }, minimum = 0, maximum = CalendarInput.MaxReminderMinutes, description = "За сколько минут до дедлайна напомнить" },
            remind_at = new { type = new[] { "string", "null" }, description = "Отдельное время напоминания ISO 8601; подходит и задаче без дедлайна. Не совмещайте с remind_minutes" },
            priority = new { type = "integer", minimum = 1, maximum = 5, description = "Приоритет от 1 (высокий) до 5 (низкий)" }
        },
        required = new[] { "title" },
        additionalProperties = false
    });

    public async Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommandArguments.Validate(arguments, ArgumentsSchema);
        if (!arguments.TryGetProperty("title", out var titleEl) || titleEl.ValueKind != JsonValueKind.String)
            throw new ChatBackendException("Поле title (строка) обязательно для task.create.");

        var title = titleEl.GetString()!.Trim();
        if (title.Length == 0) throw new ChatBackendException("Название задачи не может быть пустым.");
        var description = arguments.TryGetProperty("description", out var descEl) && descEl.ValueKind == JsonValueKind.String
            ? descEl.GetString()
            : null;

        var deadline = CalendarInput.ReadDate(arguments, "deadline");
        var reminder = CalendarInput.ReminderAt(deadline, CalendarInput.ReadReminderMinutes(arguments),
            CalendarInput.ReadDate(arguments, "remind_at"));

        int priority = 1;
        if (arguments.TryGetProperty("priority", out var prEl) && prEl.ValueKind == JsonValueKind.Number)
        {
            if (!prEl.TryGetInt32(out priority) || priority is < 1 or > 5)
                throw new ChatBackendException("Приоритет должен быть целым числом от 1 до 5.");
        }

        var task = new UserTask
        {
            Title = title,
            OtherDescription = description,
            DeadLineAtUTC = deadline,
            RemindAtUTC = reminder,
            Priority = priority,
            Status = UserTaskStatus.Pending,
            CreatedAtUTC = DateTime.UtcNow,
            UpdatedAtUTC = DateTime.UtcNow
        };

        cancellationToken.ThrowIfCancellationRequested();
        var id = await _db.AddTaskAsync(task);
        return new { id, title, deadline, remind_at = reminder, priority, status = "Pending" };
    }
}

/// <summary>
/// API-метод: удаление задачи из БД по идентификатору через DatabaseService.DeleteTaskAsync.
/// </summary>
public sealed class TaskDeleteApiMethod : IApiMethod
{
    private readonly DatabaseService _db;

    public TaskDeleteApiMethod(DatabaseService db)
    {
        _db = db;
    }

    public string Name => "task.delete";

    public string Description =>
        "Удалить задачу из задачника по её идентификатору. Требуется поле id (целое число).";

    public JsonElement ArgumentsSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            id = new { type = "integer", description = "Идентификатор задачи для удаления" }
        },
        required = new[] { "id" },
        additionalProperties = false
    });

    public async Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommandArguments.Validate(arguments, ArgumentsSchema);
        if (!arguments.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number)
            throw new ChatBackendException("Поле id (целое число) обязательно для task.delete.");

        if (!idEl.TryGetInt32(out var id) || id <= 0)
            throw new ChatBackendException("id должен быть положительным целым числом Int32.");
        cancellationToken.ThrowIfCancellationRequested();
        var deleted = await _db.DeleteTaskAsync(id);
        return new { id, deleted };
    }
}


/// <summary>
/// API-метод: загрузка задач и разделение на четыре списка с пометками для бота.
/// Списки:
//   1. today_timed — задачи с дедлайном на сегодня (UTC) — важные.
//   2. today_untimed — задачи без дедлайна — менее важные.
//   3. early_overdue — задачи с дедлайном в диапазоне [from, сегодня) — просроченные.
//   4. near_upcoming — задачи с дедлайном в диапазоне (сегодня, to] — ближайшие.
// Диапазон по умолчанию: от сегодня − 2 дня до сегодня + 2 дня.
/// </summary>
public sealed class TaskListApiMethod : IApiMethod
{
    private readonly DatabaseService _db;

    public TaskListApiMethod(DatabaseService db)
    {
        _db = db;
    }

    public string Name => "task.list";

    public string Description =>
        "Получить задачи, разделённые на четыре группы: с дедлайном на сегодня, без дедлайна, " +
        "просроченные по диапазону и ближайшие по диапазону. Диапазон задаётся параметрами from/to (ISO 8601 UTC), " +
        "по умолчанию ±2 дня от сегодня.";

    public JsonElement ArgumentsSchema => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            from = new { type = "string", description = "Начало диапазона дат в формате ISO 8601 UTC (по умолчанию сегодня − 2 дня)" },
            to = new { type = "string", description = "Конец диапазона дат в формате ISO 8601 UTC (по умолчанию сегодня + 2 дня)" }
        },
        additionalProperties = false
    });

    public async Task<object?> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CommandArguments.Validate(arguments, ArgumentsSchema);
        var nowUtc = DateTime.UtcNow;
        var todayStart = new DateTime(nowUtc.Year, nowUtc.Month, nowUtc.Day, 0, 0, 0, DateTimeKind.Utc);
        var todayEnd = todayStart.AddDays(1).AddTicks(-1);

        DateTime fromDate = todayStart.AddDays(-2);
        DateTime toDate = todayStart.AddDays(2).AddDays(1).AddTicks(-1);

        if (arguments.TryGetProperty("from", out var fromEl) && fromEl.ValueKind == JsonValueKind.String)
        {
            if (DateTime.TryParse(fromEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                fromDate = parsed.ToUniversalTime();
            else throw new ChatBackendException("Некорректное начало диапазона from.");
        }

        if (arguments.TryGetProperty("to", out var toEl) && toEl.ValueKind == JsonValueKind.String)
        {
            if (DateTime.TryParse(toEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                toDate = parsed.ToUniversalTime();
            else throw new ChatBackendException("Некорректный конец диапазона to.");
        }

        if (fromDate > toDate) throw new ChatBackendException("Начало диапазона не может быть позже конца.");
        cancellationToken.ThrowIfCancellationRequested();
        var allTasks = await _db.GetTasksAsync();

        var todayTimed = new List<object>();
        var todayUntimed = new List<object>();
        var earlyOverdue = new List<object>();
        var nearUpcoming = new List<object>();

        foreach (var t in allTasks)
        {
            var item = new
            {
                id = t.Id,
                title = t.Title,
                description = t.OtherDescription,
                deadline = t.DeadLineAtUTC?.ToString("o", CultureInfo.InvariantCulture),
                remind_at = t.RemindAtUTC?.ToString("o", CultureInfo.InvariantCulture),
                priority = t.Priority,
                status = t.Status.ToString()
            };

            if (t.DeadLineAtUTC is { } deadline)
            {
                var deadlineDate = deadline.Date;
                if (deadlineDate == todayStart.Date)
                {
                    todayTimed.Add(item);
                }
                else if (deadline >= fromDate && deadline < todayStart)
                {
                    earlyOverdue.Add(item);
                }
                else if (deadline > todayEnd && deadline <= toDate)
                {
                    nearUpcoming.Add(item);
                }
            }
            else
            {
                todayUntimed.Add(item);
            }
        }

        return new
        {
            today_timed = todayTimed,
            today_untimed = todayUntimed,
            early_overdue = earlyOverdue,
            near_upcoming = nearUpcoming,
            annotations = new
            {
                today_timed_priority = "Высокий приоритет для внимания — задачи с дедлайном на сегодня.",
                today_untimed_priority = "Низкий приоритет — задачи без дедлайна.",
                early_overdue_warning = earlyOverdue.Count > 0
                    ? "Есть просроченные дедлайны — рекомендуем напомнить пользователю."
                    : null,
                near_upcoming_note = "Выполнять, если останется время или по настройкам пользователя."
            }
        };
    }
}
