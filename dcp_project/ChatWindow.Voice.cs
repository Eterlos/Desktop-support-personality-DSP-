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
    private void MicrophoneSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        RefreshMicrophones();
        MicrophoneSettingsPopup.IsOpen = !MicrophoneSettingsPopup.IsOpen;
    }

    private sealed record AudioInputDevice(int Id, string Name);

    private void RefreshMicrophones()
    {
        var selected = MicrophonePicker.SelectedValue is int id ? id : -1;
        var devices = new List<AudioInputDevice> { new(-1, "Микрофон Windows по умолчанию") };
        try
        {
            for (var i = 0; i < NAudio.Wave.WaveInEvent.DeviceCount; i++)
                devices.Add(new(i, NAudio.Wave.WaveInEvent.GetCapabilities(i).ProductName));
        }
        catch (Exception exception) { SetStatus($"Не удалось получить список микрофонов: {exception.Message}"); }
        MicrophonePicker.ItemsSource = devices;
        MicrophonePicker.SelectedValue = devices.Any(item => item.Id == selected) ? selected : -1;
    }

    private void MicrophonePicker_DropDownOpened(object sender, EventArgs e) => RefreshMicrophones();

    private async void Microphone_Click(object sender, RoutedEventArgs e)
    {
        if (_shutdown) return;
        if (_voiceRecording) { await StopVoiceRecordingAsync(); return; }
        if (_busy) return;
        _voiceTask = VoiceInputAsync();
        await _voiceTask;
    }

    private async Task StopVoiceRecordingAsync()
    {
        if (!_voiceRecording) return;
        _operation = ChatOperation.Transcribing;
        UpdateButtons();
        SetStatus("Распознавание русской речи…");
        try { await _voice.FinishRecordingAsync(); }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Ошибка микрофона: {exception.Message}"); }
    }

    private async Task VoiceInputAsync()
    {
        if (!_voice.IsInstalled && MessageBox.Show(this,
                "Для голосового ввода нужна локальная модель Whisper base (около 142 МиБ). " +
                "Скачать её сейчас? Интернет нужен только для установки. " +
                "После загрузки нажмите «Микрофон» ещё раз.",
                "Модель распознавания речи", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        MicrophoneSettingsPopup.IsOpen = false;
        _operation = _voice.IsInstalled ? ChatOperation.Recording : ChatOperation.InstallingVoice;
        _request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _elapsed.Restart();
        _timer.Start();
        UpdateButtons();
        try
        {
            if (!_voice.IsInstalled)
            {
                SetStatus("Загрузка модели распознавания речи…");
                await _voice.InstallAsync(new Progress<string>(text =>
                {
                    if (!_shutdown && _voiceActive) SetStatus(text);
                }), _request.Token);
                SetStatus("Модель речи готова. Нажмите «Микрофон», чтобы начать запись.");
                return;
            }
            var request = _request;
            var progress = new Progress<VoiceStage>(stage =>
            {
                if (_shutdown || request.IsCancellationRequested || !_voiceActive) return;
                _operation = stage == VoiceStage.Recording ? ChatOperation.Recording : ChatOperation.Transcribing;
                UpdateButtons();
                SetStatus(stage == VoiceStage.Recording
                    ? "Идёт запись (до 60 секунд). Нажмите кнопку записи повторно или «Стоп» для отмены."
                    : "Распознавание русской речи…");
            });
            var text = await _voice.CaptureAsync(MicrophonePicker.SelectedValue is int id ? id : -1, progress, request.Token);
            _request.Token.ThrowIfCancellationRequested();
            if (_shutdown) return;
            if (string.IsNullOrWhiteSpace(text)) SetStatus("Речь не распознана. Попробуйте говорить ближе к микрофону.");
            else
            {
                MessageInput.Text = string.IsNullOrWhiteSpace(MessageInput.Text) ? text : MessageInput.Text.TrimEnd() + " " + text;
                MessageInput.CaretIndex = MessageInput.Text.Length;
                SetStatus("Текст распознан. Проверьте его и нажмите «Отправить».");
            }
        }
        catch (OperationCanceledException) { if (!_shutdown) SetStatus("Голосовой ввод отменён. Текст не отправлен."); }
        catch (Exception exception)
        {
            if (!_shutdown) SetStatus($"Ошибка голосового ввода: {exception.Message}. Проверьте микрофон и доступ к нему в Windows.");
        }
        finally
        {
            _elapsed.Stop();
            _timer.Stop();
            UpdateElapsed();
            _request.Dispose();
            _request = null;
            _operation = ChatOperation.Idle;
            if (!_shutdown) { UpdateButtons(); MessageInput.Focus(); }
        }
    }

}
