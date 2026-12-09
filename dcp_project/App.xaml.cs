using System.Windows;
using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Speech;

namespace dcp_project;

/// <summary>Composition root. No window is shown until shared data initialization succeeds.</summary>
public partial class App : Application
{
    private DataBoxProvider? _dataBox;
    private ChatController? _chat;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var database = new DatabaseService();
            _dataBox = await DataBoxProvider.CreateAsync(database);
            var dispatcher = new ApiMethodDispatcher();
            ApiMethodRegistration.RegisterAll(dispatcher, database);
            _chat = new ChatController(new LocalChatBackend(LocalOllama.BaseUrl, jsonResponses: true),
                new SqliteChatHistoryStore(), dispatcher, new ChatJournal(Guid.NewGuid().ToString()));
            var chatWindow = new ChatWindow(_chat, new VoiceInputService(new SpeechRecognitionService()));
            var window = new MainWindow(database, chatWindow);
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
        }
        catch (Exception error)
        {
            MessageBox.Show($"Не удалось запустить DSP. Данные не удалены.\n{error.Message}",
                "Ошибка запуска", MessageBoxButton.OK, MessageBoxImage.Error);
            _chat?.Dispose();
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _dataBox?.Dispose();
        // ChatWindow owns asynchronous request cleanup; startup failures still dispose the controller.
        if (MainWindow is null) _chat?.Dispose();
        base.OnExit(e);
    }
}
