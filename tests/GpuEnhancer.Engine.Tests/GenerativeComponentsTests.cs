using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// Existence checks of the generative method's files, and the open failures remembered for a model folder. The folders
/// are temporary: nothing here opens the model or loads ONNX Runtime.
public sealed class GenerativeComponentsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gpuenh-components-" + Guid.NewGuid().ToString("N"));
    private readonly string _models;
    private readonly string _libraries;

    public GenerativeComponentsTests()
    {
        _models = Path.Combine(_root, "models");
        _libraries = Path.Combine(_root, "app");
        Directory.CreateDirectory(_models);
        Directory.CreateDirectory(_libraries);
        foreach (string file in GenerativeComponents.ModelFiles)
            File.WriteAllBytes(Path.Combine(_models, file), [1]);
        foreach (string file in GenerativeComponents.LibraryFiles)
            File.WriteAllBytes(Path.Combine(_libraries, file), [1]);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    // The folder a file of the list is expected in.
    private string FolderOf(string file) =>
        GenerativeComponents.ModelFiles.Contains(file) ? _models : _libraries;

    [Fact]
    public void The_lists_name_the_model_files_and_the_four_libraries()
    {
        Assert.Equal(["real_esrgan_general_x4v3_fp16.onnx", "real_esrgan_general_x4v3_fp16_2x.onnx",
            "real_esrgan_general_x4v3_fp16_nv12.onnx", "real_esrgan_general_x4v3_fp16_2x_nv12.onnx",
            "real_esrgan_general_x4v3_fp16_nv12_any.onnx"],
            GenerativeComponents.ModelFiles);
        Assert.Equal(
            ["onnxruntime.dll", "onnxruntime_providers_shared.dll", "DirectML.dll", "Microsoft.ML.OnnxRuntime.dll"],
            GenerativeComponents.LibraryFiles);
    }

    [Theory]
    [InlineData("real_esrgan_general_x4v3_fp16.onnx")]
    [InlineData("real_esrgan_general_x4v3_fp16_2x.onnx")]
    [InlineData("real_esrgan_general_x4v3_fp16_nv12.onnx")]
    [InlineData("real_esrgan_general_x4v3_fp16_2x_nv12.onnx")]
    [InlineData("real_esrgan_general_x4v3_fp16_nv12_any.onnx")]
    [InlineData("onnxruntime.dll")]
    [InlineData("onnxruntime_providers_shared.dll")]
    [InlineData("DirectML.dll")]
    [InlineData("Microsoft.ML.OnnxRuntime.dll")]
    public void Each_missing_file_gives_false_with_its_full_path(string file)
    {
        string path = Path.Combine(FolderOf(file), file);
        File.Delete(path);

        bool available = GenerativeComponents.Check(_models, _libraries, out string reason);

        Assert.False(available);
        Assert.Equal(EngineText.Format("Err_GenerativeComponentMissing", Path.GetFullPath(path)), reason);
        Assert.Contains(file, reason);
    }

    [Fact]
    public void All_files_present_gives_true_and_no_reason()
    {
        bool available = GenerativeComponents.Check(_models, _libraries, out string reason);

        Assert.True(available);
        Assert.Equal("", reason);
    }

    [Fact]
    public void Remembered_open_failure_gives_false_with_the_message()
    {
        GenerativeComponents.ReportOpenFailure(_models, "archivo dañado de prueba");

        bool available = GenerativeComponents.Check(_models, _libraries, out string reason);

        Assert.False(available);
        Assert.Equal(EngineText.Format("Err_GenerativeUnusable", "archivo dañado de prueba"), reason);
    }

    [Theory]
    [InlineData("[ErrorCode:InvalidProtobuf] Load model failed. Protobuf parsing failed.", true)]
    [InlineData("[ErrorCode:NoModel] Model should have a graph.", true)]
    [InlineData("[ErrorCode:InvalidGraph] Graph has a cycle.", true)]
    [InlineData("[ErrorCode:Fail] Failed to allocate memory for requested buffer.", false)]
    [InlineData("[ErrorCode:RuntimeException] DirectML device removed.", false)]
    [InlineData("[ErrorCode:EngineError] Unexpected engine error.", false)]
    [InlineData("No error code in this message.", false)]
    public void Only_failures_of_the_file_itself_are_remembered(string message, bool permanent)
    {
        Assert.Equal(permanent, GenerativeComponents.IsPermanentOpenFailure(message));
    }

    [Fact]
    public void Open_failure_is_only_remembered_for_its_own_folder()
    {
        string other = Path.Combine(_root, "other");
        Directory.CreateDirectory(other);
        GenerativeComponents.ReportOpenFailure(other, "otro modelo");

        bool available = GenerativeComponents.Check(_models, _libraries, out _);

        Assert.True(available);
    }
}
