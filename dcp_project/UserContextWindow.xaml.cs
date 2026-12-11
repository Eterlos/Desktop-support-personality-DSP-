using System.Windows;
using System.Windows.Controls;
using dcp_project.Data.Components;

namespace dcp_project;

public partial class UserContextWindow : Window
{
    private readonly UserContextStore _store;
    private bool _busy;
    public UserContextWindow(UserContextStore store)
    {
        _store = store;
        InitializeComponent();
        Loaded += async (_, _) => await RunAsync(() => ReloadAsync());
    }

    internal async Task ReloadAsync(int? factId = null, int? promptId = null)
    {
        factId ??= (FactList.SelectedItem as UserFactMemory)?.Id;
        promptId ??= (PromptList.SelectedItem as SystemPrompt)?.Id;
        FactList.ItemsSource = await _store.ReadFactsAsync();
        PromptList.ItemsSource = (await _store.ReadPromptsAsync()).Where(prompt =>
            prompt.Scale.Equals("Global", StringComparison.OrdinalIgnoreCase) ||
            prompt.Scale.Equals("Chatbot", StringComparison.OrdinalIgnoreCase)).ToArray();
        FactList.SelectedItem = FactList.Items.Cast<UserFactMemory>().FirstOrDefault(fact => fact.Id == factId);
        PromptList.SelectedItem = PromptList.Items.Cast<SystemPrompt>().FirstOrDefault(prompt => prompt.Id == promptId);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true; IsEnabled = false;
        try { await action(); }
        catch (Exception error) { StatusText.Text = error.Message; }
        finally { _busy = false; IsEnabled = true; }
    }

    private void NewFact_Click(object sender, RoutedEventArgs e)
    { FactList.SelectedItem = null; FactText.Clear(); FactCategory.Clear(); FactActive.IsChecked = true; }
    private void FactList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FactList.SelectedItem is not UserFactMemory fact) return;
        FactText.Text = fact.Fact; FactCategory.Text = fact.Category ?? ""; FactActive.IsChecked = fact.IsActive;
    }
    private async void SaveFact_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var old = FactList.SelectedItem as UserFactMemory;
        var id = await _store.SaveFactAsync(new UserFactMemory
        {
            Id = old?.Id ?? 0, CreatedAtUTC = old?.CreatedAtUTC ?? default,
            Fact = FactText.Text.Trim(), Category = string.IsNullOrWhiteSpace(FactCategory.Text) ? null : FactCategory.Text.Trim(),
            IsActive = FactActive.IsChecked == true, Source = FactSource.User
        });
        await ReloadAsync(factId: id); StatusText.Text = "Факт сохранён. Будет учтён со следующего запроса.";
    });
    private async void DeleteFact_Click(object sender, RoutedEventArgs e)
    {
        if (FactList.SelectedItem is not UserFactMemory fact || MessageBox.Show(this, "Удалить выбранный факт?",
                "Память DSP", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunAsync(async () =>
        { await _store.DeleteFactAsync(fact.Id); await ReloadAsync(); NewFact_Click(this, new()); StatusText.Text = "Факт удалён."; });
    }

    private void NewPrompt_Click(object sender, RoutedEventArgs e)
    { PromptList.SelectedItem = null; PromptTitle.Clear(); PromptText.Clear(); PromptScope.SelectedIndex = 0; PromptOrder.Text = "0"; PromptActive.IsChecked = true; }
    private void PromptList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PromptList.SelectedItem is not SystemPrompt prompt) return;
        PromptTitle.Text = prompt.Title; PromptText.Text = prompt.Text; PromptOrder.Text = prompt.SortOrder.ToString();
        PromptActive.IsChecked = prompt.IsActive;
        PromptScope.SelectedItem = PromptScope.Items.Cast<ComboBoxItem>().FirstOrDefault(item =>
            string.Equals(item.Tag?.ToString(), prompt.Scale, StringComparison.OrdinalIgnoreCase));
    }
    private async void SavePrompt_Click(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (!int.TryParse(PromptOrder.Text, out var order)) throw new ArgumentException("Порядок должен быть целым числом.");
        var old = PromptList.SelectedItem as SystemPrompt;
        var id = await _store.SavePromptAsync(new SystemPrompt
        {
            Id = old?.Id ?? 0, CreatedAtUTC = old?.CreatedAtUTC ?? default,
            Title = PromptTitle.Text.Trim(), Text = PromptText.Text.Trim(), SortOrder = order,
            Scale = ((ComboBoxItem)PromptScope.SelectedItem).Tag.ToString()!, IsActive = PromptActive.IsChecked == true
        });
        await ReloadAsync(promptId: id); StatusText.Text = "Промпт сохранён. Будет учтён со следующего запроса.";
    });
    private async void DeletePrompt_Click(object sender, RoutedEventArgs e)
    {
        if (PromptList.SelectedItem is not SystemPrompt prompt || MessageBox.Show(this, "Удалить выбранный промпт?",
                "Промпты DSP", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunAsync(async () =>
        { await _store.DeletePromptAsync(prompt.Id); await ReloadAsync(); NewPrompt_Click(this, new()); StatusText.Text = "Промпт удалён."; });
    }
}
