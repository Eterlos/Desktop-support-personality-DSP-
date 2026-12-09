using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Dsp.Chatbot;
using dcp_project.Data;
using dcp_project.Speech;

namespace dcp_project;

public partial class ChatWindow
{
    private async void AutoTitle_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _busy || _shutdown || _chat.Model is not string model) return;
        _sending = AutoTitleAsync(model);
        await _sending;
    }

    private async Task AutoTitleAsync(string model)
    {
        _operation = ChatOperation.Naming;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _elapsed.Restart(); _timer.Start(); UpdateButtons();
        var renamed = 0;
        var failed = 0;
        var cancelled = false;
        try
        {
            var chats = await _chat.ListAsync(_request.Token);
            for (var index = 0; index < chats.Count; index++)
            {
                _request.Token.ThrowIfCancellationRequested();
                SetStatus($"Названия бесед: {index + 1} из {chats.Count}…");
                try
                {
                    var history = await _chat.ReadAsync(chats[index].Id, _request.Token);
                    var title = await _chat.GenerateTitleAsync(model, history, _request.Token);
                    _request.Token.ThrowIfCancellationRequested();
                    if (title is null) continue;
                    await _chat.RenameAsync(chats[index].Id, title, _request.Token);
                    renamed++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception)
                {
                    failed++;
                    _chat.Log("title_generation_failed", new { conversationId = chats[index].Id, error = exception.Message });
                }
            }
        }
        catch (OperationCanceledException) { cancelled = true; }
        catch (Exception exception) { failed++; if (!_shutdown) SetStatus($"Ошибка автонаименования: {exception.Message}"); }
        finally
        {
            _elapsed.Stop(); _timer.Stop(); UpdateElapsed();
            _request.Dispose(); _request = null;
            if (!_shutdown)
            {
                try { await RefreshConversationsAsync(); }
                catch (Exception exception) { failed++; _chat.Log("title_refresh_failed", new { error = exception.Message }); }
                SetStatus($"{(cancelled ? "Автонаименование остановлено." : "Автонаименование завершено.")} Названо: {renamed}. Ошибок: {failed}.");
            }
            _operation = ChatOperation.Idle;
            if (!_shutdown) UpdateButtons();
        }
    }

}
