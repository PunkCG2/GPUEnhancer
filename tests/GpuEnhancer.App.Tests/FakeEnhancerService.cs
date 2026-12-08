using System.Globalization;
using GpuEnhancer.App.Services;
using Engine = GpuEnhancer.Engine;

namespace GpuEnhancer.App.Tests;

// Fake of IEnhancerService. Applies the same size and fps rules as the real service
// (see plan Task 2). Process and preview calls are recorded and completed by the test.
public sealed class FakeEnhancerService : IEnhancerService
{
    private readonly object _gate = new();
    private readonly List<ProcessCall> _processCalls = new();
    private readonly List<PreviewCall> _previewCalls = new();

    public StartupInfo Startup { get; set; } =
        new("RTX 5070 Ti", "571.00", true, null, true, null, 4, 16384, true, null, HdrAvailable: true);

    public Exception? InitializeException { get; set; }

    // How many times the startup ran (the first one and every run after a download).
    public int InitializeCount { get; private set; }

    // The source of the ffmpeg download as the panel shows it.
    public DownloadSource FfmpegDownloadSource { get; set; } = new("github.com", 119_467_219);

    // Every download started, in order. A test completes, fails or observes each one.
    public List<DownloadCall> DownloadCalls { get; } = new();

    // What GenerativeStatus reports now. A test changes it to model a generative model that stopped working.
    public bool GenerativeAvailable { get; set; } = true;

    public string? GenerativeReason { get; set; }

    // What Av1AvailableAsync reports. Tests set it to model a machine with or without an AV1 encoder.
    public bool Av1 { get; set; }

    public Task<bool> Av1AvailableAsync(CancellationToken cancel) => Task.FromResult(Av1);

    public (bool Available, string? Reason) GenerativeStatus() =>
        (GenerativeAvailable, GenerativeAvailable ? null : GenerativeReason);

    // Medios que ProbeAsync devuelve, por ruta. Cualquier otra ruta lanza ServiceException.
    public Dictionary<string, MediaInfo> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    // When true, PreviewAsync ignores its cancellation token and only completes when the test says so.
    public bool StubbornPreview { get; set; }

    public int DisposeCount { get; private set; }

    public List<string> ProbedPaths { get; } = new();

    public IReadOnlyList<ProcessCall> ProcessCalls
    {
        get { lock (_gate) return _processCalls.ToArray(); }
    }

    public IReadOnlyList<PreviewCall> PreviewCalls
    {
        get { lock (_gate) return _previewCalls.ToArray(); }
    }

    public Task<StartupInfo> InitializeAsync(CancellationToken cancel)
    {
        InitializeCount++;
        if (InitializeException is { } error)
        {
            return Task.FromException<StartupInfo>(error);
        }
        return Task.FromResult(Startup);
    }

    // Completes when the test says so. A success makes ffmpeg present, as the real download does.
    public Task DownloadFfmpegAsync(IProgress<Engine.DownloadProgress> progress, CancellationToken cancel)
    {
        var call = new DownloadCall(progress, cancel, () => Startup = Startup with { FfmpegMissing = false });
        lock (_gate) DownloadCalls.Add(call);
        cancel.Register(() => call.Completion.TrySetCanceled(cancel));
        return call.Completion.Task;
    }

    // Probes held by a test: the probe of the path waits until the test completes the returned source.
    private readonly Dictionary<string, TaskCompletionSource<MediaInfo>> _heldProbes = new(StringComparer.OrdinalIgnoreCase);

    public TaskCompletionSource<MediaInfo> HoldProbe(string path)
    {
        var held = new TaskCompletionSource<MediaInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate) _heldProbes[path] = held;
        return held;
    }

    public Task<MediaInfo> ProbeAsync(string path, CancellationToken cancel)
    {
        TaskCompletionSource<MediaInfo>? held;
        lock (_gate)
        {
            ProbedPaths.Add(path);
            _heldProbes.TryGetValue(path, out held);
        }
        // Without ffmpeg nothing can be probed, as in the real service.
        if (Startup.FfmpegMissing)
        {
            return Task.FromException<MediaInfo>(new ServiceException("ffprobe no encontrado."));
        }
        if (held is not null)
        {
            return held.Task;
        }
        if (Files.TryGetValue(path, out var media))
        {
            return Task.FromResult(media);
        }
        return Task.FromException<MediaInfo>(
            new ServiceException("El archivo no es una imagen ni un video admitido."));
    }

    public (int Width, int Height) ComputeSize(MediaInfo media, ScaleChoice scale, MethodChoice method)
    {
        // Generative and mixed: 4x at most, 8192 px per side, and an input of at most 2048 px per side.
        bool generative = method is MethodChoice.Generative or MethodChoice.Mixed;
        if (generative && Math.Max(media.Width, media.Height) > 2048)
        {
            throw new ServiceException("El escalado generativo admite entradas de hasta 2048 píxeles por lado.");
        }
        double maxScale = generative ? 4 : Startup.MaxScale;
        int maxDimension = generative ? 8192 : Startup.MaxDimension;

        int width;
        int height;
        switch (scale.Kind)
        {
            case ScaleKind.None:
                width = Even(media, media.Width);
                height = Even(media, media.Height);
                break;

            case ScaleKind.Factor:
                if (scale.Factor < 1)
                {
                    throw new ServiceException("El tamaño es menor que el original.");
                }
                if (scale.Factor > maxScale)
                {
                    throw new ServiceException($"El factor máximo es {maxScale.ToString(CultureInfo.InvariantCulture)}x.");
                }
                width = Even(media, (int)Math.Round(media.Width * scale.Factor, MidpointRounding.AwayFromZero));
                height = Even(media, (int)Math.Round(media.Height * scale.Factor, MidpointRounding.AwayFromZero));
                break;

            case ScaleKind.Exact:
                // Fit inside the requested box, keeping the aspect of the source.
                double fit = Math.Min((double)scale.Width / media.Width, (double)scale.Height / media.Height);
                if (fit < 1)
                {
                    throw new ServiceException("El tamaño pedido es menor que el original.");
                }
                if (fit > maxScale)
                {
                    throw new ServiceException($"El tamaño pedido supera {maxScale.ToString(CultureInfo.InvariantCulture)}x el original.");
                }
                width = Even(media, (int)Math.Round(media.Width * fit, MidpointRounding.AwayFromZero));
                height = Even(media, (int)Math.Round(media.Height * fit, MidpointRounding.AwayFromZero));
                break;

            default:
                throw new ServiceException("Escala desconocida.");
        }

        if (width > maxDimension || height > maxDimension)
        {
            throw new ServiceException($"La dimensión máxima es {maxDimension} píxeles por lado.");
        }
        return (width, height);
    }

    public string DescribeTargetFps(MediaInfo media, int targetFps)
    {
        if (media.Kind != MediaKind.Video)
        {
            throw new ServiceException("Las imágenes no tienen fotogramas.");
        }
        if (media.Fps >= targetFps - 1e-9)
        {
            throw new ServiceException(
                $"El video ya tiene {media.Fps.ToString("0.##", CultureInfo.InvariantCulture)} fps; no hace falta añadir fotogramas.");
        }
        int multiple = (int)Math.Round(targetFps / media.Fps, MidpointRounding.AwayFromZero);
        double output = media.Fps * multiple;
        if (multiple >= 1 && Math.Abs(output - targetFps) / targetFps < 0.002)
        {
            return output.ToString("0.##", CultureInfo.InvariantCulture);
        }
        return targetFps.ToString(CultureInfo.InvariantCulture);
    }

    public string SuggestOutputName(JobRequest request)
    {
        var media = request.Media;
        string name = Path.GetFileNameWithoutExtension(media.Path);

        var parts = new List<string>();
        switch (request.Scale.Kind)
        {
            case ScaleKind.Factor:
                parts.Add(request.Scale.Factor.ToString("0.##", CultureInfo.InvariantCulture) + "x");
                break;
            case ScaleKind.Exact:
                parts.Add($"{request.Scale.Width}x{request.Scale.Height}");
                break;
        }
        if (request.TargetFps is { } fps)
        {
            parts.Add($"{fps}fps");
        }
        if (request.Hdr is not null)
        {
            parts.Add("hdr");
        }
        string label = string.Join("_", parts);
        string stem = label.Length == 0 ? name : $"{name}_{label}";

        string extension = media.Kind == MediaKind.Video ? "mp4" : request.ImageFormat switch
        {
            ImageFormatChoice.Png => "png",
            ImageFormatChoice.Jpg => "jpg",
            ImageFormatChoice.WebP => "webp",
            _ => Path.GetExtension(media.Path).TrimStart('.'),
        };
        return $"{stem}.{extension}";
    }

    // One after another unless a test asks for more.
    public int MaxParallelImages { get; set; } = 1;

    public Task<ProcessResult> ProcessAsync(JobRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel)
    {
        var call = new ProcessCall(request, progress, cancel);
        lock (_gate) _processCalls.Add(call);
        cancel.Register(() => call.Completion.TrySetCanceled(cancel));
        return call.Completion.Task;
    }

    // Every edit export started, in order. A test completes or fails each one.
    public List<EditCall> EditCalls { get; } = new();

    public Task<ProcessResult> EditAsync(EditRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel)
    {
        var call = new EditCall(request, progress, cancel);
        lock (_gate) EditCalls.Add(call);
        cancel.Register(() => call.Completion.TrySetCanceled(cancel));
        return call.Completion.Task;
    }

    // Same rule as the real service: the stem plus "_edit.mp4" next to the source.
    public string SuggestEditPath(string sourcePath) =>
        Path.Combine(Path.GetDirectoryName(sourcePath) ?? string.Empty,
            Path.GetFileNameWithoutExtension(sourcePath) + "_edit.mp4");

    public Task<PreviewResult> PreviewAsync(JobRequest request, TimeSpan cursor, CancellationToken cancel)
    {
        var call = new PreviewCall(request, cursor, cancel);
        lock (_gate) _previewCalls.Add(call);
        if (!StubbornPreview)
        {
            cancel.Register(() => call.Completion.TrySetCanceled(cancel));
        }
        return call.Completion.Task;
    }

    // When set, the disposal fails with it (the native core could not be freed).
    public Exception? DisposeException { get; set; }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        if (DisposeException is { } error)
        {
            return ValueTask.FromException(error);
        }
        return ValueTask.CompletedTask;
    }

    private static int Even(MediaInfo media, int value)
    {
        if (media.Kind != MediaKind.Video)
        {
            return value;
        }
        return Math.Max(2, value - value % 2);
    }

    public sealed class DownloadCall
    {
        private readonly Action _onSuccess;

        internal DownloadCall(IProgress<Engine.DownloadProgress> progress, CancellationToken token, Action onSuccess)
        {
            Progress = progress;
            Token = token;
            _onSuccess = onSuccess;
        }

        public IProgress<Engine.DownloadProgress> Progress { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource<bool> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Report(long received, long total) => Progress.Report(new Engine.DownloadProgress(received, total));

        public void Succeed()
        {
            _onSuccess();
            Completion.TrySetResult(true);
        }

        public void Fail(Exception error) => Completion.TrySetException(error);
    }

    public sealed class ProcessCall
    {
        internal ProcessCall(JobRequest request, IProgress<ProgressInfo> progress, CancellationToken token)
        {
            Request = request;
            Progress = progress;
            Token = token;
        }

        public JobRequest Request { get; }
        public IProgress<ProgressInfo> Progress { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource<ProcessResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Report(long done, long total, double framesPerSecond) =>
            Progress.Report(new ProgressInfo(done, total, framesPerSecond, TimeSpan.Zero));

        public void Complete(ProcessResult result) => Completion.TrySetResult(result);

        public void Fail(Exception error) => Completion.TrySetException(error);
    }

    public sealed class EditCall
    {
        internal EditCall(EditRequest request, IProgress<ProgressInfo> progress, CancellationToken token)
        {
            Request = request;
            Progress = progress;
            Token = token;
        }

        public EditRequest Request { get; }
        public IProgress<ProgressInfo> Progress { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource<ProcessResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete(ProcessResult result) => Completion.TrySetResult(result);

        public void Fail(Exception error) => Completion.TrySetException(error);
    }

    public sealed class PreviewCall
    {
        internal PreviewCall(JobRequest request, TimeSpan cursor, CancellationToken token)
        {
            Request = request;
            Cursor = cursor;
            Token = token;
        }

        public JobRequest Request { get; }
        public TimeSpan Cursor { get; }
        public CancellationToken Token { get; }
        public TaskCompletionSource<PreviewResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Complete(PreviewResult result) => Completion.TrySetResult(result);

        public void Fail(Exception error) => Completion.TrySetException(error);
    }
}
