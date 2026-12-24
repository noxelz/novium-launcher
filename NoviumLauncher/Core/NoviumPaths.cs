namespace NoviumLauncher.Core;

/// <summary>
/// Where everything lives on disk.
///
/// The launcher works out its own installation directory from the running
/// executable, so there is no hardcoded user path anywhere and the same build
/// works whether it was installed under %LOCALAPPDATA% or copied to a stick.
/// </summary>
public static class NoviumPaths
{
    /// <summary>The folder holding NoviumLauncher.exe.</summary>
    public static string InstallRoot { get; } = ResolveInstallRoot();

    public static string VersionsRoot => Path.Combine(InstallRoot, "Versions");
    public static string StudioRoot => Path.Combine(InstallRoot, "Studio");
    public static string LogsRoot => Path.Combine(DataRoot, "logs");

    /// <summary>
    /// Settings and the saved session live beside the install under
    /// %LOCALAPPDATA%, never inside Program Files, so no elevation is needed.
    /// </summary>
    public static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Novium", "Launcher");

    public static string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public static string SessionFile => Path.Combine(DataRoot, "session.bin");
    public static string DownloadCache => Path.Combine(DataRoot, "cache");

    private static string ResolveInstallRoot()
    {
        // AppContext.BaseDirectory is correct for a single-file publish too:
        // it reports the directory of the host executable, not the temporary
        // folder the bundle is extracted into.
        var dir = AppContext.BaseDirectory;
        return Path.GetFullPath(dir.TrimEnd(Path.DirectorySeparatorChar));
    }

    public static string VersionDirectory(string version) => Path.Combine(VersionsRoot, version);

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(VersionsRoot);
        Directory.CreateDirectory(StudioRoot);
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(DownloadCache);
        Directory.CreateDirectory(LogsRoot);
    }
}
