using System.IO.Compression;
using System.Net;
using NoviumLauncher.Core;

namespace NoviumLauncher.Tests;

internal static class Program
{
    private static int failures;

    private static void Check(string name, bool condition, string? detail = null)
    {
        Console.WriteLine($"[{(condition ? "PASS" : "FAIL")}] {name}" + (detail != null ? $" - {detail}" : ""));
        if (!condition) failures++;
    }

    private static async Task<int> Main()
    {
        Console.WriteLine("=== client arguments ===");
        ArgumentTests();

        Console.WriteLine();
        Console.WriteLine("=== log scrubbing ===");
        ScrubTests();

        Console.WriteLine();
        Console.WriteLine("=== launch urls ===");
        LaunchUrlTests();

        Console.WriteLine();
        Console.WriteLine("=== website join requests ===");
        JoinRequestTests();

        Console.WriteLine();
        Console.WriteLine("=== zip extraction ===");
        ExtractionTests();

        Console.WriteLine();
        Console.WriteLine("=== rfd launch tickets ===");
        TicketTests();

        Console.WriteLine();
        Console.WriteLine("=== rfd install detection ===");
        InstallTests();

        Console.WriteLine();
        Console.WriteLine("=== live api ===");
        await ApiTests();

        Console.WriteLine();
        Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static void ArgumentTests()
    {
        // Exactly what Roblox.Website's /game/get-join-script returns.
        const string ticket = "_|WARNING:-DO-NOT-SHARE-THIS.--Sharing-this-will-allow|_SECRETVALUE123";
        var serverArgs =
            $"-a \"https://novium.win/Login/Negotiate.ashx\" " +
            $"-j \"https://novium.win/game/PlaceLauncher.ashx?placeid=1818&ticket={ticket}&2015=true\" " +
            $"-t \"{ticket}\"";

        var a = ClientArguments.FromServerString(serverArgs);
        Check("auth url parsed", a.AuthenticationUrl == "https://novium.win/Login/Negotiate.ashx", a.AuthenticationUrl);
        Check("ticket parsed", a.AuthenticationTicket == ticket);
        Check("join url parsed", a.JoinScriptUrl?.Contains("placeid=1818") == true, a.JoinScriptUrl);
        Check("play mode set", a.Play);
        Check("validates", a.Validate() == null, a.Validate());

        var rebuilt = a.ToString();
        Check("rebuilt keeps -a", rebuilt.Contains("-a \"https://novium.win/Login/Negotiate.ashx\""));
        Check("rebuilt keeps -t", rebuilt.Contains($"-t \"{ticket}\""));
        Check("rebuilt keeps -j", rebuilt.Contains("-j \""));

        var safe = a.ToSafeString();
        Check("safe form hides the ticket", !safe.Contains("SECRETVALUE123"), safe.Length > 200 ? safe[..200] : safe);
        Check("safe form still shows -t", safe.Contains("-t \"<redacted>\""));
        Check("safe form hides the ticket in the join url", safe.Contains("ticket=<redacted>"), safe);

        // A play launch missing its ticket must be refused before the client starts.
        var missing = new ClientArguments { Play = true, JoinScriptUrl = "https://x", AuthenticationUrl = "https://y" };
        Check("missing ticket refused", missing.Validate() != null, missing.Validate());

        var both = new ClientArguments { Play = true, App = true, JoinScriptUrl = "https://x",
            AuthenticationUrl = "https://y", AuthenticationTicket = "z" };
        Check("play+app refused", both.Validate() != null, both.Validate());

        var appOnly = new ClientArguments { App = true };
        Check("app alone validates", appOnly.Validate() == null);
        Check("app emits --app", appOnly.ToString().Contains("--app"));

        // Quoted values containing spaces must survive tokenizing.
        var toks = ClientArguments.Tokenize("-c \"C:\\Program Files\\x\" --id 5");
        Check("tokenizer keeps quoted spaces", toks.Count == 4 && toks[1] == @"C:\Program Files\x",
            string.Join("|", toks));

        var full = new ClientArguments
        {
            Play = true, Fast = true,
            AuthenticationUrl = "https://a", AuthenticationTicket = "t", JoinScriptUrl = "https://j",
            PlaceId = 7, ContentDirectory = null, GlobalBasicSettingsPath = "C:\\gs.xml",
            BrowserTrackerId = "123", WaitEvent = "evt", ApiFile = "api.txt", CrashDump = "d.dmp",
            UserName = "nox",
        };
        var s = full.ToString();
        foreach (var flag in new[] { "--play", "--fast", "-a ", "-t ", "-j ", "--id 7", "-g ", "-b ", "-w ", "--API ", "-d ", "--userName " })
            Check($"emits {flag.Trim()}", s.Contains(flag), s);
    }

    private static void ScrubTests()
    {
        const string cookie = "_|WARNING:-DO-NOT-SHARE-THIS.--Sharing-this-will-allow|_SECRETVALUE123";

        foreach (var (name, input) in new (string, string)[]
        {
            ("query ticket", $"GET /game/PlaceLauncher.ashx?placeid=1&ticket={cookie}&2015=true"),
            ("-t argument", $"starting client -t \"{cookie}\" --play"),
            ("long -t form", $"--authenticationTicket \"{cookie}\""),
            ("passWord flag", "client --passWord hunter2 --userName nox"),
            ("passWord equals", "client --passWord=\"hunter2\""),
            ("password query", "POST /v2/login?password=hunter2"),
            ("roblosecurity cookie", $"Cookie: .ROBLOSECURITY={cookie}; path=/"),
            ("bare cookie in prose", $"session is {cookie} right now"),
            ("key at the very end", $"ticket={cookie}"),
        })
        {
            var scrubbed = Log.Scrub(input);
            var leaked = scrubbed.Contains("SECRETVALUE123") || scrubbed.Contains("hunter2");
            Check($"scrub: {name}", !leaked, scrubbed);
        }

        Check("scrub keeps ordinary text", Log.Scrub("installed client 2015") == "installed client 2015");
        Check("scrub handles empty", Log.Scrub("") == "");
    }

    private static void JoinRequestTests()
    {
        // A plausible session: three base64url segments, like the JWT Novium
        // signs. Not a real one - nothing here talks to the network.
        const string session = "eyJhbGciOiJIUzUxMiJ9.eyJzZXNzaW9uSWQiOiJhYmMiLCJjcmVhdGVkQXQiOjF9.c2lnbmF0dXJldmFsdWVoZXJlMTIzNA";

        var real = JoinRequest.Parse($"bbclient://join?place=63&ticket={session}&year=2016");
        Check("website bbclient:// url is accepted", real != null);
        Check("place is read", real?.PlaceId == 63, real?.PlaceId.ToString());
        Check("year is read", real?.Year == 2016, real?.Year.ToString());
        Check("2016 plays on the 2021E client", real?.ClientVersion == "2021E", real?.ClientVersion);
        Check("ticket is not in the safe string",
            real != null && !real.ToSafeString().Contains(session), real?.ToSafeString());

        var y2015 = JoinRequest.Parse($"bbclient://join?place=18&ticket={session}&year=2015");
        Check("every year plays on the 2021E client", y2015?.ClientVersion == "2021E", y2015?.ClientVersion);

        var noYear = JoinRequest.Parse($"bbclient://join?place=7&ticket={session}");
        Check("a missing year defaults to 2016", noYear?.Year == 2016, noYear?.Year.ToString());

        var encoded = JoinRequest.Parse($"bbclient://join?place=63&ticket={Uri.EscapeDataString(session)}&year=2016");
        Check("a percent-encoded ticket is decoded", encoded?.Ticket == session);

        Check("novium:// is still accepted",
            JoinRequest.Parse($"novium://join?place=63&ticket={session}") != null);

        // Refusals - each of these must not produce a launch.
        Check("another scheme is refused",
            JoinRequest.Parse($"hexium://join?place=63&ticket={session}") == null);
        Check("no query is refused", JoinRequest.Parse("bbclient://join") == null);
        Check("a missing place is refused",
            JoinRequest.Parse($"bbclient://join?ticket={session}") == null);
        Check("place 0 is refused",
            JoinRequest.Parse($"bbclient://join?place=0&ticket={session}") == null);
        Check("a negative place is refused",
            JoinRequest.Parse($"bbclient://join?place=-5&ticket={session}") == null);
        Check("a non-numeric place is refused",
            JoinRequest.Parse($"bbclient://join?place=abc&ticket={session}") == null);
        Check("a missing ticket is refused",
            JoinRequest.Parse("bbclient://join?place=63&year=2016") == null);
        Check("a junk ticket is refused",
            JoinRequest.Parse("bbclient://join?place=63&ticket=notajwt") == null);
        Check("a two-segment ticket is refused",
            JoinRequest.Parse("bbclient://join?place=63&ticket=aaaaaaaaaaaaaaaaaaaaaa.bbbbbbbbbbbbbbbb") == null);
        Check("a ticket with illegal characters is refused",
            JoinRequest.Parse("bbclient://join?place=63&ticket=aaaaaaaaaaaa.bbb<script>bbb.cccccccccc") == null);
        Check("null is refused", JoinRequest.Parse(null) == null);
        Check("empty is refused", JoinRequest.Parse("") == null);
    }

    private static void LaunchUrlTests()
    {
        var ok = GameLauncher.ParseLaunchUrl("novium://placeId=1818&version=2015");
        Check("parses place and version", ok is { PlaceId: 1818, Version: "2015" });
        Check("no ticket when none given", ok?.Ticket == null);

        var defaulted = GameLauncher.ParseLaunchUrl("novium://placeId=42");
        Check("defaults the version", defaulted is { PlaceId: 42, Version: "2015" });

        const string ticket = "_|WARNING:-DO-NOT-SHARE-THIS.--Sharing-this-will-allow|_SECRETVALUE123";
        var withTicket = GameLauncher.ParseLaunchUrl(
            "novium://placeId=7&version=2015&ticket=" + Uri.EscapeDataString(ticket));
        Check("carries the ticket", withTicket?.Ticket == ticket);
        Check("ticket does not disturb the place", withTicket is { PlaceId: 7 });

        Check("rejects a foreign scheme", GameLauncher.ParseLaunchUrl("roblox://placeId=1") == null);
        Check("rejects a missing place", GameLauncher.ParseLaunchUrl("novium://version=2015") == null);
        Check("rejects rubbish", GameLauncher.ParseLaunchUrl("novium://placeId=abc") == null);
        Check("rejects empty", GameLauncher.ParseLaunchUrl("") == null);
        Check("empty ticket is treated as none",
            GameLauncher.ParseLaunchUrl("novium://placeId=9&ticket=")?.Ticket == null);
    }

    private static void ExtractionTests()
    {
        var temp = Path.Combine(Path.GetTempPath(), "novium-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        try
        {
            // 1. An archive whose files all sit under one folder must be flattened.
            var nested = Path.Combine(temp, "nested.zip");
            using (var z = ZipFile.Open(nested, ZipArchiveMode.Create))
            {
                z.CreateEntry("2015/RobloxPlayerBeta.exe").Open().Dispose();
                z.CreateEntry("2015/content/fonts/Arial.font").Open().Dispose();
            }
            var outA = Path.Combine(temp, "outA");
            VersionManager.ExtractFlattened(nested, outA);
            Check("nested root dropped", File.Exists(Path.Combine(outA, "RobloxPlayerBeta.exe")),
                string.Join(",", Directory.GetFileSystemEntries(outA).Select(Path.GetFileName)));
            Check("nested subfolders kept", File.Exists(Path.Combine(outA, "content", "fonts", "Arial.font")));

            // 2. A flat archive must not lose its first folder.
            var flat = Path.Combine(temp, "flat.zip");
            using (var z = ZipFile.Open(flat, ZipArchiveMode.Create))
            {
                z.CreateEntry("RobloxPlayerBeta.exe").Open().Dispose();
                z.CreateEntry("content/fonts/Arial.font").Open().Dispose();
            }
            var outB = Path.Combine(temp, "outB");
            VersionManager.ExtractFlattened(flat, outB);
            Check("flat archive kept flat", File.Exists(Path.Combine(outB, "RobloxPlayerBeta.exe")));
            Check("flat content kept", File.Exists(Path.Combine(outB, "content", "fonts", "Arial.font")));

            // 3. An entry that climbs out of the target must be skipped, not written.
            var evil = Path.Combine(temp, "evil.zip");
            using (var z = ZipFile.Open(evil, ZipArchiveMode.Create))
            {
                z.CreateEntry("../escaped.txt").Open().Dispose();
                z.CreateEntry("fine.txt").Open().Dispose();
            }
            var outC = Path.Combine(temp, "outC");
            VersionManager.ExtractFlattened(evil, outC);
            Check("traversal entry skipped", !File.Exists(Path.Combine(temp, "escaped.txt")));
            Check("safe entry still written", File.Exists(Path.Combine(outC, "fine.txt")));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static async Task ApiTests()
    {
        using var api = new NoviumApi();

        var pkg = await api.GetLauncherPackageAsync();
        Check("LauncherVersion reports a package", pkg.Available, pkg.Message);
        Check("package has a sha256", !string.IsNullOrEmpty(pkg.Sha256), pkg.Sha256);

        var clients = await api.GetClientVersionsAsync();
        Check("ClientVersions lists 2021E", clients.Any(c => c.Version == "2021E"),
            string.Join(",", clients.Select(c => c.Version)));
        var c2021 = clients.FirstOrDefault(c => c.Version == "2021E");
        Check("2021E has a size", c2021 is { Size: > 1_000_000 }, c2021?.Size.ToString());

        var studio = await api.GetStudioVersionsAsync();
        Check("StudioVersions is honest about having none", studio.Count == 0, studio.Count + " entries");

        // Signed out, the launcher must refuse to launch rather than guess.
        Check("no session when signed out", api.SessionToken == null);
        Check("authenticated user is null when signed out", await api.GetAuthenticatedUserAsync() == null);

        try
        {
            await api.GetJoinArgumentsAsync(1818);
            Check("join refused when signed out", false, "it returned arguments");
        }
        catch (NoviumApiException e)
        {
            Check("join refused when signed out", e.StatusCode == 401, $"{e.StatusCode}: {e.Message}");
        }

        // A made-up session must be rejected by the server, not accepted locally.
        api.SetSessionToken("not-a-real-session-value");
        Check("forged session rejected", await api.GetAuthenticatedUserAsync() == null);

        // There is no sign-in screen any more: the website decides who we are.
        api.ClearSession();
        Check("GetUserData says nobody when signed out", await api.GetUserDataAsync() == null);

        api.SetSessionToken("not-a-real-session-value");
        Check("GetUserData rejects a forged session", await api.GetUserDataAsync() == null);
        api.ClearSession();

        // The server must refuse a launch the website never approved.
        var bogus = await api.RedeemTicketAsync("this-ticket-never-existed");
        Check("server refuses an invented ticket", !bogus.Ok, bogus.Message);

        // RFD was rolled back: /api/v1/rfd/* was taken out of the build on
        // purpose, so this must now report nothing rather than a status. Games
        // are served by the 2021E RCC and reached through the classic join
        // path instead - see JoinRequestTests.
        var status = await api.GetRfdStatusAsync();
        Check("rfd/status is gone, as intended after the rollback", status == null,
            status == null ? "no status, as expected" : $"unexpectedly answered: {status.Version}");

        // The join endpoint the live path depends on must still be there, and
        // must hand back the classic client command line.
        var joinProbe = await api.Raw.GetAsync(NoviumApi.SiteBase + "/game/get-join-script?placeId=63");
        Check("get-join-script answers", joinProbe.IsSuccessStatusCode, joinProbe.StatusCode.ToString());

        var joinBody = await joinProbe.Content.ReadAsStringAsync();
        Check("get-join-script returns classic client arguments",
            joinBody.Contains("-a ") && joinBody.Contains("-j ") && joinBody.Contains("-t "),
            Log.Scrub(joinBody));

        // Signed out there is no session to put in it, so the ticket comes back
        // empty - which is why the website refuses to launch for a signed-out
        // visitor rather than starting a client that cannot authenticate.
        var parsed = ClientArguments.FromServerString(joinBody);
        Check("signed out, the ticket it hands back is empty",
            string.IsNullOrEmpty(parsed.AuthenticationTicket));
        Check("signed out, the arguments do not validate for play",
            parsed.Validate() != null, parsed.Validate());
    }

    /// <summary>
    /// The ticket comes out of a URL the browser handed us, so it is the one
    /// piece of launcher input an outsider can shape.
    /// </summary>
    private static void TicketTests()
    {
        // A real ticket: 32 random bytes as url-safe base64 is 43 characters.
        const string real = "Kx7pQ2mN-vR4sT8uW1yZ3aB5cD6eF9gH0iJ2kL4mN6o";

        Check("plain launch url parses",
            RfdLaunch.ParseTicket("novium://play?ticket=" + real) == real);
        Check("scheme casing is accepted",
            RfdLaunch.ParseTicket("NOVIUM://play?ticket=" + real) == real);
        Check("extra parameters are ignored",
            RfdLaunch.ParseTicket("novium://play?foo=1&ticket=" + real + "&bar=2") == real);
        Check("trailing slash is tolerated",
            RfdLaunch.ParseTicket("novium://play?ticket=" + real + "/") == real);

        Check("no url is refused", RfdLaunch.ParseTicket(null) == null);
        Check("empty url is refused", RfdLaunch.ParseTicket("") == null);
        Check("another scheme is refused",
            RfdLaunch.ParseTicket("http://novium.win/?ticket=" + real) == null);
        Check("a url with no ticket is refused",
            RfdLaunch.ParseTicket("novium://play") == null);
        Check("an empty ticket is refused",
            RfdLaunch.ParseTicket("novium://play?ticket=") == null);

        // Anything that is not shaped like an issued ticket is dropped here,
        // so a crafted link cannot smuggle switch or shell syntax onward.
        var nasties = new (string Label, string Url)[]
        {
            ("a space",            "novium://play?ticket=" + real[..20] + " " + real[21..]),
            ("a quote",            "novium://play?ticket=" + real[..20] + "\"" + real[21..]),
            ("a switch",           "novium://play?ticket=--user_code-aaaaaaaaaaaaaaaaaaaaaaaaaaaa"),
            ("a command chain",    "novium://play?ticket=a&b;calc.exe"),
            ("a path traversal",   "novium://play?ticket=../../etc/passwd"),
            ("an encoded switch",  "novium://play?ticket=%22%20--debug"),
            ("too short",          "novium://play?ticket=abc"),
            ("too long",           "novium://play?ticket=" + new string('a', 200)),
        };
        foreach (var (label, url) in nasties)
        {
            Check($"refused: {label}", RfdLaunch.ParseTicket(url) == null);
        }
    }

    /// <summary>
    /// The launcher must never claim a game is installed when it is not.
    /// </summary>
    private static void InstallTests()
    {
        var root = Path.Combine(Path.GetTempPath(), "novium-rfd-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Nothing there at all.
            var missing = RfdInstall.Locate(root);
            Check("an empty folder is not an install", !missing.HasExecutable);
            Check("an empty folder cannot play", !missing.IsComplete);

            // RFD.exe but no player files: must not pretend it can play.
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "RFD.exe"), "not really an exe");
            var exeOnly = RfdInstall.Locate(root);
            Check("RFD.exe alone is found", exeOnly.HasExecutable);
            Check("RFD.exe alone has no player", !exeOnly.HasPlayer);
            Check("RFD.exe alone is incomplete", !exeOnly.IsComplete);
            Check("incomplete install says why",
                exeOnly.Describe().Contains("missing"), exeOnly.Describe());

            // An empty player folder is still not a player.
            var playerDir = Path.Combine(root, "Roblox", RfdInstall.Version, "Player");
            Directory.CreateDirectory(playerDir);
            Check("an empty player folder does not count", !RfdInstall.Locate(root).HasPlayer);

            // With the binary present it is finally complete.
            File.WriteAllText(Path.Combine(playerDir, "RobloxPlayerBeta.exe"), "not really an exe");
            var full = RfdInstall.Locate(root);
            Check("a player binary completes the install", full.IsComplete);
            Check("the player folder is reported", full.PlayerDirectory == playerDir);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
