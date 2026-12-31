namespace PzCfg.Core;

/// <summary>
/// What came of bringing the server's mods into its world. <see cref="Unread"/>: maps missing from Map=, nothing was done.
/// <see cref="Result"/> null: the world lacks nothing of them.
/// </summary>
public sealed record WorldRefreshResult(IReadOnlyList<string> Unread, IReadOnlyList<ResetPlan> Plans, ResetResult? Result, WorldBackup? Backup)
{
    public bool WholeMap => Plans.Any(p => p.Cells.Count > 0);
}

/// <summary>Bringing the server's mods into its existing world: the "World" page and the MCP tool do it the same way (see WorldReset).</summary>
public static class WorldRefresh
{
    /// <summary>The plans (42\worlded-reset.json) of the server's mods, in Mods= order.</summary>
    public static List<ResetPlan> Plans(IReadOnlyList<ModInfo> all, IEnumerable<string> mods) =>
        mods.Select(id => all.FirstOrDefault(m => m.Id == id) is { } m ? WorldReset.Read(m.Root, id) : null).OfType<ResetPlan>().ToList();

    private static List<ResetPlan> PlansOf(ServerConfig cfg, IReadOnlyList<ModInfo> all) => Plans(all, ServerMods.ParseList(cfg.Ini.Get("Mods")));

    /// <summary>The maps of this mod that the server does not read (not in Map=): its world cannot take them yet.</summary>
    public static List<string> MapsNotRead(ServerConfig cfg, IReadOnlyList<ModInfo> all, ResetPlan p) =>
        ServerMods.MapsNotRead(cfg.Ini.Get("Map"), all.FirstOrDefault(m => m.Id == p.ModId)?.MapFolders ?? []);

    /// <summary>What the world still lacks of these mods and can take (a dry run: nothing is written); a null result when nothing.</summary>
    public static WorldRefreshResult Preview(ServerConfig cfg, IReadOnlyList<ModInfo> all, IEnumerable<string>? mods = null)
    {
        if (!ServerWorld.Exists(cfg)) return new([], [], null, null);
        var save = ServerWorld.SaveDir(cfg);
        var pending = WorldReset.Pending(save, mods is null ? PlansOf(cfg, all) : Plans(all, mods)).Where(p => !p.OnlyNewWorld).ToList();
        if (pending.Count == 0) return new([], [], null, null);
        var r = WorldReset.Apply(save, pending, dryRun: true);
        return new(pending.SelectMany(p => MapsNotRead(cfg, all, p)).Distinct().ToList(), pending,
            r is { Added.Count: 0, Refused.Count: 0, Chunks.Count: 0 } ? null : r, null);
    }

    /// <summary>
    /// Brings them in: a copy of the world is made first (refused while the server runs: world.running), then the mods' basements go into
    /// map_basements.bin and the chunks they touch are deleted, for the game to make again.
    /// </summary>
    public static WorldRefreshResult Apply(ServerConfig cfg, IReadOnlyList<ModInfo> all)
    {
        var save = ServerWorld.SaveDir(cfg);
        var pending = WorldReset.Pending(save, PlansOf(cfg, all)).Where(p => !p.OnlyNewWorld).ToList();
        if (pending.Count == 0) return new([], [], null, null);
        // The places would be made again without the map, and the world would remember that it has it.
        if (pending.SelectMany(p => MapsNotRead(cfg, all, p)).Distinct().ToList() is { Count: > 0 } unread) return new(unread, pending, null, null);
        if (WorldReset.Apply(save, pending, dryRun: true) is { Added.Count: 0, Refused.Count: 0, Chunks.Count: 0 })
        {
            RememberFree(cfg, all);
            return new([], [], null, null);
        }
        var backup = WorldBackups.Copy(cfg.ProfileDir, cfg.Name);
        return new([], pending, WorldReset.Apply(save, pending, dryRun: false), backup);
    }

    /// <summary>
    /// After mods went onto a stopped server: where nobody has been, their changes simply appear, so there is nothing left to bring in
    /// there (WorldReset.RememberFree). Without this the places players see and build in later would be offered for rebuilding.
    /// </summary>
    public static void RememberFree(ServerConfig cfg, IReadOnlyList<ModInfo> all)
    {
        if (!ServerWorld.Exists(cfg) || ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0) return;
        try
        {
            var now = ServerConfig.Open(cfg.ProfileDir, cfg.Name);
            WorldReset.RememberFree(ServerWorld.SaveDir(cfg), PlansOf(now, all).Where(p => MapsNotRead(now, all, p).Count == 0).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }  // only a memory: more is offered than needed
    }

    /// <summary>What only a new world shows, by mod: a world of its own, a town in place of the game's. See WorldReset.NeedNewWorld.</summary>
    public static Dictionary<string, IReadOnlyList<string>> NeedNewWorld(ServerConfig cfg, IReadOnlyList<ModInfo> all, IEnumerable<string>? mods = null) =>
        ServerWorld.Exists(cfg) ? WorldReset.NeedNewWorld(ServerWorld.SaveDir(cfg), mods is null ? PlansOf(cfg, all) : Plans(all, mods)) : [];
}
