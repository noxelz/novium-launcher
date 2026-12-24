using System.Runtime.InteropServices;

namespace NoviumLauncher;

/// <summary>
/// A WPF app has no console of its own. For --help and --version we attach to
/// the parent console when launched from one, and fall back to a message box
/// when there is none.
/// </summary>
internal static class ConsoleOutput
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    public static void Show(string text)
    {
        if (AttachConsole(AttachParentProcess))
        {
            Console.WriteLine();
            Console.WriteLine(text);
            return;
        }
        System.Windows.MessageBox.Show(text, "Novium Launcher");
    }
}
