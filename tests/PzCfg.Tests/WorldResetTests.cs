using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

public sealed class WorldResetTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pzcfg-reset-" + Guid.NewGuid().ToString("N"));

    public WorldResetTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private static WorldReset.BasementsData Sample() => new()
    {
        Head1 = 1, Head2 = 7,
        Placements = [("lot_basement_house_01", 100, 200, -1, 10, 12)],
        Buildings = [[new ResetRoom("basement", -1, [[100, 200, 10, 12]])]],
    };

    private string Mod(string id, string json)
    {
        var dir = Path.Combine(_root, "mods", id, "42");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, WorldReset.FileName), json);
        return Path.GetDirectoryName(dir)!;
    }

    private const string Plan = """
        {"api": 1, "basements": [{"name": "lot_bunker", "x": 8153, "y": 12340, "z": -17, "w": 20, "h": 10,
          "rooms": [{"name": "hall", "level": -13, "rects": [[8160, 12345, 5, 4]]}, {"name": "store", "level": -14, "rects": [[8155, 12341, 3, 3], [8158, 12341, 2, 2]]}]}],
         "edits": [], "chunks": [[1019, 1542], [1020, 1542]]}
        """;

    [Fact]
    public void BasementsFileRoundTrips()
    {
        var bytes = WorldReset.WriteBasements(Sample());
        Assert.Equal("BSMT"u8.ToArray(), bytes[..4]);
        var back = WorldReset.ReadBasements(bytes);
        Assert.Equal((1, 7), (back.Head1, back.Head2));
        Assert.Equal(Sample().Placements, back.Placements);
        Assert.Equal([100, 200, 10, 12], back.Buildings[0][0].Rects[0]);
        Assert.Equal(bytes, WorldReset.WriteBasements(back));
        Assert.Throws<InvalidDataException>(() => WorldReset.ReadBasements(new byte[20]));
    }

    [Fact]
    public void MergeAddsSkipsAndRefuses()
    {
        var plan = WorldReset.Read(Mod("m", Plan), "m")!;
        Assert.Equal(2, plan.Chunks.Count);
        var (d, added, present, refused) = WorldReset.Merge(Sample(), [plan]);
        Assert.Equal(["m: lot_bunker"], added);
        Assert.Equal(2, d.Placements.Count);
        Assert.Equal(2, d.Buildings.Count);
        Assert.Equal(2, d.Buildings[1].Count);
        // the same again: already there
        (_, added, present, _) = WorldReset.Merge(d, [plan]);
        Assert.Empty(added);
        Assert.Equal(["m: lot_bunker"], present);
        // another basement on that place: refused
        var other = plan with { ModId = "o", Basements = [plan.Basements[0] with { Name = "lot_other", X = 8160 }] };
        (_, added, _, refused) = WorldReset.Merge(d, [other]);
        Assert.Empty(added);
        Assert.Equal("lot_bunker", Assert.Single(refused).Overlaps);
    }

    [Fact]
    public void ApplyWritesTheSaveAndRemembersIt()
    {
        var save = Path.Combine(_root, "save");
        Directory.CreateDirectory(Path.Combine(save, "map", "1019"));
        File.WriteAllBytes(Path.Combine(save, "map", "1019", "1542.bin"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(save, "map", "1019", "1543.bin"), [1, 2, 3]);  // not in the plan: stays
        var bin = Path.Combine(save, WorldReset.BasementsFile);
        File.WriteAllBytes(bin, WorldReset.WriteBasements(Sample()));
        var mod = Mod("m", Plan);
        var plan = WorldReset.Read(mod, "m")!;
        File.SetLastWriteTimeUtc(plan.File, File.GetLastWriteTimeUtc(bin).AddMinutes(-5));  // the world is newer, but lacks the basement

        Assert.Equal(["m"], WorldReset.Pending(save, [plan]).Select(p => p.ModId));
        var dry = WorldReset.Apply(save, [plan], dryRun: true);
        Assert.Equal(["m: lot_bunker"], dry.Added);
        Assert.Equal([Path.Combine("map", "1019", "1542.bin")], dry.Chunks);
        Assert.True(File.Exists(Path.Combine(save, "map", "1019", "1542.bin")));  // a dry run changes nothing

        var done = WorldReset.Apply(save, [plan], dryRun: false);
        Assert.Equal(dry.Added, done.Added);
        Assert.False(File.Exists(Path.Combine(save, "map", "1019", "1542.bin")));
        Assert.True(File.Exists(Path.Combine(save, "map", "1019", "1543.bin")));
        Assert.Equal(2, WorldReset.ReadBasements(File.ReadAllBytes(bin)).Placements.Count);
        Assert.Empty(WorldReset.Pending(save, [plan]));  // remembered

        // A changed plan is pending again; a world made with the mod (newer, basement in it) is not
        File.WriteAllText(plan.File, Plan.Replace("[1020, 1542]", "[1021, 1542]"));
        var changed = WorldReset.Read(mod, "m")!;
        File.Delete(Path.Combine(save, WorldReset.MarkerName));
        File.SetLastWriteTimeUtc(changed.File, File.GetLastWriteTimeUtc(bin).AddMinutes(-5));
        Assert.Empty(WorldReset.Pending(save, [changed]));
        File.SetLastWriteTimeUtc(changed.File, File.GetLastWriteTimeUtc(bin).AddMinutes(5));
        Assert.Single(WorldReset.Pending(save, [changed]));
    }

    [Fact]
    public void RefreshTellsFirstAndCopiesTheWorldBeforeItWrites()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Server"));
        var ini = Path.Combine(_root, "Server", "srv.ini");
        File.WriteAllText(ini, "Mods=m;absent\nMap=Muldraugh, KY\n");
        File.WriteAllText(Path.Combine(_root, "Server", "srv_SandboxVars.lua"), "SandboxVars = {\n    VERSION = 6,\n}\n");
        var root = Mod("m", Plan);
        List<ModInfo> mods = [new("m", "M", root, [], null) { MapFolders = ["Town"] }];
        var cfg = ServerConfig.Open(_root, "srv");
        Assert.Null(WorldRefresh.Preview(cfg, mods).Result);  // no world yet

        var save = Save(Path.Combine("Saves", "Multiplayer", "srv"), 1_700_000_000, (1019, 1542), (1019, 1543));
        var chunk = Path.Combine(save, Bin(1019, 1542));
        var dry = WorldRefresh.Preview(cfg, mods);
        Assert.Equal(["Town"], dry.Unread);
        Assert.Equal(["m: lot_bunker"], dry.Result!.Added);
        Assert.Null(dry.Backup);

        var refused = WorldRefresh.Apply(cfg, mods);  // the server does not read the mod's map: nothing is touched
        Assert.Equal((1, null, null), (refused.Unread.Count, refused.Result, refused.Backup));
        Assert.True(File.Exists(chunk));
        Assert.Empty(WorldBackups.List(_root, "srv"));

        File.WriteAllText(ini, "Mods=m;absent\nMap=Town;Muldraugh, KY\n");
        cfg = ServerConfig.Open(_root, "srv");
        var done = WorldRefresh.Apply(cfg, mods);
        Assert.Empty(done.Unread);
        Assert.Equal([Bin(1019, 1542)], done.Result!.Chunks);
        Assert.False(done.WholeMap);
        Assert.False(File.Exists(chunk));
        Assert.True(File.Exists(Path.Combine(save, Bin(1019, 1543))));
        Assert.True(File.Exists(Path.Combine(done.Backup!.Path, Bin(1019, 1542))));
        Assert.Null(WorldRefresh.Apply(cfg, mods).Result);  // nothing left to bring in, and no second copy
        Assert.Single(WorldBackups.List(_root, "srv"));

        // A new build whose places nobody has seen: no copy, and it is not asked for once players have been there.
        File.WriteAllText(Path.Combine(root, "42", WorldReset.FileName), Plan.Replace("[1019, 1542]", "[1030, 1542]"));
        Assert.Null(WorldRefresh.Apply(cfg, mods).Result);
        Assert.Single(WorldBackups.List(_root, "srv"));
        Save(Path.Combine("Saves", "Multiplayer", "srv"), 1_700_000_000, (1030, 1542));
        Assert.Null(WorldRefresh.Preview(cfg, mods).Result);
    }

    private const string MapPlan = """
        {"api": 1, "basements": [], "edits": [], "chunks": [[5, 5]], "cells": [[2, 3], [-1, 0]], "new_world": ["zones"], "inside": [[70, 100]],
         "ids": {"map": "aaa", "zones": "zzz"}, "seen": {"map": {"id": "aaa", "at": 1000}, "zones": {"id": "zzz", "at": 3000}}}
        """;

    private string Save(string name, long made, params (int X, int Y)[] chunks)
    {
        var save = Path.Combine(_root, name);
        Directory.CreateDirectory(save);
        foreach (var (x, y) in chunks)
        {
            Directory.CreateDirectory(Path.Combine(save, "map", x.ToString()));
            File.WriteAllBytes(Path.Combine(save, "map", x.ToString(), y + ".bin"), [1]);
        }
        var bin = Path.Combine(save, WorldReset.BasementsFile);
        File.WriteAllBytes(bin, WorldReset.WriteBasements(Sample()));
        File.SetLastWriteTimeUtc(bin, DateTimeOffset.FromUnixTimeSeconds(made).UtcDateTime);
        return save;
    }

    private static string Bin(int x, int y) => Path.Combine("map", x.ToString(), y + ".bin");

    [Fact]
    public void AWorldOlderThanTheNewMapForgetsItsCellsAndAYoungerOneOnlyTheChanges()
    {
        var plan = WorldReset.Read(Mod("city", MapPlan), "city")!;
        Assert.Equal([(2, 3), (-1, 0)], plan.Cells);
        Assert.False(plan.OnlyNewWorld);
        // cell 2,3 is chunks 64..95, 96..127; cell -1,0 is chunks -32..-1, 0..31
        (int, int)[] seen = [(5, 5), (64, 96), (95, 127), (96, 100), (64, 95), (-32, 0), (-1, 31), (-33, 0), (70, 100)];
        var old = Save("old", 500, seen);
        var pending = WorldReset.Pending(old, [plan]);
        Assert.Equal([Bin(-32, 0), Bin(-1, 31), Bin(5, 5), Bin(64, 96), Bin(70, 100), Bin(95, 127)], WorldReset.Apply(old, pending, dryRun: true).Chunks);
        Assert.Equal(["zones"], WorldReset.NeedNewWorld(old, [plan])["city"]);

        // made with the map, before the last build and the zones: only what changed; the players' houses elsewhere on the map stay
        var mid = Save("mid", 2000, seen);
        pending = WorldReset.Pending(mid, [plan]);
        Assert.Equal([Bin(5, 5), Bin(70, 100)], WorldReset.Apply(mid, pending, dryRun: true).Chunks);
        Assert.Equal(["zones"], WorldReset.NeedNewWorld(mid, [plan])["city"]);
        Assert.Empty(WorldReset.NeedNewWorld(Save("young", 4000), [plan]));

        // once the old world took the map, another build of the same map asks only for its changes
        WorldReset.Apply(old, WorldReset.Pending(old, [plan]), dryRun: false);
        Assert.Equal(500, new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(old, WorldReset.BasementsFile))).ToUnixTimeSeconds());
        Assert.Empty(WorldReset.Pending(old, [plan]));
        Assert.Equal(["zones"], WorldReset.NeedNewWorld(old, [plan])["city"]);
        var next = WorldReset.Read(Mod("city", MapPlan.Replace("[[70, 100]]", "[[71, 100]]")), "city")!;
        var again = Assert.Single(WorldReset.Pending(old, [next]));
        Assert.Empty(again.Cells);
        Assert.Equal([(5, 5), (71, 100)], again.Chunks);
        // a new map (another id) is all to be taken again
        var other = WorldReset.Read(Mod("city", MapPlan.Replace("aaa", "bbb")), "city")!;
        Assert.Equal(2, Assert.Single(WorldReset.Pending(old, [other])).Cells.Count);
    }

    [Theory]
    [InlineData("alone")]
    [InlineData("town")]
    public void AWorldOfItsOwnOrATownInPlaceOfTheGamesNeedsANewWorld(string why)
    {
        var plan = WorldReset.Read(Mod("own", MapPlan.Replace("[\"zones\"]", $"[\"{why}\", \"zones\"]")), "own")!;
        var old = Save("old", 500);
        Assert.True(Assert.Single(WorldReset.Pending(old, [plan])).OnlyNewWorld);
        Assert.Equal([why, "zones"], WorldReset.NeedNewWorld(old, [plan])["own"]);
        WorldReset.RememberFree(old, [plan]);  // nobody was there, but the map will not appear by itself
        Assert.Single(WorldReset.Pending(old, [plan]));
        Assert.Equal(["zones"], WorldReset.NeedNewWorld(Save("mid", 2000), [plan])["own"]);
        Assert.Empty(WorldReset.NeedNewWorld(Path.Combine(_root, "noworld"), [plan]));
    }

    [Fact]
    public void AWorldMadeWithAMapCopiedByHandKeepsThePlayersPlaces()
    {
        var mod = Mod("city", MapPlan.Replace(", \"zones\": {\"id\": \"zzz\", \"at\": 3000}", "").Replace("\"seen\": {\"map\": {\"id\": \"aaa\", \"at\": 1000}}", "\"x\": 1"));
        File.SetLastWriteTimeUtc(Path.Combine(mod, "42", WorldReset.FileName), DateTimeOffset.FromUnixTimeSeconds(1500).UtcDateTime);
        var plan = WorldReset.Read(mod, "city")!;
        Assert.Empty(WorldReset.Pending(Save("with", 2000, (64, 96), (5, 5)), [plan]));
        Assert.Equal([Bin(5, 5), Bin(64, 96)], WorldReset.ChunkFiles(Save("before", 1000, (64, 96), (5, 5)), WorldReset.Pending(Save("before", 1000), [plan])));
    }

    [Fact]
    public void AWorldCutShortIsAReadableError()
    {
        var bytes = WorldReset.WriteBasements(Sample());
        Assert.Throws<InvalidDataException>(() => WorldReset.ReadBasements(bytes[..^3]));
        Assert.Throws<InvalidDataException>(() => WorldReset.ReadBasements(bytes[..20]));
    }

    [Fact]
    public void WhereNobodyHasBeenNothingIsOfferedLater()
    {
        var plan = WorldReset.Read(Mod("city", MapPlan), "city")!;
        var save = Save("s", 500, (300, 300));
        WorldReset.RememberFree(save, [plan]);
        // players go there now, with the mod: these places are already the new map
        Directory.CreateDirectory(Path.Combine(save, "map", "64"));
        File.WriteAllBytes(Path.Combine(save, "map", "64", "96.bin"), [1]);
        Assert.Empty(WorldReset.Pending(save, [plan]));

        var been = Save("been", 500, (64, 96));
        WorldReset.RememberFree(been, [plan]);
        Assert.Single(WorldReset.Pending(been, [plan]));  // somebody was there before the mod: still to do
    }

    // ---- prints of the chunks (editor 0.7.1) and the note shared with the editor, worlded.json in the world ----

    private const string Town = """{"api": 1, "basements": [], "edits": [], "chunks": [[5, 5], [6, 5]], "cells": [[2, 3]], "inside": [[70, 100]], "ids": {"map": "aaa", "zones": ""}, "seen": {}}""";
    private static string Marked(string marks) => Town.Replace(""", "ids":""", $$""", "marks": {{{marks}}}, "ids":""");
    private const string Marks = """ "5,5": "a", "6,5": "b", "70,100": "c" """;

    private ResetPlan TownPlan(string json) => WorldReset.Read(Mod("town", json), "town")!;
    private static string Note(string save) => Path.Combine(save, WorldReset.NoteName);

    [Fact]
    public void AfterTheFirstTimeOnlyChangedPlacesAreMadeAgain()
    {
        var save = Save("s", 500, (5, 5), (6, 5), (7, 5), (70, 100), (65, 97));
        var first = TownPlan(Marked(Marks));
        WorldReset.Apply(save, WorldReset.Pending(save, [first]), dryRun: false);
        Assert.Empty(WorldReset.Pending(save, [first]));
        // the note is the editor's: {id: {map, zones, marks}}
        var n = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Note(save)))!["town"]!;
        Assert.Equal(("aaa", "", "c", 3), ((string?)n["map"], (string?)n["zones"], (string?)n["marks"]!["70,100"], n["marks"]!.AsObject().Count));

        // 5,5 stays, 6,5 is another, 70,100 is not in the project any more, 7,5 is new
        var next = Assert.Single(WorldReset.Pending(save, [TownPlan(Marked(""" "5,5": "a", "6,5": "B", "7,5": "d" """))]));
        Assert.Equal([(6, 5), (7, 5), (70, 100)], next.Chunks);
        Assert.Empty(next.Cells);
        // another map: its cells are whole again, what changed outside them is asked for
        var other = Assert.Single(WorldReset.Pending(save, [TownPlan(Marked(""" "5,5": "a", "6,5": "b", "70,100": "z" """).Replace("aaa", "bbb"))]));
        Assert.Equal([(2, 3)], other.Cells);
        Assert.Empty(other.Chunks);
    }

    [Fact]
    public void AModSavedAgainWithPrintsIsNotAnotherPlan()
    {
        var save = Save("s", 500, (5, 5), (6, 5), (70, 100));
        WorldReset.Apply(save, WorldReset.Pending(save, [TownPlan(Town)]), dryRun: false);
        Assert.False(File.Exists(Note(save)));
        foreach (var (x, y) in new[] { (5, 5), (6, 5) }) File.WriteAllBytes(Path.Combine(save, Bin(x, y)), [1]);  // players built there since
        var same = TownPlan(Marked(Marks));
        Assert.Empty(WorldReset.Pending(save, [same]));
        // Its prints are noted when it goes onto the server: the build after it asks only for what it changes
        WorldReset.RememberFree(save, [same]);
        Assert.Equal([(6, 5)], Assert.Single(WorldReset.Pending(save, [TownPlan(Marked(Marks.Replace("\"b\"", "\"B\"")))])).Chunks);
        // a really different plan is still offered to a world without the note
        File.Delete(Note(save));
        Assert.Single(WorldReset.Pending(save, [TownPlan(Marked(Marks).Replace("[6, 5]", "[8, 5]"))]));
    }

    [Fact]
    public void WhatTheEditorBroughtIntoTheWorldIsNotOfferedAgain()
    {
        var save = Save("s", 500, (5, 5), (6, 5), (70, 100), (65, 97));
        var plan = TownPlan(Marked(Marks));
        File.WriteAllText(Note(save), $$"""{"Other": {"map": "", "marks": {"1,1": "x"} }, "town": {"map": "aaa", "zones": "", "marks": {{{Marks}}} } }""");
        Assert.Empty(WorldReset.Pending(save, [plan]));
        var next = TownPlan(Marked(Marks.Replace("\"a\"", "\"A\"")));
        var todo = WorldReset.Pending(save, [next]);
        Assert.Equal([Bin(5, 5)], WorldReset.Apply(save, todo, dryRun: false).Chunks);
        Assert.Contains("Other", File.ReadAllText(Note(save)));  // other mods' notes stay
        // back to the first build: applied here once, but the world has the later one now
        Assert.Equal([(5, 5)], Assert.Single(WorldReset.Pending(save, [TownPlan(Marked(Marks))])).Chunks);
        // an unreadable note is no note
        File.WriteAllText(Note(save), "[broken");
        Assert.Empty(WorldReset.Pending(save, [next]));
    }

    [Fact]
    public void SinceWhenTheGameHasTheMapIsKeptWhileTheMapIsTheSame()
    {
        const string noSeen = """{"api": 1, "basements": [], "chunks": [[1, 1]], "cells": [[2, 3]], "ids": {"map": "aaa", "zones": ""}}""";
        long Since(string dir) => WorldReset.Read(dir, "x")!.Ids["map"].Since;
        var first = Mod("a", noSeen);
        WorldReset.KeepSeen(null, first, 700, _root);
        Assert.Equal(700, Since(first));
        var second = Mod("b", noSeen.Replace("}}", """}, "seen": {"map": {"id": "aaa", "at": 900}}}"""));
        var file = Path.Combine(second, "42", WorldReset.FileName);
        var built = File.GetLastWriteTimeUtc(file).AddHours(-1);
        File.SetLastWriteTimeUtc(file, built);
        Assert.Equal(900, Since(second));
        var hash = WorldReset.Read(second, "x")!.Sha256;
        WorldReset.KeepSeen(first, second, 1000, _root);
        Assert.Equal(700, Since(second));
        Assert.Equal(built, File.GetLastWriteTimeUtc(file));
        Assert.Equal(hash, WorldReset.Read(second, "x")!.Sha256);  // the date alone is not another plan
        // An old copy from before this was kept: the world may have been made with it, so its own date counts
        var plain = Mod("p", noSeen);
        File.SetLastWriteTimeUtc(Path.Combine(plain, "42", WorldReset.FileName), DateTimeOffset.FromUnixTimeSeconds(600).UtcDateTime);
        Assert.Equal(600, Since(plain));
        var newer = Mod("n", noSeen);
        WorldReset.KeepSeen(plain, newer, 1000, _root);
        Assert.Equal(600, Since(newer));
        var third = Mod("c", noSeen.Replace("aaa", "bbb"));
        WorldReset.KeepSeen(second, third, 1200, _root);
        Assert.Equal(1200, Since(third));
    }

    [Fact]
    public void ANoteAboutAnotherComputersGameIsNotTakenForTheServers()
    {
        // The editor's own numbers: hashlib.sha1(os.path.normcase(os.path.abspath(profile)).encode()).hexdigest()[:12]
        Assert.Equal("5a6f9ddbe2b0", WorldReset.Where(@"C:\Users\Player\Zomboid"));
        Assert.Equal("08054a371563", WorldReset.Where(@"D:/Ігри/Сервер ЇЖАК\Profile\\"));

        const string note = """{"api": 1, "basements": [], "chunks": [[1, 1]], "cells": [[2, 3]], "ids": {"map": "aaa", "zones": ""}, "seen": {"map": {"id": "aaa", "at": 100}}, "where": "WHERE"}""";
        var profile = _root;
        long Since(string dir) => WorldReset.Read(dir, "x")!.Ids["map"].Since;
        string At(string dir) => Path.Combine(dir, "42", WorldReset.FileName);

        // Installed by the editor into this very game: its date counts.
        var here = Mod("here", note.Replace("WHERE", WorldReset.Where(profile)));
        WorldReset.KeepSeen(null, here, 700, profile);
        Assert.Equal(100, Since(here));
        // Into the author's own game before: the server has the map only from now on.
        var there = Mod("there", note.Replace("WHERE", "5a6f9ddbe2b0"));
        File.SetLastWriteTimeUtc(At(there), DateTimeOffset.FromUnixTimeSeconds(500).UtcDateTime);
        Assert.Equal(500, Since(there));   // copied by hand: the time of its file
        var hash = WorldReset.Read(there, "x")!.Sha256;
        WorldReset.KeepSeen(null, there, 700, profile);
        Assert.Equal(700, Since(there));
        Assert.Contains(WorldReset.Where(profile), File.ReadAllText(At(there)));   // the editor trusts the note here
        Assert.Equal(hash, WorldReset.Read(there, "x")!.Sha256);
        // The markers in worlds made up to date by older versions of the app (no "where" then) stay good.
        Assert.Equal(hash, WorldReset.Read(Mod("old", note.Replace(", \"where\": \"WHERE\"", "")), "x")!.Sha256);
    }

    [Fact]
    public void NoPlanOrUnknownFormat()
    {
        Assert.Null(WorldReset.Read(Path.Combine(_root, "none"), "x"));
        Assert.Null(WorldReset.Read(Mod("v2", """{"api": 2, "basements": [], "chunks": [[1, 2]]}"""), "v2"));
        Assert.Null(WorldReset.Read(Mod("empty", """{"api": 1, "basements": [], "chunks": []}"""), "empty"));
        Assert.Empty(WorldReset.Pending(Path.Combine(_root, "noworld"), [WorldReset.Read(Mod("m2", Plan), "m2")!]));
    }
}
