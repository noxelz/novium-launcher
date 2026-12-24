namespace NoviumLauncher.Core;

/// <summary>
/// Where RFD and the 2021E player files live on this machine.
///
/// The launcher never downloads the player: these files are large and are
/// installed separately. All it does is find them, check they are really
/// there, and refuse to pretend otherwise.
/// </summary>
public sealed class RfdInstall
{
    /// <summary>Folder holding RFD.exe.</summary>
    public string RootDirectory { get; private init; } = "";

    /// <summary>Full path to RFD.exe.</summary>
    public string Executable { get; private init; } = "";

    /// <summary>Folder holding the 2021E player build, if it is present.</summary>
    public string? PlayerDirectory { get; private init; }

    public bool HasExecutable => File.Exists(Executable);
    public bool HasPlayer => PlayerDirectory != null;

    /// <summary>Everything needed to start a game.</summary>
    public bool IsComplete => HasExecutable && HasPlayer;

    /// <summary>The 2021E build RFD expects, as it names its own folders.</summary>
    public const string Version = "v463";

    /// <summary>
    /// Candidate locations, most specific first. A path saved in settings wins,
    /// then a copy installed beside the launcher, then the usual Downloads
    /// folder RFD is unpacked into. Nothing here is specific to one user: every
    /// path is derived from a Windows known folder or the launcher's own
    /// location.
    /// </summary>
    private static IEnumerable<string> CandidateRoots(string? configured)
    {
        // A folder the person set is the answer, not a first guess. Falling
        // through to somewhere else would leave the launcher reporting an
        // install they did not choose.
        if (!string.IsNullOrWhiteSpace(configured))
        {
            yield return configured!;
            yield break;
        }

        yield return Path.Combine(NoviumPaths.DataRoot, "RFD");
        yield return Path.Combine(NoviumPaths.InstallRoot, "RFD");

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            yield return Path.Combine(profile, "Downloads", "RFD");
            yield return Path.Combine(profile, "RFD");
        }
    }

    /// <summary>
    /// Finds an RFD installation. Returns the best candidate found - one with
    /// both the executable and the player beats one with only the executable -
    /// or an empty result when there is nothing at all.
    /// </summary>
    public static RfdInstall Locate(string? configuredRoot = null)
    {
        RfdInstall? partial = null;

        foreach (var root in CandidateRoots(configuredRoot))
        {
            string exe;
            try { exe = Path.Combine(root, "RFD.exe"); }
            catch { continue; }   // a malformed configured path must not throw

            if (!File.Exists(exe)) continue;

            var candidate = new RfdInstall
            {
                RootDirectory = root,
                Executable = exe,
                PlayerDirectory = FindPlayerDirectory(root),
            };

            if (candidate.IsComplete) return candidate;
            partial ??= candidate;
        }

        return partial ?? new RfdInstall();
    }

    /// <summary>
    /// The player folder, but only if it actually holds a player binary.
    /// An empty or half-extracted folder counts as missing, so the launcher
    /// never reports a game it cannot start.
    /// </summary>
    private static string? FindPlayerDirectory(string root)
    {
        string dir;
        try { dir = Path.Combine(root, "Roblox", Version, "Player"); }
        catch { return null; }

        if (!Directory.Exists(dir)) return null;

        foreach (var name in new[] { "RobloxPlayerBeta.exe", "RobloxPlayer.exe" })
        {
            if (File.Exists(Path.Combine(dir, name))) return dir;
        }
        return null;
    }

    /// <summary>A short line for the UI describing what is and is not here.</summary>
    public string Describe()
    {
        if (!HasExecutable) return "RFD was not found on this computer.";
        if (!HasPlayer) return $"Player files for {Version} are missing from {RootDirectory}.";
        return $"{Version} player ready";
    }
}
