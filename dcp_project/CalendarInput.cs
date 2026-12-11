using System.Globalization;
using System.Text.Json;
using Dsp.Chatbot;

namespace dcp_project;

public static class CalendarInput
{
    public const int MaxReminderMinutes = 525600;
    public static DateTime? ReadDate(JsonElement arguments, string name, bool required = false)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            if (required) throw new ChatBackendException($"Укажите дату {name}.");
            return null;
        }
        if (value.ValueKind != JsonValueKind.String || !DateTimeOffset.TryParse(value.GetString(),
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            throw new ChatBackendException($"Некорректная дата {name}. Используйте ISO 8601 с часовым поясом.");
        return parsed.UtcDateTime;
    }

    public static int? ReadReminderMinutes(JsonElement arguments)
    {
        if (!arguments.TryGetProperty("remind_minutes", out var value) || value.ValueKind == JsonValueKind.Null) return null;
        if (!value.TryGetInt32(out var minutes) || minutes is < 0 or > MaxReminderMinutes)
            throw new ChatBackendException($"Напоминание задаётся в минутах от 0 до {MaxReminderMinutes}.");
        return minutes;
    }

    public static DateTime? ReminderAt(DateTime? anchorUtc, int? minutes, DateTime? explicitUtc = null)
    {
        if (minutes.HasValue && explicitUtc.HasValue)
            throw new ChatBackendException("Укажите remind_minutes или remind_at, а не оба поля.");
        if (minutes is < 0 or > MaxReminderMinutes) throw new ChatBackendException("Недопустимый срок напоминания.");
        if (minutes.HasValue && anchorUtc is null)
            throw new ChatBackendException("Для напоминания за N минут нужен дедлайн. Без дедлайна задайте remind_at.");
        if (explicitUtc.HasValue && anchorUtc.HasValue && explicitUtc > anchorUtc)
            throw new ChatBackendException("Напоминание должно быть не позже дедлайна.");
        try { return minutes.HasValue ? anchorUtc!.Value.AddMinutes(-minutes.Value) : explicitUtc; }
        catch (ArgumentOutOfRangeException) { throw new ChatBackendException("Дата напоминания вне допустимого диапазона."); }
    }
}
