namespace RtxEnhancer.App.Services;

public interface IEnhancerService : IAsyncDisposable
{
    Task<StartupInfo> InitializeAsync(CancellationToken cancel);
    Task<MediaInfo> ProbeAsync(string path, CancellationToken cancel);
    // Final size for these options. Throws ServiceException with the reason when not allowed.
    (int Width, int Height) ComputeSize(MediaInfo media, ScaleChoice scale, MethodChoice method);
    // Output frame rate for a target, as text ("59.94"), or throws ServiceException with the reason.
    string DescribeTargetFps(MediaInfo media, int targetFps);
    // File name only (no folder, no uniqueness): "clip_2x_60fps.mp4". The folder comes from the batch.
    string SuggestOutputName(JobRequest request);
    Task<ProcessResult> ProcessAsync(JobRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel);
    Task<PreviewResult> PreviewAsync(JobRequest request, TimeSpan cursor, CancellationToken cancel);
}
