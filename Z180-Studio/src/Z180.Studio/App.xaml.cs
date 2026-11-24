using System.Windows;
using System.Windows.Threading;

namespace Z180.Studio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var window = new MainWindow(e.Args);
        window.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "Z180 Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
