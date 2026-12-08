namespace GpuEnhancer.App.Services;

// Settings that are kept in memory only: the self-test never touches the user's settings file.
internal sealed class MemorySettingsStore : ISettingsStore
{
    private AppSettings _current = new(null, false);

    public AppSettings Load() => _current;

    public void Save(AppSettings settings) => _current = settings;
}

// A shell that never opens a folder: the self-test must not start Explorer.
internal sealed class SilentShell(GpuEnhancer.App.Logic.Localizer localizer) : IShell
{
    private readonly WindowsShell _files = new(localizer);

    public string DefaultBatchFolder => _files.DefaultBatchFolder;

    public void OpenFolder(string folder)
    {
    }

    public IReadOnlyList<string> ExpandPaths(IEnumerable<string> paths) => _files.ExpandPaths(paths);
}
