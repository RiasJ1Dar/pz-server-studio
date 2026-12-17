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
    public void NoPlanOrUnknownFormat()
    {
        Assert.Null(WorldReset.Read(Path.Combine(_root, "none"), "x"));
        Assert.Null(WorldReset.Read(Mod("v2", """{"api": 2, "basements": [], "chunks": [[1, 2]]}"""), "v2"));
        Assert.Null(WorldReset.Read(Mod("empty", """{"api": 1, "basements": [], "chunks": []}"""), "empty"));
        Assert.Empty(WorldReset.Pending(Path.Combine(_root, "noworld"), [WorldReset.Read(Mod("m2", Plan), "m2")!]));
    }
}
