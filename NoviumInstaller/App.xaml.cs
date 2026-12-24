using System.Windows;
using System.Windows.Threading;

namespace NoviumInstaller;

public partial class App : Application
{
    /// <summary>/S installs with no window, for scripted deployment.</summary>
    public static bool Silent { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        foreach (var arg in e.Args)
            if (arg is "/S" or "/s" or "--silent") Silent = true;

        DispatcherUnhandledException += (_, args) =>
        {
            // A silent install has nobody to click OK. A modal box there would
            // wedge the process forever, which is exactly what it did once.
            if (Silent)
            {
                Console.Error.WriteLine("Setup could not finish: " + args.Exception.Message);
                args.Handled = true;
                Environment.Exit(1);
                return;
            }

            MessageBox.Show("Setup could not finish:\n\n" + args.Exception.Message,
                "Novium Launcher Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
            Shutdown(1);
        };

        base.OnStartup(e);
    }
}
