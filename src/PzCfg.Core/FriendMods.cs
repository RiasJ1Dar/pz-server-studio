using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PzCfg.Core;

/// <summary>A server mod that is not from the Workshop: every player has to put its folder into their own Zomboid\mods.</summary>
public sealed record FriendMod(string Id, string Name, string Folder, string Root, int Files, long Bytes);

/// <summary>Those mods of one server and a stamp of their files: another stamp means the friends' copies are out of date.</summary>
public sealed record FriendModSet(IReadOnlyList<FriendMod> Mods, string Stamp)
{
    public long Bytes => Mods.Sum(m => m.Bytes);
}

/// <summary>The archive made last for a server (kept in the settings): of which files, when and where.</summary>
public sealed record FriendPack(string Stamp, DateTime At, string? Path)
{
    /// <summary>The stamp of "do not remind me".</summary>
    public const string Off = "off";
}

/// <summary>
/// The server gives players its Workshop mods by id (WorkshopItems=), but nothing hands them the others, e.g. a map made in the
/// world editor: without the folder the game refuses to join ("Мод не встановлений"). This packs those mods into a zip with a
/// note on where to put them.
/// </summary>
public static class FriendMods
{
    public const string ReadmeName = "ПРОЧИТАЙ - README.txt";

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase) { ".git", ".vs", ".idea", ".vscode" };
    private static readonly HashSet<string> SkipFiles = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini", ".DS_Store" };

    /// <summary>The mods of a Mods= list that players cannot get from the Workshop, in load order.</summary>
    public static IReadOnlyList<ModInfo> Of(IReadOnlyList<ModInfo> all, string? mods) => ServerMods.ParseList(mods)
        .Select(id => ServerMods.Find(all, id)).Where(m => m is { WorkshopId: null, OldLayout: false }).Select(m => m!).ToList();

    /// <summary>Counts the files and makes the stamp; reads only names, sizes and times.</summary>
    public static FriendModSet Scan(IReadOnlyList<ModInfo> mods)
    {
        var list = new List<FriendMod>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var m in mods)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(m.Root));
            var folder = name;
            for (var i = 2; !names.Add(folder); i++) folder = name + " (" + i.ToString(CultureInfo.InvariantCulture) + ")";
            var (count, bytes) = (0, 0L);
            foreach (var (rel, file) in FilesOf(m.Root))
            {
                count++;
                bytes += file.Length;
                hash.AppendData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{folder}/{rel}|{file.Length}|{file.LastWriteTimeUtc.Ticks}\n")));
            }
            list.Add(new FriendMod(m.Id, m.Name, folder, m.Root, count, bytes));
        }
        return new FriendModSet(list, list.Count == 0 ? "" : Convert.ToHexString(hash.GetHashAndReset())[..16]);
    }

    /// <summary>"none" (no such mods), "new" (no archive yet), "old" (the mods changed after it), "ready" or "off" (no reminders).</summary>
    public static string State(FriendModSet set, FriendPack? pack) =>
        set.Mods.Count == 0 ? "none" : pack is null ? "new" : pack.Stamp == FriendPack.Off ? "off" : pack.Stamp == set.Stamp ? "ready" : "old";

    /// <summary>
    /// Writes the zip: mods\&lt;folder&gt;\... and the note. The file appears only when it is complete.
    /// <paramref name="progress"/> gets whole percents.
    /// </summary>
    public static void Pack(FriendModSet set, string path, string readme, Action<int>? progress = null, CancellationToken ct = default)
    {
        if (set.Mods.Count == 0) throw new InvalidOperationException("friends.none");
        var tmp = path + ".pzcfg-tmp";
        try
        {
            using (var zip = new ZipArchive(new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None), ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                using (var w = new StreamWriter(zip.CreateEntry(ReadmeName).Open(), new UTF8Encoding(true)))
                    w.Write(readme.ReplaceLineEndings("\r\n"));
                var (done, total, shown) = (0L, Math.Max(1, set.Bytes), -1);
                foreach (var m in set.Mods)
                    foreach (var (rel, file) in FilesOf(m.Root))
                    {
                        ct.ThrowIfCancellationRequested();
                        zip.CreateEntryFromFile(file.FullName, "mods/" + m.Folder + "/" + rel, CompressionLevel.Optimal);
                        done += file.Length;
                        var percent = (int)Math.Min(100, done * 100 / total);
                        if (percent != shown) progress?.Invoke(shown = percent);
                    }
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    /// <summary>A mod's files with paths relative to it ('/'), sorted; without what version control and Windows leave there.</summary>
    private static IEnumerable<(string Rel, FileInfo File)> FilesOf(string root)
    {
        var res = new List<(string, FileInfo)>();
        void Walk(DirectoryInfo dir, string prefix)
        {
            foreach (var f in dir.EnumerateFiles())
                if (!SkipFiles.Contains(f.Name)) res.Add((prefix + f.Name, f));
            foreach (var d in dir.EnumerateDirectories())
                if (!SkipDirs.Contains(d.Name)) Walk(d, prefix + d.Name + "/");
        }
        Walk(new DirectoryInfo(root), "");
        res.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return res;
    }
}
