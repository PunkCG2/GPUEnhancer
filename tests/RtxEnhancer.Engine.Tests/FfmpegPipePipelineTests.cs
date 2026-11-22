using System.Diagnostics;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class FfmpegPipePipelineTests : IDisposable
{
    private readonly VideoTestMedia _media = new();
    private readonly FakeCore _core = new();

    private VideoResult Run(VideoJob job, IProgress<VideoProgress>? progress = null,
        CancellationToken cancel = default) =>
        new FfmpegPipePipeline(_core).Run(job, progress, cancel);

    private string Out(string name, string? folder = null) => Path.Combine(folder ?? _media.Dir, name);

    [Fact]
    public void Anamorphic_source_at_2x_is_1708x960_with_square_pixels()
    {
        // Displayed 854x480 (stored 720x480 at 32:27), so 2x is 1708x960 with square pixels.
        string output = Out("anamorphic_2x.mp4");
        Run(new VideoJob(_media.Anamorphic, output, new ScaleRequest.Factor(2), 4));

        var info = VideoProbe.Probe(output);
        Assert.Equal((1708, 960), (info.Width, info.Height));
    }

    [Fact]
    public void Scales_2x()
    {
        string output = Out("basic_2x.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4));

        var info = VideoProbe.Probe(output);
        // The file is 4:2:0 as before, whatever format the encoder was fed.
        Assert.Equal("yuv420p", info.PixelFormat);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.Equal("hevc", info.VideoCodec);
        Assert.Equal((30, 1), (info.FpsNum, info.FpsDen));
        Assert.True(Math.Abs(result.Frames - 60) <= 1, $"fotogramas {result.Frames}");

        var input = VideoProbe.Probe(_media.Basic);
        Assert.True(Math.Abs((info.Duration - input.Duration).TotalSeconds) < 0.05,
            $"duracion salida {info.Duration} entrada {input.Duration}");
        Assert.True(info.HasAudio);
        Assert.Equal("aac", info.AudioCodec);
        Assert.False(result.AudioReencoded);
    }

    [Fact]
    public void H264()
    {
        string output = Out("basic_h264.mp4");
        Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Codec: VideoCodec.H264));

        Assert.Equal("h264", VideoProbe.Probe(output).VideoCodec);
    }

    [Theory]
    [InlineData("avi")]
    [InlineData("mkv")]
    [InlineData("flv")]
    public void Containers(string ext)
    {
        string input = ext switch
        {
            "avi" => _media.ClipAvi,
            "mkv" => _media.ClipMkv,
            _ => _media.ClipFlv,
        };
        string output = Out($"clip_{ext}_2x.mp4");

        Run(new VideoJob(input, output, new ScaleRequest.Factor(2), 4));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.True(info.HasAudio);
    }

    [Fact]
    public void Pcm_reencoded()
    {
        string output = Out("pcm_2x.mp4");
        var result = Run(new VideoJob(_media.PcmAvi, output, new ScaleRequest.Factor(2), 4));

        Assert.Equal("aac", VideoProbe.Probe(output).AudioCodec);
        Assert.True(result.AudioReencoded);
    }

    [Fact]
    public void Silent()
    {
        string output = Out("silent_2x.mp4");
        var result = Run(new VideoJob(_media.Silent, output, new ScaleRequest.Factor(2), 4));

        Assert.False(VideoProbe.Probe(output).HasAudio);
        Assert.False(result.AudioReencoded);
    }

    [Fact]
    public void Ntsc_kept()
    {
        string output = Out("ntsc_2x.mp4");
        Run(new VideoJob(_media.Ntsc, output, new ScaleRequest.Factor(2), 4));

        Assert.Equal("30000/1001", FfTools.FrameRates(output).Split(',')[0]);
    }

    [Fact]
    public void Vfr_normalized()
    {
        string output = Out("vfr_2x.mp4");
        var result = Run(new VideoJob(_media.Vfr, output, new ScaleRequest.Factor(2), 4));

        Assert.True(result.FrameRateNormalized);
        var input = VideoProbe.Probe(_media.Vfr);
        var info = VideoProbe.Probe(output);
        Assert.True(Math.Abs((info.Duration - input.Duration).TotalSeconds) < 0.1,
            $"duracion salida {info.Duration} entrada {input.Duration}");

        string[] rates = FfTools.FrameRates(output).Split(',');
        Assert.Equal(rates[1], rates[0]);
    }

    [Fact]
    public void Rotated()
    {
        string output = Out("rotated_2x.mp4");
        Run(new VideoJob(_media.Rotated, output, new ScaleRequest.Factor(2), 4));

        var info = VideoProbe.Probe(output);
        Assert.Equal((480, 640), (info.Width, info.Height));
        Assert.Equal(0, info.Rotation);
    }

    [Fact]
    public void Odd_size()
    {
        string output = Out("odd_2x.mp4");
        Run(new VideoJob(_media.Odd, output, new ScaleRequest.Factor(2), 4));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
    }

    [Fact]
    public void Even_exact()
    {
        string output = Out("exact.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Exact(801, 601), 4));

        Assert.Equal(0, result.Width % 2);
        Assert.Equal(0, result.Height % 2);
        var info = VideoProbe.Probe(output);
        Assert.Equal((800, 600), (info.Width, info.Height));
    }

    [Fact]
    public void Segment()
    {
        string output = Out("segment.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4,
            Start: TimeSpan.FromSeconds(0.5), Duration: TimeSpan.FromSeconds(1)));

        var info = VideoProbe.Probe(output);
        Assert.True(Math.Abs(info.Duration.TotalSeconds - 1.0) < 0.1, $"duracion {info.Duration}");
        Assert.True(Math.Abs(result.Frames - 30) <= 2, $"fotogramas {result.Frames}");
    }

    [Fact]
    public void Frame_order()
    {
        // Output frame k must be closer to input frame k than to input frame k+5.
        string output = Out("order_2x.mp4");
        Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4));

        const int w = 320, h = 240, frameBytes = w * h;
        byte[] input = FfTools.Run(["-i", _media.Basic, "-vf", "scale=320:240,format=gray",
            "-f", "rawvideo", "-pix_fmt", "gray", "-"]);
        byte[] decoded = FfTools.Run(["-i", output, "-vf", "scale=320:240,format=gray",
            "-f", "rawvideo", "-pix_fmt", "gray", "-"]);

        foreach (int k in new[] { 10, 30, 50 })
        {
            double same = MeanAbsDiff(decoded, k * frameBytes, input, k * frameBytes, frameBytes);
            double later = MeanAbsDiff(decoded, k * frameBytes, input, (k + 5) * frameBytes, frameBytes);
            Assert.True(same < later, $"fotograma {k}: diferencia con k {same:0.##}, con k+5 {later:0.##}");
        }
    }

    private static double MeanAbsDiff(byte[] a, int offA, byte[] b, int offB, int count)
    {
        long sum = 0;
        for (int i = 0; i < count; i++)
            sum += Math.Abs(a[offA + i] - b[offB + i]);
        return (double)sum / count;
    }

    [Fact]
    public void Colorspace_passed()
    {
        Run(new VideoJob(_media.Sd601, Out("sd601_2x.mp4"), new ScaleRequest.Factor(2), 4));
        var sd = Assert.Single(_core.CreateCalls);
        Assert.Equal(PixelFormat.Nv12, sd.Format);
        Assert.Equal(new ColorSpace(ColorMatrix.Bt601, false), sd.ColorSpace);

        var fullCore = new FakeCore();
        new FfmpegPipePipeline(fullCore).Run(
            new VideoJob(_media.Full, Out("full_2x.mp4"), new ScaleRequest.Factor(2), 4));
        Assert.True(Assert.Single(fullCore.CreateCalls).ColorSpace.FullRange);
    }

    [Fact]
    public void Colors_kept()
    {
        string output = Out("colors_2x.mp4");
        Run(new VideoJob(_media.Colors, output, new ScaleRequest.Factor(2), 4));

        var (r, g, b) = FfTools.MeanRgbOfFirstFrame(output);
        Assert.True(r > 200, $"R {r:0.#}");
        Assert.True(g < 40, $"G {g:0.#}");
        Assert.True(b < 40, $"B {b:0.#}");
    }

    [Fact]
    public void Progress()
    {
        var progress = new ListProgress();
        var result = Run(new VideoJob(_media.Basic, Out("progress_2x.mp4"), new ScaleRequest.Factor(2), 4),
            progress);

        Assert.NotEmpty(progress.Items);
        Assert.Equal(result.Frames, progress.Items[^1].FramesDone);
        for (int i = 1; i < progress.Items.Count; i++)
            Assert.True(progress.Items[i].FramesDone >= progress.Items[i - 1].FramesDone);
    }

    [Fact]
    public void Cancel_midway()
    {
        string output = Out("cancelled_2x.mp4");
        _core.FrameDelay = TimeSpan.FromMilliseconds(20);
        var pipeline = new FfmpegPipePipeline(_core);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));

        Assert.Throws<OperationCanceledException>(() =>
            pipeline.Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4), null, cts.Token));

        AssertNoLeftovers(output, pipeline);
    }

    [Fact]
    public void Core_failure()
    {
        string output = Out("failed_2x.mp4");
        _core.FailOnFrame = 10;
        var pipeline = new FfmpegPipePipeline(_core);

        Assert.Throws<EngineException>(() =>
            pipeline.Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4)));

        AssertNoLeftovers(output, pipeline);
    }

    [Fact]
    public void Bad_input()
    {
        string output = Out("bad_2x.mp4");
        var pipeline = new FfmpegPipePipeline(_core);

        Assert.Throws<EngineException>(() =>
            pipeline.Run(new VideoJob(_media.NotVideoText, output, new ScaleRequest.Factor(2), 4)));

        AssertNoLeftovers(output, pipeline);
    }

    [Fact]
    public void Rejects_same_path()
    {
        byte[] before = File.ReadAllBytes(_media.Basic);

        Assert.Throws<EngineException>(() =>
            Run(new VideoJob(_media.Basic, _media.Basic, new ScaleRequest.Factor(2), 4, Overwrite: true)));

        Assert.Equal(before, File.ReadAllBytes(_media.Basic));
    }

    [Fact]
    public void Rejects_existing()
    {
        string output = Out("exists.mp4");
        File.WriteAllBytes(output, [1, 2, 3]);

        Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4)));

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(output));
    }

    [Fact]
    public void Overwrite_true()
    {
        string output = Out("exists2.mp4");
        File.WriteAllBytes(output, [1, 2, 3]);

        Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Overwrite: true));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
    }

    [Fact]
    public void Codec_limit()
    {
        var core = new FakeCore(maxScale: 64f);
        string output = Out("limit.mp4");

        var ex = Assert.Throws<EngineException>(() =>
            new FfmpegPipePipeline(core).Run(new VideoJob(_media.Basic, output,
                new ScaleRequest.Exact(5000, 3750), 4, Codec: VideoCodec.H264)));

        Assert.Contains("HEVC", ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Av1_output_is_av1()
    {
        // No AV1 encoder on this machine: nothing to test, the probe says so before any encode.
        if (!EncoderProbe.Av1Available(Location())) return;

        string output = Out("basic_av1.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Codec: VideoCodec.Av1));

        Assert.Equal("av1", VideoProbe.Probe(output).VideoCodec);
        var hevc = Run(new VideoJob(_media.Basic, Out("basic_2x_hevc.mp4"), new ScaleRequest.Factor(2), 4));
        Assert.Equal(hevc.Frames, result.Frames);
    }

    [Fact]
    public void Audio_none_output_has_no_audio_stream()
    {
        string output = Out("basic_noaudio.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Audio: AudioMode.None));

        Assert.False(VideoProbe.Probe(output).HasAudio);
        Assert.False(result.AudioReencoded);
    }

    [Fact]
    public void Audio_aac_is_encoded_at_the_given_rate()
    {
        string output = Out("basic_aac128.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Audio: AudioMode.Aac,
            AudioBitrateKbps: 128));

        Assert.True(result.AudioReencoded);
        Assert.Equal("aac", VideoProbe.Probe(output).AudioCodec);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)]
    [InlineData(512)]
    public void Bitrate_outside_the_list_is_rejected(int kbps)
    {
        string output = Out("bitrate.mp4");

        var ex = Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output,
            new ScaleRequest.Factor(2), 4, Audio: AudioMode.Aac, AudioBitrateKbps: kbps)));

        Assert.Contains("96, 128, 160, 192, 256, 320", ex.Message);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(85)]
    [InlineData(110)]
    public void Encode_quality_outside_the_list_is_rejected(int quality)
    {
        string output = Out("quality.mp4");

        Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output,
            new ScaleRequest.Factor(2), 4, EncodeQuality: quality)));
        Assert.False(File.Exists(output));
    }

    private static string Model => GenerativeModelFiles.PreparedDirectory;

    [Fact]
    public void Mixed_video_has_the_same_frame_count_as_vsr()
    {
        var vsr = Run(new VideoJob(_media.Basic, Out("mix_vsr_2x.mp4"), new ScaleRequest.Factor(2), 4));
        string output = Out("mix_50_2x.mp4");
        var mixed = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4,
            Method: UpscaleMethod.Mixed, ModelDirectory: Model));

        Assert.Equal(vsr.Frames, mixed.Frames);
        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
    }

    [Fact]
    public void Mixed_video_with_intensity_55_is_rejected()
    {
        string output = Out("mix_55_2x.mp4");
        var pipeline = new FfmpegPipePipeline(_core);

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(new VideoJob(_media.Basic, output,
            new ScaleRequest.Factor(2), 4, Method: UpscaleMethod.Mixed, ModelDirectory: Model, MixIntensity: 55)));

        Assert.Equal(EngineText.Get("Err_MixIntensityRange"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Cancel_in_a_mixed_video_leaves_nothing()
    {
        string output = Out("mix_cancelled_2x.mp4");
        _core.FrameDelay = TimeSpan.FromMilliseconds(20);
        var pipeline = new FfmpegPipePipeline(_core);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));

        Assert.Throws<OperationCanceledException>(() =>
            pipeline.Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4,
                Method: UpscaleMethod.Mixed, ModelDirectory: Model), null, cts.Token));

        AssertNoLeftovers(output, pipeline);
    }

    [Fact]
    public void Writer_converts_every_frame_once()
    {
        string output = Out("hdr_fake_2x.mp4");
        var result = Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Hdr: new HdrSettings()));

        // One conversion per frame that reaches the encoder, at the output size, with the input's colour space.
        Assert.Equal(result.Frames, _core.HdrProcessCount);
        var call = Assert.Single(_core.HdrCreateCalls);
        Assert.Equal((640, 480), (call.Width, call.Height));
        Assert.Equal(VideoProbe.Probe(_media.Basic).ColorSpace, call.ColorSpace);
        Assert.Equal(new HdrSettings(), call.Settings);

        // The P010 frames went to the encoder as 10-bit.
        Assert.Equal("yuv420p10le", VideoProbe.Probe(output).PixelFormat);
    }

    [Fact]
    public void Hdr_failure_names_the_frame_and_leaves_nothing()
    {
        string output = Out("hdr_failed_2x.mp4");
        _core.HdrFailOnFrame = 10;
        var pipeline = new FfmpegPipePipeline(_core);

        var ex = Assert.Throws<EngineException>(() =>
            pipeline.Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Hdr: new HdrSettings())));

        Assert.StartsWith(EngineText.Format("Err_CoreFrame", 10), ex.Message);
        AssertNoLeftovers(output, pipeline);
    }

    [Fact]
    public void Cancel_during_hdr_leaves_nothing()
    {
        string output = Out("hdr_cancelled_2x.mp4");
        _core.HdrFrameDelay = TimeSpan.FromMilliseconds(20);
        var pipeline = new FfmpegPipePipeline(_core);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));

        Assert.Throws<OperationCanceledException>(() =>
            pipeline.Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Hdr: new HdrSettings()),
                null, cts.Token));

        AssertNoLeftovers(output, pipeline);
    }

    private static FfmpegLocation Location()
    {
        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");
        string folder = Path.GetDirectoryName(ffmpeg)!;
        return new FfmpegLocation(folder, ffmpeg, Path.Combine(folder, "ffprobe.exe"));
    }

    [Fact]
    public void Unicode_path()
    {
        string folder = Path.GetDirectoryName(_media.Unicode)!;
        string output = Path.Combine(folder, "vídeo año_2x.mp4");

        Run(new VideoJob(_media.Unicode, output, new ScaleRequest.Factor(2), 4));

        Assert.True(File.Exists(output));
        Assert.Equal((640, 480), (VideoProbe.Probe(output).Width, VideoProbe.Probe(output).Height));
    }

    [Fact]
    public void No_alloc_growth()
    {
        long baseline = 0;
        _core.FrameHook = index =>
        {
            if (index == 30) baseline = GC.GetTotalMemory(forceFullCollection: true);
        };

        Run(new VideoJob(_media.Long10s, Out("long_2x.mp4"), new ScaleRequest.Factor(2), 4));

        long end = GC.GetTotalMemory(forceFullCollection: true);
        Assert.True(end - baseline < 64L * 1024 * 1024, $"crecimiento {(end - baseline) / 1048576.0:0.#} MB");
    }

    private static SlowSection Sec(double from, double to, int factor) =>
        new(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to), factor);

    [Fact]
    public void Slow_job_without_worker_and_4x_fails_before_any_process()
    {
        string output = Out("slow4_noworker.mp4");
        var pipeline = new FfmpegPipePipeline(_core);
        var job = new VideoJob(_media.Basic, output, null, 4, Slow: [Sec(0.5, 1.0, 4)]);

        var ex = Assert.Throws<EngineException>(() => pipeline.Run(job));

        Assert.Equal(EngineText.Get("Err_FrucHelperMissing"), ex.Message);
        Assert.Empty(pipeline.LastRunProcessIds);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Slow_with_target_fps_refused()
    {
        string output = Out("slow_fps.mp4");
        var job = new VideoJob(_media.Basic, output, null, 4, TargetFps: 60, Slow: [Sec(0.5, 1.0, 2)]);

        var ex = Assert.Throws<EngineException>(() => Run(job));

        Assert.Equal(EngineText.Get("Err_SlowWithFps"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Trim_only_job_is_valid()
    {
        string output = Out("trim_only.mp4");

        var result = Run(new VideoJob(_media.Basic, output, null, 4,
            Start: TimeSpan.FromSeconds(0.5), Duration: TimeSpan.FromSeconds(1)));

        Assert.True(File.Exists(output));
        Assert.True(Math.Abs(result.Frames - 30) <= 1, $"fotogramas {result.Frames}");
    }

    [Fact]
    public void Crop_odd_refused()
    {
        string output = Out("crop_odd.mp4");

        var ex = Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output, null, 4,
            Crop: new CropRect(1, 0, 160, 128))));

        Assert.Equal(EngineText.Get("Err_CropRange"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(0, 0, 384, 240)]   // wider than the picture
    [InlineData(0, 0, 62, 62)]     // below 64 pixels
    public void Crop_out_of_range_refused(int x, int y, int width, int height)
    {
        string output = Out("crop_bad.mp4");

        var ex = Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output, null, 4,
            Crop: new CropRect(x, y, width, height))));

        Assert.Equal(EngineText.Get("Err_CropRange"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(-10)]
    [InlineData(55)]
    [InlineData(210)]
    public void Volume_out_of_range_refused(int volume)
    {
        string output = Out("volume_bad.mp4");

        var ex = Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output, null, 4,
            Volume: volume)));

        Assert.Equal(EngineText.Get("Err_VolumeRange"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Slow_section_outside_the_segment_refused()
    {
        // Segment from 0.5 s to 1.5 s; the section starts before it.
        string output = Out("slow_outside.mp4");
        var job = new VideoJob(_media.Basic, output, null, 4, Start: TimeSpan.FromSeconds(0.5),
            Duration: TimeSpan.FromSeconds(1), Slow: [Sec(0.2, 1.0, 2)]);

        var ex = Assert.Throws<EngineException>(() => Run(job));

        Assert.Equal(EngineText.Get("Err_SlowOutsideSegment"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Cancel_during_4x_leaves_no_process_or_file()
    {
        string output = Out("slow_cancelled.mp4");
        _core.FrameDelay = TimeSpan.FromMilliseconds(20);
        var pipeline = new FfmpegPipePipeline(_core);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromMilliseconds(300));
        var job = new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4,
            Worker: FakeWorkerTools.Command(), Slow: [Sec(0.2, 1.2, 4)]);

        Assert.Throws<OperationCanceledException>(() => pipeline.Run(job, null, cts.Token));

        AssertNoLeftovers(output, pipeline);
    }

    // After a failed or cancelled run: no output, no temporary file, and no ffmpeg process of this run alive.
    private void AssertNoLeftovers(string output, FfmpegPipePipeline pipeline)
    {
        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(output)!, "*.tmp-*"));
        foreach (int pid in pipeline.LastRunProcessIds)
            AssertExited(pid);
    }

    private static void AssertExited(int pid)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited) return;
            }
            catch (ArgumentException)
            {
                return;   // no such process: exited
            }
            Thread.Sleep(100);
        }
        Assert.Fail($"El proceso ffmpeg {pid} sigue vivo.");
    }

    private sealed class ListProgress : IProgress<VideoProgress>
    {
        public List<VideoProgress> Items { get; } = new();

        public void Report(VideoProgress value) => Items.Add(value);
    }

    public void Dispose() => _media.Dispose();
}
