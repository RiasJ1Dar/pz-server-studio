namespace PzCfg.Core;

/// <summary>Where the app keeps its own files: settings.json, WebView2, steamcmd, the world editor.</summary>
public static class AppPaths
{
    /// <summary>%LOCALAPPDATA%\PzServerConfig, or the folder in PZCFG_DATA: the window tests must not touch the user's settings.</summary>
    public static string Data => Environment.GetEnvironmentVariable("PZCFG_DATA") is { Length: > 0 } dir
        ? Path.GetFullPath(dir)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PzServerConfig");
}
