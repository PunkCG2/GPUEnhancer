using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// Tests of the generative upscaler itself. The tests with the real model need the prepared model in the repository.
public sealed class GenerativeUpscalerTests : IDisposable
{
    private readonly string _emptyFolder = Path.Combine(Path.GetTempPath(), "gpuenh-nomodel-" + Guid.NewGuid().ToString("N"));

    public GenerativeUpscalerTests()
    {
        Directory.CreateDirectory(_emptyFolder);
    }

    public void Dispose()
    {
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

    // An RGBA picture with a horizontal and a vertical ramp, so a correct result is not constant.
    private static byte[] RampRgba(int width, int height)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                rgba[i] = (byte)(x * 255 / Math.Max(1, width - 1));
                rgba[i + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
                rgba[i + 2] = (byte)((x + y) * 3 % 256);
                rgba[i + 3] = 128;
            }
        return rgba;
    }

    // Red channel spread of a picture: the largest minus the smallest value.
    private static int RedSpread(ReadOnlySpan<byte> rgba)
    {
        int min = 255, max = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            min = Math.Min(min, rgba[i]);
            max = Math.Max(max, rgba[i]);
        }
        return max - min;
    }

    private static byte[] Run(string modelDirectory, int inW, int inH, int outW, int outH, PixelFormat format,
        byte[] input, ColorSpace? colorSpace = null)
    {
        using IVsr vsr = GenerativeUpscaler.Create(modelDirectory, inW, inH, outW, outH, format,
            colorSpace ?? new ColorSpace(ColorMatrix.Bt709, FullRange: false));
        var output = new byte[FrameLayout.ByteCount(format, outW, outH)];
        vsr.Process(input, output);
        return output;
    }

    [Fact]
    public void Not_available_in_an_empty_folder_with_the_folder_as_reason()
    {
        bool available = GenerativeUpscaler.IsAvailable(_emptyFolder, out string reason);

        Assert.False(available);
        Assert.Contains(_emptyFolder, reason);
    }

    [Fact]
    public void Available_with_the_prepared_model()
    {
        Assert.True(GenerativeUpscaler.IsAvailable(Model, out string reason), reason);
        Assert.True(File.Exists(Path.Combine(Model, GenerativeUpscaler.ModelFileName)));
        Assert.True(File.Exists(Path.Combine(Model, GenerativeUpscaler.Model2xFileName)));
    }

    [Fact]
    public void Missing_model_throws_engine_exception_with_the_folder()
    {
        var ex = Assert.Throws<EngineException>(() =>
            GenerativeUpscaler.Create(_emptyFolder, 64, 48, 256, 192, PixelFormat.Rgba8, default));

        // The first missing file of the list is the model itself.
        Assert.Equal(EngineText.Format("Err_GenerativeComponentMissing",
            Path.GetFullPath(Path.Combine(_emptyFolder, GenerativeUpscaler.ModelFileName))), ex.Message);
    }

    [Fact]
    public void Damaged_model_throws_then_is_reported_unavailable()
    {
        // The other real models and a 4x file that is not a model: the session of the 4x model cannot be created.
        string damaged = Path.Combine(_emptyFolder, "damaged");
        Directory.CreateDirectory(damaged);
        foreach (string file in GenerativeComponents.ModelFiles.Where(f => f != GenerativeUpscaler.ModelFileName))
            File.Copy(Path.Combine(Model, file), Path.Combine(damaged, file));
        // Fixed bytes, not random ones: random bytes sometimes give an ONNX Runtime error code that is not a permanent
        // one, and then the model is rightly tried again instead of being reported unusable.
        File.WriteAllText(Path.Combine(damaged, GenerativeUpscaler.ModelFileName), "This file is not an ONNX model.");

        Assert.Throws<EngineException>(() =>
            GenerativeUpscaler.Create(damaged, 64, 48, 256, 192, PixelFormat.Rgba8, default));

        bool available = GenerativeUpscaler.IsAvailable(damaged, out string reason);
        Assert.False(available);
        Assert.StartsWith(EngineText.Format("Err_GenerativeUnusable", string.Empty).TrimEnd(), reason);
    }

    [Fact]
    public void Input_wider_than_the_limit_is_rejected_before_the_model_is_loaded()
    {
        var ex = Assert.Throws<EngineException>(() =>
            GenerativeUpscaler.Create(_emptyFolder, 2049, 48, 8196, 192, PixelFormat.Rgba8, default));

        Assert.Equal(EngineText.Format("Err_GenerativeInputTooLarge", 2049, 48, GenerativeUpscaler.MaxInputSide),
            ex.Message);
    }

    [Fact]
    public void Rgba_4x_gives_the_4x_size_with_opaque_alpha_and_a_real_picture()
    {
        byte[] output = Run(Model, 64, 48, 256, 192, PixelFormat.Rgba8, RampRgba(64, 48));

        Assert.Equal(256 * 192 * 4, output.Length);
        for (int i = 3; i < output.Length; i += 4)
            Assert.Equal(255, output[i]);
        Assert.True(RedSpread(output) > 50, $"red spread {RedSpread(output)}");
    }

    [Theory]
    [InlineData(128, 96)]   // 2x
    [InlineData(96, 72)]    // 1.5x
    [InlineData(64, 48)]    // 1x
    public void Rgba_other_scales_give_exact_size(int outW, int outH)
    {
        byte[] output = Run(Model, 64, 48, outW, outH, PixelFormat.Rgba8, RampRgba(64, 48));

        Assert.Equal(outW * outH * 4, output.Length);
        Assert.True(RedSpread(output) > 50, $"red spread {RedSpread(output)}");
    }

    [Theory]
    [InlineData(128, 96, 2)]    // exactly 2x
    [InlineData(96, 72, 2)]     // 1.5x: reduced from 2x
    [InlineData(64, 48, 2)]     // 1x
    [InlineData(130, 96, 4)]    // one side beyond 2x
    [InlineData(128, 98, 4)]
    [InlineData(192, 144, 4)]   // 3x: reduced from 4x
    [InlineData(256, 192, 4)]   // exactly 4x
    public void The_2x_model_is_used_when_its_result_covers_the_requested_size(int outW, int outH, int factor)
    {
        Assert.Equal(factor, GenerativeUpscaler.ModelFactor(64, 48, outW, outH));
    }

    [Fact]
    public void The_2x_result_is_the_2x2_mean_of_the_4x_result()
    {
        byte[] input = RampRgba(64, 48);
        byte[] four = Run(Model, 64, 48, 256, 192, PixelFormat.Rgba8, input);
        byte[] two = Run(Model, 64, 48, 128, 96, PixelFormat.Rgba8, input);

        // The 2x model averages before it clips and rounds; the 4x bytes are already clipped and rounded. Where no
        // sample of a block is at a limit (so nothing was clipped) the two are up to 1 apart; 2 is allowed.
        int worst = 0, compared = 0;
        for (int y = 0; y < 96; y++)
            for (int x = 0; x < 128; x++)
                for (int c = 0; c < 3; c++)
                {
                    int a = (y * 2 * 256 + x * 2) * 4 + c;
                    int[] block = [four[a], four[a + 4], four[a + 256 * 4], four[a + 256 * 4 + 4]];
                    if (block.Any(v => v is 0 or 255)) continue;
                    compared++;
                    worst = Math.Max(worst, Math.Abs((block.Sum() + 2) / 4 - two[(y * 128 + x) * 4 + c]));
                }
        Assert.True(compared > 128 * 96, $"only {compared} samples compared");
        Assert.True(worst <= 2, $"worst difference {worst}");
    }

    [Fact]
    public void Rgba_exact_non_integer_size_is_produced_exactly()
    {
        byte[] output = Run(Model, 64, 48, 100, 70, PixelFormat.Rgba8, RampRgba(64, 48));

        Assert.Equal(100 * 70 * 4, output.Length);
        Assert.True(RedSpread(output) > 50, $"red spread {RedSpread(output)}");
    }

    [Fact]
    public void Nv12_2x_gives_the_2x_size_and_a_real_picture()
    {
        // Luma ramp; neutral chroma.
        var nv12 = new byte[FrameLayout.ByteCount(PixelFormat.Nv12, 64, 48)];
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < 64; x++)
                nv12[y * 64 + x] = (byte)(16 + x * 3);
        Array.Fill(nv12, (byte)128, 64 * 48, 64 * 48 / 2);

        byte[] output = Run(Model, 64, 48, 128, 96, PixelFormat.Nv12, nv12);

        Assert.Equal(128 * 96 * 3 / 2, output.Length);
        int min = output.Take(128 * 96).Min(), max = output.Take(128 * 96).Max();
        Assert.True(max - min > 50, $"luma spread {max - min}");
    }

    public static TheoryData<ColorMatrix, bool, int> Nv12Cases()
    {
        var data = new TheoryData<ColorMatrix, bool, int>();
        foreach (ColorMatrix matrix in new[] { ColorMatrix.Bt709, ColorMatrix.Bt601 })
            foreach (bool full in new[] { false, true })
                foreach (int factor in new[] { 2, 4 })
                    data.Add(matrix, full, factor);
        return data;
    }

    [Theory]
    [MemberData(nameof(Nv12Cases))]
    public void Nv12_from_the_model_matches_the_rgb_result_converted_on_the_cpu(ColorMatrix matrix, bool fullRange, int factor)
    {
        const int w = 64, h = 48;
        var colorSpace = new ColorSpace(matrix, fullRange);
        // Luma ramp; chroma that differs between U and V and across the picture, so a swap or a shift would show.
        var nv12 = new byte[FrameLayout.ByteCount(PixelFormat.Nv12, w, h)];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                nv12[y * w + x] = (byte)(40 + x * 2 + y);
        for (int cy = 0; cy < h / 2; cy++)
            for (int cx = 0; cx < w / 2; cx++)
            {
                nv12[w * h + cy * w + cx * 2] = (byte)(90 + cx * 2);
                nv12[w * h + cy * w + cx * 2 + 1] = (byte)(170 - cy * 3);
            }
        int outW = w * factor, outH = h * factor;

        byte[] direct = Run(Model, w, h, outW, outH, PixelFormat.Nv12, nv12, colorSpace);

        // The same picture through the RGB model: NV12 -> RGB bytes -> model -> RGB bytes -> NV12 on the CPU.
        var floats = new float[3 * w * h];
        FrameConvert.Nv12ToRgbPlanar(nv12, w, h, colorSpace, floats);
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
            for (int c = 0; c < 3; c++)
                rgba[i * 4 + c] = (byte)(floats[c * w * h + i] * 255f + 0.5f);
        byte[] upscaled = Run(Model, w, h, outW, outH, PixelFormat.Rgba8, rgba, colorSpace);
        var planar = new byte[3 * outW * outH];
        for (int i = 0; i < outW * outH; i++)
            for (int c = 0; c < 3; c++)
                planar[c * outW * outH + i] = upscaled[i * 4 + c];
        var expected = new byte[direct.Length];
        FrameConvert.RgbPlanarToNv12(planar, outW, outH, colorSpace, expected);

        // The RGB route rounds the input and the result to bytes once more, so the two differ a little everywhere,
        // never by much: a wrong matrix, swapped chroma or a misplaced plane gives differences of tens.
        double luma = 0, chroma = 0;
        int plane = outW * outH;
        for (int i = 0; i < plane; i++) luma += Math.Abs(direct[i] - expected[i]);
        for (int i = plane; i < direct.Length; i++) chroma += Math.Abs(direct[i] - expected[i]);
        luma /= plane;
        chroma /= direct.Length - plane;
        Assert.True(luma < 1.0, $"mean luma difference {luma:0.00}");
        Assert.True(chroma < 1.0, $"mean chroma difference {chroma:0.00}");
        Assert.True(direct.Skip(plane).Max() - direct.Skip(plane).Min() > 30, "chroma is flat");
    }

    [Theory]
    [InlineData(192, 144)]   // 3x
    [InlineData(96, 72)]     // 1.5x
    [InlineData(100, 70)]    // neither side a whole factor
    [InlineData(64, 48)]     // 1x
    public void Nv12_of_another_size_is_reduced_on_the_gpu_and_matches_the_cpu_reduction(int outW, int outH)
    {
        const int w = 64, h = 48;
        var colorSpace = new ColorSpace(ColorMatrix.Bt709, FullRange: false);
        var nv12 = new byte[FrameLayout.ByteCount(PixelFormat.Nv12, w, h)];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                nv12[y * w + x] = (byte)(40 + x * 2 + y);
        for (int cy = 0; cy < h / 2; cy++)
            for (int cx = 0; cx < w / 2; cx++)
            {
                nv12[w * h + cy * w + cx * 2] = (byte)(90 + cx * 2);
                nv12[w * h + cy * w + cx * 2 + 1] = (byte)(170 - cy * 3);
            }

        byte[] direct = Run(Model, w, h, outW, outH, PixelFormat.Nv12, nv12, colorSpace);

        // The same size through the RGB model and the area reduction on the CPU.
        var floats = new float[3 * w * h];
        FrameConvert.Nv12ToRgbPlanar(nv12, w, h, colorSpace, floats);
        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
            for (int c = 0; c < 3; c++)
                rgba[i * 4 + c] = (byte)(floats[c * w * h + i] * 255f + 0.5f);
        byte[] reduced = Run(Model, w, h, outW, outH, PixelFormat.Rgba8, rgba, colorSpace);
        var planar = new byte[3 * outW * outH];
        for (int i = 0; i < outW * outH; i++)
            for (int c = 0; c < 3; c++)
                planar[c * outW * outH + i] = reduced[i * 4 + c];
        var expected = new byte[direct.Length];
        FrameConvert.RgbPlanarToNv12(planar, outW, outH, colorSpace, expected);

        Assert.Equal(outW * outH * 3 / 2, direct.Length);
        // Two different reduction filters (linear with antialias on the GPU, area on the CPU) over a small picture
        // with sharp ramps: close on average, not equal. A wrong size or plane order gives differences of tens.
        int plane = outW * outH;
        double luma = 0, chroma = 0;
        for (int i = 0; i < plane; i++) luma += Math.Abs(direct[i] - expected[i]);
        for (int i = plane; i < direct.Length; i++) chroma += Math.Abs(direct[i] - expected[i]);
        luma /= plane;
        chroma /= direct.Length - plane;
        Assert.True(luma < 4.0, $"mean luma difference {luma:0.00}");
        Assert.True(chroma < 2.0, $"mean chroma difference {chroma:0.00}");
    }

    [Fact]
    public void Two_instances_share_the_session_and_do_not_interfere()
    {
        byte[] input = RampRgba(64, 48);
        using IVsr first = GenerativeUpscaler.Create(Model, 64, 48, 256, 192, PixelFormat.Rgba8, default);
        using IVsr second = GenerativeUpscaler.Create(Model, 64, 48, 128, 96, PixelFormat.Rgba8, default);
        var a = new byte[256 * 192 * 4];
        var b = new byte[128 * 96 * 4];

        first.Process(input, a);
        byte[] before = a.ToArray();
        second.Process(input, b);
        first.Process(input, a);

        // The model is deterministic: the second run of the first instance gives the same picture.
        Assert.Equal(before, a);
        Assert.True(RedSpread(b) > 50, $"red spread {RedSpread(b)}");
    }

    [Fact]
    public void DmlDeviceId_is_a_valid_adapter_index()
    {
        Assert.True(GenerativeUpscaler.DmlDeviceId() >= 0);
    }

    [Fact]
    public void DmlDeviceId_is_the_NVIDIA_adapter_of_the_native_core()
    {
        int native;
        try
        {
            native = NativeMethods.gpuenh_nvidia_adapter_index();
        }
        catch (DllNotFoundException)
        {
            return; // The native core is not in the test folder: nothing to compare with.
        }

        // -1 (no NVIDIA adapter) falls back to adapter 0, as the upscaler does.
        Assert.Equal(Math.Max(0, native), GenerativeUpscaler.DmlDeviceId());
    }
}
