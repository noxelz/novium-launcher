using System.Diagnostics;
using System.Text;

namespace NoviumInstaller;

/// <summary>
/// Points the 2021E client's per-service subdomains at the Novium VPS by
/// writing a block to the Windows hosts file.
///
/// The client builds hostnames like <c>clientsettingscdn.novium.win</c> and
/// <c>thumbnails.novium.win</c> itself. Several of those have no public IPv4
/// record - only a dead wildcard AAAA - so without this the client cannot
/// fetch its settings (it fails with "HttpError: DnsResolve" before opening a
/// socket) and in-game headshots never load. The real cure is a wildcard A
/// record at the DNS provider; until that exists this is what makes the client
/// work on an ordinary PC.
///
/// Writing the hosts file needs administrator rights, and the installer itself
/// runs per-user, so this one step self-elevates with a single UAC prompt. It
/// is best-effort: a declined prompt or any error is reported and setup still
/// finishes.
/// </summary>
public static class HostsFix
{
    public const string ServerIp = "74.208.62.108";

    /// <summary>
    /// Every host the client may contact. Mirrors the server's own hosts file.
    /// Kept explicit rather than a wildcard because the hosts file has no
    /// wildcard support.
    /// </summary>
    private static readonly string[] Names =
    {
        "novium.win", "www.novium.win", "assetgame.novium.win", "assetdelivery.novium.win",
        "sapi.novium.win", "chat.novium.win", "presence.novium.win", "ecs.novium.win",
        "test.public.ecs.novium.win", "logging.service.novium.win", "clientsettings.novium.win",
        "clientsettingscdn.novium.win", "api.novium.win", "apis.novium.win", "groups.novium.win",
        "textfilter.novium.win", "moderation.novium.win", "inventory.novium.win", "games.novium.win",
        "economy.novium.win", "friends.novium.win", "users.novium.win", "avatar.novium.win",
        "develop.novium.win", "gamepersistence.novium.win", "gamejoin.novium.win",
        "thumbnails.novium.win", "catalog.novium.win", "points.novium.win", "badges.novium.win",
        "contacts.novium.win", "accountsettings.novium.win", "auth.novium.win", "trades.novium.win",
        "notifications.novium.win", "realtime.novium.win", "gamejoinalt.novium.win",
        // Studio publish / telemetry / toolbox hosts. These have a stale public
        // A record (74.208.226.211) that serves nothing, so Studio's publish
        // ("Data/Upload.ashx" on data.*) and toolbox fail with SslConnectFail
        // without this. data.* is the one that matters for uploading places.
        "data.novium.win", "ecsv2.novium.win", "itemconfiguration.novium.win",
    };

    /// <summary>The idempotent PowerShell that does the write, also dropped on
    /// disk so a player can re-run it by hand.</summary>
    public static string ScriptText => BuildScript();

    /// <summary>
    /// Applies the hosts block via an elevated helper. Returns true when it
    /// ran and succeeded; false (with a reason) when it was declined or failed.
    /// Never throws.
    /// </summary>
    public static bool TryApply(out string message)
    {
        string path;
        try
        {
            path = Path.Combine(Path.GetTempPath(), "novium-dns-fix.ps1");
            File.WriteAllText(path, ScriptText, new UTF8Encoding(false));
        }
        catch (Exception e)
        {
            message = "Could not write the DNS helper: " + e.Message;
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{path}\"",
                UseShellExecute = true,
                Verb = "runas", // the UAC prompt happens here
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };

            using var proc = Process.Start(psi);
            if (proc == null) { message = "Could not start the DNS helper."; return false; }

            if (!proc.WaitForExit(30000))
            {
                try { proc.Kill(); } catch { /* best effort */ }
                message = "The DNS helper did not finish in time.";
                return false;
            }

            if (proc.ExitCode == 0) { message = "Network settings configured."; return true; }
            message = $"The DNS helper exited with code {proc.ExitCode}.";
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // 1223: the user dismissed the elevation prompt. Not fatal.
            message = "Skipped - administrator permission was not granted.";
            return false;
        }
        catch (Exception e)
        {
            message = "DNS step failed: " + e.Message;
            return false;
        }
    }

    private static string BuildScript()
    {
        var names = string.Join(",", Names.Select(n => "'" + n + "'"));
        var sb = new StringBuilder();
        sb.AppendLine("# Novium Launcher: point the 2021E client's subdomains at the VPS.");
        sb.AppendLine("# Idempotent - it replaces its own block. Re-run as Administrator any time.");
        sb.AppendLine("$ip    = '" + ServerIp + "'");
        sb.AppendLine("$hosts = \"$env:WINDIR\\System32\\drivers\\etc\\hosts\"");
        sb.AppendLine("$begin = '# >>> novium (added by Novium Launcher) >>>'");
        sb.AppendLine("$end   = '# <<< novium <<<'");
        sb.AppendLine("$names = @(" + names + ")");
        sb.AppendLine("if (-not (Test-Path $hosts)) { exit 1 }");
        sb.AppendLine("$backup = \"$hosts.before-novium\"");
        sb.AppendLine("if (-not (Test-Path $backup)) { Copy-Item $hosts $backup -Force }");
        sb.AppendLine("$lines = [System.IO.File]::ReadAllLines($hosts)");
        sb.AppendLine("$kept = New-Object System.Collections.Generic.List[string]");
        sb.AppendLine("$in = $false");
        sb.AppendLine("foreach ($l in $lines) {");
        sb.AppendLine("  if ($l.Trim() -eq $begin) { $in = $true; continue }");
        sb.AppendLine("  if ($l.Trim() -eq $end)   { $in = $false; continue }");
        sb.AppendLine("  if (-not $in) { $kept.Add($l) } }");
        sb.AppendLine("$kept.Add($begin)");
        sb.AppendLine("foreach ($n in $names) { $kept.Add(('{0} {1}' -f $ip, $n)) }");
        sb.AppendLine("$kept.Add($end)");
        sb.AppendLine("[System.IO.File]::WriteAllLines($hosts, $kept)");
        sb.AppendLine("ipconfig /flushdns | Out-Null");
        sb.AppendLine("exit 0");
        return sb.ToString();
    }
}
