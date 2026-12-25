using System.Windows;

namespace ImageSpace.Wpf;

public partial class App : Application
{
    // Блок: Параметры запуска — фотография, сеанс, справка и оконный режим.
    private void Start(object sender, StartupEventArgs e)
    {
        string? photo = null, session = null;
        bool windowed = false;
        string[] args = e.Args;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help": case "-h": case "/?":
                    ImageSpace.Wpf.MainWindow.ShowHelp();
                    Shutdown();
                    return;
                case "--windowed": windowed = true; break;
                case "--file" when i + 1 < args.Length && photo is null && session is null:
                    photo = args[++i]; break;
                case "--state" when i + 1 < args.Length && photo is null && session is null:
                    session = args[++i]; break;
                default:
                    if (photo is null && session is null && !args[i].StartsWith('-'))
                        photo = args[i];
                    else
                    {
                        MessageBox.Show("Неверные параметры. Справка: --help");
                        Shutdown(1);
                        return;
                    }
                    break;
            }
        }

        // Блок: Запуск главного окна.
        new MainWindow(photo, session, windowed).Show();
    }
}
