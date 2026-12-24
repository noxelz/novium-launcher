using System.Diagnostics;
using System.IO.Compression;

namespace NoviumLauncher.Core;

/// <summary>
/// Keeps the launcher in step with the copy published on the server.
///
/// On startup the launcher asks the API for the current launcher package and
/// compares its checksum with the one recorded for the installed copy. When
/// they differ it downloads the new package, unpacks the new executable beside
/// the old one, and hands off to a tiny PowerShell helper that waits for this
/// process to exit, swaps the file in, records the new checksum and relaunches
/// with the same arguments - so a Play that triggered the update still goes
/// through once the new build is running.
///
/// Everything here is best-effort: any failure, or no server, just means the
/// launcher carries on with the build it already has.
/// </summary>
public static class SelfUpdater
{
    private static string ExePath => Path.Combine(NoviumPaths.InstallRoot, "NoviumLauncher.exe");
    private static string ShaFile => Path.Combine(NoviumPaths.DataRoot, "launcher.sha256");

    /// <summary>
    /// Returns true when an update has been started and the caller should shut
    /// down; false when the launcher is already current or an update could not
    /// be done.
    /// </summary>
    public static async Task<bool> TryUpdateAsync(
        NoviumApi api, string[] relaunchArgs, IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        LauncherPackageInfo info;
        try
        {
            info = await api.GetLauncherPackageAsync(ct);
        }
        catch (Exception e)
        {
            Log.Warn("update check failed, keeping current build: " + e.Message);
            return false;
        }

        if (!info.Available || string.IsNullOrEmpty(info.Sha256))
            return false;

        var current = ReadLocalSha();
        if (string.Equals(current, info.Sha256, StringComparison.OrdinalIgnoreCase))
            return false; // already up to date

        // Only self-update a normal install, where our exe sits in InstallRoot.
        // Running from anywhere else, do nothing rather than risk clobbering.
        if (!File.Exists(ExePath))
        {
            Log.Warn("skipping update: " + ExePath + " not found");
            return false;
        }

        Log.Info($"launcher update available (local {current ?? "none"} -> server {info.Sha256})");

        try
        {
            var zip = Path.Combine(NoviumPaths.DownloadCache, "launcher-update.zip");
            await Downloader.DownloadFileAsync(
                api.Raw, NoviumApi.ApiBase + "LauncherDownload", zip, progress, info.Sha256, ct);

            var newExe = Path.Combine(NoviumPaths.DownloadCache, "NoviumLauncher.new.exe");
            if (File.Exists(newExe)) File.Delete(newExe);

            using (var archive = ZipFile.OpenRead(zip))
            {
                var entry = archive.GetEntry("NoviumLauncher.exe")
                    ?? archive.Entries.FirstOrDefault(
                        e => e.Name.Equals("NoviumLauncher.exe", StringComparison.OrdinalIgnoreCase));
                if (entry == null)
                {
                    Log.Warn("update package has no NoviumLauncher.exe; keeping current build");
                    return false;
                }
                entry.ExtractToFile(newExe, overwrite: true);
            }
            try { File.Delete(zip); } catch { /* a locked cache file is harmless */ }

            LaunchSwapper(newExe, info.Sha256, relaunchArgs);
            return true;
        }
        catch (Exception e)
        {
            Log.Warn("update download/swap failed, keeping current build: " + e.Message);
            return false;
        }
    }

    /// <summary>
    /// Records the checksum of the installed launcher, so the next run knows
    /// whether the server has moved on. Called right after an install/update.
    /// </summary>
    public static void RecordInstalledSha(string sha)
    {
        try { File.WriteAllText(ShaFile, sha); }
        catch (Exception e) { Log.Warn("could not record launcher checksum: " + e.Message); }
    }

    private static string? ReadLocalSha()
    {
        try { return File.Exists(ShaFile) ? File.ReadAllText(ShaFile).Trim() : null; }
        catch { return null; }
    }

    private static void LaunchSwapper(string newExe, string sha, string[] relaunchArgs)
    {
        var pid = Environment.ProcessId;
        var relaunch = relaunchArgs.Length > 0
            ? " -ArgumentList " + string.Join(",", relaunchArgs.Select(Ps))
            : "";

        var script =
            "$ErrorActionPreference = 'SilentlyContinue'\r\n" +
            $"try {{ Wait-Process -Id {pid} -Timeout 30 }} catch {{ }}\r\n" +
            "Start-Sleep -Milliseconds 400\r\n" +
            $"Copy-Item -LiteralPath {Ps(newExe)} -Destination {Ps(ExePath)} -Force\r\n" +
            $"Remove-Item -LiteralPath {Ps(newExe)} -Force\r\n" +
            $"Set-Content -LiteralPath {Ps(ShaFile)} -Value {Ps(sha)} -NoNewline\r\n" +
            $"Start-Process -FilePath {Ps(ExePath)}{relaunch}\r\n";

        var scriptPath = Path.Combine(NoviumPaths.DownloadCache, "update-swap.ps1");
        File.WriteAllText(scriptPath, script);

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }

    /// <summary>Quotes a value as a PowerShell single-quoted literal.</summary>
    private static string Ps(string s) => "'" + s.Replace("'", "''") + "'";
}
