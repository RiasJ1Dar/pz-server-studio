using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>A server in one file (<see cref="ServerBundle"/>) and the news about its Workshop mods (<see cref="WorkshopNews"/>).</summary>
public sealed partial class Bridge
{
    private ServerBundle? _bundle; // the opened file, until it becomes a server

    /// <summary>The window tests (PZCFG_UITEST) cannot use Windows' file dialogs and give the path themselves.</summary>
    private static string? TestPath(JsonObject p) =>
        Environment.GetEnvironmentVariable("PZCFG_UITEST") is { Length: > 0 } ? p["path"]?.GetValue<string>() : null;

    private T Bundle<T>(Func<T> f)
    {
        try { return Manage(f); }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("bundle.", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(Texts.Error(new ValueError(ex.Message)), ex);
        }
    }

    private JsonObject BundleSave(JsonObject p) => Bundle(() =>
    {
        var server = p["server"]!.GetValue<string>();
        var saved = ServerBundle.Save(_ws.Open(server), _ws.GameDir, _ws.AllMods(), _ws.GameVersion.ToString(), Program.AppVersion);
        var path = TestPath(p);
        if (path is null)
            _owner.Dispatcher.Invoke(() =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = Texts.App("bundleSaveTitle"),
                    FileName = server + ServerBundle.Extension,
                    DefaultExt = ServerBundle.Extension,
                    Filter = BundleFilter,
                };
                if (dlg.ShowDialog(_owner) == true) path = dlg.FileName;
            });
        if (path is null) return new JsonObject { ["cancelled"] = true };
        ServerConfig.WriteAtomic(path, new UTF8Encoding(false).GetBytes(saved.Text));
        return new JsonObject
        {
            ["path"] = path,
            ["leftOut"] = ToNode(saved.LeftOut),
            ["mentions"] = ToNode(saved.Mentions),
            ["skippedRegions"] = ToNode(saved.SkippedRegions),
        };
    });

    private string BundleFilter => $"{Texts.App("bundleFilter")} (*{ServerBundle.Extension})|*{ServerBundle.Extension}";

    private JsonObject BundleOpen(JsonObject p) => Bundle(() =>
    {
        var path = TestPath(p);
        if (path is null)
            _owner.Dispatcher.Invoke(() =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = Texts.App("bundleOpenTitle"), Filter = BundleFilter };
                if (dlg.ShowDialog(_owner) == true) path = dlg.FileName;
            });
        if (path is null) return new JsonObject { ["cancelled"] = true };
        var b = ServerBundle.Load(path);
        _bundle = b;
        var all = _ws.AllMods(refresh: true);
        var extra = ServerMods.ParseList(b.Ini.FirstOrDefault(p => p.Key == "WorkshopItems").Value, false).Where(DedicatedServer.IsWorkshopId)
            .Where(id => b.Mods.All(m => m.WorkshopId != id) && all.All(m => m.WorkshopId != id)).Distinct();
        return new JsonObject
        {
            ["extra"] = ToNode(extra),
            ["file"] = Path.GetFileName(path),
            ["name"] = b.Name,
            ["free"] = ServerManage.FreeName(_ws.ProfileDir, b.Name),
            ["game"] = b.GameVersion,
            ["gameHere"] = _ws.GameVersion.ToString(),
            ["settings"] = b.Ini.Count + b.SandboxCount,
            ["regions"] = b.Regions.Count,
            ["points"] = b.PointCount,
            ["mods"] = new JsonArray(b.Mods.Select(m => (JsonNode)new JsonObject
            {
                ["id"] = m.Id, ["name"] = m.Name, ["workshop"] = m.WorkshopId, ["installed"] = ServerMods.Find(all, m.Id) is not null,
            }).ToArray()),
        };
    });

    private JsonObject BundleCreate(string name) => Bundle(() =>
    {
        ServerManage.Create(_ws.ProfileDir, name, _bundle ?? throw new InvalidOperationException("bundle.bad"));
        _bundle = null;
        return Servers(name);
    });

    // ---------- news about the Workshop mods ----------

    private static readonly TimeSpan NewsAge = TimeSpan.FromMinutes(15);
    private readonly Dictionary<string, (WorkshopDetails Details, DateTime At)> _news = [];

    /// <summary>Asks by itself only when the app may look for updates (the same switch as for its own); "force" is the user's button.</summary>
    private async Task<JsonNode?> ModNewsAsync(JsonObject p)
    {
        var force = p["force"]?.GetValue<bool>() == true;
        var auto = _settings.UpdateCheck != false && Environment.GetEnvironmentVariable("PZCFG_NO_UPDATE_CHECK") != "1";
        var cfg = OpenLocked(p["server"]!.GetValue<string>());
        var ids = DedicatedServer.WorkshopIds(cfg).Distinct().ToList();
        if (ids.Count == 0 || !force && !auto) return new JsonObject { ["checked"] = false, ["items"] = new JsonArray() };

        List<string> ask;
        lock (_news) ask = ids.Where(id => force || !_news.TryGetValue(id, out var n) || DateTime.UtcNow - n.At > NewsAge).ToList();
        string? error = null;
        if (ask.Count > 0)
        {
            try
            {
                using var http = AppUpdate.NewClient(Program.AppVersion);
                var got = await WorkshopNews.AskAsync(http, ask);
                lock (_news) foreach (var (id, d) in got) _news[id] = (d, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
            {
                error = Texts.App("modNewsOffline");
            }
        }
        Dictionary<string, WorkshopDetails> known;
        lock (_news) known = ids.Where(_news.ContainsKey).ToDictionary(id => id, id => _news[id].Details);
        var (items, where, run) = await Task.Run(() => ModNews.Of(cfg, ids, known, Launcher.Options(_settings).InstallDir));
        return new JsonObject
        {
            ["checked"] = known.Count > 0,
            ["error"] = error,
            ["running"] = run is not null,
            ["where"] = where,
            // A server started with Steam downloads new versions of its mods itself; without Steam that takes steamcmd.
            ["autoUpdate"] = Launcher.Options(_settings) is var o && (o.Steam || o.UpdateMods && o.SteamCmd is not null),
            ["items"] = ToNode(items),
        };
    }
}

/// <summary>Which copy of the mods to compare: the running server's own, else the dedicated server's when it has any of them, else the game's.</summary>
public static class ModNews
{
    public static (List<WorkshopItemNews> Items, string Where, RunningServer? Running) Of(ServerConfig cfg, IReadOnlyList<string> ids,
        IReadOnlyDictionary<string, WorkshopDetails> known, string installDir)
    {
        var run = ServerProcess.Running(cfg.ProfileDir, cfg.Name);
        var server = installDir.Length > 0 ? WorkshopNews.ReadInstalled(DedicatedServer.WorkshopContentDir(installDir)) : [];
        var useServer = run is not null ? run.Host is null : ids.Any(server.ContainsKey);
        var installed = server;
        if (!useServer)
        {
            installed = [];
            foreach (var dir in GameLocator.WorkshopContentDirs())
                foreach (var (id, t) in WorkshopNews.ReadInstalled(dir)) installed[id] = t;
        }
        return (WorkshopNews.Compare(ids, known, installed, run?.Started), useServer ? "server" : "game", run);
    }
}
