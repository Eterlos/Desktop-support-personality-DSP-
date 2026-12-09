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
    private void Conversation_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (_busy) return;
        var item = ItemsControl.ContainerFromElement(ConversationPicker, e.OriginalSource as DependencyObject) as ListBoxItem;
        if (item is not null) item.IsSelected = true;
        else e.Handled = true;
    }

    private void Conversation_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_busy || ConversationPicker.SelectedItem is null) e.Handled = true;
    }

    private string? PromptChatTitle(string current)
    {
        var input = new TextBox
        {
            Text = current,
            MaxLength = 120,
            Padding = new Thickness(8),
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(25, 26, 31)),
            Foreground = System.Windows.Media.Brushes.White,
            CaretBrush = System.Windows.Media.Brushes.White
        };
        var dialog = new Window
        {
            Title = "Переименовать беседу",
            Owner = this,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background,
            Foreground = Foreground,
            Resources = Resources,
            ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Название беседы", Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(input);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Сохранить", IsDefault = true };
        save.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; };
        buttons.Children.Add(cancel); buttons.Children.Add(save); panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        return dialog.ShowDialog() == true ? input.Text : null;
    }

    private async void RenameChat_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _shutdown || _chat.ConversationId is null) return;
        var title = PromptChatTitle((ConversationPicker.SelectedItem as SavedConversation)?.Title ?? "");
        if (title is null) return;
        title = title.Trim();
        if (title.Length == 0) { SetStatus("Введите название беседы."); return; }
        _operation = ChatOperation.UpdatingConversations;
        UpdateButtons();
        try
        {
            await _chat.RenameAsync(_chat.ConversationId, title, _lifetime.Token);
            await RefreshConversationsAsync();
            SetStatus("Название беседы сохранено.");
        }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Не удалось переименовать чат: {exception.Message}"); }
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _operation = ChatOperation.UpdatingConversations;
        UpdateButtons();
        _sending = ClearHistoryAsync();
        await _sending;
    }

    private async Task RefreshConversationsAsync()
    {
        _updatingConversations = true;
        try
        {
            ConversationPicker.ItemsSource = await _chat.ListAsync(_lifetime.Token);
            ConversationPicker.SelectedValue = _chat.ConversationId;
        }
        finally { _updatingConversations = false; }
    }

    private async Task RestoreConversationsAsync()
    {
        await _chat.InitializeAsync(_lifetime.Token);
        await RenderHistoryAsync();
        await RefreshConversationsAsync();
    }

    private async Task RenderHistoryAsync()
    {
        _attachments.Clear(); UpdateAttachmentSummary();
        var messages = await _chat.ReadCurrentAsync(_lifetime.Token);
        Transcript.Document.Blocks.Clear();
        foreach (var message in messages)
        {
            if (message.Content == ChatSession.GreetingRequest && message.Role == "user") continue;
            AppendMessage(message.Role == "assistant" ? "DSP" : Environment.MachineName,
                message.Role == "user" ? ChatAttachment.VisibleText(message) : message.Content, message.Role == "assistant");
        }
        _greetingAttempted = messages.Count > 0;
    }

    private async void ConversationPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingConversations || _busy || _shutdown ||
            ConversationPicker.SelectedItem is not SavedConversation chat || chat.Id == _chat.ConversationId) return;
        _operation = ChatOperation.UpdatingConversations;
        UpdateButtons();
        try
        {
            await _chat.OpenAsync(chat.Id, _lifetime.Token);
            await RenderHistoryAsync();
        }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Не удалось открыть чат: {exception.Message}"); }
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
    }

    private async Task ClearHistoryAsync()
    {
        try
        {
            await _chat.CreateAsync(_lifetime.Token);
            await RenderHistoryAsync();
            await RefreshConversationsAsync();
        }
        catch (OperationCanceledException) when (_shutdown) { }
        catch (Exception exception) { if (!_shutdown) SetStatus(exception.Message); }
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
    }

    private async void DeleteChat_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _shutdown || _chat.ConversationId is null) return;
        if (MessageBox.Show(this, "Удалить выбранную беседу без возможности восстановления?",
            "Удаление чата", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        _operation = ChatOperation.UpdatingConversations;
        UpdateButtons();
        try
        {
            await _chat.DeleteCurrentAsync(_lifetime.Token);
            await RenderHistoryAsync();
            await RefreshConversationsAsync();
        }
        catch (Exception exception) { if (!_shutdown) SetStatus($"Не удалось удалить чат: {exception.Message}"); }
        finally { _operation = ChatOperation.Idle; if (!_shutdown) UpdateButtons(); }
    }

}
