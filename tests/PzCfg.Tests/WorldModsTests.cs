using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>World mods made by the world editor: finding the editor, telling built mods from drafts, putting one on the server.</summary>
public class WorldModsTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-world-" + Guid.NewGuid().ToString("N"));

    public WorldModsTests() => Directory.CreateDirectory(root);

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string Write(string rel, string text = "x")
    {
        var p = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private string BuiltMod(string modsDir, string id, bool lift = false, string? map = null)
    {
        Write($@"{modsDir}\{id}\worlded-project.json", $$"""{"mod_id":"{{id}}","name":"Нора {{id}}","placements":[{"basement":"a"},{"basement":"b"}]}""");
        Write($@"{modsDir}\{id}\42\mod.info", $"name=Нора {id}\nid={id}\n");
        Write($@"{modsDir}\{id}\42\media\lua\shared\{id}\Basements.lua", "{x=1, y=2, stairDir=\"N\", choices={\"a\"}}");
        if (lift) Write($@"{modsDir}\{id}\42\media\lua\shared\{id}\BunkerLiftData.lua", "return {}");
        if (map is not null) Write($@"{modsDir}\{id}\42\media\maps\{map}\map.info", "title=x");
        var t = DateTime.UtcNow.AddMinutes(-5);
        File.SetLastWriteTimeUtc(Path.Combine(root, modsDir, id, "worlded-project.json"), t);
        File.SetLastWriteTimeUtc(Path.Combine(root, modsDir, id, "42", "mod.info"), t.AddMinutes(1));
        return Path.Combine(root, modsDir, id);
    }

    [Fact]
    public void TheEditorIsFoundNextToTheAppsFolder()
    {
        Write(@"work\apps\pz-world-editor\worldeditor.py");
        Write(@"work\apps\pz-world-editor\WorldEditor.cmd");
        var exe = Path.Combine(root, @"work\apps\server-config\src\PzCfg.App\bin\Release");
        Directory.CreateDirectory(exe);
        var found = WorldEditorApp.Find(null, exe);
        Assert.Equal(Path.Combine(root, @"work\apps\pz-world-editor"), found);
        Assert.Equal(Path.Combine(root, "work"), WorldEditorApp.WorkDir(found!));
        Assert.Equal(Path.Combine(root, @"work\mods"), WorldEditorApp.ModsDir(found!));
        Assert.EndsWith("WorldEditor.cmd", WorldEditorApp.Entry(found!));
        // A folder chosen in the settings wins; a folder without the editor is not one.
        Write(@"elsewhere\ed\worldeditor.py");
        Assert.Equal(Path.Combine(root, @"elsewhere\ed"), WorldEditorApp.Find(Path.Combine(root, @"elsewhere\ed"), exe));
        Assert.Equal(found, WorldEditorApp.Find(Path.Combine(root, "elsewhere"), exe));
        Assert.Null(WorldEditorApp.Find(null, Path.Combine(root, "elsewhere")));
        Assert.Equal("mod=My%20Mod&x=10&y=20", WorldEditorApp.Query("My Mod", 10, 20));
        Assert.Equal("", WorldEditorApp.Query(null));
    }

    [Fact]
    public void AnInstalledEditorIsItsOwnWorkFolder()
    {
        Write(@"inst\PzWorldEditor.exe");
        Write(@"inst\PzWorldEditor.json");
        var dir = Path.Combine(root, "inst");
        Assert.True(WorldEditorApp.IsEditor(dir));
        Assert.Equal(dir, WorldEditorApp.Find(dir, null));
        Assert.Equal(dir, WorldEditorApp.WorkDir(dir));
        Assert.EndsWith("PzWorldEditor.exe", WorldEditorApp.Entry(dir));
        Write(@"half\PzWorldEditor.exe");  // an exe without the installer's marker is not an installation
        Assert.False(WorldEditorApp.IsEditor(Path.Combine(root, "half")));
    }

    [Fact]
    public void SpawnsInsideBunkersWithALiftElseAtTheEntrance()
    {
        Write(@"m\42\media\lua\shared\M\BunkerLiftData.lua",
            """if not BunkerLift.added["M:0"] then table.insert(BunkerLift.lifts, { key = "M:0", name = "b", x1 = 8153, y1 = 12340, x2 = 8332, y2 = 12449, zmin = -17, zmax = 0, surface = { x = 8174, y = 12399, z = 0 }, floors = { { z = -13, x = 8175, y = 12399 }, { z = -14, x = 8179, y = 12399 } } }) end""");
        Write(@"m\42\media\lua\shared\M\Basements.lua", """
            local spawnLocations = {
                { x=8175, y=12399, stairDir="W", choices={"b"} },
                { x=10600, y=9309, stairDir="N", choices={"h"} },
            }
            """);
        Assert.Equal([new WorldSpawn(8175, 12399, -13, true, true), new WorldSpawn(10600, 9309, 0, false, true)], WorldMods.Spawns(Path.Combine(root, "m")));
        Assert.Empty(WorldMods.Spawns(Path.Combine(root, "none")));
        // The editor's own points win: a free square in the biggest room
        Write(@"m\42\worlded-spawns.json", """{"api": 1, "spawns": [{"index": 0, "basement": "b", "entry": {"x": 8175, "y": 12399, "z": 0}, "x": 8190, "y": 12380, "z": -13, "room": "hall", "free": true}, {"index": 1, "basement": "h", "x": 10601, "y": 9312, "z": -1, "free": false}]}""");
        Assert.Equal([new WorldSpawn(8190, 12380, -13, true), new WorldSpawn(10601, 9312, -1, true)], WorldMods.Spawns(Path.Combine(root, "m")));
        Write(@"m\42\worlded-spawns.json", """{"api": 1, "spawns": [{"kind": "start", "x": 8000, "y": 12000, "z": 0}, {"kind": "basement", "index": 0, "x": 8190, "y": 12380, "z": -13}]}""");
        Assert.Equal([new WorldSpawn(8000, 12000, 0, false)], WorldMods.Spawns(Path.Combine(root, "m")));
        // The editor's api/mod_spawns answer for an old mod: a point it could not check for free floor is a guess
        var answer = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""{"api": 1, "source": "lua", "spawns": [{"kind": "basement", "x": 8179, "y": 12426, "z": -13, "room": "hall", "free": true}, {"kind": "basement", "x": 6034, "y": 5415, "z": -4, "free": false}], "missing": []}""")!;
        Assert.Equal([new WorldSpawn(8179, 12426, -13, true), new WorldSpawn(6034, 5415, -4, true, true)], WorldMods.SpawnRows(answer, uncheckedIsGuess: true));
        Write(@"m\42\worlded-spawns.json", """{"api": 2, "spawns": []}""");  // a format this app does not know: as before
        Assert.Equal(2, WorldMods.Spawns(Path.Combine(root, "m")).Count);
    }

    [Fact]
    public void OldModCopiesAreKeptToThreePerMod()
    {
        foreach (var t in new[] { "20261201-100000", "20261202-100000", "20261203-100000", "20261204-100000", "20261205-100000" })
            Write($@"bk\Bunker-{t}\42\mod.info");
        Write(@"bk\Other-20261201-100000\42\mod.info");
        Write(@"bk\not a copy\x.txt");
        var removed = BackupSpace.PruneMods(Path.Combine(root, "bk"));
        Assert.Equal(["Bunker-20261201-100000", "Bunker-20261202-100000"], removed.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(["Bunker-20261203-100000", "Bunker-20261204-100000", "Bunker-20261205-100000", "Other-20261201-100000", "not a copy"],
            Directory.GetDirectories(Path.Combine(root, "bk")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AChosenWorkFolder()
    {
        // "mods" itself means the folder above it; a project in mods\ or PZ Mapping Tools makes it known
        Write(@"w1\mods\Bunker\worlded-project.json");
        Assert.Equal((Path.Combine(root, "w1"), true), WorldEditorApp.NormalizeWork(Path.Combine(root, @"w1\mods")));
        Assert.Equal((Path.Combine(root, "w1"), true), WorldEditorApp.NormalizeWork(Path.Combine(root, @"w1\")));
        Write(@"w2\tools\PZ_Mapping_Tools\bin\PZWorldEd.exe");
        Assert.True(WorldEditorApp.NormalizeWork(Path.Combine(root, "w2")).Known);
        Directory.CreateDirectory(Path.Combine(root, @"w3\mods\NotAProject"));
        Assert.Equal((Path.Combine(root, "w3"), false), WorldEditorApp.NormalizeWork(Path.Combine(root, "w3")));
    }

    [Fact]
    public void BuiltModsDraftsAndOtherMods()
    {
        BuiltMod("mods", "Built", lift: true, map: "Muldraugh Moved");
        Write(@"mods\Draft\worlded-project.json", """{"mod_id":"Draft","name":"Чернетка","placements":[]}""");
        var stale = BuiltMod("mods", "Stale");
        File.SetLastWriteTimeUtc(Path.Combine(stale, "worlded-project.json"), DateTime.UtcNow);
        Write(@"mods\Other\42\mod.info", "name=Other\nid=Other\n");
        var list = WorldMods.List(Path.Combine(root, "mods"));
        Assert.Equal(["Built", "Stale", "Draft"], list.Select(m => m.Id).OrderBy(x => x == "Draft").ThenBy(x => x));
        var b = list.Single(m => m.Id == "Built");
        Assert.True(b.Built);
        Assert.False(b.Stale);
        Assert.True(b.Lift);
        Assert.Equal(["Muldraugh Moved"], b.Maps);
        Assert.Equal(2, b.Basements);
        Assert.Equal("Нора Built", b.Name);
        Assert.False(list.Single(m => m.Id == "Draft").Built);
        Assert.True(list.Single(m => m.Id == "Stale").Stale);
        Assert.Empty(WorldMods.List(Path.Combine(root, "missing")));
    }

    /// <summary>A running server watches the mods folder and every folder made in it (found with a real server, 24.12.2026).</summary>
    [Fact]
    public void InstallWorksWhileAServerWatchesTheModsFolderAndSaysWhenTheModIsInUse()
    {
        var src = BuiltMod(@"work\mods", "Watched", lift: false);
        var profileMods = Path.Combine(root, @"profile\mods");
        var backups = Path.Combine(root, @"profile\pzcfg-backups\_mods");
        Directory.CreateDirectory(profileMods);
        var held = new List<FileSystemWatcher>();
        void Hold(string dir) { lock (held) held.Add(new FileSystemWatcher(dir) { EnableRaisingEvents = true }); }
        using var mods = new FileSystemWatcher(profileMods) { IncludeSubdirectories = false };
        mods.Created += (_, e) => { try { foreach (var d in Directory.EnumerateDirectories(e.FullPath, "*", SearchOption.AllDirectories)) Hold(d); } catch (IOException) { } };
        mods.EnableRaisingEvents = true;
        try
        {
            var first = WorldMods.Install(src, profileMods, backups);
            Assert.Null(first.Backup);
            Assert.Equal(["Watched"], Directory.GetDirectories(profileMods).Select(Path.GetFileName));

            // The mod is loaded: a new build has to wait, and the server's copy stays whole.
            Hold(Path.Combine(first.Dir, "42", "media"));
            var before = WorldMods.Fingerprint(first.Dir);
            File.WriteAllText(Path.Combine(src, @"42\media\lua\shared\Watched\Basements.lua"), "changed");
            Assert.Equal("world.modInUse", Assert.Throws<InvalidOperationException>(() => WorldMods.Install(src, profileMods, backups)).Message);
            Assert.Equal(before, WorldMods.Fingerprint(first.Dir));
        }
        finally { mods.Dispose(); lock (held) foreach (var w in held) w.Dispose(); }
        Assert.NotNull(WorldMods.Install(src, profileMods, backups).Backup);
        Assert.Empty(Directory.GetDirectories(backups, "*.pzcfg-tmp"));
    }

    [Fact]
    public void AnOldMapTheEditorTurnedIntoAModIsAWorldModWithoutAProject()
    {
        Write(@"work\mods\Fort_B42\42\mod.info", "name=Fort (B42)\nid=Fort_B42\n");
        Write(@"work\mods\Fort_B42\42\media\maps\Fort Old\map.info", "title=Fort\n");
        Assert.Null(WorldMods.Read(Path.Combine(root, @"work\mods\Fort_B42")));  // someone else's map mod
        Write(@"work\mods\Fort_B42\common\media\maps\Fort Old\worlded.txt", "The map is in 42/media/maps/Fort Old.\n");
        var mod = Assert.Single(WorldMods.List(Path.Combine(root, @"work\mods")));
        Assert.Equal(("Fort (B42)", true, false, false), (mod.Name, mod.Built, mod.Stale, mod.Project));
        var dir = WorldMods.Install(mod.Dir, Path.Combine(root, @"profile\mods"), Path.Combine(root, @"profile\pzcfg-backups\_mods")).Dir;
        Assert.Equal(["Fort Old"], WorldMods.Read(dir)!.Maps);
        Assert.True(WorldMods.Read(BuiltMod(@"work\mods", "Own"))!.Project);
    }

    /// <summary>Editor 0.9.7 makes mods\Old_Tiles of an old mod's tiles and requires it in the map's mod.</summary>
    [Fact]
    public void TheTilesTheEditorMadeOfAnOldModComeAlong()
    {
        var game = new Version(42, 23, 0);
        Write(@"work\mods\Town\42\mod.info", "name=Town\nid=Town\nrequire=\\Old_Tiles,\\Lib,\\No:Such\n");
        Write(@"work\mods\Old_Tiles\42\mod.info", "name=Old (tiles for B42)\nid=Old_Tiles\n");
        Write(@"work\mods\Old_Tiles\42\media\old.tiles", "1");
        Write(@"work\mods\Old_Tiles\worlded-tiles.json", "{}");
        Write(@"work\mods\Lib\42\mod.info", "name=Lib\nid=Lib\n");  // not the editor's own: nothing to copy
        var tiles = Assert.Single(WorldMods.TileMods(Path.Combine(root, @"work\mods\Town"), game));
        Assert.Equal(("Old_Tiles", null), (tiles.Id, tiles.WorkshopId));
        Assert.Empty(WorldMods.TileMods(Path.Combine(root, @"work\mods\Lib"), game));
        Assert.Null(WorldMods.Read(tiles.Root));  // not a map of its own on the World page

        var (mods, backups) = (Path.Combine(root, @"profile\mods"), Path.Combine(root, @"profile\pzcfg-backups\_mods"));
        WorldMods.InstallTiles(tiles, mods, backups);
        Assert.True(WorldMods.Same(tiles.Root, Path.Combine(mods, "Old_Tiles")));
        WorldMods.InstallTiles(tiles, mods, backups);
        Assert.Empty(Directory.GetDirectories(backups));  // the same one is left alone
        Write(@"work\mods\Old_Tiles\42\media\old.tiles", "22");
        WorldMods.InstallTiles(tiles, mods, backups);
        Assert.Equal("22", File.ReadAllText(Path.Combine(mods, @"Old_Tiles\42\media\old.tiles")));
        Assert.Single(Directory.GetDirectories(backups));
    }

    [Fact]
    public void AModOfMapFilesAloneIsStillAWorldModOnTheServer()
    {
        Write(@"work\mods\Moved\worlded-project.json", """{"mod_id":"Moved","placements":[]}""");
        Write(@"work\mods\Moved\42\mod.info", "name=Moved\nid=Moved\n");
        Write(@"work\mods\Moved\42\worlded-reset.json", """{"api": 1, "basements": [], "edits": [], "chunks": [[1, 1]]}""");
        Write(@"work\mods\Moved\42\media\maps\Moved\map.info", "title=Moved\n");
        Write(@"work\mods\Moved\common\media\maps\Moved\worlded.txt", "The map is in 42/media/maps/Moved.\n");  // editor 0.7.1: without it a single player's game misses the map
        var src = Path.Combine(root, @"work\mods\Moved");
        var dir = WorldMods.Install(src, Path.Combine(root, @"profile\mods"), Path.Combine(root, @"profile\pzcfg-backups\_mods")).Dir;
        Assert.Equal(["Moved"], WorldMods.Read(dir)!.Maps);
        Assert.True(File.Exists(Path.Combine(dir, @"common\media\maps\Moved\worlded.txt")));
        Assert.True(WorldMods.Same(src, dir));
        File.Delete(Path.Combine(dir, @"common\media\maps\Moved\worlded.txt"));
        Assert.False(WorldMods.Same(src, dir));  // a copy from before 0.7.1 is an older one
    }

    [Fact]
    public void InstallCopiesWithoutTheProjectAndKeepsTheOldCopy()
    {
        var src = BuiltMod(@"work\mods", "Nora", lift: true);
        var profileMods = Path.Combine(root, @"profile\mods");
        var backups = Path.Combine(root, @"profile\pzcfg-backups\_mods");
        var first = WorldMods.Install(src, profileMods, backups);
        Assert.Null(first.Backup);
        Assert.True(File.Exists(Path.Combine(first.Dir, @"42\media\lua\shared\Nora\Basements.lua")));
        Assert.False(File.Exists(Path.Combine(first.Dir, "worlded-project.json")));
        Assert.Equal(WorldMods.Fingerprint(src), WorldMods.Fingerprint(first.Dir));

        // A new build in the editor: the server's copy is older until it is installed again.
        File.WriteAllText(Path.Combine(src, @"42\media\lua\shared\Nora\Basements.lua"), "changed");
        Assert.NotEqual(WorldMods.Fingerprint(src), WorldMods.Fingerprint(first.Dir));
        var second = WorldMods.Install(src, profileMods, backups);
        Assert.NotNull(second.Backup);
        Assert.Equal("{x=1, y=2, stairDir=\"N\", choices={\"a\"}}", File.ReadAllText(Path.Combine(second.Backup!, @"42\media\lua\shared\Nora\Basements.lua")));
        Assert.Equal("changed", File.ReadAllText(Path.Combine(second.Dir, @"42\media\lua\shared\Nora\Basements.lua")));
        Assert.Equal(WorldMods.Fingerprint(src), WorldMods.Fingerprint(second.Dir));

        // A draft is not put on a server.
        Write(@"work\mods\Draft\worlded-project.json", """{"mod_id":"Draft","placements":[]}""");
        var ex = Assert.Throws<InvalidOperationException>(() => WorldMods.Install(Path.Combine(root, @"work\mods\Draft"), profileMods, backups));
        Assert.Equal("world.notBuilt", ex.Message);
    }

    [Fact]
    public void TheEditorsOwnFilesStayInTheEditor()
    {
        var src = BuiltMod(@"work\mods", "City", lift: false);
        Write(@"work\mods\City\worlded-base\1a2b\big.bin", "gigabytes");
        Write(@"work\mods\City\worlded-plans\a.json", "{}");
        Write(@"work\mods\City\view.jpg", "x");
        Write(@"work\mods\City\42\mod.info.bak", "x");
        Write(@"work\mods\City\42\media\maps\City\1_1.lotheader", "map");
        Write(@"work\mods\City\42\worlded-reset.json", """{"api":1,"basements":[],"chunks":[],"cells":[[1,1]],"ids":{"map":"aaa"},"seen":{"map":{"id":"aaa","at":5}}}""");
        var profileMods = Path.Combine(root, @"profile\mods");
        var first = WorldMods.Install(src, profileMods, Path.Combine(root, "backups")).Dir;
        Assert.Equal(["42"], Directory.EnumerateFileSystemEntries(first).Select(Path.GetFileName));
        Assert.False(File.Exists(Path.Combine(first, @"42\mod.info.bak")));
        Assert.True(File.Exists(Path.Combine(first, @"42\media\maps\City\1_1.lotheader")));
        Assert.True(WorldMods.Same(src, first));

        // The editor built the same map again a day later: the same mod, and the old date stays
        Write(@"work\mods\City\42\worlded-reset.json", """{"api":1,"basements":[],"chunks":[],"cells":[[1,1]],"ids":{"map":"aaa"},"seen":{"map":{"id":"aaa","at":86405}}}""");
        File.SetLastWriteTimeUtc(Path.Combine(src, @"42\media\maps\City\1_1.lotheader"), DateTime.UtcNow.AddDays(1));
        Assert.True(WorldMods.Same(src, first));
        var second = WorldMods.Install(src, profileMods, Path.Combine(root, "backups2")).Dir;
        Assert.Equal(5, WorldReset.Read(second, "City")!.Ids["map"].Since);
        Assert.True(WorldMods.Same(src, second));

        // Built outside the app, the editor's own copy has no "seen": still the same mod
        Write(@"work\mods\City\42\worlded-reset.json", """{"api": 1, "basements": [], "chunks": [], "cells": [[1,1]], "ids": {"map":"aaa"}}""");
        Assert.True(WorldMods.Same(src, second));

        // The same length, other contents; then a file more
        Write(@"work\mods\City\42\media\maps\City\1_1.lotheader", "pam");
        File.SetLastWriteTimeUtc(Path.Combine(src, @"42\media\maps\City\1_1.lotheader"), DateTime.UtcNow.AddDays(2));
        Assert.False(WorldMods.Same(src, second));
        WorldMods.Install(src, profileMods, Path.Combine(root, "backups3"));
        Assert.True(WorldMods.Same(src, second));
        var stamp = WorldMods.Stamp(src);
        Write(@"work\mods\City\42\media\maps\City\1_2.lotheader", "new");
        Assert.NotEqual(stamp, WorldMods.Stamp(src));
        Assert.False(WorldMods.Same(src, second));
        Assert.False(WorldMods.Same(second, src));
    }

    [Fact]
    public void PointsOfTheModsOwnRegionAreNotTakenAsBunkers()
    {
        static System.Text.Json.Nodes.JsonObject File1(string rows) => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(
            """{"api":1,"region":{"name":"My mod","self":true},"spawns":[""" + rows + "]}")!;
        const string own = """{"kind":"point","index":0,"x":10500,"y":9500,"z":0},{"kind":"house","index":1,"x":10637,"y":10418,"z":0,"room":"policeoffice","professions":["policeofficer"]}""";
        Assert.Empty(WorldMods.SpawnRows(File1(own)));
        Assert.Equal([new WorldSpawn(6500, 5671, -13, true)], WorldMods.SpawnRows(File1(own + """,{"kind":"start","x":6500,"y":5671,"z":-13}""")));
        Assert.Equal([new WorldSpawn(8179, 12426, -13, true)], WorldMods.SpawnRows(File1(own + """,{"kind":"basement","x":8179,"y":12426,"z":-13}""")));
    }

    [Theory]
    [InlineData(@"server\Zones\WorldEdZones.lua")]
    [InlineData(@"shared\Zones\WorldEdExtras.lua")]
    public void AModWithoutBasementsOrAMapIsInstalledToo(string lua)
    {
        Write(@"work\mods\Zones\worlded-project.json", """{"mod_id":"Zones","name":"Parking","placements":[]}""");
        Write(@"work\mods\Zones\42\mod.info", "name=Parking\nid=Zones\n");
        Write(@"work\mods\Zones\42\media\lua\" + lua, "-- zones");
        var src = Path.Combine(root, @"work\mods\Zones");
        Assert.True(WorldMods.Read(src)!.Built);
        var r = WorldMods.Install(src, Path.Combine(root, @"profile\mods"), Path.Combine(root, "backups"));
        Assert.True(File.Exists(Path.Combine(r.Dir, @"42\media\lua", lua)));
        // The server's copy has no project file, yet it is still known as a world mod.
        var on = WorldMods.Read(r.Dir)!;
        Assert.True(on.Built);
        Assert.Equal("Parking", on.Name);
        Assert.Equal(0, on.Basements);
    }

    /// <summary>A mod that only moves or demolishes houses has no map id in its plan, yet its map must be in Map= all the same.</summary>
    [Fact]
    public void TheServerSaysWhichMapsOfAModItDoesNotRead()
    {
        Assert.Equal(["MovedHouse"], ServerMods.MapsNotRead("Muldraugh, KY", ["MovedHouse"]));
        Assert.Equal(["B"], ServerMods.MapsNotRead("a;Muldraugh, KY", ["A", "B"]));
        Assert.Empty(ServerMods.MapsNotRead("MovedHouse;Muldraugh, KY", ["MovedHouse"]));
        Assert.Empty(ServerMods.MapsNotRead("DEFAULT", ["MovedHouse"]));  // the game takes every map then
        Assert.Empty(ServerMods.MapsNotRead(null, ["MovedHouse"]));
    }
}
