using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PzCfg.Core;

public sealed record ResetRoom(string Name, int Level, IReadOnlyList<int[]> Rects);

/// <summary>One basement as the game keeps it in map_basements.bin: its placement and its building's rooms (world squares).</summary>
public sealed record ResetBasement(string Name, int X, int Y, int Z, int W, int H, IReadOnlyList<ResetRoom> Rooms);

/// <summary>A world mod's 42\worlded-reset.json: what it changes in a world made before it.</summary>
public sealed record ResetPlan(string ModId, string File, string Sha256, IReadOnlyList<ResetBasement> Basements, IReadOnlyList<(int X, int Y)> Chunks, int Edits)
{
    /// <summary>Whole cells (256x256 squares) of the mod's new map (editor 0.7.0+).</summary>
    public IReadOnlyList<(int X, int Y)> Cells { get; init; } = [];
    /// <summary>Changes on the new map itself: they matter to a world that already has the map, instead of <see cref="Cells"/>.</summary>
    public IReadOnlyList<(int X, int Y)> Inside { get; init; } = [];
    /// <summary>Why an old world cannot show all of it: "alone", "town", "zones" (only in mods built before editor 0.8.0: since then a mod adds its zones itself).</summary>
    public IReadOnlyList<string> NewWorld { get; init; } = [];
    /// <summary>The map and the zones ("map", "zones"): their id and since when (Unix seconds) the game has these very ones. A mod
    /// copied here by hand does not say it: then since it was built, so that a world made later keeps what players did on the map.</summary>
    public IReadOnlyDictionary<string, (string Id, long Since)> Ids { get; init; } = new Dictionary<string, (string, long)>();
    /// <summary>A print of what the project puts on each chunk (editor 0.7.1+): a world that has the note of an earlier build needs only
    /// the chunks whose print is another one. Empty for an older plan.</summary>
    public IReadOnlyDictionary<(int X, int Y), string> Marks { get; init; } = new Dictionary<(int, int), string>();
    /// <summary>The hash this plan would have without <see cref="Marks"/>: what a world brought up to date before editor 0.7.1 remembers.</summary>
    public string? Sha256WithoutMarks { get; init; }
    public string? MapId => Ids.TryGetValue("map", out var m) ? m.Id : null;
    /// <summary>A world of its own, or a town in place of the game's: an old world cannot take it, only a new one.</summary>
    public bool OnlyNewWorld => NewWorld.Any(w => w != "zones");
}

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
    /// <summary>In the save folder, shared with the world editor (0.7.1+): what of each mod is in this world,
    /// {id: {"map", "zones", "marks": {"wx,wy": print}}}.</summary>
    public const string NoteName = "worlded.json";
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
            var profile = Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modDir))));  // <profile>\mods\<id>
            var basements = (j["basements"] as JsonArray ?? []).OfType<JsonObject>().Select(b => new ResetBasement(
                b["name"]!.GetValue<string>(), b["x"]!.GetValue<int>(), b["y"]!.GetValue<int>(), b["z"]!.GetValue<int>(),
                b["w"]!.GetValue<int>(), b["h"]!.GetValue<int>(),
                (b["rooms"] as JsonArray ?? []).OfType<JsonObject>().Select(r => new ResetRoom(r["name"]!.GetValue<string>(), r["level"]!.GetValue<int>(),
                    (r["rects"] as JsonArray ?? []).OfType<JsonArray>().Select(x => x.Select(v => v!.GetValue<int>()).ToArray()).Where(x => x.Length == 4).ToList())).ToList()))
                .ToList();
            var chunks = Pairs(j["chunks"]);
            var edits = (j["edits"] as JsonArray)?.Count ?? 0;
            var plan = new ResetPlan(modId, f, PlanHash(bytes), basements, chunks, edits)
            {
                Cells = Pairs(j["cells"]), Inside = Pairs(j["inside"]),
                Marks = Prints(j["marks"]), Sha256WithoutMarks = j["marks"] is null ? null : PlanHash(bytes, withoutMarks: true),
                NewWorld = (j["new_world"] as JsonArray ?? []).Select(w => w!.GetValue<string>()).ToList(),
                Ids = (j["ids"] as JsonObject ?? []).Select(kv => (kv.Key, Id: kv.Value?.GetValue<string>())).Where(x => !string.IsNullOrEmpty(x.Id))
                    .ToDictionary(x => x.Key, x => (x.Id!, Since(j, x.Key, x.Id!, profile) ?? Built(f))),
            };
            return basements.Count == 0 && chunks.Count == 0 && plan.Cells.Count == 0 && plan.Inside.Count == 0 && plan.NewWorld.Count == 0 ? null : plan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }

    private static List<(int X, int Y)> Pairs(JsonNode? a) => (a as JsonArray ?? []).OfType<JsonArray>().Where(c => c.Count == 2)
        .Select(c => (c[0]!.GetValue<int>(), c[1]!.GetValue<int>())).ToList();

    private static Dictionary<(int X, int Y), string> Prints(JsonNode? marks)
    {
        var res = new Dictionary<(int, int), string>();
        foreach (var (k, v) in marks as JsonObject ?? [])
            if (k.Split(',') is [var x, var y] && int.TryParse(x, CultureInfo.InvariantCulture, out var wx) && int.TryParse(y, CultureInfo.InvariantCulture, out var wy))
                res[(wx, wy)] = v?.GetValue<string>() ?? "";
        return res;
    }

    /// <summary>
    /// Which game "seen" is about, as the editor writes it (from 0.9.0) in "where": a mod carried to a server takes the note of its
    /// maker's computer along, and that one says nothing about the server.
    /// </summary>
    public static string Where(string profile) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToLowerInvariant())))[..12].ToLowerInvariant();

    private static long? Since(JsonObject plan, string what, string id, string? profile) =>
        plan["where"]?.GetValue<string>() is { } w && (profile is null || w != Where(profile)) ? null
        : plan["seen"]?[what] is JsonObject s && s["id"]?.GetValue<string>() == id ? s["at"]?.GetValue<long>() : null;

    private static long Built(string planFile) => new DateTimeOffset(File.GetLastWriteTimeUtc(planFile)).ToUnixTimeSeconds();

    /// <summary>The plan file's SHA-256 without "seen" and "where", which only say since when which game has the map: the same plan with another date is the same plan.
    /// Without "seen" it is the hash of the file as it is (what the markers of older versions hold), unless <paramref name="asJson"/>:
    /// then only the contents count, for comparing the editor's file with its copy, which has got "seen" here.
    /// <paramref name="withoutMarks"/>: see <see cref="ResetPlan.Sha256WithoutMarks"/>.</summary>
    public static string PlanHash(byte[] bytes, bool asJson = false, bool withoutMarks = false)
    {
        try
        {
            if (JsonNode.Parse(bytes) is JsonObject j && (j.Remove("seen") | j.Remove("where") | (withoutMarks && j.Remove("marks")) || asJson)) bytes = Encoding.UTF8.GetBytes(j.ToJsonString());
        }
        catch (JsonException) { }
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    /// <summary>
    /// Before a new build goes in place of the old one: since when the game has this very map and these zones. Kept from the
    /// old copy while they stay the same (a world made in between has them), else what the editor wrote about this very game, else now.
    /// </summary>
    public static void KeepSeen(string? oldMod, string newMod, long now, string profile)
    {
        var f = Path.Combine(newMod, "42", FileName);
        try
        {
            if (!File.Exists(f) || JsonNode.Parse(File.ReadAllBytes(f)) is not JsonObject j || j["ids"] is not JsonObject ids) return;
            JsonObject? old = null;
            try { if (oldMod is not null && Path.Combine(oldMod, "42", FileName) is var o && File.Exists(o)) old = JsonNode.Parse(File.ReadAllBytes(o)) as JsonObject; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            var seen = new JsonObject();
            foreach (var (what, node) in ids)
                if (node?.GetValue<string>() is { Length: > 0 } id)
                    seen[what] = new JsonObject { ["id"] = id, ["at"] = (old is null ? null : Since(old, what, id, profile)) ?? (old?["ids"]?[what]?.GetValue<string>() == id ? Built(Path.Combine(oldMod!, "42", FileName)) : (long?)null) ?? Since(j, what, id, profile) ?? now };
            var where = Where(profile);
            if (JsonNode.DeepEquals(seen, j["seen"]) && j["where"]?.GetValue<string>() == where) return;
            j["seen"] = seen;
            j["where"] = where;
            var time = File.GetLastWriteTimeUtc(f);
            File.WriteAllText(f, j.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.SetLastWriteTimeUtc(f, time);  // when it was built still counts (Pending)
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException) { }  // not a plan this app knows: left as it is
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
        try { return ParseBasements(d); }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException) { throw new InvalidDataException("map_basements.bin is cut short", ex); }
    }

    private static BasementsData ParseBasements(byte[] d)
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

    /// <summary>What the marker remembers: "mods" (the plans applied, by hash) or "maps" (the new maps this world has got).</summary>
    private static Dictionary<string, string> Marker(string save, string what = "mods")
    {
        try
        {
            var f = Path.Combine(save, MarkerName);
            if (File.Exists(f) && JsonNode.Parse(File.ReadAllText(f))?[what] is JsonObject m)
                return m.Where(kv => kv.Value is JsonValue).ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return [];
    }

    private static void Remember(string save, IEnumerable<ResetPlan> plans)
    {
        Dictionary<string, string> done = Marker(save), maps = Marker(save, "maps");
        foreach (var p in plans)
        {
            done[p.ModId] = p.Sha256;
            if (p.MapId is { } id) maps[p.ModId] = id;
        }
        static JsonObject Node(Dictionary<string, string> d) => new(d.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
        var m = new JsonObject { ["mods"] = Node(done) };
        if (maps.Count > 0) m["maps"] = Node(maps);
        File.WriteAllText(Path.Combine(save, MarkerName), m.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        WriteNote(save, plans);
    }

    /// <summary>What <see cref="NoteName"/> says about a mod.</summary>
    private sealed record Noted(string? Map, IReadOnlyDictionary<(int X, int Y), string> Marks)
    {
        /// <summary>The chunks whose contents differ from the plan's, also those where the project has nothing any more.</summary>
        public List<(int X, int Y)> Changed(ResetPlan p)
        {
            var now = p.Marks.Count > 0 ? p.Marks : p.Chunks.Concat(p.Inside).Distinct().ToDictionary(c => c, _ => "");  // an older plan only names them
            return Marks.Keys.Union(now.Keys).Where(c => Marks.GetValueOrDefault(c) != now.GetValueOrDefault(c)).Order().ToList();
        }

        public bool Same(ResetPlan p) => (Map ?? "") == (p.MapId ?? "") && Changed(p).Count == 0;
    }

    private static JsonObject NoteFile(string save)
    {
        try
        {
            var f = Path.Combine(save, NoteName);
            if (File.Exists(f) && JsonNode.Parse(File.ReadAllText(f)) is JsonObject j) return j;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    private static Dictionary<string, Noted> Notes(string save)
    {
        var res = new Dictionary<string, Noted>();
        foreach (var (id, node) in NoteFile(save))
            try
            {
                if (node is JsonObject n && n["marks"] is JsonObject marks) res[id] = new Noted(n["map"]?.GetValue<string>(), Prints(marks));
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { }  // not a note this app knows
        return res;
    }

    /// <summary>A plan without prints leaves no note: the next build, with them, would look all new.</summary>
    private static void WriteNote(string save, IEnumerable<ResetPlan> plans)
    {
        var note = NoteFile(save);
        var changed = false;
        foreach (var p in plans)
        {
            if (p.Marks.Count == 0) { changed |= note.Remove(p.ModId); continue; }
            string Id(string what) => p.Ids.TryGetValue(what, out var i) ? i.Id : "";
            note[p.ModId] = new JsonObject
            {
                ["map"] = Id("map"), ["zones"] = Id("zones"),
                ["marks"] = new JsonObject(p.Marks.Select(m => KeyValuePair.Create(string.Create(CultureInfo.InvariantCulture, $"{m.Key.X},{m.Key.Y}"), (JsonNode?)m.Value))),
            };
            changed = true;
        }
        if (!changed) return;
        var f = Path.Combine(save, NoteName);
        File.WriteAllText(f + ".pzss-new", note.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(f + ".pzss-new", f, overwrite: true);
    }

    /// <summary>
    /// When the world was made (Unix seconds): the game writes map_basements.bin once, then. This app writes it too
    /// (older versions did not keep its time), so in a world with the marker the folder's own date counts when it is earlier.
    /// </summary>
    private static long Made(string save)
    {
        var at = File.GetLastWriteTimeUtc(Path.Combine(save, BasementsFile));
        if ((File.Exists(Path.Combine(save, MarkerName)) || File.Exists(Path.Combine(save, NoteName))) && Directory.GetCreationTimeUtc(save) is var born && born < at) at = born;
        return new DateTimeOffset(at).ToUnixTimeSeconds();
    }

    /// <summary>
    /// The plan for this world (savefix.later in the editor): a world made when the game already had this very map, or one that
    /// took the map here before, keeps its cells, and only the changes on the map are left; the same for the zones.
    /// </summary>
    public static ResetPlan Later(ResetPlan p, long made, string? tookMap = null)
    {
        bool Had(string what) => p.Ids.TryGetValue(what, out var i) && (made > i.Since || (what == "map" && i.Id == tookMap));
        bool map = Had("map"), zones = Had("zones");
        return p with
        {
            Chunks = map ? p.Chunks.Concat(p.Inside).Distinct().ToList() : p.Chunks,
            Cells = map ? [] : p.Cells,
            NewWorld = p.NewWorld.Where(w => !(w == "zones" ? zones : map)).ToList(),
        };
    }

    /// <summary>The same, with what the world's note says is in it already: then only the chunks changed since are left.</summary>
    private static ResetPlan Later(ResetPlan p, long made, Dictionary<string, string> maps, Noted? noted)
    {
        var q = Later(p, made, noted is null ? maps.GetValueOrDefault(p.ModId) : noted.Map);
        if (noted is null) return q;
        var whole = q.Cells.ToHashSet();
        return q with { Chunks = noted.Changed(p).Where(c => !whole.Contains((c.X >> 5, c.Y >> 5))).ToList() };
    }

    /// <summary>What this world cannot take from the mods, by mod: only a new world shows it ("alone", "town", "zones"). Empty without a world.</summary>
    public static Dictionary<string, IReadOnlyList<string>> NeedNewWorld(string save, IEnumerable<ResetPlan> plans)
    {
        if (!File.Exists(Path.Combine(save, BasementsFile))) return [];
        var made = Made(save);
        var maps = Marker(save, "maps");
        var notes = Notes(save);
        return plans.Select(p => Later(p, made, maps, notes.GetValueOrDefault(p.ModId))).Where(p => p.NewWorld.Count > 0).ToDictionary(p => p.ModId, p => p.NewWorld);
    }

    /// <summary>
    /// Right after mods were put on a stopped server: where nobody has been, their changes simply appear, so such a plan is
    /// done. Without this the places players see later (already with the mod) would be offered for rebuilding.
    /// </summary>
    public static void RememberFree(string save, IReadOnlyCollection<ResetPlan> plans)
    {
        if (!File.Exists(Path.Combine(save, BasementsFile))) return;
        // The same plan as before, now with prints: note them, so that the next build asks only for what it changes.
        Dictionary<string, string> done = Marker(save);
        var notes = Notes(save);
        var same = plans.Where(p => p.Marks.Count > 0 && !notes.ContainsKey(p.ModId) && Applied(p, done, null)).ToList();
        if (same.Count > 0) Remember(save, same);
        var free = Pending(save, plans).Where(p => !p.OnlyNewWorld && Apply(save, [p], dryRun: true) is { Added.Count: 0, Refused.Count: 0, Chunks.Count: 0 }).ToList();
        if (free.Count > 0) Remember(save, free);
    }

    /// <summary>This very plan was brought into the world, and nothing else since (the editor can do it too, and leaves only its note).</summary>
    private static bool Applied(ResetPlan p, Dictionary<string, string> done, Noted? noted) =>
        done.TryGetValue(p.ModId, out var sha) && (noted is null ? sha == p.Sha256 || sha == p.Sha256WithoutMarks : sha == p.Sha256 && noted.Same(p));

    /// <summary>
    /// The plans this world still lacks. Not one applied here before (same file, by SHA-256), nor one the world was made
    /// with: map_basements.bin newer than the plan and every basement of it already in the save. As <see cref="Later"/> leaves
    /// them for this world; the ones only a new world can take are among them (<see cref="ResetPlan.OnlyNewWorld"/>).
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
        var made = Made(save);
        var maps = Marker(save, "maps");
        var notes = Notes(save);
        return plans.Where(p => !Applied(p, done, notes.GetValueOrDefault(p.ModId)))
            .Select(p => Later(p, made, maps, notes.GetValueOrDefault(p.ModId)))
            .Where(p => p.Cells.Count > 0 || p.OnlyNewWorld  // made before this map, whenever the mod was built
                || !((notes.ContainsKey(p.ModId) ? p.Chunks.Count == 0 : binTime > File.GetLastWriteTimeUtc(p.File))
                    && p.Basements.All(b => have.Contains((b.Name, b.X, b.Y, b.Z))))).ToList();
    }

    /// <summary>The save's chunk files the plans would delete (map\wx\wy.bin that exist: their chunks and those of their cells), as relative paths.</summary>
    public static List<string> ChunkFiles(string save, IReadOnlyCollection<ResetPlan> plans)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string Rel((int X, int Y) c) => Path.Combine("map", c.X.ToString(inv), c.Y.ToString(inv) + ".bin");
        var chunks = plans.SelectMany(p => p.Chunks).Where(c => File.Exists(Path.Combine(save, Rel(c)))).ToHashSet();
        foreach (var column in plans.SelectMany(p => p.Cells).Distinct().GroupBy(c => c.X, c => c.Y))
        {
            var rows = column.ToHashSet();
            for (var wx = column.Key * CellChunks; wx < (column.Key + 1) * CellChunks; wx++)
            {
                var dir = Path.Combine(save, "map", wx.ToString(inv));
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*.bin"))
                    if (int.TryParse(Path.GetFileNameWithoutExtension(f), System.Globalization.NumberStyles.AllowLeadingSign, inv, out var wy)
                        && rows.Contains((int)Math.Floor((double)wy / CellChunks))) chunks.Add((wx, wy));
            }
        }
        return chunks.OrderBy(c => c.X).ThenBy(c => c.Y).Select(Rel).ToList();
    }

    /// <summary>A cell is 256x256 squares, 32x32 chunks.</summary>
    private const int CellChunks = 32;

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
                File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(bin));  // its time says when the world was made
                File.Move(tmp, bin, overwrite: true);
            }
        }
        var chunks = ChunkFiles(save, plans);
        if (!dryRun)
        {
            foreach (var c in chunks) File.Delete(Path.Combine(save, c));
            Remember(save, plans);
        }
        return new ResetResult(plans.Select(p => p.ModId).ToList(), added, present, refused, chunks);
    }
}
