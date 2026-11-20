using System.Diagnostics;
using System.IO;
using System.Globalization;
using Engine = RtxEnhancer.Engine;

namespace RtxEnhancer.App.Services;

// The only class of the application that uses RtxEnhancer.Engine. Every call into the native core runs on a
// background thread, and one core operation runs at a time (_coreGate). A preview yields to a process: the
// preview is cancelled and the process waits for the core only as long as the cancelled preview needs to stop.
public sealed class EnhancerService : IEnhancerService
{
    private const string WorkerFolder = "worker";
    private const string WorkerExe = "rtxenh.exe";
    private const string WorkerArgument = "fruc-worker";
    private const int PreviewMaxSide = 1920;
    private const int ThumbnailMaxSide = 1280;
    private const int PreviewPngCompression = 92;
    private const string NoVsrReason = "El superescalado VSR no está disponible en esta GPU o con este controlador.";
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    private readonly string _appDirectory;
    private readonly string _previewRoot;
    private readonly SemaphoreSlim _coreGate = new(1, 1);
    private readonly object _gate = new();

    private Engine.ICore? _core;
    private StartupInfo? _startup;
    private Engine.WorkerCommand? _worker;
    private CancellationTokenSource? _previewCts;
    private CancellationTokenSource? _processCts;
    private bool _disposed;

    public EnhancerService()
        : this(AppContext.BaseDirectory, Path.Combine(Path.GetTempPath(), "RtxEnhancer", "preview"))
    {
    }

    // appDirectory holds rtxenh.dll, nvngx_vsr.dll and the worker folder. previewRoot is emptied on start and removed on dispose.
    public EnhancerService(string appDirectory, string previewRoot)
    {
        _appDirectory = Path.GetFullPath(appDirectory);
        _previewRoot = Path.GetFullPath(previewRoot);
    }

    // Folder of the temporary preview files (for tests and diagnostics).
    public string PreviewRoot => _previewRoot;

    // ---------- Startup ----------

    public async Task<StartupInfo> InitializeAsync(CancellationToken cancel)
    {
        await _coreGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            ThrowIfDisposed();
            if (_startup is { } existing)
            {
                return existing;
            }
            StartupInfo info = await Task.Run(() => CreateCore(), CancellationToken.None).ConfigureAwait(false);
            return info;
        }
        finally
        {
            _coreGate.Release();
        }
    }

    // Runs on a background thread. Caller holds _coreGate.
    private StartupInfo CreateCore()
    {
        PurgePreviewFolder();
        try
        {
            Engine.FfmpegLocator.Find("ffmpeg.exe");
            Engine.FfmpegLocator.Find("ffprobe.exe");

            var core = new Engine.NativeCore(_appDirectory);
            Engine.CoreCapabilities caps = core.Capabilities;

            var worker = new Engine.WorkerCommand(Path.Combine(_appDirectory, WorkerFolder, WorkerExe), [WorkerArgument]);
            bool fruc = Engine.FrucLaneInterpolator.IsAvailable(worker, out string frucReason);

            var info = new StartupInfo(
                caps.GpuName,
                $"{caps.DriverMajor.ToString(CultureInfo.InvariantCulture)}.{caps.DriverMinor.ToString("00", CultureInfo.InvariantCulture)}",
                caps.VsrAvailable,
                caps.VsrAvailable ? null : NoVsrReason,
                fruc,
                fruc ? null : frucReason,
                caps.VsrMaxScale,
                caps.MaxDimension);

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
            throw new ServiceException(ex.Message);
        }
    }

    // ---------- Probe ----------

    public Task<MediaInfo> ProbeAsync(string path, CancellationToken cancel) =>
        Task.Run(() => Probe(path, cancel), cancel);

    private static MediaInfo Probe(string path, CancellationToken cancel)
    {
        try
        {
            string full = Path.GetFullPath(path);
            long bytes = new FileInfo(full).Length;
            Engine.MediaKind kind = Engine.MediaProbe.Detect(full, cancel);

            if (kind == Engine.MediaKind.Image)
            {
                Engine.ImageInfo image = Engine.ImageIo.Probe(full, cancel);
                return new MediaInfo(MediaKind.Image, full, image.Width, image.Height, bytes,
                    ImageFormatName(image.Format), image.HasAlpha, 0, false, TimeSpan.Zero, 1, null);
            }

            Engine.VideoInfo video = Engine.VideoProbe.Probe(full, cancel);
            double fps = video.FpsNum / (double)video.FpsDen;
            return new MediaInfo(MediaKind.Video, full, video.Width, video.Height, bytes,
                VideoCodecName(video.VideoCodec), false, fps, video.IsVariableFrameRate, video.Duration,
                video.EstimatedFrames, video.AudioCodec);
        }
        catch (Engine.EngineException ex)
        {
            throw new ServiceException(ex.Message);
        }
    }

    // ---------- Rules (no core use) ----------

    public (int Width, int Height) ComputeSize(MediaInfo media, ScaleChoice scale)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(scale);
        StartupInfo caps = RequireStartup();

        int width = media.Width;
        int height = media.Height;
        bool video = media.Kind == MediaKind.Video;
        if (video)
        {
            width -= width % 2;
            height -= height % 2;
            if (width < 2 || height < 2)
            {
                throw new ServiceException("El video es demasiado pequeño para superescalarlo.");
            }
        }

        if (scale.Kind == ScaleKind.None)
        {
            return (width, height);
        }

        try
        {
            return Engine.SizeCalculator.Compute(width, height, ToEngineScale(scale), (float)caps.MaxScale,
                caps.MaxDimension, requireEven: video);
        }
        catch (Engine.EngineException ex)
        {
            throw new ServiceException(ex.Message);
        }
    }

    public string DescribeTargetFps(MediaInfo media, int targetFps)
    {
        ArgumentNullException.ThrowIfNull(media);
        if (media.Kind != MediaKind.Video)
        {
            throw new ServiceException("Las imágenes no tienen fotogramas.");
        }
        Engine.FrameSchedule schedule = Schedule(media, targetFps);
        double output = schedule.OutNum / (double)schedule.OutDen;
        return output.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public string SuggestOutputName(JobRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        MediaInfo media = request.Media;
        (int width, int height) = ComputeSize(media, request.Scale);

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
            string video = Engine.OutputNaming.ForVideo(media.Path, width, height, scale, num, den);
            return Path.GetFileName(video);
        }
        catch (Engine.EngineException ex)
        {
            throw new ServiceException(ex.Message);
        }
        catch (ArgumentException ex)
        {
            throw new ServiceException(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            throw new ServiceException(ex.Message);
        }
    }

    // ---------- Processing ----------

    public async Task<ProcessResult> ProcessAsync(JobRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        CancellationTokenSource? preview;
        lock (_gate)
        {
            ThrowIfDisposed();
            _processCts = cts;
            preview = _previewCts;
        }
        // A running or pending preview yields to the process.
        preview?.Cancel();

        try
        {
            // The batch subfolder ("Img" or "Video") is created with the first file that needs it.
            EnsureOutputFolder(request.OutputPath);
            return await ExclusiveAsync(
                (core, worker, token) => request.Media.Kind == MediaKind.Image
                    ? ProcessImage(core, request, token)
                    : ProcessVideo(core, worker, request, progress, token),
                cts.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_processCts, cts))
                {
                    _processCts = null;
                }
            }
            cts.Dispose();
        }
    }

    private static void EnsureOutputFolder(string outputPath)
    {
        string? folder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }
    }

    private static ProcessResult ProcessImage(Engine.ICore core, JobRequest request, CancellationToken token)
    {
        var job = new Engine.ImageJob(request.Media.Path, Path.GetFullPath(request.OutputPath),
            ToEngineScale(request.Scale), request.Quality, ToEngineImageFormat(request.ImageFormat),
            request.Compression, request.Overwrite);
        Engine.ImageResult result = new Engine.ImageProcessor(core).Process(job, token);
        return new ProcessResult(result.OutputPath, result.Width, result.Height, result.Elapsed, 0, 0, []);
    }

    private static ProcessResult ProcessVideo(Engine.ICore core, Engine.WorkerCommand? worker, JobRequest request,
        IProgress<ProgressInfo> progress, CancellationToken token)
    {
        var job = new Engine.VideoJob(request.Media.Path, Path.GetFullPath(request.OutputPath),
            request.Scale.Kind == ScaleKind.None ? null : ToEngineScale(request.Scale), request.Quality,
            ToEngineCodec(request.Codec), Start: null, Duration: null, Overwrite: request.Overwrite,
            TargetFps: request.TargetFps, Order: Engine.FrameOrder.InterpolateFirst,
            Worker: request.TargetFps is null ? null : worker, EncodeMaxSide: null);

        var relay = new Relay<Engine.VideoProgress>(p =>
            progress.Report(new ProgressInfo(p.FramesDone, p.FramesTotal, p.FramesPerSecond, p.Elapsed)));
        Engine.VideoResult result = new Engine.FfmpegPipePipeline(core).Run(job, relay, token);

        var notices = new List<string>();
        if (result.FrameRateNormalized)
        {
            notices.Add("Aviso: fotogramas por segundo variables; se normalizaron a "
                        + request.Media.Fps.ToString("0.###", Spanish) + " fps.");
        }
        if (result.AudioReencoded)
        {
            notices.Add("Aviso: el audio se recodificó a AAC.");
        }
        return new ProcessResult(result.OutputPath, result.Width, result.Height, result.Elapsed,
            result.InterpolatedFrames, result.RepeatedFrames, notices);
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
            if (_processCts is not null)
            {
                cts.Dispose();
                throw new OperationCanceledException("Hay un proceso en curso.");
            }
            superseded = _previewCts;
            _previewCts = cts;
        }
        // Only the newest preview may run: an older one is cancelled.
        superseded?.Cancel();

        try
        {
            return await ExclusiveAsync(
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
            Engine.ImageFormat.Png, PreviewPngCompression, Overwrite: true);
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
        string withAudio = Path.Combine(folder, id + "-processing.mp4");
        string processed = Path.Combine(folder, id + "-processed.mp4");
        string original = Path.Combine(folder, id + "-original.mp4");
        try
        {
            // Processed segment: H.264, capped at 1920 px per side, without audio (removed by the copy below).
            var job = new Engine.VideoJob(media.Path, withAudio,
                request.Scale.Kind == ScaleKind.None ? null : ToEngineScale(request.Scale), request.Quality,
                Engine.VideoCodec.H264, Start: start, Duration: length, Overwrite: true,
                TargetFps: request.TargetFps, Order: Engine.FrameOrder.InterpolateFirst,
                Worker: request.TargetFps is null ? null : worker, EncodeMaxSide: PreviewMaxSide);
            new Engine.FfmpegPipePipeline(core).Run(job, null, token);

            RunFfmpeg(["-i", withAudio, "-map", "0:v:0", "-c:v", "copy", "-an", "-movflags", "+faststart", processed], token);
            Engine.VideoInfo done = Engine.VideoProbe.Probe(processed, token);

            // Original segment at the size of the processed one, H.264, no audio.
            string size = string.Create(CultureInfo.InvariantCulture, $"{done.Width}:{done.Height}");
            RunFfmpeg(["-ss", Seconds(start), "-t", Seconds(length), "-i", media.Path, "-map", "0:v:0", "-an",
                "-vf", "scale=" + size + ":flags=lanczos", "-c:v", "h264_nvenc", "-preset", "p5",
                "-pix_fmt", "yuv420p", "-movflags", "+faststart", original], token);

            return new PreviewResult(original, processed, true, start, length);
        }
        catch (Engine.EngineException ex)
        {
            DeleteQuietly(original, processed);
            throw new ServiceException(ex.Message);
        }
        catch
        {
            DeleteQuietly(original, processed);
            throw;
        }
        finally
        {
            DeleteQuietly(withAudio);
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
            return output;
        }
        catch (Engine.EngineException ex)
        {
            throw new ServiceException(ex.Message);
        }
    }

    // ---------- Dispose ----------

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? preview;
        CancellationTokenSource? process;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            preview = _previewCts;
            process = _processCts;
        }
        preview?.Cancel();
        process?.Cancel();

        // Waits for the running core operation, which has been cancelled, to stop before the core is freed.
        await _coreGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Engine.ICore? core;
            lock (_gate)
            {
                core = _core;
                _core = null;
            }
            core?.Dispose();
        }
        finally
        {
            _coreGate.Release();
        }

        DeleteFolder(_previewRoot);
    }

    // ---------- Helpers ----------

    // Runs one core operation at a time, on a background thread. Waits for the operation to finish even when cancelled,
    // so the core is never used by two operations at once.
    private async Task<T> ExclusiveAsync<T>(Func<Engine.ICore, Engine.WorkerCommand?, CancellationToken, T> work,
        CancellationToken cancel)
    {
        await _coreGate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            Engine.ICore core;
            Engine.WorkerCommand? worker;
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new OperationCanceledException("La aplicación se está cerrando.");
                }
                core = _core ?? throw new ServiceException("La aplicación todavía no ha detectado la GPU.");
                worker = _worker;
            }
            cancel.ThrowIfCancellationRequested();
            return await Task.Run(() => work(core, worker, cancel), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Engine.EngineException ex)
        {
            throw new ServiceException(ex.Message);
        }
        finally
        {
            _coreGate.Release();
        }
    }

    private StartupInfo RequireStartup() =>
        _startup ?? throw new ServiceException("La aplicación todavía no ha detectado la GPU.");

    private Engine.FrameSchedule Schedule(MediaInfo media, int targetFps)
    {
        (int num, int den) = RationalOf(media.Fps);
        try
        {
            return Engine.FrameSchedule.Create(num, den, targetFps);
        }
        catch (Engine.EngineException ex)
        {
            throw new ServiceException(ex.Message);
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

    private static Engine.ScaleRequest ToEngineScale(ScaleChoice scale) => scale.Kind switch
    {
        ScaleKind.Factor => new Engine.ScaleRequest.Factor(scale.Factor),
        ScaleKind.Exact => new Engine.ScaleRequest.Exact(scale.Width, scale.Height),
        _ => throw new ServiceException("Esta escala no se puede aplicar a una imagen."),
    };

    private static Engine.ImageFormat? ToEngineImageFormat(ImageFormatChoice choice) => choice switch
    {
        ImageFormatChoice.Png => Engine.ImageFormat.Png,
        ImageFormatChoice.Jpg => Engine.ImageFormat.Jpg,
        ImageFormatChoice.WebP => Engine.ImageFormat.WebP,
        _ => null,
    };

    private static Engine.VideoCodec ToEngineCodec(CodecChoice codec) =>
        codec == CodecChoice.H264 ? Engine.VideoCodec.H264 : Engine.VideoCodec.Hevc;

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

    private static string VideoCodecName(string codec) => codec.ToLowerInvariant() switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "av1" => "AV1",
        "vp9" => "VP9",
        "" => "desconocido",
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

    private void PurgePreviewFolder() => DeleteFolder(_previewRoot);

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
            throw new OperationCanceledException("La aplicación se está cerrando.");
        }
    }

    // Runs ffmpeg with the given arguments. Killed when cancelled; a non-zero exit is a ServiceException with the last stderr line.
    private static void RunFfmpeg(IReadOnlyList<string> arguments, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(Engine.FfmpegLocator.Find("ffmpeg.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        foreach (string argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using var process = Process.Start(psi) ?? throw new ServiceException("No se pudo iniciar ffmpeg.");
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Task drain = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);

        using var kill = cancel.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }
        });
        process.WaitForExit();
        drain.GetAwaiter().GetResult();
        string errors = stderr.GetAwaiter().GetResult();

        cancel.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            string last = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault()
                          ?? "sin detalles";
            throw new ServiceException("ffmpeg falló: " + last);
        }
    }

    private sealed class Relay<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
