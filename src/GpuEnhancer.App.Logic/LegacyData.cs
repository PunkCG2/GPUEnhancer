using System.IO;

namespace GpuEnhancer.App.Logic;

// GPU Enhancer was called RTX Enhancer up to version 1.0.1, with its data in "RtxEnhancer" folders.
public static class LegacyData
{
    public const string OldFolderName = "RtxEnhancer";

    // Copies <root>\RtxEnhancer\settings.json to the new settings path when the new file does not exist yet.
    // Returns true when it copied. Any IO or access error is ignored (returns false): settings are a convenience.
    public static bool CopySettings(string oldSettingsPath, string newSettingsPath)
    {
        ArgumentNullException.ThrowIfNull(oldSettingsPath);
        ArgumentNullException.ThrowIfNull(newSettingsPath);
        try
        {
            if (!File.Exists(oldSettingsPath) || File.Exists(newSettingsPath)) return false;

            string? folder = Path.GetDirectoryName(newSettingsPath);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            File.Copy(oldSettingsPath, newSettingsPath, overwrite: false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
