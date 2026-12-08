using System.Text.RegularExpressions;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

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

    [Fact]
    public void Cpu_piece_on_copies_clip_has_factor_times_length_frames_and_no_copies()
    {
        // 4 s of testsrc2 at 21.4 fps repeated to 30 fps: about a third of the frames are copies. The 2x section at
        // 1 to 2 s (output frames 30 to 90) must come out with 30 more frames and none of them a copy.
        string clip = _media.CopiesClip("copies_frames.mp4");
        var info = VideoProbe.Probe(clip);
        byte[] plain = FfTools.Run(["-i", clip, "-f", "rawvideo", "-pix_fmt", "nv12", "-"]);
        Assert.Equal(120, plain.Length / FrameBytes);

        var cpu = new[] { new SlowRange(30, 60, 2, SlowFrames.Ffmpeg) };
        byte[] slowed = FfTools.Run(FfmpegArguments.Decoder(clip, info, null, null, cpuSlow: cpu));
        Assert.Equal(150, slowed.Length / FrameBytes);

        // The source section does have copies (or the check below means nothing).
        string plainRaw = WriteRaw("plain.yuv", plain);
        Assert.True(KeptFramesAfterMpdecimate(plainRaw, 30, 60) < 30, "el tramo original no tiene copias");

        // No frame of the whole section is a copy: the piece reads the frame after its end, so the last frames are
        // interpolated too (output frames 30 to 89, 60 kept).
        string slowedRaw = WriteRaw("slowed.yuv", slowed);
        Assert.Equal(60, KeptFramesAfterMpdecimate(slowedRaw, 30, 90));
    }

    [Fact]
    public void Last_frames_of_a_cpu_section_on_a_moving_clip_are_not_equal()
    {
        // The end of the section used to be clones of one frame. On a clean moving clip the last frames of a 2x section
        // (output 10 to 69) each differ from the one before.
        string clip = _media.Basic;
        var info = VideoProbe.Probe(clip);
        var cpu = new[] { new SlowRange(10, 40, 2, SlowFrames.Ffmpeg) };
        byte[] slowed = FfTools.Run(FfmpegArguments.Decoder(clip, info, null, null, cpuSlow: cpu));

        for (int j = 65; j < 70; j++)
        {
            double jump = MeanAbsDiff(slowed, (j - 1) * FrameBytes, j * FrameBytes, 320 * 240);
            Assert.True(jump > 0, $"el fotograma {j} es igual al anterior");
        }
    }

    [Fact]
    public void Cpu_piece_across_the_cut_keeps_the_cut_as_sharp_as_the_original()
    {
        // 3 s still, then 2 s of motion. The 2x section at 2.5 to 3.5 s crosses the cut at 3 s. The jump between the
        // last still frame and the first moving frame must match the original's within 10 %: no transition.
        string clip = _media.StillThenCutClip("still_cut_frames.mp4");
        var info = VideoProbe.Probe(clip);
        // Both sides are decoded as NV12, as the decoder delivers them: gray conversion shifts the luma by about 2 levels.
        const int lumaBytes = 320 * 240;

        byte[] original = FfTools.Run(["-i", clip, "-f", "rawvideo", "-pix_fmt", "nv12", "-"]);
        Assert.Equal(150, original.Length / FrameBytes);
        double originalJump = MeanAbsDiff(original, 89 * FrameBytes, 90 * FrameBytes, lumaBytes);

        var cpu = new[] { new SlowRange(75, 105, 2, SlowFrames.Ffmpeg) };
        byte[] slowed = FfTools.Run(FfmpegArguments.Decoder(clip, info, null, null, cpuSlow: cpu));
        Assert.Equal(180, slowed.Length / FrameBytes);

        // The section is output frames 75 to 134. The cut is its largest jump between two frames of Y.
        int cut = 0;
        double cutJump = -1;
        for (int j = 76; j < 135; j++)
        {
            double jump = MeanAbsDiff(slowed, (j - 1) * FrameBytes, j * FrameBytes, lumaBytes);
            if (jump > cutJump)
            {
                cutJump = jump;
                cut = j;
            }
        }

        double ratio = cutJump / originalJump;
        Assert.True(Math.Abs(ratio - 1) <= 0.10, $"salto en el corte {cutJump:0.##} (fotograma {cut}), original {originalJump:0.##}");
    }

    // Mean absolute difference of two luma planes of `length` bytes each, from a and b in the same buffer.
    private static double MeanAbsDiff(byte[] buffer, int a, int b, int length)
    {
        long sum = 0;
        for (int i = 0; i < length; i++)
            sum += Math.Abs(buffer[a + i] - buffer[b + i]);
        return sum / (double)length;
    }

    private string WriteRaw(string name, byte[] nv12)
    {
        string path = Path.Combine(_media.Dir, name);
        File.WriteAllBytes(path, nv12);
        return path;
    }

    // Frames of [from, to) of a 320x240 NV12 raw file that mpdecimate=max=2 keeps: showinfo prints one line per kept frame.
    private static int KeptFramesAfterMpdecimate(string rawPath, int from, int to)
    {
        string stderr = FfTools.Stderr(["-f", "rawvideo", "-pix_fmt", "nv12", "-s", "320x240", "-r", "30", "-i", rawPath,
            "-vf", $"trim=start_frame={from}:end_frame={to},mpdecimate=max={CopyGaps.MaxCopies},showinfo",
            "-f", "null", "-"]);
        return Regex.Matches(stderr, "pts_time:").Count;
    }

    public void Dispose() => _media.Dispose();
}
