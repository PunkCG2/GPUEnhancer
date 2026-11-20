using System.IO;
using System.Diagnostics;
using RtxEnhancer.App.Logic;

namespace RtxEnhancer.App.Services;

// IShell for the window: Explorer, the file system and the default batch folder.
public sealed class WindowsShell : IShell
{
    public string DefaultBatchFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "RTX Enhancer");

    public void OpenFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException("La carpeta ya no existe: " + folder);
        }
        using Process process = Process.Start(new ProcessStartInfo("explorer.exe")
        {
            ArgumentList = { folder },
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("No se pudo abrir el Explorador de Windows.");
    }

    public IReadOnlyList<string> ExpandPaths(IEnumerable<string> paths) => PathExpander.Expand(paths);
}
