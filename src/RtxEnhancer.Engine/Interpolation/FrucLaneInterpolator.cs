using System.ComponentModel;
using System.Diagnostics;

namespace RtxEnhancer.Engine;

/// Command line of a worker process: the executable and its arguments.
public sealed record WorkerCommand(string ExePath, IReadOnlyList<string> Arguments);

/// FRUC interpolation with one worker process per lane. A FRUC instance interpolates one frame per pair, and two
/// instances in the same process do not work, so each lane is its own process. Every lane receives every source
/// frame, so each keeps the same history; only the lanes with a requested phase produce a frame.
public sealed class FrucLaneInterpolator : IFrameInterpolator
{
    // Timestamps are only relative: one source interval is IntervalMs. FRUC uses the fraction of the output
    // instant between the two timestamps, so the unit does not matter.
    private const double IntervalMs = 1000.0;
    private const int StartupTimeoutMs = 30_000;
    private const int ProbeTimeoutMs = 30_000;
    private const int DisposeGraceMs = 5_000;
    private const int StderrLines = 20;

    private sealed class Lane(Process process, FfmpegRunner.StderrTail stderr, byte[] output)
    {
        public Process Process { get; } = process;
        public FfmpegRunner.StderrTail Stderr { get; } = stderr;
        public byte[] Output { get; } = output;
        public bool Repeated { get; set; }
    }

    private readonly object _lock = new();
    private readonly List<Lane> _lanes = new();
    private readonly List<int> _processIds = new();
    private readonly byte[] _frame;
    private readonly int _frameBytes;
    private long _index;
    private bool _disposed;    // no more pushes
    private bool _released;    // processes killed and disposed
    private Exception? _failure;

    public FrucLaneInterpolator(WorkerCommand worker, int lanes, int width, int height,
        PixelFormat format, ColorSpace colorSpace)
    {
        ArgumentNullException.ThrowIfNull(worker);
        if (lanes < 0) throw new ArgumentOutOfRangeException(nameof(lanes));

        _frameBytes = FrameLayout.ByteCount(format, width, height);
        _frame = new byte[_frameBytes];

        try
        {
            // StartLane registers the lane itself (before the handshake); adding it again here would make
            // Push talk to the same process twice at once.
            for (int i = 0; i < lanes; i++)
                StartLane(worker, width, height, format, colorSpace);
        }
        catch
        {
            Abort();
            WaitAndDispose();
            throw;
        }
    }

    /// Process ids of every lane started by this interpolator, in lane order. Kept after Dispose.
    internal IReadOnlyList<int> ProcessIds => _processIds;

    /// Checks that the worker starts and answers "--probe" with exit code 0. reason explains a failure.
    public static bool IsAvailable(WorkerCommand worker, out string reason)
    {
        ArgumentNullException.ThrowIfNull(worker);
        if (!File.Exists(worker.ExePath))
        {
            reason = $"No se encuentra el auxiliar FRUC: {worker.ExePath}";
            return false;
        }

        var psi = new ProcessStartInfo(worker.ExePath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in worker.Arguments) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add("--probe");

        try
        {
            using Process? process = Process.Start(psi);
            if (process is null)
            {
                reason = "No se pudo iniciar el auxiliar FRUC.";
                return false;
            }

            process.StandardInput.Close();
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(ProbeTimeoutMs))
            {
                FfmpegRunner.Kill(process);
                process.WaitForExit();
                reason = "El auxiliar FRUC no respondió a la comprobación.";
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
                : $"El auxiliar FRUC terminó con código {process.ExitCode}.";
            return false;
        }
        catch (Win32Exception ex)
        {
            reason = $"No se pudo iniciar el auxiliar FRUC: {ex.Message}";
            return false;
        }
    }

    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlySpan<byte> frame, IReadOnlyList<double> phases)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ThrowIfUnusable();
        if (frame.Length != _frameBytes)
            throw new ArgumentException("El fotograma no tiene el tamaño de los carriles.", nameof(frame));
        if (phases.Count > _lanes.Count)
            throw new ArgumentException(
                $"Se piden {phases.Count} fotogramas y solo hay {_lanes.Count} carriles.", nameof(phases));
        if (_index == 0 && phases.Count > 0)
            throw new ArgumentException("El primer fotograma no admite fases.", nameof(phases));
        foreach (double phase in phases)
        {
            if (!(phase > 0 && phase < 1))
                throw new ArgumentOutOfRangeException(nameof(phases), phase, "Las fases deben estar en (0, 1).");
        }

        frame.CopyTo(_frame);
        double timestampMs = _index * IntervalMs;

        // Every lane gets the frame in its own task: write the request, then read the reply.
        var tasks = new Task[_lanes.Count];
        for (int i = 0; i < _lanes.Count; i++)
        {
            Lane lane = _lanes[i];
            bool wanted = i < phases.Count;
            double outTimestampMs = wanted ? (_index - 1 + phases[i]) * IntervalMs : double.NaN;
            tasks[i] = Task.Run(() =>
            {
                try
                {
                    Exchange(lane, timestampMs, outTimestampMs, wanted);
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
            result[i] = new InterpolatedFrame(phases[i], _lanes[i].Output, _lanes[i].Repeated);
        _index++;
        return result;
    }

    /// Kills every lane at once. Used to cancel: a Push that is waiting for a lane then fails.
    public void Abort()
    {
        lock (_lock)
        {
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
                throw new EngineException($"El auxiliar FRUC ya falló: {_failure.Message}");
        }
    }

    // Records the first failure and kills the lanes so that no task waits for a reply that will not come.
    private void Fail(Exception ex)
    {
        lock (_lock)
        {
            _failure ??= ex is EngineException
                ? ex
                : new EngineException($"Error del auxiliar FRUC: {ex.Message}");
        }
        Abort();
    }

    // Writes the request to one lane and reads its reply. The lane's own output buffer receives the frame.
    private void Exchange(Lane lane, double timestampMs, double outTimestampMs, bool wanted)
    {
        try
        {
            FrucWorkerProtocol.WriteFrameRequest(lane.Process.StandardInput.BaseStream, timestampMs,
                outTimestampMs, _frame);

            Span<byte> pixels = wanted ? lane.Output.AsSpan() : Span<byte>.Empty;
            int status = FrucWorkerProtocol.ReadFrameResponse(lane.Process.StandardOutput.BaseStream, pixels,
                out bool repeated, out string? message);
            if (status != 0)
                throw new EngineException(message ?? $"El auxiliar FRUC devolvió el estado {status}.");
            lane.Repeated = repeated;
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or InvalidDataException)
        {
            throw new EngineException(
                $"El auxiliar FRUC terminó inesperadamente. Últimas líneas de stderr:\n{lane.Stderr.Text()}");
        }
    }

    private Lane StartLane(WorkerCommand worker, int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        var psi = new ProcessStartInfo(worker.ExePath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in worker.Arguments) psi.ArgumentList.Add(a);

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
            throw new EngineException(
                $"No se pudo iniciar el auxiliar FRUC {Path.GetFileName(worker.ExePath)}: {ex.Message}");
        }
        if (!started)
        {
            process.Dispose();
            throw new EngineException($"No se pudo iniciar el auxiliar FRUC {Path.GetFileName(worker.ExePath)}.");
        }
        process.BeginErrorReadLine();

        // Registered before the handshake so that a failing lane is killed with the others.
        var lane = new Lane(process, stderr, new byte[_frameBytes]);
        _lanes.Add(lane);
        _processIds.Add(process.Id);

        Task<(int Status, string? Message)> reply = Task.Run(() =>
        {
            FrucWorkerProtocol.WriteStartup(process.StandardInput.BaseStream, width, height, format, colorSpace);
            int status = FrucWorkerProtocol.ReadStatus(process.StandardOutput.BaseStream, out string? message);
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
            throw new EngineException(
                $"El auxiliar FRUC terminó al arrancar. Últimas líneas de stderr:\n{stderr.Text()}");
        }
        if (!answered)
            throw new EngineException("El auxiliar FRUC no respondió al arrancar.");

        (int status, string? text) = reply.Result;
        if (status != 0)
            throw new EngineException(text ?? $"El auxiliar FRUC devolvió el estado {status} al arrancar.");
        return lane;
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
    }
}
