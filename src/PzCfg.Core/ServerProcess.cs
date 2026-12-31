using System.Management;

namespace PzCfg.Core;

/// <summary>A server's process: when it was started, and who hosts it from the game (null: a dedicated server).</summary>
public sealed record RunningServer(int Pid, string? Host, DateTime Started)
{
    /// <summary>For how long it has run; by UTC, so that a clock change in the night adds nothing.</summary>
    public TimeSpan Up => DateTime.UtcNow - Started.ToUniversalTime() is { Ticks: > 0 } up ? up : TimeSpan.Zero;
}

/// <summary>Finds a running server (dedicated or hosted from the game) that uses a given profile and server name.</summary>
public static class ServerProcess
{
    /// <summary>Process ids of java servers (zombie.network.GameServer) for this profile folder and server name.</summary>
    public static IReadOnlyList<int> Find(string profileDir, string server) => Scan(profileDir, server).Select(x => x.Pid).ToList();

    /// <summary>The player hosting the server from the game (Host): CoopMaster starts it with -coop -adminusername &lt;name&gt;; null for a dedicated server.</summary>
    public static string? HostPlayer(string profileDir, string server) =>
        Scan(profileDir, server).Select(x => HostOf(x.Cmd)).FirstOrDefault(h => h is not null);

    /// <summary>The running server of this profile and name, or null.</summary>
    public static RunningServer? Running(string profileDir, string server)
    {
        foreach (var (pid, cmd) in Scan(profileDir, server))
        {
            try
            {
                using var p = System.Diagnostics.Process.GetProcessById(pid);
                return new RunningServer(pid, HostOf(cmd), p.StartTime);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        return null;
    }

    /// <summary>The console (cmd.exe) of our start script that this server runs in, or null: started another way.</summary>
    public static int? ScriptWindow(string profileDir, string server, string script)
    {
        try
        {
            foreach (var pid in Find(profileDir, server))
            {
                using var q = new ManagementObjectSearcher("SELECT ParentProcessId FROM Win32_Process WHERE ProcessId = " + pid);
                foreach (var o in q.Get().Cast<ManagementObject>())
                    using (o)
                        if (Convert.ToInt32(o["ParentProcessId"], System.Globalization.CultureInfo.InvariantCulture) is var parent && RunsScript(parent, script)) return parent;
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return null;
    }

    private static bool RunsScript(int pid, string script)
    {
        using var q = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name = 'cmd.exe' AND ProcessId = " + pid);
        foreach (var o in q.Get().Cast<ManagementObject>())
            using (o) return (o["CommandLine"] as string)?.Contains(script, StringComparison.OrdinalIgnoreCase) == true;
        return false;
    }

    /// <summary>Closes that console once its server has ended; only when it still is the same script.</summary>
    public static void CloseScriptWindow(int pid, string script)
    {
        try
        {
            if (!RunsScript(pid, script)) return;
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            p.Kill();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception
            or ManagementException or System.Runtime.InteropServices.COMException) { }
    }

    public static string? HostOf(string cmd)
    {
        var args = Split(cmd);
        if (!args.Contains("-coop")) return null;
        var i = args.IndexOf("-adminusername");
        return i >= 0 && i + 1 < args.Count ? args[i + 1] : null;
    }

    private static List<(int Pid, string Cmd)> Scan(string profileDir, string server)
    {
        var found = new List<(int, string)>();
        try
        {
            using var q = new ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'java.exe' OR Name = 'javaw.exe'");
            foreach (var o in q.Get().Cast<ManagementObject>())
            {
                using (o)
                {
                    if (o["CommandLine"] is string cmd && Matches(cmd, profileDir, server))
                        found.Add((Convert.ToInt32(o["ProcessId"], System.Globalization.CultureInfo.InvariantCulture), cmd));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
        }
        return found;
    }

    /// <summary>Whether a java command line is the game's server for this profile and server name.</summary>
    public static bool Matches(string cmd, string profileDir, string server)
    {
        if (!cmd.Contains("zombie.network.GameServer", StringComparison.Ordinal)) return false;
        var args = Split(cmd);
        var name = "servertest";
        string? cache = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] == "-servername" && i + 1 < args.Count) name = args[i + 1];
            else if (args[i].StartsWith("-cachedir=", StringComparison.Ordinal)) cache = args[i]["-cachedir=".Length..];
        }
        if (!string.Equals(name, server, StringComparison.OrdinalIgnoreCase)) return false;
        var target = Norm(profileDir);
        if (cache is null) return string.Equals(target, Norm(GameLocator.DefaultProfileDir), StringComparison.OrdinalIgnoreCase);
        return string.Equals(target, Norm(cache), StringComparison.OrdinalIgnoreCase)
            || string.Equals(Norm(DedicatedServer.RealPath(profileDir)), Norm(DedicatedServer.RealPath(cache)), StringComparison.OrdinalIgnoreCase);
    }

    private static string Norm(string p)
    {
        try { return Path.GetFullPath(p.Trim('"')).TrimEnd('\\', '/'); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return p; }
    }

    /// <summary>Splits a Windows command line on spaces outside double quotes and drops the quotes.</summary>
    public static List<string> Split(string cmd)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var ch in cmd)
        {
            if (ch == '"') { quoted = !quoted; continue; }
            if (ch == ' ' && !quoted)
            {
                if (cur.Length > 0) { list.Add(cur.ToString()); cur.Clear(); }
                continue;
            }
            cur.Append(ch);
        }
        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }
}
