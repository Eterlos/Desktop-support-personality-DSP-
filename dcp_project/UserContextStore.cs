using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Data.Components;

namespace dcp_project;

/// <summary>Adapter over the existing DB contracts; fresh active context is read for every request.</summary>
public sealed class UserContextStore(DatabaseService database) : IChatProfileSource
{
    public async Task<ChatProfile> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prompts = await database.GetPromptsAsync(onlyActive: true);
        cancellationToken.ThrowIfCancellationRequested();
        var facts = await database.GetMemoryAsync(onlyActive: true);
        cancellationToken.ThrowIfCancellationRequested();
        return new ChatProfile(prompts.Where(p => p.Scale.Equals("Global", StringComparison.OrdinalIgnoreCase) ||
                p.Scale.Equals("Chatbot", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.Id).Select(p => p.Text).ToArray(),
            facts.Select(f => new ChatFact(f.Id, f.Fact, f.Category, f.Source.ToString())).ToArray());
    }

    public Task<IReadOnlyList<UserFactMemory>> ReadFactsAsync() => database.GetMemoryAsync();
    public Task<IReadOnlyList<SystemPrompt>> ReadPromptsAsync() => database.GetPromptsAsync();
    public async Task<int> SaveFactAsync(UserFactMemory fact)
    {
        if (string.IsNullOrWhiteSpace(fact.Fact)) throw new ArgumentException("Введите текст факта.");
        if (fact.Id == 0) return await database.AddMemoryAsync(fact);
        else if (!await database.UpdateMemoryAsync(fact)) throw new InvalidOperationException("Факт уже удалён. Обновите список.");
        return fact.Id;
    }
    public async Task<int> SavePromptAsync(SystemPrompt prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt.Title) || string.IsNullOrWhiteSpace(prompt.Text))
            throw new ArgumentException("Введите название и текст промпта.");
        if (prompt.Id == 0) return await database.AddPromptAsync(prompt);
        else if (!await database.UpdatePromptAsync(prompt)) throw new InvalidOperationException("Промпт уже удалён. Обновите список.");
        return prompt.Id;
    }
    public Task<bool> DeleteFactAsync(int id) => database.DeleteMemoryAsync(id);
    public Task<bool> DeletePromptAsync(int id) => database.DeletePromptAsync(id);
}
