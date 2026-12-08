namespace GpuEnhancer.App.Services;

// Decides where batch outputs go. Sub-folder names are fixed code constants, never UiText strings.
public interface IOutputPlanner
{
    string SubfolderFor(MediaKind kind);             // "Img" or "Video"

    // null when the folder can be used; otherwise the reason (Spanish).
    string? ValidateBatchFolder(string? folder);

    // Full path under <batchFolder>\<subfolder>\ that does not exist on disk, is not in reserved, and is not
    // any of the input paths. Appends " (2)", " (3)"... before the extension when needed.
    string Resolve(string batchFolder, MediaKind kind, string fileName,
        IReadOnlyCollection<string> reserved, IReadOnlyCollection<string> inputPaths);
}
