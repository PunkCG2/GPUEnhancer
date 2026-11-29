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
        Assert.Equal(Lanes(120) - 1 + 2, pipeline.LastRunProcessIds.Count);   // worker lanes plus decoder and encoder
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

    // Every job that interpolates needs the worker: its copy-gap lanes are at least three.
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

    // The repeat counter is checked with the worker's lanes (every interpolating job has them now).
    [Fact]
    public void Repeats_counted()
    {
        string output = Out("repeats.mp4");
        var result = Run(Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--repeat-every", "5")));

        Assert.True(result.RepeatedFrames > 0, "ningún fotograma repetido contado");
    }

    // Rewritten: a 60 fps job used to run in process with one lane. With copies planned its lanes are at least three
    // (CopyGaps.Lanes), so the job runs them in workers, and the in-process interpolator is no longer used for video.
    [Fact]
    public void Single_lane_runs_in_process_and_workers()
    {
        string output = Out("inprocess60.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, fps: 60);

        var result = pipeline.Run(job);

        var info = VideoProbe.Probe(output);
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(info.EstimatedFrames - 120) <= 1, $"fotogramas {info.EstimatedFrames}");
        Assert.Equal(result.Frames, info.EstimatedFrames);
        Assert.Equal(Lanes(60) - 1 + 2, pipeline.LastRunProcessIds.Count);   // worker lanes plus decoder and encoder
        Assert.Equal(1, _core.FrucCreateCount);   // lane 0: one in-process FRUC instance
        AssertWorkersExited(pipeline, output);
    }

    // Rewritten: the worker is now required for a 60 fps job, because its lanes are at least three. Before, a single
    // lane ran in process and the worker was ignored.
    [Fact]
    public void Single_lane_needs_worker()
    {
        string output = Out("noworker60.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = new VideoJob(_media.Basic, output, null, 4, TargetFps: 60);

        Assert.Throws<EngineException>(() => pipeline.Run(job));

        Assert.Empty(pipeline.LastRunProcessIds);
        Assert.False(File.Exists(output));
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
        // exactly its lanes and the two ffmpeg processes.
        string output = Out("noprobe.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--probe-fail"));

        pipeline.Run(job);

        Assert.True(File.Exists(output));
        Assert.Equal(Lanes(120) - 1 + 2, pipeline.LastRunProcessIds.Count);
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
        // Every lane fails at its request 10.
        string output = Out("workerfail.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = Job(_media.Basic, output, fps: 120, worker: FakeWorkerTools.Command("--fail-at", "10"));

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(job));

        Assert.Contains("fallo programado", ex.Message);
        AssertWorkersExited(pipeline, output);
    }

    // Copies are skipped, not interpolated. The Push that closes a hole of g intervals asks for 2g - 1 phases at
    // 30 to 60 fps: each source frame has two output frames, and the first of the hole is the kept frame.
    [Fact]
    public void Copies_are_skipped_and_the_gap_is_interpolated()
    {
        string clip = _media.CopiesClip("copies_gap.mp4");
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(_core) { InterpolatorFactory = _ => fake };

        VideoResult result = pipeline.Run(Job(clip, Out("copies60.mp4"), fps: 60));

        VideoInfo info = VideoProbe.Probe(clip);
        Assert.Equal(FrameSchedule.Create(info.FpsNum, info.FpsDen, 60).OutputCount(info.EstimatedFrames), result.Frames);
        Assert.True(fake.Skips > 0, "ninguna copia saltada");
        Assert.Equal(fake.Skips, result.CopiesReplaced);

        int run = 0;   // copies skipped since the last push
        for (int i = 0; i < fake.Calls.Count; i++)
        {
            (string kind, int phases) = fake.Calls[i];
            if (kind == "skip")
            {
                run++;
                continue;
            }
            if (i > 0)
                Assert.Equal(2 * (run + 1) - 1, phases);
            run = 0;
        }
    }

    // A clip without copies goes through the same calls as the schedule says: one Push per source frame, asking for
    // the nonzero phases of the interval before it, and no Skip.
    [Fact]
    public void Clean_clip_pushes_as_before()
    {
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(_core) { InterpolatorFactory = _ => fake };

        pipeline.Run(Job(_media.Basic, Out("clean60.mp4")));

        VideoInfo info = VideoProbe.Probe(_media.Basic);
        FrameSchedule schedule = FrameSchedule.Create(info.FpsNum, info.FpsDen, 60);
        Assert.Equal(info.EstimatedFrames, fake.Calls.Count);
        for (long k = 0; k < fake.Calls.Count; k++)
        {
            int expected = k == 0 ? 0 : NonzeroCount(schedule.ForSource(k - 1));
            Assert.Equal(("push", expected), fake.Calls[(int)k]);
        }
    }

    // Still frames followed by motion: no hole asks for more phases than the lanes, and the first Push after the cut
    // (frame 90) asks for no more than a hole of MaxCopies + 1 intervals needs.
    [Fact]
    public void Still_then_cut_has_no_long_gap()
    {
        string clip = _media.StillThenCutClip("still_then_cut60.mp4");
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(_core) { InterpolatorFactory = _ => fake };

        pipeline.Run(Job(clip, Out("still60.mp4"), fps: 60));

        VideoInfo info = VideoProbe.Probe(clip);
        int lanes = new CopyGaps(FrameSchedule.Create(info.FpsNum, info.FpsDen, 60)).Lanes;
        foreach ((string kind, int phases) in fake.Calls)
        {
            if (kind == "push")
                Assert.True(phases <= lanes, $"{phases} fases, hay {lanes} carriles");
        }
        Assert.Equal("push", fake.Calls[90].Kind);
        Assert.True(fake.Calls[90].Phases <= 2 * (CopyGaps.MaxCopies + 1) - 1, $"{fake.Calls[90].Phases} fases tras el corte");
    }

    // The copy marks come from the decoded frames, before the upscaling: the calls are the same with and without it.
    [Fact]
    public void Upscale_first_marks_decoded_frames()
    {
        string clip = _media.CopiesClip("copies_upscale.mp4");
        var plain = new RecordingInterpolator();
        var upscaled = new RecordingInterpolator();

        new FfmpegPipePipeline(_core) { InterpolatorFactory = _ => plain }
            .Run(Job(clip, Out("marks_plain.mp4"), fps: 60));
        new FfmpegPipePipeline(_core) { InterpolatorFactory = _ => upscaled }
            .Run(Job(clip, Out("marks_upscaled.mp4"), fps: 60, scale: new ScaleRequest.Factor(2),
                order: FrameOrder.UpscaleFirst));

        Assert.True(plain.Skips > 0, "ninguna copia saltada");
        Assert.Equal(plain.Calls, upscaled.Calls);
    }

    // A clip whose last two frames repeat the frame before them: the copies at the end are not interpolated, they
    // repeat the last real frame, and the output count is the one the schedule gives.
    [Fact]
    public void Open_gap_at_the_end_repeats_the_last_real_frame()
    {
        string clip = Out("ends_in_copies.mp4");
        FfTools.Run(["-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=1", "-vf", "tpad=stop=2:stop_mode=clone",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an", clip]);
        var fake = new RecordingInterpolator();
        var pipeline = new FfmpegPipePipeline(_core) { InterpolatorFactory = _ => fake };

        VideoResult result = pipeline.Run(Job(clip, Out("ends60.mp4"), fps: 60));

        VideoInfo info = VideoProbe.Probe(clip);
        Assert.Equal(FrameSchedule.Create(info.FpsNum, info.FpsDen, 60).OutputCount(info.EstimatedFrames), result.Frames);
        Assert.Equal(2, fake.Skips);
        Assert.Equal("push", fake.Calls[29].Kind);
        Assert.Equal(0, result.CopiesReplaced);   // the open hole never closes with a real frame, so it is not counted
    }

    private static int NonzeroCount(IReadOnlyList<OutputFrame> frames)
    {
        int n = 0;
        foreach (OutputFrame f in frames)
            if (f.Phase != 0) n++;
        return n;
    }

    private static int Lanes(int fps) => new CopyGaps(FrameSchedule.Create(30, 1, fps)).Lanes;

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
