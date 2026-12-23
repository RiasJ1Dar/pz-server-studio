using System.Text.Json;
using System.Text.Json.Serialization;
using PzCfg.Core;

namespace PzCfg.Tests;

public class SettingsFileTests
{
    private sealed class Small
    {
        public string? Lang { get; set; }
        [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    }

    private static string NewPath() => Path.Combine(Directory.CreateTempSubdirectory("pzcfg-set").FullName, "sub", "settings.json");

    [Fact]
    public void FieldsOfANewerVersionSurviveAnOlderOne()
    {
        var path = NewPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"Lang":"uk","FromTheFuture":{"a":[1,2]},"MapillaryKey":"abc"}""");
        var s = SettingsFile.Read<Small>(path)!;
        s.Lang = "en";
        Assert.True(SettingsFile.Write(path, s));
        var j = JsonDocument.Parse(File.ReadAllText(path)).RootElement;
        Assert.Equal("en", j.GetProperty("Lang").GetString());
        Assert.Equal("abc", j.GetProperty("MapillaryKey").GetString());
        Assert.Equal(2, j.GetProperty("FromTheFuture").GetProperty("a").GetArrayLength());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Lang\":\"u")]
    [InlineData(null)]
    public void ADamagedOrMissingFileIsReadFromItsSecondCopy(string? damaged)
    {
        var path = NewPath();
        Assert.Null(SettingsFile.Read<Small>(path));
        Assert.True(SettingsFile.Write(path, new Small { Lang = "uk" }));
        if (damaged is null) File.Delete(path); else File.WriteAllText(path, damaged);
        Assert.Equal("uk", SettingsFile.Read<Small>(path)!.Lang);
    }

    [Fact]
    public void BothCopiesHoldTheLastValuesAndNothingElseIsLeft()
    {
        var path = NewPath();
        SettingsFile.Write(path, new Small { Lang = "old" });
        SettingsFile.Write(path, new Small { Lang = "new" });
        Assert.Equal(File.ReadAllText(path), File.ReadAllText(SettingsFile.BackupOf(path)));
        Assert.DoesNotContain("old", File.ReadAllText(SettingsFile.BackupOf(path)));
        Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
    }

    [Fact]
    public async Task AFileAnotherProgramHoldsForAMomentIsStillRead()
    {
        var path = NewPath();
        SettingsFile.Write(path, new Small { Lang = "uk" });
        File.Delete(SettingsFile.BackupOf(path));
        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var read = Task.Run(() => SettingsFile.Read<Small>(path));
        await Task.Delay(150);
        held.Dispose();
        Assert.Equal("uk", (await read)!.Lang);
    }
}
