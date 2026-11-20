using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.Tests;

// Output planner with the naming rules of the real one, over an in-memory set of existing files.
public sealed class FakeOutputPlanner : IOutputPlanner
{
    private readonly HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase);

    public FakeOutputPlanner(string? folderReason = null)
    {
        FolderReason = folderReason;
    }

    // When set, every folder is refused with this reason.
    public string? FolderReason { get; }

    public List<string> ResolveCalls { get; } = new();

    public void AddExisting(string path) => _existing.Add(path);

    public string SubfolderFor(MediaKind kind) => kind == MediaKind.Image ? "Img" : "Video";

    public string? ValidateBatchFolder(string? folder)
    {
        if (FolderReason is not null)
        {
            return FolderReason;
        }
        return string.IsNullOrWhiteSpace(folder) ? "Indica una carpeta." : null;
    }

    public string Resolve(string batchFolder, MediaKind kind, string fileName,
        IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(['\\', '/']) >= 0)
        {
            throw new ArgumentException("Nombre de archivo no válido.", nameof(fileName));
        }
        string folder = Path.Combine(batchFolder, SubfolderFor(kind));
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        var taken = new HashSet<string>(reserved.Concat(inputPaths), StringComparer.OrdinalIgnoreCase);
        for (int number = 1; ; number++)
        {
            string name = number == 1 ? fileName : $"{stem} ({number}){extension}";
            string candidate = Path.Combine(folder, name);
            if (!_existing.Contains(candidate) && !taken.Contains(candidate))
            {
                ResolveCalls.Add(candidate);
                return candidate;
            }
        }
    }
}

// In-memory settings. Counts the saves.
public sealed class FakeSettingsStore(AppSettings? initial = null) : ISettingsStore
{
    private AppSettings _current = initial ?? new AppSettings(null, true);

    public int SaveCount { get; private set; }

    public AppSettings Current => _current;

    public AppSettings Load() => _current;

    public void Save(AppSettings settings)
    {
        _current = settings;
        SaveCount++;
    }
}

// Simulated shell: folders with their direct files, and the folders it was asked to open.
public sealed class FakeShell : IShell
{
    public Dictionary<string, string[]> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> OpenedFolders { get; } = new();

    public string DefaultBatchFolder { get; set; } = @"C:\Usuario\Videos\RTX Enhancer";

    public void OpenFolder(string folder) => OpenedFolders.Add(folder);

    public IReadOnlyList<string> ExpandPaths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (string path in paths)
        {
            if (Folders.TryGetValue(path, out var files))
            {
                result.AddRange(files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                result.Add(path);
            }
        }
        return result;
    }
}
