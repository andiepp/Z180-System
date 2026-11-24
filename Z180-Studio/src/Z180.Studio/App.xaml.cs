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

    /// <summary>Script mode (--options): errors end the run instead of waiting in a dialog.</summary>
    public static bool Scripted { get; set; }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        if (Scripted)
        {
            string file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Z180Studio-script-error.txt");
            System.IO.File.WriteAllText(file, e.Exception.ToString());
            Current.Shutdown(1);
            return;
        }
        MessageBox.Show(e.Exception.Message, "Z180 Studio", MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
