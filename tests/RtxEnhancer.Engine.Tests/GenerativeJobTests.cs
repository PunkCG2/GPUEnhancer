using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

/// Generative method through the image and video pipelines. The core is a fake: it must never be asked for VSR.
public sealed class GenerativeJobTests : IDisposable
{
    private readonly TestMedia _media = TestMedia.WithSamples();
    private readonly VideoTestMedia _video = new();
    private readonly FakeCore _core = new();
    private readonly string _emptyFolder = Path.Combine(Path.GetTempPath(), "rtxenh-nomodel-" + Guid.NewGuid().ToString("N"));

    public GenerativeJobTests()
    {
        Directory.CreateDirectory(_emptyFolder);
    }

    public void Dispose()
    {
        _media.Dispose();
        _video.Dispose();
        try
        {
            if (Directory.Exists(_emptyFolder)) Directory.Delete(_emptyFolder, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    private static string Model => GenerativeModelFiles.PreparedDirectory;

    private string Out(string name) => Path.Combine(_media.Dir, name);

    [Fact]
    public void Image_generative_2x_gives_the_2x_size_and_never_calls_vsr()
    {
        string output = Out("gen_2x.png");
        var result = new ImageProcessor(_core).Process(new ImageJob(_media.OpaquePng, output,
            new ScaleRequest.Factor(2), 4, Method: UpscaleMethod.Generative, ModelDirectory: Model));

        Assert.Equal((128, 96), (result.Width, result.Height));
        var info = ImageIo.Probe(output);
        Assert.Equal((128, 96), (info.Width, info.Height));
        Assert.Empty(_core.CreateCalls);
    }

    [Fact]
    public void Image_generative_keeps_alpha()
    {
        string output = Out("gen_alpha.png");
        new ImageProcessor(_core).Process(new ImageJob(_media.AlphaPng, output,
            new ScaleRequest.Factor(2), 4, Method: UpscaleMethod.Generative, ModelDirectory: Model));

        var img = ImageIo.Decode(output);
        Assert.Equal(0, img.Pixels[(10 * img.Width + 10) * 4 + 3]);
        Assert.Equal(255, img.Pixels[(10 * img.Width + 118) * 4 + 3]);
    }

    [Fact]
    public void Image_generative_with_missing_model_throws_before_writing()
    {
        string output = Out("gen_missing.png");

        var ex = Assert.Throws<EngineException>(() => new ImageProcessor(_core).Process(new ImageJob(
            _media.OpaquePng, output, new ScaleRequest.Factor(2), 4,
            Method: UpscaleMethod.Generative, ModelDirectory: _emptyFolder)));

        Assert.Equal(EngineText.Format("Err_GenerativeComponentMissing",
            Path.GetFullPath(Path.Combine(_emptyFolder, GenerativeUpscaler.ModelFileName))), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Image_generative_input_too_large_is_rejected_before_writing()
    {
        string input = Out("wide.png");
        ImageIo.Encode(input, new RgbaImage(2049, 4, new byte[2049 * 4 * 4]), ImageFormat.Png, 92, keepAlpha: false);
        string output = Out("wide_out.png");

        var ex = Assert.Throws<EngineException>(() => new ImageProcessor(_core).Process(new ImageJob(
            input, output, new ScaleRequest.Factor(1), 4, Method: UpscaleMethod.Generative, ModelDirectory: Model)));

        Assert.Equal(EngineText.Format("Err_GenerativeInputTooLarge", 2049, 4, GenerativeUpscaler.MaxInputSide),
            ex.Message);
        Assert.False(File.Exists(output));
        Assert.Empty(_core.CreateCalls);
    }

    [Fact]
    public void Video_generative_2x_gives_the_2x_size_and_all_frames()
    {
        string output = Path.Combine(_video.Dir, "gen_2x.mp4");
        var pipeline = new FfmpegPipePipeline(_core);

        var result = pipeline.Run(new VideoJob(_video.Basic, output, new ScaleRequest.Factor(2), 4,
            Method: UpscaleMethod.Generative, ModelDirectory: Model));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.True(Math.Abs(result.Frames - 60) <= 1, $"fotogramas {result.Frames}");
        Assert.Empty(_core.CreateCalls);
    }

    [Fact]
    public void Video_generative_with_missing_model_throws_before_any_process()
    {
        string output = Path.Combine(_video.Dir, "gen_missing.mp4");
        var pipeline = new FfmpegPipePipeline(_core);

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(new VideoJob(_video.Basic, output,
            new ScaleRequest.Factor(2), 4, Method: UpscaleMethod.Generative, ModelDirectory: _emptyFolder)));

        Assert.Equal(EngineText.Format("Err_GenerativeComponentMissing",
            Path.GetFullPath(Path.Combine(_emptyFolder, GenerativeUpscaler.ModelFileName))), ex.Message);
        Assert.Empty(pipeline.LastRunProcessIds);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Video_generative_input_too_large_is_rejected_before_any_process()
    {
        string input = Path.Combine(_video.Dir, "wide.mp4");
        FfTools.Run(["-f", "lavfi", "-i", "testsrc=size=2050x16:rate=5", "-t", "0.4",
            "-pix_fmt", "yuv420p", input]);
        string output = Path.Combine(_video.Dir, "wide_out.mp4");
        var pipeline = new FfmpegPipePipeline(_core);

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(new VideoJob(input, output,
            new ScaleRequest.Factor(1), 4, Method: UpscaleMethod.Generative, ModelDirectory: Model)));

        Assert.Equal(EngineText.Format("Err_GenerativeInputTooLarge", 2050, 16, GenerativeUpscaler.MaxInputSide),
            ex.Message);
        Assert.Empty(pipeline.LastRunProcessIds);
        Assert.False(File.Exists(output));
    }
}
