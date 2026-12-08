using System.IO;
using GpuEnhancer.App.Logic;

namespace GpuEnhancer.App.Services;

// IOutputPlanner over the pure BatchOutputPlanner, with the real file system.
public sealed class OutputPlannerAdapter : IOutputPlanner
{
    private readonly BatchOutputPlanner _planner;

    // With a localizer the reasons of ValidateBatchFolder follow the selected language.
    public OutputPlannerAdapter(Localizer? localizer = null) =>
        _planner = new BatchOutputPlanner(File.Exists, Directory.Exists, CanWrite, localizer);

    public string SubfolderFor(MediaKind kind) => BatchOutputPlanner.SubfolderFor(ToOutputKind(kind));

    public string? ValidateBatchFolder(string? folder) => _planner.ValidateBatchFolder(folder);

    public string Resolve(string batchFolder, MediaKind kind, string fileName,
        IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths) =>
        _planner.Resolve(batchFolder, ToOutputKind(kind), fileName, reserved, inputPaths);

    private static OutputKind ToOutputKind(MediaKind kind) => kind switch
    {
        MediaKind.Image => OutputKind.Image,
        MediaKind.Video => OutputKind.Video,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    // Writes and removes a probe file: the only reliable check of write permission on Windows.
    private static bool CanWrite(string directory)
    {
        string probe = Path.Combine(directory, ".gpuenh-write-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (File.Create(probe))
            {
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            return false;
        }
        finally
        {
            try
            {
                File.Delete(probe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing was created, or it cannot be removed: nothing else to do.
            }
        }
    }
}
