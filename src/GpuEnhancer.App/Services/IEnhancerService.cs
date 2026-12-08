using Engine = GpuEnhancer.Engine;

namespace GpuEnhancer.App.Services;

public interface IEnhancerService : IAsyncDisposable
{
    // Runs the startup. Called again after a successful ffmpeg download: the core is kept and only the check of ffmpeg is
    // made again (StartupInfo.FfmpegMissing).
    Task<StartupInfo> InitializeAsync(CancellationToken cancel);
    // The source of the ffmpeg download, for the panel.
    DownloadSource FfmpegDownloadSource { get; }
    // Downloads ffmpeg into the application's folder (or the per-user one). Reports bytes received; throws
    // ServiceException with the reason when it fails. Cancelling leaves no partial copy.
    Task DownloadFfmpegAsync(IProgress<Engine.DownloadProgress> progress, CancellationToken cancel);
    Task<MediaInfo> ProbeAsync(string path, CancellationToken cancel);
    // Final size for these options. Throws ServiceException with the reason when not allowed.
    (int Width, int Height) ComputeSize(MediaInfo media, ScaleChoice scale, MethodChoice method);
    // Output frame rate for a target, as text ("59.94"), or throws ServiceException with the reason.
    string DescribeTargetFps(MediaInfo media, int targetFps);
    // File name only (no folder, no uniqueness): "clip_2x_60fps.mp4". The folder comes from the batch.
    string SuggestOutputName(JobRequest request);
    // Videos run one at a time. Pictures may run several at once: up to MaxParallelImages calls may be in flight.
    Task<ProcessResult> ProcessAsync(JobRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel);
    // Runs an edit export (one video, cropped, with its slow sections and volume). Runs alone, like a video.
    Task<ProcessResult> EditAsync(EditRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel);
    // The output path suggested for an edit of this source: "<stem>_edit.mp4" next to it, made unique.
    string SuggestEditPath(string sourcePath);
    // How many pictures the queue may process at once (1 = one after another).
    int MaxParallelImages { get; }
    Task<PreviewResult> PreviewAsync(JobRequest request, TimeSpan cursor, CancellationToken cancel);
    // Whether AV1 can be encoded here: asked once after startup and again after an ffmpeg download. Runs off the UI
    // thread; false when ffmpeg is missing. Never throws.
    Task<bool> Av1AvailableAsync(CancellationToken cancel);
    // Whether the generative method can be used now, and why not. Asked again after a failed job or preview, since a
    // model that cannot be opened is only known then.
    (bool Available, string? Reason) GenerativeStatus();
}
