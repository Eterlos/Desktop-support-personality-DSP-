using System.Configuration;
using System.Data;
using System.Windows;

//using dcp_project.Data;

namespace dcp_project;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    //ДОБАВЛЕНИЕ ОДНОГО ОБЩЕГО ЭКЗЕМПЛЯРА DatabaseService
    /*
    public static DatabaseService Database { get; private set; } = null!;
    public static DataBoxProvider DataBox { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            Database = new DatabaseService();
            DataBox = await DataBoxProvider.CreateAsync(Database);

        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.ToString(), "Ошибка при работе с БД");
        }
    }
    */
}

