using System.IO;
using System.Text.Json.Nodes;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>What is given to others: the archive with a server's mods that are not in the Workshop (<see cref="FriendMods"/>) and the error report.</summary>
public sealed partial class Bridge
{
    private JsonObject FriendState(string server, FriendModSet set)
    {
        var pack = _settings.FriendPack(server);
        return new JsonObject
        {
            ["server"] = server,
            ["state"] = FriendMods.State(set, pack),
            ["mods"] = ToNode(set.Mods.Select(m => new { m.Id, m.Name, m.Folder, m.Bytes })),
            ["bytes"] = set.Bytes,
            ["at"] = pack is { Stamp: not FriendPack.Off } ? pack.At.ToString("s", System.Globalization.CultureInfo.InvariantCulture) : null,
        };
    }

    private IReadOnlyList<ModInfo> FriendModsOf(string server)
    {
        lock (_gate) return FriendMods.Of(_ws.AllMods(), _ws.Open(server).Ini.Get("Mods"));
    }

    /// <summary>The mods players have to install by hand, and whether the last archive still holds them as they are. <c>remind: false</c> = no more reminders.</summary>
    private async Task<JsonNode?> FriendModsAsync(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        var set = await Task.Run(() => FriendMods.Scan(FriendModsOf(server)));
        lock (_gate)
        {
            _settings.TakeShared();
            if (p["remind"]?.GetValue<bool>() == false)
            {
                _settings.SetFriendPack(server, new FriendPack(FriendPack.Off, DateTime.Now, null));
                _settings.Save();
            }
            return FriendState(server, set);
        }
    }

    private async Task<JsonNode?> FriendPackAsync(JsonObject p)
    {
        var server = p["server"]!.GetValue<string>();
        var path = TestPath(p);
        if (path is null)
            _owner.Dispatcher.Invoke(() =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Title = Texts.App("friendsSaveTitle"),
                    FileName = server + "-mods.zip",
                    DefaultExt = ".zip",
                    Filter = "ZIP (*.zip)|*.zip",
                };
                if (dlg.ShowDialog(_owner) == true) path = dlg.FileName;
            });
        if (path is null) return new JsonObject { ["cancelled"] = true };
        void Progress(int percent) => Push?.Invoke(new JsonObject { ["event"] = "friendPack", ["percent"] = percent }.ToJsonString(Catalog.Json));
        FriendModSet set;
        try { set = await Task.Run(() => PackFriendMods(_ws, FriendModsOf(server), server, path, Progress)); }
        catch (InvalidOperationException ex) when (ex.Message == "friends.none") { throw new InvalidOperationException(Texts.Error(new ValueError(ex.Message)), ex); }
        lock (_gate)
        {
            _settings.TakeShared();
            _settings.SetFriendPack(server, new FriendPack(set.Stamp, DateTime.Now, path));
            _settings.Save();
            var res = FriendState(server, set);
            res["path"] = path;
            res["size"] = new FileInfo(path).Length;
            return res;
        }
    }

    /// <summary>Writes the archive with the note in both languages; shared with MCP.</summary>
    public static FriendModSet PackFriendMods(Workspace ws, IReadOnlyList<ModInfo> mods, string server, string path, Action<int>? progress = null)
    {
        var set = FriendMods.Scan(mods);
        var list = string.Join('\n', set.Mods.Select(m => $"  mods\\{m.Folder}  ({m.Name})"));
        var readme = string.Join("\n\n----------------------------------------\n\n",
            new[] { "uk", "en" }.Select(l => AppTexts.Load(l).App("friendsReadme", server, ws.InstalledGame ?? ws.GameVersion.ToString(), list)));
        FriendMods.Pack(set, path, readme + "\n", progress);
        return set;
    }

    // ---------- the error report ----------

    public string Report(string? server = null)
    {
        var editor = EditorHost is null ? "none" : EmbeddedEditor.Version ?? "from source";
        // After a crash of the window: whoever holds the lock may itself be waiting for the window.
        if (!Monitor.TryEnter(_gate, TimeSpan.FromSeconds(3))) return ErrorReport.Build(null, _settings, null, editor);
        try { return ErrorReport.Build(_ws, _settings, server ?? _startServer, editor); }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>An error of the page itself (window.onerror).</summary>
    private static JsonNode? PageError(JsonObject p)
    {
        AppLog.Write("page", p["text"]?.GetValue<string>() ?? "");
        return null;
    }
}
