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
    private void MessageInput_PreviewCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        try
        {
            // TextBox normally refuses Paste when the clipboard contains only a bitmap/file list.
            if (!Clipboard.ContainsImage() && !Clipboard.ContainsFileDropList()) return;
            e.CanExecute = !_busy && !_shutdown;
            e.Handled = true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { e.CanExecute = false; e.Handled = true; }
    }

    private async void MessageInput_PreviewExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste) return;
        try
        {
            if (Clipboard.ContainsImage())
            {
                e.Handled = true;
                if (_busy || !_ready || _inputCapabilities is null) { SetStatus("Сначала дождитесь проверки модели."); return; }
                if (_inputCapabilities.Vision != true) { SetStatus("Эта модель не поддерживает изображения. Выберите vision-модель."); return; }
                if (_attachments.Count >= 4 || _attachments.Count(item => item.Image is not null) >= 2)
                { SetStatus("Достигнут лимит вложений: до четырёх файлов, до двух изображений."); return; }
                var image = Clipboard.GetImage();
                if (image is null) { SetStatus("Не удалось прочитать изображение из буфера обмена."); return; }
                _attachments.Add(ChatAttachment.FromClipboardImage(image, _inputCapabilities));
                UpdateAttachmentSummary();
                SetStatus("Изображение прикреплено. Добавьте вопрос и нажмите отправку.");
            }
            else if (Clipboard.ContainsFileDropList())
            {
                e.Handled = true;
                await AddAttachmentsAsync(Clipboard.GetFileDropList().Cast<string>().ToArray());
            }
            // Plain text uses the normal TextBox paste command, preserving the selection/caret.
        }
        catch (Exception exception) { e.Handled = true; if (!_shutdown) SetStatus($"Не удалось вставить: {exception.Message}"); }
    }

    private void UpdateAttachmentSummary()
    {
        AttachmentSummary.Text = string.Join(" · ", _attachments.Select(item => item.Name));
        AttachmentStrip.Visibility = _attachments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Attachment_Click(object sender, RoutedEventArgs e) => AttachmentPopup.IsOpen = !AttachmentPopup.IsOpen;
    private void ClearAttachments_Click(object sender, RoutedEventArgs e) { _attachments.Clear(); UpdateAttachmentSummary(); }

    private async void PickAttachment_Click(object sender, RoutedEventArgs e)
    {
        AttachmentPopup.IsOpen = false;
        var image = ReferenceEquals(sender, ImageAttachmentButton);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = image ? "Изображения|*.png;*.jpg;*.jpeg" : "Текстовые файлы|" + string.Join(";", ChatAttachment.TextExtensions.Select(ext => "*" + ext))
        };
        if (dialog.ShowDialog(this) == true) await AddAttachmentsAsync(dialog.FileNames);
    }

    private async Task AddAttachmentsAsync(string[] paths)
    {
        if (_busy || !_ready || _inputCapabilities is null) { SetStatus("Сначала дождитесь проверки модели."); return; }
        if (_attachments.Count + paths.Length > 4) { SetStatus("Можно приложить до четырёх файлов."); return; }
        _operation = ChatOperation.ReadingAttachments; UpdateButtons();
        try
        {
            var added = new List<ChatAttachment>();
            foreach (var path in paths) added.Add(await ChatAttachment.ReadAsync(path, _inputCapabilities, _lifetime.Token));
            if (_attachments.Concat(added).Sum(item => item.Text?.Length ?? 0) > ChatAttachment.MaxTextCharacters)
                throw new InvalidOperationException("Суммарный лимит вложений — 12 000 символов. Файлы не добавлены.");
            if (_attachments.Concat(added).Count(item => item.Image is not null) > 2)
                throw new InvalidOperationException("Можно приложить до двух изображений.");
            _attachments.AddRange(added); UpdateAttachmentSummary();
            SetStatus("Вложения готовы. Добавьте вопрос и нажмите отправку.");
        }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Не удалось прикрепить: {exception.Message}"); }
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
    }

    private void Attachment_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] paths && CanDropAttachments(paths)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private bool CanDropAttachments(string[] paths) => !_busy && _ready && _inputCapabilities is not null &&
        paths.Length > 0 && _attachments.Count + paths.Length <= 4 &&
        paths.All(path => File.Exists(path) && ChatAttachment.SupportsFormat(path, _inputCapabilities)) &&
        _attachments.Count(item => item.Image is not null) +
            paths.Count(path => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg") <= 2;

    private async void Attachment_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        e.Handled = true;
        if (!CanDropAttachments(paths))
        {
            e.Effects = DragDropEffects.None;
            SetStatus("Эти файлы сейчас недоступны: проверьте формат, возможности модели и число вложений.");
            return;
        }
        await AddAttachmentsAsync(paths);
    }

}
