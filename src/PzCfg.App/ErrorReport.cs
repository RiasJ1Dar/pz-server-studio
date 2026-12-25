using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// A text to send when something goes wrong: versions, a few facts about the setup and the end of the app's log.
/// In English, for whoever reads it. Passwords, tokens, addresses and the user's name are cut out (<see cref="Redact"/>).
/// </summary>
public static class ErrorReport
{
    public const int LogLines = 80;

    public static string Build(Workspace? ws, Settings settings, string? server = null, string? editor = null)
    {
        var sb = new StringBuilder();
        void Line(string name, object? value) => sb.Append(name).Append(": ").Append(Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } v ? v : "-").Append('\n');
        string? Try(Func<string?> f)
        {
            try { return f(); }
            catch (Exception ex) { return ex.GetType().Name; }
        }
        Line("PZ Server Studio", Program.AppVersion);
        Line("Windows", RuntimeInformation.OSDescription + ", " + CultureInfo.InstalledUICulture.Name);
        Line("WebView2", Try(() => Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString()));
        Line("Language", settings.Lang);
        var secrets = new List<string?>();
        if (ws is not null)
        {
            Line("Game", Try(() => ServerInstall.Game(ws.GameDir) is { Version: not null } g ? g.Version + ", branch " + (g.Branch ?? "?") : "not found"));
            Line("Settings schema", ws.Schema.GameVersion);
            Line("Dedicated server", Try(() => ServerInstall.Server(ws.ServerInstallDir) is { Version: not null } i ? i.Version + (i.SteamLibrary ? ", Steam library" : ", steamcmd") : "none"));
            Line("World editor", editor);
            Line("Servers", Try(() => ws.Servers().Count.ToString(CultureInfo.InvariantCulture)));
            foreach (var name in Safe(ws.Servers))
                if (Safe(() => ws.Open(name)) is { } cfg)
                    secrets.AddRange(ServerBundle.Secret.Select(k => cfg.Ini.Get(k)));
            if (server is not null && Safe(() => ws.Servers()).Contains(server))
                Line("This server's mods", Try(() =>
                {
                    var mods = ServerMods.ParseList(ws.Open(server).Ini.Get("Mods"));
                    var found = mods.Select(id => ServerMods.Find(ws.AllMods(), id)).ToList();
                    return $"{mods.Count}, not from the Workshop {found.Count(m => m is { WorkshopId: null })}, not found {found.Count(m => m is null)}";
                }));
        }
        sb.Append("\nLog:\n");
        var log = AppLog.Tail(LogLines);
        // Only the log can hold the user's things; a version like 131.0.2903.112 above would pass for an address.
        sb.Append(log.Count == 0 ? "(empty)" : Redact.All(string.Join('\n', log), secrets, Environment.UserName)).Append('\n');
        return sb.ToString();
    }

    private static IReadOnlyList<string> Safe(Func<IReadOnlyList<string>> f)
    {
        try { return f(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return []; }
    }

    private static ServerConfig? Safe(Func<ServerConfig> f)
    {
        try { return f(); }
        catch (Exception) { return null; }
    }
}
