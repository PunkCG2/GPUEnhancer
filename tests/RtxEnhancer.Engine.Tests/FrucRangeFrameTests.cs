using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

/// Interpolator double: records the phases of every push and answers each phase with a blank frame.
internal sealed class RecordingInterpolator : IFrameInterpolator
{
    /// Phases of each Push, in push order.
    public List<IReadOnlyList<double>> Pushes { get; } = new();

    /// Every call in order: ("push", number of phases) or ("skip", 0).
    public List<(string Kind, int Phases)> Calls { get; } = new();

    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases,
        IReadOnlyList<byte[]> destinations)
    {
        Pushes.Add(phases.ToArray());
        Calls.Add(("push", phases.Count));
        var result = new InterpolatedFrame[phases.Count];
        for (int i = 0; i < phases.Count; i++)
            result[i] = new InterpolatedFrame(phases[i], destinations[i], false);
        return result;
    }

    public void Skip()
    {
        Skips++;
        Calls.Add(("skip", 0));
    }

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

    // Two 2x-range tests use a 15 fps source doubled to 30 fps: frames 2n and 2n + 1 are equal, so odd frames are copies.
    private string DoubledClip()
    {
        string path = Path.Combine(_media.Dir, "doubled.mp4");
        FfTools.Run(["-f", "lavfi", "-i", "testsrc2=size=320x240:rate=15", "-t", "2", "-vf", "fps=30",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an", path]);
        return path;
    }

    private static TimeSpan AtFrame(int n) => TimeSpan.FromSeconds(n / 30.0);

    [Fact]
    public void Copy_on_first_frame_of_a_range_stays()
    {
        // The 2x range starts at frame 11, a copy. A copy at the start of a range is not skipped: it is the reference
        // the range is measured from, so frame 11 is pushed and the copies inside the range are the only skips.
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(new FakeCore()) { InterpolatorFactory = _ => fake };
        var job = new VideoJob(DoubledClip(), Path.Combine(_media.Dir, "range_start.mp4"), null, 4,
            Worker: FakeWorkerTools.Command(),
            Slow: [new SlowSection(AtFrame(11), AtFrame(21), 2)]);

        pipeline.Run(job);

        Assert.Equal("push", fake.Calls[11].Kind);
        Assert.Equal("skip", fake.Calls[13].Kind);
    }

    [Fact]
    public void Gap_does_not_pass_the_range_end()
    {
        // The range ends at frame 21, a copy. It is not skipped, so no hole crosses the end of the range, and the
        // output count is the one of the speed schedule.
        var slow = new[] { new SlowSection(AtFrame(11), AtFrame(21), 2) };
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(new FakeCore()) { InterpolatorFactory = _ => fake };
        string clip = DoubledClip();
        var job = new VideoJob(clip, Path.Combine(_media.Dir, "range_end.mp4"), null, 4,
            Worker: FakeWorkerTools.Command(), Slow: slow);

        VideoResult result = pipeline.Run(job);

        SpeedSchedule speed = SpeedSchedule.Create(30, 1, TimeSpan.Zero, slow);
        Assert.Equal("push", fake.Calls[21].Kind);
        // Copies strictly inside the range (13, 15, 17, 19) are skipped. Frame 21 is not: it is pushed.
        // Frames outside the range are skipped as well, by the push rule of a speed schedule.
        foreach (int copy in new[] { 13, 15, 17, 19 })
            Assert.Equal("skip", fake.Calls[copy].Kind);
        Assert.Equal(4, result.CopiesReplaced);
        Assert.Equal(speed.OutputCount(VideoProbe.Probe(clip).EstimatedFrames), result.Frames);
    }
}
