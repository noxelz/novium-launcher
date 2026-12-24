using System.Security.Cryptography;
using System.Text;

namespace NoviumLauncher.Core;

/// <summary>
/// Keeps the Novium session token between runs.
///
/// The token is encrypted with DPAPI scoped to the current Windows user, so
/// another account on the same machine cannot read it. Passwords are never
/// written here - or anywhere else.
/// </summary>
public static class SessionStore
{
    private static readonly byte[] entropy = Encoding.UTF8.GetBytes("NoviumLauncher.Session.v1");

    public static void Save(string token)
    {
        try
        {
            Directory.CreateDirectory(NoviumPaths.DataRoot);
            var plain = Encoding.UTF8.GetBytes(token);
            var cipher = ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(NoviumPaths.SessionFile, cipher);
        }
        catch (Exception e)
        {
            Log.Error("could not save the session", e);
        }
    }

    public static string? Load()
    {
        try
        {
            if (!File.Exists(NoviumPaths.SessionFile)) return null;
            var cipher = File.ReadAllBytes(NoviumPaths.SessionFile);
            var plain = ProtectedData.Unprotect(cipher, entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e)
        {
            // A machine or profile change makes the blob undecryptable; that
            // just means signing in again.
            Log.Warn("stored session could not be read: " + e.Message);
            Clear();
            return null;
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(NoviumPaths.SessionFile)) File.Delete(NoviumPaths.SessionFile);
        }
        catch (Exception e)
        {
            Log.Error("could not clear the session", e);
        }
    }
}
