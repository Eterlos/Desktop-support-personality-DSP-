using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace dcp_project;

/// <summary>
/// Deterministic fallback for explicit Russian task-creation commands when a small model
/// returns plain text instead of calling task.create. It only accepts a quoted title.
/// </summary>
public static class TaskCreateFallback
{
    private static readonly Regex AddBeforeTask = new(
        @"\b(?:добавь|создай|запиши|запланируй)\b.{0,100}\bзадач[а-яё]*\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex AddAfterTask = new(
        @"\bзадач[а-яё]*\b.{0,100}\b(?:добавь|создай|запиши|запланируй)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex NegatedAdd = new(
        @"\bне\s+(?:добавь|создай|запиши|запланируй)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QuotedTitle = new(
        "[«\"“](?<title>[^»\"”]+)[»\"”]",
        RegexOptions.CultureInvariant);
    private static readonly Regex NumericDate = new(
        @"(?<!\d)(?<date>\d{1,2}\.\d{1,2}\.\d{4}|\d{4}-\d{2}-\d{2})(?!\d)",
        RegexOptions.CultureInvariant);
    private static readonly Regex Time = new(
        @"(?<!\d)(?<time>(?:[01]?\d|2[0-3]):[0-5]\d)(?!\d)",
        RegexOptions.CultureInvariant);
    private static readonly Regex Priority = new(
        @"\b(?:приоритет|важность)\s*(?:=|:)?\s*(?<value>[1-5])\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public sealed record Request(JsonElement Arguments, string Title, DateTimeOffset? DeadlineLocal, int Priority);

    public static bool IsExplicitCreateIntent(string text) =>
        !NegatedAdd.IsMatch(text) && (AddBeforeTask.IsMatch(text) || AddAfterTask.IsMatch(text));

    public static bool TryParse(string text, out Request? request)
    {
        request = null;
        if (!IsExplicitCreateIntent(text)) return false;
        // A strict fallback must not silently discard a reminder requested by the user.
        if (Regex.IsMatch(text, @"напом|уведом", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;

        var titleMatch = QuotedTitle.Match(text);
        if (!titleMatch.Success) return false;
        var title = titleMatch.Groups["title"].Value.Trim();
        if (title.Length == 0) return false;

        DateOnly? date = null;
        var dateMatch = NumericDate.Match(text);
        if (dateMatch.Success)
        {
            var formats = dateMatch.Groups["date"].Value.Contains('.')
                ? new[] { "d.M.yyyy", "dd.MM.yyyy" }
                : new[] { "yyyy-MM-dd" };
            if (!DateOnly.TryParseExact(dateMatch.Groups["date"].Value, formats,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                return false;
            date = parsedDate;
        }
        else if (Regex.IsMatch(text, @"\bпослезавтра\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            date = DateOnly.FromDateTime(DateTime.Today.AddDays(2));
        else if (Regex.IsMatch(text, @"\bзавтра\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            date = DateOnly.FromDateTime(DateTime.Today.AddDays(1));
        else if (Regex.IsMatch(text, @"\bсегодня\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            date = DateOnly.FromDateTime(DateTime.Today);

        var timeMatch = Time.Match(text);
        if (timeMatch.Success && !date.HasValue) return false;

        DateTimeOffset? localDeadline = null;
        if (date.HasValue)
        {
            var time = timeMatch.Success
                ? TimeOnly.ParseExact(timeMatch.Groups["time"].Value, new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture)
                : new TimeOnly(23, 59);
            var localDateTime = date.Value.ToDateTime(time, DateTimeKind.Unspecified);
            localDeadline = new DateTimeOffset(localDateTime, TimeZoneInfo.Local.GetUtcOffset(localDateTime));
        }

        var priorityMatch = Priority.Match(text);
        var priority = priorityMatch.Success && int.TryParse(priorityMatch.Groups["value"].Value,
            NumberStyles.None, CultureInfo.InvariantCulture, out var parsedPriority)
            ? parsedPriority
            : 1;

        var arguments = new Dictionary<string, object?>
        {
            ["title"] = title,
            ["priority"] = priority
        };
        if (localDeadline.HasValue)
            arguments["deadline"] = localDeadline.Value.ToString("O", CultureInfo.InvariantCulture);

        request = new Request(JsonSerializer.SerializeToElement(arguments), title, localDeadline, priority);
        return true;
    }
}
