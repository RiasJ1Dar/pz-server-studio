using System.Text.Json.Nodes;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>A server saved to one file and opened again, in a throw-away profile.</summary>
public class ServerBundleTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pzcfg-bundle-" + Guid.NewGuid().ToString("N"));

    public ServerBundleTests() => Directory.CreateDirectory(Path.Combine(root, "Server"));

    public void Dispose() { try { Directory.Delete(root, true); } catch (IOException) { } }

    private string S(string f) => Path.Combine(root, "Server", f);

    private static readonly ModInfo Lift = new("Lift", "Bunker Lift", @"C:\x", [], "3456789012");

    private ServerConfig Sample()
    {
        File.WriteAllText(S("old.ini"),
            "# my note: hunter22\nMaxPlayers=12\n\nPassword=hunter22\nRCONPassword=topsecret\nDiscordToken=\nWebhookAddress=https://hooks.example/abc\n" +
            "server_browser_announced_ip=203.0.113.7\nResetID=5\nServerPlayerID=77\nSeed=abcDEF\nServerWelcomeMessage=Привіт! Пароль Hunter22\n" +
            "Mods=\\Lift;\\Homemade\nWorkshopItems=3456789012\nMap=Muldraugh, KY\n");
        File.WriteAllText(S("old_SandboxVars.lua"),
            "SandboxVars = {\n    VERSION = 6,\n    -- comment\n    Zombies = 3,\n    ZombieLore = {\n        Speed = 2,\n        Ratio = 1.0,\n        Cold = -5,\n    },\n" +
            "    Lift = {\n        Say = \"a \\\"b\\\" \\\\ ї\",\n        On = true,\n    },\n}\n");
        File.WriteAllText(S("old_spawnregions.lua"),
            "function SpawnRegions()\n return {\n { name = \"Muldraugh, KY\", file = \"media/maps/Muldraugh, KY/spawnpoints.lua\" },\n" +
            " { name = \"Mine\", serverfile = \"old_spawnpoints.lua\" },\n { name = \"Gone\", serverfile = \"nofile.lua\" },\n }\nend\n");
        File.WriteAllText(S("old_spawnpoints.lua"),
            "function SpawnPoints()\n return { unemployed = { { posX = 10600, posY = 9500, posZ = -1 } } }\nend\n");
        return ServerConfig.Open(root, "old");
    }

    private BundleSaved Save() => ServerBundle.Save(Sample(), null, [Lift], "42.23", "test");

    [Fact]
    public void NothingSecretGoesIntoTheFile()
    {
        var r = Save();
        Assert.Equal(["Password", "RCONPassword", "WebhookAddress"], r.LeftOut);
        Assert.Equal(["ServerWelcomeMessage"], r.Mentions);
        Assert.Equal(["Gone"], r.SkippedRegions);
        foreach (var s in new[] { "topsecret", "hooks.example", "203.0.113.7", "my note", root }) Assert.DoesNotContain(s, r.Text);
        Assert.Contains("Привіт", r.Text);
    }

    [Fact]
    public void AServerComesBackTheSame()
    {
        var b = ServerBundle.Parse(Save().Text);
        Assert.Equal([new BundleMod("Lift", "Bunker Lift", "3456789012"), new BundleMod("Homemade", null, null)], b.Mods);
        Assert.Equal(1, b.PointCount);
        ServerManage.Create(root, "new", b);

        var a = ServerConfig.Open(root, "old");
        var c = ServerConfig.Open(root, "new");
        Assert.Null(c.SandboxError);
        foreach (var k in new[] { "MaxPlayers", "Seed", "Mods", "WorkshopItems", "Map", "ServerWelcomeMessage" }) Assert.Equal(a.Ini.Get(k), c.Ini.Get(k));
        foreach (var k in ServerBundle.Secret) Assert.Equal("", c.Ini.Get(k));
        Assert.NotEqual("77", c.Ini.Get("ServerPlayerID"));
        Assert.Equal(a.Sandbox!.Entries.Select(e => (e.Path, a.Sandbox.Get(e.Path))), c.Sandbox!.Entries.Select(e => (e.Path, c.Sandbox.Get(e.Path))));

        var s = Spawns.Load(c, null, []);
        Assert.Equal(["Muldraugh, KY", "Mine"], s.Regions.Select(r => r.Name));
        Assert.Equal("new_spawnpoints.lua", s.Regions[1].ServerFile);
        Assert.Equal(new SpawnPoint(10600, 9500, -1), s.Regions[1].Professions.Single().Points.Single());
        Assert.Equal("server.exists", Assert.Throws<InvalidOperationException>(() => ServerManage.Create(root, "new", b)).Message);
    }

    private static string With(string text, Action<JsonObject> edit)
    {
        var o = JsonNode.Parse(text)!.AsObject();
        edit(o);
        return o.ToJsonString();
    }

    [Fact]
    public void AForeignFileCannotBringCodeOrPaths()
    {
        var text = Save().Text;
        void Bad(string code, Action<JsonObject> edit) =>
            Assert.Equal(code, Assert.Throws<InvalidOperationException>(() => ServerBundle.Parse(With(text, edit))).Message);

        Assert.Equal("bundle.bad", Assert.Throws<InvalidOperationException>(() => ServerBundle.Parse("not json")).Message);
        Assert.Equal("bundle.bad", Assert.Throws<InvalidOperationException>(() => ServerBundle.Parse("[1]")).Message);
        Bad("bundle.bad", o => o["format"] = "x");
        Bad("bundle.newer", o => o["version"] = 99);
        Bad("bundle.bad", o => o["ini"]!["PublicName"] = "a\nPassword=x");
        Bad("bundle.bad", o => o["ini"]!["a=b"] = "1");
        Bad("bundle.bad", o => o["sandbox"]!["Zombies"] = new JsonArray(1));
        Bad("bundle.bad", o => o["regions"]![0]!["file"] = "media/../../../secret.lua");
        Bad("bundle.bad", o => o["regions"]![0]!["file"] = "C:/x.lua");
        Bad("bundle.bad", o => o["regions"]![1]!["points"]!["unemployed"]![0] = "1,2");
        Bad("bundle.bad", o => o.Remove("ini"));

        // Lua in names and texts stays text.
        const string evil = "\"] = 1 } os.execute(\"calc\") --[[";
        var b = ServerBundle.Parse(With(text, o => { o["sandbox"]![evil] = evil; o["ini"]!["Password"] = "theirs"; }));
        var lua = LuaDocument.Parse(b.SandboxText());
        Assert.Contains(lua.Entries, e => e.Text == evil);
        Assert.Contains("\r\nPassword=\r\n", b.IniText());
    }

    [Fact]
    public void ADefaultServerSurvivesTheTrip()
    {
        var schema = Schema.LoadBundled();
        ServerManage.Create(root, "fresh", schema, null);
        var a = ServerConfig.Open(root, "fresh");
        ServerManage.Create(root, "again", ServerBundle.Parse(ServerBundle.Save(a, null, [], null, null).Text));
        var c = ServerConfig.Open(root, "again");
        foreach (var o in schema.All.Where(o => !ServerBundle.Own.Contains(o.Key))) Assert.Equal(a.GetFileValue(o), c.GetFileValue(o));
    }
}
