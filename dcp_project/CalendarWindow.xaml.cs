using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using dcp_project.Data;
using dcp_project.Data.Components;

namespace dcp_project;

public partial class CalendarWindow : Window
{
    private readonly DatabaseService _database;
    private readonly List<CalendarTask> _monthTasks = new();
    private readonly List<CalendarTask> _monthUntimedTasks = new();
    private DateTime _displayedMonth = DateTime.Today;
    private DateTime _selectedDate = DateTime.Today;
    private bool _isDeleting;

    public CalendarWindow(DatabaseService database)
    {
        InitializeComponent();
        _database = database;
        var today = DateTime.Today;
        FromDatePicker.SelectedDate = today.AddDays(-2);
        ToDatePicker.SelectedDate = today.AddDays(2);
        ManualDeadlinePicker.SelectedDate = today;
        CalendarDays.ItemsSource = new List<CalendarDay>();
        SelectedDateEmpty.Visibility = Visibility.Visible;
        Loaded += async (_, _) => await RefreshCurrentRangeAsync();
    }

    private async void LoadTasks_Click(object sender, RoutedEventArgs e) => await LoadTasksAsync();

    private async void DeleteTask_Click(object sender, RoutedEventArgs e)
    {
        if (_isDeleting || sender is not Button { Tag: CalendarTask task }) return;

        var answer = MessageBox.Show(this,
            $"Удалить задачу «{task.Title}» (ID {task.Id}) из базы?",
            "Удаление задачи", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        _isDeleting = true;
        try
        {
            var deleted = await _database.DeleteTaskAsync(task.Id);
            await RefreshCurrentRangeAsync();
            StatusText.Text = deleted
                ? $"Задача «{task.Title}» удалена. Календарь обновлён."
                : $"Задача «{task.Title}» уже отсутствует в базе.";
        }
        catch (Exception exception)
        {
            SetLoadError($"Не удалось удалить задачу: {exception.Message}");
        }
        finally
        {
            _isDeleting = false;
        }
    }

    private async void DeleteAllTasks_Click(object sender, RoutedEventArgs e)
    {
        if (_isDeleting) return;

        _isDeleting = true;
        try
        {
            var tasks = await _database.GetTasksAsync();
            if (tasks.Count == 0)
            {
                StatusText.Text = "В базе нет задач для удаления.";
                return;
            }

            var answer = MessageBox.Show(this,
                $"Удалить все {tasks.Count} задач из базы?\n\n" +
                "Будут удалены задачи с любым статусом и дедлайном, а не только показанные в выбранном диапазоне.",
                "Удаление всех задач", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            var deletedCount = 0;
            foreach (var task in tasks)
            {
                if (await _database.DeleteTaskAsync(task.Id))
                    deletedCount++;
            }

            await RefreshCurrentRangeAsync();
            StatusText.Text = $"Удалено задач: {deletedCount} из {tasks.Count}. Календарь обновлён.";
        }
        catch (Exception exception)
        {
            SetLoadError($"Не удалось удалить задачи: {exception.Message}");
        }
        finally
        {
            _isDeleting = false;
        }
    }

    internal void SetRangeFromApiRequest(JsonElement arguments)
    {
        var today = DateTime.Today;
        FromDatePicker.SelectedDate = ReadLocalDate(arguments, "from") ?? today.AddDays(-2);
        ToDatePicker.SelectedDate = ReadLocalDate(arguments, "to") ?? today.AddDays(2);
    }

    internal void ApplyApiTaskResult(object? result)
    {
        if (result is null) return;
        ApplyTaskListResult(JsonSerializer.SerializeToElement(result));
        CalendarTabs.SelectedIndex = 0;
    }

    internal async Task RefreshCurrentRangeAsync()
    {
        await LoadTasksAsync();
        await RefreshMonthAsync();
    }

    internal async Task RefreshMonthAsync() => await LoadMonthAsync(_displayedMonth);

    internal void SetLoadError(string message) => StatusText.Text = $"Не удалось обновить задачи: {message}";

    private static DateTime? ReadLocalDate(JsonElement arguments, string propertyName)
    {
        if (!arguments.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed.ToLocalTime().Date
            : null;
    }

    private static JsonElement CreateApiArguments(DateTime fromLocal, DateTime toLocal)
    {
        var fromUtc = DateTime.SpecifyKind(fromLocal.Date, DateTimeKind.Local).ToUniversalTime();
        var toUtc = DateTime.SpecifyKind(toLocal.Date.AddDays(1).AddTicks(-1), DateTimeKind.Local).ToUniversalTime();
        return JsonSerializer.SerializeToElement(new
        {
            from = fromUtc.ToString("O", CultureInfo.InvariantCulture),
            to = toUtc.ToString("O", CultureInfo.InvariantCulture)
        });
    }

    private async Task<JsonElement> QueryTaskListAsync(DateTime fromLocal, DateTime toLocal)
    {
        var args = CreateApiArguments(fromLocal, toLocal);
        var result = await new TaskListApiMethod(_database).ExecuteAsync(args);
        return JsonSerializer.SerializeToElement(result);
    }

    private async Task LoadTasksAsync()
    {
        var fromLocal = FromDatePicker.SelectedDate?.Date ?? DateTime.Today.AddDays(-2);
        var toLocal = ToDatePicker.SelectedDate?.Date ?? DateTime.Today.AddDays(2);
        if (fromLocal > toLocal)
        {
            StatusText.Text = "Начальная дата должна быть не позже конечной.";
            return;
        }

        StatusText.Text = "Загружаю задачи из базы…";
        try
        {
            ApplyTaskListResult(await QueryTaskListAsync(fromLocal, toLocal));
            StatusText.Text = $"Результат task.list для {fromLocal:dd.MM.yyyy}–{toLocal:dd.MM.yyyy} · {CountTasks()} задач";
        }
        catch (Exception exception)
        {
            SetLoadError(exception.Message);
        }
    }

    private void ApplyTaskListResult(JsonElement data)
    {
        var today = ReadTasks(data, "today_timed", "today");
        var untimed = ReadTasks(data, "today_untimed", "untimed");
        var overdue = ReadTasks(data, "early_overdue", "overdue");
        var upcoming = ReadTasks(data, "near_upcoming", "upcoming");
        SetGroup(TodayTasks, TodayEmpty, today);
        SetGroup(UntimedTasks, UntimedEmpty, untimed);
        SetGroup(OverdueTasks, OverdueEmpty, overdue);
        SetGroup(UpcomingTasks, UpcomingEmpty, upcoming);
    }

    private int CountTasks() => TodayTasks.Items.Count + UntimedTasks.Items.Count +
                                OverdueTasks.Items.Count + UpcomingTasks.Items.Count;

    private async Task LoadMonthAsync(DateTime month)
    {
        _displayedMonth = new DateTime(month.Year, month.Month, 1);
        MonthTitle.Text = _displayedMonth.ToString("Y", CultureInfo.CurrentCulture);

        var firstOfMonth = _displayedMonth;
        var offset = ((int)firstOfMonth.DayOfWeek + 6) % 7; // Monday is the first day of the week.
        var gridStart = firstOfMonth.AddDays(-offset);
        var gridEnd = gridStart.AddDays(41);

        try
        {
            var data = await QueryTaskListAsync(gridStart, gridEnd);
            var datedTasks = ReadTasks(data, "today_timed", "today")
                .Concat(ReadTasks(data, "early_overdue", "overdue"))
                .Concat(ReadTasks(data, "near_upcoming", "upcoming"))
                .Where(task => task.DeadlineLocal.HasValue)
                .ToList();
            _monthTasks.Clear();
            _monthTasks.AddRange(datedTasks);
            _monthUntimedTasks.Clear();
            _monthUntimedTasks.AddRange(ReadTasks(data, "today_untimed", "untimed"));

            MonthUntimedTasks.ItemsSource = _monthUntimedTasks.ToList();
            MonthUntimedEmpty.Visibility = _monthUntimedTasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var days = Enumerable.Range(0, 42)
                .Select(dayOffset => CreateCalendarDay(gridStart.AddDays(dayOffset), datedTasks))
                .ToList();
            CalendarDays.ItemsSource = days;
            UpdateSelectedDatePanel();
        }
        catch (Exception exception)
        {
            SetLoadError(exception.Message);
        }
    }

    private CalendarDay CreateCalendarDay(DateTime date, IReadOnlyList<CalendarTask> allTasks)
    {
        var tasks = allTasks.Where(task => task.DeadlineLocal?.Date == date.Date).ToList();
        var fill = "#2C2E34";
        var border = "#41434B";
        if (tasks.Any(task => task.Category == "today")) fill = "#075F91";
        else if (tasks.Any(task => task.Category == "overdue")) fill = "#653535";
        else if (tasks.Any(task => task.Category == "upcoming")) fill = "#3C5D32";
        if (date.Date == DateTime.Today) border = "#1687D0";
        if (date.Date == _selectedDate.Date) border = "#F0F1F4";

        var isCurrentMonth = date.Month == _displayedMonth.Month && date.Year == _displayedMonth.Year;
        var taskText = tasks.Count == 0
            ? "Задач нет"
            : string.Join(Environment.NewLine, tasks.Select(task => task.Title));
        return new CalendarDay
        {
            Date = date.Date,
            DayNumber = date.Day.ToString(CultureInfo.InvariantCulture),
            TaskCountLabel = tasks.Count == 0 ? string.Empty : $"• {tasks.Count}",
            ToolTip = $"{date:dd.MM.yyyy}{Environment.NewLine}{taskText}",
            CellBackground = Brush(fill),
            CellBorder = Brush(border),
            DayForeground = isCurrentMonth ? Brush("#F0F1F4") : Brush("#777B84"),
            Tasks = tasks
        };
    }

    private void UpdateSelectedDatePanel()
    {
        SelectedDateTitle.Text = $"{_selectedDate.ToString("dddd, d MMMM", CultureInfo.CurrentCulture)} · задачи на день";
        var tasks = _monthTasks.Where(task => task.DeadlineLocal?.Date == _selectedDate.Date).ToList();
        SelectedDateTasks.ItemsSource = tasks;
        SelectedDateEmpty.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CalendarDays.ItemsSource = Enumerable.Range(0, 42)
            .Select(dayOffset =>
            {
                var firstOfMonth = _displayedMonth;
                var offset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
                var gridStart = firstOfMonth.AddDays(-offset);
                return CreateCalendarDay(gridStart.AddDays(dayOffset), _monthTasks);
            }).ToList();
    }

    private static List<CalendarTask> ReadTasks(JsonElement result, string groupName, string category)
    {
        if (!result.TryGetProperty(groupName, out var group) || group.ValueKind != JsonValueKind.Array)
            return new List<CalendarTask>();

        var tasks = new List<CalendarTask>();
        foreach (var item in group.EnumerateArray())
        {
            var deadlineText = item.TryGetProperty("deadline", out var deadlineElement) &&
                               deadlineElement.ValueKind == JsonValueKind.String
                ? deadlineElement.GetString()
                : null;
            DateTime? deadlineLocal = DateTimeOffset.TryParse(deadlineText, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var deadline)
                ? deadline.ToLocalTime().DateTime
                : null;
            var deadlineLabel = deadlineLocal?.ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture) ?? "Без дедлайна";
            var id = item.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.Number
                ? idElement.GetInt32()
                : 0;
            var priority = item.TryGetProperty("priority", out var priorityElement) &&
                           priorityElement.ValueKind == JsonValueKind.Number
                ? priorityElement.GetInt32()
                : 0;

            tasks.Add(new CalendarTask
            {
                Id = id,
                Title = ReadString(item, "title"),
                Description = ReadString(item, "description"),
                DeadlineLocal = deadlineLocal,
                DeadlineLabel = $"{deadlineLabel} · приоритет {priority} · ID {id}",
                StatusLabel = ReadString(item, "status"),
                Category = category
            });
        }

        return tasks;
    }

    private static string ReadString(JsonElement item, string propertyName) =>
        item.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static void SetGroup(ItemsControl list, TextBlock emptyText, List<CalendarTask> tasks)
    {
        list.ItemsSource = tasks;
        emptyText.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void PreviousMonth_Click(object sender, RoutedEventArgs e) =>
        await LoadMonthAsync(_displayedMonth.AddMonths(-1));

    private async void NextMonth_Click(object sender, RoutedEventArgs e) =>
        await LoadMonthAsync(_displayedMonth.AddMonths(1));

    private void CalendarDay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CalendarDay day })
        {
            _selectedDate = day.Date;
            UpdateSelectedDatePanel();
        }
    }

    private async void AddManualTask_Click(object sender, RoutedEventArgs e)
    {
        var title = ManualTitle.Text.Trim();
        if (title.Length == 0)
        {
            ManualStatusText.Text = "Введите название задачи.";
            return;
        }

        if (ManualDeadlinePicker.SelectedDate is not { } selectedDate ||
            !TimeSpan.TryParseExact(ManualDeadlineTime.Text, @"hh\:mm", CultureInfo.InvariantCulture, out var time))
        {
            ManualStatusText.Text = "Выберите дату и введите время в формате ЧЧ:ММ.";
            return;
        }

        try
        {
            var deadlineLocal = DateTime.SpecifyKind(selectedDate.Date + time, DateTimeKind.Local);
            var priority = ManualPriority.SelectedItem is ComboBoxItem { Tag: string priorityText } &&
                           int.TryParse(priorityText, out var parsedPriority)
                ? Math.Clamp(parsedPriority, 1, 5)
                : 1;
            var now = DateTime.UtcNow;
            var id = await _database.AddTaskAsync(new UserTask
            {
                Title = title,
                OtherDescription = string.IsNullOrWhiteSpace(ManualDescription.Text)
                    ? null
                    : ManualDescription.Text.Trim(),
                DeadLineAtUTC = deadlineLocal.ToUniversalTime(),
                Priority = priority,
                Status = UserTaskStatus.Pending,
                CreatedAtUTC = now,
                UpdatedAtUTC = now
            });

            ManualStatusText.Text = $"Задача сохранена в БД · ID {id}";
            ManualStatusText.Foreground = Brush("#A6D28C");
            ManualTitle.Clear();
            ManualDescription.Clear();

            _selectedDate = selectedDate.Date;
            _displayedMonth = new DateTime(selectedDate.Year, selectedDate.Month, 1);
            FromDatePicker.SelectedDate = selectedDate.Date.AddDays(-2);
            ToDatePicker.SelectedDate = selectedDate.Date.AddDays(2);
            CalendarTabs.SelectedIndex = 1;
            await LoadTasksAsync();
            await LoadMonthAsync(_displayedMonth);
        }
        catch (Exception exception)
        {
            ManualStatusText.Text = $"Не удалось сохранить задачу: {exception.Message}";
            ManualStatusText.Foreground = Brush("#F08B8B");
        }
    }

    private static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private sealed class CalendarTask
    {
        public int Id { get; init; }
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public DateTime? DeadlineLocal { get; init; }
        public string DeadlineLabel { get; init; } = string.Empty;
        public string StatusLabel { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
    }

    private sealed class CalendarDay
    {
        public DateTime Date { get; init; }
        public string DayNumber { get; init; } = string.Empty;
        public string TaskCountLabel { get; init; } = string.Empty;
        public string ToolTip { get; init; } = string.Empty;
        public Brush CellBackground { get; init; } = Brushes.Transparent;
        public Brush CellBorder { get; init; } = Brushes.Transparent;
        public Brush DayForeground { get; init; } = Brushes.White;
        public List<CalendarTask> Tasks { get; init; } = new();
    }
}
