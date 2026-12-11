using System.Windows;

namespace dcp_project;

public partial class ReminderWindow : Window
{
    public ReminderWindow(IReadOnlyList<ReminderNotice> notices)
    { InitializeComponent(); Notices.ItemsSource = notices; }
    private void Dismiss_Click(object sender, RoutedEventArgs e) => Close();
}
