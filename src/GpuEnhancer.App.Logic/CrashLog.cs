using System.Globalization;
using System.Text;

namespace GpuEnhancer.App.Logic;

/// <summary>Writes one text file per unhandled exception, so a crash leaves something to read.</summary>
public static class CrashLog
{
    private const string Prefix = "crash-";
    private const string Extension = ".txt";
    private const int DefaultKeep = 20;

    /// <summary>%LOCALAPPDATA%\GpuEnhancer\logs.</summary>
    public static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GpuEnhancer", "logs");

    /// <summary>Writes the report into a new file in the folder. Returns its full path, or null when it could not be written.</summary>
    public static string? Write(string folder, Exception exception, string source, string? appVersion, DateTime nowLocal)
    {
        // Must never throw: a failing crash log must not hide the real error.
        try
        {
            Directory.CreateDirectory(folder);
            string name = Prefix + nowLocal.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + Extension;
            string path = Path.Combine(folder, name);

            var text = new StringBuilder();
            text.AppendLine("GPU Enhancer crash report");
            text.AppendLine("Time: " + nowLocal.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
            text.AppendLine("Version: " + (appVersion ?? "unknown"));
            text.AppendLine("Source: " + source);
            text.AppendLine("OS: " + Environment.OSVersion);
            text.AppendLine(".NET: " + Environment.Version);
            text.AppendLine("64-bit process: " + Environment.Is64BitProcess);
            text.AppendLine();
            text.AppendLine(WithoutProfilePath(exception.ToString()));

            // A new file each time: CreateNew never overwrites an earlier report.
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                writer.Write(text.ToString());
            }

            Prune(folder, DefaultKeep);
            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Messages and stack traces can name files under the user's profile folder, which holds the account name.
    // The report is meant to be sent to someone else: the profile folder is written as %USERPROFILE%.
    internal static string WithoutProfilePath(string text)
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length > 3 ? text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase) : text;
    }

    /// <summary>Deletes the oldest crash files so that at most keep remain. Never throws.</summary>
    public static void Prune(string folder, int keep)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return;
            }

            // The names start with the time, so the name order is the time order.
            string[] files = Directory.GetFiles(folder, Prefix + "*" + Extension)
                .OrderBy(Path.GetFileName, StringComparer.Ordinal)
                .ToArray();
            int surplus = files.Length - Math.Max(keep, 0);
            for (int i = 0; i < surplus; i++)
            {
                try
                {
                    File.Delete(files[i]);
                }
                catch (Exception)
                {
                    // Locked or read-only: leave it and try the next one.
                }
            }
        }
        catch (Exception)
        {
            // Pruning is a courtesy: a failure must not affect the caller.
        }
    }
}
