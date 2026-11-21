namespace RtxEnhancer.Engine.Tests;

/// Finds the prepared generative model in the repository. The model is never copied into the test output.
internal static class GenerativeModelFiles
{
    private static readonly Lazy<string> Prepared = new(FindPrepared);

    /// Folder with the two model files (see tools\make_onnx_fast.py). Throws when the repository has no model.
    public static string PreparedDirectory => Prepared.Value;

    private static string FindPrepared()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "RtxEnhancer.sln")))
                continue;

            string folder = Path.Combine(dir.FullName, "third_party", "realesrgan_model", "prepared");
            if (!Directory.Exists(folder))
                throw new InvalidOperationException($"No existe la carpeta del modelo: {folder}");
            return folder;
        }

        throw new InvalidOperationException($"No se encuentra RtxEnhancer.sln subiendo desde {AppContext.BaseDirectory}");
    }
}
