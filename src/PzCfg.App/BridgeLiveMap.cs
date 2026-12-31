using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// The "Live map" page: the LiveMap service (installed, started and updated here, but outliving the window), its mods on the server,
/// its actions for the "Players" page, and what players ask of this app from the admin tablet in the game.
/// </summary>
public sealed partial class Bridge
{
    /// <summary>The service this app shares with LiveMap's own installer.</summary>
    public LiveMapHost LiveMap { get; } = new(LiveMapHost.DefaultDir, EmbeddedLiveMap());

    /// <summary>The service inside this app (artifacts\livemap\embed at build time), or null.</summary>
    private static LiveMapBundle? EmbeddedLiveMap()
    {
        var asm = typeof(Bridge).Assembly;
        using var pin = asm.GetManifestResourceStream("livemap/livemap.json");
        if (pin is null) return null;
        var j = JsonNode.Parse(pin)!;
        return new LiveMapBundle(j["version"]!.GetValue<string>(), j["sha256"]!.GetValue<string>(), () => asm.GetManifestResourceStream("livemap/" + LiveMapHost.ExeName)!);
    }

    private InvalidOperationException LiveMapError(LiveMapException ex) => new(Texts.Error(new ValueError(ex.Code, ex.Args)), ex);

    private async Task<T> LiveMapAsync<T>(Func<Task<T>> f)
    {
        try { return await f(); }
        catch (LiveMapException ex) { throw LiveMapError(ex); }
    }

    private bool SameProfile(string profile) =>
        string.Equals(DedicatedServer.RealPath(profile).TrimEnd('\\', '/'), DedicatedServer.RealPath(_ws.ProfileDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // ---------- the page ----------

    private async Task<JsonNode?> LiveMapStateAsync(JsonObject p)
    {
        var st = await LiveMap.FindAsync();
        var installed = st?.Version ?? await LiveMap.InstalledVersionAsync();
        return await Task.Run(() => { lock (_gate) return LiveMapNode(p["server"]?.GetValue<string>(), st, installed, p["owners"]?.GetValue<bool>() ?? false); });
    }

    // The accounts are read only for the setup panel: while the server quits its database is locked, and each read would wait for it.
    private JsonObject LiveMapNode(string? server, LiveMapStatus? st, string? installed, bool owners)
    {
        var config = LiveMap.Config();
        var cfg = string.IsNullOrEmpty(server) || SaveGames.IsId(server) ? null : _ws.Open(server);
        var profile = st?.Profile ?? config?.Profile;
        return new JsonObject
        {
            ["bundled"] = LiveMap.BundledVersion,
            ["installed"] = LiveMap.Installed,
            ["version"] = installed,
            // An older service (or one from before 0.5.2, which does not tell) is replaced when it is started from here.
            ["outdated"] = LiveMap.Installed && LiveMap.BundledVersion is { } mine && LiveMapHost.Older(installed, mine),
            ["setUp"] = LiveMap.Installed && config is not null,
            ["owner"] = st?.Owner is { Length: > 0 } o ? o : config?.Owner,
            ["lan"] = config?.Lan ?? true,
            ["autostart"] = LiveMap.Autostart,
            ["profile"] = profile,
            ["sameProfile"] = profile is null || SameProfile(profile),
            ["running"] = st is null ? null : new JsonObject
            {
                ["live"] = st.Live,
                ["server"] = st.Server,
                ["players"] = st.Players,
                ["rcon"] = st.Rcon,
                ["devices"] = st.Devices,
                ["urls"] = new JsonArray(st.Urls.Select(u => (JsonNode)u).ToArray()),
            },
            ["mods"] = cfg is null ? null : new JsonObject
            {
                ["missing"] = new JsonArray(LiveMapMods.Missing(cfg, _ws.AllMods()).Select(m => (JsonNode)m).ToArray()),
                ["rcon"] = RconApi.Settings(cfg) is { Password.Length: > 0, Port: > 0 },
                ["workshop"] = LiveMapMods.WorkshopId,
            },
            ["owners"] = cfg is null || !owners ? new JsonArray() : new JsonArray(Owners(cfg).Select(n => (JsonNode)n).ToArray()),
            ["job"] = _tabletJob is not { } j ? null : new JsonObject { ["op"] = j.Op, ["by"] = j.By, ["at"] = j.Quitting ? null : j.At?.ToString("HH:mm") },
        };
    }

    /// <summary>Accounts of the server for "whose map is it": administrators first.</summary>
    private static List<string> Owners(ServerConfig cfg)
    {
        try
        {
            var s = ServerDb.Read(cfg);
            var admin = s.Roles.Where(r => r.Name == "admin").Select(r => r.Id).ToHashSet();
            return s.Players.OrderBy(p => admin.Contains(p.Role) ? 0 : 1).Select(p => p.Username).Take(200).ToList();
        }
        catch (Exception ex) when (ex is ServerDbException or System.Data.Common.DbException or IOException or UnauthorizedAccessException) { return []; }  // a server that is quitting keeps its database locked
    }

    private Task<JsonNode?> LiveMapSetupAsync(JsonObject p) => LiveMapAsync(async () =>
    {
        string profile;
        string? game;
        lock (_gate) (profile, game) = (_ws.ProfileDir, _ws.GameDir);
        await LiveMap.SetupAsync(profile, game, (p["owner"]?.GetValue<string>() ?? "").Trim(), p["lan"]?.GetValue<bool>() ?? true);
        LiveMapWanted(true);
        // The map works without its shortcut (an antivirus may refuse one): say so, and let the page go on to the server's mods.
        string? warning = null;
        try { if (p["autostart"]?.GetValue<bool>() is { } auto) LiveMapAutostart(auto); }
        catch (InvalidOperationException ex) { warning = ex.Message; }
        var state = await LiveMapStateAsync(p);
        if (warning is not null) state!["warning"] = warning;
        return state;
    });

    private Task<JsonNode?> LiveMapStartAsync(JsonObject p) => LiveMapAsync(async () =>
    {
        await LiveMap.EnsureAsync();
        LiveMapWanted(true);
        return await LiveMapStateAsync(p);
    });

    private Task<JsonNode?> LiveMapStopAsync(JsonObject p) => LiveMapAsync(async () =>
    {
        LiveMapWanted(false);
        await LiveMap.StopAsync();
        return await LiveMapStateAsync(p);
    });

    /// <summary>Whether the service starts with Windows, so that a phone can open the map without this app.</summary>
    private JsonNode? LiveMapAutostart(bool on)
    {
        try { LiveMap.SetAutostart(on); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            AppLog.Error("livemap", ex);
            throw new InvalidOperationException(Texts.App("lmAutoBad", ex.Message), ex);
        }
        return new JsonObject { ["ok"] = true };
    }

    /// <summary>Remembers whether this app starts (and updates) the service when its window opens.</summary>
    private void LiveMapWanted(bool on)
    {
        lock (_gate)
        {
            _settings.TakeShared();
            _settings.LiveMap = on;
            _settings.Save();
        }
    }

    /// <summary>LiveMap's mods into Mods= and WorkshopItems=, and an RCON password: both from the server's next start.</summary>
    private JsonObject LiveMapEnable(string server)
    {
        var cfg = _ws.Open(server);
        var res = AddServerMods(cfg, LiveMapMods.Wanted(_ws.AllMods(refresh: true)), false, LiveMapMods.WorkshopId);
        if (res["ok"]?.GetValue<bool>() != true) return res;
        cfg = _ws.Open(server);
        var r = RconApi.Enable(cfg, _ws.SchemaFor(cfg));
        if (!r.Ok) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e => Texts.Error(e.Error))));
        res["backup"] = res["backup"]?.DeepClone() ?? r.BackupDir;
        res["running"] = ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0;
        return res;
    }

    // ---------- its data and actions for the other pages ----------

    private static readonly HashSet<string> LiveMapReads = new(StringComparer.Ordinal) { "api/state", "api/items", "api/host/audit?n=200" };

    private Task<JsonNode?> LiveMapGetAsync(JsonObject p) => LiveMapAsync(async () =>
    {
        var path = p["path"]!.GetValue<string>();
        if (!LiveMapReads.Contains(path)) throw new InvalidOperationException("Unknown path " + path);
        var (code, answer) = await LiveMap.ApiAsync(path);
        return code == 200 ? answer : throw new InvalidOperationException(ActionError(answer));
    });

    private Task<JsonNode?> LiveMapActionAsync(JsonObject p) => LiveMapAsync<JsonNode?>(async () =>
    {
        var (_, answer) = await LiveMap.ApiAsync("api/action", p["request"]!.DeepClone());
        if ((answer as JsonObject)?["ok"] is JsonValue v && v.TryGetValue<bool>(out var ok) && ok) return answer;
        throw new InvalidOperationException(ActionError(answer));
    });

    private string ActionError(JsonNode? answer)
    {
        var code = (answer as JsonObject)?["error"]?.ToString() ?? "network";
        var key = "lmErr_" + code;
        return Texts.App(key) is var text && text != key ? text : Texts.App("lmErr_other", code);
    }

    /// <summary>A spawn point from the map or from the tablet: into the server's own region.</summary>
    private JsonObject LiveMapSpawn(string server, int x, int y, int z)
    {
        var (r, region) = SpawnApi.AddPoint(_ws, _ws.Open(server), new SpawnPoint(x, y, z));
        if (!r.Ok) throw new InvalidOperationException(string.Join("; ", r.Errors.Select(e =>
            Texts.Error(new ValueError(e.Code, e.Args.Select(a => Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture) ?? "").ToArray())))));
        return new JsonObject { ["ok"] = true, ["region"] = region, ["backup"] = r.BackupDir };
    }

    // ---------- what is asked from the game ----------

    private sealed record TabletJob(string Id, string By, string Op, string Server, CancellationTokenSource Cancel, DateTime? At)
    {
        /// <summary>The countdown is over: it cannot be called off any more.</summary>
        public volatile bool Quitting;
    }

    private volatile TabletJob? _tabletJob;
    private readonly List<JsonObject> _tabletResults = [];
    private (DateTime At, string Server, string Can)? _tabletCan;

    /// <summary>What somebody asked for in the game is being done or counts down in this window; closing it would cut it short.</summary>
    public bool TabletWaits => _tabletJob is not null;

    /// <summary>Runs as long as the window is open: starts the service when it was used here before, then every 2 s takes the game's requests.</summary>
    public async Task LiveMapLoopAsync(CancellationToken ct)
    {
        if (_settings.LiveMap == true && LiveMap.Installed)
        {
            try { await LiveMap.EnsureAsync(ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested) { AppLog.Error("livemap", ex); }
        }
        string? told = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await LiveMapPollAsync(ct);
                await Task.Delay(2000, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // Whatever it was, the next request must be answered; the same trouble is logged once.
                if (told != ex.Message) AppLog.Error("livemap", ex);
                told = ex.Message;
                try { await Task.Delay(5000, ct); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task LiveMapPollAsync(CancellationToken ct)
    {
        if (await LiveMap.FindAsync(ct) is not { Api: LiveMapHost.Api } st) return;
        var can = await Task.Run(() => TabletCan(st), ct);
        List<JsonObject> results;
        lock (_tabletResults) { results = [.. _tabletResults]; _tabletResults.Clear(); }
        var sent = false;
        JsonNode? answer = null;
        try
        {
            (var code, answer) = await LiveMap.ApiAsync("api/host/poll", new JsonObject
            {
                ["name"] = "PZ Server Studio",
                ["can"] = new JsonArray(can.Select(c => (JsonNode)c).ToArray()),
                ["results"] = new JsonArray(results.Select(r => r.DeepClone()).ToArray()),
            }, ct);
            sent = code == 200;
        }
        finally { if (!sent) lock (_tabletResults) _tabletResults.InsertRange(0, results); }
        foreach (var q in ((answer as JsonObject)?["requests"] as JsonArray ?? []).OfType<JsonObject>()) Take(q, st.Server, can);
    }

    /// <summary>Only what would really be done now: the tablet shows no other buttons.</summary>
    private List<string> TabletCan(LiveMapStatus st)
    {
        if (!st.Live || st.Server.Length == 0) return [];
        lock (_gate)
        {
            if (!SameProfile(st.Profile) || !_ws.Servers().Contains(st.Server, StringComparer.OrdinalIgnoreCase)) return [];
            // Looking for the server's process is slow for every 2 seconds.
            if (_tabletCan is not { } known || known.Server != st.Server || DateTime.UtcNow - known.At > TimeSpan.FromSeconds(10))
            {
                var cfg = _ws.Open(st.Server);
                var run = ServerProcess.Running(cfg.ProfileDir, cfg.Name);
                var o = Launcher.Options(_settings);
                var list = new List<string>();
                // LiveMap reads the password from the .ini and loses the server when it was changed there; this app still has it.
                var rcon = RconApi.Current(cfg);
                if (run is not null && (st.Rcon || rcon != RconApi.Settings(cfg)) && RconApi.IsOn(rcon))
                {
                    if (ServerWorld.Exists(cfg)) list.Add("backup");
                    if (run.Host is null) list.Add("stop");
                    // Only one started from here: another starter may bring its server back by itself, and there would be two.
                    if (run.Host is null && DedicatedServer.IsInstall(o.InstallDir) && ServerProcess.ScriptWindow(cfg.ProfileDir, cfg.Name, Launcher.ScriptPath(cfg.ProfileDir, cfg.Name)) is not null) list.Add("restart");
                }
                if (run is { Host: null } && o.SteamCmd is not null && DedicatedServer.IsInstall(o.InstallDir) && DedicatedServer.WorkshopIds(cfg).Count > 0) list.Add("update_mods");
                _tabletCan = known = (DateTime.UtcNow, st.Server, string.Join(' ', list));
            }
            var can = new List<string> { "spawn" };
            if (EditorHost is not null) can.Add("world");
            if (_tabletJob is null && !_updating) can.AddRange(known.Can.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return can;
        }
    }

    private void Answer(TabletJob j, string state, string text) => Answer(j.Id, j.By, j.Op, state, text);

    private void Answer(string id, string by, string op, string state, string text, int? x = null, int? y = null)
    {
        lock (_tabletResults) _tabletResults.Add(new JsonObject { ["id"] = id, ["state"] = state, ["text"] = text });
        Push?.Invoke(new JsonObject { ["event"] = "liveMapRequest", ["by"] = by, ["op"] = op, ["state"] = state, ["text"] = text, ["x"] = x, ["y"] = y }.ToJsonString(Catalog.Json));
    }

    private void Take(JsonObject q, string server, List<string> can)
    {
        string S(string k) => q[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        int? N(string k) => q[k] is JsonValue v && v.TryGetValue<double>(out var n) && Math.Abs(n) < 1e6 ? (int)Math.Floor(n) : null;
        var (id, by, op) = (S("id"), S("by"), S("op"));
        if (id.Length == 0) return;
        try
        {
            if (!can.Contains(op)) { Answer(id, by, op, "error", Texts.App("lmTabCannot")); return; }
            switch (op)
            {
                case "spawn" when N("x") is { } x && N("y") is { } y:
                    lock (_gate) LiveMapSpawn(server, x, y, N("z") ?? 0);
                    Answer(id, by, op, "ok", Texts.App("lmTabSpawn", x, y), x, y);
                    return;
                case "world" when N("x") is { } x && N("y") is { } y:
                    Answer(id, by, op, "ok", Texts.App("lmTabWorld"), x, y);
                    return;
                case "backup" or "update_mods" or "restart" or "stop":
                    var minutes = op is "restart" or "stop" ? Math.Clamp(N("minutes") ?? 0, 0, 60) : (int?)null;
                    var job = new TabletJob(id, by, op, server, new CancellationTokenSource(), minutes is { } m ? DateTime.Now.AddMinutes(m) : null);
                    lock (_gate)
                    {
                        if (_tabletJob is not null || _updating) { Answer(job, "error", Texts.App("lmTabBusy")); return; }
                        _tabletJob = job;
                    }
                    _ = Task.Run(() => RunTabletJobAsync(job, minutes ?? 0));
                    return;
                default:
                    Answer(id, by, op, "error", Texts.App("lmTabCannot"));
                    return;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { Answer(id, by, op, "error", ex.Message); }
    }

    private async Task RunTabletJobAsync(TabletJob j, int minutes)
    {
        try
        {
            var text = j.Op switch
            {
                "backup" => await TabletBackupAsync(j),
                "update_mods" => await TabletModsAsync(j),
                _ => await TabletQuitAsync(j, minutes),
            };
            Answer(j, "ok", text);
        }
        catch (OperationCanceledException) { Answer(j, "error", Texts.App("lmTabCancelled")); }
        catch (RconException ex) { Answer(j, "error", RconError(ex)); }
        catch (InvalidOperationException ex) { Answer(j, "error", ex.Message.Contains('.') && !ex.Message.Contains(' ') ? Texts.Error(new ValueError(ex.Message)) : ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            AppLog.Error("livemap", ex);
            Answer(j, "error", ex.Message);
        }
        finally { _tabletJob = null; _tabletCan = null; }
    }

    private async Task<string> TabletBackupAsync(TabletJob j)
    {
        var cfg = OpenLocked(j.Server);
        Answer(j, "running", Texts.App("lmTabBackupRuns"));
        await RconApi.RunAsync(cfg, "save");
        await Task.Delay(TimeSpan.FromSeconds(3));  // the game goes on writing for a moment after its answer
        var b = WorldBackups.CopyLive(cfg.ProfileDir, cfg.Name);
        return Texts.App("lmTabBackup", b.Time.ToString("HH:mm"), (b.Size / 1048576.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture));
    }

    private async Task<string> TabletModsAsync(TabletJob j)
    {
        Answer(j, "running", Texts.App("lmTabModsRun"));
        var r = await LaunchUpdateAsync(new JsonObject { ["server"] = j.Server }) as JsonObject;
        return r?["ok"]?.GetValue<bool>() == true ? Texts.App("lmTabMods") : throw new InvalidOperationException(Texts.App("lmTabModsBad"));
    }

    /// <summary>A restart: the running start script does it when it has a schedule (it looks for the flag), otherwise the app starts the server anew.</summary>
    private async Task<string> TabletQuitAsync(TabletJob j, int minutes)
    {
        var restart = j.Op == "restart";
        ServerConfig cfg;
        LaunchOptions o;
        lock (_gate)
        {
            _settings.TakeShared();
            cfg = _ws.Open(j.Server);
            o = Launcher.Options(_settings, server: j.Server);
        }
        var flag = restart && o.Restart is not null ? ServerRestart.FlagPath(cfg.ProfileDir, cfg.Name) : "";
        var window = ServerProcess.ScriptWindow(cfg.ProfileDir, cfg.Name, Launcher.ScriptPath(cfg.ProfileDir, cfg.Name));
        Answer(j, "running", minutes > 0 ? Texts.App(restart ? "restartWarn" : "stopWarn", minutes) : Texts.App(restart ? "lmTabRestartNow" : "lmTabStopNow"));
        var said = false;
        // This very server: one started anew meanwhile (by its schedule) is not stopped a second time.
        var pids = ServerProcess.Find(cfg.ProfileDir, cfg.Name);
        try
        {
            await ServerRestart.QuitInAsync(minutes, new ServerRestart.Host
            {
                Running = () => ServerProcess.Find(cfg.ProfileDir, cfg.Name).Intersect(pids).Any(),
                Quitting = () => j.Quitting = true,
                Rcon = async cmd => { var r = await RconApi.RunAsync(cfg, cmd); said = true; return r; },
                WarnText = m => Texts.App(restart ? "restartWarn" : "stopWarn", m),
                NowText = Texts.App(restart ? "restartNow" : "stopNow"),
                Flag = flag,
            }, j.Cancel.Token);
        }
        catch (OperationCanceledException) when (said)
        {
            try { await RconApi.RunAsync(cfg, "servermsg " + Rcon.Quote(Texts.App(restart ? "lmSayRestartOff" : "lmSayStopOff"))); }
            catch (RconException) { }
            throw;
        }
        if (!restart) return Texts.App("lmTabStopped");
        if (flag.Length > 0)
        {
            // The script takes the flag away as soon as the server has ended; one started before the schedule was made does not.
            for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(20) && File.Exists(flag);) await Task.Delay(250);
            if (!File.Exists(flag)) return Texts.App("lmTabRestarted");
            File.Delete(flag);
        }
        lock (_gate)
        {
            if (ServerProcess.Find(cfg.ProfileDir, cfg.Name).Count > 0) return Texts.App("lmTabRestarted");
            Launcher.Start(cfg.ProfileDir, cfg.Name, o);
        }
        // The old start script now waits for a key in a window nobody needs.
        if (window is { } w) ServerProcess.CloseScriptWindow(w, Launcher.ScriptPath(cfg.ProfileDir, cfg.Name));
        return Texts.App("lmTabRestarted");
    }

    /// <summary>Calls off a restart or stop that still counts down.</summary>
    public JsonNode? LiveMapCancel()
    {
        if (_tabletJob is { At: not null, Quitting: false } j) j.Cancel.Cancel();
        return null;
    }
}
