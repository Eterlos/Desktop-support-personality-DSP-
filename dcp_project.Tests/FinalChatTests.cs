using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dsp.Chatbot;

namespace dcp_project.Tests;

public sealed class FinalChatTests
{
    [Fact]
    public async Task ScheduleUpgradePreservesChatAndCreatesBackupOnlyOnce()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dsp-upgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "test.db");
        var database = new dcp_project.Data.DatabaseService(path);
        await database.InitializeAsync();
        var store = new dcp_project.Data.SqliteChatHistoryStore(path);
        await store.InitializeAsync();
        var chat = await store.CreateAsync();
        await store.AppendTurnAsync(chat.Id, new("user", "Сохранить"), new("assistant", "Ответ"));
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            await connection.OpenAsync();
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE ScheduleEvent RENAME COLUMN EndsAtUTC TO EndAtUTC";
            await command.ExecuteNonQueryAsync();
        }
        await database.InitializeAsync();
        await database.GetScheduleAsync(true);
        await database.GetStartupDataAsync();
        Assert.Equal(2, (await store.ReadAsync(chat.Id)).Count);
        Assert.Single(Directory.GetFiles(folder, "*.pre-endsatutc-*.db"));
        await database.InitializeAsync();
        Assert.Single(Directory.GetFiles(folder, "*.pre-endsatutc-*.db"));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        Directory.Delete(folder);
    }

    [Theory]
    [InlineData("note.TXT", true, false, true)]
    [InlineData("image.PNG", true, false, false)]
    [InlineData("image.jpg", true, true, true)]
    [InlineData("data.json", false, false, false)]
    [InlineData("book.pdf", true, true, false)]
    [InlineData("program.exe", true, true, false)]
    [InlineData("file.docx", true, true, false)]
    public void PasteAndDropFormatsFollowCapabilities(string file, bool text, bool vision, bool supported) =>
        Assert.Equal(supported, ChatAttachment.SupportsFormat(file, new(text, vision)));

    [StaFact]
    public void ClipboardBitmapIsEncodedWithoutWritingAFileAndUnsupportedModelRejectsIt()
    {
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
        Assert.Throws<InvalidOperationException>(() => ChatAttachment.FromClipboardImage(bitmap, new(true, false)));
        var attachment = ChatAttachment.FromClipboardImage(bitmap, new(true, true));
        Assert.Null(attachment.Text);
        Assert.EndsWith(".png", attachment.Name);
        Assert.StartsWith("data:image/png;base64,", attachment.Image);
        using var stream = new MemoryStream(Convert.FromBase64String(attachment.Image!.Split(',')[1]));
        var decoded = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Assert.Equal(2, decoded.Frames[0].PixelWidth);
    }

    [Fact]
    public async Task CorruptImagesBinaryTextAndBadEncodingAreRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), $"dsp-input-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var image = Path.Combine(root, "broken.png");
        var binary = Path.Combine(root, "binary.txt");
        var badEncoding = Path.Combine(root, "encoding.txt");
        try
        {
            await File.WriteAllTextAsync(image, "not an image");
            await File.WriteAllBytesAsync(binary, [0, 0, 1, 0]);
            await File.WriteAllBytesAsync(badEncoding, [0xff, 0x80, 0x80]);
            foreach (var file in new[] { image, binary, badEncoding })
                await Assert.ThrowsAsync<InvalidOperationException>(() => ChatAttachment.ReadAsync(file, new(true, true), default));
        }
        finally
        {
            foreach (var file in new[] { image, binary, badEncoding }) File.Delete(file);
            Directory.Delete(root);
        }
    }

    [Fact]
    public async Task AutoTitleUsesSeparateBoundedContextAndNeverChangesHistory()
    {
        var backend = new FakeBackend("""{"title":"  Планы   на неделю  "}""");
        ChatMessage[] history = [new("user", "Создай задачу"), new("assistant", "Готово"),
            new("user", new string('x', 50000), DisplayText: "Файл с планами")];
        var generator = new ChatTitleGenerator(backend);
        Assert.Equal("Планы на неделю", await generator.GenerateAsync("model", history, default));
        Assert.Equal(2, backend.Input!.Count);
        Assert.True(backend.Input[1].Content.Length < 6000);
        Assert.Contains("Файл с планами", backend.Input[1].Content);
        Assert.Equal(50000, history[2].Content.Length);
        Assert.Null(await generator.GenerateAsync("model", [new("user", ChatSession.GreetingRequest), new("assistant", "Здравствуйте")], default));
        Assert.Equal(1, backend.Calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"title\":\"   \"}")]
    [InlineData("{\"command\":{\"name\":\"task.delete\"}}")]
    public async Task InvalidAutoTitlesAreNotAccepted(string reply)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ChatTitleGenerator(new FakeBackend(reply))
            .GenerateAsync("model", [new("user", "Обсудим планы")], default));
    }

    [Fact]
    public async Task CancellingAutoTitleDiscardsReturnedTitle()
    {
        using var cancellation = new CancellationTokenSource();
        var backend = new FakeBackend("""{"title":"Не сохранять"}""", () => cancellation.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ChatTitleGenerator(backend)
            .GenerateAsync("model", [new("user", "Планы")], cancellation.Token));
    }

    [Fact]
    public async Task HistoricalImagesAreNotSentToTextOnlyModelsButRemainStored()
    {
        var store = new MemoryChatHistoryStore();
        await store.AppendTurnAsync("chat", new("user", "Картинка", ["data:image/png;base64,abc"]), new("assistant", "Описание"));
        var backend = new FakeBackend("Продолжим");
        var session = new ChatSession(backend, store, "chat");
        await session.SelectModelAsync("text-model");
        await session.ReplyAsync("Что дальше?", allowHistoricalImages: false);
        Assert.All(backend.Input!, message => Assert.Null(message.Images));
        Assert.Single((await store.ReadAsync("chat"))[0].Images!);
    }

    private sealed class FakeBackend(string reply, Action? onReply = null) : IChatBackend
    {
        public IReadOnlyList<ChatMessage>? Input { get; private set; }
        public int Calls { get; private set; }
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["model"]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            Calls++; Input = messages.ToArray(); onReply?.Invoke(); return Task.FromResult(reply);
        }
    }
}
