using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class CopyDetectorTests : IDisposable
{
    private const int W = 64;
    private const int H = 48;
    // A real clip from tests\media (not versioned), found from the test output folder up to the repository root.
    private static readonly string RealClip = Path.Combine(RepositoryRoot(), "tests", "media", "ivaaaaaa.mp4");

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GpuEnhancer.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("GpuEnhancer.sln not found above the test output folder.");
    }

    private readonly VideoTestMedia _media = new();

    [Fact]
    public void Same_frame_is_a_copy()
    {
        byte[] frame = RandomNv12(W, H, 1);

        Assert.True(CopyDetector.IsCopy(frame, frame, W, H));
    }

    [Fact]
    public void One_block_over_hi_is_not_a_copy()
    {
        byte[] reference = RandomNv12(W, H, 2);
        byte[] frame = (byte[])reference.Clone();
        // Luma block 8x8 at (16,16), +13 per pixel: SAD 832, over the 768 limit. x=16 is inside the scan (x starts at 8).
        for (int y = 16; y < 24; y++)
            for (int x = 16; x < 24; x++)
                frame[y * W + x] += 13;

        Assert.False(CopyDetector.IsCopy(frame, reference, W, H));
    }

    [Fact]
    public void Chroma_change_alone_is_not_a_copy()
    {
        byte[] reference = RandomNv12(W, H, 3);
        byte[] frame = (byte[])reference.Clone();
        // NV12 stores U then V in pairs after the luma plane: V is every odd byte. +40 on each V sample gives chroma SAD 2560.
        for (int i = W * H + 1; i < frame.Length; i += 2)
            frame[i] += 40;

        Assert.False(CopyDetector.IsCopy(frame, reference, W, H));
    }

    [Fact]
    public void Wrong_size_or_odd_dimensions_throw()
    {
        byte[] frame = RandomNv12(W, H, 4);

        Assert.Throws<ArgumentException>(() => CopyDetector.IsCopy(frame.AsSpan(0, frame.Length - 1), frame, W, H));
        Assert.Throws<ArgumentException>(() => CopyDetector.IsCopy(frame, frame, 63, H));
        Assert.Throws<ArgumentException>(() => CopyDetector.IsCopy(frame, frame, W, 0));
    }

    [Fact]
    public void Matches_mpdecimate_on_a_clip_with_copies()
    {
        string clip = _media.CopiesClip("copies.mp4");

        AssertMatchesMpdecimate(clip, seconds: null);
    }

    [Fact]
    public void Matches_mpdecimate_on_the_first_six_seconds_of_ivaaaaaa()
    {
        Assert.True(File.Exists(RealClip), $"Falta el clip de prueba: {RealClip}");

        AssertMatchesMpdecimate(RealClip, seconds: 6);
    }

    [Fact]
    public void Still_then_cut_clip_has_copies_before_the_cut_only()
    {
        string clip = _media.StillThenCutClip("still_then_cut.mp4");
        var frames = new List<byte[]>();
        ForEachNv12Frame(clip, null, 320, 240, frame => frames.Add(frame.ToArray()));

        Assert.Equal(150, frames.Count);
        Assert.True(CopyDetector.IsCopy(frames[89], frames[0], 320, 240));
        Assert.False(CopyDetector.IsCopy(frames[90], frames[0], 320, 240));
    }


    /// Compares CopyDetector against ffmpeg mpdecimate=max=2: same kept frames, frame index at 30 fps.
    private static void AssertMatchesMpdecimate(string clip, int? seconds)
    {
        List<int> expected = MpdecimateKeptFrames(clip, seconds);
        (List<int> actual, int total) = CopyDetectorKeptFrames(clip, seconds);

        Assert.True(actual.Count < total, "El clip no tiene copias: la prueba no dice nada.");
        Assert.Equal(expected, actual);
    }

    /// Kept frame indices reported by ffmpeg's showinfo after mpdecimate=max=2.
    private static List<int> MpdecimateKeptFrames(string clip, int? seconds)
    {
        var args = new List<string>();
        if (seconds is int s) args.AddRange(["-t", s.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", clip, "-vf", "mpdecimate=max=2,showinfo", "-f", "null", "-"]);
        string stderr = FfTools.Stderr(args);

        var kept = new List<int>();
        foreach (Match m in Regex.Matches(stderr, @"pts_time:(\S+)"))
        {
            double t = double.Parse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            kept.Add((int)Math.Round(t * 30, MidpointRounding.AwayFromZero));
        }
        return kept;
    }

    /// Kept frame indices when frames are dropped like mpdecimate=max=2: each frame is compared with the last kept
    /// one, and after two drops in a row the next frame is kept whatever it is.
    private static (List<int> Kept, int Total) CopyDetectorKeptFrames(string clip, int? seconds)
    {
        VideoInfo info = VideoProbe.Probe(clip);
        var kept = new List<int>();
        byte[]? reference = null;
        int dropRun = 0;
        int index = 0;
        ForEachNv12Frame(clip, seconds, info.Width, info.Height, frame =>
        {
            bool keep = reference is null || dropRun >= 2 || !CopyDetector.IsCopy(frame, reference, info.Width, info.Height);
            if (keep)
            {
                kept.Add(index);
                reference = frame.ToArray();
                dropRun = 0;
            }
            else
            {
                dropRun++;
            }
            index++;
        });
        return (kept, index);
    }

    /// Streams the decoded NV12 frames of a clip from ffmpeg, one buffer at a time. The buffer is reused between calls.
    private static void ForEachNv12Frame(string clip, int? seconds, int width, int height, Action<byte[]> onFrame)
    {
        var args = new List<string> { "-v", "error" };
        if (seconds is int s) args.AddRange(["-t", s.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", clip, "-f", "rawvideo", "-pix_fmt", "nv12", "-"]);

        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffmpeg.exe"))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffmpeg.");
        p.StandardInput.Close();
        Task<string> err = p.StandardError.ReadToEndAsync();
        byte[] frame = new byte[width * height * 3 / 2];
        Stream stdout = p.StandardOutput.BaseStream;
        while (stdout.ReadAtLeast(frame, frame.Length, throwOnEndOfStream: false) == frame.Length)
            onFrame(frame);
        p.WaitForExit();
        string errText = err.GetAwaiter().GetResult();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"ffmpeg de prueba falló ({p.ExitCode}): {errText}"));
    }

    /// A frame of random NV12 samples in 0..199, so that adding up to 40 never wraps around.
    private static byte[] RandomNv12(int width, int height, int seed)
    {
        var frame = new byte[width * height * 3 / 2];
        var rng = new Random(seed);
        for (int i = 0; i < frame.Length; i++)
            frame[i] = (byte)rng.Next(0, 200);
        return frame;
    }

    public void Dispose() => _media.Dispose();
}
