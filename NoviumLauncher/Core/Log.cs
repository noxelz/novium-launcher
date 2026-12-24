using System.Text;
using System.Text.RegularExpressions;

namespace NoviumLauncher.Core;

/// <summary>
/// A small append-only log. Nothing sensitive is ever written here: see
/// <see cref="Scrub"/>, which strips tickets and passwords out of any string
/// before it reaches disk.
/// </summary>
public static class Log
{
    private static readonly object gate = new();
    private static string FilePath => Path.Combine(NoviumPaths.LogsRoot, "launcher.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) =>
        Write("ERROR", e == null ? message : message + " :: " + e.GetType().Name + ": " + e.Message);

    /// <summary>
    /// Removes anything that must not be persisted - the authentication
    /// ticket (which is the session cookie) and any password-shaped argument.
    /// </summary>
    public static string Scrub(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;

        // Patterns, not hand-rolled index walking: the index version could run
        // off the end of the buffer when a key sat near the end of the line.
        foreach (var pattern in Patterns)
            input = pattern.Replace(input, "$1<redacted>");

        // The session cookie has an unmistakable prefix. If one ever reaches
        // here by a route these patterns do not cover, drop it anyway.
        input = Regex.Replace(input, @"_\|WARNING:[^""\s]*", "<redacted>");

        return input;
    }

    private static readonly Regex[] Patterns =
    {
        // ticket=... / authenticationTicket=... in a URL or query string
        new(@"([?&;](?:ticket|authenticationTicket)=)[^&\s""]*", RegexOptions.IgnoreCase),
        // -t "..." / --authenticationTicket "..."
        new(@"(-t\s+""|--authenticationTicket[\s=]+"")[^""]*", RegexOptions.IgnoreCase),
        // --passWord x / --passWord="x" / password=x
        new(@"(--passWord[\s=]+""?)[^""\s]*", RegexOptions.IgnoreCase),
        new(@"([?&;]?password=)[^&\s""]*", RegexOptions.IgnoreCase),
        // .ROBLOSECURITY=... wherever it appears
        new(@"(\.ROBLOSECURITY=)[^;\s""]*", RegexOptions.IgnoreCase),
    };

    private static void Write(string level, string message)
    {
        try
        {
            Directory.CreateDirectory(NoviumPaths.LogsRoot);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {level,-5} {Scrub(message)}{Environment.NewLine}";
            lock (gate) File.AppendAllText(FilePath, line, Encoding.UTF8);
        }
        catch
        {
            // Logging must never be what breaks the launcher.
        }
    }
}
