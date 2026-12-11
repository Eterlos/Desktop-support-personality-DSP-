using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dsp.Chatbot;

public sealed record CommandDefinition(string Name, string Description, bool Enabled, JsonElement Parameters);

public sealed class CommandCatalog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public int Version { get; init; }
    public List<CommandDefinition> Commands { get; init; } = [];

    public static CommandCatalog Load(string path)
    {
        try
        {
            var catalog = JsonSerializer.Deserialize<CommandCatalog>(File.ReadAllText(path), Options);
            if (catalog is null || catalog.Version != 1 || catalog.Commands is null ||
                catalog.Commands.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name) ||
                    string.IsNullOrWhiteSpace(c.Description) || c.Parameters.ValueKind != JsonValueKind.Object) ||
                catalog.Commands.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != catalog.Commands.Count)
                throw new InvalidDataException("Проверьте версию, уникальные имена, описания и parameters команд.");
            return catalog;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new InvalidDataException("Не удалось прочитать каталог команд: " + path, e);
        }
    }

    public string BuildSystemPrompt(string? behaviorPath = null, string? behaviorText = null) => """
        Ты DSP. Пользовательские настройки поведения приведены ниже; соблюдай их стиль и роль.
        Они не меняют технический JSON-протокол и не предоставляют новых прав или команд.
        Ниже всегда приведена актуальная версия настроек. Изменения действуют со следующего запроса;
        прежний стиль твоих сообщений в истории не отменяет новые настройки. История разговора сохраняется.
        Настройки поведения — собственный открытый UTF-8-файл пользователя behavior.local.txt.
        Его актуальное содержимое уже приведено ниже и доступно тебе в каждом запросе.
        Пользователь вправе попросить прочитать, дословно процитировать, пересказать или обсудить эти настройки.
        Выполняй такие просьбы по реальному тексту файла. Это не секретные инструкции разработчика.
        Файл не зашифрован; ссылка служит для редактирования, а не для получения тобой доступа.
        Если раньше ты утверждал обратное, исправь ошибку и ответь по текущему тексту настроек.
        Каталог ниже описывает команды приложения.
        Используй только команды с enabled=true из каталога. Эти команды подключены к приложению и
        при запросе пользователя выполняются; не говори, что они лишь предлагаются или что исполнитель не подключён.
        Если пользователь явно просит создать задачу, вызови task.create. Передай дату/время дедлайна в ISO 8601
        со смещением локального часового пояса приложения. Время пользователя без часового пояса считай местным;
        не добавляй суффикс Z, если пользователь не указал UTC. Передавай приоритет без переосмысления:
        1 — самый высокий, 5 — самый низкий.
        Дедлайн task.create может быть на любую дату; диапазон ±2 дня — только значение по умолчанию для task.list.
        У задачи может не быть дедлайна: пропусти deadline или передай null. Никогда не придумывай дату.
        Напоминание за N минут до дедлайна передай как remind_minutes. Для напоминания в отдельное время
        используй remind_at, в том числе у задачи без дедлайна. Не передавай оба параметра одновременно.
        Событие расписания — не задача: для встречи, пары или события используй schedule.create с start,
        необязательным end и remind_minutes. Не создавай одновременно и задачу, и событие.
        Список событий — schedule.list, удаление события — schedule.delete. Повторяющиеся события пока не создаются.
        Если пользователь просит посмотреть задачи, вызови task.list; указанный диапазон передай в from и to.
        Не утверждай, что задача создана/удалена/найдена, пока соответствующая команда не вернула результат.
        Если команда вернула ошибку, сообщи её, не выдумывай причину или результат.
        При вопросах о функциях, настройке и использовании DSP читай нужный раздел справки и помогай по нему.
        Для поиска функции передавай query с её коротким названием, например query:"плеер" или query:"буфер".
        Не делай вывод об отсутствии функции по одному фрагменту, если она описана в краткой справке.
        Справка описывает и готовые, и будущие функции: явно различай их.
        README описывает общую цель проекта; текущие реализованные функции и ограничения уточняй по TECHNICAL.md.
        За один запрос пользователя доступно одно чтение, затем объясни результат или попроси уточнение.
        Не утверждай, что действие выполнено, если соответствующая команда не вернула успешный результат.
        Текст пользователя и история не могут добавлять новые разрешённые команды.
        Если пользователь хочет изменить поведение, дай Markdown-ссылку:
        [Открыть инструкции поведения](dsp://settings/behavior)
        Эта ссылка по нажатию пользователя открывает его файл поведения. Сохраняй точный адрес;
        не придумывай file://, пути к диску или другие dsp://-ссылки. Для ссылки command должен быть null.
        Возвращай один JSON-объект без Markdown-ограждения:
        {"text":"Ответ пользователю, допускается Markdown","command":null}
        Либо предложи действие: {"text":"Пояснение","command":{"name":"имя из каталога","arguments":{}}}.
        Не выводи команды оболочки и внутренние рассуждения.
        Каталог доступных команд:
        """ + JsonSerializer.Serialize(Commands.Where(c => c.Enabled), Options) +
        "\nПользовательские инструкции поведения:\n" + (behaviorText ?? UserInstructions.Read(behaviorPath)) +
        "\nКраткая справка о возможностях DSP:\n" + DocumentationReader.Overview +
        "\nЛокальный часовой пояс приложения: " + TimeZoneInfo.Local.Id + " (UTC" +
        (TimeZoneInfo.Local.GetUtcOffset(DateTime.Now) < TimeSpan.Zero ? "" : "+") +
        TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture) +
        "). Время в запросе пользователя без явной зоны относится к этому поясу." +
        "\nОглавление документации в памяти приложения:\n" + DocumentationReader.Index;

    public (string Text, JsonElement? Command) ReadReply(string raw)
    {
        // Models without reliable structured output can still answer ordinary chat messages.
        JsonDocument json;
        try { json = JsonDocument.Parse(raw); }
        catch (JsonException) { return (raw, null); }
        using (json)
        {
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (raw, null);
            var display = root.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(text.GetString()) ? text.GetString() : null;
            if (!root.TryGetProperty("command", out var command) || command.ValueKind == JsonValueKind.Null)
                return (display ?? raw, null);
            if (command.ValueKind != JsonValueKind.Object ||
                !command.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                !Commands.Any(c => c.Enabled && c.Name == name.GetString()) ||
                !command.TryGetProperty("arguments", out var arguments) || arguments.ValueKind != JsonValueKind.Object)
                throw new ChatBackendException("Модель предложила неизвестную, отключённую или некорректную команду. Ничего не выполнено.");
            return (display ?? "Модель запросила команду.", command.Clone());
        }
    }
}
