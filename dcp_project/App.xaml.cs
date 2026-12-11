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
    private ReminderService? _reminders;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var database = new DatabaseService();
            _dataBox = await DataBoxProvider.CreateAsync(database);
            var dispatcher = new ApiMethodDispatcher();
            ApiMethodRegistration.RegisterAll(dispatcher, database);
            var userContext = new UserContextStore(database);
            _chat = new ChatController(new LocalChatBackend(LocalOllama.BaseUrl, jsonResponses: true),
                new SqliteChatHistoryStore(), dispatcher, new ChatJournal(Guid.NewGuid().ToString()), profileSource: userContext);
            var chatWindow = new ChatWindow(_chat, new VoiceInputService(new SpeechRecognitionService()), userContext);
            _reminders = new ReminderService(database);
            var window = new MainWindow(database, chatWindow, _reminders);
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
            _reminders.Due += notices => _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_reminders.IsStopping && window.IsLoaded)
                    new ReminderWindow(notices) { Owner = window }.Show();
            });
            _reminders.Start();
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
        _reminders?.Dispose();
        // ChatWindow owns asynchronous request cleanup; startup failures still dispose the controller.
        if (MainWindow is null) _chat?.Dispose();
        base.OnExit(e);
    }
}
