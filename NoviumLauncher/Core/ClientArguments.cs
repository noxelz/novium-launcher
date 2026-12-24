using System.Text;

namespace NoviumLauncher.Core;

/// <summary>
/// The command line the 2015 client understands.
///
/// Every switch the client documents is represented here, long and short
/// form. ToString() emits only what has been set, so a play launch does not
/// carry app-mode flags and vice versa.
///
/// Nothing in here is ever logged directly - <see cref="ToSafeString"/> is
/// what goes in the log, with the ticket removed.
/// </summary>
public sealed class ClientArguments
{
    /// <summary>-a, --authenticationUrl</summary>
    public string? AuthenticationUrl { get; set; }
    /// <summary>-t, --authenticationTicket</summary>
    public string? AuthenticationTicket { get; set; }
    /// <summary>-j, --joinScriptUrl</summary>
    public string? JoinScriptUrl { get; set; }
    /// <summary>--id, the place to join</summary>
    public long? PlaceId { get; set; }
    /// <summary>-c, --content</summary>
    public string? ContentDirectory { get; set; }
    /// <summary>-g, --globalBasicSettingsPath</summary>
    public string? GlobalBasicSettingsPath { get; set; }
    /// <summary>-b, --browserTrackerId</summary>
    public string? BrowserTrackerId { get; set; }
    /// <summary>-w, --waitEvent</summary>
    public string? WaitEvent { get; set; }
    /// <summary>--API, output API file</summary>
    public string? ApiFile { get; set; }
    /// <summary>-d, --dmp, upload crash dump</summary>
    public string? CrashDump { get; set; }
    /// <summary>--userName</summary>
    public string? UserName { get; set; }

    public bool Play { get; set; }
    public bool App { get; set; }
    public bool Fast { get; set; }
    public bool PrintVersion { get; set; }
    public bool ShowHelp { get; set; }

    /// <summary>
    /// Validates the combination before anything is started, so a bad launch
    /// produces a readable message instead of a client that opens and closes.
    /// </summary>
    public string? Validate()
    {
        if (ShowHelp || PrintVersion) return null;

        if (Play)
        {
            if (string.IsNullOrWhiteSpace(JoinScriptUrl) && PlaceId == null)
                return "A play launch needs either a join script URL (-j) or a place id (--id).";
            if (string.IsNullOrWhiteSpace(AuthenticationUrl))
                return "A play launch needs an authentication URL (-a).";
            if (string.IsNullOrWhiteSpace(AuthenticationTicket))
                return "A play launch needs an authentication ticket (-t).";
        }

        if (Play && App)
            return "--play and --app cannot both be used.";

        if (ContentDirectory != null && !Directory.Exists(ContentDirectory))
            return $"The content directory does not exist: {ContentDirectory}";

        return null;
    }

    public override string ToString() => Build(redactSecrets: false);

    /// <summary>The same command line with the ticket masked, for logs and the UI.</summary>
    public string ToSafeString() => Build(redactSecrets: true);

    private string Build(bool redactSecrets)
    {
        var sb = new StringBuilder();

        void Flag(string name) => sb.Append(sb.Length > 0 ? " " : "").Append(name);
        void Pair(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            sb.Append(sb.Length > 0 ? " " : "").Append(name).Append(" \"").Append(value).Append('"');
        }

        if (ShowHelp) Flag("--help");
        if (PrintVersion) Flag("--version");
        if (App) Flag("--app");
        if (Play) Flag("--play");
        if (Fast) Flag("--fast");

        Pair("-a", AuthenticationUrl);
        Pair("-t", redactSecrets && !string.IsNullOrEmpty(AuthenticationTicket) ? "<redacted>" : AuthenticationTicket);
        // The join URL carries the same ticket in its query string, so
        // redacting -t alone still leaked it. Strip it there too.
        Pair("-j", redactSecrets ? RedactTicketQuery(JoinScriptUrl) : JoinScriptUrl);
        if (PlaceId != null) sb.Append(sb.Length > 0 ? " " : "").Append("--id ").Append(PlaceId.Value);
        Pair("-c", ContentDirectory);
        Pair("-g", GlobalBasicSettingsPath);
        Pair("-b", BrowserTrackerId);
        Pair("-w", WaitEvent);
        Pair("--API", ApiFile);
        Pair("-d", CrashDump);
        Pair("--userName", UserName);

        return sb.ToString();
    }

    /// <summary>
    /// Replaces the value of any ticket=... query parameter with a marker.
    /// </summary>
    private static string? RedactTicketQuery(string? url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        return System.Text.RegularExpressions.Regex.Replace(
            url, @"([?&](?:ticket|authenticationTicket)=)[^&\s]*", "$1<redacted>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// Parses the argument string the Novium site returns, which already
    /// carries -a, -j and -t in the exact form the client expects. Parsing it
    /// rather than splicing strings means the launcher can validate it and
    /// redact the ticket before anything is written down.
    /// </summary>
    public static ClientArguments FromServerString(string serverArgs)
    {
        var result = new ClientArguments { Play = true };
        var tokens = Tokenize(serverArgs);
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            string? Next() => i + 1 < tokens.Count ? tokens[++i] : null;
            switch (t)
            {
                case "-a" or "--authenticationUrl": result.AuthenticationUrl = Next(); break;
                case "-t" or "--authenticationTicket": result.AuthenticationTicket = Next(); break;
                case "-j" or "--joinScriptUrl": result.JoinScriptUrl = Next(); break;
                case "-b" or "--browserTrackerId": result.BrowserTrackerId = Next(); break;
                case "-c" or "--content": result.ContentDirectory = Next(); break;
                case "-g" or "--globalBasicSettingsPath": result.GlobalBasicSettingsPath = Next(); break;
                case "--id":
                    if (long.TryParse(Next(), out var id)) result.PlaceId = id;
                    break;
                case "--play": result.Play = true; break;
                case "--app": result.App = true; break;
                case "--fast": result.Fast = true; break;
            }
        }
        return result;
    }

    /// <summary>Splits a command line, honouring double quotes.</summary>
    public static List<string> Tokenize(string input)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in input)
        {
            if (ch == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }

    public const string HelpText = """
Novium Launcher - 2015 client arguments

  -?  --help                      Produce help message
  -g  --globalBasicSettingsPath   GlobalBasicSettings XML path
  -v  --version                   Print version string
      --id                        ID of the place to join
  -c  --content                   Content directory
  -a  --authenticationUrl         Authentication URL
  -t  --authenticationTicket      Authentication ticket
  -j  --joinScriptUrl             Launch script URL
  -b  --browserTrackerId          Browser tracking ID
  -w  --waitEvent                 Wait for a named event
      --API                       Output API file
  -d  --dmp                       Upload crash dump
      --play                      Launch a game
      --app                       Launch an application
      --fast                      Use fast startup
      --userName                  Username
      --passWord                  Accepted for compatibility and ignored

The authentication ticket is a session credential: it is never written to the
log and never persisted in plain text.
""";
}
