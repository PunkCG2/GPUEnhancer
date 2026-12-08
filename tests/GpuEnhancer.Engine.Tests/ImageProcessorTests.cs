using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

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
    public void Several_pictures_at_once_use_the_core_one_at_a_time_and_all_finish()
    {
        int inside = 0, worst = 0;
        _core.FrameDelay = TimeSpan.FromMilliseconds(15);
        _core.FrameHook = _ =>
        {
            int now = Interlocked.Increment(ref inside);
            worst = Math.Max(worst, now);   // written only while the processor holds its lock, if it works
            Thread.Sleep(5);
            Interlocked.Decrement(ref inside);
        };
        ImageProcessor processor = Processor;

        // Threads of its own: blocking thread-pool threads here slows the timing tests that run alongside.
        var failures = new List<Exception>();
        Thread[] threads = Enumerable.Range(0, 6).Select(t => new Thread(() =>
        {
            try
            {
                for (int i = t; i < 12; i += 6)
                    processor.Process(new ImageJob(_media.OpaquePng, Out($"junta{i}.png"), new ScaleRequest.Factor(2), 4));
            }
            catch (Exception ex)
            {
                lock (failures) failures.Add(ex);
            }
        })).ToArray();
        foreach (Thread thread in threads) thread.Start();
        foreach (Thread thread in threads) thread.Join();

        Assert.Empty(failures);
        Assert.Equal(1, worst);
        Assert.Equal(12, _core.CreateCalls.Count);
        for (int i = 0; i < 12; i++)
            Assert.Equal((128, 96), (ImageIo.Probe(Out($"junta{i}.png")).Width, ImageIo.Probe(Out($"junta{i}.png")).Height));
        Assert.Empty(Directory.GetFiles(_media.Dir, "*.tmp-*"));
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

    private static string Model => GenerativeModelFiles.PreparedDirectory;

    // The formula of the mixed method, applied to the colour bytes of the two other results.
    private static int Blend(byte generative, byte vsr) => (generative * 128 + vsr * 128 + 128) >> 8;

    [Fact]
    public void Mixed_picture_is_the_blend_of_the_two_methods()
    {
        string vsrOut = Out("mix_vsr.png"), genOut = Out("mix_gen.png"), mixOut = Out("mix_50.png");
        Processor.Process(new ImageJob(_media.OpaquePng, vsrOut, new ScaleRequest.Factor(2), 4));
        new ImageProcessor(_core).Process(new ImageJob(_media.OpaquePng, genOut, new ScaleRequest.Factor(2), 4,
            Method: UpscaleMethod.Generative, ModelDirectory: Model));
        new ImageProcessor(_core).Process(new ImageJob(_media.OpaquePng, mixOut, new ScaleRequest.Factor(2), 4,
            Method: UpscaleMethod.Mixed, ModelDirectory: Model, MixIntensity: 50));

        RgbaImage vsr = ImageIo.Decode(vsrOut), gen = ImageIo.Decode(genOut), mix = ImageIo.Decode(mixOut);
        Assert.Equal((gen.Width, gen.Height), (mix.Width, mix.Height));
        for (int i = 0; i < mix.Pixels.Length; i++)
        {
            if (i % 4 == 3) continue;   // alpha is opaque in all three
            Assert.True(Math.Abs(mix.Pixels[i] - Blend(gen.Pixels[i], vsr.Pixels[i])) <= 1, $"byte {i}");
        }
    }

    [Fact]
    public void Mixed_rejects_input_over_2048()
    {
        string input = Out("mix_wide.png");
        ImageIo.Encode(input, new RgbaImage(2049, 4, new byte[2049 * 4 * 4]), ImageFormat.Png, 92, keepAlpha: false);
        string output = Out("mix_wide_out.png");

        var ex = Assert.Throws<EngineException>(() => new ImageProcessor(_core).Process(new ImageJob(
            input, output, new ScaleRequest.Factor(1), 4, Method: UpscaleMethod.Mixed, ModelDirectory: Model)));

        Assert.Equal(EngineText.Format("Err_GenerativeInputTooLarge", 2049, 4, GenerativeUpscaler.MaxInputSide),
            ex.Message);
        Assert.False(File.Exists(output));
        Assert.Empty(_core.CreateCalls);
    }

    [Fact]
    public void Mixed_with_intensity_55_is_rejected()
    {
        string output = Out("mix_55.png");

        var ex = Assert.Throws<EngineException>(() => new ImageProcessor(_core).Process(new ImageJob(
            _media.OpaquePng, output, new ScaleRequest.Factor(2), 4,
            Method: UpscaleMethod.Mixed, ModelDirectory: Model, MixIntensity: 55)));

        Assert.Equal(EngineText.Get("Err_MixIntensityRange"), ex.Message);
        Assert.False(File.Exists(output));
    }

    public void Dispose() => _media.Dispose();
}
