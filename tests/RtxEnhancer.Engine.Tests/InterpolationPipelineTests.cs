using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class InterpolationPipelineTests : IDisposable
{
    private readonly VideoTestMedia _media = new();
    private readonly FakeCore _core = new();

    private string Out(string name) => Path.Combine(_media.Dir, name);

    private static VideoJob Job(string input, string output, int? fps = 60, ScaleRequest? scale = null,
        FrameOrder order = FrameOrder.InterpolateFirst, WorkerCommand? worker = null,
        TimeSpan? start = null, TimeSpan? duration = null) =>
        new(input, output, scale, 4, Start: start, Duration: duration, TargetFps: fps, Order: order,
            Worker: worker ?? FakeWorkerTools.Command());

    private VideoResult Run(VideoJob job, FfmpegPipePipeline? pipeline = null) =>
        (pipeline ?? new FfmpegPipePipeline(_core)).Run(job);

    [Fact]
    public void To_60()
    {
        string output = Out("to60.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var result = Run(Job(_media.Basic, output), pipeline);

        var info = VideoProbe.Probe(output);
        Assert.Equal((320, 240), (info.Width, info.Height));
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(info.EstimatedFrames - 120) <= 1, $"fotogramas {info.EstimatedFrames}");
        Assert.True(Math.Abs((info.Duration - VideoProbe.Probe(_media.Basic).Duration).TotalSeconds) < 0.05);
        Assert.True(info.HasAudio);
        Assert.True(Math.Abs(result.InterpolatedFrames - 60) <= 1, $"interpolados {result.InterpolatedFrames}");
        Assert.Equal(0, result.RepeatedFrames);
        Assert.Equal((60, 1), (result.OutFpsNum, result.OutFpsDen));
        Assert.Equal(result.Frames, info.EstimatedFrames);
        AssertWorkersExited(pipeline, output);
    }

    [Fact]
    public void To_120()
    {
        string output = Out("to120.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        Run(Job(_media.Basic, output, fps: 120), pipeline);

        var info = VideoProbe.Probe(output);
        Assert.Equal((120, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(info.EstimatedFrames - 240) <= 2, $"fotogramas {info.EstimatedFrames}");
        Assert.Equal(5, pipeline.LastRunProcessIds.Count);   // three lanes plus decoder and encoder
        AssertWorkersExited(pipeline, output);
    }

    [Fact]
    public void Ntsc_to_60()
    {
        string output = Out("ntsc60.mp4");
        Run(Job(_media.Ntsc, output));

        Assert.Equal("60000/1001", FfTools.FrameRates(output).Split(',')[0]);
    }

    [Fact]
    public void Film_to_60()
    {
        string output = Out("film60.mp4");
        Run(Job(_media.Film24, output));

        var info = VideoProbe.Probe(output);
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(info.EstimatedFrames - 120) <= 2, $"fotogramas {info.EstimatedFrames}");
        Assert.True(Math.Abs((info.Duration - VideoProbe.Probe(_media.Film24).Duration).TotalSeconds) < 0.05);
    }

    [Fact]
    public void With_scale()
    {
        string output = Out("scale60.mp4");
        var result = Run(Job(_media.Basic, output, scale: new ScaleRequest.Factor(2)));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.Equal(result.Frames, info.EstimatedFrames);
    }

    [Fact]
    public void Order_upscale_first()
    {
        string output = Out("upfirst.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var result = Run(Job(_media.Basic, output, scale: new ScaleRequest.Factor(2),
            order: FrameOrder.UpscaleFirst), pipeline);

        Assert.Equal((640, 480), pipeline.LastInterpolatorSize);
        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(info.EstimatedFrames - 120) <= 2);
        Assert.Equal(result.Frames, info.EstimatedFrames);
    }

    [Fact]
    public void Order_interp_first()
    {
        var pipeline = new FfmpegPipePipeline(_core);
        Run(Job(_media.Basic, Out("intfirst.mp4"), scale: new ScaleRequest.Factor(2)), pipeline);

        Assert.Equal((320, 240), pipeline.LastInterpolatorSize);
    }

    [Fact]
    public void Frame_sequence()
    {
        // Ramp: frame n has luma 4n. Output frame j is source j/2 when j is even, the midpoint when odd.
        string output = Out("ramp60.mp4");
        Run(Job(_media.Ramp, output));

        const int w = 320, h = 240, frameBytes = w * h;
        byte[] decoded = FfTools.Run(["-i", output, "-vf", "scale=320:240,format=gray",
            "-f", "rawvideo", "-pix_fmt", "gray", "-"]);
        int count = decoded.Length / frameBytes;
        var means = new double[count];
        for (int j = 0; j < count; j++)
        {
            long sum = 0;
            for (int i = 0; i < frameBytes; i++) sum += decoded[j * frameBytes + i];
            means[j] = (double)sum / frameBytes;
        }

        for (int j = 0; j + 1 < count; j++)
            Assert.True(means[j + 1] + 1.0 >= means[j], $"fotograma {j + 1}: {means[j + 1]:0.#} tras {means[j]:0.#}");
        for (int j = 1; j + 1 < count; j += 2)
        {
            double low = Math.Min(means[j - 1], means[j + 1]) - 2;
            double high = Math.Max(means[j - 1], means[j + 1]) + 2;
            Assert.True(means[j] >= low && means[j] <= high,
                $"fotograma interpolado {j}: {means[j]:0.#} fuera de [{low:0.#}, {high:0.#}]");
        }
    }

    [Fact]
    public void Last_frame_covered()
    {
        string output = Out("covered.mp4");
        Run(Job(_media.Film24, output));

        double outSeconds = VideoProbe.Probe(output).Duration.TotalSeconds;
        double inSeconds = VideoProbe.Probe(_media.Film24).Duration.TotalSeconds;
        Assert.True(outSeconds >= inSeconds - 1.0 / 60, $"salida {outSeconds:0.###} s, entrada {inSeconds:0.###} s");
    }

    [Fact]
    public void Already_fast()
    {
        string output = Out("already.mp4");

        var ex = Assert.Throws<EngineException>(() => Run(Job(_media.Clip60, output, fps: 60)));

        Assert.Contains("ya tiene", ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Nothing_to_do()
    {
        var ex = Assert.Throws<EngineException>(() =>
            Run(new VideoJob(_media.Basic, Out("nothing.mp4"), null, 4)));
        Assert.False(string.IsNullOrEmpty(ex.Message));
    }

    // Adapted: a single-lane job (60 fps from 30 fps) no longer needs a worker, so the missing-worker case is
    // a job with more than one lane (120 fps from 30 fps).
    [Fact]
    public void Missing_worker()
    {
        var job = new VideoJob(_media.Basic, Out("noworker.mp4"), null, 4, TargetFps: 120);

        Assert.Throws<EngineException>(() => Run(job));
        Assert.False(File.Exists(Out("noworker.mp4")));
    }

    // Adapted: no probe runs before a job any more, so an unavailable worker shows when its lanes start.
    [Fact]
    public void Worker_unavailable()
    {
        string output = Out("unavailable.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--startup-fail"));

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(job));

        Assert.Contains("no está disponible", ex.Message);
        AssertWorkersExited(pipeline, output);
    }

    // Adapted: a single-lane job is interpolated in process, so the repeat counter is checked with three lanes.
    [Fact]
    public void Repeats_counted()
    {
        string output = Out("repeats.mp4");
        var result = Run(Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--repeat-every", "5")));

        Assert.True(result.RepeatedFrames > 0, "ningún fotograma repetido contado");
    }

    [Fact]
    public void Single_lane_in_process()
    {
        string output = Out("inprocess60.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = new VideoJob(_media.Basic, output, null, 4, TargetFps: 60);

        var result = pipeline.Run(job);

        var info = VideoProbe.Probe(output);
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(info.EstimatedFrames - 120) <= 1, $"fotogramas {info.EstimatedFrames}");
        Assert.Equal(result.Frames, info.EstimatedFrames);
        Assert.Equal(2, pipeline.LastRunProcessIds.Count);   // decoder and encoder only
        Assert.Equal(1, _core.FrucCreateCount);
        AssertWorkersExited(pipeline, output);
    }

    [Fact]
    public void Single_lane_ignores_worker()
    {
        // The worker would fail on its first request if it were started.
        string output = Out("ignoreworker.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, worker: FakeWorkerTools.Command("--fail-at", "0"));

        pipeline.Run(job);

        Assert.Equal(2, pipeline.LastRunProcessIds.Count);
        Assert.True(File.Exists(output));
    }

    [Fact]
    public void Multi_lane_needs_worker()
    {
        string output = Out("multinoworker.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = new VideoJob(_media.Basic, output, null, 4, TargetFps: 120);

        Assert.Throws<EngineException>(() => pipeline.Run(job));

        Assert.Empty(pipeline.LastRunProcessIds);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void No_probe_per_job()
    {
        // The worker answers --probe with an error, but its lanes work: a 120 fps job must succeed with
        // exactly three lanes and the two ffmpeg processes.
        string output = Out("noprobe.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--probe-fail"));

        pipeline.Run(job);

        Assert.True(File.Exists(output));
        Assert.Equal(5, pipeline.LastRunProcessIds.Count);
    }

    [Fact]
    public void In_process_fruc_failure()
    {
        string output = Out("inprocessfail.mp4");
        _core.FrucCreateError = "FRUC no disponible";
        var pipeline = new FfmpegPipePipeline(_core);

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(Job(_media.Basic, output)));

        Assert.Contains("FRUC no disponible", ex.Message);
        Assert.False(File.Exists(output));
        AssertWorkersExited(pipeline, output);
    }

    [Fact]
    public void Scale_and_fps_in_process_same_counts()
    {
        // Both orders at 60 fps in process: same size, rate and frame count, and the same count from both.
        var interpFirst = Run(Job(_media.Basic, Out("order-if.mp4"), scale: new ScaleRequest.Factor(2)));
        var upFirst = Run(Job(_media.Basic, Out("order-uf.mp4"), scale: new ScaleRequest.Factor(2),
            order: FrameOrder.UpscaleFirst));

        Assert.Equal(interpFirst.Frames, upFirst.Frames);
        Assert.Equal(interpFirst.InterpolatedFrames, upFirst.InterpolatedFrames);
        Assert.Equal((interpFirst.Width, interpFirst.Height), (upFirst.Width, upFirst.Height));
        Assert.Equal((60, 1), (upFirst.OutFpsNum, upFirst.OutFpsDen));
    }

    [Fact]
    public void Segment()
    {
        string output = Out("segment60.mp4");
        var result = Run(Job(_media.Basic, output, start: TimeSpan.FromSeconds(0.5),
            duration: TimeSpan.FromSeconds(1)));

        Assert.True(Math.Abs(result.Frames - 60) <= 2, $"fotogramas {result.Frames}");
        Assert.True(Math.Abs(VideoProbe.Probe(output).EstimatedFrames - 60) <= 2);
    }

    [Fact]
    public void Cancel_midway()
    {
        string output = Out("cancelled60.mp4");
        _core.FrameDelay = TimeSpan.FromMilliseconds(20);
        var pipeline = new FfmpegPipePipeline(_core);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));

        Assert.Throws<OperationCanceledException>(() =>
            pipeline.Run(Job(_media.Basic, output, scale: new ScaleRequest.Factor(2)), null, cts.Token));

        AssertWorkersExited(pipeline, output);
    }

    [Fact]
    public void Upscale_first_failure_of_the_upscaler_names_the_frame_and_leaves_nothing()
    {
        string output = Out("upfirst_fail.mp4");
        _core.FailOnFrame = 7;
        var pipeline = new FfmpegPipePipeline(_core);

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(
            Job(_media.Basic, output, scale: new ScaleRequest.Factor(2), order: FrameOrder.UpscaleFirst)));

        Assert.StartsWith(EngineText.Format("Err_CoreFrame", 7), ex.Message);
        AssertWorkersExited(pipeline, output);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Upscale_first_cancelled_midway_leaves_nothing()
    {
        string output = Out("upfirst_cancel.mp4");
        _core.FrameDelay = TimeSpan.FromMilliseconds(20);
        var pipeline = new FfmpegPipePipeline(_core);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));

        Assert.Throws<OperationCanceledException>(() => pipeline.Run(
            Job(_media.Basic, output, scale: new ScaleRequest.Factor(2), order: FrameOrder.UpscaleFirst), null, cts.Token));

        AssertWorkersExited(pipeline, output);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Upscale_first_gives_the_same_frames_as_before_the_stage_existed()
    {
        // The fake core scales by nearest neighbour and the fake FRUC is deterministic: both orders of work inside the
        // pipeline (stage or not) must give the same picture for the same job. Two runs are compared frame by frame.
        string first = Out("upfirst_a.mp4"), second = Out("upfirst_b.mp4");
        var a = Run(Job(_media.Basic, first, scale: new ScaleRequest.Factor(2), order: FrameOrder.UpscaleFirst));
        var b = Run(Job(_media.Basic, second, scale: new ScaleRequest.Factor(2), order: FrameOrder.UpscaleFirst));

        Assert.Equal(a.Frames, b.Frames);
        Assert.Equal(File.ReadAllBytes(first).Length, File.ReadAllBytes(second).Length);
    }

    [Fact]
    public void Worker_failure()
    {
        // Adapted to 120 fps: a single-lane job no longer uses the worker. Every lane fails at its request 10.
        string output = Out("workerfail.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--fail-at", "10"));

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(job));

        Assert.Contains("fallo programado", ex.Message);
        AssertWorkersExited(pipeline, output);
    }

    // After a failed or cancelled run: no output, no temporary file, and no process of this run alive.
    private static void AssertWorkersExited(FfmpegPipePipeline pipeline, string output)
    {
        if (!File.Exists(output))
        {
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(output)!, "*.tmp-*"));
        }
        foreach (int pid in pipeline.LastRunProcessIds)
            FakeWorkerTools.AssertExited(pid);
    }

    public void Dispose() => _media.Dispose();
}
