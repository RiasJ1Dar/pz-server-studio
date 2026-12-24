using System.Globalization;

namespace PzCfg.Core;

/// <summary>
/// Three choices of the game's settings screen fill in other numbers, and the zombie population follows just those numbers
/// (ServerSettingsScreen.lua: Page3:onComboBoxSelected, onTickBoxSelected). "Zombie respawn: none" alone changes nothing
/// (only Zombies is read elsewhere too, for a few other things),
/// so a change of such a choice brings its numbers with it, as in the game.
/// </summary>
public static class SandboxLinks
{
    /// <summary>Choice → number → the choice's value → the number's value.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> All =
        new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>>
        {
            ["Zombies"] = Numbers(("ZombieConfig.PopulationMultiplier", List("2.5", "1.6", "1.2", "0.65", "0.15", "0.0"))),
            ["ZombieRespawn"] = Numbers(
                ("ZombieConfig.RespawnHours", List("16.0", "72.0", "216.0", "0.0")),
                ("ZombieConfig.RespawnUnseenHours", List("6.0", "16.0", "48.0", "0.0")),
                ("ZombieConfig.RespawnMultiplier", List("0.5", "0.1", "0.05", "0.0"))),
            ["ZombieMigrate"] = Numbers(("ZombieConfig.RedistributeHours",
                new Dictionary<string, string> { ["true"] = "12.0", ["false"] = "0.0" })),
        };

    private static Dictionary<string, IReadOnlyDictionary<string, string>> Numbers(params (string Key, Dictionary<string, string> Values)[] links) =>
        links.ToDictionary(l => l.Key, l => (IReadOnlyDictionary<string, string>)l.Values);

    private static Dictionary<string, string> List(params string[] values) =>
        values.Select((v, i) => (v, i)).ToDictionary(x => (x.i + 1).ToString(CultureInfo.InvariantCulture), x => x.v);

    /// <summary>The numbers that follow from <paramref name="changes"/>; a number changed there itself keeps that value.</summary>
    public static List<OptionChange> Follow(Schema schema, IReadOnlyList<OptionChange> changes)
    {
        var res = new List<OptionChange>();
        foreach (var c in changes)
        {
            if (c.Kind != OptionKind.Sandbox || schema.Find(OptionKind.Sandbox, c.Key) is not { } def || !All.TryGetValue(def.Key, out var numbers)) continue;
            if (Values.Validate(def, c.Value, out var value) is not null || value is null) continue;
            foreach (var (key, values) in numbers)
                if (values.TryGetValue(value, out var number)
                    && !changes.Any(x => x.Kind == OptionKind.Sandbox && string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase)))
                    res.Add(new OptionChange(OptionKind.Sandbox, key, number));
        }
        return res;
    }
}
