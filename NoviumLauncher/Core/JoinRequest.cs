namespace NoviumLauncher.Core;

/// <summary>
/// A launch handed to the launcher by the website.
///
/// novium.win builds <c>bbclient://join?place=63&amp;ticket=...&amp;year=2016</c>
/// (see services/games.js). The ticket is the person's own .ROBLOSECURITY
/// session, so it is treated as a credential: it is never logged, never shown
/// in the UI, and only ever sent back to novium.win over HTTPS.
///
/// This is the non-RFD path. RFD's single-use launch tickets went through
/// <see cref="RfdLaunch"/>; with RFD rolled back the website hands over a
/// session instead and the client is started from the arguments Novium itself
/// returns from /game/get-join-script.
/// </summary>
public sealed class JoinRequest
{
    public long PlaceId { get; init; }
    public string Ticket { get; init; } = "";
    public int Year { get; init; }

    /// <summary>
    /// Which installed client this join is played with.
    ///
    /// Novium now routes every place to the patched 2021E build - it is the
    /// only client the launcher ships - so every year is played with 2021E.
    /// The year is kept for logging and for the backend's own routing, but it
    /// no longer selects a different client here.
    /// </summary>
    public string ClientVersion => "2021E";

    /// <summary>
    /// Pulls a join out of a launch URL, or returns null when the URL is not
    /// one. Nothing here trusts the input: the place must be a positive number
    /// and the ticket must at least be shaped like the session JWT Novium
    /// issues, so a hand-typed or tampered link is refused before any client
    /// is started.
    /// </summary>
    public static JoinRequest? Parse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        if (!url.StartsWith("bbclient://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("novium://", StringComparison.OrdinalIgnoreCase))
            return null;

        var q = url.IndexOf('?');
        if (q < 0 || q == url.Length - 1) return null;

        long place = 0;
        string ticket = "";
        int year = 0;

        foreach (var part in url[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0 || eq == part.Length - 1) continue;

            var name = part[..eq];
            var value = Uri.UnescapeDataString(part[(eq + 1)..]);

            if (name.Equals("place", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("placeId", StringComparison.OrdinalIgnoreCase))
                long.TryParse(value, out place);
            else if (name.Equals("ticket", StringComparison.OrdinalIgnoreCase))
                ticket = value;
            else if (name.Equals("year", StringComparison.OrdinalIgnoreCase))
                int.TryParse(value, out year);
        }

        if (place <= 0) return null;
        if (!LooksLikeSession(ticket)) return null;

        return new JoinRequest { PlaceId = place, Ticket = ticket, Year = year == 0 ? 2016 : year };
    }

    /// <summary>
    /// A cheap shape check on the session value. This cannot prove the session
    /// is real - only Novium can, and it does when the join arguments are
    /// fetched - but it stops a junk string being carried any further.
    /// </summary>
    private static bool LooksLikeSession(string ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket) || ticket.Length < 20 || ticket.Length > 4096)
            return false;

        // Novium signs sessions as a JWT: three base64url segments.
        var segments = ticket.Split('.');
        if (segments.Length != 3) return false;

        foreach (var s in segments)
        {
            if (s.Length == 0) return false;
            foreach (var ch in s)
            {
                var ok = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z')
                      || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_' || ch == '=';
                if (!ok) return false;
            }
        }

        return true;
    }

    /// <summary>A description safe to write to the log - no ticket in it.</summary>
    public string ToSafeString() => $"place {PlaceId}, year {Year}, client {ClientVersion}";
}

/// <summary>
/// Carries out a <see cref="JoinRequest"/>: signs the API in with the session
/// the website handed over, then starts the client from the arguments Novium
/// returns. The executable is only ever one the
/// <see cref="VersionManager"/> found inside Versions\, so a crafted link
/// cannot point the launcher at an arbitrary program.
/// </summary>
public static class ClassicJoin
{
    public static async Task<LaunchOutcome> PlayAsync(
        NoviumApi api, VersionManager versions, JoinRequest request,
        IProgress<DownloadProgress>? progress = null, CancellationToken ct = default)
    {
        Log.Info("join request: " + request.ToSafeString());

        api.SetSessionToken(request.Ticket);

        // The launcher is a bootstrapper: if the client is not on disk yet it
        // is downloaded now, with progress shown on the loading bar, rather
        // than sending the player back to a separate install step.
        try
        {
            await versions.EnsureInstalledAsync(request.ClientVersion, progress, ct);
        }
        catch (OperationCanceledException)
        {
            return new LaunchOutcome { Started = false, Message = "Download cancelled." };
        }
        catch (Exception e)
        {
            Log.Error("client install failed", e);
            return new LaunchOutcome
            {
                Started = false,
                Message = $"Could not download the {request.ClientVersion} client: {e.Message}",
            };
        }

        var launcher = new GameLauncher(api, versions);
        var result = await launcher.LaunchPlaceAsync(request.ClientVersion, request.PlaceId, ct);

        return new LaunchOutcome
        {
            Started = result.Started,
            Message = result.Started
                ? $"Joining place {request.PlaceId}."
                : result.Message,
        };
    }
}
