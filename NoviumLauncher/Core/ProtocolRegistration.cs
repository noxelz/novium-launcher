using Microsoft.Win32;

namespace NoviumLauncher.Core;

/// <summary>
/// Registers novium:// so the website can hand a launch request to this
/// launcher.
///
/// Written under HKEY_CURRENT_USER, which needs no elevation and keeps the
/// association to the person who installed the launcher rather than the whole
/// machine.
/// </summary>
public static class ProtocolRegistration
{
    /// <summary>
    /// Every scheme this launcher answers to. novium:// is its own; bbclient://
    /// is the one novium.win actually builds when Play is pressed, and on a
    /// machine that once had another revival's launcher installed it is still
    /// pointing at that one - so claiming it is the whole point.
    /// </summary>
    private static readonly string[] Schemes = { "novium", "bbclient" };

    private const string Scheme = "novium";
    private const string KeyPath = @"Software\Classes\" + Scheme;

    private static string KeyPathFor(string scheme) => @"Software\Classes\" + scheme;

    private static string LauncherPath =>
        Path.Combine(AppContext.BaseDirectory, "NoviumLauncher.exe");

    /// <summary>The command line currently registered, or null if none is.</summary>
    public static string? RegisteredCommand()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPath + @"\shell\open\command");
            return key?.GetValue(null) as string;
        }
        catch { return null; }
    }

    /// <summary>True when every scheme already points at this exact launcher.</summary>
    public static bool IsRegistered()
    {
        foreach (var scheme in Schemes)
        {
            string? command = null;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(KeyPathFor(scheme) + @"\shell\open\command");
                command = key?.GetValue(null) as string;
            }
            catch { }

            if (string.IsNullOrEmpty(command)) return false;
            if (!command.Contains(LauncherPath, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    /// <summary>
    /// Points novium:// at this launcher. Safe to call repeatedly; it rewrites
    /// the keys so a moved or reinstalled launcher takes over the scheme.
    /// </summary>
    public static bool Register()
    {
        var all = true;
        foreach (var scheme in Schemes)
            all &= RegisterOne(scheme);
        return all;
    }

    private static bool RegisterOne(string scheme)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(KeyPathFor(scheme), writable: true);
            if (key == null) return false;

            key.SetValue(null, "URL:Novium Protocol");
            // Presence of this value is what marks the key as a URL scheme.
            key.SetValue("URL Protocol", "");

            using (var icon = key.CreateSubKey("DefaultIcon"))
                icon?.SetValue(null, $"\"{LauncherPath}\",0");

            using (var command = key.CreateSubKey(@"shell\open\command"))
                command?.SetValue(null, $"\"{LauncherPath}\" \"%1\"");

            Log.Info($"registered the {scheme}:// protocol");
            return true;
        }
        catch (Exception e)
        {
            Log.Error($"could not register the {scheme}:// protocol", e);
            return false;
        }
    }
}
