using System.IO;
using GpuEnhancer.App.Logic;

namespace GpuEnhancer.App.Services;

// ISettingsStore over the JSON file in %APPDATA%\GpuEnhancer\settings.json. Saving is a convenience:
// a write that fails is ignored, so that changing a setting never breaks the window.
public sealed class SettingsStoreAdapter : ISettingsStore
{
    private readonly JsonSettingsStore _store;

    public SettingsStoreAdapter()
        : this(DefaultFilePath())
    {
    }

    public SettingsStoreAdapter(string filePath)
    {
        _store = new JsonSettingsStore(filePath);
    }

    // Settings of 1.0.x (RtxEnhancer folder) are copied over once, so an upgrade keeps them.
    private static string DefaultFilePath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string filePath = Path.Combine(appData, "GpuEnhancer", "settings.json");
        LegacyData.CopySettings(Path.Combine(appData, LegacyData.OldFolderName, "settings.json"), filePath);
        return filePath;
    }

    public AppSettings Load()
    {
        StoredSettings stored = _store.Load();
        return new AppSettings(stored.BatchFolder, stored.OpenFolderWhenDone, stored.Language, stored.RecentBatchFolders);
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        try
        {
            _store.Save(new StoredSettings(settings.BatchFolder, settings.OpenFolderWhenDone, settings.Language,
                settings.RecentBatchFolders));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not stored this time: the values stay in memory for this session.
        }
    }
}
