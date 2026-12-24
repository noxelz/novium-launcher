using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NoviumLauncher.Core;

public sealed class LaunchOutcome
{
    public bool Started { get; init; }
    public string Message { get; init; } = "";
    public string? Username { get; init; }
}

/// <summary>
/// Starts the 2021E player through RFD.
///
/// Two rules shape this class. The player is only ever started from an RFD
/// installation the launcher has verified on disk, so there is no path for a
/// crafted launch request to run some other program. And the arguments are
/// passed as a list, never pasted into a command line, so a value coming off
/// the network cannot become an extra argument.
/// </summary>
public static class RfdLaunch
{
    /// <summary>
    /// A hostname Novium is allowed to send us. Anything that is not a plain
    /// host or IP is refused rather than handed to a process.
    /// </summary>
    private static readonly Regex SafeHost =
        new(@"^[A-Za-z0-9](?:[A-Za-z0-9\-\.]{0,251}[A-Za-z0-9])?$", RegexOptions.Compiled);

    /// <summary>
    /// Redeems a ticket and starts the player. The ticket is consumed by this
    /// call, so a failure after redeeming means the player must ask the website
    /// for a new one - which is the point of a single-use ticket.
    /// </summary>
    public static async Task<LaunchOutcome> PlayAsync(
        NoviumApi api, string ticket, CancellationToken ct = default)
    {
        var install = RfdInstall.Locate(Settings.Current.RfdRoot);
        if (!install.HasExecutable)
        {
            return new LaunchOutcome
            {
                Started = false,
                Message = "RFD was not found. Install it, then set its folder in the launcher.",
            };
        }
        if (!install.HasPlayer)
        {
            return new LaunchOutcome
            {
                Started = false,
                Message = $"The {RfdInstall.Version} player files are missing from {install.RootDirectory}.",
            };
        }

        var redeemed = await api.RedeemTicketAsync(ticket, ct);
        if (!redeemed.Ok || string.IsNullOrEmpty(redeemed.UserCode))
        {
            return new LaunchOutcome
            {
                Started = false,
                Message = redeemed.Message ?? "Novium would not approve this launch.",
            };
        }

        var host = redeemed.RccHost;
        if (string.IsNullOrWhiteSpace(host) || !SafeHost.IsMatch(host))
            return new LaunchOutcome { Started = false, Message = "Novium sent an unusable server address." };

        var webHost = string.IsNullOrWhiteSpace(redeemed.WebHost) ? host : redeemed.WebHost!;
        if (!SafeHost.IsMatch(webHost))
            return new LaunchOutcome { Started = false, Message = "Novium sent an unusable server address." };

        if (!IsPort(redeemed.RccPort) || !IsPort(redeemed.WebPort))
            return new LaunchOutcome { Started = false, Message = "Novium sent an unusable server port." };

        var psi = new ProcessStartInfo
        {
            FileName = install.Executable,
            WorkingDirectory = install.RootDirectory,
            UseShellExecute = false,
        };

        // ArgumentList quotes each value separately; nothing is concatenated,
        // so a hostile value stays one argument instead of becoming several.
        psi.ArgumentList.Add("player");
        psi.ArgumentList.Add("--rcc_host"); psi.ArgumentList.Add(host!);
        psi.ArgumentList.Add("--rcc_port"); psi.ArgumentList.Add(redeemed.RccPort.ToString());
        psi.ArgumentList.Add("--web_host"); psi.ArgumentList.Add(webHost);
        psi.ArgumentList.Add("--web_port"); psi.ArgumentList.Add(redeemed.WebPort.ToString());
        psi.ArgumentList.Add("--user_code"); psi.ArgumentList.Add(redeemed.UserCode!);
        // The player files are already installed; never fetch more.
        psi.ArgumentList.Add("--skip_download");

        // The user code is a credential, so the logged line is built by hand
        // with it left out rather than by dumping the argument list.
        Log.Info($"starting player -> {host}:{redeemed.RccPort} (web {webHost}:{redeemed.WebPort}), user code redacted");

        try
        {
            var proc = Process.Start(psi);
            if (proc == null)
                return new LaunchOutcome { Started = false, Message = "The player did not start." };

            // A player that dies immediately is a failure worth reporting now,
            // rather than leaving the window saying "playing".
            await Task.Delay(2500, ct);
            if (proc.HasExited && proc.ExitCode != 0)
            {
                Log.Warn($"player exited straight away with code {proc.ExitCode}");
                return new LaunchOutcome
                {
                    Started = false,
                    Message = $"The player closed immediately (exit code {proc.ExitCode}). See the log for details.",
                };
            }

            return new LaunchOutcome
            {
                Started = true,
                Username = redeemed.Username,
                Message = $"Playing as {redeemed.Username}.",
            };
        }
        catch (Exception e)
        {
            Log.Error("could not start the player", e);
            return new LaunchOutcome { Started = false, Message = "Could not start the player: " + e.Message };
        }
    }

    private static bool IsPort(int p) => p > 0 && p <= 65535;

    /// <summary>
    /// Pulls the ticket out of a novium://play?ticket=... URL.
    /// Returns null for anything that is not one of ours.
    /// </summary>
    public static string? ParseTicket(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("novium://", StringComparison.OrdinalIgnoreCase)) return null;

        var query = url[("novium://".Length)..];
        var mark = query.IndexOf('?');
        if (mark >= 0) query = query[(mark + 1)..];
        query = query.TrimEnd('/');

        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (!part[..eq].Equals("ticket", StringComparison.OrdinalIgnoreCase)) continue;

            var value = Uri.UnescapeDataString(part[(eq + 1)..]).Trim();

            // Novium issues 32 random bytes as url-safe base64, which is always
            // 43 characters. Holding the shape to roughly that throws out
            // anything that merely survived the character check - a one-letter
            // leftover from a malformed URL, or a value shaped like a command
            // line switch. The launcher never pastes this into a command line,
            // but refusing switch-shaped input costs nothing and removes the
            // question entirely.
            if (value.Length is < 32 or > 64) return null;
            if (value[0] == '-') return null;

            foreach (var c in value)
            {
                var ok = c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_';
                if (!ok) return null;
            }
            return value;
        }
        return null;
    }
}
