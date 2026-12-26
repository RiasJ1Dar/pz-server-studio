using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PzCfg.Core;

/// <summary>The LiveMap service carried inside this app: its version and the SHA-256 written at build time.</summary>
public sealed record LiveMapBundle(string Version, string Sha256, Func<Stream> Open);

/// <summary>&lt;data&gt;\instance.json: where the running service listens and the token of this start. Trusted only once it answers.</summary>
public sealed record LiveMapInstance(string Version, int Api, int Pid, int Port, string Token);

/// <summary>GET /api/host/status.</summary>
public sealed record LiveMapStatus(string Version, int Api, string Profile, string Owner, bool Live, string Server, string Mod, int Players,
    bool Rcon, bool Tiles, IReadOnlyList<string> Urls, int Devices);

/// <summary>What the installed service is set up for (its config.json): the profile, the owner's name in the game, open to the home network or not.</summary>
public sealed record LiveMapConfig(string Profile, string Owner, bool Lan);

/// <summary>Code: a text key under "errors" (livemap.*).</summary>
public sealed class LiveMapException(string code, params string[] args) : Exception(code + (args.Length > 0 ? ": " + string.Join(", ", args) : ""))
{
    public string Code { get; } = code;
    public string[] Args { get; } = args;
}

/// <summary>
/// The LiveMap service (the live map and admin actions, also for a phone). Unlike the world editor there is one per computer,
/// shared with LiveMap's own installer, and it keeps running when this app is closed: the phone looks at it.
/// Contract: docs/INTEGRATION.md of LiveMap, API 1.
/// </summary>
public sealed class LiveMapHost : IDisposable
{
    public const int Api = 1;
    public const string ExeName = "livemap-server.exe";
    public const string TokenHeader = "X-LiveMap-Host";
    public const string PostHeader = "X-LiveMap";
    private const int PortBusy = 3;

    private readonly LiveMapBundle? _bundle;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    private volatile LiveMapInstance? _at;

    /// <summary>
    /// %LOCALAPPDATA%\Programs\LiveMap, the same as LiveMap's installer: a firewall rule is bound to the path. PZCFG_LIVEMAP_DIR, or a
    /// data folder of its own (PZCFG_DATA), moves it: tests must not touch the user's service.
    /// </summary>
    public static string DefaultDir =>
        Environment.GetEnvironmentVariable("PZCFG_LIVEMAP_DIR") is { Length: > 0 } dir ? Path.GetFullPath(dir)
        : Environment.GetEnvironmentVariable("PZCFG_DATA") is { Length: > 0 } ? Path.Combine(AppPaths.Data, "LiveMap")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LiveMap");

    public LiveMapHost(string dir, LiveMapBundle? bundle)
    {
        Dir = Path.GetFullPath(dir);
        _bundle = bundle;
    }

    public string Dir { get; }
    public string Exe => Path.Combine(Dir, ExeName);
    public string DataDir => Path.Combine(Dir, "data");
    public string LogFile => Path.Combine(DataDir, "service.log");
    public string? BundledVersion => _bundle?.Version;
    public bool Installed => File.Exists(Exe);

    /// <summary>The shortcut that starts the service with Windows, named as LiveMap's installer names it: never two of them.</summary>
    public string AutostartLink { get; init; } = Path.Combine(Environment.GetEnvironmentVariable("PZCFG_DATA") is { Length: > 0 }
        ? Path.Combine(AppPaths.Data, "Startup") : Environment.GetFolderPath(Environment.SpecialFolder.Startup), "LiveMap.lnk");

    public bool Autostart => File.Exists(AutostartLink);

    /// <summary>Puts the shortcut there or takes it away.</summary>
    public void SetAutostart(bool on)
    {
        if (!on) { File.Delete(AutostartLink); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartLink)!);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!)!;
        dynamic link = shell.CreateShortcut(AutostartLink);
        link.TargetPath = Exe;
        link.Arguments = "serve";
        link.WorkingDirectory = Dir;
        link.Description = "LiveMap";
        link.Save();
    }

    /// <summary>How long a start may take before it counts as failed.</summary>
    public TimeSpan StartWait { get; init; } = TimeSpan.FromSeconds(20);

    // ---------- what is there ----------

    /// <summary>Null when the service was never set up.</summary>
    public LiveMapConfig? Config()
    {
        if (ReadJson(Path.Combine(DataDir, "config.json")) is not { } c) return null;
        var (profile, owner) = (Str(c, "cachedir"), Str(c, "owner"));
        if (profile.Length == 0 || owner.Length == 0) return null;
        var listen = (c["listen"] as JsonArray ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToList();
        return new LiveMapConfig(profile, owner, listen.Any(l => !l.StartsWith("127.", StringComparison.Ordinal)
            && !l.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("[::1]", StringComparison.Ordinal)));
    }

    /// <summary>The running service, or null. Asks it: instance.json also stays behind when the process was killed.</summary>
    public async Task<LiveMapStatus?> FindAsync(CancellationToken ct = default)
    {
        if (ReadInstance() is not { } at) { _at = null; return null; }
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            using var r = await _http.SendAsync(Request(at, HttpMethod.Get, "api/host/status", null), limit.Token);
            if (!r.IsSuccessStatusCode || JsonNode.Parse(await r.Content.ReadAsStringAsync(limit.Token)) is not JsonObject s || Str(s, "app") != "livemap") { _at = null; return null; }
            _at = at;
            return new LiveMapStatus(Str(s, "version"), Int(s, "api"), Str(s, "profile"), Str(s, "owner"), Bool(s, "live"), Str(s, "server"), Str(s, "mod"),
                Int(s, "players"), Bool(s, "rcon"), Bool(s, "tiles"),
                (s["urls"] as JsonArray ?? []).Select(u => u?.ToString() ?? "").Where(u => u.Length > 0).ToList(), Int(s, "devices"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            _at = null;
            return null;
        }
    }

    /// <summary>The installed program's version; null when it is missing, broken or older than 0.5.2 (those do not tell).</summary>
    public async Task<string?> InstalledVersionAsync(CancellationToken ct = default)
    {
        if (!Installed) return null;
        try { var (code, o) = await RunAsync(["version"], ct); return code == 0 && Str(o, "app") == "livemap" ? Str(o, "version") : null; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or LiveMapException) { return null; }
    }

    /// <summary>Is <paramref name="version"/> older than <paramref name="than"/>? A version nobody could tell is.</summary>
    public static bool Older(string? version, string than) =>
        !Version.TryParse(version?.Split('-', '+')[0], out var a) || Version.TryParse(than.Split('-', '+')[0], out var b) && a < b;

    // ---------- install, set up, start, stop ----------

    /// <summary>
    /// The service, running: installed or updated from this app when the one there is older (never the other way round) and started.
    /// It must have been set up (<see cref="SetupAsync"/>).
    /// </summary>
    public async Task<LiveMapStatus> EnsureAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = await FindAsync(ct);
            if (now is not null && (_bundle is null || !Older(now.Version, _bundle.Version))) return Checked(now);
            if (Config() is null) throw new LiveMapException("livemap.notSetUp");
            await StopCoreAsync(ct);
            await InstallAsync(ct);
            return await StartCoreAsync(ct);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Installs it when needed, tells it the server's profile and whose map it is, and starts it (again).</summary>
    public async Task<LiveMapStatus> SetupAsync(string profile, string? gameDir, string owner, bool lan, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var ran = await FindAsync(ct) is not null;
            try { return await SetupCoreAsync(profile, gameDir, owner, lan, ct); }
            catch (LiveMapException) when (ran && Config() is not null)
            {
                // What worked goes on working with what it had; the reason is still told.
                try { await StartCoreAsync(ct); } catch (LiveMapException) { }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<LiveMapStatus> SetupCoreAsync(string profile, string? gameDir, string owner, bool lan, CancellationToken ct)
    {
        await StopCoreAsync(ct);
        await InstallAsync(ct);
        List<string> args = ["setup", "-data", DataDir, "-cachedir", profile, "-owner", owner];
        if (gameDir is not null) args.AddRange(["-game", gameDir]);
        if (!lan) args.Add("-local-only");
        Directory.CreateDirectory(DataDir);
        var (code, o) = await RunAsync(args, ct);
        if (code != 0) throw new LiveMapException("livemap." + (Str(o, "error") is { Length: > 0 } e ? e : "io"), Str(o, "detail"));
        return await StartCoreAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { await StopCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    private static LiveMapStatus Checked(LiveMapStatus s) => s.Api == Api ? s : throw new LiveMapException("livemap.api", s.Version);

    private async Task InstallAsync(CancellationToken ct)
    {
        if (_bundle is null)
        {
            if (!Installed) throw new LiveMapException("livemap.notInstalled");
            return;
        }
        if (Installed)
        {
            // No answer may be an antivirus still looking at the file: a newer program must not be replaced for that.
            var version = await InstalledVersionAsync(ct);
            if (version is null) { await Task.Delay(1000, ct); version = await InstalledVersionAsync(ct); }
            if (!Older(version, _bundle.Version)) return;
        }
        Directory.CreateDirectory(Dir);
        var tmp = Exe + "." + Environment.ProcessId + ".tmp";
        try
        {
            using (var src = _bundle.Open())
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                await src.CopyToAsync(dst, ct);
            string sum;
            using (var f = File.OpenRead(tmp)) sum = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
            if (sum != _bundle.Sha256) throw new LiveMapException("livemap.damaged");
            // Windows lets go of a stopped program's file a moment later.
            for (var i = 0; ; i++)
            {
                try { File.Move(tmp, Exe, overwrite: true); break; }
                catch (Exception ex) when (i < 20 && ex is IOException or UnauthorizedAccessException) { await Task.Delay(250, ct); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new LiveMapException("livemap.install", ex.Message); }
        finally { try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    private async Task<LiveMapStatus> StartCoreAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(DataDir);
        var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir };
        foreach (var a in new[] { "serve", "-data", DataDir, "-log", LogFile }) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi) ?? throw new LiveMapException("livemap.start", ""); }
        catch (System.ComponentModel.Win32Exception ex) { throw new LiveMapException("livemap.start", ex.Message); }
        using (p)
        {
            for (var clock = Stopwatch.StartNew(); clock.Elapsed < StartWait; await Task.Delay(100, ct))
            {
                if (p.HasExited)
                {
                    if (p.ExitCode == PortBusy) throw new LiveMapException("livemap.portBusy");
                    throw new LiveMapException("livemap.start", LogTail());
                }
                if (ReadInstance()?.Pid == p.Id && await FindAsync(ct) is { } s) return Checked(s);
            }
        }
        throw new LiveMapException("livemap.start", LogTail());
    }

    private async Task StopCoreAsync(CancellationToken ct)
    {
        if (await FindAsync(ct) is not null && _at is { } at)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            try { using var r = await _http.SendAsync(Request(at, HttpMethod.Post, "api/host/shutdown", new JsonObject()), limit.Token); }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }  // it may go before its answer
            await GoneAsync([at.Pid], TimeSpan.FromSeconds(10), ct);
        }
        _at = null;
        // What does not answer (0.5.1 and older have no such request) or did not go: only this very program, by its full path.
        var left = Processes();
        foreach (var pid in left)
        {
            try { using var p = Process.GetProcessById(pid); p.Kill(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        if (left.Count > 0) await GoneAsync(left, TimeSpan.FromSeconds(10), ct);
    }

    private static async Task GoneAsync(IReadOnlyList<int> pids, TimeSpan wait, CancellationToken ct)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < wait; await Task.Delay(100, ct))
        {
            var alive = false;
            foreach (var pid in pids)
            {
                try { using var p = Process.GetProcessById(pid); alive |= !p.HasExited; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            if (!alive) return;
        }
    }

    /// <summary>Processes of the installed program, by its full path.</summary>
    private List<int> Processes()
    {
        var found = new List<int>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
        {
            using (p)
            {
                try { if (string.Equals(p.MainModule?.FileName, Exe, StringComparison.OrdinalIgnoreCase)) found.Add(p.Id); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return found;
    }

    /// <summary>One command of the program: its exit code and the JSON line it prints.</summary>
    private async Task<(int Code, JsonObject Answer)> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new LiveMapException("livemap.start", "");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var (text, err) = (p.StandardOutput.ReadToEndAsync(limit.Token), p.StandardError.ReadToEndAsync(limit.Token));
            await p.WaitForExitAsync(limit.Token);
            var line = (await text).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
            await err;
            try { return (p.ExitCode, JsonNode.Parse(line) as JsonObject ?? []); }
            catch (JsonException) { return (p.ExitCode == 0 ? 1 : p.ExitCode, new JsonObject { ["detail"] = line }); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            p.Kill();
            throw new LiveMapException("livemap.start", args[0]);
        }
    }

    // ---------- requests ----------

    /// <summary>Sends a request to the running service as the owner. Throws livemap.off when there is none.</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string pathAndQuery, HttpContent? body = null, CancellationToken ct = default)
    {
        var at = _at;
        if (at is null) { await FindAsync(ct); at = _at; }
        if (at is null) throw new LiveMapException("livemap.off");
        try
        {
            var req = Request(at, method, pathAndQuery, null);
            if (body is not null) { req.Content = body; req.Headers.Add(PostHeader, "1"); }
            return await _http.SendAsync(req, ct);
        }
        catch (HttpRequestException)
        {
            _at = null;  // restarted or gone: the next request looks for it anew
            throw new LiveMapException("livemap.off");
        }
    }

    /// <summary>A JSON request: GET without a body, POST with one.</summary>
    public async Task<(int Status, JsonNode? Answer)> ApiAsync(string path, JsonNode? body = null, CancellationToken ct = default)
    {
        using var r = await SendAsync(body is null ? HttpMethod.Get : HttpMethod.Post, path, body is null ? null : Json(body), ct);
        var text = await r.Content.ReadAsStringAsync(ct);
        try { return ((int)r.StatusCode, JsonNode.Parse(text)); }
        catch (JsonException) { return ((int)r.StatusCode, null); }
    }

    private static HttpRequestMessage Request(LiveMapInstance at, HttpMethod method, string pathAndQuery, JsonNode? body)
    {
        var req = new HttpRequestMessage(method, $"http://127.0.0.1:{at.Port}/{pathAndQuery}");
        req.Headers.Add(TokenHeader, at.Token);
        if (body is not null) { req.Content = Json(body); req.Headers.Add(PostHeader, "1"); }
        return req;
    }

    private static ByteArrayContent Json(JsonNode body)
    {
        var c = new ByteArrayContent(Encoding.UTF8.GetBytes(body.ToJsonString()));
        c.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return c;
    }

    // ---------- files ----------

    private LiveMapInstance? ReadInstance() => ReadJson(Path.Combine(DataDir, "instance.json")) is { } i && Str(i, "app") == "livemap"
        && Str(i, "token") is { Length: > 0 } token && Int(i, "port") is > 0 and < 65536 and var port
        ? new LiveMapInstance(Str(i, "version"), Int(i, "api"), Int(i, "pid"), port, token) : null;

    private static JsonObject? ReadJson(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(f) as JsonObject;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private string LogTail()
    {
        try
        {
            using var f = new FileStream(LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(f, Encoding.UTF8);
            return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
    private static int Int(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
    private static bool Bool(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    /// <summary>Lets go of the connections; the service itself keeps running.</summary>
    public void Dispose() => _http.Dispose();
}

/// <summary>LiveMap's mods on a server: which of them its list lacks.</summary>
public static class LiveMapMods
{
    public const string WorkshopId = "3857724728";
    public static readonly string[] Ids = ["LiveMapAdmin", "LiveMapCheats", "LiveMapHealth", "LiveMapVehicles", "LiveMapMinimap"];
    /// <summary>The admin tablet: a module added to the Workshop item later. Until then a server with it in Mods= lets nobody in.</summary>
    public const string Tablet = "LiveMapTablet";

    /// <summary>The mods a server gets: the tablet only when Steam has already downloaded an item that holds it.</summary>
    public static List<string> Wanted(IEnumerable<ModInfo> installed) =>
        [.. Ids, .. installed.Any(m => m.Id == Tablet && m.Source == "workshop" && m.WorkshopId == WorkshopId) ? new[] { Tablet } : []];

    /// <summary>What the server's Mods= and WorkshopItems= lack; empty when LiveMap is on.</summary>
    public static List<string> Missing(ServerConfig cfg, IEnumerable<ModInfo> installed)
    {
        var mods = ServerMods.ParseList(cfg.Ini.Get("Mods"));
        var missing = Wanted(installed).Except(mods, StringComparer.Ordinal).ToList();
        if (!ServerMods.ParseList(cfg.Ini.Get("WorkshopItems"), false).Contains(WorkshopId) && missing.Count == 0) missing.Add(Ids[0]);
        return missing;
    }
}
