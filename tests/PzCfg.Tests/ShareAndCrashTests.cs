using System.IO.Compression;
using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

public sealed class ShareAndCrashTests : IDisposable
{
    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pzcfg-share-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private string Write(string rel, string text)
    {
        var path = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private IReadOnlyList<ModInfo> Mods()
    {
        Write(@"mods\Town\42\mod.info", "name=My town\nid=Town\n");
        Write(@"mods\Town\42\media\maps\Town\map.info", "title=Town\n");
        Write(@"mods\Town\.git\config", "x");
        Write(@"mods\Town\Thumbs.db", "x");
        Write(@"Workshop\Pack\Contents\mods\Town\42\mod.info", "name=Another\nid=Other\n");
        Write(@"mods\Old\mod.info", "name=Old\nid=Old\n");
        Write(@"mods\FromShop\42\mod.info", "name=Shop\nid=Shop\n");
        Write(@"mods\FromShop\pzcfg-workshop.txt", "123 1");
        return ModLocator.FindAll(_dir, new Version(42, 23, 0)).Where(m => m.Root.StartsWith(_dir, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    [Fact]
    public async Task AFolderHeldForAMomentIsStillRenamed()
    {
        var file = Write(@"fresh\a.txt", "x");
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var free = Task.Run(async () => { await Task.Delay(400); hold.Dispose(); }, TestContext.Current.CancellationToken);
        Folders.Move(Path.Combine(_dir, "fresh"), Path.Combine(_dir, "done"));
        await free;
        Assert.True(File.Exists(Path.Combine(_dir, "done", "a.txt")));
        Assert.Throws<DirectoryNotFoundException>(() => Folders.Move(Path.Combine(_dir, "none"), Path.Combine(_dir, "x")));
    }

    [Fact]
    public void OnlyModsThatAreNotInTheWorkshopGoToFriends()
    {
        var mods = FriendMods.Of(Mods(), @"\Shop;\Town;Missing;Old;Other");
        Assert.Equal(["Town", "Other"], mods.Select(m => m.Id));
        var set = FriendMods.Scan(mods);
        // Two mods in folders of the same name do not overwrite each other.
        Assert.Equal(["Town", "Town (2)"], set.Mods.Select(m => m.Folder));
        Assert.Equal(2, set.Mods[0].Files);
    }

    [Fact]
    public void ArchiveHoldsTheModFoldersAndTheNote()
    {
        var set = FriendMods.Scan(FriendMods.Of(Mods(), "Town;Other"));
        var zip = Path.Combine(_dir, "out.zip");
        var seen = new List<int>();
        FriendMods.Pack(set, zip, "Привіт\nсервер", seen.Add);
        Assert.Equal(100, seen[^1]);
        Assert.False(File.Exists(zip + ".pzcfg-tmp"));
        using var a = ZipFile.OpenRead(zip);
        Assert.Equal([FriendMods.ReadmeName, "mods/Town/42/media/maps/Town/map.info", "mods/Town/42/mod.info", "mods/Town (2)/42/mod.info"], a.Entries.Select(e => e.FullName));
        using var r = new StreamReader(a.Entries[0].Open());
        Assert.Equal("Привіт\r\nсервер", r.ReadToEnd());
        Assert.Throws<InvalidOperationException>(() => FriendMods.Pack(new FriendModSet([], ""), zip, "x"));
        Assert.True(File.Exists(zip));
    }

    [Fact]
    public void ArchiveIsOutOfDateWhenAModChanged()
    {
        FriendModSet Scan() => FriendMods.Scan(FriendMods.Of(Mods2(), "Town"));
        Mods();
        IReadOnlyList<ModInfo> Mods2() => ModLocator.FindAll(_dir, new Version(42, 23, 0));
        var set = Scan();
        Assert.Equal("new", FriendMods.State(set, null));
        var pack = new FriendPack(set.Stamp, DateTime.Now, "x.zip");
        Assert.Equal("ready", FriendMods.State(Scan(), pack));
        Write(@"mods\Town\42\media\lua\a.lua", "print(1)");
        Assert.Equal("old", FriendMods.State(Scan(), pack));
        Assert.Equal("off", FriendMods.State(Scan(), new FriendPack(FriendPack.Off, DateTime.Now, null)));
        Assert.Equal("none", FriendMods.State(FriendMods.Scan([]), pack));
    }

    [Fact]
    public void CrashedServerStartsAgainAFewTimesAnHour()
    {
        var log = CrashRestart.LogPath(_dir, "srv");
        var t = new DateTime(2026, 12, 25, 12, 0, 0);
        Assert.Equal("stopped", CrashRestart.Ended(log, 0, t).What);
        Assert.False(File.Exists(log));  // a server that never crashed leaves nothing
        for (var i = 1; i <= CrashRestart.Max; i++)
        {
            Assert.Equal("restarted", CrashRestart.Ended(log, 1, t.AddMinutes(i)).What);
            Assert.Equal(i, CrashRestart.Recent(log, t.AddMinutes(i)));
        }
        Assert.Equal("gaveup", CrashRestart.Ended(log, -1073740791, t.AddMinutes(10)).What);
        Assert.Equal(-1073740791, CrashRestart.Last(log)!.Code);
        // Started by hand after that: it counts from the beginning.
        Assert.Equal("restarted", CrashRestart.Ended(log, 1, t.AddMinutes(20)).What);
        Assert.Equal("stopped", CrashRestart.Ended(log, 0, t.AddMinutes(21)).What);
    }

    [Fact]
    public void CrashesHoursApartDoNotAddUp()
    {
        var log = CrashRestart.LogPath(_dir, "srv");
        var t = new DateTime(2026, 12, 25, 0, 0, 0);
        for (var i = 0; i < 10; i++) Assert.Equal("restarted", CrashRestart.Ended(log, 1, t.AddMinutes(25 * i)).What);
        File.AppendAllText(log, "damaged line\n");
        Assert.Equal("restarted", CrashRestart.Last(log)!.What);
    }

    [Theory]
    [InlineData(0, true), InlineData(130, true), InlineData(-1073741510, true), InlineData(1, false), InlineData(-1073741819, false), InlineData(137, false)]
    public void TellsAStopFromACrash(int code, bool stopped) => Assert.Equal(stopped, CrashRestart.StoppedByHand(code));

    [Fact]
    public void ScriptAsksAboutACrashOnlyWhenItIsOn()
    {
        string Script(bool crash, RestartPlan? plan = null) => DedicatedServer.StartScript(@"C:\My App\a.exe", _dir, "srv",
            new LaunchOptions(@"E:\pzds", null, UpdateMods: false, UpdateServer: false, Restart: plan, AfterCrash: crash));
        Assert.DoesNotContain("--crashed", Script(false));
        Assert.DoesNotContain(":loop", Script(false));
        var s = Script(true);
        Assert.Contains("\r\n:loop\r\n", s);
        Assert.Matches(@"-servername srv\r\nset ""PZCFG_CODE=%errorlevel%""\r\n", s);
        Assert.Contains(@"""C:\My App\a.exe"" --crashed --code %PZCFG_CODE% --profile", s);
        Assert.Contains("if \"%errorlevel%\"==\"10\" (", s);
        Assert.Contains(@"  ""%SystemRoot%\System32\timeout.exe"" /t 15 /nobreak", s);
        Assert.EndsWith("pause\r\n", s);
        // Both: one label, and the schedule's own flag is looked at first.
        var both = Script(true, new RestartPlan(["06:00"], [5]));
        Assert.Equal(2, both.Split(":loop\r\n").Length);
        Assert.True(both.IndexOf("Scheduled restart", StringComparison.Ordinal) < both.IndexOf("--crashed", StringComparison.Ordinal));
    }

    [Fact]
    public void ReportHidesWhatIsPrivate()
    {
        var text = """
            open C:\Users\Olena\Zomboid\Server\x.ini and "C:\\Users\\Olena\\a" by Olena
            https://graph.example/?access_token=MLY|12345|abcdef&x=1 key: 'qwerty' pw=zxcvb RCONPassword=hunter22
            https://discord.com/api/webhooks/123/AbC-d from 93.184.216.34:16261, local 127.0.0.1, someone@example.org 76561198000000001
            Bearer abc.def said sesame; version 42.23.0
            [2001:db8::5]:27015 and fe80::1c2:3d4%12 at 20:21:40, local ::1, PzCfg::Core
            """;
        var r = Redact.All(text, ["Sesame", "", null, "x"], "Olena");
        foreach (var s in new[] { "Olena", "MLY", "abcdef", "qwerty", "zxcvb", "hunter22", "AbC-d", "93.184", "example.org", "7656119", "abc.def", "sesame", "2001", "fe80" })
            Assert.DoesNotContain(s, r);
        foreach (var s in new[] { "Zomboid\\Server\\x.ini", "127.0.0.1", "42.23.0", "x=1", "20:21:40", "::1", "PzCfg::Core" })
            Assert.Contains(s, r);
    }

    [Theory]
    [InlineData("42.23.0-RC4", "42.23.0"), InlineData("42.24.1", "42.24.1"), InlineData("41.78.16", "41.78.16"), InlineData("beta", null), InlineData(null, null)]
    public void ReadsTheVersionOfTheInstalledGame(string? text, string? version) => Assert.Equal(version, GameVersionReader.Parse(text)?.ToString());
}
