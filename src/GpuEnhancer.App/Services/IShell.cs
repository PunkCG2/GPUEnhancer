namespace GpuEnhancer.App.Services;

// Everything the view models need from Windows: the shell and the file system, behind an interface.
public interface IShell
{
    void OpenFolder(string folder);

    // Files as given, plus the files directly inside any folder given (not recursive), in a stable order.
    IReadOnlyList<string> ExpandPaths(IEnumerable<string> paths);

    string DefaultBatchFolder { get; }               // "<user Videos>\GPU Enhancer"
}
