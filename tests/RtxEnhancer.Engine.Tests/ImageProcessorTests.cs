using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class ImageProcessorTests : IDisposable
{
    private readonly TestMedia _media = TestMedia.WithSamples();
    private readonly FakeCore _core = new();

    private ImageProcessor Processor => new(_core);

    private string Out(string name) => Path.Combine(_media.Dir, name);

    [Fact]
    public void Scales_2x()
    {
        string output = Out("opaque_2x.png");
        var result = Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4));

        Assert.Equal((128, 96), (result.Width, result.Height));
        var info = ImageIo.Probe(output);
        Assert.Equal((128, 96), (info.Width, info.Height));
        Assert.Equal(ImageFormat.Png, info.Format);
        Assert.Contains(new FakeCore.VsrCall(64, 48, 128, 96, 4), _core.CreateCalls);
    }

    [Fact]
    public void Same_format_default()
    {
        Processor.Process(new ImageJob(_media.PhotoJpg, Out("a.jpg"), new ScaleRequest.Factor(2), 4));
        Processor.Process(new ImageJob(_media.PicWebp, Out("b.webp"), new ScaleRequest.Factor(2), 4));

        Assert.Equal(ImageFormat.Jpg, ImageIo.Probe(Out("a.jpg")).Format);
        Assert.Equal(ImageFormat.WebP, ImageIo.Probe(Out("b.webp")).Format);
    }

    [Fact]
    public void Format_override()
    {
        Processor.Process(new ImageJob(_media.OpaquePng, Out("o.jpg"), new ScaleRequest.Factor(2), 4,
            OutputFormat: ImageFormat.Jpg));

        Assert.Equal(ImageFormat.Jpg, ImageIo.Probe(Out("o.jpg")).Format);
    }

    [Fact]
    public void Opaque_alpha_255()
    {
        string output = Out("opaque_alpha.png");
        Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4));

        var img = ImageIo.Decode(output);
        for (int i = 3; i < img.Pixels.Length; i += 4)
            Assert.Equal(255, img.Pixels[i]);
    }

    [Fact]
    public void Keeps_alpha()
    {
        string output = Out("alpha_2x.png");
        Processor.Process(new ImageJob(_media.AlphaPng, output, new ScaleRequest.Factor(2), 4));

        var img = ImageIo.Decode(output);
        Assert.Equal(0, img.Pixels[(10 * img.Width + 10) * 4 + 3]);
        Assert.Equal(255, img.Pixels[(10 * img.Width + 118) * 4 + 3]);
    }

    [Fact]
    public void Jpg_flattens_white()
    {
        string output = Out("alpha_flat.jpg");
        Processor.Process(new ImageJob(_media.AlphaPng, output, new ScaleRequest.Factor(2), 4,
            OutputFormat: ImageFormat.Jpg));

        var img = ImageIo.Decode(output);
        int p = (10 * img.Width + 10) * 4;
        Assert.True(img.Pixels[p] >= 250, "R");
        Assert.True(img.Pixels[p + 1] >= 250, "G");
        Assert.True(img.Pixels[p + 2] >= 250, "B");
    }

    [Fact]
    public void Odd_size()
    {
        var result = Processor.Process(new ImageJob(_media.OddPng, Out("odd_15.png"), new ScaleRequest.Factor(1.5), 4));

        Assert.Equal((152, 86), (result.Width, result.Height));
        var info = ImageIo.Probe(Out("odd_15.png"));
        Assert.Equal((152, 86), (info.Width, info.Height));
    }

    [Fact]
    public void Rejects_same_path()
    {
        byte[] before = File.ReadAllBytes(_media.OpaquePng);
        string upper = Path.Combine(_media.Dir, Path.GetFileName(_media.OpaquePng).ToUpperInvariant());

        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, _media.OpaquePng, new ScaleRequest.Factor(2), 4, Overwrite: true)));
        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, upper, new ScaleRequest.Factor(2), 4, Overwrite: true)));

        Assert.Equal(before, File.ReadAllBytes(_media.OpaquePng));
    }

    [Fact]
    public void Rejects_existing()
    {
        string output = Out("exists.png");
        File.WriteAllBytes(output, [1, 2, 3]);

        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4)));

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
    }

    [Fact]
    public void Overwrite_true()
    {
        string output = Out("exists2.png");
        File.WriteAllBytes(output, [1, 2, 3]);

        Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4, Overwrite: true));

        var info = ImageIo.Probe(output);
        Assert.Equal((128, 96), (info.Width, info.Height));
    }

    [Fact]
    public void Rejects_bad_quality()
    {
        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, Out("q0.png"), new ScaleRequest.Factor(2), 0)));
        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, Out("q5.png"), new ScaleRequest.Factor(2), 5)));
    }

    [Fact]
    public void Rejects_bad_compress()
    {
        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, Out("c0.jpg"), new ScaleRequest.Factor(2), 4,
                OutputFormat: ImageFormat.Jpg, Compression: 0)));
        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, Out("c101.jpg"), new ScaleRequest.Factor(2), 4,
                OutputFormat: ImageFormat.Jpg, Compression: 101)));
    }

    [Fact]
    public void No_output_on_failure()
    {
        string output = Out("never.png");

        Assert.Throws<EngineException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Exact(1280, 720), 4)));

        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(_media.Dir, "never*"));
    }

    [Fact]
    public void Cancelled()
    {
        string output = Out("cancelled.png");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4), cts.Token));

        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(_media.Dir, "cancelled*"));
    }

    public void Dispose() => _media.Dispose();
}
