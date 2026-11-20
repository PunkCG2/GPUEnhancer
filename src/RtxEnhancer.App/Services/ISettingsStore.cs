namespace RtxEnhancer.App.Services;

// Settings remembered between sessions. Load returns defaults when nothing is stored.
public sealed record AppSettings(string? BatchFolder, bool OpenFolderWhenDone);

public interface ISettingsStore
{
    AppSettings Load();
    void Save(AppSettings settings);
}
