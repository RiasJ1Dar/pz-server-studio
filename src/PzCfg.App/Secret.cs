using System.Security.Cryptography;
using System.Text;

namespace PzCfg.App;

/// <summary>A user's key in settings.json: encrypted by Windows for this user on this computer.</summary>
internal static class Secret
{
    public static string Protect(string text) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));

    /// <summary>Null when there is none, or when it was written by another user or on another computer.</summary>
    public static string? Read(string? kept)
    {
        if (string.IsNullOrEmpty(kept)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(kept), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
}
