using System.Globalization;
using System.Text.Json;

namespace PzCfg.Core;

/// <summary>
/// An option saved while the server ran. From is what the server has in its memory, To what was saved; both as they stand in the file.
/// Loaded: the server has read the new value ("reloadoptions"), but uses it only after a restart. InUse, for such an option: what the
/// server started with and works with until then.
/// </summary>
public sealed record RunningEdit(OptionKind Kind, string Key, string? From, string To, bool Loaded = false, string? InUse = null)
{
    internal bool Waits => !string.Equals(InUse ?? From, To, StringComparison.Ordinal);
}

/// <summary>
/// A running server keeps its options in memory, and writes the whole .ini from there as soon as anybody changes one option in the game
/// (ServerOptions.changeOption; the sandbox file likewise from the admin's sandbox window). What was saved here meanwhile is gone then,
/// without a word. So the edits made while the server runs are remembered in &lt;profile&gt;\pzcfg-backups\&lt;server&gt;\running-edits.json, and
/// once it has stopped the ones the game threw out are written again. An option somebody set to a third value in the game stays as it is.
/// </summary>
public static class RunningEdits
{
    private const string FileName = "running-edits.json";

    /// <summary>Server options read only when the server starts: "reloadoptions" does not put them to work.</summary>
    private static readonly HashSet<string> AtStart = new(StringComparer.Ordinal)
    {
        "Mods", "Map", "WorkshopItems", "DefaultPort", "UDPPort", "RCONPort", "RCONPassword", "ResetID", "MaxPlayers", "SteamVAC", "UPnP",
        "DiscordEnable", "DiscordToken", "DiscordChatChannel", "DiscordLogChannel", "DiscordCommandChannel", "WebhookAddress",
        "BadWordListFile", "GoodWordListFile",
    };

    private sealed record Store(int Pid, List<RunningEdit> Edits);

    private static string PathOf(ServerConfig cfg) => Path.Combine(cfg.BackupRoot, FileName);

    private static int Pid(ServerConfig cfg) => ServerProcess.Find(cfg.ProfileDir, cfg.Name).FirstOrDefault();

    /// <summary>After a save: what it changed, compared with the documents as they were.</summary>
    public static void Note(ServerConfig cfg, IniDocument ini, LuaDocument? lua)
    {
        if (cfg.Save is null) Note(cfg, ini, lua, Pid(cfg));
    }

    public static void Note(ServerConfig cfg, IniDocument ini, LuaDocument? lua, int pid)
    {
        var changed = Changes(cfg, ini, lua);
        if (changed.Count == 0) return;
        var store = Read(cfg);
        if (pid == 0)
        {
            // Saved with the server off: these values stand, whatever was waiting for them.
            if (store is null) return;
            store.Edits.RemoveAll(e => changed.Any(c => c.Kind == e.Kind && c.Key == e.Key));
            Write(cfg, store);
            return;
        }
        store = OfProcess(store, pid, e => Get(ini, lua, e));
        foreach (var c in changed)
        {
            var i = store.Edits.FindIndex(e => e.Kind == c.Kind && e.Key == c.Key);
            var old = i < 0 ? null : store.Edits[i];
            var from = old is null ? c.From : old.Loaded ? old.To : old.From;
            var atStart = c.Kind == OptionKind.Server && AtStart.Contains(c.Key);
            var edit = c with { From = from, InUse = atStart ? old?.InUse ?? old?.From ?? c.From ?? "" : null };
            if (i >= 0) store.Edits.RemoveAt(i);
            if (!Same(from, c.To)) store.Edits.Add(edit);
            else if (atStart && edit.Waits) store.Edits.Add(edit with { Loaded = true });  // back to what it has read, not to what it works with
        }
        Write(cfg, store);
    }

    /// <summary>The edits the running server does not work with yet; none when it is stopped.</summary>
    public static IReadOnlyList<RunningEdit> Waiting(ServerConfig cfg, int pid)
    {
        if (pid == 0 || Read(cfg) is not { } store) return [];
        if (store.Pid != pid)
        {
            cfg.Reload();
            Write(cfg, store = OfProcess(store, pid, e => Get(cfg.Ini, cfg.Sandbox, e)));
        }
        return store.Edits;
    }

    /// <summary>What the running server works with instead of the value in the file, for an option it reads only at its start; null: the file is right.</summary>
    public static string? InUse(ServerConfig cfg, string key) =>
        Read(cfg)?.Edits.Any(e => e.Kind == OptionKind.Server && e.Key == key) == true ? InUse(cfg, key, Pid(cfg)) : null;

    public static string? InUse(ServerConfig cfg, string key, int pid) =>
        pid != 0 && Read(cfg) is { } store && store.Pid == pid && store.Edits.Find(e => e.Kind == OptionKind.Server && e.Key == key) is { } edit
            ? edit.InUse ?? edit.From ?? "" : null;

    /// <summary>
    /// With the server stopped: writes again the edits the game threw out while it ran (a backup first), and forgets them all.
    /// Returns what was written again. Does nothing while the server runs.
    /// </summary>
    public static IReadOnlyList<RunningEdit> Settle(ServerConfig cfg)
    {
        if (cfg.Save is not null || !File.Exists(PathOf(cfg))) return [];
        return Settle(cfg, Pid(cfg));
    }

    public static IReadOnlyList<RunningEdit> Settle(ServerConfig cfg, int pid)
    {
        if (pid != 0) { Waiting(cfg, pid); return []; }
        if (Read(cfg) is not { } store) return [];
        cfg.Reload();
        var back = PutBack(cfg, store);
        File.Delete(PathOf(cfg));
        return back;
    }

    /// <summary>Whether "reloadoptions" would bring the running server something new.</summary>
    public static bool CanReload(IEnumerable<RunningEdit> edits) => edits.Any(e => e is { Kind: OptionKind.Server, Loaded: false });

    /// <summary>
    /// Before "reloadoptions": the .ini must have the edits, also those the game has thrown out since. The game reads the file and
    /// writes it again from what it read.
    /// </summary>
    public static void BeforeReload(ServerConfig cfg)
    {
        if (Read(cfg) is not { } store) return;
        cfg.Reload();
        PutBack(cfg, store with { Edits = store.Edits.Where(e => e.Kind == OptionKind.Server).ToList() });
    }

    /// <summary>After "reloadoptions": the server has the .ini in its memory; some of it waits for a restart all the same.</summary>
    public static void Reloaded(ServerConfig cfg)
    {
        if (Read(cfg) is not { } store) return;
        Write(cfg, store with
        {
            Edits = store.Edits.Where(e => e.Kind != OptionKind.Server || AtStart.Contains(e.Key) && e.Waits)
                .Select(e => e.Kind == OptionKind.Server ? e with { Loaded = true } : e).ToList(),
        });
    }

    private static List<RunningEdit> PutBack(ServerConfig cfg, Store store)
    {
        var lost = store.Edits.Where(e => !e.Loaded && Get(cfg.Ini, cfg.Sandbox, e) is var now && Same(now, e.From) && !Same(now, e.To)).ToList();
        var ini = IniDocument.FromBytes(cfg.Ini.ToBytes());
        var lua = cfg.Sandbox is null ? null : LuaDocument.FromBytes(cfg.Sandbox.ToBytes());
        var back = new List<RunningEdit>();
        foreach (var e in lost)
        {
            if (e.Kind == OptionKind.Server) ini.Set(e.Key, e.To);
            else if (lua is null) continue;
            else
                try { lua.SetLiteral(e.Key, e.To); }
                catch (Exception ex) when (ex is FormatException or InvalidOperationException) { continue; }
            back.Add(e);
        }
        if (back.Count == 0) return back;
        Backups.Create(cfg, "save");
        if (back.Any(e => e.Kind == OptionKind.Server)) ServerConfig.WriteAtomic(cfg.IniPath, ini.ToBytes());
        if (lua is not null && back.Any(e => e.Kind == OptionKind.Sandbox)) ServerConfig.WriteAtomic(cfg.SandboxPath, lua.ToBytes());
        cfg.Reload();
        return back;
    }

    // Another process than the one the edits waited for: it started with the file, so what stands there it has.
    private static Store OfProcess(Store? store, int pid, Func<RunningEdit, string?> now)
    {
        if (store is null) return new Store(pid, []);
        return store.Pid == pid ? store
            : new Store(pid, store.Edits.Where(e => !Same(now(e), e.To))
                .Select(e => e with { Loaded = false, InUse = e.InUse is null ? null : now(e) ?? "" }).ToList());
    }

    private static string? Get(IniDocument ini, LuaDocument? lua, RunningEdit e) =>
        e.Kind == OptionKind.Server ? ini.Get(e.Key) : lua?.GetEntry(e.Key)?.Raw;

    private static List<RunningEdit> Changes(ServerConfig cfg, IniDocument ini, LuaDocument? lua)
    {
        var before = ini.All();
        var list = cfg.Ini.All().Where(kv => before.GetValueOrDefault(kv.Key) != kv.Value)
            .Select(kv => new RunningEdit(OptionKind.Server, kv.Key, before.GetValueOrDefault(kv.Key), kv.Value)).ToList();
        if (cfg.Sandbox is not null)
            list.AddRange(cfg.Sandbox.Entries.Where(e => lua?.GetEntry(e.Path)?.Raw != e.Raw)
                .Select(e => new RunningEdit(OptionKind.Sandbox, e.Path, lua?.GetEntry(e.Path)?.Raw, e.Raw)));
        return list;
    }

    // The game writes numbers its own way: 2.50 comes back as 2.5.
    private static bool Same(string? a, string? b) => a == b
        || double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
        && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y;

    private static Store? Read(ServerConfig cfg)
    {
        try { return File.Exists(PathOf(cfg)) ? JsonSerializer.Deserialize<Store>(File.ReadAllText(PathOf(cfg))) is { Edits: not null } s ? s : null : null; }
        catch (JsonException) { return null; }
    }

    private static void Write(ServerConfig cfg, Store store)
    {
        if (store.Edits.Count == 0) File.Delete(PathOf(cfg));
        else ServerConfig.WriteAtomic(PathOf(cfg), JsonSerializer.SerializeToUtf8Bytes(store));
    }
}
