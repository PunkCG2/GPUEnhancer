namespace RtxEnhancer.Engine;

public static class FfmpegLocator
{
    /// Finds an executable (ffmpeg.exe or ffprobe.exe): first in "<baseDir>\ffmpeg\", then in PATH.
    /// baseDir defaults to the folder of the running application.
    public static string Find(string exeName, string? baseDir = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exeName);

        string root = baseDir ?? AppContext.BaseDirectory;
        string local = Path.Combine(root, "ffmpeg", exeName);
        if (File.Exists(local)) return local;

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string rawDir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string dir = rawDir.Trim().Trim('"');
                if (dir.Length == 0) continue;
                try
                {
                    string candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException)
                {
                    // Invalid PATH entry: skip it.
                }
            }
        }

        throw new EngineException(
            $"No se encontró {exeName}. Colóquelo en la carpeta 'ffmpeg' junto a la aplicación " +
            $"({Path.Combine(root, "ffmpeg")}) o instale ffmpeg y añádalo al PATH.");
    }
}
