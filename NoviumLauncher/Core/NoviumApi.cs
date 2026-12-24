using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NoviumLauncher.Core;

public sealed class NoviumApiException : Exception
{
    public int StatusCode { get; }
    public NoviumApiException(int status, string message) : base(message) => StatusCode = status;
}

public sealed class LauncherPackageInfo
{
    [JsonPropertyName("available")] public bool Available { get; set; }
    [JsonPropertyName("fileName")] public string? FileName { get; set; }
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("url")] public string? Url { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

public sealed class ClientVersionInfo
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("fileName")] public string FileName { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
    [JsonPropertyName("url")] public string Url { get; set; } = "";
}

internal sealed class ListWrapper<T>
{
    [JsonPropertyName("data")] public List<T> Data { get; set; } = new();
}

public sealed class NoviumUser
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
    public bool IsStaff { get; set; }
}

/// <summary>What /api/v1/GetUserData answers with.</summary>
internal sealed class UserDataResponse
{
    [JsonPropertyName("authenticated")] public bool Authenticated { get; set; }
    [JsonPropertyName("userId")] public long UserId { get; set; }
    [JsonPropertyName("username")] public string? Username { get; set; }
    [JsonPropertyName("displayName")] public string? DisplayName { get; set; }
    [JsonPropertyName("isStaff")] public bool IsStaff { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}

/// <summary>
/// Talks to Novium.
///
/// Two hosts are involved and they are deliberately kept apart:
///   api.novium.win  - launcher and client downloads
///   novium.win      - accounts, sessions and game joining
///
/// The session cookie is held in a CookieContainer rather than being passed
/// around as a string, so it is attached automatically and never ends up in a
/// URL or a log line.
/// </summary>
public sealed class NoviumApi : IDisposable
{
    public const string ApiBase = "https://api.novium.win/api/v1/";
    public const string SiteBase = "https://novium.win";
    public const string SessionCookieName = ".ROBLOSECURITY";

    private readonly SocketsHttpHandler handler;
    private readonly HttpClient http;
    private static readonly JsonSerializerOptions json = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public CookieContainer Cookies { get; }

    public NoviumApi()
    {
        Cookies = new CookieContainer();
        handler = new SocketsHttpHandler
        {
            CookieContainer = Cookies,
            UseCookies = true,
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            // novium.win and several subdomains publish a dead AAAA (IPv6)
            // record (2603:...) with no reachable host behind it. Left alone,
            // HttpClient tries IPv6 first and stalls until it times out - which
            // looked like "novium.win:443 did not respond". Every connection is
            // pinned to IPv4 so the launcher works regardless of the DNS mess.
            ConnectCallback = Ipv4ConnectAsync,
        };
        http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        // The site's guard middleware returns a vague 500 to any request that
        // arrives without a User-Agent, so always send one.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NoviumLauncher/1.0 (Windows)");
    }

    /// <summary>
    /// Opens a connection over IPv4 only. Used as the handler's ConnectCallback
    /// so the launcher never attempts the dead IPv6 addresses novium.win's DNS
    /// still hands out.
    /// </summary>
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

    public HttpClient Raw => http;

    /// <summary>The current session value, or null when signed out.</summary>
    public string? SessionToken
    {
        get
        {
            var c = Cookies.GetCookies(new Uri(SiteBase))[SessionCookieName];
            return string.IsNullOrEmpty(c?.Value) ? null : c.Value;
        }
    }

    public void SetSessionToken(string token)
    {
        Cookies.Add(new Uri(SiteBase), new Cookie(SessionCookieName, token)
        {
            Domain = new Uri(SiteBase).Host,
            Path = "/",
        });
    }

    public void ClearSession()
    {
        var c = Cookies.GetCookies(new Uri(SiteBase))[SessionCookieName];
        if (c != null) c.Expired = true;
    }

    // ---------------------------------------------------------------- downloads

    public async Task<LauncherPackageInfo> GetLauncherPackageAsync(CancellationToken ct = default)
    {
        var r = await http.GetAsync(ApiBase + "LauncherVersion", ct);
        await ThrowIfBad(r);
        return await r.Content.ReadFromJsonAsync<LauncherPackageInfo>(json, ct)
               ?? new LauncherPackageInfo { Available = false, Message = "Empty response." };
    }

    public async Task<List<ClientVersionInfo>> GetClientVersionsAsync(CancellationToken ct = default)
    {
        var r = await http.GetAsync(ApiBase + "ClientVersions", ct);
        await ThrowIfBad(r);
        var wrapped = await r.Content.ReadFromJsonAsync<ListWrapper<ClientVersionInfo>>(json, ct);
        return wrapped?.Data ?? new List<ClientVersionInfo>();
    }

    public async Task<List<ClientVersionInfo>> GetStudioVersionsAsync(CancellationToken ct = default)
    {
        var r = await http.GetAsync(ApiBase + "StudioVersions", ct);
        await ThrowIfBad(r);
        var wrapped = await r.Content.ReadFromJsonAsync<ListWrapper<ClientVersionInfo>>(json, ct);
        return wrapped?.Data ?? new List<ClientVersionInfo>();
    }

    public static string ClientDownloadUrl(string version) =>
        $"{ApiBase}ClientDownload/{version}/{version}.zip";

    public static string StudioDownloadUrl(string version) =>
        $"{ApiBase}StudioDownload/{version}/{version}.zip";

    // ----------------------------------------------------------------- accounts

    /// <summary>
    /// Asks Novium who this launcher is signed in as.
    ///
    /// There is no sign-in screen and no password: the launcher sends whatever
    /// session it holds and takes the website's answer as the truth. "Not
    /// signed in" is a normal answer, not an error - downloads still work.
    /// </summary>
    public async Task<NoviumUser?> GetUserDataAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await http.GetAsync(ApiBase + "GetUserData", ct);
            if (!r.IsSuccessStatusCode)
            {
                Log.Warn($"GetUserData returned {(int)r.StatusCode}");
                return null;
            }

            var data = await r.Content.ReadFromJsonAsync<UserDataResponse>(json, ct);
            if (data == null || !data.Authenticated)
            {
                if (data?.Message != null) Log.Info("GetUserData: " + data.Message);
                return null;
            }

            Log.Info($"signed in as {data.Username} (#{data.UserId})");
            return new NoviumUser
            {
                Id = data.UserId,
                Name = data.Username,
                DisplayName = data.DisplayName ?? data.Username,
                IsStaff = data.IsStaff,
            };
        }
        catch (Exception e)
        {
            Log.Warn("GetUserData failed: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Confirms the stored session is still good. Returns null when it has
    /// expired or been revoked, which the UI treats as "signed out".
    /// </summary>
    public async Task<NoviumUser?> GetAuthenticatedUserAsync(CancellationToken ct = default)
    {
        if (SessionToken == null) return null;
        var r = await http.GetAsync(SiteBase + "/apisite/users/v1/users/authenticated", ct);
        if (r.StatusCode == HttpStatusCode.Unauthorized || r.StatusCode == HttpStatusCode.Forbidden)
        {
            Log.Info("stored session is no longer valid");
            return null;
        }
        if (!r.IsSuccessStatusCode) return null;
        return await r.Content.ReadFromJsonAsync<NoviumUser>(json, ct);
    }

    /// <summary>
    /// Asks the site for the exact command line to start a place with. The
    /// server owns this format, so the launcher does not have to guess at the
    /// authentication URL or build a ticket itself.
    /// </summary>
    public async Task<string> GetJoinArgumentsAsync(long placeId, CancellationToken ct = default)
    {
        if (SessionToken == null)
            throw new NoviumApiException(401, "You need to be signed in to play.");

        var r = await http.GetAsync($"{SiteBase}/game/get-join-script?placeId={placeId}", ct);
        if (r.StatusCode == HttpStatusCode.Unauthorized)
            throw new NoviumApiException(401, "Your Novium session has expired. Please sign in again.");
        if (r.StatusCode == HttpStatusCode.BadRequest)
            throw new NoviumApiException(400, await ReadErrorMessage(r, "That place cannot be joined right now."));
        await ThrowIfBad(r);

        var args = (await r.Content.ReadAsStringAsync(ct)).Trim();
        if (string.IsNullOrWhiteSpace(args))
            throw new NoviumApiException(500, "Novium returned no launch arguments for that place.");
        return args;
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<string> ReadErrorMessage(HttpResponseMessage r, string fallback)
    {
        try
        {
            var body = await r.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(body)) return fallback;
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("errors", out var errs) && errs.GetArrayLength() > 0 &&
                errs[0].TryGetProperty("message", out var m))
                return m.GetString() ?? fallback;
            if (doc.RootElement.TryGetProperty("message", out var msg))
                return msg.GetString() ?? fallback;
            return fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static async Task ThrowIfBad(HttpResponseMessage r)
    {
        if (r.IsSuccessStatusCode) return;
        var msg = await ReadErrorMessage(r, $"Novium returned {(int)r.StatusCode} {r.ReasonPhrase}.");
        throw new NoviumApiException((int)r.StatusCode, msg);
    }

    /// <summary>
    /// Whether the RFD game server is up, as Novium itself sees it. The
    /// launcher shows this rather than probing the game port directly, so a
    /// blocked port and a stopped server do not look the same.
    /// </summary>
    public async Task<RfdStatus?> GetRfdStatusAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await http.GetAsync(ApiBase + "rfd/status", ct);
            if (!r.IsSuccessStatusCode)
            {
                Log.Warn($"rfd/status returned {(int)r.StatusCode}");
                return null;
            }
            return await r.Content.ReadFromJsonAsync<RfdStatus>(json, ct);
        }
        catch (Exception e)
        {
            Log.Warn("rfd/status failed: " + e.Message);
            return null;
        }
    }

    /// <summary>
    /// Trades a launch ticket from the website for a user code and the
    /// connection details. The ticket is single-use: Novium consumes it here,
    /// so this is called once per launch and never retried blindly.
    /// </summary>
    public async Task<RedeemResult> RedeemTicketAsync(string ticket, CancellationToken ct = default)
    {
        var body = new StringContent(
            JsonSerializer.Serialize(new { ticket }),
            Encoding.UTF8, "application/json");

        using var r = await http.PostAsync(ApiBase + "launcher/redeem", body, ct);
        var text = await r.Content.ReadAsStringAsync(ct);

        if (!r.IsSuccessStatusCode)
        {
            var message = "Novium would not accept this launch request.";
            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("message", out var m))
                    message = m.GetString() ?? message;
            }
            catch { /* keep the generic message */ }

            // Deliberately no ticket in the log: it is a credential.
            Log.Warn($"redeem refused ({(int)r.StatusCode}): {message}");
            return new RedeemResult { Ok = false, Message = message };
        }

        var result = JsonSerializer.Deserialize<RedeemResult>(text, json);
        if (result == null || !result.Ok || string.IsNullOrEmpty(result.UserCode))
            return new RedeemResult { Ok = false, Message = "Novium sent back an unusable launch response." };

        Log.Info($"launch approved for {result.Username} (#{result.UserId}) on {result.RccHost}:{result.RccPort}");
        return result;
    }

    public void Dispose()
    {
        http.Dispose();
        handler.Dispose();
    }
}

/// <summary>What /api/v1/rfd/status answers with.</summary>
public sealed class RfdStatus
{
    [JsonPropertyName("online")] public bool Online { get; set; }
    [JsonPropertyName("webListening")] public bool WebListening { get; set; }
    [JsonPropertyName("rccListening")] public bool RccListening { get; set; }
    [JsonPropertyName("host")] public string? Host { get; set; }
    [JsonPropertyName("port")] public int Port { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
}

/// <summary>What /api/v1/launcher/redeem answers with.</summary>
public sealed class RedeemResult
{
    [JsonPropertyName("ok")] public bool Ok { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("userCode")] public string? UserCode { get; set; }
    [JsonPropertyName("userId")] public long UserId { get; set; }
    [JsonPropertyName("username")] public string? Username { get; set; }
    [JsonPropertyName("rccHost")] public string? RccHost { get; set; }
    [JsonPropertyName("rccPort")] public int RccPort { get; set; }
    [JsonPropertyName("webHost")] public string? WebHost { get; set; }
    [JsonPropertyName("webPort")] public int WebPort { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
}
