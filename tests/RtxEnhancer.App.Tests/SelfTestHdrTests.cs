using System.IO;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The --hdr options of the batch command-line self-test, in process with FakeEnhancerService (no GPU, no ffmpeg).
public sealed class SelfTestHdrTests
{
    // Runs the batch with the fake service and returns the exit code and what was written to the two consoles.
    private static async Task<(int Code, string Out, string Err, FakeEnhancerService Fake)> RunBatchAsync(
        FakeEnhancerService fake, params string[] options)
    {
        string folder = Path.Combine(Path.GetTempPath(), "rtxenh-selftest-hdr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        // The batch checks that the input exists, so the clip is a real file that the fake service also knows.
        string input = Path.Combine(folder, "clip.mp4");
        File.WriteAllBytes(input, [0]);
        fake.Files[input] = Samples.Video(input, 1280, 720, 30, 120);
        var output = new StringWriter();
        var errors = new StringWriter();
        TextWriter previousOut = Console.Out;
        TextWriter previousErr = Console.Error;
        try
        {
            Console.SetOut(output);
            Console.SetError(errors);
            int code = await SelfTest.RunAsync(
                new[] { "--selftest", "--out", Path.Combine(folder, "lote"), input }.Concat(options).ToArray(),
                _ => fake);
            return (code, output.ToString(), errors.ToString(), fake);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    // The service does not offer the HDR conversion: the self-test fails with the row's reason, and nothing is processed.
    [Fact]
    public async Task Hdr_not_offered_fails_with_the_row_reason()
    {
        var fake = Samples.NewFake();
        fake.Startup = fake.Startup with { HdrAvailable = false, HdrReason = "Motivo de prueba HDR" };

        (int code, _, string errors, _) = await RunBatchAsync(fake, "--hdr");

        Assert.Equal(1, code);
        Assert.Contains("Motivo de prueba HDR", errors, StringComparison.Ordinal);
        Assert.Empty(fake.ProcessCalls);
    }

    // A setting is snapped to its step by the row (105 becomes 110): the self-test refuses it instead of changing it.
    [Fact]
    public async Task Hdr_setting_that_would_be_snapped_fails()
    {
        var fake = Samples.NewFake();

        (int code, _, string errors, _) = await RunBatchAsync(fake, "--hdr", "--hdr-contrast", "105");

        Assert.Equal(1, code);
        Assert.False(string.IsNullOrWhiteSpace(errors));
        Assert.Empty(fake.ProcessCalls);
    }
}
