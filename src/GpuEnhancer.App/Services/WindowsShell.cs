using System.IO;
using System.Diagnostics;
using GpuEnhancer.App.Logic;

namespace GpuEnhancer.App.Services;

// IShell for the window: Explorer, the file system and the default batch folder.
public sealed class WindowsShell(Localizer localizer) : IShell
{
    private readonly Localizer _localizer = localizer;

    public string DefaultBatchFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "GPU Enhancer");

    public void OpenFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException(_localizer.Format("Err_FolderGone", folder));
        }
        using Process process = Process.Start(new ProcessStartInfo("explorer.exe")
        {
            ArgumentList = { folder },
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException(_localizer["Err_ExplorerFailed"]);
    }

    public IReadOnlyList<string> ExpandPaths(IEnumerable<string> paths) => PathExpander.Expand(paths);
}
