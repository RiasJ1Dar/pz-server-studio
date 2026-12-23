using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>What the Workshop says about an item; <c>Gone</c>: it gives none (removed, hidden or for friends only).</summary>
public sealed record WorkshopDetails(string Id, string? Title, DateTime? Updated, bool Gone);

/// <summary>
/// One of the server's Workshop items next to the Workshop. <c>Status</c>: "current"; "restart" - updated after the running
/// server was started, so the server still has the old version; "old" - the files on the disk are older; "missing" - not
/// downloaded; "gone" - the Workshop does not give it to others; "unknown" - no answer about it.
/// </summary>
public sealed record WorkshopItemNews(string Id, string? Title, DateTime? Updated, DateTime? Installed, string Status);

/// <summary>
/// Whether the server's Workshop mods are the newest. The game lets a player in only when the item's version (its update
/// time) is the one the server had when it was started (ConnectToServerState: "VersionMismatch"), and Steam updates the
/// players' copies by itself: a mod updated while the server runs keeps friends out until a restart.
/// Asks Steam's public list without a key; only the items' numbers are sent.
/// </summary>
public static partial class WorkshopNews
{
    public const string Api = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
    private const int Batch = 100;

    [GeneratedRegex("\"([^\"]*)\"|([{}])")]
    private static partial Regex Token();

    /// <summary>The list steamcmd and Steam keep next to the content folder.</summary>
    public static string ListPath(string contentDir) =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(contentDir.TrimEnd('\\', '/'))!)!, "appworkshop_" + DedicatedServer.GameAppId + ".acf");

    /// <summary>The versions (update times) on the disk: "WorkshopItemsInstalled" of appworkshop_108600.acf.</summary>
    public static Dictionary<string, DateTime> ReadInstalled(string contentDir)
    {
        var path = ListPath(contentDir);
        try
        {
            if (!File.Exists(path)) return [];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            return ParseInstalled(sr.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    public static Dictionary<string, DateTime> ParseInstalled(string acf)
    {
        var found = new Dictionary<string, DateTime>();
        var at = new List<string>();
        string? key = null;
        foreach (Match m in Token().Matches(acf))
        {
            if (m.Groups[2].Value == "{") { at.Add(key ?? ""); key = null; }
            else if (m.Groups[2].Value == "}") { if (at.Count > 0) at.RemoveAt(at.Count - 1); key = null; }
            else if (key is null) key = m.Groups[1].Value;
            else
            {
                if (key == "timeupdated" && at.Count == 3 && at[1] == "WorkshopItemsInstalled" && Time(m.Groups[1].Value) is { } t) found[at[2]] = t;
                key = null;
            }
        }
        return found;
    }

    private static DateTime? Time(string unix) =>
        long.TryParse(unix, NumberStyles.None, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 253402300800
            ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime : null;

    /// <summary>Asks Steam about the items; throws HttpRequestException, TaskCanceledException or JsonException when it does not answer.</summary>
    public static async Task<Dictionary<string, WorkshopDetails>> AskAsync(HttpClient http, IEnumerable<string> ids, CancellationToken ct = default)
    {
        var found = new Dictionary<string, WorkshopDetails>();
        foreach (var part in ids.Where(DedicatedServer.IsWorkshopId).Distinct().Chunk(Batch))
        {
            var form = new List<KeyValuePair<string, string>> { new("itemcount", part.Length.ToString(CultureInfo.InvariantCulture)) };
            for (var i = 0; i < part.Length; i++) form.Add(new($"publishedfileids[{i}]", part[i]));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var body = new FormUrlEncodedContent(form);
            using var r = await http.PostAsync(Api, body, timeout.Token);
            r.EnsureSuccessStatusCode();
            foreach (var d in Parse(await r.Content.ReadAsStringAsync(timeout.Token))) found[d.Id] = d;
        }
        return found;
    }

    public static List<WorkshopDetails> Parse(string json)
    {
        var list = new List<WorkshopDetails>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var resp) || !resp.TryGetProperty("publishedfiledetails", out var items)) return list;
        foreach (var x in items.EnumerateArray())
        {
            if (!x.TryGetProperty("publishedfileid", out var id) || id.GetString() is not { } key) continue;
            var ok = x.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Number && res.GetInt32() == 1;
            var title = ok && x.TryGetProperty("title", out var t) ? t.GetString() : null;
            var updated = ok && x.TryGetProperty("time_updated", out var u) ? Time(u.ToString()) : null;
            list.Add(new WorkshopDetails(key, title, updated, !ok));
        }
        return list;
    }

    /// <summary>Puts the three times together. <paramref name="started"/>: when the running server was started, null when it is not running.</summary>
    public static List<WorkshopItemNews> Compare(IEnumerable<string> ids, IReadOnlyDictionary<string, WorkshopDetails> workshop,
        IReadOnlyDictionary<string, DateTime> installed, DateTime? started) => ids.Distinct().Select(id =>
    {
        var d = workshop.GetValueOrDefault(id);
        DateTime? disk = installed.TryGetValue(id, out var t) ? t : null;
        var status = d is null ? "unknown"
            : d.Gone ? "gone"
            : d.Updated is null ? "unknown"
            : started is { } s && d.Updated > s.ToUniversalTime() ? "restart"
            : disk is null ? "missing"
            : disk < d.Updated ? "old"
            : "current";
        return new WorkshopItemNews(id, d?.Title, d?.Updated, disk, status);
    }).ToList();
}
