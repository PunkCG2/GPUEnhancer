namespace RtxEnhancer.App.Logic;

/// <summary>Turns dropped or selected paths into a flat list of files.</summary>
public static class PathExpander
{
    /// <summary>
    /// Files as given; for each folder, its direct files (not recursive), sorted by name.
    /// Missing or unreadable paths are dropped. Duplicates are kept.
    /// </summary>
    public static IReadOnlyList<string> Expand(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var result = new List<string>();
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (File.Exists(path))
            {
                result.Add(path);
            }
            else if (Directory.Exists(path))
            {
                try
                {
                    result.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly)
                        .OrderBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Unreadable folder: dropped like a missing path.
                }
            }
        }

        return result;
    }
}
