using System.Windows;
using PzCfg.Core;

namespace PzCfg.App;

/// <summary>
/// Command line: PzServerConfig.exe [--mcp | --update-mods | --update-server] [--profile &lt;dir&gt;] [--server &lt;name&gt;] [--lang uk|en]
/// [--install &lt;dedicated server dir&gt;] [--steamcmd &lt;steamcmd.exe&gt;] [--nosteam]
/// </summary>
public sealed record CliOptions(bool Mcp, string? Profile, string? Server, string? Lang)
{
    public bool UpdateMods { get; init; }
    public bool UpdateServer { get; init; }
    public string? Install { get; init; }
    public string? SteamCmd { get; init; }
    public bool NoSteam { get; init; }
    /// <summary>--restarter --at 06:00,18:00 --warn 10,5,1: the scheduled-restart helper the start script runs next to the server.</summary>
    public bool Restarter { get; init; }
    /// <summary>--crashed --code &lt;n&gt;: the start script asks whether to start the server again.</summary>
    public bool Crashed { get; init; }
    /// <summary>--keep-edits: the start script puts back what was saved while the server ran and the game threw out (RunningEdits).</summary>
    public bool KeepEdits { get; init; }
    public int? Code { get; init; }
    public string? At { get; init; }
    public string? Warn { get; init; }

    public static CliOptions Parse(string[] args)
    {
        bool mcp = false, update = false, updateServer = false, nosteam = false, restarter = false, crashed = false, keepEdits = false;
        int? code = null;
        string? profile = null, server = null, lang = null, install = null, steamcmd = null, at = null, warn = null;
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case "--mcp": mcp = true; break;
                case "--profile": profile = Next(); break;
                case "--server": server = Next(); break;
                case "--lang": lang = Next(); break;
                case "--update-mods": update = true; break;
                case "--update-server": updateServer = true; break;
                case "--install": install = Next(); break;
                case "--steamcmd": steamcmd = Next(); break;
                case "--nosteam": nosteam = true; break;
                case "--restarter": restarter = true; break;
                case "--crashed": crashed = true; break;
                case "--keep-edits": keepEdits = true; break;
                case "--code": code = int.TryParse(Next(), out var n) ? n : null; break;
                case "--at": at = Next(); break;
                case "--warn": warn = Next(); break;
            }
        }
        return new CliOptions(mcp, profile, server, lang) { UpdateMods = update, UpdateServer = updateServer, Install = install, SteamCmd = steamcmd, NoSteam = nosteam,
            Restarter = restarter, At = at, Warn = warn, Crashed = crashed, Code = code, KeepEdits = keepEdits };
    }
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var options = CliOptions.Parse(args);
        AppLog.Who = (options.Mcp ? "mcp " : options.Restarter || options.Crashed || options.KeepEdits || options.UpdateMods || options.UpdateServer ? "script " : "window ") + AppVersion;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write("fatal", e.ExceptionObject.ToString() ?? "");
        TaskScheduler.UnobservedTaskException += (_, e) => AppLog.Error("task", e.Exception);
        if (options.Mcp) return McpMode.RunAsync(options).GetAwaiter().GetResult();
        if (options.Restarter) return Launcher.RunRestarter(options);
        if (options.Crashed) return Launcher.RunCrashed(options);
        if (options.KeepEdits) return Launcher.RunKeepEdits(options);
        if (options.UpdateMods || options.UpdateServer) return Launcher.RunCli(options);

        if (Bridge.SingleFile) AppUpdate.CleanOld(ExePath);  // what an update left behind
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        MainWindow? window = null;
        app.DispatcherUnhandledException += (_, e) =>
        {
            AppLog.Error("window", e.Exception);
            e.Handled = true;
            var texts = AppTexts.Load(options.Lang ?? Settings.Load().Lang ?? "uk");
            if (MessageBox.Show(texts.App("reportCrash", e.Exception.Message), "PZ Server Studio", MessageBoxButton.YesNo, MessageBoxImage.Error) != MessageBoxResult.Yes) return;
            // Another program may hold the clipboard for a moment.
            try { Clipboard.SetDataObject(window?.Report() ?? ErrorReport.Build(null, Settings.Load()), true); }
            catch (System.Runtime.InteropServices.ExternalException ex) { AppLog.Error("clipboard", ex); }
        };
        window = new MainWindow(options);
        app.Run(window);
        return 0;
    }

    public static string ExePath => Environment.ProcessPath ?? "PzServerConfig.exe";

    public static string AppVersion =>
        typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
