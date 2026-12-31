using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// A saved copy of a server's world (Saves\Multiplayer\&lt;name&gt;).
/// Source: "copy" (made with this app), "reset" (put aside by "New world"), "restore" (put aside before a restore),
/// or the game's own zip backups "startup", "period", "version" (&lt;profile&gt;\backups\&lt;type&gt;\backup_N.zip, ZipBackup).
/// </summary>
public sealed record WorldBackup(string Id, string Source, DateTime Time, long Size, int Files, string Path);

/// <summary>
/// The world's backups: this app's copies in &lt;profile&gt;\pzcfg-backups\_worlds and the game's zip backups.
/// A restore takes only the world: the game's zips also hold db\, Server\ and mods\ of every server, which stay as they are.
/// The world in place is never lost: it is put aside first. Errors are InvalidOperationException with a code:
/// world.running, world.none, backup.missing, backup.bad.
/// </summary>
public static class WorldBackups
{
    public static readonly string[] GameTypes = ["startup", "period", "version"];
    private const string AppPrefix = "app:";
    private const string GamePrefix = "game:";

    public static string WorldDir(string profile, string name) => Path.Combine(profile, "Saves", "Multiplayer", name);
    public static string AppDir(string profile) => Path.Combine(profile, "pzcfg-backups", "_worlds");

    private static readonly Regex Stamp = new(@"^(\d{8}-\d{6})(?:-(copy|restore))?(?:-\d+)?$", RegexOptions.CultureInvariant);

    public static List<WorldBackup> List(string profile, string name)
    {
        var list = new List<WorldBackup>();
        var app = AppDir(profile);
        if (Directory.Exists(app))
        {
            foreach (var d in Directory.EnumerateDirectories(app, name + "-*"))
            {
                var m = Stamp.Match(Path.GetFileName(d)[(name.Length + 1)..]);
                if (!m.Success || File.Exists(Path.Combine(d, Unfinished))) continue;
                var time = DateTime.ParseExact(m.Groups[1].Value, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var files = Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
                list.Add(new WorldBackup(AppPrefix + Path.GetFileName(d), m.Groups[2].Success ? m.Groups[2].Value : "reset", time,
                    files.Sum(f => f.Length), files.Count, d));
            }
        }
        foreach (var type in GameTypes)
        {
            var dir = Path.Combine(profile, "backups", type);
            if (!Directory.Exists(dir)) continue;
            foreach (var z in Directory.EnumerateFiles(dir, "backup_*.zip"))
            {
                int files;
                DateTime? made;
                try
                {
                    using var zip = ZipFile.OpenRead(z);
                    files = zip.Entries.Count(e => InWorld(e, name) is { Length: > 0 });
                    made = MadeAt(zip.Comment);
                }
                catch (InvalidDataException) { continue; }
                catch (IOException) { continue; }
                if (files == 0) continue;
                var fi = new FileInfo(z);
                list.Add(new WorldBackup(GamePrefix + type + "/" + fi.Name, type, made ?? fi.LastWriteTime, fi.Length, files, z));
            }
        }
        return list.OrderByDescending(b => b.Time).ToList();
    }

    // The game's zip comment (ZipBackup.getBackupReadme): "Backup time: 2026-12-17 at 10:11:30 GMT+02:00".
    private static readonly Regex Made = new(@"Backup time: (\d{4}-\d{2}-\d{2}) at (\d{2}:\d{2}:\d{2}) GMT([+-]\d{2}):?(\d{2})", RegexOptions.CultureInvariant);

    /// <summary>When the game made a zip backup, from its comment, in local time; null when the comment says nothing.</summary>
    public static DateTime? MadeAt(string? comment)
    {
        var m = comment is null ? null : Made.Match(comment);
        if (m is null || !m.Success) return null;
        var offset = new TimeSpan(int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) * Math.Sign(int.Parse(m.Groups[3].Value + "1", CultureInfo.InvariantCulture)), 0);
        return DateTimeOffset.TryParseExact(m.Groups[1].Value + " " + m.Groups[2].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? new DateTimeOffset(t.DateTime, offset).LocalDateTime : null;
    }

    /// <summary>The path of an entry under Saves\Multiplayer\&lt;name&gt;\ (the game writes "\" or "/"), or null.</summary>
    private static string? InWorld(ZipArchiveEntry e, string name)
    {
        var n = e.FullName.Replace('\\', '/');
        var prefix = "Saves/Multiplayer/" + name + "/";
        return n.StartsWith(prefix, StringComparison.Ordinal) && !n.EndsWith('/') ? n[prefix.Length..] : null;
    }

    public static WorldBackup Find(string profile, string name, string id) =>
        List(profile, name).FirstOrDefault(b => b.Id == id) ?? throw new InvalidOperationException("backup.missing");

    private static void CheckStopped(string profile, string name)
    {
        if (ServerProcess.Find(profile, name).Count > 0) throw new InvalidOperationException("world.running");
    }

    private static string AsideDir(string profile, string name, string? reason) =>
        Path.Combine(AppDir(profile), name + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + (reason is null ? "" : "-" + reason));

    /// <summary>Sends one of this app's world copies to the Recycle Bin (the game's own backups are the game's to rotate).</summary>
    public static string Delete(string profile, string name, string id)
    {
        if (!id.StartsWith(AppPrefix, StringComparison.Ordinal)) throw new InvalidOperationException("backup.notOurs");
        var b = Find(profile, name, id);
        BackupSpace.Recycle(b.Path);
        return b.Path;
    }

    /// <summary>A copy of the world as it is now (the server must be stopped: it writes the world while it runs).</summary>
    public static WorldBackup Copy(string profile, string name)
    {
        CheckStopped(profile, name);
        return Copy(profile, name, CopyDir);
    }

    /// <summary>
    /// A copy of the world while the server runs, as the game's own periodic backups are: the caller has the server save first. Files that
    /// go away meanwhile are left out; a database caught in the middle of a write is copied again until it is whole.
    /// </summary>
    public static WorldBackup CopyLive(string profile, string name) => Copy(profile, name, CopyLiveDir);

    /// <summary>Lies in a copy until it is whole: one cut short (the app was closed, the PC went off) is not shown and not restored.</summary>
    private const string Unfinished = ".pzcfg-unfinished";

    private static void RemoveUnfinished(string profile, string name)
    {
        if (!Directory.Exists(AppDir(profile))) return;
        foreach (var d in Directory.GetDirectories(AppDir(profile), name + "-*"))
        {
            var mark = Path.Combine(d, Unfinished);
            if (!File.Exists(mark) || !Stamp.IsMatch(Path.GetFileName(d)[(name.Length + 1)..])) continue;
            try
            {
                using (new FileStream(mark, FileMode.Open, FileAccess.Write, FileShare.None)) { }
                Directory.Delete(d, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }  // still being made, or held: next time
        }
    }

    private static WorldBackup Copy(string profile, string name, Action<string, string> copy)
    {
        var src = WorldDir(profile, name);
        if (!Directory.Exists(src) || !Directory.EnumerateFileSystemEntries(src).Any()) throw new InvalidOperationException("world.none");
        var dst = Unique(AsideDir(profile, name, "copy"));
        RemoveUnfinished(profile, name);
        Directory.CreateDirectory(dst);
        var mark = Path.Combine(dst, Unfinished);
        try
        {
            // Held open while the copy is made, so another program of ours does not take it for a leftover.
            using (new FileStream(mark, FileMode.CreateNew, FileAccess.Write, FileShare.None)) copy(src, dst);
            File.Delete(mark);
        }
        catch { Directory.Delete(dst, true); throw; }
        return List(profile, name).First(b => b.Path == dst);
    }

    /// <summary>Puts the world aside (the next start makes a new one); returns where it went. Players' accounts (db) stay.</summary>
    public static string Reset(string profile, string name, string? reason = null)
    {
        CheckStopped(profile, name);
        var src = WorldDir(profile, name);
        if (!Directory.Exists(src)) throw new InvalidOperationException("world.none");
        var dst = Unique(AsideDir(profile, name, reason));
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        Folders.Move(src, dst);
        return dst;
    }

    /// <summary>
    /// Puts a backup in place of the world. The world in place goes aside first (source "restore"); the backup itself stays.
    /// Returns where the old world went, or null when there was none.
    /// </summary>
    public static string? Restore(string profile, string name, string id)
    {
        CheckStopped(profile, name);
        var b = Find(profile, name, id);
        var world = WorldDir(profile, name);
        var tmp = world + ".pzcfg-restore";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        try
        {
            if (b.Source is "startup" or "period" or "version") Unzip(b.Path, name, tmp);
            else CopyDir(b.Path, tmp);
        }
        catch (InvalidDataException) { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); throw new InvalidOperationException("backup.bad"); }
        catch { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); throw; }
        var aside = Directory.Exists(world) && Directory.EnumerateFileSystemEntries(world).Any() ? Reset(profile, name, "restore") : null;
        if (Directory.Exists(world)) Directory.Delete(world, false);   // left only when it was empty
        Folders.Move(tmp, world);
        return aside;
    }

    private static void Unzip(string zipPath, string name, string dst)
    {
        var root = Path.GetFullPath(dst) + Path.DirectorySeparatorChar;
        using var zip = ZipFile.OpenRead(zipPath);
        Directory.CreateDirectory(dst);
        foreach (var e in zip.Entries)
        {
            if (InWorld(e, name) is not { Length: > 0 } rel) continue;
            var to = Path.GetFullPath(Path.Combine(dst, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(e.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            e.ExtractToFile(to, overwrite: false);
            File.SetLastWriteTime(to, e.LastWriteTime.LocalDateTime);
        }
    }

    private static string Unique(string dir)
    {
        var d = dir;
        for (var i = 2; Directory.Exists(d) || File.Exists(d); i++) d = dir + "-" + i;
        return d;
    }

    private static void CopyLiveDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        var (dbs, files) = (new List<string>(), new List<string>());
        foreach (var f in Directory.EnumerateFiles(src, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 }))
        {
            if (IsDbSide(f)) continue;  // goes along with its database
            if (f.EndsWith(".db", StringComparison.OrdinalIgnoreCase)) dbs.Add(f); else files.Add(f);
        }
        Several(files, f => CopyShared(f, Path.Combine(dst, Path.GetRelativePath(src, f))));
        foreach (var f in dbs)
        {
            var to = Path.Combine(dst, Path.GetRelativePath(src, f));
            for (var i = 1; ; i++)
            {
                foreach (var end in DbSides) File.Delete(to + end);
                foreach (var end in DbSides.Prepend("")) CopyShared(f + end, to + end);
                if (!File.Exists(to) || ServerDb.Whole(to)) break;
                if (i == 5) throw new InvalidOperationException("world.dbBusy");
                Thread.Sleep(1000);
            }
        }
    }

    private static readonly string[] DbSides = ["-journal", "-wal", "-shm"];
    private static bool IsDbSide(string f) => DbSides.Any(e => f.EndsWith(".db" + e, StringComparison.OrdinalIgnoreCase));

    private static void CopyShared(string from, string to)
    {
        try
        {
            using var s = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using (var d = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) s.CopyTo(d);
            File.SetLastWriteTime(to, File.GetLastWriteTime(from));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var d in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        Several(Directory.GetFiles(src, "*", SearchOption.AllDirectories), f =>
        {
            var t = Path.Combine(dst, Path.GetRelativePath(src, f));
            File.Copy(f, t);
            File.SetLastWriteTime(t, File.GetLastWriteTime(f));
        });
    }

    // Several at a time: a world has thousands of small files, and an antivirus looks at each one.
    private static void Several(IEnumerable<string> files, Action<string> copy)
    {
        try { Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 8 }, copy); }
        catch (AggregateException ex) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerExceptions[0]); }
    }
}
