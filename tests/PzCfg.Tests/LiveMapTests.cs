using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>The LiveMap service (the real one, in a throw-away folder), its mods on a server, and what the admin tablet asks for.</summary>
public class LiveMapTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-lm-" + Guid.NewGuid().ToString("N"));

    public LiveMapTests() => Directory.CreateDirectory(Path.Combine(root, "profile", "Server"));
    public void Dispose() { try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    private ServerConfig Server(string ini)
    {
        File.WriteAllText(Path.Combine(root, "profile", "Server", "srv.ini"), ini);
        return ServerConfig.Open(Path.Combine(root, "profile"), "srv");
    }

    // ---------- mods ----------

    [Fact]
    public void TheTabletIsAddedOnlyOnceSteamHasIt()
    {
        ModInfo Mod(string id, string source, string? item) => new(id, id, root, [], item) { Source = source };
        Assert.DoesNotContain(LiveMapMods.Tablet, LiveMapMods.Wanted([]));
        // A copy of the author's own, or one from another item, would keep everyone else out of the server.
        Assert.DoesNotContain(LiveMapMods.Tablet, LiveMapMods.Wanted([Mod(LiveMapMods.Tablet, "local", null), Mod(LiveMapMods.Tablet, "upload", LiveMapMods.WorkshopId), Mod(LiveMapMods.Tablet, "workshop", "1")]));
        Assert.Contains(LiveMapMods.Tablet, LiveMapMods.Wanted([Mod(LiveMapMods.Tablet, "workshop", LiveMapMods.WorkshopId)]));
    }

    [Fact]
    public void WhatAServerLacksOfLiveMap()
    {
        var all = string.Join(";", LiveMapMods.Ids.Select(i => "\\" + i));
        Assert.Equal(LiveMapMods.Ids, LiveMapMods.Missing(Server("Mods=\\Other\nWorkshopItems=1\n"), []));
        Assert.Empty(LiveMapMods.Missing(Server($"Mods=\\Other;{all}\nWorkshopItems=1;{LiveMapMods.WorkshopId}\n"), []));
        Assert.NotEmpty(LiveMapMods.Missing(Server($"Mods={all}\nWorkshopItems=1\n"), []));   // friends could not download it
    }

    // ---------- the service ----------

    [Fact]
    public void OnlyAnOlderServiceIsReplaced()
    {
        Assert.True(LiveMapHost.Older("0.5.1", "0.5.2"));
        Assert.True(LiveMapHost.Older(null, "0.5.2"));
        Assert.True(LiveMapHost.Older("0.5.2", "0.5.10"));
        Assert.False(LiveMapHost.Older("0.5.2", "0.5.2"));
        Assert.False(LiveMapHost.Older("0.6.0", "0.5.2"));
    }

    private static LiveMapBundle? Bundle()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PzServerConfig.slnx")) && !Directory.Exists(Path.Combine(dir.FullName, "artifacts"))) dir = dir.Parent;
        var embed = dir is null ? null : Path.Combine(dir.FullName, "artifacts", "livemap", "embed");
        if (embed is null || !File.Exists(Path.Combine(embed, "livemap.json"))) return null;
        var j = JsonNode.Parse(File.ReadAllText(Path.Combine(embed, "livemap.json")))!;
        return new LiveMapBundle(j["version"]!.GetValue<string>(), j["sha256"]!.GetValue<string>(), () => File.OpenRead(Path.Combine(embed, LiveMapHost.ExeName)));
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>A folder whose service listens on a port of its own, on this computer only (setup keeps an address set by hand).</summary>
    private string Folder(int port)
    {
        var dir = Path.Combine(root, "LiveMap");
        Directory.CreateDirectory(Path.Combine(dir, "data"));
        File.WriteAllText(Path.Combine(dir, "data", "config.json"), $$"""{"listen":["127.0.0.1:{{port}}"],"later":1}""");
        return dir;
    }

    [Fact]
    public async Task InstallsStartsAnswersAndOutlivesTheApp()
    {
        if (Bundle() is not { } bundle) { Assert.Skip("artifacts/livemap/embed: build/build.ps1 makes it"); return; }
        var ct = TestContext.Current.CancellationToken;
        var profile = Path.Combine(root, "profile");
        var dir = Folder(FreePort());
        using var host = new LiveMapHost(dir, bundle);
        try
        {
            Assert.Null(host.Config());
            Assert.Equal("livemap.notSetUp", (await Assert.ThrowsAsync<LiveMapException>(() => host.EnsureAsync(ct))).Code);
            Assert.Equal("livemap.owner_needed", (await Assert.ThrowsAsync<LiveMapException>(() => host.SetupAsync(profile, null, "", false, ct))).Code);
            Assert.Equal("livemap.off", (await Assert.ThrowsAsync<LiveMapException>(() => host.ApiAsync("api/state", null, ct))).Code);

            var s = await host.SetupAsync(profile, null, "Бос", false, ct);
            Assert.Equal((bundle.Version, "Бос", false), (s.Version, s.Owner, s.Live));
            Assert.Equal(new LiveMapConfig(profile, "Бос", false), host.Config());
            Assert.Equal(200, (await host.ApiAsync("api/state", null, ct)).Status);
            // A change that is refused leaves the map on, as it was.
            await Assert.ThrowsAsync<LiveMapException>(() => host.SetupAsync(Path.Combine(root, "nowhere"), null, "Бос", false, ct));
            Assert.Equal(("Бос", profile), ((await host.FindAsync(ct))?.Owner, host.Config()?.Profile));
            Assert.Equal(200, (await host.ApiAsync("api/host/poll", new JsonObject { ["name"] = "test", ["can"] = new JsonArray(), ["results"] = new JsonArray() }, ct)).Status);

            // The app opened again: the same service, not a second one.
            using (var again = new LiveMapHost(dir, bundle)) { await again.EnsureAsync(ct); }
            Assert.NotNull(await host.FindAsync(ct));
            Assert.Single(Process.GetProcessesByName("livemap-server"), p => Ours(p, dir));

            // An older one is updated and keeps what it was set up for; a newer one stays.
            var newer = bundle with { Version = "99.0.0" };
            using (var app = new LiveMapHost(dir, newer))
            {
                var pid = Process.GetProcessesByName("livemap-server").First(p => Ours(p, dir)).Id;
                Assert.Equal("Бос", (await app.EnsureAsync(ct)).Owner);
                Assert.NotEqual(pid, Process.GetProcessesByName("livemap-server").First(p => Ours(p, dir)).Id);
            }
            var written = File.GetLastWriteTimeUtc(host.Exe);
            using (var app = new LiveMapHost(dir, bundle with { Version = "0.0.1" })) await app.EnsureAsync(ct);
            Assert.Equal(written, File.GetLastWriteTimeUtc(host.Exe));

            await host.StopAsync(ct);
            Assert.Null(await host.FindAsync(ct));
            Assert.DoesNotContain(Process.GetProcessesByName("livemap-server"), p => Ours(p, dir));
        }
        finally { await host.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task ABusyPortAndADamagedFileAreTold()
    {
        if (Bundle() is not { } bundle) { Assert.Skip("artifacts/livemap/embed: build/build.ps1 makes it"); return; }
        var ct = TestContext.Current.CancellationToken;
        using var l = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        l.Start();
        var dir = Folder(((IPEndPoint)l.LocalEndpoint).Port);
        using (var bad = new LiveMapHost(dir, bundle with { Sha256 = new string('0', 64) }))
        {
            Assert.Equal("livemap.damaged", (await Assert.ThrowsAsync<LiveMapException>(() => bad.SetupAsync(Path.Combine(root, "profile"), null, "Boss", false, ct))).Code);
            Assert.False(bad.Installed);
        }
        using var host = new LiveMapHost(dir, bundle);
        Assert.Equal("livemap.portBusy", (await Assert.ThrowsAsync<LiveMapException>(() => host.SetupAsync(Path.Combine(root, "profile"), null, "Boss", false, ct))).Code);
    }

    [Fact]
    public void StartsWithWindowsByOneShortcut()
    {
        using var host = new LiveMapHost(Path.Combine(root, "LiveMap тека 日本"), null) { AutostartLink = Path.Combine(root, "Startup", "LiveMap.lnk") };
        Assert.False(host.Autostart);
        host.SetAutostart(false);  // nothing to take away yet, not even the folder
        host.SetAutostart(true);
        host.SetAutostart(true);
        Assert.True(host.Autostart);
        // any letters in the path: WScript.Shell knows only those of the code page of Windows
        var link = Shortcut.Read(host.AutostartLink);
        Assert.Equal(host.Exe, link.Target, ignoreCase: true);
        Assert.Equal("serve", link.Arguments);
        host.SetAutostart(false);
        host.SetAutostart(false);
        Assert.False(host.Autostart);
    }

    private static bool Ours(Process p, string dir)
    {
        try { return p.MainModule!.FileName.StartsWith(dir, StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    // ---------- asked from the tablet ----------

    [Fact]
    public void ASpawnPointGoesIntoTheServersOwnRegionAndKeepsTheTowns()
    {
        var maps = Path.Combine(root, "game", "media", "maps");
        foreach (var town in new[] { "Muldraugh, KY", "West Point, KY" })
        {
            Directory.CreateDirectory(Path.Combine(maps, town));
            File.WriteAllText(Path.Combine(maps, town, "spawnpoints.lua"), "function SpawnPoints() return { unemployed = { { posX = 1, posY = 2, posZ = 0 } } } end");
        }
        var cfg = Server("Map=Muldraugh, KY\n");
        var ws = new Workspace(Path.Combine(root, "profile"), Path.Combine(root, "game"));
        var (r, region) = SpawnApi.AddPoint(ws, cfg, new SpawnPoint(100, 200, 1));
        Assert.True(r.Ok, string.Join(", ", r.Errors.Select(e => e.Code)));
        Assert.Equal("srv", region);
        SpawnApi.AddPoint(ws, cfg, new SpawnPoint(300, 400, 0));
        SpawnApi.AddPoint(ws, cfg, new SpawnPoint(300, 400, 0));   // the same place twice is one point
        var set = Spawns.Load(cfg, ws.GameDir, []);
        Assert.Equal(["Muldraugh, KY", "srv"], set.Regions.Select(x => x.Name));
        Assert.Equal([new SpawnPoint(100, 200, 1), new SpawnPoint(300, 400, 0)], set.Regions[1].Professions.Single(p => p.Name == Spawns.Unemployed).Points);
    }

    [Fact]
    public void AWorldIsCopiedWhileAServerWritesToIt()
    {
        var profile = Path.Combine(root, "profile");
        var world = WorldBackups.WorldDir(profile, "srv");
        Directory.CreateDirectory(Path.Combine(world, "map"));
        File.WriteAllText(Path.Combine(world, "map", "1_1.bin"), "chunk");
        using var held = new FileStream(Path.Combine(world, "map_t.bin"), FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite);
        held.Write("time"u8); held.Flush();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(world, "players.db"), Pooling = false }.ToString());
        db.Open();
        void Sql(string s) { using var c = db.CreateCommand(); c.CommandText = s; c.ExecuteNonQuery(); }
        Sql("CREATE TABLE p (n TEXT)"); Sql("INSERT INTO p VALUES ('Boss')");

        var copy = WorldBackups.CopyLive(profile, "srv");
        Assert.Equal("copy", copy.Source);
        Assert.Equal("chunk", File.ReadAllText(Path.Combine(copy.Path, "map", "1_1.bin")));
        Assert.Equal("time", File.ReadAllText(Path.Combine(copy.Path, "map_t.bin")));
        Assert.True(ServerDb.Whole(Path.Combine(copy.Path, "players.db")));
        Assert.Contains(WorldBackups.List(profile, "srv"), b => b.Path == copy.Path);

        // One cut short is not offered, and the next copy takes it away.
        var cut = Path.Combine(Path.GetDirectoryName(copy.Path)!, "srv-20260101-000000-copy");
        Directory.CreateDirectory(cut);
        File.WriteAllText(Path.Combine(cut, "map_t.bin"), "half");
        File.WriteAllText(Path.Combine(cut, ".pzcfg-unfinished"), "");
        Assert.DoesNotContain(WorldBackups.List(profile, "srv"), b => b.Path == cut);
        WorldBackups.CopyLive(profile, "srv");
        Assert.False(Directory.Exists(cut));
        Assert.True(Directory.Exists(copy.Path));

        File.WriteAllText(Path.Combine(root, "torn.db"), "SQLite format 3\0 and then nothing");
        Assert.False(ServerDb.Whole(Path.Combine(root, "torn.db")));
    }

    private sealed class Clock
    {
        public DateTime Now = new(2026, 12, 26, 12, 0, 0);
        public bool Running = true, Answers = true;
        public int QuitTakes = 4;
        public readonly List<(int Second, string Cmd)> Sent = [];
        private DateTime? _quit;
        public ServerRestart.Host Host(string flag = "") => new()
        {
            Running = () => Running && !(_quit is { } q && Now >= q.AddSeconds(QuitTakes)),
            Rcon = cmd =>
            {
                if (!Answers) throw new RconException("rcon.refused");
                Sent.Add(((int)(Now - new DateTime(2026, 12, 26, 12, 0, 0)).TotalSeconds, cmd));
                if (cmd == "quit") _quit = Now;
                return Task.FromResult("ok");
            },
            WarnText = m => $"in {m}", NowText = "now", Flag = flag, Clock = () => Now,
            Delay = (d, ct) => { ct.ThrowIfCancellationRequested(); Now += d; return Task.CompletedTask; },
        };
    }

    [Fact]
    public async Task ARestartWarnsAtOnceAndLaterAndWaitsForTheEnd()
    {
        var c = new Clock();
        var flag = Path.Combine(root, "launch", "srv.restart");
        await ServerRestart.QuitInAsync(7, c.Host(flag), TestContext.Current.CancellationToken);
        Assert.Equal(["servermsg \"in 7\"", "servermsg \"in 5\"", "servermsg \"in 1\"", "servermsg \"now\"", "save", "quit"], c.Sent.Select(s => s.Cmd));
        Assert.InRange(c.Sent[1].Second, 120, 131);
        Assert.InRange(c.Sent[3].Second, 420, 431);
        Assert.True(File.Exists(flag));   // for the start script that is running
        Assert.False(c.Host().Running());
    }

    [Fact]
    public async Task AStopAtOnceLeavesNoFlag()
    {
        var c = new Clock();
        await ServerRestart.QuitInAsync(0, c.Host(), TestContext.Current.CancellationToken);
        Assert.Equal(["servermsg \"now\"", "save", "quit"], c.Sent.Select(s => s.Cmd));
    }

    [Fact]
    public async Task ASlowEndIsWaitedFor()
    {
        // Measured on a hard disk: 2 min 14 s from "quit" to the end of the process.
        var c = new Clock { QuitTakes = 600 };
        await ServerRestart.QuitInAsync(0, c.Host(), TestContext.Current.CancellationToken);
        Assert.False(c.Host().Running());
    }

    [Fact]
    public async Task WhatGoesWrongWithARestartIsTold()
    {
        var ct = TestContext.Current.CancellationToken;
        var deaf = new Clock { Answers = false };
        Assert.Equal("restart.noAnswer", (await Assert.ThrowsAsync<InvalidOperationException>(() => ServerRestart.QuitInAsync(5, deaf.Host(), ct))).Message);
        Assert.Equal(new DateTime(2026, 12, 26, 12, 0, 0), deaf.Now);   // told at once, not after five minutes
        var stuck = new Clock { QuitTakes = 100000 };
        var flag = Path.Combine(root, "launch", "srv.restart");
        Assert.Equal("restart.notStopped", (await Assert.ThrowsAsync<InvalidOperationException>(() => ServerRestart.QuitInAsync(0, stuck.Host(flag), ct))).Message);
        Assert.False(File.Exists(flag));
        var gone = new Clock { Running = false };
        Assert.Equal("restart.gone", (await Assert.ThrowsAsync<InvalidOperationException>(() => ServerRestart.QuitInAsync(5, gone.Host(), ct))).Message);
        var off = new Clock();
        using var cancel = new CancellationTokenSource();
        var h = off.Host();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ServerRestart.QuitInAsync(5, new ServerRestart.Host
        {
            Running = h.Running, Rcon = h.Rcon, WarnText = h.WarnText, NowText = h.NowText, Flag = "", Clock = h.Clock,
            Delay = (d, t) => { if (off.Now > new DateTime(2026, 12, 26, 12, 2, 0)) cancel.Cancel(); return h.Delay(d, t); },
        }, cancel.Token));
        Assert.DoesNotContain(off.Sent, s => s.Cmd == "quit");
    }
}
