using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

// The source filters of the decoder, run by ffmpeg on real clips: deinterlacing and the square-pixel resize.
public sealed class SourceFiltersDecodeTests : IDisposable
{
    private readonly VideoTestMedia _media = new();

    public void Dispose() => _media.Dispose();

    private static IReadOnlyList<string> Decoder(VideoInfo info, string path) =>
        FfmpegArguments.Decoder(path, info, null, null);

    // Bytes of one NV12 frame at the given size.
    private static int Nv12Size(int width, int height) => width * height * 3 / 2;

    // Mean absolute difference between each luma row and the next, over the first frame of the decoded bytes.
    private static double LineToLineDifference(byte[] nv12, int width, int height)
    {
        double sum = 0;
        long count = 0;
        for (int y = 0; y + 1 < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                sum += Math.Abs(nv12[(y + 1) * width + x] - nv12[y * width + x]);
                count++;
            }
        }
        return sum / count;
    }

    [Fact]
    public void Interlaced_source_keeps_its_frame_count()
    {
        VideoInfo info = VideoProbe.Probe(_media.Interlaced);
        Assert.True(info.IsInterlaced);

        byte[] filtered = FfTools.Run(Decoder(info, _media.Interlaced));
        byte[] raw = FfTools.Run(Decoder(info with { IsInterlaced = false }, _media.Interlaced));

        int frame = Nv12Size(info.Width, info.Height);
        Assert.Equal(0, filtered.Length % frame);
        Assert.Equal(raw.Length / frame, filtered.Length / frame);
    }

    [Fact]
    public void Deinterlaced_frame_has_less_line_to_line_difference_than_the_raw_frame()
    {
        VideoInfo info = VideoProbe.Probe(_media.Interlaced);
        int frame = Nv12Size(info.Width, info.Height);

        byte[] filtered = FfTools.Run(Decoder(info, _media.Interlaced));
        byte[] raw = FfTools.Run(Decoder(info with { IsInterlaced = false }, _media.Interlaced));

        double withFilter = LineToLineDifference(filtered[..frame], info.Width, info.Height);
        double withoutFilter = LineToLineDifference(raw[..frame], info.Width, info.Height);
        Assert.True(withFilter < withoutFilter, $"con filtro {withFilter:0.00}, sin filtro {withoutFilter:0.00}");
    }

    [Fact]
    public void Anamorphic_source_decodes_at_the_display_size()
    {
        VideoInfo info = VideoProbe.Probe(_media.Anamorphic);
        Assert.Equal((854, 480), (info.Width, info.Height));

        byte[] frames = FfTools.Run(Decoder(info, _media.Anamorphic));

        int frame = Nv12Size(854, 480);
        Assert.Equal(0, frames.Length % frame);
        Assert.Equal(info.EstimatedFrames, frames.Length / frame);
    }
}
