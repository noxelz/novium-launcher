using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NoviumInstaller;

public sealed class PackageInfo
{
    [JsonPropertyName("available")] public bool Available { get; set; }
    [JsonPropertyName("fileName")] public string? FileName { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

public sealed record Step(string Text, double? Fraction);

/// <summary>
/// Downloads the launcher package from Novium and puts it in place.
///
/// This is deliberately independent of the launcher's own code: setup has to
/// work on a machine where the launcher does not exist yet.
/// </summary>
public sealed class Installer
{
    public const string ApiBase = "https://api.novium.win/api/v1/";

    public static string InstallRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Novium", "Launcher");

    public static string LauncherExe => Path.Combine(InstallRoot, "NoviumLauncher.exe");
    public static string VersionsRoot => Path.Combine(InstallRoot, "Versions");
    public static string StudioRoot => Path.Combine(InstallRoot, "Studio");
    private static string CacheRoot => Path.Combine(InstallRoot, "cache");

    private readonly HttpClient http;

    public Installer()
    {
        // Pin to IPv4: novium.win's DNS still hands out a dead IPv6 address, and
        // connecting to it stalls until timeout. See HostsFix for the wider fix.
        var handler = new SocketsHttpHandler { ConnectCallback = Ipv4ConnectAsync };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        // Without a User-Agent the site's guard middleware rejects the request.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NoviumLauncherSetup/1.0 (Windows)");
    }

    private static async ValueTask<Stream> Ipv4ConnectAsync(
        SocketsHttpConnectionContext ctx, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(
            ctx.DnsEndPoint.Host, AddressFamily.InterNetwork, ct);
        if (addresses.Length == 0)
            throw new HttpRequestException($"No IPv4 address found for {ctx.DnsEndPoint.Host}.");

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };
        try
        {
            await socket.ConnectAsync(addresses, ctx.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task RunAsync(IProgress<Step> progress, CancellationToken ct = default)
    {
        progress.Report(new Step("Contacting Novium...", null));

        PackageInfo info;
        try
        {
            var json = await http.GetStringAsync(ApiBase + "LauncherVersion", ct);
            info = JsonSerializer.Deserialize<PackageInfo>(json)
                   ?? throw new InvalidOperationException("Novium returned an empty response.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Novium did not respond in time. Check your connection and try again.");
        }
        catch (HttpRequestException e)
        {
            throw new InvalidOperationException("Could not reach api.novium.win: " + e.Message);
        }

        if (!info.Available)
            throw new InvalidOperationException(
                info.Message ?? "Novium has not published a launcher package yet, so there is nothing to install.");

        // Overwriting the exe while it is running fails partway through and
        // leaves a broken install, so check before anything is downloaded.
        var running = RunningLauncherProcesses();
        if (running.Length > 0)
            throw new InvalidOperationException(
                "The Novium Launcher is currently open. Close it and run setup again.");

        // These exist before anything is extracted so a half-finished install
        // still leaves a usable folder layout behind.
        progress.Report(new Step("Preparing folders...", null));
        Directory.CreateDirectory(InstallRoot);
        Directory.CreateDirectory(VersionsRoot);
        Directory.CreateDirectory(StudioRoot);
        Directory.CreateDirectory(CacheRoot);

        var zipPath = Path.Combine(CacheRoot, info.FileName ?? "launcher.zip");

        // Re-running setup over a good copy of the same package should not
        // pull 60 MB down again.
        var reuse = false;
        if (File.Exists(zipPath) && info.Sha256 != null)
        {
            progress.Report(new Step("Checking the copy already on this computer...", null));
            reuse = string.Equals(await Sha256Async(zipPath, ct), info.Sha256, StringComparison.OrdinalIgnoreCase);
            if (reuse) progress.Report(new Step("Already downloaded.", 1));
        }

        if (!reuse)
            await DownloadAsync(ApiBase + "LauncherDownload", zipPath, info.Sha256, progress, ct);

        progress.Report(new Step("Installing...", null));
        Extract(zipPath, InstallRoot, progress, ct);

        if (!File.Exists(LauncherExe))
            throw new InvalidOperationException(
                "The package was downloaded but NoviumLauncher.exe is not in it. Setup has not changed anything else.");

        // Record the installed package checksum so the launcher's auto-updater
        // knows this build is current and does not re-download it on first run.
        if (!string.IsNullOrEmpty(info.Sha256))
            try { File.WriteAllText(Path.Combine(InstallRoot, "launcher.sha256"), info.Sha256); } catch { }

        progress.Report(new Step("Creating shortcuts...", null));
        CreateShortcuts();

        // Point the client's subdomains at the VPS. The client needs several
        // names that have no public A record, so without this it cannot fetch
        // its settings or thumbnails. Keep a copy of the helper next to the
        // launcher so a player can re-run it later. Best-effort: a declined UAC
        // prompt does not fail the install.
        try { File.WriteAllText(Path.Combine(InstallRoot, "fix-novium-dns.ps1"), HostsFix.ScriptText); }
        catch { /* the elevated step below still does the real work */ }

        if (!App.Silent)
        {
            progress.Report(new Step("Configuring network (allow the admin prompt)...", null));
            if (HostsFix.TryApply(out var dnsMessage))
                progress.Report(new Step("Network settings configured.", null));
            else
                progress.Report(new Step("Network step skipped: " + dnsMessage, null));
        }

        progress.Report(new Step("Done.", 1));
    }

    /// <summary>
    /// Any NoviumLauncher.exe running out of the install folder. A launcher
    /// somewhere else on disk is none of setup's business.
    /// </summary>
    public static System.Diagnostics.Process[] RunningLauncherProcesses()
    {
        try
        {
            return System.Diagnostics.Process.GetProcessesByName("NoviumLauncher")
                .Where(p =>
                {
                    try { return p.MainModule?.FileName?.StartsWith(InstallRoot, StringComparison.OrdinalIgnoreCase) == true; }
                    catch { return true; } // unreadable path: assume it is ours and stop
                })
                .ToArray();
        }
        catch
        {
            return Array.Empty<System.Diagnostics.Process>();
        }
    }

    private async Task DownloadAsync(string url, string destination, string? expectedSha,
        IProgress<Step> progress, CancellationToken ct)
    {
        var part = destination + ".part";
        long existing = File.Exists(part) ? new FileInfo(part).Length : 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
            request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existing, null);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

        // An interrupted download only resumes if the server agrees to it.
        if (existing > 0 && response.StatusCode != System.Net.HttpStatusCode.PartialContent)
        {
            existing = 0;
            File.Delete(part);
        }
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Download failed: {(int)response.StatusCode} {response.ReasonPhrase}");

        var total = response.Content.Headers.ContentLength is { } len ? existing + len : (long?)null;

        await using (var input = await response.Content.ReadAsStreamAsync(ct))
        await using (var output = new FileStream(part, existing > 0 ? FileMode.Append : FileMode.Create,
                         FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
        {
            var buffer = new byte[1 << 16];
            long read = existing;
            int n;
            var last = DateTime.MinValue;
            while ((n = await input.ReadAsync(buffer, ct)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                read += n;
                if ((DateTime.UtcNow - last).TotalMilliseconds > 60)
                {
                    var frac = total is > 0 ? (double)read / total.Value : (double?)null;
                    progress.Report(new Step(
                        total is > 0
                            ? $"Downloading - {read / 1048576.0:0.#} MB of {total.Value / 1048576.0:0.#} MB"
                            : $"Downloading - {read / 1048576.0:0.#} MB",
                        frac));
                    last = DateTime.UtcNow;
                }
            }
        }

        if (expectedSha != null)
        {
            progress.Report(new Step("Verifying the download...", null));
            if (!string.Equals(await Sha256Async(part, ct), expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidOperationException(
                    "The download did not match the checksum Novium published, so it was discarded. Please run setup again.");
            }
        }

        if (File.Exists(destination)) File.Delete(destination);
        File.Move(part, destination);
    }

    /// <summary>
    /// Extracts the package over the install folder. Only files inside the
    /// archive are touched, so Versions\ and Studio\ - which can hold tens of
    /// gigabytes of game clients - survive a reinstall untouched.
    /// </summary>
    private static void Extract(string zipPath, string targetDir, IProgress<Step> progress, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var fullTarget = Path.GetFullPath(targetDir);
        var total = archive.Entries.Count;
        var done = 0;

        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(name)) continue;

            var destination = Path.GetFullPath(Path.Combine(fullTarget, name));
            if (!destination.StartsWith(fullTarget + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue; // an entry pointing outside the folder is skipped

            if (name.EndsWith('/'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);

            done++;
            if (done % 5 == 0 || done == total)
                progress.Report(new Step($"Installing - {done} of {total} files", (double)done / total));
        }
    }

    /// <summary>
    /// Start Menu and Desktop shortcuts, made through WScript.Shell so no COM
    /// interop assembly has to be shipped.
    /// </summary>
    private static void CreateShortcuts()
    {
        var startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "Novium");
        Directory.CreateDirectory(startMenu);

        TryMakeShortcut(Path.Combine(startMenu, "Novium Launcher.lnk"));
        TryMakeShortcut(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Novium Launcher.lnk"));
    }

    private static void TryMakeShortcut(string linkPath)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return;
            dynamic link = shell.CreateShortcut(linkPath);
            link.TargetPath = LauncherExe;
            link.WorkingDirectory = InstallRoot;
            link.IconLocation = LauncherExe + ",0";
            link.Description = "Play Novium";
            link.Save();
        }
        catch
        {
            // A shortcut is a convenience. The launcher is installed either
            // way, so a failure here does not fail setup.
        }
    }

    private static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        using var sha = SHA256.Create();
        await using var s = File.OpenRead(path);
        return Convert.ToHexString(await sha.ComputeHashAsync(s, ct)).ToLowerInvariant();
    }
}
