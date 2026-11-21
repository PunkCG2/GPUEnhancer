using System.Collections.Concurrent;

namespace RtxEnhancer.Engine;

public static class FfmpegLocator
{
    // Found paths, by executable, application folder and PATH value. A job asks for ffmpeg several times and each
    // search walks the whole PATH; a cached path is used again while its file still exists.
    private static readonly ConcurrentDictionary<(string Exe, string Root, string Path), string> Cache = new();

    /// Finds an executable (ffmpeg.exe or ffprobe.exe): first in PATH, then in "<baseDir>fmpeg\".
    /// baseDir defaults to the folder of the running application.
    public static string Find(string exeName, string? baseDir = null) =>
        Find(exeName, baseDir, Environment.GetEnvironmentVariable("PATH"));

    /// As Find, with the PATH value given by the caller.
    /// ffmpeg.exe and ffprobe.exe are only returned from a place FfmpegProvider.FindUsable accepts (both tools there,
    /// with NVENC and AAC). Other names are searched in PATH, then in the application's own folder.
    /// PATH entries that are not absolute folders are skipped: "." or a relative folder would run whatever file
    /// with that name sits in the current folder, which is often the folder of the media being opened.
    public static string Find(string exeName, string? baseDir, string? pathValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exeName);

        string root = baseDir ?? AppContext.BaseDirectory;
        var key = (exeName, root, pathValue ?? "");
        if (Cache.TryGetValue(key, out string? cached) && File.Exists(cached)) return cached;

        string found = IsFfmpegTool(exeName)
            ? FindUsableTool(exeName, root, pathValue)
            : SearchPath(exeName, root, pathValue);
        Cache[key] = found;
        return found;
    }

    /// Forgets every path and encoder check found so far. Called after a download, so the new copy is seen.
    public static void Reset()
    {
        Cache.Clear();
        FfmpegProvider.ClearCaches();
    }

    private static bool IsFfmpegTool(string exeName) =>
        exeName.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase)
        || exeName.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase);

    private static string FindUsableTool(string exeName, string root, string? pathValue)
    {
        FfmpegLocation? location = FfmpegProvider.FindUsable(root, pathValue, LocalAppData());
        if (location is null) throw NotFound(exeName, root);
        return exeName.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase)
            ? location.FfprobePath
            : location.FfmpegPath;
    }

    private static string SearchPath(string exeName, string root, string? pathValue)
    {
        if (!string.IsNullOrEmpty(pathValue))
        {
            foreach (string rawDir in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    if (!Path.IsPathFullyQualified(dir)) continue;
                    string candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // Invalid PATH entry: skip it.
                }
            }
        }

        // The application's own copy comes after PATH.
        string local = Path.Combine(root, "ffmpeg", exeName);
        if (File.Exists(local)) return local;

        throw NotFound(exeName, root);
    }

    private static EngineException NotFound(string exeName, string root) =>
        new(EngineText.Format("Err_FfmpegNotFound", exeName, Path.Combine(root, "ffmpeg")));

    private static string LocalAppData() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
}
