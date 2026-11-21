using System.Text.Json;
using System.Text.Json.Serialization;

namespace RtxEnhancer.App.Logic;

/// <summary>Settings remembered between sessions.</summary>
public sealed record StoredSettings(
    [property: JsonPropertyName("batchFolder")] string? BatchFolder,
    [property: JsonPropertyName("openFolderWhenDone")] bool OpenFolderWhenDone,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("recentBatchFolders")] IReadOnlyList<string>? RecentBatchFolders = null);

/// <summary>JSON settings file. Missing or damaged data yields defaults; saves are atomic.</summary>
public sealed class JsonSettingsStore
{
    private const string BatchFolderProperty = "batchFolder";
    private const string OpenFolderWhenDoneProperty = "openFolderWhenDone";
    private const string LanguageProperty = "language";
    private const string RecentBatchFoldersProperty = "recentBatchFolders";

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly string _filePath;

    public JsonSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
    }

    public static StoredSettings Defaults { get; } = new(null, true);

    public StoredSettings Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return Defaults;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(_filePath));
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Defaults;
            }

            string? batchFolder = Defaults.BatchFolder;
            if (root.TryGetProperty(BatchFolderProperty, out JsonElement folder))
            {
                if (folder.ValueKind == JsonValueKind.String)
                {
                    batchFolder = folder.GetString();
                }
                else if (folder.ValueKind == JsonValueKind.Null)
                {
                    batchFolder = null;
                }
            }

            bool openFolderWhenDone = Defaults.OpenFolderWhenDone;
            if (root.TryGetProperty(OpenFolderWhenDoneProperty, out JsonElement open)
                && (open.ValueKind == JsonValueKind.True || open.ValueKind == JsonValueKind.False))
            {
                openFolderWhenDone = open.GetBoolean();
            }

            string? language = Defaults.Language;
            if (root.TryGetProperty(LanguageProperty, out JsonElement languageElement)
                && languageElement.ValueKind == JsonValueKind.String)
            {
                AppLanguage? parsed = LanguageDetector.Parse(languageElement.GetString());
                language = parsed is { } known ? LanguageDetector.Code(known) : null;
            }

            // Absent or not a list: null. Entries that are not text are skipped; the list is cut at the maximum.
            IReadOnlyList<string>? recent = null;
            if (root.TryGetProperty(RecentBatchFoldersProperty, out JsonElement recentElement)
                && recentElement.ValueKind == JsonValueKind.Array)
            {
                var folders = new List<string>();
                foreach (JsonElement entry in recentElement.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } text)
                    {
                        folders.Add(text);
                    }
                }
                recent = RecentFolders.Add(folders, null);
            }

            return new StoredSettings(batchFolder, openFolderWhenDone, language, recent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                                       or ArgumentException or NotSupportedException)
        {
            return Defaults;
        }
    }

    public void Save(StoredSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings, WriteOptions);
        string temp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
