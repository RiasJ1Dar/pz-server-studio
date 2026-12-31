using PzCfg.Core;

namespace PzCfg.Tests;

public sealed class ModTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pzcfg-mods-" + Guid.NewGuid().ToString("N"));
    private static readonly Version Game = new(42, 23, 0);

    private string Player => Path.Combine(_dir, "player");
    private string ServerProfile => Path.Combine(_dir, "server");

    public ModTests()
    {
        Directory.CreateDirectory(Path.Combine(ServerProfile, "Server"));
        File.WriteAllText(Path.Combine(ServerProfile, "Server", "test.ini"),
            "Mods=\nMap=Muldraugh, KY\nWorkshopItems=999\nPublicName=x\n");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Makes a B42 mod folder (common\ + 42\) with a mod.info and optional map folders.</summary>
    private ModInfo Mod(string parent, string folder, string info, string? workshop = null, string[]? maps = null, bool spawn = false, bool old = false)
    {
        var root = Path.Combine(parent, folder);
        var content = old ? root : Path.Combine(root, "42");
        Directory.CreateDirectory(content);
        if (!old) Directory.CreateDirectory(Path.Combine(root, "common"));
        File.WriteAllText(Path.Combine(content, "mod.info"), info);
        foreach (var m in maps ?? [])
        {
            var md = Path.Combine(old ? root : Path.Combine(root, "common"), "media", "maps", m);
            Directory.CreateDirectory(md);
            File.WriteAllText(Path.Combine(md, "map.info"), "title=" + m);
            if (spawn) File.WriteAllText(Path.Combine(md, "spawnpoints.lua"),
                "function SpawnPoints() return { unemployed = { { posX = 1, posY = 2, posZ = 0 } } } end");
        }
        return ModLocator.Read(root, Game, workshop)! with { Source = workshop is null ? "local" : "workshop" };
    }

    private List<ModInfo> Sample()
    {
        var ws = Path.Combine(_dir, "steam");
        var local = Path.Combine(Player, "mods");
        return
        [
            Mod(ws, "Lib", "name=Library\nid=Lib\n", "111"),
            Mod(ws, "Big", "name=Big mod\nid=Big\nrequire=\\Lib\nincompatible=Other\n", "222"),
            Mod(ws, "TownMap", "name=Town\nid=TownMap\n", "333", ["Town, KY"], spawn: true),
            Mod(ws, "Other", "name=Other\nid=Other\n", "444"),
            Mod(ws, "Future", "name=Future\nid=Future\nversionMin=43.0\n", "555"),
            Mod(local, "MyMod", "name=My mod\nid=MyMod\nrequire=Lib\n"),
            Mod(local, "OldMod", "name=Old\nid=OldMod\n", old: true),
        ];
    }

    [Fact]
    public void ReadsModInfoLikeTheGame()
    {
        var all = Sample();
        var big = all.Single(m => m.Id == "Big");
        Assert.Equal(["Lib"], big.Require);
        Assert.Equal(["Other"], big.Incompatible);
        Assert.Equal(["A", "B c"], Mod(Path.Combine(_dir, "steam"), "Twice", "id=Twice\nrequire=A,require=B c\n").Require);
        Assert.Equal(["Town, KY"], all.Single(m => m.Id == "TownMap").MapFolders);
        Assert.False(all.Single(m => m.Id == "Future").FitsGame(Game));
        Assert.True(all.Single(m => m.Id == "OldMod").OldLayout);
        Assert.Equal(new Version(42, 13, int.MaxValue), ModLocator.ParseGameVersion("42.13", int.MaxValue));
        Assert.Null(ModLocator.ParseGameVersion("abc", 0));
    }

    /// <summary>A map from the world editor that is on the server gets a new build which requires one more mod.</summary>
    [Fact]
    public void ANewBuildOfAModMayRequireMore()
    {
        var all = Sample();
        var news = Path.Combine(_dir, "news");
        var town = Mod(news, "TownMap", "name=Town\nid=TownMap\nrequire=\\Big\n");
        IReadOnlyList<ModNote> No(ModInfo next, params string[] on) => ServerMods.Refusals(all, next, on, [], "Muldraugh, KY", "", Game, ServerProfile);
        Assert.Empty(No(town, "TownMap"));
        Assert.Equal(["Big", "Lib"], ServerMods.Needs([.. all.Where(m => m.Id != "TownMap"), town], "TownMap", ["TownMap"]).Select(n => n.Id));
        Assert.Equal(["Lib"], ServerMods.Needs([.. all.Where(m => m.Id != "TownMap"), town], "TownMap", ["TownMap", "Big"]).Select(n => n.Id));

        var lost = Mod(Path.Combine(_dir, "lost"), "TownMap", "name=Town\nid=TownMap\nrequire=NoSuch\n");
        Assert.Equal(new ModNeed("NoSuch", "NoSuch", false), Assert.Single(ServerMods.Needs([lost], "TownMap", ["TownMap", "NoSuch"])));
        Assert.Equal(("TownMap", "mods.requireMissing"), No(lost, "TownMap").Select(n => (n.ModId, n.Code)).Single());
        Assert.Equal(("TownMap", "mods.requireMissing"), No(lost).Select(n => (n.ModId, n.Code)).Single());
        // Another mod's fault does not stop an update that changes no list, but stops one that does.
        var same = Mod(Path.Combine(_dir, "same"), "TownMap", "name=Town\nid=TownMap\n");
        Assert.Empty(No(same, "TownMap", "OldMod"));
        Assert.Equal("OldMod", Assert.Single(No(town, "TownMap", "OldMod")).ModId);
    }

    [Fact]
    public void ReadsPlayerActiveModsOnly()
    {
        Directory.CreateDirectory(Path.Combine(Player, "mods"));
        File.WriteAllText(Path.Combine(Player, "mods", "default.txt"),
            "VERSION = 1,\n\nmods\n{\n    mod = \\Big,\n    mod = MyMod,\n}\n\nmaps\n{\n    map = Town, KY,\n}\n");
        Assert.Equal(["Big", "MyMod"], ServerMods.PlayerActive(Player));
        Assert.Empty(ServerMods.PlayerActive(Path.Combine(_dir, "nobody")));
    }

    [Fact]
    public void AnItemStaysWhenItsModRunsFromACopyOfItsOwn()
    {
        List<ModInfo> all = [Mod(Path.Combine(ServerProfile, "mods"), "Big", "name=Big\nid=Big\n"), .. Sample()];
        var p = ServerMods.Plan(all, ["Big"], "Muldraugh, KY", "222;444", Game, ServerProfile);
        Assert.Equal("222", p.WorkshopValue);   // the players get it from there; 444 (Other) is not chosen
        Assert.Equal("", ServerMods.Plan(all, ["MyMod"], "Muldraugh, KY", "222", Game, ServerProfile).WorkshopValue.Replace("111", ""));
    }

    [Fact]
    public void PlanAddsRequiresMapsAndWorkshopItems()
    {
        var p = ServerMods.Plan(Sample(), ["Big", "TownMap", "MyMod"], "Muldraugh, KY", "999;444", Game, ServerProfile);
        Assert.Equal(["Lib", "Big", "TownMap", "MyMod"], p.Mods);
        Assert.Equal(["Lib"], p.AddedRequires);
        // Installed Workshop mods in load order; 999 is not installed here, so it is kept; 444 (Other) is not chosen.
        Assert.Equal("111;222;333;999", p.WorkshopValue);
        Assert.Equal("Town, KY;Muldraugh, KY", p.MapValue);
        Assert.Equal(["Town, KY"], p.MapsAdded);
        Assert.False(p.HasErrors);
        var copy = Assert.Single(p.Copies);
        Assert.Equal("MyMod", copy.ModId);
        Assert.Equal(Path.Combine(ServerProfile, "mods", "MyMod"), copy.To);
        Assert.Contains(p.Notes, n => n.ModId == "MyMod" && n.Code == "mods.noWorkshop");
    }

    [Fact]
    public void PlanReportsWhatTheGameWouldNotLoad()
    {
        var p = ServerMods.Plan(Sample(), ["Big", "Other", "Future", "OldMod", "Missing"], "Town, KY;Muldraugh, KY", "", Game, ServerProfile);
        Assert.True(p.HasErrors);
        Assert.Contains(p.Notes, n => n.Code == "mods.incompatible" && n.Level == "error");
        Assert.Single(p.Notes, n => n.Code == "mods.incompatible");
        Assert.Contains(p.Notes, n => n.ModId == "Future" && n.Code == "mods.version");
        Assert.Contains(p.Notes, n => n.ModId == "OldMod" && n.Code == "mods.oldLayout");
        Assert.Contains(p.Notes, n => n.ModId == "Missing" && n.Code == "mods.notInstalled" && n.Level == "warn");
        // TownMap is not chosen any more: its map leaves Map=.
        Assert.Equal("Muldraugh, KY", p.MapValue);
        Assert.Equal(["Town, KY"], p.MapsRemoved);
    }

    [Fact]
    public void PlanWithNothingKeepsTheBaseMap()
    {
        var p = ServerMods.Plan(Sample(), [], "", "", Game, ServerProfile);
        Assert.Empty(p.Mods);
        Assert.Equal("Muldraugh, KY", p.MapValue);
        Assert.Equal("", p.WorkshopValue);
    }

    [Fact]
    public void ApplyWritesIniSpawnRegionsAndCopies()
    {
        var all = Sample();
        var cfg = ServerConfig.Open(ServerProfile, "test");
        File.WriteAllText(Path.Combine(ServerProfile, "Server", "test_spawnregions.lua"),
            "function SpawnRegions()\n\treturn {\n\t\t{ name = \"Muldraugh, KY\", file = \"media/maps/Muldraugh, KY/spawnpoints.lua\" },\n\t}\nend\n");
        var schema = Schema.LoadBundled();
        var plan = ServerMods.Plan(all, ["TownMap", "MyMod"], cfg.Ini.Get("Map"), cfg.Ini.Get("WorkshopItems"), Game, ServerProfile);
        var r = ServerMods.Apply(cfg, schema, plan, all, null, copyLocal: true);
        Assert.True(r.Ok, r.Error);
        Assert.NotNull(r.BackupDir);
        cfg.Reload();
        Assert.Equal("TownMap;Lib;MyMod", cfg.Ini.Get("Mods"));
        Assert.Equal("333;111;999", cfg.Ini.Get("WorkshopItems"));
        Assert.Equal("Town, KY;Muldraugh, KY", cfg.Ini.Get("Map"));
        Assert.Equal("x", cfg.Ini.Get("PublicName"));
        Assert.True(r.SpawnsChanged);
        var regions = File.ReadAllText(Path.Combine(ServerProfile, "Server", "test_spawnregions.lua"));
        Assert.Contains("{ name = \"Town, KY\", file = \"media/maps/Town, KY/spawnpoints.lua\" },", regions);
        Assert.True(File.Exists(Path.Combine(ServerProfile, "mods", "MyMod", "42", "mod.info")));
        Assert.Single(r.Copied);

        // Taking the map mod away removes its region again; the copied mod folder stays.
        var plan2 = ServerMods.Plan(all, ["MyMod"], cfg.Ini.Get("Map"), cfg.Ini.Get("WorkshopItems"), Game, ServerProfile);
        Assert.Contains(plan2.Copies, c => c.Exists);
        var r2 = ServerMods.Apply(cfg, schema, plan2, all, null, copyLocal: true);
        Assert.True(r2.Ok);
        Assert.Empty(r2.Copied);
        cfg.Reload();
        Assert.Equal("Muldraugh, KY", cfg.Ini.Get("Map"));
        Assert.DoesNotContain("Town, KY", File.ReadAllText(Path.Combine(ServerProfile, "Server", "test_spawnregions.lua")));
    }

    [Fact]
    public void AWorldOfItsOwnReplacesTheGamesMapAndGivesItBack()
    {
        // The world editor's worlded-spawns.json names the mod's map and says if it is a world of its own.
        ModInfo Town(bool alone)
        {
            Mod(Path.Combine(_dir, "ed"), "MyTown", "name=My town\nid=MyTown\n", maps: ["MyTown"], spawn: true);
            var root = Path.Combine(_dir, "ed", "MyTown");
            File.WriteAllText(Path.Combine(root, "42", "worlded-spawns.json"),
                "{\"api\":1,\"map\":{\"name\":\"MyTown\",\"alone\":" + (alone ? "true" : "false") + ",\"cells\":[41,64,2,2]},\"spawns\":[]}");
            return ModLocator.Read(root, Game, null)!;
        }
        var game = Path.Combine(_dir, "game");
        foreach (var t in (string[])["Muldraugh, KY", "Rosewood, KY"])
        {
            var d = Path.Combine(game, "media", "maps", t);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "map.info"), "title=" + t);
            File.WriteAllText(Path.Combine(d, "spawnpoints.lua"), "function SpawnPoints() return { unemployed = { { posX = 1, posY = 2, posZ = 0 } } } end");
        }
        var spawns = Path.Combine(ServerProfile, "Server", "test_spawnregions.lua");
        File.WriteAllText(spawns, "function SpawnRegions()\n\treturn {\n\t\t{ name = \"Muldraugh, KY\", file = \"media/maps/Muldraugh, KY/spawnpoints.lua\" },\n" +
            "\t\t{ name = \"Rosewood, KY\", file = \"media/maps/Rosewood, KY/spawnpoints.lua\" },\n\t}\nend\n");
        var schema = Schema.LoadBundled();
        var cfg = ServerConfig.Open(ServerProfile, "test");
        ModPlan Set(List<ModInfo> all, params string[] ids)
        {
            var p = ServerMods.Plan(all, ids, cfg.Ini.Get("Map"), cfg.Ini.Get("WorkshopItems"), Game, ServerProfile);
            Assert.True(ServerMods.Apply(cfg, schema, p, all, game, copyLocal: false).Ok);
            cfg.Reload();
            return p;
        }

        List<ModInfo> own = [.. Sample(), Town(alone: true)];
        Assert.Equal(new EditorMap("MyTown", true), own[^1].EditorMap);
        Assert.Equal(["Muldraugh, KY"], Set(own, "MyTown").MapsRemoved);
        Assert.Equal("MyTown", cfg.Ini.Get("Map"));
        Assert.Equal(["MyTown"], Spawns.ReadRegions(File.ReadAllText(spawns)).Select(r => r.Name));
        Assert.Empty(new MapLots(game, [own[^1]], "MyTown").Folders);  // and the map page does not draw Kentucky under it

        // A mod's own ", KY" map stays: it is not the game's.
        Assert.Equal("Town, KY;MyTown", Set(own, "MyTown", "TownMap").MapValue);
        // Without the world of its own the game's map is back.
        Assert.Equal("Town, KY;Muldraugh, KY", Set(own, "TownMap").MapValue);
        Assert.Equal("Muldraugh, KY", Set(own).MapValue);
        Assert.Equal(["Muldraugh, KY", "Rosewood, KY"], Spawns.ReadRegions(File.ReadAllText(spawns)).Select(r => r.Name));

        // The same map rebuilt to lie beside the game's map.
        Set(own, "MyTown");
        List<ModInfo> beside = [.. Sample(), Town(alone: false)];
        Assert.Equal("MyTown;Muldraugh, KY", Set(beside, "MyTown").MapValue);
    }

    [Fact]
    public void ApplyRefusesErrors()
    {
        var all = Sample();
        var cfg = ServerConfig.Open(ServerProfile, "test");
        var before = File.ReadAllText(cfg.IniPath);
        var plan = ServerMods.Plan(all, ["Future"], cfg.Ini.Get("Map"), cfg.Ini.Get("WorkshopItems"), Game, ServerProfile);
        var r = ServerMods.Apply(cfg, Schema.LoadBundled(), plan, all, null, copyLocal: true);
        Assert.False(r.Ok);
        Assert.Equal(before, File.ReadAllText(cfg.IniPath));
    }
}
