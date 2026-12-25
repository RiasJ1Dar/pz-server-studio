using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// The app's own error log, &lt;data&gt;\logs\app.log (and app.1.log, the older half): what went wrong, for a report. Shared by the window,
/// MCP and the helpers. Writing never fails the caller; what looks like a secret is cut out before it is written.
/// </summary>
public static class AppLog
{
    public const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, DateTime> Written = new(StringComparer.Ordinal);

    /// <summary>Which copy of the app writes, e.g. "window 0.14.0".</summary>
    public static string Who { get; set; } = "app";
    public static string FilePath => Path.Combine(AppPaths.Data, "logs", "app.log");
    private static string OlderPath => Path.Combine(AppPaths.Data, "logs", "app.1.log");

    public static void Error(string source, Exception ex) => Write(source, ex.ToString());

    /// <summary>The same line again within ten minutes (a check that repeats) is left out.</summary>
    public static void Write(string source, string message)
    {
        try
        {
            var now = DateTime.Now;
            var text = Redact.Patterns(message.Trim()).ReplaceLineEndings("\n    ");
            if (text.Length > 8000) text = text[..8000] + "…";
            lock (Gate)
            {
                var key = source + "\n" + text;
                if (Written.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(10)) return;
                if (Written.Count > 500) Written.Clear();
                Written[key] = now;
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if (new FileInfo(FilePath) is { Exists: true, Length: > MaxBytes }) File.Move(FilePath, OlderPath, overwrite: true);
                using var f = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                f.Write(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss} [{Who}] {source}: {text}\n")));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    /// <summary>The last lines, oldest first.</summary>
    public static IReadOnlyList<string> Tail(int lines)
    {
        var all = new List<string>();
        foreach (var path in new[] { OlderPath, FilePath })
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var r = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                all.AddRange(r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return all.TakeLast(lines).ToList();
    }
}

/// <summary>Takes out of a text what must not leave this computer: passwords, tokens, keys, addresses and the Windows user's name.</summary>
public static partial class Redact
{
    [GeneratedRegex(@"MLY\|[^\s""'&<>]+")]
    private static partial Regex Mapillary();
    [GeneratedRegex(@"https?://[^\s""'<>/]*discord(?:app)?\.com/api/webhooks/[^\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex Webhook();
    [GeneratedRegex(@"\b[A-Za-z0-9_-]{23,28}\.[A-Za-z0-9_-]{6,7}\.[A-Za-z0-9_-]{27,}\b")]
    private static partial Regex Discord();
    [GeneratedRegex(@"(?<k>\b(?:access_token|token|password|passwd|pwd|pw|pass|api_?key|key|secret|RCONPassword|DiscordToken|WebhookAddress)\b[""']?\s*[=:]\s*[""']?)(?<v>[^\s""'&;,<>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Named();
    [GeneratedRegex(@"\bBearer\s+[^\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();
    [GeneratedRegex(@"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])")]
    private static partial Regex Ip();
    // Anything with two or more colons; what is an address (not a time of day) the parser tells.
    [GeneratedRegex(@"(?<![\w:.])(?=[^\s\]]*:[^\s\]]*:)[0-9A-Fa-f:]{2,39}(?:(?:\d{1,3}\.){3}\d{1,3})?(?:%\w+)?(?![\w:])")]
    private static partial Regex Ip6();
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+")]
    private static partial Regex Mail();
    [GeneratedRegex(@"\b7656119\d{10}\b")]
    private static partial Regex SteamId();
    [GeneratedRegex(@"(?<p>[A-Za-z]:(?:\\\\|\\|/)Users(?:\\\\|\\|/))[^\\/""'<>|:*?\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserDir();

    /// <summary>What can be told by its form alone.</summary>
    public static string Patterns(string text)
    {
        text = Mapillary().Replace(text, "<key>");
        text = Webhook().Replace(text, "<webhook>");
        text = Discord().Replace(text, "<token>");
        text = Bearer().Replace(text, "Bearer <token>");
        text = Named().Replace(text, "${k}<hidden>");
        return SteamId().Replace(Mail().Replace(text, "<mail>"), "<steamid>");
    }

    /// <summary>For a report: also these values (the servers' passwords and tokens), internet addresses and the user's name.</summary>
    public static string All(string text, IEnumerable<string?> secrets, string? userName = null)
    {
        foreach (var s in secrets.Where(s => s?.Trim().Length >= 3).Select(s => s!.Trim()).Distinct().OrderByDescending(s => s.Length))
            text = text.Replace(s, "<hidden>", StringComparison.OrdinalIgnoreCase);
        text = UserDir().Replace(Patterns(text), "${p}<user>");
        if (userName?.Trim() is { Length: >= 3 } name)
            text = Regex.Replace(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(name) + @"(?![\p{L}\p{N}])", "<user>", RegexOptions.IgnoreCase);
        text = Ip6().Replace(text, m => m.Value != "::1" && m.Value.Any(char.IsAsciiHexDigit) && System.Net.IPAddress.TryParse(m.Value, out var a)
            && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "<ip>" : m.Value);
        return Ip().Replace(text, m => m.Value.StartsWith("127.", StringComparison.Ordinal) || m.Value == "0.0.0.0" ? m.Value : "<ip>");
    }
}
