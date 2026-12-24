using PzCfg.Core;

namespace PzCfg.Tests;

public class SchemaTests
{
    private readonly Schema _s = Schema.LoadBundled();

    [Fact]
    public void BundledSchemaHasAllOptions()
    {
        Assert.Equal("42.23.0", _s.GameVersion);
        Assert.Equal(145, _s.Server.Count);
        Assert.Equal(269, _s.Sandbox.Count);
    }

    [Theory]
    [InlineData("MaxPlayers", "32", true, "32")]
    [InlineData("MaxPlayers", "0", false, null)]
    [InlineData("MaxPlayers", "abc", false, null)]
    [InlineData("PVP", "1", true, "true")]
    [InlineData("PVP", "FALSE", true, "false")]
    [InlineData("PVP", "yes", false, null)]
    [InlineData("VoiceMaxDistance", "100,5", true, "100.5")]
    [InlineData("VoiceMaxDistance", "100", true, "100.0")]
    [InlineData("PublicName", "My server", true, "My server")]
    public void ValidatesServerValues(string key, string input, bool ok, string? normalized)
    {
        var def = _s.Find(OptionKind.Server, key)!;
        var err = Values.Validate(def, input, out var norm);
        Assert.Equal(ok, err is null);
        if (ok) Assert.Equal(normalized, norm);
    }

    [Fact]
    public void EnumRangeComesFromCount()
    {
        var def = _s.Find(OptionKind.Sandbox, "ZombieLore.Speed")!;
        Assert.Null(Values.Validate(def, "4", out _));
        Assert.NotNull(Values.Validate(def, "5", out _));
        Assert.NotNull(Values.Validate(def, "0", out _));
    }

    [Fact]
    public void EveryServerOptionHasNamesInBothLanguages()
    {
        foreach (var lang in AppTexts.Languages)
        {
            var t = AppTexts.Load(lang);
            var missing = _s.Server.Where(o => t.Get("names", o.Key) is null).Select(o => o.Key).ToList();
            Assert.Empty(missing);
        }
    }
}

public class TextsTests
{
    [Fact]
    public void ValuesWithTheirOwnNamesKeepTheirKey()
    {
        var s = Schema.LoadBundled();
        Assert.Equal("Shutoff", s.Find(OptionKind.Sandbox, "WaterShut")!.ValueTr);
        Assert.Equal("AnimalSpeed", s.Find(OptionKind.Sandbox, "AnimalMilkIncModifier")!.ValueTr);
        Assert.Null(s.Find(OptionKind.Sandbox, "ElecShut")!.ValueTr);
    }

    [Fact]
    public void OwnTextFillsWhatTheGameLacks()
    {
        // No game here, so every text is this program's own.
        var cat = new Catalog(Schema.LoadBundled(), Translations.Empty, AppTexts.Load("uk"));
        var v = cat.Views(null).Single(o => o.Key == "GeneratorTileRange");
        Assert.Equal("Дальність генератора в клітинках", v.Name);
        Assert.Equal("app", v.DescriptionSource);
    }

    [Theory]
    [InlineData("СТАРТОВИЙ РІК", "Стартовий рік")]
    [InlineData("АКТИВНІСТЬ ДНЕМ\\ВНОЧІ", "Активність днем\\вночі")]
    [InlineData("Швидкість ерозії", "Швидкість ерозії")]
    [InlineData("PVP", "PVP")]
    [InlineData("МАПА PVP", "Мапа PVP")]
    public void NamesInCapitalsBecomeCalm(string name, string calm) => Assert.Equal(calm, Catalog.Calm(name));

    /// <summary>The number of zombies in the game follows these numbers, not the choice itself.</summary>
    [Fact]
    public void AChoiceBringsItsNumbers()
    {
        var s = Schema.LoadBundled();
        List<OptionChange> Follow(params (string Key, string Value)[] c) =>
            SandboxLinks.Follow(s, c.Select(x => new OptionChange(OptionKind.Sandbox, x.Key, x.Value)).ToList());
        Assert.Equal(["ZombieConfig.RespawnHours=0.0", "ZombieConfig.RespawnUnseenHours=0.0", "ZombieConfig.RespawnMultiplier=0.0"],
            Follow(("ZombieRespawn", "4")).Select(c => c.Key + "=" + c.Value));
        Assert.Equal("2.5", Follow(("zombies", "1")).Single().Value);
        Assert.Equal("0.0", Follow(("ZombieMigrate", "False")).Single().Value);
        // A number given together with the choice stays as given; a wrong value brings nothing.
        Assert.Empty(Follow(("Zombies", "1"), ("ZombieConfig.PopulationMultiplier", "3")));
        Assert.Empty(Follow(("Zombies", "9")));
        // Every choice covers all its values, and every number exists and accepts them.
        foreach (var (choice, numbers) in SandboxLinks.All)
        {
            var def = s.Find(OptionKind.Sandbox, choice)!;
            foreach (var (key, values) in numbers)
            {
                Assert.Equal(def.Type == OptionType.Enum ? def.Count : 2, values.Count);
                Assert.All(values.Values, v => Assert.Null(Values.Validate(s.Find(OptionKind.Sandbox, key)!, v, out _)));
            }
        }
    }

    /// <summary>The page's scripts share one scope: a second function with a name already taken silently replaces the first.</summary>
    [Fact]
    public void ThePageHasNoTwoFunctionsOfOneName()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "PzCfg.App", "ui"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var names = Directory.GetFiles(Path.Combine(dir, "src", "PzCfg.App", "ui"), "*.js")
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"^(?:async )?(?:function|const|let) +(\w+)",
                System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => m.Groups[1].Value)).ToList();
        Assert.Contains("redraw", names);
        Assert.Empty(names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void WrongWordsOfTheGameAreCorrectedOnlyWhileTheyAreWrong()
    {
        var game = GameLocator.FindGameDir();
        if (game is null) Assert.Skip("The game is not installed");
        var texts = AppTexts.Load("uk");
        var views = new Catalog(Schema.LoadBundled(), Translations.Load(game, [], "UA"), texts).Views(null);
        var fixes = texts.Root["gameFixes"]!.AsObject();
        // While the game still says it, the program says it right.
        var tr = Translations.Load(game, [], "UA");
        if (tr.GetExact("Sandbox_GeneratorSpawning_option4", "UA") == fixes["Sandbox_GeneratorSpawning_option4"]!["was"]!.GetValue<string>())
            Assert.Equal("Рідко", views.Single(o => o.Key == "GeneratorSpawning").EnumLabels![3]);
        Assert.DoesNotContain(views, o => o.Key == "LockedCar" && o.Name.Contains("зомбі", StringComparison.OrdinalIgnoreCase));
        // Another text (a mod's, or a corrected game) is left as it is.
        var dir = Directory.CreateTempSubdirectory("pzcfg-fix").FullName;
        try
        {
            var ua = Directory.CreateDirectory(Path.Combine(dir, "media", "lua", "shared", "Translate", "UA")).FullName;
            File.WriteAllText(Path.Combine(ua, "Sandbox.json"), "{\"Sandbox_LockedCar\": \"Замкнені машини\"}");
            var own = new Catalog(Schema.LoadBundled(), Translations.Load(dir, [], "UA"), texts).Views(null);
            Assert.Equal("Замкнені машини", own.Single(o => o.Key == "LockedCar").Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>With the real game: every option has a description, every value a name, and Ukrainian has no English left.</summary>
    [Theory]
    [InlineData("uk")]
    [InlineData("en")]
    public void EveryOptionIsReadableWithTheRealGame(string lang)
    {
        var game = GameLocator.FindGameDir();
        if (game is null) Assert.Skip("The game is not installed");
        var texts = AppTexts.Load(lang);
        var views = new Catalog(Schema.LoadBundled(), Translations.Load(game, [], texts.GameLang), texts).Views(null);
        Assert.Empty(views.Where(o => string.IsNullOrWhiteSpace(o.Description)).Select(o => o.Id));
        Assert.Empty(views.Where(o => o.Key is not ("StartYear" or "StartDay") && o.EnumLabels is { } l && l[0] == "1").Select(o => o.Id));
        if (lang != "uk") return;
        static bool English(string? s) => s is not null && s.Any(char.IsAsciiLetterLower) && !s.Any(c => c is >= '\u0400' and <= '\u04FF');
        Assert.Empty(views.Where(o => o.Key is not ("SteamVAC" or "UPnP") && English(o.Name)).Select(o => o.Name));
        // Line by line: a note without its Ukrainian text would come in English under a Ukrainian description.
        Assert.Empty(views.Where(o => o.Description!.Split('\n').Any(English)).Select(o => o.Id));
        Assert.Empty(views.Where(o => o.EnumLabels?.Any(English) == true).Select(o => o.Id));
    }

    [Fact]
    public void NotesAreInBothLanguages() =>
        Assert.Equal(AppTexts.Load("en").Root["notes"]!.AsObject().Select(n => n.Key).Order(), AppTexts.Load("uk").Root["notes"]!.AsObject().Select(n => n.Key).Order());

    [Fact]
    public void ErrorCodesAreTranslated()
    {
        var uk = AppTexts.Load("uk");
        Assert.Equal("Число має бути від 1 до 254", uk.Error(new ValueError("err.range", "1", "254")));
        var en = AppTexts.Load("en");
        Assert.Equal("Must be true or false", en.Error(new ValueError("err.boolean")));
    }
}
