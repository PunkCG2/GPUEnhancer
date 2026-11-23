using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

/// Frame and sample counts of the edit graphs, measured with the real ffmpeg. Only the decoder and the audio graph
/// run here, not the encoder, so these tests need no GPU. The decoder writes NV12 frames of 320x240 (115200 bytes).
public sealed class EditFrameCountTests : IDisposable
{
    private const int FrameBytes = 320 * 240 * 3 / 2;

    private readonly VideoTestMedia _media = new();

    // Frames the decoder writes for the given arguments.
    private static long DecodedFrames(IReadOnlyList<string> args) => FfTools.Run(args).Length / FrameBytes;

    [Fact]
    public void Cpu_section_on_late_video_adds_its_frames_to_the_plain_count()
    {
        // The video starts 0.5 s late: the plain path fills the late start, 315 frames in all. A 10-frame 2x section
        // must add exactly 10 frames to that count; the CPU graph used to count the real frames and gave 310.
        string clip = _media.LateVideo;
        var info = VideoProbe.Probe(clip);
        long plain = DecodedFrames(FfmpegArguments.Decoder(clip, info, null, null));
        Assert.Equal(315, plain);

        var cpu = new[] { new SlowRange(100, 110, 2, SlowFrames.Ffmpeg) };
        long slowed = DecodedFrames(FfmpegArguments.Decoder(clip, info, null, null, cpuSlow: cpu));
        Assert.Equal(plain + 10, slowed);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 4)]
    [InlineData(2, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 2)]
    [InlineData(3, 4)]
    [InlineData(10, 4)]
    public void Cpu_piece_gives_factor_times_length_frames(int length, int factor)
    {
        // A 2 s clip at 30 fps has 60 frames. The section takes `length` frames at frame 10; the rest is unchanged.
        string clip = _media.Basic;
        var info = VideoProbe.Probe(clip);
        Assert.Equal(60, DecodedFrames(FfmpegArguments.Decoder(clip, info, null, null)));

        var cpu = new[] { new SlowRange(10, 10 + length, factor, SlowFrames.Ffmpeg) };
        long frames = DecodedFrames(FfmpegArguments.Decoder(clip, info, null, null, cpuSlow: cpu));

        Assert.Equal(60 + (factor - 1) * length, frames);
    }

    [Fact]
    public void Slow_section_with_late_audio_keeps_the_audio_as_long_as_the_video()
    {
        // Video 0 to 5 s, audio from 0.5 s. One 2x section at 1 to 2 s makes the export 6.0 s long; the audio must be
        // 6.0 s too. Without the leading alignment it was 5.5 s: the audio after the section played 0.5 s early.
        string clip = _media.LateAudio;
        var slow = new[] { new SlowRange(30, 60, 2) };
        string graph = EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Pitch);

        byte[] pcm = FfTools.Run(["-i", clip, "-i", clip, "-filter_complex", graph, "-map", "[aout]",
            "-f", "s16le", "-ac", "1", "-ar", "48000", "-"]);

        double seconds = pcm.Length / 2.0 / 48000;
        Assert.True(Math.Abs(seconds - 6.0) <= 0.01, $"audio {seconds:0.###} s");
    }

    public void Dispose() => _media.Dispose();
}
