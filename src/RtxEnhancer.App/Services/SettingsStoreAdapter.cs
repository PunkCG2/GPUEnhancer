using System.IO;
using RtxEnhancer.App.Logic;

namespace RtxEnhancer.App.Services;

// ISettingsStore over the JSON file in %APPDATA%\RtxEnhancer\settings.json. Saving is a convenience:
// a write that fails is ignored, so that changing a setting never breaks the window.
public sealed class SettingsStoreAdapter : ISettingsStore
{
    private readonly JsonSettingsStore _store;

    public SettingsStoreAdapter()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RtxEnhancer",
            "settings.json"))
    {
    }

    public SettingsStoreAdapter(string filePath)
    {
        _store = new JsonSettingsStore(filePath);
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
