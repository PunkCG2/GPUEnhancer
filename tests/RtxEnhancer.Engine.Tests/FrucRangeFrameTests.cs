using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

/// Interpolator double: records the phases of every push and answers each phase with a blank frame.
internal sealed class RecordingInterpolator : IFrameInterpolator
{
    /// Phases of each Push, in push order.
    public List<IReadOnlyList<double>> Pushes { get; } = new();

    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases,
        IReadOnlyList<byte[]> destinations)
    {
        Pushes.Add(phases.ToArray());
        var result = new InterpolatedFrame[phases.Count];
        for (int i = 0; i < phases.Count; i++)
            result[i] = new InterpolatedFrame(phases[i], destinations[i], false);
        return result;
    }

    public void Skip() => Skips++;

    /// Frames passed over with Skip.
    public int Skips { get; private set; }

    public void Dispose()
    {
    }
}

public sealed class FrucRangeFrameTests : IDisposable
{
    private readonly VideoTestMedia _media = new();

    public void Dispose() => _media.Dispose();

    [Fact]
    public void Only_the_frames_of_a_fruc_range_are_pushed()
    {
        // Long10s: 10 s at 30 fps, 300 frames. One 4x section from 2 s to 3 s is source frames 60 to 90 (inclusive
        // of the frame that ends it): 31 pushes. The first of them has no phases; the next 30 have three each.
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(new FakeCore()) { InterpolatorFactory = _ => fake };
        string output = Path.Combine(_media.Dir, "range_only.mp4");
        var job = new VideoJob(_media.Long10s, output, null, 4,
            Worker: FakeWorkerTools.Command(),
            Slow: [new SlowSection(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), 4)]);

        VideoResult result = pipeline.Run(job);

        Assert.Equal(31, fake.Pushes.Count);
        Assert.Equal(269, fake.Skips);
        Assert.Empty(fake.Pushes[0]);
        for (int i = 1; i < fake.Pushes.Count; i++)
            Assert.Equal(3, fake.Pushes[i].Count);
        Assert.Equal(90, result.InterpolatedFrames);
        Assert.Equal(390, result.Frames);
    }
}
