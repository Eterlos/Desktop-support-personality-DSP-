using System.Windows;
using System.Windows.Controls;
using Dsp.Chatbot;
using dcp_project.Data.Components;

namespace dcp_project.Tests;

public sealed class UserProfileTests
{
    [Fact]
    public async Task ActiveOrderedPromptsAndFactsRefreshBetweenModelRequests()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var source = new UserContextStore(fixture.Database);
        var id = await source.SaveFactAsync(new UserFactMemory { Fact = "Любимый цвет зелёный", Category = "предпочтения" });
        await source.SaveFactAsync(new UserFactMemory { Fact = "НЕАКТИВНЫЙ ФАКТ", IsActive = false });
        await source.SavePromptAsync(new SystemPrompt { Title = "Поздний", Text = "ВТОРАЯ ИНСТРУКЦИЯ", SortOrder = 20 });
        var promptId = await source.SavePromptAsync(new SystemPrompt { Title = "Ранний", Text = "ПЕРВАЯ ИНСТРУКЦИЯ", Scale = "Chatbot", SortOrder = 10 });
        await source.SavePromptAsync(new SystemPrompt { Title = "Выключен", Text = "НЕАКТИВНЫЙ ПРОМПТ", IsActive = false });
        await fixture.Database.AddPromptAsync(new SystemPrompt { Title = "Плеер", Text = "ИНСТРУКЦИЯ ЧУЖОГО МОДУЛЯ", Scale = "Player" });
        var backend = new CaptureBackend();
        var session = new ChatSession(backend, new MemoryChatHistoryStore(), "profile", profileSource: source);
        await session.SelectModelAsync("local"); await session.ReplyAsync("Привет");
        var context = string.Join("\n", backend.Messages.Where(message => message.Role == "system").Select(message => message.Content));
        Assert.Contains("Любимый цвет зелёный", context);
        Assert.DoesNotContain("НЕАКТИВНЫЙ", context); Assert.DoesNotContain("ЧУЖОГО МОДУЛЯ", context);
        Assert.True(context.IndexOf("ПЕРВАЯ ИНСТРУКЦИЯ", StringComparison.Ordinal) < context.IndexOf("ВТОРАЯ ИНСТРУКЦИЯ", StringComparison.Ordinal));
        await source.SaveFactAsync(new UserFactMemory { Id = id, Fact = "Любимый цвет синий" });
        await session.ReplyAsync("Продолжим");
        context = string.Join("\n", backend.Messages.Where(message => message.Role == "system").Select(message => message.Content));
        Assert.Contains("Любимый цвет синий", context); Assert.DoesNotContain("Любимый цвет зелёный", context);
        await source.DeleteFactAsync(id); await source.DeletePromptAsync(promptId);
        var profile = await source.ReadAsync();
        Assert.Empty(profile.Facts); Assert.Single(profile.SystemPrompts);
    }

    [Fact]
    public void ExcessiveProfileFailsExplicitlyInsteadOfSendingTruncatedFacts()
    {
        var profile = new ChatProfile([], [new ChatFact(1, new string('я', ChatProfile.MaxCharacters), null, "User")]);
        Assert.Throws<ChatBackendException>(() => profile.BuildSystemContext());
    }

    [WpfFact]
    public async Task ProfileEditorSavesDisablesAndUpdatesActualDatabaseRecords()
    {
        using var fixture = new RefactorCommandTests.Fixture(); await fixture.Database.InitializeAsync();
        var source = new UserContextStore(fixture.Database);
        var window = new UserContextWindow(source);
        try
        {
            await window.ReloadAsync();
            ((TextBox)window.FindName("FactText")).Text = "Изучаю C#";
            ((Button)window.FindName("SaveFactButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitEnabledAsync(window);
            var fact = Assert.Single(await source.ReadFactsAsync()); Assert.Equal("Изучаю C#", fact.Fact);
            Assert.Equal(FactSource.User, fact.Source);
            ((CheckBox)window.FindName("FactActive")).IsChecked = false;
            ((Button)window.FindName("SaveFactButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitEnabledAsync(window); Assert.Empty((await source.ReadAsync()).Facts);
            ((TextBox)window.FindName("PromptTitle")).Text = "Стиль";
            ((TextBox)window.FindName("PromptText")).Text = "Отвечай кратко";
            ((Button)window.FindName("SavePromptButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitEnabledAsync(window);
            Assert.Equal("Отвечай кратко", Assert.Single((await source.ReadAsync()).SystemPrompts));
            Assert.Equal(fact.Id, ((UserFactMemory)((ListBox)window.FindName("FactList")).SelectedItem).Id);
            var root = CalendarUiTests.DetachRoot(window);
            CalendarUiTests.Arrange(root, new Size(860, 650));
            CalendarUiTests.SaveSnapshot(root, "user-facts");
            ((TabControl)window.FindName("ProfileTabs")).SelectedIndex = 1;
            CalendarUiTests.Arrange(root, new Size(860, 650));
            CalendarUiTests.SaveSnapshot(root, "system-prompts");
        }
        finally { window.Close(); }
    }

    private static async Task WaitEnabledAsync(Window window)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!window.IsEnabled) await Task.Delay(10, timeout.Token);
    }
    private sealed class CaptureBackend : IChatBackend
    {
        public IReadOnlyList<ChatMessage> Messages { get; private set; } = [];
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["local"]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken ct = default)
        { Messages = messages.ToArray(); return Task.FromResult("Ответ"); }
    }
}
