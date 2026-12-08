namespace GpuEnhancer.App.Services;

// Settings remembered between sessions. Load returns defaults when nothing is stored.
// Language: the code chosen in the window ("es", "en", "pt-BR"), or null when none was chosen.
public sealed record AppSettings(string? BatchFolder, bool OpenFolderWhenDone, string? Language = null,
    IReadOnlyList<string>? RecentBatchFolders = null);

public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}
