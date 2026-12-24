using System.Windows;
using System.Windows.Threading;
using NoviumLauncher.Core;

namespace NoviumLauncher;

public partial class App : Application
{
    /// <summary>A launch URL passed on the command line, if there was one.</summary>
    public static string? PendingLaunchUrl { get; private set; }

    /// <summary>The exact command line this run was started with, so an update
    /// can relaunch the new build the same way (e.g. resuming a Play).</summary>
    public static string[] RawArgs { get; private set; } = Array.Empty<string>();

    protected override void OnStartup(StartupEventArgs e)
    {
        RawArgs = e.Args;
        NoviumPaths.EnsureCreated();

        // --help / --version are answered without opening a window, so the
        // launcher is usable from a console too.
        foreach (var arg in e.Args)
        {
            if (arg is "-?" or "--help" or "/?")
            {
                ConsoleOutput.Show(ClientArguments.HelpText);
                Shutdown(0);
                return;
            }
            if (arg is "-v" or "--version")
            {
                ConsoleOutput.Show("Novium Launcher 1.0.0");
                Shutdown(0);
                return;
            }
            // novium:// is the launcher's own scheme; bbclient:// is what the
            // website actually builds for Play (services/games.js), so both are
            // accepted and both are registered to this launcher.
            if (arg.StartsWith("novium://", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("bbclient://", StringComparison.OrdinalIgnoreCase))
                PendingLaunchUrl = arg;
        }

        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("unhandled UI exception", e.Exception);
        MessageBox.Show(
            "Something went wrong:\n\n" + e.Exception.Message +
            "\n\nThe details are in:\n" + NoviumPaths.LogsRoot,
            "Novium Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
