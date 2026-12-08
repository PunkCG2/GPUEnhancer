namespace GpuEnhancer.Engine;

/// Upscales a video file. The output is always MP4 with the audio of the source.
public interface IVideoPipeline
{
    VideoResult Run(VideoJob job, IProgress<VideoProgress>? progress = null, CancellationToken cancel = default);
}
