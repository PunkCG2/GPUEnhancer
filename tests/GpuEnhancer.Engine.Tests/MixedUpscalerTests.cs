using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// Mixed method: the blend of the two upscalers, and the helper thread that runs the VSR one.
public sealed class MixedUpscalerTests
{
    // Fake upscaler: fills its output with one value, counts its calls and can throw on every call.
    private sealed class FillVsr(byte value, Exception? error = null) : IVsr
    {
        public int Calls { get; private set; }
        public bool Disposed { get; private set; }
        public int CallingThreadId { get; private set; }

        public void Process(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut)
        {
            Calls++;
            CallingThreadId = Environment.CurrentManagedThreadId;
            if (error is not null) throw error;
            rgbaOut.Fill(value);
        }

        public void Dispose() => Disposed = true;
    }

    private static byte[] Random(int length, int seed)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    // The formula of the task, one byte at a time.
    private static byte Formula(byte generative, byte vsr, int intensity)
    {
        int w = (int)Math.Round(intensity * 256 / 100.0, MidpointRounding.AwayFromZero);
        return (byte)((generative * w + vsr * (256 - w) + 128) >> 8);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(90)]
    public void Mix_matches_the_formula_byte_by_byte(int intensity)
    {
        // Not a multiple of the vector size, so the scalar tail runs too.
        int length = System.Numerics.Vector<byte>.Count * 101 + 5;
        byte[] generative = Random(length, 1), vsr = Random(length, 2);
        var result = new byte[length];

        MixedUpscaler.Mix(generative, vsr, result, intensity);

        for (int i = 0; i < length; i++)
            Assert.Equal(Formula(generative[i], vsr[i], intensity), result[i]);
    }

    [Fact]
    public void Mix_at_50_is_the_mean_within_one()
    {
        byte[] generative = Random(1000, 3), vsr = Random(1000, 4);
        var result = new byte[1000];

        MixedUpscaler.Mix(generative, vsr, result, 50);

        for (int i = 0; i < result.Length; i++)
            Assert.True(Math.Abs(result[i] - (generative[i] + vsr[i]) / 2.0) <= 1, $"byte {i}");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(5, false)]
    [InlineData(10, true)]
    [InlineData(55, false)]
    [InlineData(90, true)]
    [InlineData(100, false)]
    public void Intensity_validity(int intensity, bool valid)
    {
        Assert.Equal(valid, MixedUpscaler.IsValidIntensity(intensity));
    }

    [Fact]
    public void Process_blends_both_results()
    {
        using IVsr mixed = MixedUpscaler.Create(new FillVsr(200), new FillVsr(100), 16, 50);
        var output = new byte[16];

        mixed.Process(new byte[16], output);

        Assert.All(output, b => Assert.Equal(150, b));
    }

    [Fact]
    public void Both_upscalers_run_for_each_frame()
    {
        var vsr = new FillVsr(200);
        var generative = new FillVsr(100);
        using IVsr mixed = MixedUpscaler.Create(vsr, generative, 16, 50);
        var output = new byte[16];

        for (int frame = 0; frame < 3; frame++)
            mixed.Process(new byte[16], output);

        Assert.Equal(3, vsr.Calls);
        Assert.Equal(3, generative.Calls);
    }

    [Fact]
    public void Vsr_runs_on_another_thread_than_the_caller()
    {
        var vsr = new FillVsr(200);
        using IVsr mixed = MixedUpscaler.Create(vsr, new FillVsr(100), 16, 50);

        mixed.Process(new byte[16], new byte[16]);

        Assert.NotEqual(Environment.CurrentManagedThreadId, vsr.CallingThreadId);
    }

    [Fact]
    public void Error_on_the_helper_thread_reaches_the_caller()
    {
        using IVsr mixed = MixedUpscaler.Create(
            new FillVsr(200, new InvalidOperationException("fallo del VSR")), new FillVsr(100), 16, 50);

        var ex = Assert.Throws<InvalidOperationException>(() => mixed.Process(new byte[16], new byte[16]));

        Assert.Equal("fallo del VSR", ex.Message);
    }

    [Fact]
    public void Dispose_disposes_both_and_ends_the_thread()
    {
        var vsr = new FillVsr(200);
        var generative = new FillVsr(100);
        var mixed = (MixedUpscaler.MixedVsr)MixedUpscaler.Create(vsr, generative, 16, 50);

        Assert.True(mixed.HelperAlive);
        mixed.Dispose();

        Assert.True(vsr.Disposed);
        Assert.True(generative.Disposed);
        Assert.False(mixed.HelperAlive);
    }

    [Fact]
    public void Limits_of_mixed_are_the_smaller_of_both()
    {
        Assert.Equal((4f, 8192), Upscalers.Limits(UpscaleMethod.Mixed, new FakeCore().Capabilities));
        Assert.Equal((3f, 4000), Upscalers.Limits(UpscaleMethod.Mixed, new FakeCore(maxScale: 3f, maxDimension: 4000).Capabilities));
    }

    [Fact]
    public void Mixed_upscales_first()
    {
        Assert.Equal(FrameOrder.UpscaleFirst, UpscaleMethods.DefaultOrder(UpscaleMethod.Mixed));
    }
}
