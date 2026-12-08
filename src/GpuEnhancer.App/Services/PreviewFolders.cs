using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace GpuEnhancer.App.Services;

// Preview files live in "<temp>\GpuEnhancer\preview\<process id>": one folder per running program, so a second
// program started while the first is open does not delete the previews the first is showing.
public static class PreviewFolders
{
    public static string Parent => Path.Combine(Path.GetTempPath(), "GpuEnhancer", "preview");

    public static string ForCurrentProcess => ForProcess(Parent, Environment.ProcessId);

    public static string ForProcess(string parent, int processId) =>
        Path.Combine(parent, processId.ToString(CultureInfo.InvariantCulture));

    // Removes what earlier runs left in the parent folder: the folders of processes that no longer run, and loose
    // files (the layout before the per-process folders). The folder of a running process is not touched.
    // Best effort: a file still in use stays and the next start removes it.
    public static void RemoveStale(string parent, Func<int, bool> isRunning)
    {
        ArgumentNullException.ThrowIfNull(isRunning);
        try
        {
            if (!Directory.Exists(parent))
            {
                return;
            }
            foreach (string folder in Directory.EnumerateDirectories(parent))
            {
                bool owned = int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out int id);
                if (owned && isRunning(id))
                {
                    continue;
                }
                TryDelete(() => Directory.Delete(folder, recursive: true));
            }
            foreach (string file in Directory.EnumerateFiles(parent))
            {
                TryDelete(() => File.Delete(file));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The parent folder cannot be listed: nothing to clean.
        }
    }

    // Removes the parent folder when nothing is left in it (another running program keeps it).
    public static void RemoveParentIfEmpty(string parent) =>
        TryDelete(() =>
        {
            if (Directory.Exists(parent))
            {
                Directory.Delete(parent, recursive: false);
            }
        });

    // True when a process with this id runs and is this program (a process id is reused by Windows after a while).
    public static bool IsThisProgramRunning(int processId)
    {
        try
        {
            using Process other = Process.GetProcessById(processId);
            using Process self = Process.GetCurrentProcess();
            return string.Equals(other.ProcessName, self.ProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void TryDelete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
