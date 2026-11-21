namespace RtxEnhancer.Engine;

// No ONNX Runtime type may appear in this class (not even in a field): a missing Microsoft.ML.OnnxRuntime.dll must give
// "not available", not a load exception. Only file existence is checked here; nothing is opened.
public static class GenerativeComponents
{
    // Failures of opening a model, by the full path of its folder. Kept for the life of the process.
    private static readonly object FailuresLock = new();
    private static readonly Dictionary<string, string> OpenFailures = new(StringComparer.OrdinalIgnoreCase);

    /// Model files, relative to the model folder.
    public static IReadOnlyList<string> ModelFiles { get; } =
        [GenerativeUpscaler.ModelFileName, GenerativeUpscaler.Model2xFileName, GenerativeUpscaler.ModelNv12FileName,
         GenerativeUpscaler.Model2xNv12FileName, GenerativeUpscaler.ModelNv12AnyFileName];

    /// Libraries, relative to the application folder.
    public static IReadOnlyList<string> LibraryFiles { get; } =
        ["onnxruntime.dll", "onnxruntime_providers_shared.dll", "DirectML.dll", "Microsoft.ML.OnnxRuntime.dll"];

    /// True when every file is in place and the model folder has no remembered open failure. reason is empty when
    /// available; otherwise it names the first missing file (its full path) or the remembered failure.
    public static bool Check(string modelDirectory, string libraryDirectory, out string reason)
    {
        foreach (string file in ModelFiles)
        {
            string path = Path.Combine(modelDirectory, file);
            if (!File.Exists(path))
            {
                reason = EngineText.Format("Err_GenerativeComponentMissing", Path.GetFullPath(path));
                return false;
            }
        }
        foreach (string file in LibraryFiles)
        {
            string path = Path.Combine(libraryDirectory, file);
            if (!File.Exists(path))
            {
                reason = EngineText.Format("Err_GenerativeComponentMissing", Path.GetFullPath(path));
                return false;
            }
        }

        lock (FailuresLock)
        {
            if (OpenFailures.TryGetValue(FailureKey(modelDirectory), out string? message))
            {
                reason = EngineText.Format("Err_GenerativeUnusable", message);
                return false;
            }
        }

        reason = "";
        return true;
    }

    /// Remembers that the model in this folder could not be opened: Check gives false with the message from then on.
    public static void ReportOpenFailure(string modelDirectory, string message)
    {
        lock (FailuresLock)
        {
            OpenFailures[FailureKey(modelDirectory)] = message;
        }
    }

    private static string FailureKey(string modelDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(modelDirectory));
}
