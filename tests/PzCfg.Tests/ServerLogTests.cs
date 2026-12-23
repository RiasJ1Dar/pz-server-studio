using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>Reading the server log (server-console.txt): entries, repeats, stacks and the mod an entry points at.</summary>
public class ServerLogTests
{
    private static readonly string[] Sample =
    [
        "LOG  : General      f:0 st:240,250,614> version=42.23.0 bda9fe80f6 integrity=pending demo=false",
        "WARN : Script       f:0 st:218,776,064 at VehicleScript.Loaded                > vehicle \"Car\" extents != physicsChassisShape",
        "WARN : Script       f:0 st:218,776,065 at VehicleScript.Loaded                > vehicle \"Car\" extents != physicsChassisShape",
        "WARN : Lua          f:0 st:0 at Lua((MOD:Rabbit Hash, KY [B42+ Update])).RabbitHashKYDistributions.lua> require(\"Vehicles/Distributions\") failed",
        "ERROR: Lua          f:0 st:1,000 at Lua(Vanilla).handleMannequinZone    > ERROR: Mannequin zone missing properties",
        "ERROR: General      f:0 st:1,001> Exception thrown",
        "\tjava.lang.RuntimeException: bad",
        "\tat zombie.Lua.Event.trigger(Event.java:64)",
        "ERROR: Lua          f:0 st:1,002> attempted index: x of non-table: null in E:\\pz\\steamapps\\workshop\\content\\108600\\123\\mods\\CoolMod\\42\\media\\lua\\client\\a.lua",
        "LOG  : General      f:0 st:1,003 at LoadComponentInfo> done",
    ];

    [Fact]
    public void EntriesKeepLevelPlaceTextAndStacks()
    {
        var e = ServerLog.Parse(Sample);
        Assert.Equal(7, e.Count);
        Assert.Equal(("LOG", "General", (string?)null), (e[0].Level, e[0].Sub, e[0].Where));
        Assert.Equal(("WARN", "VehicleScript.Loaded", 2), (e[1].Level, e[1].Where, e[1].Count));
        Assert.Equal("Rabbit Hash, KY [B42+ Update]", e[2].Mod);
        Assert.Equal("require(\"Vehicles/Distributions\") failed", e[2].Text);
        Assert.Null(e[3].Mod);
        Assert.Equal("Lua(Vanilla).handleMannequinZone", e[3].Where);
        Assert.Contains("RuntimeException", e[4].Text);
        Assert.Contains("Event.java:64", e[4].Text);
        Assert.Equal("CoolMod", e[5].Mod);
        Assert.Equal(("LoadComponentInfo", "done"), (e[6].Where, e[6].Text));
    }

    [Fact]
    public void TheTailCountsAndFilters()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pzcfg-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(ServerLog.Tail(dir).Exists);
            File.WriteAllLines(ServerLog.PathOf(dir), Sample);
            // The server keeps the file open for writing while it runs.
            using var writer = new FileStream(ServerLog.PathOf(dir), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var all = ServerLog.Tail(dir);
            Assert.True(all.Exists);
            Assert.Equal((3, 3, 2), (all.Errors, all.Warnings, all.ModProblems));
            Assert.Equal(7, all.Entries.Count);
            Assert.Equal(3, ServerLog.Tail(dir, filter: LogFilter.Errors).Entries.Count);
            Assert.Equal(["Rabbit Hash, KY [B42+ Update]", "CoolMod"], ServerLog.Tail(dir, filter: LogFilter.Mods).Entries.Select(x => x.Mod));
            Assert.Equal(2, ServerLog.Tail(dir, max: 2).Entries.Count);
            // A server hosted from the game writes its own file; the newer of the two is shown.
            File.WriteAllLines(Path.Combine(dir, ServerLog.HostFileName), Sample[..1]);
            File.SetLastWriteTimeUtc(Path.Combine(dir, ServerLog.HostFileName), DateTime.UtcNow.AddMinutes(1));
            Assert.Single(ServerLog.Tail(dir).Entries);
            File.Delete(Path.Combine(dir, ServerLog.HostFileName));
            var cut = ServerLog.Tail(dir, maxBytes: 300);
            Assert.True(cut.Truncated);
            Assert.Equal("done", cut.Entries[^1].Text);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>The mods a running server left out, read while the log grows; an older log and half a line do not count.</summary>
    [Fact]
    public void ModsTheServerDidNotFindAreReadFromItsOwnLog()
    {
        var path = Path.Combine(Path.GetTempPath(), "pzcfg-" + Guid.NewGuid().ToString("N") + ".txt");
        const string head = "WARN : Mod          f:0 st:240,250,614 at ZomboidFileSystem.loadModAndRequired> required mod \"";
        try
        {
            var log = new ModsNotFound();
            Assert.Empty(log.Read(path, DateTime.Now));
            File.WriteAllText(path, Sample[0] + "\n" + head + "Old\" not found\n");
            Assert.Empty(log.Read(path, DateTime.Now.AddMinutes(5)));

            var started = DateTime.Now.AddMinutes(-5);
            Assert.Equal(["Old"], log.Read(path, started));
            File.AppendAllText(path, "LOG  : Chat         f:0 st:1> required mod \"Said\" not found\n" + head + "Cool Mod\" not");
            Assert.Equal(["Old"], log.Read(path, started));
            File.AppendAllText(path, " found\r\n" + head + "Old\" not found\r\n");
            Assert.Equal(["Old", "Cool Mod"], log.Read(path, started));

            // The server was started again: a new, shorter log.
            File.WriteAllText(path, Sample[0] + "\n");
            Assert.Empty(log.Read(path, started));
        }
        finally { File.Delete(path); }
    }
}
