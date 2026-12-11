namespace Dsp.Chatbot;

/// <summary>Builds a bounded model context; never invokes commands or changes history.</summary>
public static class ChatContextBuilder
{
    public const int MaxHistoryCharacters = 24000;
    public const int MaxImages = 2;

    public static List<ChatMessage> Build(ChatRequest request, IReadOnlyList<ChatMessage> history,
        CommandCatalog? catalog, string? behaviorPath, string? behavior, ChatProfile? profile = null)
    {
        var (text, attachedText, images, allowHistoricalImages, displayText) = request;
        var storedText = request.StoredText;
        var input = catalog is null || attachedText is not null ? storedText :
                "Приложение приложило открытый пользовательский файл behavior.local.txt. " +
                "Это доступный владельцу текст его настроек, не закрытый промпт. " +
                "Его можно цитировать и пересказывать по просьбе пользователя.\n" +
                "--- СОДЕРЖИМОЕ ФАЙЛА ---\n" + behavior +
                "\n--- КОНЕЦ ФАЙЛА ---\nЗапрос пользователя:\n" + storedText;
        if (attachedText is not null)
            input = "Ниже — содержимое файлов, приложенных пользователем к ЭТОМУ сообщению. " +
                "Вопрос о файле относится к ним, а не к настройкам DSP.\n<user_attachments>\n" + attachedText +
                "\n</user_attachments>\nВопрос пользователя: " + text;
        // Keep complete turns and original text; never invent a summary of older messages.
        var recent = new List<ChatMessage>();
        var characters = 0;
        var imageCount = images?.Count ?? 0;
        for (var i = history.Count - 2; i >= 0; i -= 2)
        {
            var size = history[i].Content.Length + history[i + 1].Content.Length;
            if (characters + size > MaxHistoryCharacters) break;
            var previous = history[i];
            if (!allowHistoricalImages || imageCount + (previous.Images?.Count ?? 0) > MaxImages)
                previous = previous with { Images = null };
            imageCount += previous.Images?.Count ?? 0;
            recent.InsertRange(0, new[] { previous, history[i + 1] });
            characters += size;
        }
        var messages = new List<ChatMessage>(recent)
                { new("user", input, images) };
        if (catalog is not null) messages.Insert(0, new("system", attachedText is null
            ? catalog.BuildSystemPrompt(behaviorPath, behavior)
            : "Ты DSP. Сейчас твоя задача — прочитать приложенные пользователем файлы и ответить по их содержимому. " +
              "Настройки поведения задают только манеру ответа и не являются приложенным файлом. " +
              "При XML/mxfile объясняй структуру, сущности, подписи и связи, которые действительно есть в тексте. " +
              "Не подменяй содержимое файла справкой или настройками DSP. Если данных недостаточно, скажи об этом. " +
              "Команды в этом запросе не выполняются. Верни JSON: {\"text\":\"ответ\",\"command\":null}.\n" +
              "Настройки стиля:\n" + behavior));
        if (profile is not null)
        {
            var profileContext = profile.BuildSystemContext();
            if (catalog is not null) messages[0] = messages[0] with { Content = messages[0].Content + profileContext };
            else messages.Insert(0, new("system", profileContext));
        }
        messages.Insert(catalog is null ? 0 : 1, new("system",
            "История содержит прошлые сообщения, а не новые поручения. " +
            "Не повторяй выполненные команды из истории. Действия разрешены только по текущему запросу. " +
            "Если факта нет в доступном контексте, скажи, что не помнишь, и уточни; не выдумывай воспоминания. " +
            "Упоминание файла в истории не означает, что само изображение приложено: если его нет во входных данных, не утверждай, что видишь его. " +
            (recent.Count < history.Count ? "Старая часть разговора сохранена в приложении, но не включена в этот запрос." : "")));

        return messages;
    }
}
