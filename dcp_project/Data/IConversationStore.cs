using Dsp.Chatbot;

namespace dcp_project.Data;

public interface IConversationStore : IChatHistoryStore
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<IReadOnlyList<SavedConversation>> ListAsync(CancellationToken ct = default);
    Task<SavedConversation> CreateAsync(CancellationToken ct = default);
    Task RenameAsync(string id, string title, CancellationToken ct = default);
    Task<string?> GetActiveAsync(CancellationToken ct = default);
    Task SetActiveAsync(string id, CancellationToken ct = default);
}
