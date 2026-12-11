using System.Windows.Controls;
using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Speech;

namespace dcp_project.Tests;

public sealed class WindowLifecycleTests
{
    [StaFact]
    public async Task FaultySpeechCleanupDoesNotPreventBackendCleanupOrWindowShutdown()
    {
        using var fixture = new RefactorCommandTests.Fixture();
        var backend = new DisposableBackend(); var speech = new DisposableSpeech { FailOnDispose = true };
        var controller = new ChatController(backend, new SqliteChatHistoryStore(fixture.Path),
            new ApiMethodDispatcher(), new ChatJournal("test", fixture.Folder));
        var window = new ChatWindow(controller, new VoiceInputService(speech));
        await window.ShutdownAsync();
        Assert.Equal(1, backend.Disposals); Assert.Equal(1, speech.Disposals);
        Assert.Contains("shutdown_error", System.IO.File.ReadAllText(System.IO.Path.Combine(fixture.Folder, "dsp-work.txt")));
    }

    [WpfFact]
    public async Task MainWindowClosesAfterCleanupWithoutReenteringClosingEvent()
    {
        using var fixture = new RefactorCommandTests.Fixture();
        await fixture.Database.InitializeAsync();
        var backend = new DisposableBackend(); var speech = new DisposableSpeech();
        var controller = new ChatController(backend, new SqliteChatHistoryStore(fixture.Path),
            new ApiMethodDispatcher(), new ChatJournal("test", fixture.Folder));
        var chat = new ChatWindow(controller, new VoiceInputService(speech));
        await using var reminders = new ReminderService(fixture.Database);
        reminders.Start();
        var main = new MainWindow(fixture.Database, chat, reminders);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        main.Closed += (_, _) => closed.TrySetResult();
        main.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, backend.Disposals); Assert.Equal(1, speech.Disposals);
        Assert.True(reminders.IsStopping);
    }

    [StaFact]
    public async Task ChatWindowLoadsItsRealXamlAndShutdownDisposesInjectedServicesOnce()
    {
        using var fixture = new RefactorCommandTests.Fixture();
        var backend = new DisposableBackend(); var speech = new DisposableSpeech();
        var controller = new ChatController(backend, new SqliteChatHistoryStore(fixture.Path),
            new ApiMethodDispatcher(), new ChatJournal("test", fixture.Folder));
        var window = new ChatWindow(controller, new VoiceInputService(speech));
        Assert.IsType<TextBox>(window.FindName("MessageInput"));
        Assert.IsType<ComboBox>(window.FindName("ModelPicker"));
        Assert.IsType<ListBox>(window.FindName("ConversationPicker"));
        Assert.IsType<Button>(window.FindName("MicrophoneButton"));
        await window.ShutdownAsync(); await window.ShutdownAsync();
        Assert.Equal(1, backend.Disposals); Assert.Equal(1, speech.Disposals);
    }

    private sealed class DisposableBackend : IChatBackend, IDisposable
    {
        public int Disposals { get; private set; }
        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<string> ReplyAsync(string model, IReadOnlyList<ChatMessage> messages, CancellationToken ct = default) => Task.FromResult("Ответ");
        public void Dispose() => Disposals++;
    }
    private sealed class DisposableSpeech : ISpeechRecognitionService
    {
        public bool FailOnDispose { get; init; }
        public int Disposals { get; private set; }
        public bool IsInstalled => true;
        public Task InstallAsync(IProgress<string> progress, CancellationToken ct) => Task.CompletedTask;
        public Task<string> RecognizeAsync(string path, CancellationToken ct) => Task.FromResult("");
        public ValueTask DisposeAsync()
        {
            Disposals++;
            if (FailOnDispose) throw new Exception("synthetic speech cleanup failure");
            return ValueTask.CompletedTask;
        }
    }
}
