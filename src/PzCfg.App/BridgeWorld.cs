using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// The "World" page: the world editor (a separate program) makes basements and map changes as mods; here they go onto
/// the server: copied into the profile's mods folder, turned on in Mods= (with Map= and the Bunker Lift), and a new world.
/// </summary>
public sealed partial class Bridge
{
    private string ProfileModsDir => Path.Combine(_ws.ProfileDir, "mods");

    /// <summary>Where the editor builds its mods: the embedded one's (as it said when it started, else its work folder), or a separate one's.</summary>
    private string? EditorModsDir() =>
        EditorHost is not null
            ? EditorHost.Ready?.ModsDir is { Length: > 0 } m ? m : Path.Combine(_editorWork ?? EmbeddedEditor.WorkDir(_settings), "mods")
            : EditorDir() is { } editor ? WorldEditorApp.ModsDir(editor) : null;

    private string? EditorDir() => WorldEditorApp.Find(_settings.WorldEditorDir, Path.GetDirectoryName(Program.ExePath));

    private string WorldError(InvalidOperationException ex) =>
        ex.Message.StartsWith("world.", StringComparison.Ordinal) || ex.Message.StartsWith("backup.", StringComparison.Ordinal)
            ? Texts.Error(new ValueError(ex.Message)) : ex.Message;

    private static JsonArray BackupsNode(IEnumerable<WorldBackup> list) => new(list.Select(b => (JsonNode)new JsonObject
    {
        ["id"] = b.Id, ["source"] = b.Source, ["time"] = b.Time.ToString("yyyy-MM-dd HH:mm:ss"), ["size"] = b.Size, ["files"] = b.Files, ["path"] = b.Path,
    }).ToArray());

    private JsonObject WorldCopy(string server)
    {
        var cfg = _ws.Open(server);
        try { var b = WorldBackups.Copy(cfg.ProfileDir, cfg.Name); return new JsonObject { ["dir"] = b.Path, ["time"] = b.Time.ToString("yyyy-MM-dd HH:mm:ss") }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    private JsonObject WorldRestore(string server, string id)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["aside"] = WorldBackups.Restore(cfg.ProfileDir, cfg.Name, id) }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    private JsonObject WorldBackupDelete(string server, string id)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["path"] = WorldBackups.Delete(cfg.ProfileDir, cfg.Name, id) }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    private JsonObject BackupSpaceNode(string server)
    {
        var s = BackupSpace.Info(_ws.Open(server));
        return new JsonObject
        {
            ["root"] = s.Root, ["total"] = s.Total,
            ["settings"] = s.Settings, ["settingsCount"] = s.SettingsCount,
            ["worlds"] = s.Worlds, ["worldsCount"] = s.WorldsCount,
            ["mods"] = s.Mods, ["modsCount"] = s.ModsCount,
            ["deleted"] = s.Deleted, ["deletedCount"] = s.DeletedCount,
        };
    }

    /// <summary>The embedded editor's points for a mod built before it wrote worlded-spawns.json, by folder and stamp.</summary>
    private readonly Dictionary<string, (string Key, List<WorldSpawn> Spawns, int Missing)> _editorSpawns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Where players can start in a world mod. A mod without worlded-spawns.json gets its points from the embedded editor
    /// (0.5.3+, api/mod_spawns, counted from its Basements.lua) when it runs; else the guessed lift stop or stairs.
    /// Missing: basements the editor found no point in.
    /// </summary>
    private (List<WorldSpawn> Spawns, int Missing) ModSpawns(string dir)
    {
        var own = WorldMods.Spawns(dir);
        if (!own.Any(x => x.Guess) || EditorHost is not { Running: true, Ready: { } ready } host
            || !Version.TryParse(ready.Version, out var v) || v < new Version(0, 5, 3)) return (own, 0);
        var key = WorldMods.Stamp(dir);
        if (_editorSpawns.TryGetValue(dir, out var c) && c.Key == key) return (c.Spawns, c.Missing);
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            // Bridge calls run on the thread pool (Task.Run in the dispatcher), so waiting here cannot deadlock.
            var j = host.ApiAsync("mod_spawns", new JsonObject { ["dir"] = dir }, null, cts.Token).GetAwaiter().GetResult() as JsonObject;
            if (j is null) return (own, 0);
            var rows = WorldMods.SpawnRows(j, uncheckedIsGuess: true);
            var missing = (j["missing"] as JsonArray)?.Count ?? 0;
            var spawns = rows.Count > 0 ? rows : own;
            _editorSpawns[dir] = (key, spawns, missing);
            return (spawns, missing);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return (own, 0);
        }
    }

    /// <summary>The editor's last conflicts answer and what it was for (mods, their dates, the language).</summary>
    private (string Key, JsonArray Conflicts)? _conflicts;

    /// <summary>
    /// Where the server's mods (Mods= order, world mods and others' map mods alike) get in each other's way on the map:
    /// basements on top of each other, a house moved where another mod puts a basement, a cell two mods replace, a basement
    /// in a cell another mod's map replaces. The embedded editor (0.5.2+, api/check_mods) works it out; empty without it.
    /// </summary>
    private JsonArray ModConflicts(IReadOnlyList<string> mods)
    {
        if (EditorHost is not { Running: true, Ready: { } ready } host || !Version.TryParse(ready.Version, out var v) || v < new Version(0, 5, 2)) return [];
        var all = _ws.AllMods();
        var dirs = mods.Select(id => all.FirstOrDefault(m => m.Id == id)?.Root).Where(d => d is not null && Directory.Exists(d)).Select(d => d!).ToList();
        if (dirs.Count < 2) return [];
        static DateTime Changed(string d) => new[] { d, Path.Combine(d, "42"), Path.Combine(d, "42", "worlded-reset.json") }
            .Select(x => File.Exists(x) ? File.GetLastWriteTimeUtc(x) : Directory.Exists(x) ? Directory.GetLastWriteTimeUtc(x) : default).Max();
        var key = _lang + "\n" + string.Join("\n", dirs.Select(d => d + "|" + Changed(d).Ticks));
        if (_conflicts is { } c && c.Key == key) return (JsonArray)c.Conflicts.DeepClone();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // Bridge calls run on the thread pool (Task.Run in the dispatcher), so waiting here cannot deadlock.
            var j = host.ApiAsync("check_mods", new JsonObject { ["dirs"] = new JsonArray(dirs.Select(d => (JsonNode)d).ToArray()) }, _lang, cts.Token)
                .GetAwaiter().GetResult();
            var list = new JsonArray((j?["conflicts"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(x => (JsonNode)new JsonObject { ["kind"] = x["kind"]?.DeepClone(), ["mods"] = x["mods"]?.DeepClone(), ["at"] = x["at"]?.DeepClone(), ["text"] = x["text"]?.DeepClone() })
                .ToArray());
            _conflicts = (key, list);
            return (JsonArray)list.DeepClone();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static JsonObject ResetNode(ResetResult r, IEnumerable<ResetPlan> plans) => new()
    {
        ["mods"] = new JsonArray(r.Mods.Select(x => (JsonNode)x).ToArray()),
        ["added"] = new JsonArray(r.Added.Select(x => (JsonNode)x).ToArray()),
        ["present"] = r.Present.Count,
        ["refused"] = new JsonArray(r.Refused.Select(x => (JsonNode)$"{x.ModId}: {x.Name} ({x.X},{x.Y}) ↔ {x.Overlaps} ({x.AtX},{x.AtY})").ToArray()),
        ["chunks"] = r.Chunks.Count,
        ["chunkList"] = new JsonArray(r.Chunks.Take(40).Select(x => (JsonNode)x).ToArray()),
        ["edits"] = plans.Sum(p => p.Edits),
        ["wholeMap"] = plans.Any(p => p.Cells.Count > 0),
    };

    /// <summary>What the server's world still lacks of its mods (a dry run), or null when nothing.</summary>
    private JsonObject? ResetState(ServerConfig cfg, IReadOnlyList<string> mods)
    {
        if (!ServerWorld.Exists(cfg)) return null;
        try { return WorldRefresh.Preview(cfg, _ws.AllMods(), mods) is { Result: { } r } p ? ResetNode(r, p.Plans) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    /// <summary>What only a new world shows, by mod: a world of its own, a town in place of the game's, zones. See WorldReset.NeedNewWorld.</summary>
    private Dictionary<string, IReadOnlyList<string>> NeedNewWorld(ServerConfig cfg, IReadOnlyList<string> mods)
    {
        try { return WorldRefresh.NeedNewWorld(cfg, _ws.AllMods(), mods); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Brings the server's world mods into its existing world: the server must be stopped, a copy of the world is made
    /// first, then their basements go into map_basements.bin and the chunks they touch are deleted (see WorldReset).
    /// </summary>
    private JsonObject WorldResetApply(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        WorldRefreshResult r;
        try { r = WorldRefresh.Apply(cfg, _ws.AllMods()); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
        if (r.Unread.Count > 0) throw new InvalidOperationException(Texts.Error(new ValueError("world.mapNotRead", [string.Join("; ", r.Unread)])));
        if (r.Result is null) return new JsonObject { ["ok"] = true, ["nothing"] = true };
        var node = ResetNode(r.Result, r.Plans);
        node["ok"] = true;
        node["backup"] = r.Backup?.Path;
        return node;
    }

    private JsonObject WorldState(string server)
    {
        var cfg = _ws.Open(server);
        var editor = EditorDir();
        var embedded = EditorHost is not null;
        var srcDir = EditorModsDir();
        var mods = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var items = ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false);
        var src = WorldMods.List(srcDir).ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var dst = WorldMods.List(ProfileModsDir).ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var regions = SpawnRegionsOf(cfg);
        var newWorld = NeedNewWorld(cfg, mods);
        // The world mods on the server as they are now: one linked to the editor's folder changes with every build.
        var tiles = src.Values.Where(m => m.Built).ToDictionary(m => m.Id, m => WorldMods.TileMods(m.Dir, _ws.GameVersion), StringComparer.OrdinalIgnoreCase);
        var fresh = dst.Values.Where(m => mods.Contains(m.Id)).Select(m => ModLocator.Read(m.Dir, _ws.GameVersion, null)).OfType<ModInfo>()
            .Concat(tiles.Values.SelectMany(x => x)).DistinctBy(m => m.Id).ToList();
        var all = fresh.Concat(_ws.AllMods().Where(m => fresh.All(f => f.Id != m.Id))).ToList();
        var list = new JsonArray();
        foreach (var id in src.Keys.Union(dst.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            src.TryGetValue(id, out var s);
            dst.TryGetValue(id, out var d);
            var m = s ?? d!;
            var linked = s is not null && d is not null && WorldMods.SameFolder(s.Dir, d.Dir);
            var (spawns, missing) = ModSpawns((d ?? s!).Dir);
            list.Add(new JsonObject
            {
                ["id"] = m.Id,
                ["name"] = m.Name,
                ["inEditor"] = s is not null,
                ["project"] = s?.Project ?? false,
                ["built"] = s?.Built ?? d!.Built,
                ["stale"] = s?.Stale ?? false,
                ["maps"] = new JsonArray(m.Maps.Select(x => (JsonNode)x).ToArray()),
                ["lift"] = m.Lift,
                ["basements"] = m.Basements,
                ["installed"] = d is not null,
                ["linked"] = linked,
                // The copy on the server is the one the editor built last.
                ["upToDate"] = d is not null && (s is null || linked || (s.Built && WorldMods.Same(s.Dir, d.Dir)))
                    && (s is null || !tiles.TryGetValue(s.Id, out var tm) || tm.All(x => WorldMods.Same(x.Root, Path.Combine(ProfileModsDir, x.Id)))),
                ["inMods"] = mods.Contains(m.Id),
                // Mods it requires that the server's list lacks. One not on this PC: the game leaves out this mod too; one that is here:
                // the server loads it by itself, but nobody tells the players to download it.
                ["needs"] = new JsonArray((mods.Contains(m.Id) ? ServerMods.Needs(all, m.Id, mods) : [])
                    .Select(n => (JsonNode)new JsonObject { ["name"] = n.Name, ["installed"] = n.Installed }).ToArray()),
                // Maps of a mod that is on, missing from Map=. Towns saved by an editor older than 0.10.0 then keep the world from loading.
                ["mapOff"] = new JsonArray((mods.Contains(m.Id) ? ServerMods.MapsNotRead(cfg.Ini.Get("Map"), (d ?? m).Maps) : [])
                    .Select(x => (JsonNode)x).ToArray()),
                ["newWorld"] = new JsonArray((newWorld.GetValueOrDefault(m.Id) ?? []).Select(x => (JsonNode)x).ToArray()),
                ["spawns"] = new JsonArray(spawns.Select(x => (JsonNode)new JsonObject { ["x"] = x.X, ["y"] = x.Y, ["z"] = x.Z, ["inside"] = x.Inside, ["guess"] = x.Guess }).ToArray()),
                ["spawnMissing"] = missing,
                // Players start there: the server's only spawn region is this mod's points.
                ["spawnHere"] = spawns.Count > 0 && regions is [{ Inline: true } only]
                    && only.Professions.SelectMany(p => p.Points).ToHashSet().SetEquals(spawns.Select(x => new SpawnPoint(x.X, x.Y, x.Z))),
            });
        }
        return new JsonObject
        {
            ["server"] = server,
            ["editor"] = new JsonObject
            {
                ["dir"] = editor,
                ["modsDir"] = srcDir,
                ["canStart"] = editor is not null && WorldEditorApp.Entry(editor) is not null,
                ["repo"] = WorldEditorApp.Repo,
                ["embedded"] = embedded,
                ["work"] = embedded ? _editorWork : null,
                // Only whether there is a key: the key itself never goes back to the page.
                ["mapillary"] = !embedded ? null : Secret.Read(_settings.MapillaryKey) is not null ? "saved"
                    : Environment.GetEnvironmentVariable(WorldEditorHost.MapillaryVariable) is { Length: > 0 } ? "variable" : "none",
            },
            ["profileMods"] = ProfileModsDir,
            ["mods"] = list,
            ["conflicts"] = ModConflicts(mods),
            ["reset"] = ResetState(cfg, mods),
            ["world"] = ServerWorld.Exists(cfg),
            ["worldDir"] = ServerWorld.SaveDir(cfg),
            ["backups"] = BackupsNode(WorldBackups.List(cfg.ProfileDir, cfg.Name)),
            ["liftMod"] = new JsonObject
            {
                ["id"] = BunkerLift.ModId,
                ["workshopId"] = BunkerLift.WorkshopId,
                ["inMods"] = mods.Contains(BunkerLift.ModId) && items.Contains(BunkerLift.WorkshopId),
            },
        };
    }

    private static List<SpawnRegion> SpawnRegionsOf(ServerConfig cfg)
    {
        try { var f = Spawns.RegionsPath(cfg); return File.Exists(f) ? Spawns.ReadRegions(File.ReadAllText(f)) : []; }
        catch (Exception ex) when (ex is IOException or FormatException or MoonSharp.Interpreter.InterpreterException) { return []; }
    }

    /// <summary>
    /// Players start in this world mod's bunkers: one spawn region named after the mod, its points for "unemployed"
    /// (every profession falls back to it), like a challenge. The old regions file goes to a backup first.
    /// </summary>
    private JsonObject WorldSpawnSet(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var id = p["mod"]!.GetValue<string>();
        var dir = new[] { ProfileModsDir, EditorModsDir() }.Where(x => x is not null).Select(x => Path.Combine(x!, id))
            .FirstOrDefault(x => WorldMods.Read(x) is not null) ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        var mod = WorldMods.Read(dir)!;
        var points = ModSpawns(dir).Spawns.Select(x => new SpawnPoint(x.X, x.Y, x.Z)).ToList();
        if (points.Count == 0) throw new InvalidOperationException(Texts.Error(new ValueError("world.noSpawn")));
        var region = new SpawnRegion { Name = mod.Name, Inline = true, Professions = [new SpawnProfession { Name = Spawns.Unemployed, Points = points }] };
        var r = Spawns.Save(cfg, [region]);
        if (!r.Ok) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => e.Code)));
        return new JsonObject { ["ok"] = true, ["backup"] = r.BackupDir, ["count"] = points.Count, ["name"] = mod.Name };
    }

    /// <summary>Adds mods to Mods= (their maps go to Map=); with lift, also the Bunker Lift and its Workshop item.</summary>
    private JsonObject AddServerMods(ServerConfig cfg, IReadOnlyList<string> add, bool lift, string? item = null)
    {
        var current = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var items = ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false);
        var wanted = current.Concat(add).Concat(lift ? [BunkerLift.ModId] : []).Distinct(StringComparer.Ordinal).ToList();
        var workshop = items.Concat(lift ? [BunkerLift.WorkshopId] : []).Concat(item is null ? [] : [item]).Distinct().ToList();
        var all = _ws.AllMods(refresh: true);
        var plan = ServerMods.Plan(all, wanted, cfg.Ini.Get("Map"), string.Join(';', workshop), _ws.GameVersion, _ws.ProfileDir);
        // A mod already on the server may have got a map since (or its map became a world of its own): then Map= changes too.
        // Its new build may also require a mod the server lacks.
        if (wanted.Count == current.Count && plan.Mods.Count == wanted.Count && workshop.Count == items.Count
            && plan.Map.SequenceEqual(ServerMods.ParseList(cfg.Ini.Get("Map"), false)))
        {
            WorldRefresh.RememberFree(cfg, all);  // the mod itself may be a new build
            return new JsonObject { ["ok"] = true, ["backup"] = null };
        }
        var r = ServerMods.Apply(cfg, _ws.Schema, plan, all, _ws.GameDir, true);
        if (r.Ok) WorldRefresh.RememberFree(cfg, _ws.AllMods(refresh: true));
        return new JsonObject
        {
            ["ok"] = r.Ok,
            ["error"] = r.Error is null ? null : Texts.Error(new ValueError(r.Error)),
            ["notes"] = ModErrors(plan.Notes.Where(n => n.Level == "error"), all),
            ["backup"] = r.BackupDir,
        };
    }

    private JsonArray ModErrors(IEnumerable<ModNote> errors, IReadOnlyList<ModInfo> all) =>
        new(errors.Select(n => (JsonNode)$"{all.FirstOrDefault(m => m.Id == n.ModId)?.Name ?? n.ModId}: {Texts.Error(new ValueError(n.Code, n.Args))}").ToArray());

    /// <summary>
    /// Copies the mod the editor built in <paramref name="src"/> onto the server and turns it on with the mods it requires.
    /// Nothing is copied when the server cannot take it: a new build that needs a mod not on this PC would take the map
    /// away from a server where the old one works.
    /// </summary>
    private JsonObject InstallWorldMod(ServerConfig cfg, string src)
    {
        var tiles = WorldMods.TileMods(src, _ws.GameVersion);
        if (WorldMods.Read(src) is { Built: true } built && ModLocator.Read(src, _ws.GameVersion, null) is { } next)
        {
            // Its tiles taken from an old mod lie beside it in the editor's folder and come along.
            var all = _ws.AllMods(refresh: true).Where(m => tiles.All(x => x.Id != m.Id)).Concat(tiles).ToList();
            var no = ServerMods.Refusals(all, next, ServerMods.ParseList(cfg.Ini.Get("Mods")), built.Lift ? [BunkerLift.ModId] : [],
                cfg.Ini.Get("Map"), cfg.Ini.Get("WorkshopItems"), _ws.GameVersion, _ws.ProfileDir);
            if (no.Count > 0)
                return new JsonObject { ["ok"] = false, ["error"] = Texts.Error(new ValueError("mods.hasErrors")), ["notes"] = ModErrors(no, [next, .. all]) };
        }
        WorldModInstall w;
        try
        {
            var backups = Path.Combine(_ws.ProfileDir, "pzcfg-backups", "_mods");
            foreach (var x in tiles) WorldMods.InstallTiles(x, ProfileModsDir, backups);
            w = WorldMods.Install(src, ProfileModsDir, backups);
        }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
        var mod = WorldMods.Read(w.Dir)!;
        var res = AddServerMods(cfg, [mod.Id], mod.Lift);
        res["dir"] = w.Dir;
        res["modBackup"] = w.Backup;
        res["name"] = mod.Name;
        return res;
    }

    /// <summary>Copies the editor's built mod onto the server (the old copy is backed up) and turns it on.</summary>
    private JsonObject WorldInstall(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var id = p["modId"]!.GetValue<string>();
        var mods = EditorModsDir() ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.noEditor")));
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id is "." or "..")
            throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        return InstallWorldMod(cfg, Path.Combine(mods, id));
    }

    /// <summary>
    /// «Put on the server» in the embedded editor: it has built the mod in its mods folder and names it;
    /// the folder is taken only when it really is that mod in the editor's own mods folder.
    /// </summary>
    private JsonObject WorldInstallFrom(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var src = EditorHost?.ModFolder(p["modId"]?.GetValue<string>(), p["dir"]?.GetValue<string>())
                  ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        return InstallWorldMod(cfg, src);
    }

    /// <summary>Turns on a world mod that is already in the profile's mods folder.</summary>
    private JsonObject WorldEnable(JsonObject p)
    {
        var cfg = _ws.Open(p["server"]!.GetValue<string>());
        var id = p["modId"]!.GetValue<string>();
        var mod = WorldMods.Read(Path.Combine(ProfileModsDir, id)) ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.notWorldMod")));
        return AddServerMods(cfg, [mod.Id], mod.Lift);
    }

    private JsonObject WorldAddLift(string server) => AddServerMods(_ws.Open(server), [], true);

    private JsonObject WorldNewWorld(string server)
    {
        var cfg = _ws.Open(server);
        try { return new JsonObject { ["dir"] = ServerWorld.MoveToBackup(cfg) }; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
    }

    /// <summary>Opens the world editor's window, on a project when one is given. An open window is moved there if the editor can (POST /api/goto).</summary>
    private async Task<JsonNode?> WorldEditorOpenAsync(JsonObject p)
    {
        var editor = EditorDir() ?? throw new InvalidOperationException(Texts.Error(new ValueError("world.noEditor")));
        var query = WorldEditorApp.Query(p["modId"]?.GetValue<string>());
        if (await WorldEditorApp.RunningAsync())
        {
            var moved = query.Length > 0 && await GotoAsync(p["modId"]!.GetValue<string>());
            return new JsonObject { ["running"] = true, ["moved"] = moved };
        }
        try { WorldEditorApp.Start(editor, query); }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(WorldError(ex), ex); }
        for (var i = 0; i < 60 && !await WorldEditorApp.RunningAsync(); i++) await Task.Delay(250);
        return new JsonObject { ["running"] = await WorldEditorApp.RunningAsync(), ["started"] = true };
    }

    private static async Task<bool> GotoAsync(string modId)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var body = new JsonObject { ["mod"] = modId }.ToJsonString();
            using var r = await http.PostAsync($"http://127.0.0.1:{WorldEditorApp.Port}/api/goto", new StringContent(body, Encoding.UTF8, "application/json"));
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>The embedded editor's work folder: the user picks it; "mods" means the folder above it.</summary>
    private JsonNode? WorldEditorWorkPick()
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Texts.App("worldWorkPick"), InitialDirectory = _editorWork ?? "" };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return null;
        var (dir, known) = WorldEditorApp.NormalizeWork(chosen);
        return new JsonObject { ["dir"] = dir, ["known"] = known };
    }

    /// <summary>Uses <c>p.dir</c> as the embedded editor's work folder: saved, and the editor restarted there.</summary>
    private async Task<JsonObject> WorldEditorWorkSetAsync(JsonObject p)
    {
        var (dir, known) = WorldEditorApp.NormalizeWork(p["dir"]!.GetValue<string>());
        if (!Directory.Exists(dir)) throw new InvalidOperationException(Texts.Error(new ValueError("world.noWork", dir)));
        _settings.WorldEditorWork = dir;
        _settings.TakeShared();
        _settings.Save();
        var modsDir = await RestartEditorAsync();
        return new JsonObject { ["dir"] = dir, ["known"] = known, ["work"] = _editorWork, ["modsDir"] = modsDir };
    }

    /// <summary>The embedded editor starts again with the settings of now; returns its mods folder.</summary>
    private async Task<string?> RestartEditorAsync()
    {
        var old = EditorHost;
        (EditorHost, _editorWork) = EmbeddedEditor.Create(_settings);
        if (old is not null) await old.DisposeAsync();
        if (EditorHost is null) return null;
        try { return (await EditorHost.EnsureStartedAsync()).ModsDir; }
        catch (InvalidOperationException ex) { throw new InvalidOperationException(Texts.Error(new ValueError("world.editorFailed", ex.Message)), ex); }
    }

    /// <summary>Keeps <c>p.key</c> as the Mapillary key of the embedded editor (empty = forgets it) and starts the editor again with it.</summary>
    private async Task<JsonNode?> WorldEditorKeySetAsync(JsonObject p)
    {
        var key = (p["key"]?.GetValue<string>() ?? "").Trim();
        if (key.Length > 4096 || key.Any(c => c is < '!' or > '~')) throw new InvalidOperationException(Texts.Error(new ValueError("world.badKey")));
        _settings.MapillaryKey = key.Length == 0 ? null : Secret.Protect(key);
        _settings.TakeShared();
        _settings.Save();
        await RestartEditorAsync();
        return new JsonObject { ["saved"] = key.Length > 0 };
    }

    /// <summary>The user shows where the world editor is (a folder with worldeditor.py).</summary>
    private JsonNode? WorldEditorPick(string server)
    {
        string? chosen = null;
        _owner.Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Texts.App("worldEditorPick") };
            if (dlg.ShowDialog(_owner) == true) chosen = dlg.FolderName;
        });
        if (chosen is null) return null;
        if (!WorldEditorApp.IsEditor(chosen)) throw new InvalidOperationException(Texts.Error(new ValueError("world.notEditor")));
        _settings.WorldEditorDir = chosen;
        _settings.TakeShared();
        _settings.Save();
        return WorldState(server);
    }
}
