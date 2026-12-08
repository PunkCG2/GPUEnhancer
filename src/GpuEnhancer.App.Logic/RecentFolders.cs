namespace GpuEnhancer.App.Logic;

/// <summary>The batch folders used lately, most recent first.</summary>
public static class RecentFolders
{
    public const int Max = 8;

    /// <summary>
    /// The list with the folder at the front. A folder already in the list moves to the front instead of appearing
    /// twice (letter case and a trailing separator do not make a different folder). At most Max entries are kept.
    /// </summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string>? current, string? folder)
    {
        var result = new List<string>();
        string? added = Clean(folder);
        if (added is not null)
        {
            result.Add(added);
        }
        foreach (string entry in current ?? [])
        {
            string? clean = Clean(entry);
            if (clean is null || result.Exists(known => Same(known, clean)))
            {
                continue;
            }
            if (result.Count == Max)
            {
                break;
            }
            result.Add(clean);
        }
        return result;
    }

    private static string? Clean(string? folder)
    {
        string trimmed = (folder ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static bool Same(string a, string b) =>
        string.Equals(Key(a), Key(b), StringComparison.OrdinalIgnoreCase);

    // "D:\Lote\" and "D:\Lote" are one folder; a drive root ("D:\") keeps its separator.
    private static string Key(string folder)
    {
        string trimmed = folder.TrimEnd('\\', '/');
        return trimmed.EndsWith(':') || trimmed.Length == 0 ? folder : trimmed;
    }
}
