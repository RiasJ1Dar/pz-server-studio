using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>A mod of a server file: what to look for on the other computer.</summary>
public sealed record BundleMod(string Id, string? Name, string? WorkshopId);

/// <summary>
/// What a save to a file left out: options with a value that stay on this computer (passwords, tokens, the address),
/// spawn regions whose own points file is missing or broken, and other options whose text contains one of the passwords.
/// </summary>
public sealed record BundleSaved(string Text, IReadOnlyList<string> LeftOut, IReadOnlyList<string> SkippedRegions, IReadOnlyList<string> Mentions);

/// <summary>
/// A server in one file (.pzserver, JSON): the settings, the mod list, the spawn regions and the server's own spawn points,
/// to move to another computer or give to a friend. No world, no players and nothing secret goes in.
/// The game runs SandboxVars.lua and the spawn files as Lua code, so a file from someone else is never copied: only plain
/// values are read from it, and the server's files are written anew from them.
/// Errors are InvalidOperationException with a code: bundle.bad, bundle.newer, bundle.big, bundle.sandBad, bundle.spawnBad.
/// </summary>
public sealed partial class ServerBundle
{
    public const string Extension = ".pzserver";
    public const string FormatName = "pz-server";
    public const int FormatVersion = 1;
    public const long MaxBytes = 20 * 1024 * 1024;

    /// <summary>Never written to the file, and ignored in one: whoever has them can get into the server or post as its bot.</summary>
    public static readonly IReadOnlyList<string> Secret = ["Password", "RCONPassword", "DiscordToken", "WebhookAddress"];

    /// <summary>Belongs to this computer or this very server: a new one gets its own.</summary>
    public static readonly IReadOnlyList<string> Own = ["server_browser_announced_ip", "ResetID", "ServerPlayerID"];

    public string Name { get; private init; } = "";
    public string? GameVersion { get; private init; }
    public IReadOnlyList<KeyValuePair<string, string>> Ini { get; private init; } = [];
    public JsonObject Sandbox { get; private init; } = [];
    public IReadOnlyList<SpawnRegion> Regions { get; private init; } = [];
    public IReadOnlyList<BundleMod> Mods { get; private init; } = [];

    public int SandboxCount => Count(Sandbox);
    public int PointCount => Regions.Where(r => r.Editable).Sum(r => r.Count);

    private static int Count(JsonObject o) => o.Sum(p => p.Value is JsonObject t ? Count(t) : 1);

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.\-]*$")]
    private static partial Regex IniKey();

    [GeneratedRegex(@"^-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?$")]
    private static partial Regex JsonNumber();

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---------- saving ----------

    public static BundleSaved Save(ServerConfig cfg, string? gameDir, IReadOnlyList<ModInfo> allMods, string? gameVersion, string? appVersion)
    {
        if (!cfg.IniExists) throw new InvalidOperationException("server.missing");
        if (cfg.SandboxError is not null) throw new InvalidOperationException("bundle.sandBad");
        var spawns = Spawns.Load(cfg, gameDir, []);
        if (spawns.Error is not null) throw new InvalidOperationException("bundle.spawnBad");

        var all = cfg.Ini.All();
        var ini = new JsonObject();
        var left = new List<string>();
        foreach (var (k, v) in all)
        {
            if (Own.Contains(k)) continue;
            if (Secret.Contains(k)) { if (v.Trim().Length > 0) left.Add(k); continue; }
            if (IniKey().IsMatch(k)) ini[k] = v;
        }
        // "The password is ..." in the welcome message would give it away.
        var secrets = Secret.Select(s => all.GetValueOrDefault(s)?.Trim() ?? "").Where(s => s.Length >= 3).ToList();
        var mentions = ini.Where(p => p.Value!.GetValue<string>() is var v && secrets.Any(s => v.Contains(s, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Key).ToList();

        var sandbox = new JsonObject();
        foreach (var e in cfg.Sandbox?.Entries ?? [])
        {
            JsonNode? value = e.ValueKind switch
            {
                LuaValueKind.Boolean => JsonValue.Create(e.Raw == "true"),
                LuaValueKind.String => JsonValue.Create(e.Text ?? ""),
                LuaValueKind.Number => Number(e.Raw),
                _ => null,
            };
            if (value is null) continue;
            var parts = e.Path.Split('.');
            var at = sandbox;
            foreach (var p in parts[..^1])
            {
                if (at[p] is not JsonObject t) at[p] = t = [];
                at = t;
            }
            at[parts[^1]] = value;
        }

        var regions = new JsonArray();
        var skipped = new List<string>();
        foreach (var r in spawns.Regions)
        {
            if (r.File is null && (r.Error is not null || r.Count == 0)) { skipped.Add(r.Name); continue; }
            var o = new JsonObject { ["name"] = r.Name };
            if (r.File is not null) o["file"] = r.File;
            else
            {
                if (r.ServerFile is not null) o["ownFile"] = true;
                var points = new JsonObject();
                foreach (var p in r.Professions)
                    points[p.Name] = new JsonArray(p.Points.Select(x => (JsonNode)string.Create(CultureInfo.InvariantCulture, $"{x.X},{x.Y},{x.Z}")).ToArray());
                o["points"] = points;
            }
            regions.Add((JsonNode)o);
        }

        var mods = new JsonArray();
        foreach (var id in ServerMods.ParseList(all.GetValueOrDefault("Mods"), true))
        {
            var m = ServerMods.Find(allMods, id);
            var o = new JsonObject { ["id"] = id };
            if (m is not null) o["name"] = m.Name;
            if (m?.WorkshopId is not null) o["workshop"] = m.WorkshopId;
            mods.Add((JsonNode)o);
        }

        var root = new JsonObject
        {
            ["format"] = FormatName,
            ["version"] = FormatVersion,
            ["name"] = cfg.Name,
            ["game"] = gameVersion,
            ["app"] = appVersion,
            ["mods"] = mods,
            ["regions"] = regions,
            ["ini"] = ini,
            ["sandbox"] = sandbox,
        };
        return new BundleSaved(root.ToJsonString(Pretty), left, skipped, mentions);
    }

    private static JsonNode? Number(string raw)
    {
        raw = raw.Replace(" ", "");
        if (JsonNumber().IsMatch(raw)) return JsonNode.Parse(raw);
        return LuaNumber.TryParse(raw, out var v) && double.IsFinite(v) ? JsonValue.Create(v) : null;
    }

    // ---------- opening ----------

    public static ServerBundle Load(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidOperationException("bundle.big");
        return Parse(File.ReadAllText(path));
    }

    public static ServerBundle Parse(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root || Str(root["format"]) != FormatName) throw new InvalidOperationException("bundle.bad");
            if (root["version"]!.GetValue<int>() > FormatVersion) throw new InvalidOperationException("bundle.newer");

            var ini = new List<KeyValuePair<string, string>>();
            foreach (var (k, v) in root["ini"]!.AsObject())
            {
                var s = v!.GetValue<string>();
                if (!IniKey().IsMatch(k) || s.Contains('\n') || s.Contains('\r')) throw new InvalidOperationException("bundle.bad");
                if (!Secret.Contains(k) && !Own.Contains(k)) ini.Add(new(k, s));
            }

            var regions = new List<SpawnRegion>();
            foreach (var n in root["regions"]?.AsArray() ?? [])
            {
                var o = n!.AsObject();
                var r = new SpawnRegion { Name = o["name"]!.GetValue<string>(), File = Str(o["file"]) };
                if (r.File is null)
                {
                    // The name of the points file is given when the server is made; here it only marks the kind.
                    if (o["ownFile"]?.GetValue<bool>() == true) r.ServerFile = "points" + regions.Count.ToString(CultureInfo.InvariantCulture) + ".lua";
                    else r.Inline = true;
                    foreach (var (prof, list) in o["points"]!.AsObject())
                        r.Professions.Add(new SpawnProfession { Name = prof, Points = list!.AsArray().Select(p => Point(p!.GetValue<string>())).ToList() });
                }
                // Only the game's and the mods' map files, never a path out of them.
                else if (!r.File.StartsWith("media/", StringComparison.OrdinalIgnoreCase) || r.File.Contains(':') || r.File.Contains('\\'))
                    throw new InvalidOperationException("bundle.bad");
                regions.Add(r);
            }
            // A region without points for "unemployed" is the owner's mistake, not a bad file; a wrong place or name is.
            if (Spawns.Validate(regions).Any(e => e.Code is not "spawn.unemployed" and not "spawn.profEmpty")) throw new InvalidOperationException("bundle.bad");

            var sandbox = root["sandbox"]?.AsObject().DeepClone().AsObject() ?? [];
            SandboxText(sandbox);

            return new ServerBundle
            {
                Name = Str(root["name"]) ?? "",
                GameVersion = Str(root["game"]),
                Ini = ini,
                Sandbox = sandbox,
                Regions = regions,
                Mods = (root["mods"]?.AsArray() ?? []).Select(m => new BundleMod(m!["id"]!.GetValue<string>(), Str(m["name"]),
                    Str(m["workshop"]) is { } w && DedicatedServer.IsWorkshopId(w) ? w : null)).ToList(),
            };
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NullReferenceException or ArgumentException or OverflowException
            || (ex is InvalidOperationException && !ex.Message.StartsWith("bundle.", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("bundle.bad", ex);
        }
    }

    private static string? Str(JsonNode? n) => n?.GetValue<string>();

    private static SpawnPoint Point(string s)
    {
        var p = s.Split(',');
        if (p.Length != 3) throw new FormatException(s);
        int N(int i) => int.Parse(p[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return new SpawnPoint(N(0), N(1), N(2));
    }

    // ---------- the new server's files ----------

    public string IniText()
    {
        var sb = new StringBuilder();
        foreach (var (k, v) in Ini) sb.Append(k).Append('=').Append(v).Append("\r\n\r\n");
        foreach (var k in Secret.Concat(Own)) sb.Append(k).Append('=').Append(ServerManage.Generated(k)).Append("\r\n\r\n");
        return sb.ToString();
    }

    public string SandboxText() => SandboxText(Sandbox);

    private static string SandboxText(JsonObject root)
    {
        var sb = new StringBuilder("SandboxVars = {\r\n");
        Table(sb, root, 1);
        var text = sb.Append("}\r\n").ToString();
        LuaDocument.Parse(text); // throws FormatException when it is anything but a table of plain values
        return text;
    }

    private static void Table(StringBuilder sb, JsonObject o, int depth)
    {
        foreach (var (k, v) in o)
        {
            sb.Append(' ', depth * 4).Append(LuaDocument.Key(k)).Append(" = ");
            if (v is JsonObject t)
            {
                sb.Append("{\r\n");
                Table(sb, t, depth + 1);
                sb.Append(' ', depth * 4).Append('}');
            }
            else
            {
                sb.Append(v!.GetValueKind() switch
                {
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number when JsonNumber().IsMatch(v.ToJsonString()) => v.ToJsonString(),
                    JsonValueKind.String => ServerManage.LuaString(v.GetValue<string>()),
                    _ => throw new FormatException(k),
                });
            }
            sb.Append(",\r\n");
        }
    }

    /// <summary>The regions with the points files named after the server: &lt;name&gt;_spawnpoints.lua, then &lt;name&gt;_spawnpoints2.lua and so on.</summary>
    public List<SpawnRegion> RegionsFor(string name)
    {
        var n = 0;
        return Regions.Select(r => new SpawnRegion
        {
            Name = r.Name,
            File = r.File,
            Inline = r.Inline,
            Professions = r.Professions,
            ServerFile = r.ServerFile is null ? null
                : name + "_spawnpoints" + (++n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture)) + ".lua",
        }).ToList();
    }
}
