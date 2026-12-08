using System.Diagnostics;
using System.IO;
using System.Globalization;
using RtxEnhancer.App.Logic;
using Engine = RtxEnhancer.Engine;

namespace RtxEnhancer.App.Services;

// The only class of the application that uses RtxEnhancer.Engine. Every call into the native core runs on a
// background thread. _coreGate decides what runs together: a video, a preview, the startup and the shutdown each
// run alone; pictures run several at once (their reading and writing is CPU work in ffmpeg; the engine lets one
// at a time use the GPU). A preview yields to a process: the preview is cancelled and the process waits for the
// core only as long as the cancelled preview needs to stop.
public sealed class EnhancerService : IEnhancerService
{
    private const int PreviewMaxSide = 1920;
    private const int ThumbnailMaxSide = 1280;
    private const int PreviewPngCompression = 92;
    private readonly Localizer _localizer;
    private readonly string _appDirectory;
    private readonly string _previewRoot;
    // Pictures at once: half the logical processors, 8 at most. Measured on 16 processors: with 12 the batches came
    // out slower and irregular (each job blocks thread-pool threads while its ffmpeg runs).
    private static readonly int ParallelImages = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
    // A picture takes one slot per this many megapixels of result, so large ones leave room in memory for fewer.
    private const double MegapixelsPerSlot = 32;
    private readonly WeightedGate _coreGate = new(ParallelImages);
    private readonly SemaphoreSlim _probeGate = new(Environment.ProcessorCount, Environment.ProcessorCount);
    private readonly object _gate = new();

    private Engine.ICore? _core;
    private StartupInfo? _startup;
    private Engine.WorkerCommand? _worker;
    private CancellationTokenSource? _previewCts;
    private readonly HashSet<CancellationTokenSource> _processes = [];   // the processes in flight
    private bool _disposed;
    private readonly bool _sweepStalePreviews;

    public EnhancerService(Localizer localizer)
        : this(AppContext.BaseDirectory, PreviewFolders.ForCurrentProcess, localizer)
    {
        // The running program: its previews go in a folder of its own, and what earlier runs left is removed.
        _sweepStalePreviews = true;
    }

    // appDirectory holds rtxenh.dll, nvngx_vsr.dll and RtxEnhancer.exe (the FRUC worker). previewRoot is emptied on start and removed on dispose.
    // The engine messages follow the language of the localizer (EngineText.Language, process-wide), now and on each change.
    public EnhancerService(string appDirectory, string previewRoot, Localizer? localizer = null)
    {
        _appDirectory = Path.GetFullPath(appDirectory);
        _previewRoot = Path.GetFullPath(previewRoot);
        _localizer = localizer ?? new Localizer(AppLanguage.Es);
        Engine.EngineText.Language = ToEngineLanguage(_localizer.Language);
        _localizer.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) =>
        Engine.EngineText.Language = ToEngineLanguage(_localizer.Language);

    private static Engine.EngineLanguage ToEngineLanguage(AppLanguage language) => language switch
    {
        AppLanguage.En => Engine.EngineLanguage.En,
        AppLanguage.PtBr => Engine.EngineLanguage.PtBr,
        _ => Engine.EngineLanguage.Es,
    };

    // A failure of the core (or of a helper process) as a message for the user, with its raw text kept apart.
    private static ServiceException Failure(Exception ex) =>
        new(ex.Message, (ex as Engine.EngineException)?.TechnicalDetail);

    // Folder of the temporary preview files (for tests and diagnostics).
    public string PreviewRoot => _previewRoot;

    // ---------- Startup ----------

    public async Task<StartupInfo> InitializeAsync(CancellationToken cancel)
    {
        using IDisposable alone = await _coreGate.EnterAloneAsync(cancel).ConfigureAwait(false);
        {
            ThrowIfDisposed();
            // Kept once it is complete. While ffmpeg is missing the startup runs again after each download.
            if (_startup is { FfmpegMissing: false } existing)
            {
                return existing;
            }
            StartupInfo info = await Task.Run(() => CreateCore(), CancellationToken.None).ConfigureAwait(false);
            return info;
        }
    }

    // Runs on a background thread. Caller holds _coreGate.
    private StartupInfo CreateCore()
    {
        // The core is already created (startup ran before, with ffmpeg missing): only the check of ffmpeg is made again.
        if (_core is not null && _startup is { } previous)
        {
            StartupInfo again = previous with { FfmpegMissing = !FfmpegPresent() };
            lock (_gate)
            {
                _startup = again;
            }
            return again;
        }

        PurgePreviewFolder();
        try
        {
            // Without ffmpeg the program still starts: the window offers its download. Nothing below needs it.
            bool ffmpegMissing = !FfmpegPresent();

            // The FRUC check starts a helper process (about 0.4 s) and the core takes 2 to 3 s to create: both at once.
            // The worker is this application's own executable, started with 'fruc-worker' (see Program.cs).
            var worker = new Engine.WorkerCommand(Path.Combine(_appDirectory, "RtxEnhancer.exe"), [Engine.FrucWorkerProgram.Argument]);

            // Without the NVIDIA libraries the worker probe is skipped: it would only fail with a raw native error.
            IReadOnlyList<string> missingFruc = FrucDlls.Missing(_appDirectory);
            Task<(bool Available, string Reason)> frucCheck = missingFruc.Count > 0
                ? Task.FromResult((false, _localizer.Format("Msg_FrucDllsMissing", _appDirectory)))
                : Task.Run(() =>
                {
                    bool available = Engine.FrucLaneInterpolator.IsAvailable(worker, out string reason);
                    return (available, reason);
                });

            Engine.NativeCore core;
            try
            {
                core = new Engine.NativeCore(_appDirectory);
            }
            catch
            {
                // The check is not left running unobserved.
                frucCheck.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw;
            }
            Engine.CoreCapabilities caps = core.Capabilities;
            bool fruc;
            string frucReason;
            try
            {
                (fruc, frucReason) = frucCheck.GetAwaiter().GetResult();
            }
            catch
            {
                core.Dispose();
                throw;
            }

            // The generative model is optional: without its files the method is only reported as unavailable.
            bool generative = Engine.GenerativeUpscaler.IsAvailable(ModelDirectory, out string generativeReason);

            var info = new StartupInfo(
                caps.GpuName,
                $"{caps.DriverMajor.ToString(CultureInfo.InvariantCulture)}.{caps.DriverMinor.ToString("00", CultureInfo.InvariantCulture)}",
                caps.VsrAvailable,
                caps.VsrAvailable ? null : _localizer["Err_NoVsrReason"],
                fruc,
                fruc ? null : frucReason,
                caps.VsrMaxScale,
                caps.MaxDimension,
                generative,
                generative ? null : generativeReason,
                ffmpegMissing,
                caps.HdrAvailable,
                caps.HdrAvailable ? null : HdrUnavailableReason(caps));

            lock (_gate)
            {
                _core = core;
                _worker = worker;
                _startup = info;
            }
            return info;
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
    }

    // Why the HDR conversion is not available: a driver below the minimum the core reports (with that minimum), or
    // otherwise the missing library or GPU.
    private string HdrUnavailableReason(Engine.CoreCapabilities caps)
    {
        bool driverTooOld = caps.HdrMinDriverMajor > 0
            && (caps.DriverMajor < caps.HdrMinDriverMajor
                || (caps.DriverMajor == caps.HdrMinDriverMajor && caps.DriverMinor < caps.HdrMinDriverMinor));
        return driverTooOld
            ? _localizer.Format("Msg_HdrDriver", caps.HdrMinDriverMajor, caps.HdrMinDriverMinor.ToString("00", CultureInfo.InvariantCulture))
            : _localizer["Msg_HdrUnavailable"];
    }

    // True when ffmpeg and ffprobe can be found and are usable (see Engine.FfmpegProvider.FindUsable).
    private static bool FfmpegPresent()
    {
        try
        {
            Engine.FfmpegLocator.Find("ffmpeg.exe");
            Engine.FfmpegLocator.Find("ffprobe.exe");
            return true;
        }
        catch (Engine.EngineException)
        {
            return false;
        }
    }

    public DownloadSource FfmpegDownloadSource { get; } =
        new(Engine.FfmpegProvider.Spec.Url.Host, Engine.FfmpegProvider.Spec.SizeBytes);

    // Runs outside the core gate: a download does not touch the core. Failures are the service's own exception, as
    // the other methods give them. The caller runs the startup again afterwards.
    public async Task DownloadFfmpegAsync(IProgress<Engine.DownloadProgress> progress, CancellationToken cancel)
    {
        ThrowIfDisposed();
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            await Engine.FfmpegProvider.DownloadAsync(_appDirectory, localAppData, progress, cancel).ConfigureAwait(false);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
    }

    // ---------- Probe ----------

    // At most one probe per logical processor at a time. Without the limit, adding many files queued one blocked
    // thread-pool thread per file, and the pool, which adds threads slowly, took about 10 s for 120 files (measured).
    public async Task<MediaInfo> ProbeAsync(string path, CancellationToken cancel)
    {
        await _probeGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Probe(path, cancel), cancel).ConfigureAwait(false);
        }
        finally
        {
            _probeGate.Release();
        }
    }

    private MediaInfo Probe(string path, CancellationToken cancel)
    {
        try
        {
            string full = Path.GetFullPath(path);
            long bytes = new FileInfo(full).Length;
            // One ffprobe call tells what the file is and gives its properties.
            Engine.MediaDescription described = Engine.MediaProbe.Inspect(full, cancel);

            if (described.Image is { } image)
            {
                return new MediaInfo(MediaKind.Image, full, image.Width, image.Height, bytes,
                    ImageFormatName(image.Format), image.HasAlpha, 0, false, TimeSpan.Zero, 1, null);
            }

            Engine.VideoInfo video = described.Video!;
            double fps = video.FpsNum / (double)video.FpsDen;
            return new MediaInfo(MediaKind.Video, full, video.Width, video.Height, bytes,
                VideoCodecName(video.VideoCodec), false, fps, video.IsVariableFrameRate, video.Duration,
                video.EstimatedFrames, video.AudioCodec, video.IsInterlaced);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
    }

    // ---------- Rules (no core use) ----------

    public (int Width, int Height) ComputeSize(MediaInfo media, ScaleChoice scale, MethodChoice method)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(scale);
        StartupInfo caps = RequireStartup();
        bool generative = method == MethodChoice.Generative;
        bool mixed = method == MethodChoice.Mixed;
        // Both methods that use the generative model: they share its input limit.
        bool usesModel = generative || mixed;

        int width = media.Width;
        int height = media.Height;
        bool video = media.Kind == MediaKind.Video;
        if (video)
        {
            width -= width % 2;
            height -= height % 2;
            if (width < 2 || height < 2)
            {
                throw new ServiceException(_localizer["Err_VideoTooSmall"]);
            }
        }

        if (scale.Kind == ScaleKind.None)
        {
            return (width, height);
        }

        if (usesModel && Math.Max(media.Width, media.Height) > Engine.GenerativeUpscaler.MaxInputSide)
        {
            throw new ServiceException(_localizer.Format("Msg_GenerativeInputTooLarge", Engine.GenerativeUpscaler.MaxInputSide));
        }

        // The generative model always enlarges 4x and produces at most MaxOutputSide per side. Mixed needs both
        // methods, so it takes the smaller limit of each (as the engine does).
        float maxScale = generative ? Engine.GenerativeUpscaler.Factor : (float)caps.MaxScale;
        int maxDimension = generative ? Engine.GenerativeUpscaler.MaxOutputSide : caps.MaxDimension;
        if (mixed)
        {
            maxScale = Math.Min(maxScale, Engine.GenerativeUpscaler.Factor);
            maxDimension = Math.Min(maxDimension, Engine.GenerativeUpscaler.MaxOutputSide);
        }

        try
        {
            return Engine.SizeCalculator.Compute(width, height, ToEngineScale(scale), maxScale, maxDimension, requireEven: video);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
    }

    public string DescribeTargetFps(MediaInfo media, int targetFps)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media.Kind != MediaKind.Video)
        {
            throw new ServiceException(_localizer["Err_ImagesNoFrames"]);
        }
        Engine.FrameSchedule schedule = Schedule(media, targetFps);
        double output = schedule.OutNum / (double)schedule.OutDen;
        return output.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public string SuggestOutputName(JobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        MediaInfo media = request.Media;
        (int width, int height) = ComputeSize(media, request.Scale, request.Method);

        try
        {
            if (media.Kind == MediaKind.Image)
            {
                ImageFormatChoice choice = request.ImageFormat;
                Engine.ImageFormat format = choice switch
                {
                    ImageFormatChoice.Png => Engine.ImageFormat.Png,
                    ImageFormatChoice.Jpg => Engine.ImageFormat.Jpg,
                    ImageFormatChoice.WebP => Engine.ImageFormat.WebP,
                    _ => FormatOf(media.FormatName),
                };
                // Uniqueness inside the batch folder is decided by IOutputPlanner, not here.
                string image = Engine.OutputNaming.ForImage(media.Path, width, height, ToEngineScale(request.Scale), format);
                return Path.GetFileName(image);
            }

            Engine.ScaleRequest? scale = request.Scale.Kind == ScaleKind.None ? null : ToEngineScale(request.Scale);
            int? num = null;
            int? den = null;
            if (request.TargetFps is { } fps)
            {
                Engine.FrameSchedule schedule = Schedule(media, fps);
                num = schedule.OutNum;
                den = schedule.OutDen;
            }
            string video = Engine.OutputNaming.ForVideo(media.Path, width, height, scale, num, den, hdr: request.Hdr is not null);
            return Path.GetFileName(video);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
        catch (ArgumentException ex)
        {
            throw Failure(ex);
        }
        catch (InvalidOperationException ex)
        {
            throw Failure(ex);
        }
    }

    // ---------- Processing ----------

    public async Task<ProcessResult> ProcessAsync(JobRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);

        bool image = request.Media.Kind == MediaKind.Image;
        return await RunProcessAsync(image ? ImageSlots(request) : _coreGate.Capacity, request.OutputPath,
            (core, worker, token) => image
                ? ProcessImage(core, request, token)
                : ProcessVideo(core, worker, request, progress, token),
            cancel).ConfigureAwait(false);
    }

    // Runs one process (a picture, a video or an edit): registered so a preview yields to it, its output folder made,
    // and the core work held for the given slots.
    private async Task<ProcessResult> RunProcessAsync(int slots, string outputPath,
        Func<Engine.ICore, Engine.WorkerCommand?, CancellationToken, ProcessResult> work, CancellationToken cancel)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        CancellationTokenSource? preview;
        lock (_gate)
        {
            ThrowIfDisposed();
            _processes.Add(cts);
            preview = _previewCts;
        }
        // A running or pending preview yields to the process.
        preview?.Cancel();

        try
        {
            // The batch subfolder ("Img" or "Video") is created with the first file that needs it.
            EnsureOutputFolder(outputPath);
            return await GatedAsync(slots, work, cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _processes.Remove(cts);
            }
            cts.Dispose();
        }
    }

    // An edit export. It runs alone on the GPU, like a video, and uses the FRUC worker when a section needs it.
    public Task<ProcessResult> EditAsync(EditRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);

        return RunProcessAsync(_coreGate.Capacity, request.OutputPath,
            (core, worker, token) =>
            {
                Engine.VideoJob job = ToEditJob(request, UsesFruc(request) ? worker : null);
                return RunVideo(core, job, request.Media.Fps, progress, token);
            },
            cancel);
    }

    // The edit as the engine's job. Pure: no GPU is used, so the mapping is tested without one. The worker is the
    // FRUC worker command line (null when no section uses FRUC).
    internal static Engine.VideoJob ToEditJob(EditRequest request, Engine.WorkerCommand? worker)
    {
        // Quality is the upscaler's quality level; an edit has no upscaling, so the engine does not read it.
        const int UnusedQuality = 3;
        List<Engine.SlowSection>? slow = request.Slow.Count == 0
            ? null
            : request.Slow.Select(s => new Engine.SlowSection(s.Start, s.End, s.Factor,
                s.CpuFrames ? Engine.SlowFrames.Ffmpeg : Engine.SlowFrames.Fruc)).ToList();

        return new Engine.VideoJob(request.Media.Path, Path.GetFullPath(request.OutputPath), Scale: null, UnusedQuality,
            ToEngineCodec(request.Codec), Start: request.Start, Duration: request.Duration, Overwrite: request.Overwrite,
            TargetFps: null, Worker: worker, EncodeQuality: request.EncodeQuality, Audio: ToEngineAudio(request.Audio),
            AudioBitrateKbps: request.AudioBitrateKbps,
            Crop: request.Crop is { } c ? new Engine.CropRect(c.X, c.Y, c.W, c.H) : null,
            Slow: slow, Volume: request.Volume, SlowAudio: ToEngineSlowAudio(request.SlowAudio));
    }

    private static bool UsesFruc(EditRequest request) => request.Slow.Any(s => !s.CpuFrames);

    private static Engine.SlowAudio ToEngineSlowAudio(SlowAudioChoice choice) => choice switch
    {
        SlowAudioChoice.Pitch => Engine.SlowAudio.Pitch,
        SlowAudioChoice.Stretch => Engine.SlowAudio.Stretch,
        _ => Engine.SlowAudio.Silence,
    };

    // "<stem>_edit.mp4" next to the source, made unique.
    public string SuggestEditPath(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        string full = Path.GetFullPath(sourcePath);
        string folder = Path.GetDirectoryName(full) ?? string.Empty;
        string stem = Path.GetFileNameWithoutExtension(full);
        return Engine.OutputNaming.MakeUnique(Path.Combine(folder, stem + "_edit.mp4"));
    }

    public int MaxParallelImages => _coreGate.Capacity;

    // Slots a picture takes: one per MegapixelsPerSlot of its result. A size that cannot be computed counts as one:
    // the job then fails by itself with the reason.
    private int ImageSlots(JobRequest request)
    {
        try
        {
            (int width, int height) = ComputeSize(request.Media, request.Scale, request.Method);
            return SlotsFor(width, height);
        }
        catch (ServiceException)
        {
            return 1;
        }
    }

    // Slots of the gate for a result of this size (public for the tests).
    public static int SlotsFor(int width, int height) =>
        Math.Max(1, (int)Math.Ceiling((long)width * height / 1e6 / MegapixelsPerSlot));

    private static void EnsureOutputFolder(string outputPath)
    {
        string? folder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }
    }

    private ProcessResult ProcessImage(Engine.ICore core, JobRequest request, CancellationToken token)
    {
        var job = new Engine.ImageJob(request.Media.Path, Path.GetFullPath(request.OutputPath),
            ToEngineScale(request.Scale), request.Quality, ToEngineImageFormat(request.ImageFormat),
            request.Compression, request.Overwrite, Method: ToEngineMethod(request.Method), ModelDirectory: ModelDirectory,
            Lossless: request.Lossless, MixIntensity: request.MixIntensity,
            // The properties the probe gave when the file was added, so the picture is not probed again.
            Info: new Engine.ImageInfo(request.Media.Width, request.Media.Height, request.Media.HasAlpha,
                FormatOf(request.Media.FormatName)));
        Engine.ImageResult result = new Engine.ImageProcessor(core).Process(job, token);
        return new ProcessResult(result.OutputPath, result.Width, result.Height, result.Elapsed, 0, 0, []);
    }

    private ProcessResult ProcessVideo(Engine.ICore core, Engine.WorkerCommand? worker, JobRequest request,
        IProgress<ProgressInfo> progress, CancellationToken token)
    {
        var job = new Engine.VideoJob(request.Media.Path, Path.GetFullPath(request.OutputPath),
            request.Scale.Kind == ScaleKind.None ? null : ToEngineScale(request.Scale), request.Quality,
            ToEngineCodec(request.Codec), Start: null, Duration: null, Overwrite: request.Overwrite,
            TargetFps: request.TargetFps, Order: Engine.UpscaleMethods.DefaultOrder(ToEngineMethod(request.Method)),
            Worker: request.TargetFps is null ? null : worker, EncodeMaxSide: null,
            Method: ToEngineMethod(request.Method), ModelDirectory: ModelDirectory,
            EncodeQuality: request.EncodeQuality, Audio: ToEngineAudio(request.Audio),
            AudioBitrateKbps: request.AudioBitrateKbps, MixIntensity: request.MixIntensity, Hdr: ToEngineHdr(request.Hdr));
        return RunVideo(core, job, request.Media.Fps, progress, token);
    }

    // Runs a video job on the pipeline. The notices tell what the engine changed (the frame rate, the audio).
    private ProcessResult RunVideo(Engine.ICore core, Engine.VideoJob job, double sourceFps,
        IProgress<ProgressInfo> progress, CancellationToken token)
    {
        var relay = new Relay<Engine.VideoProgress>(p =>
            progress.Report(new ProgressInfo(p.FramesDone, p.FramesTotal, p.FramesPerSecond, p.Elapsed)));
        Engine.VideoResult result = new Engine.FfmpegPipePipeline(core).Run(job, relay, token);

        var notices = new List<string>();
        if (result.FrameRateNormalized)
        {
            notices.Add(_localizer.Format("Msg_FrameRateNormalized", sourceFps));
        }
        if (result.AudioReencoded)
        {
            notices.Add(_localizer["Msg_AudioReencoded"]);
        }
        return new ProcessResult(result.OutputPath, result.Width, result.Height, result.Elapsed,
            result.InterpolatedFrames, result.RepeatedFrames, notices);
    }

    // ---------- Generative status ----------

    // Only files and the remembered open failure are looked at: the core is not used and the model is not opened.
    public (bool Available, string? Reason) GenerativeStatus()
    {
        bool available = Engine.GenerativeUpscaler.IsAvailable(ModelDirectory, out string reason);
        return (available, available ? null : reason);
    }

    // ---------- AV1 ----------

    // Outside _coreGate: the probe runs ffmpeg, not the core. The probe has no cancel point and takes at most its
    // 10 s timeout, so the token is not passed on (a cancelled task would throw, and this never throws).
    public Task<bool> Av1AvailableAsync(CancellationToken cancel) =>
        Task.Run(Av1Available, CancellationToken.None);

    // The same ffmpeg lookup as the startup check (FfmpegPresent), then the encoder probe, which is cached per ffmpeg.
    private static bool Av1Available()
    {
        try
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Engine.FfmpegLocation? ffmpeg = Engine.FfmpegProvider.FindUsable(AppContext.BaseDirectory,
                Environment.GetEnvironmentVariable("PATH"), localAppData);
            return ffmpeg is not null && Engine.EncoderProbe.Av1Available(ffmpeg);
        }
        catch (Exception)
        {
            // Never throws: when AV1 cannot be checked it is not offered.
            return false;
        }
    }

    // ---------- Preview ----------

    public async Task<PreviewResult> PreviewAsync(JobRequest request, TimeSpan cursor, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(request);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        CancellationTokenSource? superseded;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_processes.Count > 0)
            {
                cts.Dispose();
                throw new OperationCanceledException(_localizer["Msg_Busy"]);
            }
            superseded = _previewCts;
            _previewCts = cts;
        }
        // Only the newest preview may run: an older one is cancelled.
        superseded?.Cancel();

        try
        {
            return await GatedAsync(_coreGate.Capacity,
                (core, worker, token) => request.Media.Kind == MediaKind.Image
                    ? PreviewImage(core, request, token)
                    : PreviewVideo(core, worker, request, cursor, token),
                cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_previewCts, cts))
                {
                    _previewCts = null;
                }
            }
            cts.Dispose();
        }
    }

    private PreviewResult PreviewImage(Engine.ICore core, JobRequest request, CancellationToken token)
    {
        string folder = EnsurePreviewFolder();
        string output = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
        var job = new Engine.ImageJob(request.Media.Path, output, ToEngineScale(request.Scale), request.Quality,
            Engine.ImageFormat.Png, PreviewPngCompression, Overwrite: true, FastPng: true,
            Method: ToEngineMethod(request.Method), ModelDirectory: ModelDirectory, MixIntensity: request.MixIntensity,
            // The properties the probe gave when the file was added, so the picture is not probed again.
            Info: new Engine.ImageInfo(request.Media.Width, request.Media.Height, request.Media.HasAlpha,
                FormatOf(request.Media.FormatName)));
        new Engine.ImageProcessor(core).Process(job, token);
        return new PreviewResult(request.Media.Path, output, false, TimeSpan.Zero, TimeSpan.Zero);
    }

    private PreviewResult PreviewVideo(Engine.ICore core, Engine.WorkerCommand? worker, JobRequest request,
        TimeSpan cursor, CancellationToken token)
    {
        MediaInfo media = request.Media;
        (TimeSpan start, TimeSpan length) = Engine.PreviewPlanner.Plan(media.Duration, cursor, media.Fps);

        string folder = EnsurePreviewFolder();
        string id = Guid.NewGuid().ToString("N");
        string processed = Path.Combine(folder, id + "-processed.mp4");
        string original = Path.Combine(folder, id + "-original.mp4");
        string sideBySide = Path.Combine(folder, id + "-sidebyside.mp4");

        // Processed segment: H.264, capped at 1920 px per side, without audio. Never HDR: the preview is SDR, and the
        // engine refuses HDR with EncodeMaxSide.
        var job = new Engine.VideoJob(media.Path, processed,
            request.Scale.Kind == ScaleKind.None ? null : ToEngineScale(request.Scale), request.Quality,
            Engine.VideoCodec.H264, Start: start, Duration: length, Overwrite: true,
            TargetFps: request.TargetFps, Order: Engine.UpscaleMethods.DefaultOrder(ToEngineMethod(request.Method)),
            Worker: request.TargetFps is null ? null : worker, EncodeMaxSide: PreviewMaxSide, IncludeAudio: false,
            Method: ToEngineMethod(request.Method), ModelDirectory: ModelDirectory, MixIntensity: request.MixIntensity);

        // The original segment is encoded at the same time, at the size the processed one will have.
        int width;
        int height;
        try
        {
            (width, height) = Engine.FfmpegPipePipeline.EncodedSize(job, core.Capabilities, media.Width, media.Height);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token);
        string size = string.Create(CultureInfo.InvariantCulture, $"{width}:{height}");
        // An interlaced source is deinterlaced before the scale, as the processed half is (see FfmpegArguments.Decoder).
        string originalFilter = media.IsInterlaced
            ? "bwdif=mode=send_frame:parity=auto:deint=interlaced,scale=" + size + ":flags=lanczos"
            : "scale=" + size + ":flags=lanczos";
        Task originalTask = Task.Run(() => Engine.FfmpegTool.Run(["-ss", Seconds(start), "-t", Seconds(length), "-i", media.Path,
            "-map", "0:v:0", "-an", "-vf", originalFilter, "-c:v", "h264_nvenc", "-preset", "p5",
            "-pix_fmt", "yuv420p", "-movflags", "+faststart", original], both.Token));
        try
        {
            new Engine.FfmpegPipePipeline(core).Run(job, null, token);
            originalTask.GetAwaiter().GetResult();

            // One clip with both halves, so that one player shows both and the two cannot drift apart.
            // The original is the left half, the result the right half.
            // A very short preview is repeated inside the clip: the player cannot loop a clip under one second.
            string repeats = Engine.PreviewPlanner.ExtraRepeats(length).ToString(CultureInfo.InvariantCulture);
            Engine.FfmpegTool.Run(["-stream_loop", repeats, "-i", original, "-stream_loop", repeats, "-i", processed,
                "-filter_complex", "[0:v][1:v]hstack=inputs=2[v]", "-map", "[v]", "-an",
                // The fastest preset: this clip is only watched in the comparison view, at a fixed quality (cq), so
                // the preset costs file size, not picture. Measured: about 0.4 s less on a 2.7 s clip.
                "-c:v", "h264_nvenc", "-preset", "p1", "-rc", "vbr", "-cq", "18", "-b:v", "0",
                "-pix_fmt", "yuv420p", "-movflags", "+faststart", sideBySide], token);
            return new PreviewResult(original, processed, true, start, length, sideBySide);
        }
        catch (Exception ex)
        {
            // Whichever half failed, the other stops and all the files go.
            both.Cancel();
            try
            {
                originalTask.GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                // Already failing: the first error is the one reported.
            }
            DeleteQuietly(original, processed, sideBySide);
            if (ex is Engine.EngineException engine)
            {
                throw Failure(engine);
            }
            throw;
        }
    }

    // Frame of a video as PNG (at most 1280 px per side), for the comparison view before any preview exists.
    public async Task<string> ExtractFrameAsync(string videoPath, TimeSpan time, CancellationToken cancel)
    {
        string folder = EnsurePreviewFolder();
        string output = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await Task.Run(() => Engine.VideoFrameExtractor.ExtractPng(videoPath, time, output, ThumbnailMaxSide, cancel), cancel)
                .ConfigureAwait(false);
            // A cancel that came after the frame was written: the caller never gets the path, so the frame goes too.
            cancel.ThrowIfCancellationRequested();
            return output;
        }
        catch (Exception ex)
        {
            // Cancelled or failed: no frame is left behind.
            DeleteQuietly(output);
            if (ex is Engine.EngineException engine)
            {
                throw Failure(engine);
            }
            throw;
        }
    }

    // ---------- Dispose ----------

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? preview;
        CancellationTokenSource[] processes;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _localizer.Changed -= OnLanguageChanged;
            preview = _previewCts;
            processes = [.. _processes];
        }
        preview?.Cancel();
        foreach (CancellationTokenSource process in processes)
        {
            try
            {
                process.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // That process ended between the copy and here: nothing left to cancel.
            }
        }

        // Waits for the running core operations, which have been cancelled, to stop before the core is freed.
        using (await _coreGate.EnterAloneAsync().ConfigureAwait(false))
        {
            Engine.ICore? core;
            lock (_gate)
            {
                core = _core;
                _core = null;
            }
            core?.Dispose();
        }

        DeleteFolder(_previewRoot);
        if (_sweepStalePreviews)
        {
            PreviewFolders.RemoveParentIfEmpty(PreviewFolders.Parent);
        }
    }

    // ---------- Helpers ----------

    // Runs one core operation on a background thread, holding that many slots of the gate (all of them = alone).
    // Waits for the operation to finish even when cancelled, so the slots are never given back while it still runs.
    private async Task<T> GatedAsync<T>(int slots, Func<Engine.ICore, Engine.WorkerCommand?, CancellationToken, T> work,
        CancellationToken cancel)
    {
        using IDisposable held = await _coreGate.EnterAsync(slots, cancel).ConfigureAwait(false);
        try
        {
            Engine.ICore core;
            Engine.WorkerCommand? worker;
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new OperationCanceledException(_localizer["Err_Closing"]);
                }
                core = _core ?? throw new ServiceException(_localizer["Err_NoStartup"]);
                worker = _worker;
            }
            cancel.ThrowIfCancellationRequested();
            return await Task.Run(() => work(core, worker, cancel), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
    }

    private StartupInfo RequireStartup() =>
        _startup ?? throw new ServiceException(_localizer["Err_NoStartup"]);

    private Engine.FrameSchedule Schedule(MediaInfo media, int targetFps)
    {
        (int num, int den) = RationalOf(media.Fps);
        try
        {
            return Engine.FrameSchedule.Create(num, den, targetFps);
        }
        catch (Engine.EngineException ex)
        {
            throw Failure(ex);
        }
    }

    // Exact fraction of a frame rate read from ffprobe: the smallest denominator that reproduces it (30000/1001 for 29.97).
    private static (int Num, int Den) RationalOf(double fps)
    {
        for (int den = 1; den <= 1001; den++)
        {
            double num = Math.Round(fps * den);
            if (num >= 1 && Math.Abs(num / den - fps) < 1e-4)
            {
                return ((int)num, den);
            }
        }
        return ((int)Math.Round(fps * 1000), 1000);
    }

    private Engine.ScaleRequest ToEngineScale(ScaleChoice scale) => scale.Kind switch
    {
        ScaleKind.Factor => new Engine.ScaleRequest.Factor(scale.Factor),
        ScaleKind.Exact => new Engine.ScaleRequest.Exact(scale.Width, scale.Height),
        _ => throw new ServiceException(_localizer["Err_ScaleNotForImage"]),
    };

    private static Engine.UpscaleMethod ToEngineMethod(MethodChoice method) => method switch
    {
        MethodChoice.Generative => Engine.UpscaleMethod.Generative,
        MethodChoice.Mixed => Engine.UpscaleMethod.Mixed,
        _ => Engine.UpscaleMethod.Vsr,
    };

    // Folder of the generative model: models\ next to the application.
    private string ModelDirectory => Path.Combine(_appDirectory, Engine.GenerativeUpscaler.ModelFolderName);

    private static Engine.ImageFormat? ToEngineImageFormat(ImageFormatChoice choice) => choice switch
    {
        ImageFormatChoice.Png => Engine.ImageFormat.Png,
        ImageFormatChoice.Jpg => Engine.ImageFormat.Jpg,
        ImageFormatChoice.WebP => Engine.ImageFormat.WebP,
        _ => null,
    };

    private static Engine.VideoCodec ToEngineCodec(CodecChoice codec) => codec switch
    {
        CodecChoice.H264 => Engine.VideoCodec.H264,
        CodecChoice.Av1 => Engine.VideoCodec.Av1,
        _ => Engine.VideoCodec.Hevc,
    };

    private static Engine.HdrSettings? ToEngineHdr(HdrChoice? hdr) =>
        hdr is null ? null : new Engine.HdrSettings(hdr.Contrast, hdr.Saturation, hdr.MiddleGray, hdr.MaxNits);

    private static Engine.AudioMode ToEngineAudio(AudioChoice audio) => audio switch
    {
        AudioChoice.Aac => Engine.AudioMode.Aac,
        AudioChoice.None => Engine.AudioMode.None,
        _ => Engine.AudioMode.Original,
    };

    private static Engine.ImageFormat FormatOf(string formatName) => formatName.ToUpperInvariant() switch
    {
        "JPG" or "JPEG" => Engine.ImageFormat.Jpg,
        "WEBP" => Engine.ImageFormat.WebP,
        _ => Engine.ImageFormat.Png,
    };

    private static string ImageFormatName(Engine.ImageFormat format) => format switch
    {
        Engine.ImageFormat.Jpg => "JPG",
        Engine.ImageFormat.WebP => "WebP",
        _ => "PNG",
    };

    private string VideoCodecName(string codec) => codec.ToLowerInvariant() switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "av1" => "AV1",
        "vp9" => "VP9",
        "" => _localizer["Option_UnknownCodec"],
        _ => codec.ToUpperInvariant(),
    };

    private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture);

    private string EnsurePreviewFolder()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
        }
        Directory.CreateDirectory(_previewRoot);
        return _previewRoot;
    }

    private void PurgePreviewFolder()
    {
        DeleteFolder(_previewRoot);
        if (_sweepStalePreviews)
        {
            PreviewFolders.RemoveStale(PreviewFolders.Parent, PreviewFolders.IsThisProgramRunning);
        }
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort: a file still in use is left behind and the next start removes it.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, as above.
        }
    }

    private static void DeleteQuietly(params string[] paths)
    {
        foreach (string path in paths)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // Best effort: the name is unique and not the user's file.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort, as above.
            }
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new OperationCanceledException(_localizer["Err_Closing"]);
        }
    }

    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
