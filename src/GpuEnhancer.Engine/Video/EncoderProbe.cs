using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;

namespace GpuEnhancer.Engine;

/// Whether this machine can encode AV1 with NVENC. The encoder list is not enough on its own: a driver that is too old
/// can list av1_nvenc and still fail, so a one-frame test encode decides.
public static class EncoderProbe
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    // One answer per ffmpeg path for the life of the process. The test encode takes time, so it is not repeated.
    private static readonly ConcurrentDictionary<string, bool> Results = new(StringComparer.OrdinalIgnoreCase);

    /// True when this ffmpeg lists av1_nvenc and encodes one small frame with it (exit code 0). Cached per ffmpeg
    /// path for the process. Never throws: any failure or a 10 s timeout is false.
    public static bool Av1Available(FfmpegLocation ffmpeg)
    {
        ArgumentNullException.ThrowIfNull(ffmpeg);
        return Results.GetOrAdd(ffmpeg.FfmpegPath, Probe);
    }

    /// The probe with its two inputs given by the caller: the encoder list (null when unknown) and the test encode,
    /// which runs only when the list names av1_nvenc.
    internal static bool Av1Available(string? encoders, Func<bool> testEncode)
    {
        if (encoders is null || !FfmpegProvider.ListsEncoder(encoders, "av1_nvenc")) return false;
        return testEncode();
    }

    private static bool Probe(string ffmpegPath)
    {
        try
        {
            return Av1Available(FfmpegProvider.EncodersOf(ffmpegPath), () => TestEncode(ffmpegPath));
        }
        catch (Exception)
        {
            // Any failure means the encoder is not usable here; the probe never throws.
            return false;
        }
    }

    // Encodes one black frame with av1_nvenc, the way RunEncoders reads ffmpeg: no window, stdin closed, and the
    // process killed when it does not finish in time.
    private static bool TestEncode(string ffmpegPath)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = PipedProcess.StartInfo(ffmpegPath,
                [
                    "-v", "error", "-f", "lavfi", "-i", "color=black:s=640x360:d=0.1", "-frames:v", "1",
                    "-c:v", "av1_nvenc", "-f", "null", "-",
                ]),
            };
            if (!process.Start()) return false;

            process.StandardInput.Close();
            _ = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)TestTimeout.TotalMilliseconds))
            {
                FfmpegRunner.Kill(process);
                return false;
            }
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            // Not an executable, or it could not be started or read: AV1 is not available.
            return false;
        }
    }
}
