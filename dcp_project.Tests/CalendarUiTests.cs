using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using dcp_project.Data.Components;

namespace dcp_project.Tests;

public sealed class CalendarUiTests
{
    [WpfFact]
    public async Task MonthFitsSmallWindowsAndDayNumbersDoNotOverlapTaskCounts()
    {
        using var fixture = new RefactorCommandTests.Fixture();
        await fixture.Database.InitializeAsync();
        await fixture.Database.AddTaskAsync(new UserTask
        {
            Title = "Задача на сегодня",
            DeadLineAtUTC = DateTime.Today.AddHours(23).ToUniversalTime()
        });
        var window = new CalendarWindow(fixture.Database);
        try
        {
            await window.RefreshMonthAsync();
            ((TabControl)window.FindName("CalendarTabs")).SelectedIndex = 1;
            var root = DetachRoot(window);
            var days = (ItemsControl)window.FindName("CalendarDays");
            foreach (var size in new[] { new Size(600, 560), new Size(820, 760), new Size(1100, 850) })
            {
                Arrange(root, size);
                SaveSnapshot(root, $"calendar-{size.Width}x{size.Height}");
                Assert.Equal(42, days.Items.Count);
                Assert.True(days.ActualWidth <= ((FrameworkElement)days.Parent).ActualWidth + 0.5,
                    "Календарь выходит за ширину вкладки.");
                var header = Descendants<UniformGrid>(root).Single(grid =>
                    grid.Children.OfType<TextBlock>().Any(text => text.Text == "ПН"));
                Assert.InRange(Math.Abs(header.ActualWidth - days.ActualWidth), 0, 0.5);
                var taskDay = Descendants<Button>(days).Single(button =>
                    Descendants<TextBlock>(button).Any(text => text.Text == "• 1"));
                var number = Descendants<TextBlock>(taskDay).Single(text => int.TryParse(text.Text, out _));
                var counter = Descendants<TextBlock>(taskDay).Single(text => text.Text == "• 1");
                var numberBounds = Bounds(number, taskDay);
                var counterBounds = Bounds(counter, taskDay);
                Assert.True(numberBounds.Bottom + 1 <= counterBounds.Top,
                    "Номер дня и счётчик задач перекрываются.");
                Assert.True(counterBounds.Bottom <= taskDay.ActualHeight + 0.5);
            }
            ((TabControl)window.FindName("CalendarTabs")).SelectedIndex = 3;
            Arrange(root, new Size(820, 760));
            SaveSnapshot(root, "events-form");
        }
        finally { window.Close(); }
    }

    [WpfFact]
    public void TaskFormAndPriorityPopupHaveReadableContrastAndPreserveValues()
    {
        using var fixture = new RefactorCommandTests.Fixture();
        var window = new CalendarWindow(fixture.Database);
        try
        {
            ((TabControl)window.FindName("CalendarTabs")).SelectedIndex = 2;
            var root = DetachRoot(window);
            var title = (TextBox)window.FindName("ManualTitle");
            title.Text = "Проверка кириллицы и длинного названия задачи";
            Arrange(root, new Size(820, 760));
            SaveSnapshot(root, "task-form");
            var picker = (DatePicker)window.FindName("ManualDeadlinePicker");
            var dateInput = (DatePickerTextBox)picker.Template.FindName("PART_TextBox", picker);
            AssertReadable(dateInput, dateInput.Foreground, root);
            AssertReadable(title, title.Foreground, root);
            var priority = (ComboBox)window.FindName("ManualPriority");
            AssertReadable(priority, priority.Foreground, root, 40);
            var popup = (Popup)priority.Template.FindName("PART_Popup", priority);
            var popupRoot = (FrameworkElement)popup.Child;
            popupRoot.Measure(new Size(priority.ActualWidth, double.PositiveInfinity));
            popupRoot.Arrange(new Rect(popupRoot.DesiredSize));
            popupRoot.UpdateLayout();
            SaveSnapshot(popupRoot, "priority-popup");
            var bitmap = Render(popupRoot);
            foreach (ComboBoxItem item in priority.Items)
            {
                var bounds = Bounds(item, popupRoot);
                Assert.True(bounds.Height > 0);
                var background = Pixel(bitmap, (int)popupRoot.ActualWidth - 14,
                    (int)(bounds.Top + bounds.Height / 2));
                Assert.True(Contrast(((SolidColorBrush)item.Foreground).Color, background) >= 4.5,
                    $"Пункт приоритета {item.Content} не читается на фоне списка.");
            }
            priority.SelectedIndex = 4;
            Assert.Equal("5", ((ComboBoxItem)priority.SelectedItem).Tag);
            var calendarPopup = (Popup)picker.Template.FindName("PART_Popup", picker);
            var calendar = (Calendar)calendarPopup.Child;
            var nextDate = DateTime.Today.AddDays(1);
            calendar.SelectedDate = nextDate;
            Assert.Equal(nextDate, picker.SelectedDate);
            Assert.False(string.IsNullOrWhiteSpace(dateInput.Text));
        }
        finally { window.Close(); }
    }

    internal static void Arrange(FrameworkElement element, Size size)
    {
        // The detached test surface has no native host to keep its viewport size.
        element.Width = size.Width - element.Margin.Left - element.Margin.Right;
        element.Height = size.Height - element.Margin.Top - element.Margin.Bottom;
        element.Measure(size);
        element.Arrange(new Rect(size));
        element.UpdateLayout();
        Assert.InRange(Math.Abs(element.ActualWidth - element.Width), 0, 0.5);
    }

    internal static FrameworkElement DetachRoot(Window window)
    {
        var root = (FrameworkElement)window.Content;
        root.Resources.MergedDictionaries.Add(window.Resources);
        TextElement.SetForeground(root, window.Foreground);
        TextElement.SetFontFamily(root, window.FontFamily);
        if (root is Panel panel && panel.Background is null) panel.Background = window.Background;
        window.Content = null;
        return root;
    }

    private static Rect Bounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }

    private static void AssertReadable(FrameworkElement element, Brush foreground, FrameworkElement root, int rightInset = 12)
    {
        var bitmap = Render(root);
        var bounds = Bounds(element, root);
        var background = Pixel(bitmap, (int)bounds.Right - rightInset, (int)(bounds.Top + bounds.Height / 2));
        Assert.True(Contrast(((SolidColorBrush)foreground).Color, background) >= 4.5,
            $"Низкий контраст {element.Name}: текст {foreground}, фон {background}.");
    }

    private static RenderTargetBitmap Render(FrameworkElement element)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(element)
            {
                AutoLayoutContent = false,
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(element.RenderSize)
            }, null, new Rect(element.RenderSize));
        bitmap.Render(visual);
        return bitmap;
    }

    private static Color Pixel(BitmapSource bitmap, int x, int y)
    {
        var bytes = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
        Assert.Equal(255, bytes[3]);
        return Color.FromRgb(bytes[2], bytes[1], bytes[0]);
    }

    private static double Contrast(Color a, Color b)
    {
        static double Linear(byte value) => value / 255.0 <= 0.04045
            ? value / 255.0 / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4);
        static double Luminance(Color color) =>
            0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        var first = Luminance(a); var second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    internal static void SaveSnapshot(FrameworkElement element, string name)
    {
        if (Environment.GetEnvironmentVariable("DSP_UI_TEST_OUTPUT") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(element)));
        using var file = File.Create(Path.Combine(directory, name + ".png"));
        encoder.Save(file);
    }
}
