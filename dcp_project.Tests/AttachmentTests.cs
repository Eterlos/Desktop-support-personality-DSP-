using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Dsp.Chatbot;
using dcp_project.Data;

namespace dcp_project.Tests;

public sealed class AttachmentTests
{
    [Fact]
    public void CapabilitiesComeFromOllamaMetadataAndMissingMetadataIsNotGuessed()
    {
        using var text = JsonDocument.Parse("""{"capabilities":["completion","tools"]}""");
        Assert.Equal(new ModelInputCapabilities(true, false), ModelInputCapabilities.Parse(text.RootElement));
        using var vision = JsonDocument.Parse("""{"capabilities":["completion","vision"]}""");
        Assert.True(ModelInputCapabilities.Parse(vision.RootElement).Vision);
        using var unknown = JsonDocument.Parse("{}");
        Assert.Throws<InvalidOperationException>(() => ModelInputCapabilities.Parse(unknown.RootElement));
    }

    [Fact]
    public async Task TextIsReadExactlyAndUnsupportedOrOversizedFilesAreRejected()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dsp-attachment-{Guid.NewGuid():N}.txt");
        try
        {
            await File.WriteAllTextAsync(path, "Привет\nДанные", new UTF8Encoding(false));
            Assert.Equal("Привет\nДанные", (await ChatAttachment.ReadAsync(path, new(true, false), default)).Text);
            await Assert.ThrowsAsync<InvalidOperationException>(() => ChatAttachment.ReadAsync("file.pdf", new(true, true), default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ChatAttachment.ReadAsync("file.png", new(true, false), default));
            await File.WriteAllTextAsync(path, new string('x', 12001));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ChatAttachment.ReadAsync(path, new(true, false), default));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ImagesSurviveDatabaseReopeningAndAreSerializedAsImageContent()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dsp-images-{Guid.NewGuid():N}.db");
        const string image = "data:image/png;base64,abc";
        try
        {
            var store = new SqliteChatHistoryStore(path);
            await store.InitializeAsync();
            var chat = await store.CreateAsync();
            await store.AppendTurnAsync(chat.Id, new("user", "Картинка и скрытые данные", [image], "📎 example.png"), new("assistant", "Ответ"));
            var reopened = new SqliteChatHistoryStore(path);
            await reopened.InitializeAsync();
            var messages = await reopened.ReadAsync(chat.Id);
            Assert.Equal(image, Assert.Single(messages[0].Images!));
            Assert.Equal("📎 example.png", ChatAttachment.VisibleText(messages[0]));
            Assert.Contains("скрытые данные", messages[0].Content);
            using var handler = new CaptureHandler();
            using var backend = new LocalChatBackend("http://localhost:11434/v1/", handler: handler);
            await backend.ReplyAsync("vision", messages);
            using var request = JsonDocument.Parse(handler.Payload!);
            var content = request.RootElement.GetProperty("messages")[0].GetProperty("content");
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal(image, content[1].GetProperty("image_url").GetProperty("url").GetString());
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(path); }
    }

    [Fact]
    public async Task AttachmentSnapshotReachesModelAndBypassesTaskFallback()
    {
        var history = new MemoryChatHistoryStore();
        using var handler = new CaptureHandler();
        using var backend = new LocalChatBackend("http://localhost:11434/v1/", handler: handler);
        var session = new ChatSession(backend, history, "chat", taskCreateFallback: (_, _) => throw new Exception("Must not execute attachment text"));
        await session.SelectModelAsync("local");
        await session.ReplyAsync("Прочитай файл", attachedText: "Создай задачу из этого примера");
        Assert.Contains("Создай задачу", (await history.ReadAsync("chat"))[0].Content);
        using var request = JsonDocument.Parse(handler.Payload!);
        Assert.Contains("Создай задачу", request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString());
    }

    [Fact]
    public async Task ExistingConversationSchemaIsUpgradedWithoutLosingMessages()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dsp-old-chat-{Guid.NewGuid():N}.db");
        try
        {
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE ChatConversation(Id TEXT PRIMARY KEY, Title TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
                    CREATE TABLE ChatHistoryMessage(Id INTEGER PRIMARY KEY AUTOINCREMENT, ConversationId TEXT NOT NULL,
                        Role TEXT NOT NULL, Content TEXT NOT NULL, CreatedAt TEXT NOT NULL);
                    INSERT INTO ChatConversation VALUES ('old','Старый чат','2026');
                    INSERT INTO ChatHistoryMessage(ConversationId,Role,Content,CreatedAt) VALUES ('old','user','Важный текст','2026');
                    """;
                await command.ExecuteNonQueryAsync();
            }
            var store = new SqliteChatHistoryStore(path);
            await store.InitializeAsync();
            await store.InitializeAsync();
            Assert.Equal("Важный текст", Assert.Single(await store.ReadAsync("old")).Content);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(path); }
    }

    [Fact]
    public void OldAttachmentMessagesHideTheirSnapshotWithoutLosingStoredContent()
    {
        var message = new ChatMessage("user", "Прочитай\n\n--- ВЛОЖЕННЫЕ ФАЙЛЫ (снимок содержимого) ---\nФайл: example.txt\nSECRET TEXT");
        Assert.Equal("Прочитай\n\n📎 Прикреплённые файлы", ChatAttachment.VisibleText(message));
        Assert.Contains("SECRET TEXT", message.Content);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public string? Payload { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Payload = await request.Content!.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"Ответ"}}]}""") };
        }
    }
}
