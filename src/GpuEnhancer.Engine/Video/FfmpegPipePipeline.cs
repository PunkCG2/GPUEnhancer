using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace GpuEnhancer.Engine;

/// Video upscaling and frame-rate conversion through two ffmpeg processes, the core and, for 60 or 120 fps, one
/// FRUC worker process per lane. ffmpeg decodes to raw NV12 on a pipe, the stages upscale and interpolate each
/// frame (NV12 in, NV12 out), and a second ffmpeg encodes with NVENC and takes the audio from the source. The
/// stages run concurrently, joined by bounded queues of reused buffers. When the frames are upscaled before they are
/// interpolated, the upscaler is a stage of its own, so it works on the next frame while this one is interpolated. Any failure or cancellation kills every
/// process of the run, deletes the temporary file and throws; nothing is left behind.
public sealed class FfmpegPipePipeline(ICore core) : IVideoPipeline
{
    private const int QueueCapacity = 4;
    private const int SpareBuffers = 4;   // buffers beyond the queue capacity, for the stages in progress
    private const int ProgressIntervalMs = 250;
    private const int StderrLines = 20;
    private const int HevcMaxSide = 8192;
    private const int H264MaxSide = 4096;
    private const int Av1MaxSide = 8192;
    private const int MinCropSide = 64;   // the smallest width and height of a crop, in pixels

    /// Process ids started by the most recent Run (ffmpeg and FRUC lanes). Used by the tests to check that none is
    /// left alive.
    internal IReadOnlyList<int> LastRunProcessIds { get; private set; } = [];

    /// Size of the frames given to the interpolator in the most recent Run; (0, 0) when it did not interpolate.
    internal (int Width, int Height) LastInterpolatorSize { get; private set; }

    /// Tests only: builds the interpolator for the given lane count instead of the real one. Null in production.
    internal Func<int, IFrameInterpolator>? InterpolatorFactory { get; set; }

    public VideoResult Run(VideoJob job, IProgress<VideoProgress>? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancel.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        LastInterpolatorSize = (0, 0);

        CoreCapabilities caps = core.Capabilities;
        string inputFull = Path.GetFullPath(job.InputPath);
        string outputFull = Path.GetFullPath(job.OutputPath);

        // 1. Validate before touching any file.
        ValidateJob(job, caps, inputFull, outputFull);

        // 2. Probe. HDR is refused; the rest is handled by the converter (10-bit SDR is reduced to 8 bits by ffmpeg).
        VideoInfo info = VideoProbe.Probe(inputFull, cancel);
        if (info.IsHdr)
            throw new EngineException(EngineText.Get("Err_HdrNotSupported"));
        // The crop and the slow-motion sections are checked against the probed picture and segment, before any process.
        ValidateEdit(job, info);

        // 3. Frame schedule. A source that already reaches the target fails here, before any process starts. Slow-motion
        //    sections give a speed schedule; a target rate gives the constant-rate one. Every interpolating job needs the
        //    worker: with copies planned (gaps), its lanes are at least three.
        // schedule counts the source frames into output frames (source space). driver is the schedule that drives the
        // interpolation and the emission, in decoded-frame space: the decoder has already expanded the CPU sections, so
        // it is the speed schedule of the decoded frames, and null when no FRUC section is left (nothing to interpolate).
        IFrameSchedule? schedule = null;
        SpeedSchedule? speed = null;
        if (job.Slow is { Count: > 0 } slow)
        {
            speed = SpeedSchedule.Create(info.FpsNum, info.FpsDen, job.Start ?? TimeSpan.Zero, slow);
            schedule = speed;
        }
        else if (job.TargetFps is { } targetFps)
        {
            schedule = FrameSchedule.Create(info.FpsNum, info.FpsDen, targetFps);
        }
        IFrameSchedule? driver = schedule;
        if (speed is not null)
        {
            IFrameSchedule decoded = speed.ForDecodedFrames();
            driver = decoded is SpeedSchedule { Ranges.Count: > 0 } ? decoded : null;
        }
        // Copies are skipped before the interpolation, and their holes need more phases: gaps gives the lanes.
        CopyGaps? gaps = driver is null ? null : new CopyGaps(driver);
        if (gaps is { Lanes: > 1 } && job.Worker is null)
            throw new EngineException(EngineText.Get("Err_FrucHelperMissing"));
        // Source-space ranges for the audio graph; the CPU ones for the decoder.
        IReadOnlyList<SlowRange>? slowRanges = speed?.Ranges;
        IReadOnlyList<SlowRange>? cpuRanges = speed?.Ranges.Where(r => r.Frames == SlowFrames.Ffmpeg).ToList();

        // 4. Size: the displayed size (or the crop) rounded down to even, then the scale rules of the core.
        (int inWidth, int inHeight, int outWidth, int outHeight) = Sizes(job, caps, info.Width, info.Height);
        // The generative model has an input limit; the input size is known only now, before any process starts.
        if (job.Scale is not null && job.Method is UpscaleMethod.Generative or UpscaleMethod.Mixed)
            GenerativeUpscaler.CheckInputSize(inWidth, inHeight);
        // The codec limit applies to the encoded size, which EncodeMaxSide may reduce.
        (int encWidth, int encHeight) = FfmpegArguments.EncodedSize(outWidth, outHeight, job.EncodeMaxSide);
        CheckCodecLimit(job.Codec, encWidth, encHeight);

        bool upscale = job.Scale is not null;
        bool interpolating = driver is not null;
        // The audio goes through the edit graph (re-encoded) when a section is slowed or the volume changes.
        bool audioEdited = FfmpegArguments.AudioIsEdited(info, job.IncludeAudio, job.Audio, slowRanges, job.Volume);
        // The upscaler runs on the source frames first only when asked to, and only if there is an interpolation.
        bool upscaleFirst = upscale && interpolating && job.Order == FrameOrder.UpscaleFirst;
        int interpWidth = upscaleFirst ? outWidth : inWidth;
        int interpHeight = upscaleFirst ? outHeight : inHeight;

        (int outRateNum, int outRateDen) = schedule is { } rate
            ? (rate.OutNum, rate.OutDen)
            : (info.FpsNum, info.FpsDen);
        long sourceFrames = EstimateFrames(info, job.Start, job.Duration);
        long totalFrames = schedule is { } counted ? counted.OutputCount(sourceFrames) : sourceFrames;

        IReadOnlyList<string> decoderArgs = FfmpegArguments.Decoder(inputFull, info, job.Start, job.Duration, job.Crop,
            cpuRanges);
        string temp = outputFull + ".tmp-" + Guid.NewGuid().ToString("N") + ".mp4";
        IReadOnlyList<string> encoderArgs = FfmpegArguments.Encoder(inputFull, info, outWidth, outHeight,
            job.Codec, temp, job.Start, job.Duration, (outRateNum, outRateDen), job.EncodeMaxSide, job.IncludeAudio,
            job.EncodeQuality, job.Audio, job.AudioBitrateKbps, hdr: job.Hdr is not null,
            slow: slowRanges, volume: job.Volume, slowAudio: job.SlowAudio);
        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");

        // 5. Core session for NV12 frames, only when the frames are upscaled.
        using IVsr? vsr = upscale
            ? Upscalers.Create(core, job.Method, job.ModelDirectory, inWidth, inHeight, outWidth, outHeight,
                job.Quality, PixelFormat.Nv12, info.ColorSpace, job.MixIntensity)
            : null;
        // The HDR converter works on the frames that reach the encoder, at the output size: the writer is the last
        // stage, so the conversion comes last, after the upscaling and the added frames.
        using IHdr? hdr = job.Hdr is { } hdrSettings
            ? core.CreateHdr(outWidth, outHeight, info.ColorSpace, hdrSettings)
            : null;

        // Buffers: no allocation per frame. Every stage holds a few; the rest wait in the queues.
        int frameIn = FrameLayout.ByteCount(PixelFormat.Nv12, inWidth, inHeight);
        int frameOut = FrameLayout.ByteCount(PixelFormat.Nv12, outWidth, outHeight);
        int interpBytes = FrameLayout.ByteCount(PixelFormat.Nv12, interpWidth, interpHeight);
        // The upscaling stage, when there is one, holds one more queue of output-size buffers.
        int perPool = QueueCapacity + SpareBuffers + (gaps?.Lanes ?? 0) + 2 + (upscaleFirst ? QueueCapacity : 0);
        var pools = new BufferPools(frameIn, frameOut, perPool);
        var inFull = new BlockingCollection<byte[]>(QueueCapacity);
        var outFull = new BlockingCollection<byte[]>(QueueCapacity);
        // Upscaled source frames on their way to the interpolator. The interpolator stays on this thread (FRUC only
        // works on the thread that created it); the upscaler runs on another one. Measured with the generative model:
        // 8 to 11 % less time per frame than one after the other. With VSR the two do not overlap on the GPU (1.02x).
        BlockingCollection<byte[]>? upFull = upscaleFirst ? new BlockingCollection<byte[]>(QueueCapacity) : null;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var pids = new List<int>();
        LastRunProcessIds = pids;
        var session = new Session(linked, pids);
        using CancellationTokenRegistration killOnCancel = linked.Token.Register(session.KillAll);

        bool success = false;
        long frames = 0;
        long interpolated = 0;
        long repeated = 0;
        long copiesReplaced = 0;
        try
        {
            // 6. Interpolator, started before ffmpeg. Lane 0 runs in this process; the other lanes are worker processes,
            //    started together. Their processes are registered as they start, so a cancellation during startup kills
            //    them. The factory, when there is one, builds the whole interpolator.
            IFrameInterpolator? interpolator = null;
            if (gaps is not null)
            {
                if (InterpolatorFactory is { } factory)
                {
                    interpolator = factory(gaps.Lanes);
                }
                else
                {
                    var inProcess = new InProcessFrameInterpolator(core, interpWidth, interpHeight, PixelFormat.Nv12,
                        info.ColorSpace);
                    try
                    {
                        FrucLaneInterpolator lanes = FrucLaneInterpolator.Start(job.Worker!, gaps.Lanes - 1,
                            interpWidth, interpHeight, PixelFormat.Nv12, info.ColorSpace, linked.Token,
                            session.AddProcess);
                        interpolator = new HybridFrameInterpolator(inProcess, lanes);
                    }
                    catch (Exception) when (cancel.IsCancellationRequested)
                    {
                        inProcess.Dispose();
                        throw new OperationCanceledException(cancel);
                    }
                    catch
                    {
                        inProcess.Dispose();
                        throw;
                    }
                }
                session.AttachInterpolator(interpolator);
                LastInterpolatorSize = (interpWidth, interpHeight);
            }

            // 7. Both ffmpeg processes. The decoder gets no input; the encoder gets frames on stdin.
            Process decoder = session.AttachDecoder(Launch(ffmpeg, decoderArgs, session.DecoderStderr, drainStdout: false));
            decoder.StandardInput.Close();
            Process encoder = session.AttachEncoder(Launch(ffmpeg, encoderArgs, session.EncoderStderr, drainStdout: true));

            // 8. Stages: reader (decoder -> inFull), this thread (core and interpolation), writer (outFull -> encoder).
            //    With a driver the reader marks each decoded frame as a copy or not, in order; the marks wait in a queue.
            CopyMarker? marker = gaps is null ? null : new CopyMarker(gaps, inWidth, inHeight);
            ConcurrentQueue<bool>? marks = gaps is null ? null : new ConcurrentQueue<bool>();
            Task reader = Task.Run(() => ReadFrames(session, decoder.StandardOutput.BaseStream, frameIn, pools, inFull,
                marker, marks));
            Task writer = Task.Run(() => WriteFrames(session, encoder.StandardInput, frameOut, outFull, pools,
                hdr, outWidth, outHeight));
            Task upscaler = upFull is null
                ? Task.CompletedTask
                : Task.Run(() => UpscaleFrames(session, vsr!, inFull, upFull, pools, frameOut));

            double lastReportMs = double.NegativeInfinity;

            // Hands one output frame to the writer and reports progress.
            void Output(byte[] buffer)
            {
                outFull.Add(buffer, linked.Token);
                frames++;
                if (progress is not null && clock.Elapsed.TotalMilliseconds - lastReportMs >= ProgressIntervalMs)
                {
                    lastReportMs = clock.Elapsed.TotalMilliseconds;
                    progress.Report(MakeProgress(frames, totalFrames, clock.Elapsed));
                }
            }

            // Upscales one frame with the core. Errors name the frame.
            void Upscale(byte[] source, byte[] destination, long index) =>
                RunFrame(() => vsr!.Process(source, destination), index);

            // Sends a frame of the interpolation size to the writer, upscaling it first when the order asks for it.
            void Emit(byte[] buffer)
            {
                if (upscale && !upscaleFirst)
                {
                    byte[] up = pools.Take(frameOut, linked.Token);
                    Upscale(buffer, up, frames);
                    pools.Give(buffer);
                    Output(up);
                }
                else
                {
                    Output(buffer);
                }
            }

            // Emits the output frames of a span, in index order. The span is the output of a hole from source frame a,
            // remapped across the hole (Outputs): its phase-0 output is a itself, frame, whose ownership passes to the
            // writer. produced holds the interpolated frames for the other outputs, in the same order; null means the
            // span ends the stream, and those outputs are copies of frame.
            void EmitSpan(IReadOnlyList<OutputFrame> span, byte[] frame, IReadOnlyList<InterpolatedFrame>? produced)
            {
                bool last = produced is null;
                bool keptFrame = false;
                int next = 0;
                foreach (OutputFrame f in span)
                {
                    if (f.Phase == 0 && !last)
                    {
                        // The source frame itself: ownership passes to the writer.
                        keptFrame = true;
                        Emit(frame);
                        continue;
                    }

                    if (last)
                    {
                        // The open hole at the end: its extra frames are copies of the last real frame.
                        byte[] copy = pools.Take(interpBytes, linked.Token);
                        Buffer.BlockCopy(frame, 0, copy, 0, interpBytes);
                        Emit(copy);
                    }
                    else
                    {
                        // The interpolator wrote this frame into a buffer taken for it before its Push.
                        InterpolatedFrame result = produced![next++];
                        interpolated++;
                        if (result.Repeated) repeated++;
                        Emit(result.Pixels);
                    }
                }
                if (!keptFrame) pools.Give(frame);
            }

            try
            {
                long decoded = 0;
                // The last real source frame, a (realIndex), and its interpolation-size frame. Copies after a are skipped;
                // the hole they leave is planned when the next real frame arrives.
                long realIndex = -1;
                byte[]? previous = null;
                // With an upscaling stage the frames arrive here already upscaled.
                foreach (byte[] raw in (upFull ?? inFull).GetConsumingEnumerable(linked.Token))
                {
                    byte[] current = raw;
                    if (upscale && !interpolating)
                    {
                        // Without interpolation: every source frame is upscaled here.
                        byte[] up = pools.Take(frameOut, linked.Token);
                        Upscale(raw, up, decoded);
                        pools.Give(raw);
                        current = up;
                    }

                    if (driver is null)
                    {
                        Output(current);
                    }
                    else
                    {
                        if (!marks!.TryDequeue(out bool copy))
                            throw new InvalidOperationException("No copy mark for frame " + decoded + ".");
                        if (copy)
                        {
                            // A copy is not interpolated: the hole it leaves is planned with the next real frame.
                            interpolator!.Skip();
                            pools.Give(current);
                        }
                        else
                        {
                            // The hole from a to this frame, remapped across it: its phases are measured from a.
                            IReadOnlyList<OutputFrame> span = previous is null
                                ? Array.Empty<OutputFrame>()
                                : gaps!.Outputs(realIndex, decoded);
                            IReadOnlyList<double> wanted = NonzeroPhases(span);
                            // With a speed schedule, a frame goes to the interpolator only when it ends an interval with
                            // phases (it is the target) or starts one (it is the reference of the next): the frames of a
                            // FRUC range, its first frame included. Other frames are only skipped, so they cost nothing.
                            IReadOnlyList<double> next = PhasesOf(driver, decoded);
                            bool push = driver is not SpeedSchedule || wanted.Count > 0 || next.Count > 0;
                            IReadOnlyList<InterpolatedFrame> produced;
                            if (push)
                            {
                                // One buffer per phase, taken now: the interpolator writes the frames straight into them.
                                var destinations = new byte[wanted.Count][];
                                for (int i = 0; i < destinations.Length; i++)
                                    destinations[i] = pools.Take(interpBytes, linked.Token);
                                produced = interpolator!.Push(current, wanted, destinations);
                            }
                            else
                            {
                                interpolator!.Skip();
                                produced = Array.Empty<InterpolatedFrame>();
                            }
                            if (previous is not null)
                            {
                                copiesReplaced += CopiesIn(driver, realIndex + 1, decoded);
                                EmitSpan(span, previous, produced);
                            }
                            previous = current;
                            realIndex = decoded;
                        }
                    }
                    decoded++;
                }

                // The stream ends with an open hole: its frames repeat the last real frame.
                if (driver is not null && previous is not null)
                    EmitSpan(gaps!.Outputs(realIndex, decoded), previous, null);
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

            Task.WaitAll(new[] { reader, writer, upscaler }, CancellationToken.None);

            // The kill-on-cancel callback runs once. A cancellation or failure that arrived while the
            // processes were still starting found nothing to kill; without this the waits below never end
            // (the decoder blocks on a pipe nobody reads).
            if (linked.IsCancellationRequested) session.KillAll();

            decoder.WaitForExit();
            encoder.WaitForExit();

            // 9. Errors: cancellation first; then a process that failed on its own (not killed by us);
            //    then the failure recorded by the stages.
            if (cancel.IsCancellationRequested)
                throw new OperationCanceledException(cancel);
            if (!session.EncoderKilled && encoder.ExitCode != 0)
                throw EngineException.WithDetail("Err_EncoderExit", session.EncoderStderr.Text(), "\n", encoder.ExitCode);
            if (!session.DecoderKilled && decoder.ExitCode != 0)
                throw EngineException.WithDetail("Err_DecoderExit", session.DecoderStderr.Text(), "\n", decoder.ExitCode);
            if (session.Error is { } error)
                throw error;
            // A decoder that outputs nothing (the segment lies after the last video frame) still gives an audio-only
            // file: that is not an export.
            if (frames == 0)
                throw new EngineException(EngineText.Get("Err_NoFrames"));

            // 10. Close: the output must exist and be non-empty before it replaces anything.
            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new EngineException(EngineText.Get("Err_FfmpegNoOutput"));
            File.Move(temp, outputFull, overwrite: true);
            success = true;

            VideoResult result = new(
                OutputPath: outputFull,
                Width: encWidth,
                Height: encHeight,
                Frames: frames,
                Elapsed: clock.Elapsed,
                AudioReencoded: audioEdited
                    || (job.IncludeAudio && job.Audio != AudioMode.None && info.HasAudio
                        && !FfmpegArguments.AudioIsCopied(info, job.Audio)),
                FrameRateNormalized: info.IsVariableFrameRate,
                InterpolatedFrames: interpolated,
                RepeatedFrames: repeated,
                OutFpsNum: outRateNum,
                OutFpsDen: outRateDen,
                CopiesReplaced: copiesReplaced);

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

    /// The size of the frames this job encodes for a source of the given displayed size: the same computation Run
    /// makes, for callers that need the size before the job has run.
    public static (int Width, int Height) EncodedSize(VideoJob job, CoreCapabilities caps, int sourceWidth, int sourceHeight)
    {
        ArgumentNullException.ThrowIfNull(job);
        (_, _, int outWidth, int outHeight) = Sizes(job, caps, sourceWidth, sourceHeight);
        return FfmpegArguments.EncodedSize(outWidth, outHeight, job.EncodeMaxSide);
    }

    // Input size (the crop, or the displayed size rounded down to even) and output size (the scale rules of the core).
    private static (int InWidth, int InHeight, int OutWidth, int OutHeight) Sizes(VideoJob job, CoreCapabilities caps,
        int sourceWidth, int sourceHeight)
    {
        int inWidth = job.Crop?.Width ?? sourceWidth - sourceWidth % 2;
        int inHeight = job.Crop?.Height ?? sourceHeight - sourceHeight % 2;
        if (inWidth < 2 || inHeight < 2)
            throw new EngineException(EngineText.Get("Err_VideoTooSmall"));
        (float maxScale, int maxDimension) = Upscalers.Limits(job.Method, caps);
        (int outWidth, int outHeight) = job.Scale is { } scale
            ? SizeCalculator.Compute(inWidth, inHeight, scale, maxScale, maxDimension, requireEven: true)
            : (inWidth, inHeight);
        return (inWidth, inHeight, outWidth, outHeight);
    }

    // Nonzero phases of source frame k: the instants that the next interpolation must produce.
    private static IReadOnlyList<double> PhasesOf(IFrameSchedule schedule, long k) =>
        NonzeroPhases(schedule.ForSource(k));

    // Nonzero phases of a list of output frames, in order.
    private static IReadOnlyList<double> NonzeroPhases(IReadOnlyList<OutputFrame> outputs)
    {
        var phases = new List<double>();
        foreach (OutputFrame f in outputs)
            if (f.Phase != 0) phases.Add(f.Phase);
        return phases;
    }

    // Copies among source frames [from, to): the phase-0 outputs of those frames. Before the hole was remapped, each
    // one was the output of a skipped copy; now it is an interpolated frame.
    private static long CopiesIn(IFrameSchedule schedule, long from, long to)
    {
        long n = 0;
        for (long k = from; k < to; k++)
            foreach (OutputFrame f in schedule.ForSource(k))
                if (f.Phase == 0) n++;
        return n;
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
            throw new EngineException(EngineText.Format("Err_VideoInputNotFound", inputFull));

        if (string.Equals(inputFull, outputFull, StringComparison.OrdinalIgnoreCase))
            throw new EngineException(EngineText.Get("Err_SameAsInput"));

        if (!job.Overwrite && File.Exists(outputFull))
            throw new EngineException(EngineText.Format("Err_OutputExists", outputFull));

        string? outputFolder = Path.GetDirectoryName(outputFull);
        if (outputFolder is null || !Directory.Exists(outputFolder))
            throw new EngineException(EngineText.Format("Err_OutputFolderMissing", outputFolder));

        // A trim, a crop, a slow-motion section or a volume change is a job too, as is HDR alone: the frames are
        // converted and encoded at their own size and rate.
        bool editing = job.Crop is not null || job.Slow is { Count: > 0 } || job.Volume != 100
            || job.Start is not null || job.Duration is not null;
        if (job.Scale is null && job.TargetFps is null && job.Hdr is null && !editing)
            throw new EngineException(EngineText.Get("Err_NothingToDo"));

        // Slow-motion sections change the frame count through the schedule; a target rate would change it again.
        if (job.Slow is { Count: > 0 } && job.TargetFps is not null)
            throw new EngineException(EngineText.Get("Err_SlowWithFps"));
        if (job.Volume < 0 || job.Volume > 200 || job.Volume % 10 != 0)
            throw new EngineException(EngineText.Get("Err_VolumeRange"));

        if (job.Scale is not null)
        {
            // Mixed runs both methods: it needs the VSR and the generative model.
            if (job.Method is UpscaleMethod.Vsr or UpscaleMethod.Mixed)
            {
                if (!caps.VsrAvailable)
                    throw new EngineException(EngineText.Get("Err_VsrUnavailable"));

                if (job.Quality < caps.VsrQualityMin || job.Quality > caps.VsrQualityMax)
                    throw new EngineException(EngineText.Format("Err_QualityRange", caps.VsrQualityMin, caps.VsrQualityMax));
            }

            if (job.Method == UpscaleMethod.Mixed && !MixedUpscaler.IsValidIntensity(job.MixIntensity))
                throw new EngineException(EngineText.Get("Err_MixIntensityRange"));

            if (job.Method is UpscaleMethod.Generative or UpscaleMethod.Mixed
                && !GenerativeUpscaler.IsAvailable(Upscalers.ModelDirectory(job.ModelDirectory), out string reason))
            {
                throw new EngineException(reason);
            }
        }

        if (job.Start is { } start && start < TimeSpan.Zero)
            throw new EngineException(EngineText.Get("Err_SegmentStartNegative"));
        if (job.Duration is { } duration && duration <= TimeSpan.Zero)
            throw new EngineException(EngineText.Get("Err_SegmentDurationPositive"));

        if (job.EncodeMaxSide is { } maxSide && maxSide < 2)
            throw new EngineException(EngineText.Get("Err_EncodeMaxSideMin"));

        if (!EncoderQuality.IsValid(job.EncodeQuality))
            throw new EngineException(EngineText.Get("Err_EncodeQualityRange"));
        // The bitrate matters only when the audio is encoded at it.
        if (job.Audio == AudioMode.Aac && !AudioBitrates.Allowed.Contains(job.AudioBitrateKbps))
            throw new EngineException(EngineText.Get("Err_AudioBitrate"));

        if (job.Hdr is { } hdr)
        {
            // The 10-bit output needs HEVC or AV1; H.264 is 8-bit here.
            if (job.Codec == VideoCodec.H264)
                throw new EngineException(EngineText.Get("Err_HdrNeedsTenBit"));
            if (!hdr.IsValid)
                throw new EngineException(EngineText.Get("Err_HdrSettingsRange"));
            if (!caps.HdrAvailable)
                throw new EngineException(EngineText.Get("Err_HdrUnavailable"));
            // Previews are never HDR; the HDR frames are the encoder's frames, so no scaling may follow them.
            if (job.EncodeMaxSide is not null)
                throw new ArgumentException("HDR no se combina con EncodeMaxSide.");
        }
    }

    // Checks that need the probed picture and segment: the crop lies inside the displayed picture, and every slow-motion
    // section lies inside the segment (1 ms of tolerance at each end).
    private static void ValidateEdit(VideoJob job, VideoInfo info)
    {
        // A segment that starts at or after the end of the video has nothing to export.
        if (job.Start is { } from && info.Duration > TimeSpan.Zero && from >= info.Duration)
            throw new EngineException(EngineText.Get("Err_SegmentStartPastEnd"));

        if (job.Crop is { } crop)
        {
            bool even = crop.X % 2 == 0 && crop.Y % 2 == 0 && crop.Width % 2 == 0 && crop.Height % 2 == 0;
            bool inside = crop.X >= 0 && crop.Y >= 0
                && crop.X + crop.Width <= info.Width && crop.Y + crop.Height <= info.Height;
            if (!even || !inside || crop.Width < MinCropSide || crop.Height < MinCropSide)
                throw new EngineException(EngineText.Get("Err_CropRange"));
        }

        if (job.Slow is { Count: > 0 } slow)
        {
            TimeSpan segmentStart = job.Start ?? TimeSpan.Zero;
            TimeSpan segmentEnd = job.Duration is { } duration ? segmentStart + duration : info.Duration;
            TimeSpan tolerance = TimeSpan.FromMilliseconds(1);
            foreach (SlowSection section in slow)
            {
                if (section.Start < segmentStart - tolerance || section.End > segmentEnd + tolerance)
                    throw new EngineException(EngineText.Get("Err_SlowOutsideSegment"));
            }
        }
    }

    private static void CheckCodecLimit(VideoCodec codec, int width, int height)
    {
        int limit = codec switch
        {
            VideoCodec.H264 => H264MaxSide,
            VideoCodec.Av1 => Av1MaxSide,
            _ => HevcMaxSide,
        };
        if (width <= limit && height <= limit) return;

        string name = codec switch
        {
            VideoCodec.H264 => "H.264",
            VideoCodec.Av1 => "AV1",
            _ => "HEVC",
        };
        // The hint suggests HEVC, whose limit is the larger one; it is only offered to an H.264 job.
        string hint = codec == VideoCodec.H264 ? " " + EngineText.Get("Err_CodecLimitHint") : "";
        throw new EngineException(EngineText.Format("Err_CodecLimit", width, height, limit, name) + hint);
    }

    private static Process Launch(string exe, IReadOnlyList<string> args, FfmpegRunner.StderrTail tail, bool drainStdout)
    {
        ProcessStartInfo psi = PipedProcess.StartInfo(exe, args);

        var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, e) => tail.Add(e.Data);
        if (!process.Start())
        {
            process.Dispose();
            throw new EngineException(EngineText.Format("Err_ProcessStartFailed", Path.GetFileName(exe)));
        }

        process.BeginErrorReadLine();
        if (drainStdout)
            process.BeginOutputReadLine();   // the encoder writes its file itself; stdout is only drained
        return process;
    }

    // Reads raw NV12 frames until the decoder ends. A partial frame at the end is an error. With a marker, every whole
    // frame is marked (copy or not) before it is queued, so the marks come in the order of the frames.
    private static void ReadFrames(Session session, Stream stdout, int frameBytes, BufferPools pools,
        BlockingCollection<byte[]> full, CopyMarker? marker, ConcurrentQueue<bool>? marks)
    {
        try
        {
            while (true)
            {
                byte[] buffer = pools.Take(frameBytes, session.Token);
                int got = ReadUpTo(stdout, buffer, frameBytes);
                if (got == 0)
                {
                    pools.Give(buffer);
                    break;
                }
                if (got < frameBytes)
                    throw new EngineException(EngineText.Get("Err_FfmpegMidFrame"));
                if (marker is not null) marks!.Enqueue(marker.Next(buffer));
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

    // The upscaling stage: every decoded frame is upscaled, in order, and handed to the interpolation. Errors name the
    // frame, as in the stage that upscales on the main thread.
    private static void UpscaleFrames(Session session, IVsr vsr, BlockingCollection<byte[]> decoded,
        BlockingCollection<byte[]> upscaled, BufferPools pools, int frameOut)
    {
        try
        {
            long index = 0;
            foreach (byte[] raw in decoded.GetConsumingEnumerable(session.Token))
            {
                byte[] up = pools.Take(frameOut, session.Token);
                RunFrame(() => vsr.Process(raw, up), index);
                pools.Give(raw);
                upscaled.Add(up, session.Token);
                index++;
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
            upscaled.CompleteAdding();
        }
    }

    // Writes processed frames to the encoder in order. Closing its input lets the encoder finish the file. With HDR
    // each NV12 frame is converted to one P010 buffer, owned by this stage and reused, and that buffer is written.
    // Errors name the frame, as in the upscaling stage.
    private static void WriteFrames(Session session, StreamWriter encoderInput, int frameBytes,
        BlockingCollection<byte[]> full, BufferPools pools, IHdr? hdr, int width, int height)
    {
        try
        {
            Stream stream = encoderInput.BaseStream;
            byte[] p010 = new byte[hdr is null ? 0 : FrameLayout.ByteCount(PixelFormat.P010, width, height)];
            long index = 0;
            foreach (byte[] buffer in full.GetConsumingEnumerable(session.Token))
            {
                if (hdr is null)
                {
                    stream.Write(buffer, 0, frameBytes);
                }
                else
                {
                    RunFrame(() => hdr.Process(buffer, p010), index);
                    stream.Write(p010, 0, p010.Length);
                }
                pools.Give(buffer);
                index++;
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

    // Runs one core call for the frame at index. A failure is reported with the frame; a cancellation passes through.
    private static void RunFrame(Action action, long index)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw EngineException.WithDetail("Err_CoreFrame", ex.Message, " ", index);
        }
    }

    // Reads up to count bytes; a short count means the stream ended.
    private static int ReadUpTo(Stream stream, byte[] buffer, int count) =>
        stream.ReadAtLeast(buffer.AsSpan(0, count), count, throwOnEndOfStream: false);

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

    // Reusable frame buffers of two sizes. Frames of equal size share one pool. Give routes a buffer by its length.
    private sealed class BufferPools
    {
        private readonly int _inBytes;
        private readonly BlockingCollection<byte[]> _in;
        private readonly BlockingCollection<byte[]> _out;

        public BufferPools(int inBytes, int outBytes, int count)
        {
            _inBytes = inBytes;
            bool same = inBytes == outBytes;
            int inCount = same ? 2 * count : count;
            _in = new BlockingCollection<byte[]>(inCount);
            for (int i = 0; i < inCount; i++) _in.Add(new byte[inBytes]);

            if (same)
            {
                _out = _in;
            }
            else
            {
                _out = new BlockingCollection<byte[]>(count);
                for (int i = 0; i < count; i++) _out.Add(new byte[outBytes]);
            }
        }

        public byte[] Take(int bytes, CancellationToken token) =>
            (bytes == _inBytes ? _in : _out).Take(token);

        public void Give(byte[] buffer) =>
            (buffer.Length == _inBytes ? _in : _out).Add(buffer);
    }

    // State shared by the stages of one run: the processes, the first failure, and the kill switch.
    private sealed class Session(CancellationTokenSource linked, List<int> pids)
    {
        private readonly object _lock = new();
        private Process? _decoder;
        private Process? _encoder;
        private IFrameInterpolator? _interpolator;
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

        // Records a process started by the interpolator's lanes.
        public void AddProcess(int pid)
        {
            lock (_lock)
            {
                pids.Add(pid);
            }
        }

        public void AttachInterpolator(IFrameInterpolator interpolator)
        {
            lock (_lock)
            {
                _interpolator = interpolator;
            }
        }

        // Records the first failure and cancels every stage. Later failures are consequences and are dropped.
        public void Fail(Exception ex)
        {
            lock (_lock)
            {
                _error ??= ex is EngineException
                    ? ex
                    : ex is IOException
                        ? EngineException.WithDetail("Err_LostFfmpeg", ex.Message, " ")
                        : EngineException.WithDetail("Err_VideoPipelineError", ex.Message, " ");
            }
            linked.Cancel();
        }

        // Kills every process of the run and their children. Only processes still running are marked as killed by us.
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
                switch (_interpolator)
                {
                    case FrucLaneInterpolator lanes:
                        lanes.Abort();
                        break;
                    case HybridFrameInterpolator hybrid:
                        hybrid.Abort();
                        break;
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

        // Releases the processes. The interpolator waits for its lanes to exit after their input is closed.
        public void DisposeProcesses()
        {
            Process? decoder, encoder;
            IFrameInterpolator? interpolator;
            lock (_lock)
            {
                decoder = _decoder;
                encoder = _encoder;
                interpolator = _interpolator;
            }
            decoder?.Dispose();
            encoder?.Dispose();
            interpolator?.Dispose();
        }
    }
}
