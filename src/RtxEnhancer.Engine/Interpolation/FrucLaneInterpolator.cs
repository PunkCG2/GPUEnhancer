using System.ComponentModel;
using System.Diagnostics;

namespace RtxEnhancer.Engine;

/// Command line of a worker process: the executable and its arguments.
public sealed record WorkerCommand(string ExePath, IReadOnlyList<string> Arguments);

/// FRUC interpolation with one worker process per lane. A FRUC instance interpolates one frame per pair, and two
/// instances in the same process do not work, so each lane is its own process. Only the lanes with a requested
/// phase receive a pushed source frame and produce a frame. A lane that was idle is first sent the last pushed
/// frame, so it has the history it needs. Frames passed over with Skip are sent to no lane.
public sealed class FrucLaneInterpolator : IFrameInterpolator
{
    // Timestamps are only relative: one source interval is IntervalMs. FRUC uses the fraction of the output
    // instant between the two timestamps, so the unit does not matter.
    private const double IntervalMs = 1000.0;
    private const int StartupTimeoutMs = 30_000;
    private const int ProbeTimeoutMs = 30_000;
    private const int DisposeGraceMs = 5_000;
    private const int StderrLines = 20;

    private sealed class Lane(Process process, FfmpegRunner.StderrTail stderr)
    {
        public Process Process { get; } = process;
        public FfmpegRunner.StderrTail Stderr { get; } = stderr;
        public bool Repeated { get; set; }
        public int Requests { get; set; }

        // Index of the last pushed frame this lane received; -1 when it has received none.
        public long ReceivedIndex { get; set; } = -1;
    }

    private readonly object _lock = new();
    private readonly List<Lane> _lanes = new();
    private readonly List<int> _processIds = new();
    private readonly int _frameBytes;
    private readonly byte[] _lastFrame;    // copy of the last pushed frame, kept to prime idle lanes
    private long _index;
    private long _lastPushedIndex = -1;    // index of the last Push; Skip does not change it
    private bool _disposed;    // no more pushes
    private bool _released;    // processes killed and disposed
    private bool _aborted;     // Abort was called: lanes started later are killed at once
    private Exception? _failure;
    private CancellationTokenRegistration _cancelRegistration;

    private FrucLaneInterpolator(int width, int height, PixelFormat format)
    {
        _frameBytes = FrameLayout.ByteCount(format, width, height);
        _lastFrame = new byte[_frameBytes];
    }

    /// Starts the lanes of a run. Every process is reported through onProcessStarted as soon as it exists, and a
    /// cancellation of cancel kills the lanes even while they are still starting. The lanes answer their startup
    /// in parallel. Any failure throws an EngineException after every process has exited.
    internal static FrucLaneInterpolator Start(WorkerCommand worker, int lanes, int width, int height,
        PixelFormat format, ColorSpace colorSpace, CancellationToken cancel, Action<int>? onProcessStarted)
    {
        ArgumentNullException.ThrowIfNull(worker);
        if (lanes < 1) throw new ArgumentOutOfRangeException(nameof(lanes));

        var interpolator = new FrucLaneInterpolator(width, height, format);
        interpolator._cancelRegistration = cancel.Register(interpolator.Abort);
        try
        {
            interpolator.StartLanes(worker, lanes, width, height, format, colorSpace, onProcessStarted);
        }
        catch
        {
            interpolator.Abort();
            interpolator.WaitAndDispose();
            throw;
        }
        return interpolator;
    }

    // Starts every process first, so that a failure or a cancellation finds all of them, then runs the startup
    // handshakes in parallel. The first failure is reported; it kills the other lanes, which then fail too.
    private void StartLanes(WorkerCommand worker, int lanes, int width, int height, PixelFormat format,
        ColorSpace colorSpace, Action<int>? onProcessStarted)
    {
        for (int i = 0; i < lanes; i++)
        {
            // A cancellation during startup stops the launches that have not begun yet.
            lock (_lock)
            {
                if (_aborted) throw new EngineException(EngineText.Get("Err_FrucCancelledStart"));
            }
            LaunchLane(worker, onProcessStarted);
        }

        Lane[] started;
        lock (_lock) started = _lanes.ToArray();

        var handshakes = new Task[started.Length];
        for (int i = 0; i < started.Length; i++)
        {
            Lane lane = started[i];
            handshakes[i] = Task.Run(() => Handshake(lane, width, height, format, colorSpace));
        }
        Task.WaitAll(handshakes);

        lock (_lock)
        {
            if (_failure is not null)
                throw _failure;
        }
    }

    // Startup handshake of one lane. A failure is recorded like a frame failure: the others are killed.
    private void Handshake(Lane lane, int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        try
        {
            Task<(int Status, string? Message)> reply = Task.Run(() =>
            {
                FrucWorkerProtocol.WriteStartup(lane.Process.StandardInput.BaseStream, width, height, format,
                    colorSpace);
                int status = FrucWorkerProtocol.ReadStatus(lane.Process.StandardOutput.BaseStream, out string? message);
                return (status, message);
            });

            bool answered;
            try
            {
                answered = reply.Wait(StartupTimeoutMs);
            }
            catch (AggregateException ex) when (ex.InnerException is IOException or EndOfStreamException
                or InvalidDataException)
            {
                throw EngineException.WithDetail("Err_FrucStartExited", lane.Stderr.Text(), "\n");
            }
            if (!answered)
                throw new EngineException(EngineText.Get("Err_FrucNoStartReply"));

            (int status, string? text) = reply.Result;
            if (status != 0)
                throw text is not null
                    ? EngineException.FromHelper("Err_FrucStartRejected", text)
                    : new EngineException(EngineText.Format("Err_FrucStartStatus", status));
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// Process ids of every lane started by this interpolator, in lane order. Kept after Dispose.
    internal IReadOnlyList<int> ProcessIds => _processIds;

    /// Frame requests written to each lane, in lane order (priming requests included).
    internal IReadOnlyList<int> RequestCounts => _lanes.Select(lane => lane.Requests).ToArray();

    /// Checks that the worker starts and answers "--probe" with exit code 0. reason explains a failure.
    public static bool IsAvailable(WorkerCommand worker, out string reason)
    {
        ArgumentNullException.ThrowIfNull(worker);
        if (!File.Exists(worker.ExePath))
        {
            reason = EngineText.Format("Err_FrucMissing", worker.ExePath);
            return false;
        }

        ProcessStartInfo psi = PipedProcess.StartInfo(worker.ExePath, worker.Arguments);
        psi.ArgumentList.Add("--probe");

        try
        {
            using Process? process = Process.Start(psi);
            if (process is null)
            {
                reason = EngineText.Get("Err_FrucStartNoProcess");
                return false;
            }

            process.StandardInput.Close();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(ProbeTimeoutMs))
            {
                FfmpegRunner.Kill(process);
                process.WaitForExit();
                reason = EngineText.Get("Err_FrucNoProbeReply");
                return false;
            }
            process.WaitForExit();
            string errorText = stderr.GetAwaiter().GetResult().Trim();
            stdout.GetAwaiter().GetResult();

            if (process.ExitCode == 0)
            {
                reason = "";
                return true;
            }

            reason = errorText.Length > 0
                ? errorText
                : EngineText.Format("Err_FrucExitCode", process.ExitCode);
            return false;
        }
        catch (Win32Exception ex)
        {
            reason = $"{EngineText.Get("Err_FrucStartErrorReason")} {ex.Message}";
            return false;
        }
    }

    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases,
        IReadOnlyList<byte[]> destinations)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ArgumentNullException.ThrowIfNull(destinations);
        ThrowIfUnusable();
        if (frame.Length != _frameBytes)
            throw new ArgumentException(EngineText.Get("Err_FrameSizeLanes"), nameof(frame));
        if (phases.Count > _lanes.Count)
            throw new ArgumentException(
                EngineText.Format("Err_TooManyPhasesLanes", phases.Count, _lanes.Count), nameof(phases));
        if (destinations.Count != phases.Count)
            throw new ArgumentException("One destination buffer is needed for each phase.", nameof(destinations));
        if (_lastPushedIndex < 0 && phases.Count > 0)
            throw new ArgumentException(EngineText.Get("Err_FirstFrameNoPhases"), nameof(phases));
        foreach (double phase in phases)
        {
            if (!(phase > 0 && phase < 1))
                throw new ArgumentOutOfRangeException(nameof(phases), phase, EngineText.Get("Err_PhaseRange"));
        }
        foreach (byte[] destination in destinations)
        {
            if (destination.Length != _frameBytes)
                throw new ArgumentException("A destination buffer does not have the frame size.",
                    nameof(destinations));
        }

        // Phases count from the last pushed frame, which is further back when frames were skipped.
        long last = _lastPushedIndex;
        double timestampMs = _index * IntervalMs;

        // Only the lanes with a phase get the frame, each in its own task. A lane that did not receive the last
        // pushed frame is primed with a copy of it first. The tasks finish before Push returns, so the lanes read
        // the caller's frame and write the caller's buffers in place.
        var tasks = new Task[phases.Count];
        for (int i = 0; i < phases.Count; i++)
        {
            Lane lane = _lanes[i];
            double outTimestampMs = (last + phases[i] * (_index - last)) * IntervalMs;
            byte[] destination = destinations[i];
            tasks[i] = Task.Run(() =>
            {
                try
                {
                    if (lane.ReceivedIndex != last)
                        Exchange(lane, _lastFrame, last * IntervalMs, double.NaN, null);
                    Exchange(lane, frame, timestampMs, outTimestampMs, destination);
                    lane.ReceivedIndex = _index;
                }
                catch (Exception ex)
                {
                    // The first failure is the one reported; the rest are consequences. Killing the lanes
                    // unblocks the other tasks.
                    Fail(ex);
                }
            });
        }
        Task.WaitAll(tasks);

        lock (_lock)
        {
            if (_failure is not null)
                throw _failure;
        }

        var result = new InterpolatedFrame[phases.Count];
        for (int i = 0; i < phases.Count; i++)
            result[i] = new InterpolatedFrame(phases[i], destinations[i], _lanes[i].Repeated);
        frame.Span.CopyTo(_lastFrame);
        _lastPushedIndex = _index;
        _index++;
        return result;
    }

    /// Advances the timestamp index by one frame; no lane is sent anything.
    public void Skip()
    {
        ThrowIfUnusable();
        _index++;
    }

    /// Kills every lane at once. Used to cancel: a Push that is waiting for a lane then fails.
    public void Abort()
    {
        lock (_lock)
        {
            _aborted = true;
            if (_released) return;
            foreach (Lane lane in _lanes)
                FfmpegRunner.Kill(lane.Process);
        }
    }

    /// Closes the inputs, which ends each lane with exit code 0; kills whatever is still running after 5 s.
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
        }
        WaitAndDispose();
    }

    private void ThrowIfUnusable()
    {
        lock (_lock)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(FrucLaneInterpolator));
            if (_failure is not null)
                throw EngineException.WithDetail("Err_FrucAlreadyFailed", _failure.Message, " ");
        }
    }

    // Records the first failure and kills the lanes so that no task waits for a reply that will not come.
    private void Fail(Exception ex)
    {
        lock (_lock)
        {
            _failure ??= ex is EngineException
                ? ex
                : EngineException.WithDetail("Err_FrucWrapped", ex.Message, " ");
        }
        Abort();
    }

    // Writes the request to one lane and reads its reply. The reply is read into destination, or nothing is read
    // when the lane has no phase (destination is null).
    private void Exchange(Lane lane, ReadOnlyMemory<byte> frame, double timestampMs, double outTimestampMs,
        byte[]? destination)
    {
        lane.Requests++;
        try
        {
            FrucWorkerProtocol.WriteFrameRequest(lane.Process.StandardInput.BaseStream, timestampMs,
                outTimestampMs, frame.Span);

            Span<byte> pixels = destination is null ? Span<byte>.Empty : destination.AsSpan();
            int status = FrucWorkerProtocol.ReadFrameResponse(lane.Process.StandardOutput.BaseStream, pixels,
                out bool repeated, out string? message);
            if (status != 0)
                throw message is not null
                    ? EngineException.FromHelper("Err_FrucRejected", message)
                    : new EngineException(EngineText.Format("Err_FrucStatus", status));
            lane.Repeated = repeated;
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException)
        {
            throw EngineException.WithDetail("Err_FrucExchangeExited", lane.Stderr.Text(), "\n");
        }
    }

    // Starts one lane process and registers it. Registration comes before any handshake, so a failing lane is killed
    // with the others. A process started after Abort is killed at once.
    private void LaunchLane(WorkerCommand worker, Action<int>? onProcessStarted)
    {
        ProcessStartInfo psi = PipedProcess.StartInfo(worker.ExePath, worker.Arguments);

        var stderr = new FfmpegRunner.StderrTail(StderrLines);
        var process = new Process { StartInfo = psi };
        process.ErrorDataReceived += (_, e) => stderr.Add(e.Data);
        bool started;
        try
        {
            started = process.Start();
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            throw EngineException.WithDetail("Err_FrucLaunchFailedDetail", ex.Message, " ",
                Path.GetFileName(worker.ExePath));
        }
        if (!started)
        {
            process.Dispose();
            throw new EngineException(EngineText.Format("Err_FrucLaunchFailed", Path.GetFileName(worker.ExePath)));
        }
        process.BeginErrorReadLine();

        var lane = new Lane(process, stderr);
        lock (_lock)
        {
            _lanes.Add(lane);
            _processIds.Add(process.Id);
            if (_aborted) FfmpegRunner.Kill(process);
        }
        onProcessStarted?.Invoke(process.Id);
    }

    // Waits for every lane to exit after its input is closed, kills the rest, and releases the processes.
    private void WaitAndDispose()
    {
        foreach (Lane lane in _lanes)
        {
            try
            {
                lane.Process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The lane already closed its input.
            }
        }

        var clock = Stopwatch.StartNew();
        foreach (Lane lane in _lanes)
        {
            int remaining = Math.Max(0, DisposeGraceMs - (int)clock.ElapsedMilliseconds);
            lane.Process.WaitForExit(remaining);
        }

        lock (_lock)
        {
            foreach (Lane lane in _lanes)
            {
                FfmpegRunner.Kill(lane.Process);
                lane.Process.WaitForExit();
                lane.Process.Dispose();
            }
            _released = true;
        }

        // Outside the lock: a cancellation callback that is running takes the lock, and it finds _released set.
        _cancelRegistration.Dispose();
    }
}
