using System.Diagnostics;

namespace NoviumLauncher.Core;

/// <summary>
/// Installs and starts Novium Studio (the patched v463 build).
///
/// Studio is published alongside the game clients - the server serves it from
/// /api/v1/StudioVersions and /api/v1/StudioDownload - but it is kept apart
/// from the player: it lives under Studio\ rather than Versions\, and it is
/// only fetched when the person actually opens Studio, because the package is
/// large (~200 MB) and most players never need it.
///
/// Studio is only ever started from the executable the launcher extracted into
/// its own Studio\ folder, so a crafted request cannot point it at some other
/// program. AppSettings.xml (which carries the Novium BaseUrl) is baked into
/// the published package, so nothing has to be written next to the binary here.
/// </summary>
public sealed class StudioManager
{
    private const string StudioExe = "RobloxStudioBeta.exe";

    private readonly NoviumApi api;

    public StudioManager(NoviumApi api) => this.api = api;

    public string Directory(string version) => Path.Combine(NoviumPaths.StudioRoot, version);
    public string ExecutablePath(string version) => Path.Combine(Directory(version), StudioExe);
    public bool IsInstalled(string version) => File.Exists(ExecutablePath(version));

    /// <summary>The newest published Studio version, or null when none is served.</summary>
    public async Task<ClientVersionInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        var all = await api.GetStudioVersionsAsync(ct);
        return all
            .Where(v => !string.IsNullOrEmpty(v.Version))
            .OrderByDescending(v => v.Version, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    /// <summary>
    /// Downloads and extracts a Studio version. Safe to call when it is already
    /// installed: it returns the existing executable rather than re-downloading.
    /// </summary>
    public async Task<string> EnsureInstalledAsync(
        ClientVersionInfo info, IProgress<DownloadProgress>? progress, CancellationToken ct = default)
    {
        var version = info.Version;
        if (IsInstalled(version))
        {
            Log.Info($"studio {version} is already installed");
            return ExecutablePath(version);
        }

        NoviumPaths.EnsureCreated();

        var zipPath = Path.Combine(NoviumPaths.DownloadCache, $"studio-{version}.zip");
        progress?.Report(new DownloadProgress(0, info.Size == 0 ? null : info.Size, "Contacting Novium"));

        await Downloader.DownloadFileAsync(
            api.Raw, NoviumApi.StudioDownloadUrl(version), zipPath, progress, info.Sha256, ct);

        progress?.Report(new DownloadProgress(0, null, "Extracting"));
        var targetDir = Directory(version);
        System.IO.Directory.CreateDirectory(targetDir);
        VersionManager.ExtractFlattened(zipPath, targetDir, progress, ct);

        if (!IsInstalled(version))
            throw new InvalidOperationException(
                $"Studio {version} extracted but {StudioExe} was not found in {targetDir}. The package may be incomplete.");

        try { File.Delete(zipPath); } catch { /* a locked cache file is not fatal */ }

        Log.Info($"installed studio {version} to {targetDir}");
        progress?.Report(new DownloadProgress(1, 1, "Installed"));
        return ExecutablePath(version);
    }

    /// <summary>
    /// Finds the published Studio build, makes sure it is on disk - downloading
    /// it with progress if not - and starts it.
    /// </summary>
    public async Task<LaunchOutcome> OpenAsync(
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        ClientVersionInfo? info;
        try
        {
            info = await GetLatestAsync(ct);
        }
        catch (Exception e)
        {
            return new LaunchOutcome { Started = false, Message = "Could not reach Novium to find Studio: " + e.Message };
        }

        if (info == null || string.IsNullOrEmpty(info.Version))
            return new LaunchOutcome { Started = false, Message = "No Studio build has been published yet." };

        string exe;
        try
        {
            exe = await EnsureInstalledAsync(info, progress, ct);
        }
        catch (OperationCanceledException)
        {
            return new LaunchOutcome { Started = false, Message = "Download cancelled." };
        }
        catch (Exception e)
        {
            Log.Error("studio install failed", e);
            return new LaunchOutcome { Started = false, Message = "Could not download Studio: " + e.Message };
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = Directory(info.Version),
                UseShellExecute = false,
            };
            var proc = Process.Start(psi);
            if (proc == null)
                return new LaunchOutcome { Started = false, Message = "Studio did not start." };

            Log.Info($"started studio {info.Version}");
            return new LaunchOutcome { Started = true, Message = "Studio is opening." };
        }
        catch (Exception e)
        {
            Log.Error("could not start studio", e);
            return new LaunchOutcome { Started = false, Message = "Could not start Studio: " + e.Message };
        }
    }
}
