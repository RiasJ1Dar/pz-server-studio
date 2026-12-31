using PzCfg.Core;
using Xunit;

namespace PzCfg.Tests;

/// <summary>What is saved while a server runs, and what the game does to it: it writes the whole file from its memory.</summary>
public sealed class RunningEditsTests : IDisposable
{
    private const string Ini = "PVP=true\r\nPublicName=Old\r\nMaxPlayers=4\r\nWorkshopItems=\r\nMods=\r\n";
    private const string Lua = "SandboxVars = {\r\n    VERSION = 6,\r\n    DayLength = 3,\r\n    ZombieConfig = {\r\n        PopulationMultiplier = 1.0,\r\n    },\r\n}\r\n";
    private const int Server = 100;

    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pzcfg-edits-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly ServerConfig _cfg;

    public RunningEditsTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Server"));
        Files(Ini, Lua);
        _cfg = ServerConfig.Open(_dir, "s");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private void Files(string ini, string lua)
    {
        File.WriteAllText(Path.Combine(_dir, "Server", "s.ini"), ini);
        File.WriteAllText(Path.Combine(_dir, "Server", "s_SandboxVars.lua"), lua);
    }

    /// <summary>A save of the app: the files change, then the edits are noted.</summary>
    private void Save(int pid, string ini, string? lua = null)
    {
        _cfg.Reload();
        var (before, luaBefore) = (_cfg.Ini, _cfg.Sandbox);
        Files(ini, lua ?? File.ReadAllText(_cfg.SandboxPath));
        _cfg.Reload();
        RunningEdits.Note(_cfg, before, luaBefore, pid);
    }

    private string Now(string key) { _cfg.Reload(); return _cfg.Ini.Get(key)!; }

    [Fact]
    public void WhatTheGameThrewOutComesBackAfterTheServerStops()
    {
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=New").Replace("WorkshopItems=", "WorkshopItems=123"),
            Lua.Replace("DayLength = 3", "DayLength = 5").Replace("1.0", "2.50"));
        Assert.Equal(4, RunningEdits.Waiting(_cfg, Server).Count);
        Files(Ini.Replace("PVP=true", "PVP=false"), Lua);   // an admin switched PVP off in the game
        Assert.Empty(RunningEdits.Settle(_cfg, Server));    // still running: not now
        Assert.Equal("Old", Now("PublicName"));

        var back = RunningEdits.Settle(_cfg, 0);
        Assert.Equal(["PublicName", "WorkshopItems", "DayLength", "ZombieConfig.PopulationMultiplier"], back.Select(e => e.Key));
        Assert.Equal(("New", "123", "false"), (Now("PublicName"), Now("WorkshopItems"), Now("PVP")));
        Assert.Equal(("5", "2.50"), (_cfg.Sandbox!.Get("DayLength"), _cfg.Sandbox.Get("ZombieConfig.PopulationMultiplier")));
        Assert.Empty(RunningEdits.Settle(_cfg, 0));         // once
    }

    [Fact]
    public void WhatStandsOrWasSetInTheGameIsLeftAlone()
    {
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=New").Replace("MaxPlayers=4", "MaxPlayers=8"));
        Files(Ini.Replace("PublicName=Old", "PublicName=FromTheGame").Replace("MaxPlayers=4", "MaxPlayers=8"), Lua);
        Assert.Empty(RunningEdits.Settle(_cfg, 0));
        Assert.Equal(("FromTheGame", "8"), (Now("PublicName"), Now("MaxPlayers")));
    }

    [Fact]
    public void ASecondSaveAndASaveBack()
    {
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=New"));
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=Newer"));
        Assert.Equal(("Old", "Newer"), RunningEdits.Waiting(_cfg, Server) is [var e] ? (e.From, e.To) : default);
        Save(Server, Ini);
        Assert.Empty(RunningEdits.Waiting(_cfg, Server));
        // Saved once more with the server off: that is what counts.
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=New"));
        Save(0, Ini);
        Assert.Empty(RunningEdits.Settle(_cfg, 0));
        Assert.Equal("Old", Now("PublicName"));
    }

    [Fact]
    public void ANewServerProcessHasWhatStandsInTheFile()
    {
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=New").Replace("MaxPlayers=4", "MaxPlayers=8"));
        Files(Ini.Replace("PublicName=Old", "PublicName=New"), Lua);
        // Started again past the app: the name it has read, the number it has not.
        Assert.Equal("MaxPlayers", Assert.Single(RunningEdits.Waiting(_cfg, Server + 1)).Key);
        // The name was then set back in the game on purpose.
        Files(Ini, Lua);
        Assert.Equal("MaxPlayers", Assert.Single(RunningEdits.Settle(_cfg, 0)).Key);
        Assert.Equal("Old", Now("PublicName"));
    }

    [Fact]
    public void TheServerAnswersToTheRconPasswordItStartedWith()
    {
        static string With(string pwd, int port = 27015) => Ini + "RCONPort=" + port + "\r\nRCONPassword=" + pwd + "\r\n";
        (int, string) Current(int pid = Server) { _cfg.Reload(); return RconApi.Current(_cfg, key => RunningEdits.InUse(_cfg, key, pid)); }
        Files(With("a"), Lua);
        Assert.Equal((27015, "a"), Current());
        Save(Server, With("b", 27016));
        Assert.Equal((27015, "a"), Current());
        Assert.Equal((27016, "b"), Current(0));             // stopped: the next start takes the file's
        Assert.Equal((27016, "b"), Current(Server + 1));    // started again: it has
        // Read again by the server, changed once more and back: it still listens as it started.
        RunningEdits.Reloaded(_cfg);
        Save(Server, With("c", 27016));
        Assert.Equal((27015, "a"), Current());
        Save(Server, With("b", 27016));
        Assert.Equal((27015, "a"), Current());
        Save(Server, With("a"));
        RunningEdits.Reloaded(_cfg);
        Assert.Equal((27015, "a"), Current());
        Assert.Empty(RunningEdits.Waiting(_cfg, Server));
        // Turned on while the server runs: nobody listens yet.
        Save(Server, With(""));
        RunningEdits.Settle(_cfg, 0);
        Save(Server + 1, With("d"));
        Assert.Equal((27015, ""), Current(Server + 1));
    }

    [Fact]
    public void ReloadGivesTheServerWhatWasSaved()
    {
        Save(Server, Ini.Replace("PublicName=Old", "PublicName=New").Replace("WorkshopItems=", "WorkshopItems=123"), Lua.Replace("DayLength = 3", "DayLength = 5"));
        Files(Ini, Lua);
        RunningEdits.BeforeReload(_cfg);
        Assert.Equal(("New", "123"), (Now("PublicName"), Now("WorkshopItems")));
        Assert.Equal("3", _cfg.Sandbox!.Get("DayLength"));  // the command does not read the sandbox
        RunningEdits.Reloaded(_cfg);
        var left = RunningEdits.Waiting(_cfg, Server);
        Assert.Equal(["WorkshopItems", "DayLength"], left.Select(e => e.Key));
        Assert.False(RunningEdits.CanReload(left));
        // The server knows the new list now, so an old one in the file was set by somebody.
        Files(Ini, Lua);
        Assert.Equal("DayLength", Assert.Single(RunningEdits.Settle(_cfg, 0)).Key);
        Assert.Equal("", Now("WorkshopItems"));
    }
}
