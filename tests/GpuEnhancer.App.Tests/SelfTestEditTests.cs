using System.IO;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The --edit case of the command-line self-test, run in process with FakeEnhancerService (no GPU, no ffmpeg).
public sealed class SelfTestEditTests
{
    private static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "gpuenh-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    // The fixed edit of --edit: trim 2-6 s, slow section 3-4 s at 2x with CPU frames, crop 9:16, volume 50, pitch audio.
    [Fact]
    public async Task Edit_selftest_builds_the_expected_request()
    {
        string folder = NewFolder();
        string output = Path.Combine(folder, "salida");
        var fake = Samples.NewFake();
        var console = new StringWriter();
        TextWriter previous = Console.Out;
        try
        {
            Console.SetOut(console);
            Task<int> run = SelfTest.RunAsync(["--selftest", "--edit", "--out", output, Samples.Clip], _ => fake);
            await Wait.UntilAsync(() => fake.EditCalls.Count == 1, "exportación");

            EditRequest request = fake.EditCalls[0].Request;
            Assert.Equal(TimeSpan.FromSeconds(2), request.Start);
            Assert.Equal(TimeSpan.FromSeconds(4), request.Duration);
            Assert.Equal(
                new[] { (TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), 2, true) },
                request.Slow.ToArray());
            Assert.NotNull(request.Crop);
            var crop = request.Crop!.Value;
            // The crop is kept to even pixels (404x720 from 1280x720): the ratio is 9:16 within 1 %.
            Assert.True(Math.Abs(crop.W / (double)crop.H - 9.0 / 16) < 0.01, $"crop {crop.W}x{crop.H}");
            Assert.Equal(50, request.Volume);
            Assert.Equal(SlowAudioChoice.Pitch, request.SlowAudio);
            Assert.Equal(Path.Combine(Path.GetFullPath(output), "clip_edit.mp4"), request.OutputPath);

            fake.EditCalls[0].Complete(new ProcessResult(request.OutputPath, 405, 720, TimeSpan.Zero, 0, 0, []));
            int code = await run;

            Assert.Equal(0, code);
            Assert.Contains("Listo: " + request.OutputPath, console.ToString());
        }
        finally
        {
            Console.SetOut(previous);
            Directory.Delete(folder, recursive: true);
        }
    }

    // --edit takes one video, an output folder and --lang only: anything else is a usage error (exit 2, nothing started).
    [Theory]
    [InlineData("--fps", "60")]
    [InlineData("--scale", "2")]
    [InlineData("--method", "vsr")]
    [InlineData("--intensity", "50")]
    [InlineData("--hdr")]
    [InlineData("--hdr-contrast", "120")]
    [InlineData(@"C:\x\otro.mp4")]
    public async Task Edit_selftest_usage_errors(params string[] extra)
    {
        var fake = Samples.NewFake();
        var errors = new StringWriter();
        TextWriter previous = Console.Error;
        int code;
        try
        {
            Console.SetError(errors);
            code = await SelfTest.RunAsync(["--selftest", "--edit", "--out", @"C:\x\salida", Samples.Clip, .. extra], _ => fake);
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.Equal(2, code);
        Assert.Equal(0, fake.InitializeCount);
        Assert.Empty(fake.EditCalls);
        Assert.Contains("--edit", errors.ToString());
    }

    [Theory]
    [InlineData("--selftest", "--edit", "--out")]
    [InlineData("--selftest", "--edit", "--out", @"C:\x\salida")]
    public async Task Edit_selftest_without_input_or_out_is_a_usage_error(params string[] args)
    {
        var fake = Samples.NewFake();
        int code;
        var errors = new StringWriter();
        TextWriter previous = Console.Error;
        try
        {
            Console.SetError(errors);
            code = await SelfTest.RunAsync(args, _ => fake);
        }
        finally
        {
            Console.SetError(previous);
        }

        Assert.Equal(2, code);
        Assert.Equal(0, fake.InitializeCount);
        Assert.Empty(fake.EditCalls);
    }
}
