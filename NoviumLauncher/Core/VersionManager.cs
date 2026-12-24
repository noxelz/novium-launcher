using System.IO.Compression;
using System.Net.Http;

namespace NoviumLauncher.Core;

public sealed class InstalledVersion
{
    public string Version { get; init; } = "";
    public string Directory { get; init; } = "";
    public string ExecutablePath { get; init; } = "";
    public bool IsInstalled { get; init; }
    public long SizeOnDisk { get; init; }
}

/// <summary>
/// Finds, installs and verifies game clients under Versions\.
///
/// A version counts as installed only when its executable is actually on
/// disk - the presence of a folder proves nothing, and claiming otherwise
/// would send players into a launch that silently fails.
/// </summary>
public sealed class VersionManager
{
    /// <summary>The executable each known version starts from.</summary>
    private static readonly Dictionary<string, string[]> executableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // The patched v463 build that pairs with the 2021E RCC - the backend's
        // only game server now, so this is the single client the launcher ships.
        ["2021E"] = new[] { "RobloxPlayerBeta.exe" },
    };

    private readonly NoviumApi api;

    public VersionManager(NoviumApi api) => this.api = api;

    public static string[] ExecutableNamesFor(string version) =>
        executableNames.TryGetValue(version, out var names)
            ? names
            : new[] { "RobloxPlayerBeta.exe", "RobloxPlayer.exe" };

    public InstalledVersion Inspect(string version)
    {
        var dir = NoviumPaths.VersionDirectory(version);
        if (!Directory.Exists(dir))
            return new InstalledVersion { Version = version, Directory = dir, IsInstalled = false };

        string? exe = null;
        foreach (var name in ExecutableNamesFor(version))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) { exe = candidate; break; }
        }

        long size = 0;
        try
        {
            size = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch
        {
            // A locked or vanishing file during enumeration only affects the
            // size we display.
        }

        return new InstalledVersion
        {
            Version = version,
            Directory = dir,
            ExecutablePath = exe ?? "",
            IsInstalled = exe != null,
            SizeOnDisk = size,
        };
    }

    /// <summary>Every version folder already on disk, installed or not.</summary>
    public List<InstalledVersion> ListLocal()
    {
        NoviumPaths.EnsureCreated();
        var result = new List<InstalledVersion>();
        foreach (var dir in Directory.GetDirectories(NoviumPaths.VersionsRoot))
            result.Add(Inspect(Path.GetFileName(dir)));
        return result.OrderByDescending(v => v.Version).ToList();
    }

    /// <summary>
    /// Downloads and extracts a client version. Safe to call when it is
    /// already installed: it returns immediately rather than re-downloading.
    /// </summary>
    public async Task<InstalledVersion> EnsureInstalledAsync(
        string version,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        var existing = Inspect(version);
        if (existing.IsInstalled)
        {
            Log.Info($"client {version} is already installed");
            return existing;
        }

        NoviumPaths.EnsureCreated();

        // Ask the API for the checksum so the download can be verified, but do
        // not make installation depend on that listing being present.
        string? sha = null;
        long? expectedSize = null;
        try
        {
            var versions = await api.GetClientVersionsAsync(ct);
            var match = versions.FirstOrDefault(v => string.Equals(v.Version, version, StringComparison.OrdinalIgnoreCase));
            sha = match?.Sha256;
            expectedSize = match?.Size;
        }
        catch (Exception e)
        {
            Log.Warn($"could not read the version list, continuing without a checksum: {e.Message}");
        }

        var zipPath = Path.Combine(NoviumPaths.DownloadCache, $"{version}.zip");
        progress?.Report(new DownloadProgress(0, expectedSize, "Contacting Novium"));

        await Downloader.DownloadFileAsync(
            api.Raw, NoviumApi.ClientDownloadUrl(version), zipPath, progress, sha, ct);

        progress?.Report(new DownloadProgress(0, null, "Extracting"));
        var targetDir = NoviumPaths.VersionDirectory(version);
        Directory.CreateDirectory(targetDir);
        ExtractFlattened(zipPath, targetDir, progress, ct);

        var installed = Inspect(version);
        if (!installed.IsInstalled)
        {
            var wanted = string.Join(" or ", ExecutableNamesFor(version));
            throw new InvalidOperationException(
                $"The {version} client extracted but {wanted} was not found in {targetDir}. The package may be incomplete.");
        }

        // Keeping the archive would double the disk cost for no benefit.
        try { File.Delete(zipPath); } catch { /* a locked cache file is not fatal */ }

        Log.Info($"installed client {version} to {targetDir}");
        progress?.Report(new DownloadProgress(1, 1, "Installed"));
        return installed;
    }

    /// <summary>
    /// Extracts into the target directory, dropping a single redundant top
    /// level folder if the archive has one, so clients never end up at
    /// Versions\2015\2015\RobloxPlayerBeta.exe.
    /// </summary>
    public static void ExtractFlattened(string zipPath, string targetDir,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        using var archive = ZipFile.OpenRead(zipPath);

        string prefix = "";
        var roots = archive.Entries
            .Select(e => e.FullName.Replace('\\', '/').Split('/')[0])
            .Distinct()
            .ToList();
        if (roots.Count == 1 && archive.Entries.All(e => e.FullName.Replace('\\', '/').Contains('/')))
            prefix = roots[0] + "/";

        var fullTarget = Path.GetFullPath(targetDir);
        var total = archive.Entries.Count;
        var done = 0;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (prefix.Length > 0 && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                name = name[prefix.Length..];
            if (string.IsNullOrEmpty(name)) continue;

            var destination = Path.GetFullPath(Path.Combine(fullTarget, name));
            // Refuse any entry that would land outside the target directory.
            if (!destination.StartsWith(fullTarget + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(destination, fullTarget, StringComparison.OrdinalIgnoreCase))
            {
                Log.Warn($"skipped a zip entry that pointed outside the target: {entry.FullName}");
                continue;
            }

            if (name.EndsWith('/') || entry.Length == 0 && string.IsNullOrEmpty(Path.GetFileName(name)))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);

            done++;
            if (done % 25 == 0) progress?.Report(new DownloadProgress(done, total, "Extracting"));
        }
        progress?.Report(new DownloadProgress(total, total, "Extracting"));
    }
}
