using System.Globalization;

namespace PzCfg.Core;

/// <summary>One end of a server started by the app's script. What: "restarted", "gaveup" (too many crashes) or "stopped" (by hand).</summary>
public sealed record ServerEnd(DateTime At, int Code, string What);

/// <summary>
/// Starting a dedicated server again after a crash. The game always ends with exit code 0 when it is told to quit, so another code
/// means that java crashed or was killed. The start script asks this program (--crashed) after every end; it restarts a crashed
/// server at most <see cref="Max"/> times within <see cref="Window"/>, so a server that cannot run does not loop for ever.
/// </summary>
public static class CrashRestart
{
    /// <summary>The program's exit code that tells the script to start the server again.</summary>
    public const int RestartCode = 10;
    public const int Max = 3;
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);

    /// <summary>&lt;profile&gt;\pzcfg-launch\&lt;server&gt;.crashes: one line per end, "time code what".</summary>
    public static string LogPath(string profile, string server) => Path.Combine(profile, "pzcfg-launch", server + ".crashes");

    /// <summary>The process id of the restart helper that looks after the server now: an older one gives way to it.</summary>
    public static string HelperPath(string profile, string server) => Path.Combine(profile, "pzcfg-launch", server + ".helper");

    /// <summary>For a renamed or deleted server: another one may get its name.</summary>
    public static void Forget(string profile, string server)
    {
        foreach (var path in new[] { LogPath(profile, server), HelperPath(profile, server) })
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>quit gives 0; Ctrl+C in the server's window gives java's 130 or Windows' 0xC000013A.</summary>
    public static bool StoppedByHand(int code) => code is 0 or 130 or unchecked((int)0xC000013A);

    /// <summary>What to do after an end: decides, writes it down and returns it. Crashes from before the last "gaveup" or stop do not count.</summary>
    public static ServerEnd Ended(string logPath, int code, DateTime now)
    {
        var log = Read(logPath);
        var recent = log.Skip(log.FindLastIndex(e => e.What != "restarted") + 1).Count(e => now - e.At < Window && e.At <= now);
        var end = new ServerEnd(now, code, StoppedByHand(code) ? "stopped" : recent >= Max ? "gaveup" : "restarted");
        // A stop by hand matters only as the end of a row of crashes.
        if (end.What == "stopped" && log.Count == 0) return end;
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        File.WriteAllLines(logPath, log.Append(end).TakeLast(50).Select(e =>
            FormattableString.Invariant($"{e.At:yyyy-MM-ddTHH:mm:ss} {e.Code} {e.What}")));
        return end;
    }

    public static ServerEnd? Last(string logPath) => Read(logPath).LastOrDefault();

    /// <summary>How many restarts of the current row are within the window.</summary>
    public static int Recent(string logPath, DateTime now)
    {
        var log = Read(logPath);
        return log.Skip(log.FindLastIndex(e => e.What != "restarted") + 1).Count(e => now - e.At < Window && e.At <= now);
    }

    private static List<ServerEnd> Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            return File.ReadAllLines(path).Select(l => l.Split(' ')).Where(p => p.Length == 3)
                .Select(p => DateTime.TryParseExact(p[0], "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    && int.TryParse(p[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var code) ? new ServerEnd(at, code, p[2]) : null)
                .Where(e => e is not null).Select(e => e!).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
