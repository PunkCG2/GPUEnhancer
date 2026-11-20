using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace RtxEnhancer.Engine;

/// Video upscaling through two ffmpeg processes and the core:
/// ffmpeg decodes to raw NV12 on a pipe, the core upscales each frame (NV12 in, NV12 out), and a second
/// ffmpeg encodes with NVENC and takes the audio from the source. Three stages run concurrently, joined by
/// bounded queues of reused buffers. Any failure or cancellation kills both processes, deletes the temporary file
/// and throws; nothing is left behind.
public sealed class FfmpegPipePipeline(ICore core) : IVideoPipeline
{
    private const int QueueCapacity = 4;
    private const int BufferCount = QueueCapacity + 2;   // one held by each end, the rest queued
    private const int ProgressIntervalMs = 250;
    private const int StderrLines = 20;
    private const int HevcMaxSide = 8192;
    private const int H264MaxSide = 4096;

    /// Process ids started by the most recent Run. Used by the tests to check that none is left alive.
    internal IReadOnlyList<int> LastRunProcessIds { get; private set; } = [];

    public VideoResult Run(VideoJob job, IProgress<VideoProgress>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(job.Scale);
        cancel.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();

        CoreCapabilities caps = core.Capabilities;
        string inputFull = Path.GetFullPath(job.InputPath);
        string outputFull = Path.GetFullPath(job.OutputPath);

        // 1. Validate before touching any file.
        ValidateJob(job, caps, inputFull, outputFull);

        // 2. Probe. HDR is refused; the rest is handled by the converter (10-bit SDR is reduced to 8 bits by ffmpeg).
        VideoInfo info = VideoProbe.Probe(inputFull, cancel);
        if (info.IsHdr)
            throw new EngineException("El video es HDR (transferencia PQ o HLG). El superescalado HDR no se admite en esta versión.");

        // 3. Size: the displayed size rounded down to even, then the scale rules of the core.
        int inWidth = info.Width - info.Width % 2;
        int inHeight = info.Height - info.Height % 2;
        if (inWidth < 2 || inHeight < 2)
            throw new EngineException("El video es demasiado pequeño para superescalarlo.");
        (int outWidth, int outHeight) = SizeCalculator.Compute(inWidth, inHeight, job.Scale,
            caps.VsrMaxScale, caps.MaxDimension, requireEven: true);
        CheckCodecLimit(job.Codec, outWidth, outHeight);

        long totalFrames = EstimateFrames(info, job.Start, job.Duration);
        IReadOnlyList<string> decoderArgs = FfmpegArguments.Decoder(inputFull, info, job.Start, job.Duration);
        string temp = outputFull + ".tmp-" + Guid.NewGuid().ToString("N") + ".mp4";
        IReadOnlyList<string> encoderArgs = FfmpegArguments.Encoder(inputFull, info, outWidth, outHeight,
            job.Codec, temp, job.Start, job.Duration);
        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");

        // 4. Core session for NV12 frames.
        using IVsr vsr = core.CreateVsr(inWidth, inHeight, outWidth, outHeight, job.Quality,
            PixelFormat.Nv12, info.ColorSpace);

        // Fixed buffer reserve: no allocation per frame.
        int frameIn = FrameLayout.ByteCount(PixelFormat.Nv12, inWidth, inHeight);
        int frameOut = FrameLayout.ByteCount(PixelFormat.Nv12, outWidth, outHeight);
        var inPool = new BlockingCollection<byte[]>(BufferCount);
        var inFull = new BlockingCollection<byte[]>(QueueCapacity);
        var outPool = new BlockingCollection<byte[]>(BufferCount);
        var outFull = new BlockingCollection<byte[]>(QueueCapacity);
        for (int i = 0; i < BufferCount; i++)
        {
            inPool.Add(new byte[frameIn]);
            outPool.Add(new byte[frameOut]);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var pids = new List<int>();
        LastRunProcessIds = pids;
        var session = new Session(linked, pids);
        using CancellationTokenRegistration killOnCancel = linked.Token.Register(session.KillAll);

        bool success = false;
        long frames = 0;
        try
        {
            // 5. Both processes. The decoder gets no input; the encoder gets frames on stdin.
            Process decoder = session.AttachDecoder(Launch(ffmpeg, decoderArgs, session.DecoderStderr, drainStdout: false));
            decoder.StandardInput.Close();
            Process encoder = session.AttachEncoder(Launch(ffmpeg, encoderArgs, session.EncoderStderr, drainStdout: true));

            // 6. Three stages: reader (decoder -> inFull), this thread (VSR), writer (outFull -> encoder).
            Task reader = Task.Run(() => ReadFrames(session, decoder.StandardOutput.BaseStream, frameIn, inPool, inFull));
            Task writer = Task.Run(() => WriteFrames(session, encoder.StandardInput, frameOut, outFull, outPool));

            double lastReportMs = double.NegativeInfinity;
            try
            {
                foreach (byte[] inBuf in inFull.GetConsumingEnumerable(linked.Token))
                {
                    byte[] outBuf = outPool.Take(linked.Token);
                    try
                    {
                        vsr.Process(inBuf, outBuf);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        throw new EngineException($"Error del núcleo al procesar el fotograma {frames}: {ex.Message}");
                    }

                    inPool.Add(inBuf);
                    outFull.Add(outBuf, linked.Token);
                    frames++;

                    if (progress is not null && clock.Elapsed.TotalMilliseconds - lastReportMs >= ProgressIntervalMs)
                    {
                        lastReportMs = clock.Elapsed.TotalMilliseconds;
                        progress.Report(MakeProgress(frames, totalFrames, clock.Elapsed));
                    }
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                // Cancelled by the caller or after a failure in another stage; handled below.
            }
            catch (Exception ex)
            {
                session.Fail(ex);
            }
            finally
            {
                if (!outFull.IsAddingCompleted) outFull.CompleteAdding();
            }

            Task.WaitAll(new[] { reader, writer }, CancellationToken.None);
            decoder.WaitForExit();
            encoder.WaitForExit();

            // 7. Errors: cancellation first; then a process that failed on its own (not killed by us);
            //    then the failure recorded by the stages.
            if (cancel.IsCancellationRequested)
                throw new OperationCanceledException(cancel);
            if (!session.EncoderKilled && encoder.ExitCode != 0)
                throw new EngineException($"ffmpeg terminó con código {encoder.ExitCode} al codificar. Últimas líneas de stderr:\n{session.EncoderStderr.Text()}");
            if (!session.DecoderKilled && decoder.ExitCode != 0)
                throw new EngineException($"ffmpeg terminó con código {decoder.ExitCode} al decodificar. Últimas líneas de stderr:\n{session.DecoderStderr.Text()}");
            if (session.Error is { } error)
                throw error;

            // 8. Close: the output must exist and be non-empty before it replaces anything.
            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new EngineException("ffmpeg no generó el archivo de salida.");
            File.Move(temp, outputFull, overwrite: true);
            success = true;

            VideoResult result = new(
                OutputPath: outputFull,
                Width: outWidth,
                Height: outHeight,
                Frames: frames,
                Elapsed: clock.Elapsed,
                AudioReencoded: info.HasAudio && !FfmpegArguments.AudioIsCopied(info),
                FrameRateNormalized: info.IsVariableFrameRate);

            progress?.Report(MakeProgress(frames, frames, clock.Elapsed));
            return result;
        }
        finally
        {
            if (!success)
            {
                session.KillAll();
                session.WaitForExits();
                TryDelete(temp);
            }
            session.DisposeProcesses();
        }
    }

    private static VideoProgress MakeProgress(long done, long total, TimeSpan elapsed)
    {
        double seconds = elapsed.TotalSeconds;
        double fps = seconds > 0 ? done / seconds : 0;
        return new VideoProgress(done, total, fps, elapsed);
    }

    private static long EstimateFrames(VideoInfo info, TimeSpan? start, TimeSpan? duration)
    {
        double fps = (double)info.FpsNum / info.FpsDen;
        if (duration is { } d)
            return (long)Math.Round(d.TotalSeconds * fps, MidpointRounding.AwayFromZero);
        long total = info.EstimatedFrames;
        if (start is { } s)
            total = Math.Max(0, total - (long)Math.Round(s.TotalSeconds * fps, MidpointRounding.AwayFromZero));
        return total;
    }

    private static void ValidateJob(VideoJob job, CoreCapabilities caps, string inputFull, string outputFull)
    {
        if (!File.Exists(inputFull))
            throw new EngineException($"No existe el video de entrada: {inputFull}");

        if (string.Equals(inputFull, outputFull, StringComparison.OrdinalIgnoreCase))
            throw new EngineException("La salida no puede ser el mismo archivo que la entrada.");

        if (!job.Overwrite && File.Exists(outputFull))
            throw new EngineException(
                $"Ya existe el archivo de salida: {outputFull}. Use la opción de sobrescribir para reemplazarlo.");

        string? outputFolder = Path.GetDirectoryName(outputFull);
        if (outputFolder is null || !Directory.Exists(outputFolder))
            throw new EngineException($"La carpeta de salida no existe: {outputFolder}");

        if (!caps.VsrAvailable)
            throw new EngineException("El superescalado VSR no está disponible en esta GPU o con este controlador.");

        if (job.Quality < caps.VsrQualityMin || job.Quality > caps.VsrQualityMax)
            throw new EngineException(
                $"La calidad debe estar entre {caps.VsrQualityMin} y {caps.VsrQualityMax}.");

        if (job.Start is { } start && start < TimeSpan.Zero)
            throw new EngineException("El inicio del segmento no puede ser negativo.");
        if (job.Duration is { } duration && duration <= TimeSpan.Zero)
            throw new EngineException("La duración del segmento debe ser mayor que cero.");
    }

    private static void CheckCodecLimit(VideoCodec codec, int width, int height)
    {
        int limit = codec == VideoCodec.H264 ? H264MaxSide : HevcMaxSide;
        if (width <= limit && height <= limit) return;

        string name = codec == VideoCodec.H264 ? "H.264" : "HEVC";
        string hint = codec == VideoCodec.H264 ? " Use HEVC, que admite hasta 8192 píxeles por lado." : "";
        throw new EngineException(string.Create(CultureInfo.InvariantCulture,
            $"La resolución de salida ({width}x{height}) supera el máximo de {limit} píxeles por lado de {name} (NVENC).{hint}"));
    }

    private static Process Launch(string exe, IReadOnlyList<string> args, FfmpegRunner.StderrTail tail, bool drainStdout)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, e) => tail.Add(e.Data);
        if (!process.Start())
        {
            process.Dispose();
            throw new EngineException($"No se pudo iniciar {Path.GetFileName(exe)}.");
        }

        process.BeginErrorReadLine();
        if (drainStdout)
            process.BeginOutputReadLine();   // the encoder writes its file itself; stdout is only drained
        return process;
    }

    // Reads raw NV12 frames until the decoder ends. A partial frame at the end is an error.
    private static void ReadFrames(Session session, Stream stdout, int frameBytes,
        BlockingCollection<byte[]> pool, BlockingCollection<byte[]> full)
    {
        try
        {
            while (true)
            {
                byte[] buffer = pool.Take(session.Token);
                int got = ReadUpTo(stdout, buffer, frameBytes);
                if (got == 0)
                {
                    pool.Add(buffer);
                    break;
                }
                if (got < frameBytes)
                    throw new EngineException("ffmpeg terminó a mitad de un fotograma.");
                full.Add(buffer, session.Token);
            }
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // Stopped on purpose.
        }
        catch (Exception ex)
        {
            session.Fail(ex);
        }
        finally
        {
            full.CompleteAdding();
        }
    }

    // Writes processed frames to the encoder in order. Closing its input lets the encoder finish the file.
    private static void WriteFrames(Session session, StreamWriter encoderInput, int frameBytes,
        BlockingCollection<byte[]> full, BlockingCollection<byte[]> pool)
    {
        try
        {
            Stream stream = encoderInput.BaseStream;
            foreach (byte[] buffer in full.GetConsumingEnumerable(session.Token))
            {
                stream.Write(buffer, 0, frameBytes);
                pool.Add(buffer);
            }
            stream.Flush();
        }
        catch (OperationCanceledException) when (session.Token.IsCancellationRequested)
        {
            // Stopped on purpose.
        }
        catch (Exception ex)
        {
            session.Fail(ex);
        }
        finally
        {
            try
            {
                encoderInput.Close();
            }
            catch (IOException)
            {
                // The encoder already closed its input.
            }
        }
    }

    private static int ReadUpTo(Stream stream, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Leftover temporary file; the name is unique and never collides with the output.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }

    // State shared by the stages of one run: the two processes, the first failure, and the kill switch.
    private sealed class Session(CancellationTokenSource linked, List<int> pids)
    {
        private readonly object _lock = new();
        private Process? _decoder;
        private Process? _encoder;
        private Exception? _error;
        private bool _decoderKilled;
        private bool _encoderKilled;

        public CancellationToken Token => linked.Token;

        public FfmpegRunner.StderrTail DecoderStderr { get; } = new(StderrLines);
        public FfmpegRunner.StderrTail EncoderStderr { get; } = new(StderrLines);

        public Exception? Error
        {
            get { lock (_lock) return _error; }
        }

        public bool DecoderKilled
        {
            get { lock (_lock) return _decoderKilled; }
        }

        public bool EncoderKilled
        {
            get { lock (_lock) return _encoderKilled; }
        }

        public Process AttachDecoder(Process process)
        {
            lock (_lock)
            {
                _decoder = process;
                pids.Add(process.Id);
            }
            return process;
        }

        public Process AttachEncoder(Process process)
        {
            lock (_lock)
            {
                _encoder = process;
                pids.Add(process.Id);
            }
            return process;
        }

        // Records the first failure and cancels every stage. Later failures are consequences and are dropped.
        public void Fail(Exception ex)
        {
            lock (_lock)
            {
                _error ??= ex is EngineException
                    ? ex
                    : ex is IOException
                        ? new EngineException($"Se perdió la comunicación con ffmpeg: {ex.Message}")
                        : new EngineException($"Error durante el procesado de video: {ex.Message}");
            }
            linked.Cancel();
        }

        // Kills both processes and their children. Only processes still running are marked as killed by us.
        public void KillAll()
        {
            lock (_lock)
            {
                if (_decoder is not null && !_decoder.HasExited)
                {
                    _decoderKilled = true;
                    FfmpegRunner.Kill(_decoder);
                }
                if (_encoder is not null && !_encoder.HasExited)
                {
                    _encoderKilled = true;
                    FfmpegRunner.Kill(_encoder);
                }
            }
        }

        public void WaitForExits()
        {
            Process? decoder, encoder;
            lock (_lock)
            {
                decoder = _decoder;
                encoder = _encoder;
            }
            decoder?.WaitForExit();
            encoder?.WaitForExit();
        }

        public void DisposeProcesses()
        {
            lock (_lock)
            {
                _decoder?.Dispose();
                _encoder?.Dispose();
            }
        }
    }
}
