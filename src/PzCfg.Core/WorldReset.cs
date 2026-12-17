using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PzCfg.Core;

public sealed record ResetRoom(string Name, int Level, IReadOnlyList<int[]> Rects);

/// <summary>One basement as the game keeps it in map_basements.bin: its placement and its building's rooms (world squares).</summary>
public sealed record ResetBasement(string Name, int X, int Y, int Z, int W, int H, IReadOnlyList<ResetRoom> Rooms);

/// <summary>A world mod's 42\worlded-reset.json: what it changes in a world made before it.</summary>
public sealed record ResetPlan(string ModId, string File, string Sha256, IReadOnlyList<ResetBasement> Basements, IReadOnlyList<(int X, int Y)> Chunks, int Edits);

public sealed record ResetRefused(string ModId, string Name, int X, int Y, string Overlaps, int AtX, int AtY);

/// <summary>What applying the plans does (or did) to a save: basements added or already there, refused ones, chunk files removed.</summary>
public sealed record ResetResult(IReadOnlyList<string> Mods, IReadOnlyList<string> Added, IReadOnlyList<string> Present, IReadOnlyList<ResetRefused> Refused, IReadOnlyList<string> Chunks);

/// <summary>
/// Brings world mods' map changes into a world that already exists (a server's save). The game picks every basement's place
/// once, when it makes the world, and keeps them in the save's map_basements.bin; a chunk (8x8 squares) players have seen is
/// kept in map\&lt;wx&gt;\&lt;wy&gt;.bin and never read from the map again. So the mod's basements are appended to
/// map_basements.bin (the ones there stay as they are) and the chunks its basements and house changes touch are deleted:
/// the game loads them from the map again. What players built in those chunks is lost.
/// The plan comes with the mod (the world editor writes it); the reference is the editor's pzwe/savefix.py.
/// </summary>
public static class WorldReset
{
    public const string FileName = "worlded-reset.json";
    /// <summary>In the save folder: the plans applied to this world, {"mods": {id: sha256}}.</summary>
    public const string MarkerName = "pzss-worlded-reset.json";
    public const string BasementsFile = "map_basements.bin";
    private static readonly byte[] Magic = "BSMT"u8.ToArray();

    /// <summary>The mod's plan, or null when it has none or in a format this app does not know (api 1 only).</summary>
    public static ResetPlan? Read(string modDir, string modId)
    {
        var f = Path.Combine(modDir, "42", FileName);
        try
        {
            if (!File.Exists(f)) return null;
            var bytes = File.ReadAllBytes(f);
            if (JsonNode.Parse(bytes) is not JsonObject j || j["api"]?.GetValue<int>() != 1) return null;
            var basements = (j["basements"] as JsonArray ?? []).OfType<JsonObject>().Select(b => new ResetBasement(
                b["name"]!.GetValue<string>(), b["x"]!.GetValue<int>(), b["y"]!.GetValue<int>(), b["z"]!.GetValue<int>(),
                b["w"]!.GetValue<int>(), b["h"]!.GetValue<int>(),
                (b["rooms"] as JsonArray ?? []).OfType<JsonObject>().Select(r => new ResetRoom(r["name"]!.GetValue<string>(), r["level"]!.GetValue<int>(),
                    (r["rects"] as JsonArray ?? []).OfType<JsonArray>().Select(x => x.Select(v => v!.GetValue<int>()).ToArray()).Where(x => x.Length == 4).ToList())).ToList()))
                .ToList();
            var chunks = (j["chunks"] as JsonArray ?? []).OfType<JsonArray>().Where(c => c.Count == 2)
                .Select(c => (c[0]!.GetValue<int>(), c[1]!.GetValue<int>())).ToList();
            var edits = (j["edits"] as JsonArray)?.Count ?? 0;
            if (basements.Count == 0 && chunks.Count == 0) return null;
            return new ResetPlan(modId, f, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), basements, chunks, edits);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }

    // ---- map_basements.bin: big-endian, Java DataOutput ----

    public sealed class BasementsData
    {
        public int Head1, Head2;
        public List<(string Name, int X, int Y, int Z, int W, int H)> Placements = [];
        public List<List<ResetRoom>> Buildings = [];
    }

    public static BasementsData ReadBasements(byte[] d)
    {
        if (d.Length < 16 || !d.AsSpan(0, 4).SequenceEqual(Magic)) throw new InvalidDataException("not a map_basements.bin");
        var o = 4;
        int I32() { var v = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(o)); o += 4; return v; }
        short I16() { var v = BinaryPrimitives.ReadInt16BigEndian(d.AsSpan(o)); o += 2; return v; }
        string Utf() { var n = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(o)); o += 2; var s = Encoding.UTF8.GetString(d, o, n); o += n; return s; }
        var r = new BasementsData { Head1 = I32(), Head2 = I32() };
        var count = I32();
        for (var i = 0; i < count; i++)
        {
            int x = I32(), y = I32(), z = I32(); int w = I16(), h = I16();
            r.Placements.Add((Utf(), x, y, z, w, h));
        }
        var nb = I32();
        for (var i = 0; i < nb; i++)
        {
            var rooms = new List<ResetRoom>();
            var nr = I16();
            for (var k = 0; k < nr; k++)
            {
                var name = Utf();
                var level = (sbyte)d[o++];
                var nrect = I16();
                var rects = new List<int[]>();
                for (var q = 0; q < nrect; q++) rects.Add([I16(), I16(), I16(), I16()]);
                rooms.Add(new ResetRoom(name, level, rects));
            }
            r.Buildings.Add(rooms);
        }
        return r;
    }

    public static byte[] WriteBasements(BasementsData b)
    {
        using var ms = new MemoryStream();
        var buf = new byte[4];
        void I32(int v) { BinaryPrimitives.WriteInt32BigEndian(buf, v); ms.Write(buf, 0, 4); }
        void I16(int v) { BinaryPrimitives.WriteInt16BigEndian(buf, checked((short)v)); ms.Write(buf, 0, 2); }
        void Utf(string s) { var n = Encoding.UTF8.GetBytes(s); BinaryPrimitives.WriteUInt16BigEndian(buf, checked((ushort)n.Length)); ms.Write(buf, 0, 2); ms.Write(n); }
        ms.Write(Magic);
        I32(b.Head1); I32(b.Head2); I32(b.Placements.Count);
        foreach (var p in b.Placements) { I32(p.X); I32(p.Y); I32(p.Z); I16(p.W); I16(p.H); Utf(p.Name); }
        I32(b.Buildings.Count);
        foreach (var rooms in b.Buildings)
        {
            I16(rooms.Count);
            foreach (var r in rooms)
            {
                Utf(r.Name);
                ms.WriteByte(unchecked((byte)checked((sbyte)r.Level)));
                I16(r.Rects.Count);
                foreach (var x in r.Rects) { I16(x[0]); I16(x[1]); I16(x[2]); I16(x[3]); }
            }
        }
        return ms.ToArray();
    }

    private static bool Overlap((string Name, int X, int Y, int Z, int W, int H) a, ResetBasement b) =>
        a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    /// <summary>
    /// Adds the plans' basements: one already there (same name and place) is skipped, one whose area overlaps a placement
    /// of the save is refused (the game would never put two there). Its rooms become a new building (none when it has none).
    /// </summary>
    public static (BasementsData Data, List<string> Added, List<string> Present, List<ResetRefused> Refused) Merge(BasementsData d, IEnumerable<ResetPlan> plans)
    {
        var have = d.Placements.Select(p => (p.Name, p.X, p.Y, p.Z)).ToHashSet();
        List<string> added = [], present = [];
        List<ResetRefused> refused = [];
        foreach (var plan in plans)
            foreach (var b in plan.Basements)
            {
                if (have.Contains((b.Name, b.X, b.Y, b.Z))) { present.Add(plan.ModId + ": " + b.Name); continue; }
                var hit = d.Placements.Cast<(string Name, int X, int Y, int Z, int W, int H)?>().FirstOrDefault(p => Overlap(p!.Value, b));
                if (hit is { } h) { refused.Add(new ResetRefused(plan.ModId, b.Name, b.X, b.Y, h.Name, h.X, h.Y)); continue; }
                d.Placements.Add((b.Name, b.X, b.Y, b.Z, b.W, b.H));
                if (b.Rooms.Count > 0) d.Buildings.Add(b.Rooms.ToList());
                have.Add((b.Name, b.X, b.Y, b.Z));
                added.Add(plan.ModId + ": " + b.Name);
            }
        return (d, added, present, refused);
    }

    // ---- what is still to do for a save ----

    private static Dictionary<string, string> Marker(string save)
    {
        try
        {
            var f = Path.Combine(save, MarkerName);
            if (File.Exists(f) && JsonNode.Parse(File.ReadAllText(f))?["mods"] is JsonObject m)
                return m.Where(kv => kv.Value is JsonValue).ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return [];
    }

    /// <summary>
    /// The plans this world still lacks. Not one applied here before (same file, by SHA-256), nor one the world was made
    /// with: map_basements.bin newer than the plan and every basement of it already in the save.
    /// </summary>
    public static List<ResetPlan> Pending(string save, IEnumerable<ResetPlan> plans)
    {
        var bin = Path.Combine(save, BasementsFile);
        if (!File.Exists(bin)) return [];  // no world yet (or one the game has not set up): it will be made with the mods
        var done = Marker(save);
        BasementsData? data = null;
        try { data = ReadBasements(File.ReadAllBytes(bin)); } catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException) { }
        var have = data?.Placements.Select(p => (p.Name, p.X, p.Y, p.Z)).ToHashSet() ?? [];
        var binTime = File.GetLastWriteTimeUtc(bin);
        return plans.Where(p => !(done.TryGetValue(p.ModId, out var sha) && sha == p.Sha256)
            && !(binTime > File.GetLastWriteTimeUtc(p.File) && p.Basements.All(b => have.Contains((b.Name, b.X, b.Y, b.Z))))).ToList();
    }

    /// <summary>The save's chunk files the plans would delete (map\wx\wy.bin that exist), as relative paths.</summary>
    public static List<string> ChunkFiles(string save, IEnumerable<ResetPlan> plans) =>
        plans.SelectMany(p => p.Chunks).Distinct().OrderBy(c => c.X).ThenBy(c => c.Y)
            .Select(c => Path.Combine("map", c.X.ToString(System.Globalization.CultureInfo.InvariantCulture), c.Y.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bin"))
            .Where(f => File.Exists(Path.Combine(save, f))).ToList();

    /// <summary>
    /// Applies the plans to a save (the caller has stopped the server and made a backup). <paramref name="dryRun"/>: only say
    /// what it would do. Afterwards the marker remembers each plan by SHA-256.
    /// </summary>
    public static ResetResult Apply(string save, IReadOnlyList<ResetPlan> plans, bool dryRun)
    {
        var bin = Path.Combine(save, BasementsFile);
        List<string> added = [], present = [];
        List<ResetRefused> refused = [];
        if (File.Exists(bin) && plans.Any(p => p.Basements.Count > 0))
        {
            var (data, a, pr, rf) = Merge(ReadBasements(File.ReadAllBytes(bin)), plans);
            (added, present, refused) = (a, pr, rf);
            if (!dryRun && added.Count > 0)
            {
                var tmp = bin + ".pzss-new";
                File.WriteAllBytes(tmp, WriteBasements(data));
                File.Move(tmp, bin, overwrite: true);
            }
        }
        var chunks = ChunkFiles(save, plans);
        if (!dryRun)
        {
            foreach (var c in chunks) File.Delete(Path.Combine(save, c));
            var done = Marker(save);
            foreach (var p in plans) done[p.ModId] = p.Sha256;
            var m = new JsonObject { ["mods"] = new JsonObject(done.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))) };
            File.WriteAllText(Path.Combine(save, MarkerName), m.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        return new ResetResult(plans.Select(p => p.ModId).ToList(), added, present, refused, chunks);
    }
}
