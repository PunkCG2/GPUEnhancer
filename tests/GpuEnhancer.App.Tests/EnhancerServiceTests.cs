using GpuEnhancer.App.Services;
using Engine = GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.App.Tests;

// Real engine, real GPU, generated media. Tests run one after another (see AssemblyInfo.cs).
public sealed class EnhancerServiceTests
{
    private static readonly ScaleChoice TwoX = new(ScaleKind.Factor, 2);
    private static readonly ScaleChoice NoScale = new(ScaleKind.None);

    private static JobRequest Request(MediaInfo media, string output, ScaleChoice scale, int? fps = null,
        CodecChoice codec = CodecChoice.Hevc, ImageFormatChoice format = ImageFormatChoice.Same, bool overwrite = false,
        MethodChoice method = MethodChoice.Vsr, int encodeQuality = 80, bool lossless = false,
        AudioChoice audio = AudioChoice.Original, int audioBitrate = 192, int mixIntensity = 50, HdrChoice? hdr = null) =>
        new(media, output, scale, 3, format, 92, codec, fps, overwrite, method, encodeQuality, lossless, audio, audioBitrate,
            mixIntensity, hdr);

    private static MediaInfo Video(int width, int height, double fps, TimeSpan duration) =>
        new(MediaKind.Video, @"C:\x\video.mp4", width, height, 1_000_000, "H.264", false, fps, false, duration,
            (long)(fps * duration.TotalSeconds), "aac");

    private static MediaInfo Image(int width, int height) =>
        new(MediaKind.Image, @"C:\x\foto.png", width, height, 1_000_000, "PNG", false, 0, false, TimeSpan.Zero, 1, null);

    // ---------- Edit (no GPU: the request is mapped to the job, then nothing runs) ----------

    [Fact]
    public void Edit_request_maps_to_job()
    {
        MediaInfo media = Video(1920, 1080, 30, TimeSpan.FromSeconds(20));
        var slow = new List<(TimeSpan Start, TimeSpan End, int Factor, bool CpuFrames)>
        {
            (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), 4, false),
            (TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(9), 2, true),
        };
        var request = new EditRequest(media, @"C:\x\out.mp4", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15), slow,
            SlowAudioChoice.Stretch, (8, 4, 1280, 720), 150, CodecChoice.H264, 70, AudioChoice.Aac, 256, true);
        var worker = new Engine.WorkerCommand(@"C:\x\GpuEnhancer.exe", []);

        Engine.VideoJob job = EnhancerService.ToEditJob(request, worker);

        Assert.Equal(media.Path, job.InputPath);
        Assert.Equal(@"C:\x\out.mp4", job.OutputPath);
        Assert.Null(job.Scale);
        Assert.Null(job.TargetFps);
        Assert.Equal(TimeSpan.FromSeconds(1), job.Start);
        Assert.Equal(TimeSpan.FromSeconds(15), job.Duration);
        Assert.Equal(new Engine.CropRect(8, 4, 1280, 720), job.Crop);
        Assert.Equal(150, job.Volume);
        Assert.Equal(Engine.SlowAudio.Stretch, job.SlowAudio);
        Assert.Equal(Engine.VideoCodec.H264, job.Codec);
        Assert.Equal(70, job.EncodeQuality);
        Assert.Equal(Engine.AudioMode.Aac, job.Audio);
        Assert.Equal(256, job.AudioBitrateKbps);
        Assert.True(job.Overwrite);
        Assert.Equal(
            new List<Engine.SlowSection>
            {
                new(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), 4, Engine.SlowFrames.Fruc),
                new(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(9), 2, Engine.SlowFrames.Ffmpeg),
            },
            job.Slow);
        Assert.Same(worker, job.Worker);
    }

    [Fact]
    public void Edit_without_slow_sections_has_no_slow_list_and_no_crop()
    {
        MediaInfo media = Video(1280, 720, 25, TimeSpan.FromSeconds(10));
        var request = new EditRequest(media, @"C:\x\out.mp4", TimeSpan.Zero, TimeSpan.FromSeconds(10),
            [], SlowAudioChoice.Silence, null, 100, CodecChoice.Hevc, 80, AudioChoice.Original, 192, false);

        Engine.VideoJob job = EnhancerService.ToEditJob(request, null);

        Assert.Null(job.Slow);
        Assert.Null(job.Crop);
        Assert.Null(job.Worker);
        Assert.Equal(Engine.SlowAudio.Silence, job.SlowAudio);
        Assert.False(job.Overwrite);
    }

    [Fact]
    public void Suggest_edit_path_is_stem_edit_mp4_next_to_source()
    {
        var service = new EnhancerService(AppContext.BaseDirectory, Path.Combine(Path.GetTempPath(), "RtxEditNaming"));
        string folder = Path.Combine(Path.GetTempPath(), "RtxEditNaming");

        string path = service.SuggestEditPath(Path.Combine(folder, "clip.mp4"));

        Assert.Equal(Path.Combine(folder, "clip_edit.mp4"), path);
    }

    // ---------- Startup ----------

    [Fact]
    public async Task Initialize()
    {
        var service = await SharedService.GetAsync();
        StartupInfo info = await service.InitializeAsync(CancellationToken.None);

        Assert.True(info.VsrAvailable, info.VsrReason);
        Assert.True(info.FrucAvailable, info.FrucReason);
        Assert.False(string.IsNullOrWhiteSpace(info.GpuName));
        Assert.True(info.MaxScale >= 4);
    }

    // ---------- Probe ----------

    [Fact]
    public async Task Probe_image()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();

        MediaInfo png = await service.ProbeAsync(media.Photo, CancellationToken.None);
        MediaInfo alpha = await service.ProbeAsync(media.Alpha, CancellationToken.None);
        MediaInfo jpg = await service.ProbeAsync(media.Jpeg, CancellationToken.None);

        Assert.Equal(MediaKind.Image, png.Kind);
        Assert.Equal(640, png.Width);
        Assert.Equal(360, png.Height);
        Assert.Equal("PNG", png.FormatName);
        Assert.False(png.HasAlpha);
        Assert.True(alpha.HasAlpha);
        Assert.Equal("JPG", jpg.FormatName);
    }

    [Fact]
    public async Task Probe_video()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();

        MediaInfo info = await service.ProbeAsync(media.Basic, CancellationToken.None);

        Assert.Equal(MediaKind.Video, info.Kind);
        Assert.Equal(320, info.Width);
        Assert.Equal(240, info.Height);
        Assert.Equal(30, info.Fps, precision: 3);
        Assert.False(info.IsVariableFps);
        Assert.InRange(info.Duration.TotalSeconds, 1.9, 2.1);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal("H.264", info.FormatName);
    }

    [Fact]
    public async Task Probe_bad()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();

        await Assert.ThrowsAsync<ServiceException>(() => service.ProbeAsync(media.NotMedia, CancellationToken.None));
    }

    // ---------- Rules ----------

    [Fact]
    public async Task ComputeSize_rules()
    {
        var service = await SharedService.GetAsync();

        Assert.Equal((1280, 720), service.ComputeSize(Image(640, 360), TwoX, MethodChoice.Vsr));
        Assert.Equal((1000, 562), service.ComputeSize(Video(640, 360, 30, TimeSpan.FromSeconds(2)),
            new ScaleChoice(ScaleKind.Exact, 1, 1000, 1000), MethodChoice.Vsr));
        // A box that would shrink the source is refused (1920x1080 into 1000x1000).
        Assert.Throws<ServiceException>(() => service.ComputeSize(Video(1920, 1080, 30, TimeSpan.FromSeconds(2)),
            new ScaleChoice(ScaleKind.Exact, 1, 1000, 1000), MethodChoice.Vsr));
        Assert.Equal((1920, 1080), service.ComputeSize(Video(1920, 1080, 30, TimeSpan.FromSeconds(2)), NoScale, MethodChoice.Vsr));
        Assert.Throws<ServiceException>(() => service.ComputeSize(Image(640, 360), new ScaleChoice(ScaleKind.Factor, 5), MethodChoice.Vsr));

        // Generative: 4x at most, and an input of at most 2048 px per side.
        Assert.Equal((2560, 1440), service.ComputeSize(Image(640, 360), new ScaleChoice(ScaleKind.Factor, 4), MethodChoice.Generative));
        Assert.Throws<ServiceException>(() => service.ComputeSize(Image(640, 360), new ScaleChoice(ScaleKind.Factor, 4.5), MethodChoice.Generative));
        ServiceException tooWide = Assert.Throws<ServiceException>(() =>
            service.ComputeSize(Image(2049, 100), TwoX, MethodChoice.Generative));
        Assert.Equal("El escalado generativo admite entradas de hasta 2048 píxeles por lado.", tooWide.Message);
    }

    // Mixed uses the generative model too: the same input limit, and the smaller limits of the two methods.
    [Fact]
    public async Task ComputeSize_mixed_rejects_input_over_2048()
    {
        var service = await SharedService.GetAsync();

        Assert.Equal((2560, 1440), service.ComputeSize(Image(640, 360), new ScaleChoice(ScaleKind.Factor, 4), MethodChoice.Mixed));
        Assert.Throws<ServiceException>(() => service.ComputeSize(Image(640, 360), new ScaleChoice(ScaleKind.Factor, 4.5), MethodChoice.Mixed));
        ServiceException tooWide = Assert.Throws<ServiceException>(() =>
            service.ComputeSize(Image(2049, 100), TwoX, MethodChoice.Mixed));
        Assert.Equal("El escalado generativo admite entradas de hasta 2048 píxeles por lado.", tooWide.Message);
    }

    [Fact]
    public async Task DescribeTargetFps_rules()
    {
        var service = await SharedService.GetAsync();

        Assert.Equal("60", service.DescribeTargetFps(Video(640, 360, 30, TimeSpan.FromSeconds(2)), 60));
        Assert.Equal("59.94", service.DescribeTargetFps(Video(640, 360, 30000.0 / 1001, TimeSpan.FromSeconds(2)), 60));
        Assert.Throws<ServiceException>(() => service.DescribeTargetFps(Video(640, 360, 60, TimeSpan.FromSeconds(1)), 60));
    }

    [Fact]
    public async Task Suggest_unique()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        var request = Request(photo, string.Empty, TwoX, format: ImageFormatChoice.Png);

        // The service suggests the bare name; the planner makes it unique inside the batch folder.
        string name = service.SuggestOutputName(request);
        Assert.Equal("foto_2x.png", name);

        var planner = new OutputPlannerAdapter();
        string batch = Path.Combine(media.Dir, "lote");
        string first = planner.Resolve(batch, MediaKind.Image, name, [], [media.Photo]);
        Assert.Equal(Path.Combine(batch, "Img", "foto_2x.png"), first);

        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        File.WriteAllBytes(first, []);
        string second = planner.Resolve(batch, MediaKind.Image, name, [], [media.Photo]);
        Assert.Equal(Path.Combine(batch, "Img", "foto_2x (2).png"), second);
    }

    [Fact]
    public async Task Suggested_name_ends_in_hdr()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);

        Assert.Equal("basic_2x_hdr.mp4", service.SuggestOutputName(Request(basic, string.Empty, TwoX, hdr: new HdrChoice())));
        Assert.Equal("basic_hdr.mp4", service.SuggestOutputName(Request(basic, string.Empty, NoScale, hdr: new HdrChoice())));
    }

    // ---------- Processing ----------

    // HDR is the last step of the job: the file is 10-bit. The preview never carries HDR, so it is not 10-bit.
    [Fact]
    public async Task Hdr_job_writes_hdr_and_its_preview_is_sdr()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        StartupInfo info = await service.InitializeAsync(CancellationToken.None);
        if (!info.HdrAvailable) return;
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);
        string output = Path.Combine(media.Dir, "hdr_2x_servicio.mp4");

        await service.ProcessAsync(Request(basic, output, TwoX, hdr: new HdrChoice()), new Progress<ProgressInfo>(),
            CancellationToken.None);

        Assert.Equal("yuv420p10le", Engine.VideoProbe.Probe(output).PixelFormat);
        PreviewResult preview = await service.PreviewAsync(Request(basic, string.Empty, TwoX, hdr: new HdrChoice()),
            TimeSpan.Zero, CancellationToken.None);
        Engine.VideoInfo processed = Engine.VideoProbe.Probe(preview.ProcessedPath);
        Assert.Equal("h264", processed.VideoCodec);
        Assert.NotEqual("yuv420p10le", processed.PixelFormat);
    }

    // HDR without scale and without target fps: the frames are converted at their own size and rate.
    [Fact]
    public async Task Hdr_alone_without_scale_or_fps_runs()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        StartupInfo info = await service.InitializeAsync(CancellationToken.None);
        if (!info.HdrAvailable) return;
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);
        string output = Path.Combine(media.Dir, "hdr_solo.mp4");

        ProcessResult result = await service.ProcessAsync(Request(basic, output, NoScale, hdr: new HdrChoice()),
            new Progress<ProgressInfo>(), CancellationToken.None);

        Assert.Equal((320, 240), (result.Width, result.Height));
        Assert.Equal("yuv420p10le", Engine.VideoProbe.Probe(output).PixelFormat);
    }

    [Fact]
    public async Task Process_image()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        string output = Path.Combine(media.Dir, "salida.png");

        ProcessResult result = await service.ProcessAsync(Request(photo, output, TwoX, format: ImageFormatChoice.Png),
            new Progress<ProgressInfo>(), CancellationToken.None);

        Assert.Equal(output, result.OutputPath);
        Assert.Equal((1280, 720), (result.Width, result.Height));
        MediaInfo written = await service.ProbeAsync(output, CancellationToken.None);
        Assert.Equal((1280, 720), (written.Width, written.Height));
    }

    [Fact]
    public async Task Pictures_processed_at_once_all_finish_with_the_right_result()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        Assert.InRange(service.MaxParallelImages, 1, 8);
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        MediaInfo alpha = await service.ProbeAsync(media.Alpha, CancellationToken.None);
        MediaInfo jpeg = await service.ProbeAsync(media.Jpeg, CancellationToken.None);

        // More calls than slots, two methods mixed, all started together.
        var jobs = new List<(Task<ProcessResult> Task, string Output, MediaInfo Source)>();
        for (int i = 0; i < 12; i++)
        {
            MediaInfo source = (i % 3) switch { 0 => photo, 1 => alpha, _ => jpeg };
            string output = Path.Combine(media.Dir, $"lote{i}.png");
            MethodChoice method = i % 4 == 3 ? MethodChoice.Generative : MethodChoice.Vsr;
            jobs.Add((service.ProcessAsync(Request(source, output, TwoX, format: ImageFormatChoice.Png, method: method),
                new Progress<ProgressInfo>(), CancellationToken.None), output, source));
        }
        await Task.WhenAll(jobs.Select(j => j.Task));

        foreach ((Task<ProcessResult> task, string output, MediaInfo source) in jobs)
        {
            ProcessResult result = await task;
            Assert.Equal(output, result.OutputPath);
            MediaInfo written = await service.ProbeAsync(output, CancellationToken.None);
            Assert.Equal((result.Width, result.Height), (written.Width, written.Height));
            Assert.Equal((2 * source.Width, 2 * source.Height), (written.Width, written.Height));
        }
        Assert.Empty(Directory.GetFiles(media.Dir, "*.tmp-*"));
    }

    [Fact]
    public async Task Pictures_at_once_give_the_same_file_as_one_alone()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        string alone = Path.Combine(media.Dir, "sola.png");
        await service.ProcessAsync(Request(photo, alone, TwoX, format: ImageFormatChoice.Png),
            new Progress<ProgressInfo>(), CancellationToken.None);

        string[] outputs = Enumerable.Range(0, 6).Select(i => Path.Combine(media.Dir, $"junta{i}.png")).ToArray();
        await Task.WhenAll(outputs.Select(output => service.ProcessAsync(
            Request(photo, output, TwoX, format: ImageFormatChoice.Png), new Progress<ProgressInfo>(), CancellationToken.None)));

        byte[] expected = File.ReadAllBytes(alone);
        Assert.All(outputs, output => Assert.Equal(expected, File.ReadAllBytes(output)));
    }

    [Fact]
    public async Task Cancelling_pictures_at_once_leaves_no_file()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        using var cancel = new CancellationTokenSource();

        Task<ProcessResult>[] jobs = Enumerable.Range(0, 10).Select(i => service.ProcessAsync(
            Request(photo, Path.Combine(media.Dir, $"cancelada{i}.png"), TwoX, format: ImageFormatChoice.Png),
            new Progress<ProgressInfo>(), cancel.Token)).ToArray();
        cancel.Cancel();
        try
        {
            await Task.WhenAll(jobs);
        }
        catch (OperationCanceledException)
        {
            // Expected for the ones that had not finished.
        }

        // Each one either finished (its file is complete) or was cancelled (nothing of it is left).
        for (int i = 0; i < jobs.Length; i++)
        {
            string output = Path.Combine(media.Dir, $"cancelada{i}.png");
            Assert.Equal(jobs[i].IsCompletedSuccessfully, File.Exists(output));
        }
        Assert.Empty(Directory.GetFiles(media.Dir, "*.tmp-*"));
        // The service still works afterwards.
        string after = Path.Combine(media.Dir, "despues.png");
        await service.ProcessAsync(Request(photo, after, TwoX, format: ImageFormatChoice.Png),
            new Progress<ProgressInfo>(), CancellationToken.None);
        Assert.True(File.Exists(after));
    }

    [Theory]
    [InlineData(640, 360, 1)]
    [InlineData(5656, 5656, 1)]     // 32 megapixels: still one slot
    [InlineData(5700, 5700, 2)]
    [InlineData(8192, 8192, 3)]     // the largest result: 67 megapixels
    public void A_picture_takes_one_slot_per_32_megapixels_of_result(int width, int height, int slots)
    {
        Assert.Equal(slots, EnhancerService.SlotsFor(width, height));
    }

    [Fact]
    public async Task Process_video_fps()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo smooth = await service.ProbeAsync(media.Smooth, CancellationToken.None);
        string output = Path.Combine(media.Dir, "salida60.mp4");

        ProcessResult result = await service.ProcessAsync(
            Request(smooth, output, NoScale, fps: 60),
            new Progress<ProgressInfo>(), CancellationToken.None);

        Engine.VideoInfo info = Engine.VideoProbe.Probe(output);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
        Assert.True(result.InterpolatedFrames > 0, "No se interpolaron fotogramas.");
        Assert.Equal(640, info.Width);
    }

    [Fact]
    public async Task Aac_128_output_has_aac_audio()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);
        string output = Path.Combine(media.Dir, "aac128.mp4");

        await service.ProcessAsync(Request(basic, output, TwoX, audio: AudioChoice.Aac, audioBitrate: 128),
            new Progress<ProgressInfo>(), CancellationToken.None);

        Engine.VideoInfo info = Engine.VideoProbe.Probe(output);
        Assert.True(info.HasAudio);
        Assert.Equal("aac", info.AudioCodec);
    }

    [Fact]
    public async Task Audio_none_output_has_no_audio()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);
        string output = Path.Combine(media.Dir, "sinaudio.mp4");

        await service.ProcessAsync(Request(basic, output, TwoX, audio: AudioChoice.None),
            new Progress<ProgressInfo>(), CancellationToken.None);

        Assert.False(Engine.VideoProbe.Probe(output).HasAudio);
    }

    [Fact]
    public async Task Lossless_webp_is_larger_than_quality_90_webp_and_reads_back()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        string lossy = Path.Combine(media.Dir, "lossy.webp");
        string lossless = Path.Combine(media.Dir, "lossless.webp");

        // Compression 90 is the lossy WebP quality; Lossless ignores it.
        await service.ProcessAsync(new JobRequest(photo, lossy, TwoX, 3, ImageFormatChoice.WebP, 90,
                CodecChoice.Hevc, null, true),
            new Progress<ProgressInfo>(), CancellationToken.None);
        await service.ProcessAsync(Request(photo, lossless, TwoX, format: ImageFormatChoice.WebP, lossless: true),
            new Progress<ProgressInfo>(), CancellationToken.None);

        Assert.True(new FileInfo(lossless).Length > new FileInfo(lossy).Length,
            $"Sin pérdida: {new FileInfo(lossless).Length} bytes; con calidad 90: {new FileInfo(lossy).Length} bytes.");
        MediaInfo written = await service.ProbeAsync(lossless, CancellationToken.None);
        Assert.Equal("WebP", written.FormatName);
        Assert.Equal((1280, 720), (written.Width, written.Height));
    }

    // ---------- Frame extraction ----------

    [Fact]
    public async Task Cancelled_frame_extraction_leaves_no_png()
    {
        using var media = new AppMedia();
        string root = Path.Combine(Path.GetTempPath(), "gpuenh-frame-" + Guid.NewGuid().ToString("N"));
        await using var service = new EnhancerService(TestTools.AppDirectory, root);

        // Cancelled before ffmpeg starts, and while it runs.
        foreach (int delayMs in new[] { 0, 1, 5, 20 })
        {
            using var cts = new CancellationTokenSource();
            Task<string> extraction = service.ExtractFrameAsync(media.Long, TimeSpan.FromSeconds(30), cts.Token);
            if (delayMs > 0)
            {
                await Task.Delay(delayMs);
            }
            cts.Cancel();
            try
            {
                // Finished before the cancel: the PNG is not what this test checks.
                File.Delete(await extraction);
            }
            catch (OperationCanceledException)
            {
            }
        }

        Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
    }

    // ---------- Preview ----------

    [Fact]
    public async Task Preview_image()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(Request(photo, string.Empty, TwoX), TimeSpan.Zero,
            CancellationToken.None);

        Assert.False(preview.IsVideo);
        Assert.Equal(media.Photo, preview.OriginalPath);
        Assert.Equal(".png", Path.GetExtension(preview.ProcessedPath));
        MediaInfo processed = await service.ProbeAsync(preview.ProcessedPath, CancellationToken.None);
        Assert.Equal((1280, 720), (processed.Width, processed.Height));
    }

    [Fact]
    public async Task Preview_video()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo longClip = await service.ProbeAsync(media.Long, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(Request(longClip, string.Empty, TwoX), TimeSpan.FromSeconds(20),
            CancellationToken.None);

        // 60 s: 15 % is 9 s, so the 5 s default applies.
        Assert.True(preview.IsVideo);
        Assert.InRange(preview.Length.TotalSeconds, 4.8, 5.2);
        AssertPreviewFiles(preview, expectedLength: 5.0);

        // One clip with both halves: the original on the left, the result on the right, same height.
        Assert.NotNull(preview.SideBySidePath);
        Assert.True(File.Exists(preview.SideBySidePath));
        MediaInfo processed = await service.ProbeAsync(preview.ProcessedPath, CancellationToken.None);
        MediaInfo sideBySide = await service.ProbeAsync(preview.SideBySidePath, CancellationToken.None);
        Assert.Equal(2 * processed.Width, sideBySide.Width);
        Assert.Equal(processed.Height, sideBySide.Height);
    }

    [Fact]
    public async Task Probe_reports_interlaced_and_the_display_size()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();

        MediaInfo info = await service.ProbeAsync(media.InterlacedAnamorphic, CancellationToken.None);
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);

        Assert.True(info.IsInterlaced);
        Assert.Equal((854, 480), (info.Width, info.Height));
        Assert.False(basic.IsInterlaced);
    }

    [Fact]
    public async Task Preview_of_an_interlaced_anamorphic_source_runs_and_both_halves_have_the_same_size()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo info = await service.ProbeAsync(media.InterlacedAnamorphic, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(Request(info, string.Empty, TwoX), TimeSpan.Zero,
            CancellationToken.None);

        Assert.True(preview.IsVideo);
        Assert.NotNull(preview.SideBySidePath);
        MediaInfo processed = await service.ProbeAsync(preview.ProcessedPath, CancellationToken.None);
        MediaInfo sideBySide = await service.ProbeAsync(preview.SideBySidePath, CancellationToken.None);
        Assert.Equal((1708, 960), (processed.Width, processed.Height));
        Assert.Equal(2 * processed.Width, sideBySide.Width);
        Assert.Equal(processed.Height, sideBySide.Height);
    }

    // A 2 s video gives a 0.3 s preview. The Windows player cannot loop a clip that short (it plays once and
    // stops), so the side-by-side clip repeats the preview until it lasts long enough.
    [Fact]
    public async Task Preview_of_a_very_short_video_gives_a_clip_the_player_can_loop()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(Request(basic, string.Empty, TwoX), TimeSpan.Zero,
            CancellationToken.None);

        Assert.InRange(preview.Length.TotalSeconds, 0.25, 0.35);
        Assert.NotNull(preview.SideBySidePath);
        MediaInfo sideBySide = await service.ProbeAsync(preview.SideBySidePath, CancellationToken.None);
        Assert.InRange(sideBySide.Duration.TotalSeconds, 1.4, 1.7);
    }

    [Fact]
    public async Task Preview_image_generative()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(
            Request(photo, string.Empty, TwoX, method: MethodChoice.Generative), TimeSpan.Zero, CancellationToken.None);

        Assert.True(File.Exists(preview.ProcessedPath));
        MediaInfo processed = await service.ProbeAsync(preview.ProcessedPath, CancellationToken.None);
        Assert.Equal((1280, 720), (processed.Width, processed.Height));
    }

    [Fact]
    public async Task Preview_video_generative()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(
            Request(basic, string.Empty, TwoX, method: MethodChoice.Generative), TimeSpan.Zero, CancellationToken.None);

        Assert.NotNull(preview.SideBySidePath);
        Assert.True(File.Exists(preview.SideBySidePath));
        MediaInfo processed = await service.ProbeAsync(preview.ProcessedPath, CancellationToken.None);
        Assert.Equal((640, 480), (processed.Width, processed.Height));
        MediaInfo sideBySide = await service.ProbeAsync(preview.SideBySidePath, CancellationToken.None);
        Assert.Equal(2 * processed.Width, sideBySide.Width);
    }

    // The mixed method through the real jobs (a picture and a video) and through the previews of both.
    [Fact]
    public async Task Mixed_job_and_mixed_preview_run()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);

        string output = Path.Combine(media.Dir, "mixto.png");
        ProcessResult picture = await service.ProcessAsync(
            Request(photo, output, TwoX, format: ImageFormatChoice.Png, method: MethodChoice.Mixed, mixIntensity: 30),
            new Progress<ProgressInfo>(), CancellationToken.None);
        Assert.Equal(output, picture.OutputPath);
        Assert.Equal((1280, 720), (picture.Width, picture.Height));

        string video = Path.Combine(media.Dir, "mixto.mp4");
        ProcessResult clip = await service.ProcessAsync(
            Request(basic, video, TwoX, method: MethodChoice.Mixed, mixIntensity: 70),
            new Progress<ProgressInfo>(), CancellationToken.None);
        Assert.Equal((640, 480), (clip.Width, clip.Height));
        MediaInfo written = await service.ProbeAsync(video, CancellationToken.None);
        Assert.Equal((640, 480), (written.Width, written.Height));

        PreviewResult imagePreview = await service.PreviewAsync(
            Request(photo, string.Empty, TwoX, method: MethodChoice.Mixed, mixIntensity: 30), TimeSpan.Zero, CancellationToken.None);
        Assert.True(File.Exists(imagePreview.ProcessedPath));
        MediaInfo processed = await service.ProbeAsync(imagePreview.ProcessedPath, CancellationToken.None);
        Assert.Equal((1280, 720), (processed.Width, processed.Height));

        PreviewResult videoPreview = await service.PreviewAsync(
            Request(basic, string.Empty, TwoX, method: MethodChoice.Mixed, mixIntensity: 50), TimeSpan.Zero, CancellationToken.None);
        Assert.NotNull(videoPreview.SideBySidePath);
        Assert.True(File.Exists(videoPreview.SideBySidePath));
        MediaInfo previewProcessed = await service.ProbeAsync(videoPreview.ProcessedPath, CancellationToken.None);
        Assert.Equal((640, 480), (previewProcessed.Width, previewProcessed.Height));
    }

    // NGX (VSR) and DirectML (generative) live in one process: each one must keep working after the other ran.
    [Fact]
    public async Task Vsr_then_generative_then_vsr_in_one_process()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo photo = await service.ProbeAsync(media.Photo, CancellationToken.None);

        PreviewResult first = await service.PreviewAsync(Request(photo, string.Empty, TwoX), TimeSpan.Zero, CancellationToken.None);
        PreviewResult generative = await service.PreviewAsync(
            Request(photo, string.Empty, TwoX, method: MethodChoice.Generative), TimeSpan.Zero, CancellationToken.None);
        PreviewResult again = await service.PreviewAsync(Request(photo, string.Empty, TwoX), TimeSpan.Zero, CancellationToken.None);

        foreach (PreviewResult preview in new[] { first, generative, again })
        {
            MediaInfo processed = await service.ProbeAsync(preview.ProcessedPath, CancellationToken.None);
            Assert.Equal((1280, 720), (processed.Width, processed.Height));
        }
    }

    [Fact]
    public async Task Preview_15_percent()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo ten = await service.ProbeAsync(media.Ten, CancellationToken.None);

        PreviewResult preview = await service.PreviewAsync(Request(ten, string.Empty, TwoX), TimeSpan.Zero,
            CancellationToken.None);

        AssertPreviewFiles(preview, expectedLength: 1.5);
    }

    [Fact]
    public async Task Preview_is_the_same_with_any_export_option()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);

        PreviewResult low = await service.PreviewAsync(
            Request(basic, string.Empty, TwoX, encodeQuality: 10, audio: AudioChoice.Aac, audioBitrate: 320),
            TimeSpan.Zero, CancellationToken.None);
        PreviewResult high = await service.PreviewAsync(
            Request(basic, string.Empty, TwoX, encodeQuality: 100, audio: AudioChoice.None),
            TimeSpan.Zero, CancellationToken.None);

        Engine.VideoInfo lowInfo = Engine.VideoProbe.Probe(low.ProcessedPath);
        Engine.VideoInfo highInfo = Engine.VideoProbe.Probe(high.ProcessedPath);
        Assert.Equal("h264", lowInfo.VideoCodec);
        Assert.Equal("h264", highInfo.VideoCodec);
        Assert.Equal((highInfo.Width, highInfo.Height), (lowInfo.Width, lowInfo.Height));
        Assert.False(lowInfo.HasAudio);
        Assert.False(highInfo.HasAudio);
    }

    // Both preview files: H.264, same size, no audio, length close to the plan.
    private static void AssertPreviewFiles(PreviewResult preview, double expectedLength)
    {
        Engine.VideoInfo processed = Engine.VideoProbe.Probe(preview.ProcessedPath);
        Engine.VideoInfo original = Engine.VideoProbe.Probe(preview.OriginalPath);

        Assert.Equal("h264", processed.VideoCodec);
        Assert.Equal("h264", original.VideoCodec);
        Assert.Equal((original.Width, original.Height), (processed.Width, processed.Height));
        Assert.False(processed.HasAudio);
        Assert.False(original.HasAudio);
        Assert.True(processed.Width <= 1920 && processed.Height <= 1920);
        Assert.InRange(processed.Duration.TotalSeconds, expectedLength - 0.2, expectedLength + 0.2);
        Assert.InRange(original.Duration.TotalSeconds, expectedLength - 0.2, expectedLength + 0.2);
    }

    [Fact]
    public async Task Preview_then_process()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        MediaInfo longClip = await service.ProbeAsync(media.Long, CancellationToken.None);
        MediaInfo basic = await service.ProbeAsync(media.Basic, CancellationToken.None);
        string output = Path.Combine(media.Dir, "tras-vista-previa.mp4");

        Task<PreviewResult> preview = service.PreviewAsync(Request(longClip, string.Empty, TwoX), TimeSpan.Zero,
            CancellationToken.None);
        ProcessResult result = await service.ProcessAsync(Request(basic, output, TwoX), new Progress<ProgressInfo>(),
            CancellationToken.None);

        Assert.Equal(output, result.OutputPath);
        Assert.True(File.Exists(output));
        // The preview either finished before the process started or was cancelled by it; it never fails.
        try
        {
            await preview;
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the process: expected when it started while the preview was running.
        }
        Assert.True(preview.IsCompleted);
        Assert.False(preview.IsFaulted);
    }

    // ---------- Disposal ----------

    // The disposal test runs in its own process (see SelfTestEndToEndTests.Selftest_dispose_cleans).
    [Fact]
    public async Task Dispose_before_start_removes_preview_folder()
    {
        string root = Path.Combine(Path.GetTempPath(), "gpuenh-app-test-dispose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "restos.tmp"), "x");
        var service = new EnhancerService(TestTools.AppDirectory, root);

        await service.DisposeAsync();

        Assert.False(Directory.Exists(root));
    }
}
