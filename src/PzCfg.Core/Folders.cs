namespace PzCfg.Core;

/// <summary>Renaming a folder that was written a moment ago.</summary>
public static class Folders
{
    /// <summary>
    /// Directory.Move, tried again for about three seconds: an antivirus or the search index may hold a fresh file for a moment, and
    /// Windows refuses to rename its folder meanwhile. A folder that is really in use still ends with the error.
    /// </summary>
    public static void Move(string from, string to)
    {
        for (var wait = 50; ; wait *= 2)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && wait <= 1600 && Directory.Exists(from) && !Directory.Exists(to))
            {
                Thread.Sleep(wait);
            }
        }
    }
}
