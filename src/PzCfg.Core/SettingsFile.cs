using System.Text.Json;

namespace PzCfg.Core;

/// <summary>
/// Reads and writes a small JSON settings file so that an update, a crash or a second copy of the app does not lose it:
/// a write goes to a temporary file that then takes the place of the old one, and a second copy (<c>.bak</c>) of the same
/// content is kept for a file that cannot be read.
/// </summary>
public static class SettingsFile
{
    public static string BackupOf(string path) => path + ".bak";

    /// <summary>The settings in the file, or in its second copy when the file is missing or damaged; null when neither can be read.</summary>
    public static T? Read<T>(string path) where T : class => ReadOne<T>(path) ?? ReadOne<T>(BackupOf(path));

    private static T? ReadOne<T>(string path) where T : class
    {
        for (var i = 0; ; i++)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
            }
            catch (JsonException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i == 10) return null; // another copy of the app was writing it for a whole second
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>False when the settings could not be written; the old file is then still whole.</summary>
    public static bool Write<T>(string path, T value) where T : class
    {
        var text = JsonSerializer.Serialize(value);
        return WriteOne(path, text) && WriteOne(BackupOf(path), text);
    }

    private static bool WriteOne(string path, string text)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var w = new StreamWriter(f))
                {
                    w.Write(text);
                    w.Flush();
                    f.Flush(flushToDisk: true);
                }
                File.Move(temp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i < 10) { Thread.Sleep(50); continue; }
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return false;
            }
        }
    }
}
