using System.Diagnostics;

namespace NoviumLauncher.Core;

public sealed record LaunchResult(bool Started, int? ProcessId, string Message);

/// <summary>
/// Starts the game client.
///
/// The arguments come from Novium itself, are parsed into a
/// <see cref="ClientArguments"/> so they can be validated, and only then is
/// the process started. The ticket inside them is never logged.
/// </summary>
public sealed class GameLauncher
{
    private readonly NoviumApi api;
    private readonly VersionManager versions;

    public GameLauncher(NoviumApi api, VersionManager versions)
    {
        this.api = api;
        this.versions = versions;
    }

    /// <summary>
    /// Joins a place with the given client version. The caller is expected to
    /// have installed the version already.
    /// </summary>
    public async Task<LaunchResult> LaunchPlaceAsync(string version, long placeId, CancellationToken ct = default)
    {
        var installed = versions.Inspect(version);
        if (!installed.IsInstalled)
            return new LaunchResult(false, null, $"The {version} client is not installed yet.");

        string serverArgs;
        try
        {
            serverArgs = await api.GetJoinArgumentsAsync(placeId, ct);
        }
        catch (NoviumApiException e)
        {
            return new LaunchResult(false, null, e.Message);
        }

        var args = ClientArguments.FromServerString(serverArgs);
        args.PlaceId ??= placeId;
        args.Play = true;

        // The client reads its assets relative to its own folder; be explicit.
        var contentDir = Path.Combine(installed.Directory, "content");
        if (Directory.Exists(contentDir)) args.ContentDirectory = contentDir;

        var problem = args.Validate();
        if (problem != null)
        {
            Log.Error("refusing to launch: " + problem);
            return new LaunchResult(false, null, problem);
        }

        return StartProcess(installed, args);
    }

    /// <summary>
    /// Starts the client in application mode, with no place to join. Used by
    /// the "open the client" path rather than by Play.
    /// </summary>
    public LaunchResult LaunchApp(string version)
    {
        var installed = versions.Inspect(version);
        if (!installed.IsInstalled)
            return new LaunchResult(false, null, $"The {version} client is not installed yet.");

        var args = new ClientArguments { App = true };
        var contentDir = Path.Combine(installed.Directory, "content");
        if (Directory.Exists(contentDir)) args.ContentDirectory = contentDir;

        var problem = args.Validate();
        if (problem != null) return new LaunchResult(false, null, problem);

        return StartProcess(installed, args);
    }

    private static LaunchResult StartProcess(InstalledVersion installed, ClientArguments args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = installed.ExecutablePath,
            Arguments = args.ToString(),
            WorkingDirectory = installed.Directory,
            UseShellExecute = false,
        };

        Log.Info($"starting {installed.ExecutablePath} {args.ToSafeString()}");

        try
        {
            var proc = Process.Start(psi);
            if (proc == null)
                return new LaunchResult(false, null, "Windows did not start the client process.");

            // A client that dies instantly usually means a missing dependency
            // or a bad argument. Give it a moment and check, so the player
            // gets a real message instead of a window that never appears.
            if (proc.WaitForExit(2500))
            {
                var code = proc.ExitCode;
                Log.Error($"client exited immediately with code {code}");
                return new LaunchResult(false, null,
                    $"The client started and closed straight away (exit code {code}). " +
                    "The installation may be incomplete - try reinstalling this version.");
            }

            Log.Info($"client is running (pid {proc.Id})");
            return new LaunchResult(true, proc.Id, "The client is running.");
        }
        catch (Exception e)
        {
            Log.Error("could not start the client", e);
            return new LaunchResult(false, null, "Could not start the client: " + e.Message);
        }
    }

    /// <summary>
    /// Parses the website's handoff URL, e.g.
    ///   novium://placeId=1818&amp;version=2015&amp;ticket=...
    /// The ticket is the Novium session, so it is carried out of here but never
    /// logged. Returns null when the URL is not one of ours.
    /// </summary>
    public static (string Version, long PlaceId, string? Ticket)? ParseLaunchUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        const string scheme = "novium://";
        if (!url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return null;

        var query = url[scheme.Length..].TrimStart('/');
        long placeId = 0;
        var version = "2021E";
        string? ticket = null;
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var bits = pair.Split('=', 2);
            if (bits.Length != 2) continue;
            var key = Uri.UnescapeDataString(bits[0]);
            var value = Uri.UnescapeDataString(bits[1]);
            if (key.Equals("placeId", StringComparison.OrdinalIgnoreCase)) long.TryParse(value, out placeId);
            else if (key.Equals("version", StringComparison.OrdinalIgnoreCase)) version = value;
            else if (key.Equals("ticket", StringComparison.OrdinalIgnoreCase) && value.Length > 0) ticket = value;
        }
        return placeId > 0 ? (version, placeId, ticket) : null;
    }
}
