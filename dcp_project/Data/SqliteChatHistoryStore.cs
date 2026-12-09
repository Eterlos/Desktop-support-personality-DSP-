using System.IO;
using Dsp.Chatbot;
using Microsoft.Data.Sqlite;

namespace dcp_project.Data;

public sealed record SavedConversation(string Id, string Title);

/// <summary>Stores original messages only. Reading history never invokes command handlers.</summary>
public sealed class SqliteChatHistoryStore : IConversationStore
{
    private readonly string connectionString;

    public SqliteChatHistoryStore(string? path = null)
    {
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DesktopSupportPersonality", "desktop_support.db");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(connectionString);
        try { await connection.OpenAsync(ct); return connection; }
        catch { await connection.DisposeAsync(); throw; }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS ChatConversation (
                Id TEXT PRIMARY KEY, Title TEXT NOT NULL, UpdatedAt TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS ChatHistoryMessage (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ConversationId TEXT NOT NULL REFERENCES ChatConversation(Id) ON DELETE CASCADE,
                Role TEXT NOT NULL, Content TEXT NOT NULL, CreatedAt TEXT NOT NULL, ImagesJson TEXT, DisplayText TEXT);
            CREATE INDEX IF NOT EXISTS IX_ChatHistoryMessage_Conversation
                ON ChatHistoryMessage(ConversationId, Id);
            CREATE TABLE IF NOT EXISTS ChatPreference (Name TEXT PRIMARY KEY, Value TEXT NOT NULL);
            """;
        await command.ExecuteNonQueryAsync(ct);
        foreach (var column in new[] { "ImagesJson", "DisplayText" })
        {
            command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('ChatHistoryMessage') WHERE name='{column}'";
            if (Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 0)
            {
                command.CommandText = $"ALTER TABLE ChatHistoryMessage ADD COLUMN {column} TEXT";
                await command.ExecuteNonQueryAsync(ct);
            }
        }
    }

    public async Task<string?> GetActiveAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM ChatPreference WHERE Name='active'";
        return await command.ExecuteScalarAsync(ct) as string;
    }

    public async Task SetActiveAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO ChatPreference VALUES ('active',@id) ON CONFLICT(Name) DO UPDATE SET Value=@id";
        command.Parameters.AddWithValue("@id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<SavedConversation>> ListAsync(CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Title FROM ChatConversation ORDER BY UpdatedAt DESC, rowid DESC";
        using var reader = await command.ExecuteReaderAsync(ct);
        var result = new List<SavedConversation>();
        while (await reader.ReadAsync(ct)) result.Add(new(reader.GetString(0), reader.GetString(1)));
        return result;
    }

    public async Task<SavedConversation> CreateAsync(CancellationToken ct = default)
    {
        var item = new SavedConversation(Guid.NewGuid().ToString(), "Новый чат");
        await using var connection = await OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO ChatConversation VALUES (@id, @title, @now)";
        command.Parameters.AddWithValue("@id", item.Id);
        command.Parameters.AddWithValue("@title", item.Title);
        command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(ct);
        return item;
    }

    public async Task RenameAsync(string id, string title, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (title.Trim().Length > 120) throw new ArgumentException("Название должно быть не длиннее 120 символов.");
        await using var connection = await OpenAsync(ct);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE ChatConversation SET Title=@title WHERE Id=@id";
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@title", title.Trim());
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<ChatMessage>> ReadAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Role, Content, ImagesJson, DisplayText FROM ChatHistoryMessage WHERE ConversationId=@id ORDER BY Id";
        command.Parameters.AddWithValue("@id", conversationId);
        using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ChatMessage>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(new(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : System.Text.Json.JsonSerializer.Deserialize<string[]>(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetString(3)));
        return result;
    }

    public async Task AppendTurnAsync(string conversationId, ChatMessage user, ChatMessage assistant,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE ChatConversation SET UpdatedAt=@now,
                Title=CASE WHEN Title='Новый чат' AND @user<>@greeting
                    AND NOT EXISTS (SELECT 1 FROM ChatHistoryMessage WHERE ConversationId=@id AND Role='user' AND Content<>@greeting)
                    THEN @title ELSE Title END WHERE Id=@id;
            INSERT INTO ChatHistoryMessage(ConversationId, Role, Content, CreatedAt, ImagesJson, DisplayText) VALUES (@id,'user',@user,@now,@images,@display);
            INSERT INTO ChatHistoryMessage(ConversationId, Role, Content, CreatedAt) VALUES (@id,'assistant',@assistant,@now);
            """;
        command.Parameters.AddWithValue("@id", conversationId);
        command.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("@greeting", ChatSession.GreetingRequest);
        command.Parameters.AddWithValue("@user", user.Content);
        command.Parameters.AddWithValue("@assistant", assistant.Content);
        command.Parameters.AddWithValue("@display", (object?)user.DisplayText ?? DBNull.Value);
        command.Parameters.AddWithValue("@images", user.Images is { Count: > 0 } ? System.Text.Json.JsonSerializer.Serialize(user.Images) : DBNull.Value);
        command.Parameters.AddWithValue("@title", user.Content[..Math.Min(60, user.Content.Length)]);
        await command.ExecuteNonQueryAsync(cancellationToken);
        transaction.Commit();
    }

    public async Task ClearAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ChatConversation WHERE Id=@id";
        command.Parameters.AddWithValue("@id", conversationId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
