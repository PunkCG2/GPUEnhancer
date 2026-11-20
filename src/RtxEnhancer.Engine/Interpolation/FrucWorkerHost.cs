namespace RtxEnhancer.Engine;

/// The loop of a FRUC lane process: reads the startup request, creates the FRUC instance, then answers frame
/// requests until the input ends. Used by the real worker and by the fake one (tests\RtxEnhancer.FakeWorker).
public static class FrucWorkerHost
{
    /// Returns the process exit code: 0 when the input ended cleanly, 1 after any error. An error is sent to the
    /// engine as a non-zero status with its message before returning.
    public static int Run(Stream input, Stream output, Func<int, int, PixelFormat, ColorSpace, IFruc> createFruc)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(createFruc);

        FrucWorkerProtocol.StartupRequest startup;
        try
        {
            startup = FrucWorkerProtocol.ReadStartup(input);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
        {
            FrucWorkerProtocol.WriteStatus(output, 1, ex.Message);
            return 1;
        }

        IFruc fruc;
        try
        {
            fruc = createFruc(startup.Width, startup.Height, startup.Format, startup.ColorSpace);
        }
        catch (Exception ex)
        {
            FrucWorkerProtocol.WriteStatus(output, 1, ex.Message);
            return 1;
        }

        using (fruc)
        {
            FrucWorkerProtocol.WriteStatus(output, 0);
            int frameBytes = FrameLayout.ByteCount(startup.Format, startup.Width, startup.Height);
            var frame = new byte[frameBytes];
            var pixels = new byte[frameBytes];

            try
            {
                while (FrucWorkerProtocol.ReadFrameHeader(input, out double timestampMs, out double outTimestampMs))
                {
                    FrucWorkerProtocol.ReadExactly(input, frame);
                    bool skip = double.IsNaN(outTimestampMs);

                    bool repeated;
                    try
                    {
                        repeated = fruc.Process(frame, timestampMs, outTimestampMs,
                            skip ? Span<byte>.Empty : pixels.AsSpan(), skip);
                    }
                    catch (Exception ex)
                    {
                        FrucWorkerProtocol.WriteStatus(output, 1, ex.Message);
                        return 1;
                    }

                    if (skip)
                        FrucWorkerProtocol.WriteStatus(output, 0);
                    else
                        FrucWorkerProtocol.WriteFrameResponse(output, repeated, pixels);
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or IOException)
            {
                // The input is broken; there is no request left to answer.
                return 1;
            }
        }

        return 0;
    }
}
