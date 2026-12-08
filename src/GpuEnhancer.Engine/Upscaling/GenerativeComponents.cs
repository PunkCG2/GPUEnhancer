namespace GpuEnhancer.Engine;

// No ONNX Runtime type may appear in this class (not even in a field): a missing Microsoft.ML.OnnxRuntime.dll must give
// "not available", not a load exception. Only file existence is checked here; nothing is opened.
public static class GenerativeComponents
{
    // Failures of opening a model, by the full path of its folder. Kept for the life of the process. Only failures
    // that repeat for the same file are stored (see IsPermanentOpenFailure).
    private static readonly object FailuresLock = new();
    private static readonly Dictionary<string, string> OpenFailures = new(StringComparer.OrdinalIgnoreCase);

    // ONNX Runtime error codes that come from the model file itself. Any other code (memory, device, runtime) may go
    // away, so the next attempt tries again.
    private static readonly string[] PermanentErrorCodes = ["InvalidProtobuf", "NoModel", "InvalidGraph"];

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

    /// True when an open failure with this ONNX Runtime message comes from the model file (it is not a valid model),
    /// so it repeats until the file changes. Messages without one of the known codes are not permanent.
    internal static bool IsPermanentOpenFailure(string message) =>
        PermanentErrorCodes.Any(code => message.Contains($"[ErrorCode:{code}]", StringComparison.Ordinal));

    private static string FailureKey(string modelDirectory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(modelDirectory));
}
