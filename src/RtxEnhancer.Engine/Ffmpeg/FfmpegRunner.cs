using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;

namespace RtxEnhancer.Engine;

/// Runs ffmpeg or ffprobe with binary stdin/stdout. stderr is read asynchronously for the whole run.
internal static class FfmpegRunner
{
    private const int StderrLinesToKeep = 20;
    private const int ExitGraceMilliseconds = 5000;

    /// writeStdin feeds the process input (may be null); readStdout consumes its output (may be null).
    /// Any remaining stdout is drained. A non-zero exit code throws EngineException with the last stderr lines.
    public static void Run(string exePath, IReadOnlyList<string> arguments, CancellationToken cancel,
        Action<Stream>? writeStdin = null, Action<Stream>? readStdout = null)
    {
        cancel.ThrowIfCancellationRequested();

        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in arguments) psi.ArgumentList.Add(a);

        using var process = new Process { StartInfo = psi };
        var stderr = new StderrTail(StderrLinesToKeep);
        process.ErrorDataReceived += (_, e) => stderr.Add(e.Data);

        if (!process.Start())
            throw new EngineException($"No se pudo iniciar {Path.GetFileName(exePath)}.");
        process.BeginErrorReadLine();

        using var registration = cancel.Register(() => Kill(process));

        // Input is written on another thread so reading stdout cannot deadlock with a full input pipe.
        Task feeder = Task.Run(() =>
        {
            try
            {
                writeStdin?.Invoke(process.StandardInput.BaseStream);
            }
            catch (IOException)
            {
                // The process closed its input; its exit code explains why.
            }
            finally
            {
                CloseQuietly(process.StandardInput);
            }
        });

        Exception? readError = null;
        try
        {
            Stream stdout = process.StandardOutput.BaseStream;
            readStdout?.Invoke(stdout);
            stdout.CopyTo(Stream.Null);
        }
        catch (Exception ex)
        {
            readError = ex;
        }

        if (readError is not null && !process.WaitForExit(ExitGraceMilliseconds))
            Kill(process);

        process.WaitForExit();
        feeder.GetAwaiter().GetResult();

        if (cancel.IsCancellationRequested)
            throw new OperationCanceledException(cancel);

        if (process.ExitCode != 0)
        {
            throw new EngineException(
                $"{Path.GetFileName(exePath)} terminó con código {process.ExitCode}. Últimas líneas de stderr:\n{stderr.Text()}");
        }

        if (readError is not null)
            ExceptionDispatchInfo.Capture(readError).Throw();
    }

    /// Reads exactly buffer.Length bytes or throws EngineException.
    public static void ReadExactly(Stream stream, byte[] buffer)
    {
        int got = 0;
        while (got < buffer.Length)
        {
            int n = stream.Read(buffer, got, buffer.Length - got);
            if (n == 0)
                throw new EngineException(
                    $"ffmpeg devolvió {got} bytes; se esperaban {buffer.Length}.");
            got += n;
        }
    }

    /// Kills the process and its children. Safe to call on a process that already exited.
    internal static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        catch (Win32Exception)
        {
            // Could not kill; the wait below reports the state.
        }
    }

    private static void CloseQuietly(StreamWriter writer)
    {
        try
        {
            writer.Close();
        }
        catch (IOException)
        {
            // Pipe already closed by the process.
        }
    }

    // Keeps the last lines of stderr. Filled from the asynchronous ErrorDataReceived event.
    internal sealed class StderrTail(int keep)
    {
        private readonly object _lock = new();
        private readonly Queue<string> _lines = new();

        public void Add(string? line)
        {
            if (line is null) return;
            lock (_lock)
            {
                _lines.Enqueue(line);
                while (_lines.Count > keep) _lines.Dequeue();
            }
        }

        public string Text()
        {
            lock (_lock)
            {
                if (_lines.Count == 0) return "(sin salida en stderr)";
                var sb = new StringBuilder();
                foreach (string l in _lines) sb.Append(l).Append('\n');
                return sb.ToString().TrimEnd();
            }
        }
    }
}
