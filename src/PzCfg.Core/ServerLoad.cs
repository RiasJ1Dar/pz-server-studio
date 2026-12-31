using System.Globalization;

namespace PzCfg.Core;

/// <summary>A running server's memory by the game's own count, in megabytes (10^6 bytes): what its Java uses and what it may use at most.</summary>
public sealed record ServerLoad(int UsedMb, int MaxMb)
{
    public const string Command = "stats performance all";

    /// <summary>
    /// Reads the reply of <see cref="Command"/> (one "name: value" a line, in no order). The process itself says little: Java takes its
    /// whole share of memory at the start and does not give it back. Null when the counters are off (MultiplayerStatisticsPeriod=0)
    /// or not counted yet, or the game answered with the command's help.
    /// </summary>
    public static ServerLoad? Parse(string reply)
    {
        double? Of(string name) => reply.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(name + ": ", StringComparison.Ordinal)) is { } line
            && double.TryParse(line[(name.Length + 2)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && x is > 0 and < int.MaxValue ? x : null;
        return Of("memory-used") is { } used && Of("memory-max") is { } max ? new ServerLoad((int)used, (int)max) : null;
    }
}
