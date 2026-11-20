// ffpipe: spike M0. Decodifica un video con ffmpeg a bgra crudo por stdout,
// copia cada fotograma sin modificarlo y lo vuelve a codificar con hevc_nvenc
// leyendo bgra crudo por stdin. Audio copiado de la entrada. Desechable.
// Uso: ffpipe <entrada> <salida.mp4> [--hwdec]

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

internal sealed class PipeException(string message) : Exception(message);

// Guarda las ultimas lineas de stderr; se llena desde el evento asincrono ErrorDataReceived.
internal sealed class StderrTail
{
    private const int Keep = 20;
    private readonly object _lock = new();
    private readonly Queue<string> _lines = new();

    public void Add(string? line)
    {
        if (line is null) return;
        lock (_lock)
        {
            _lines.Enqueue(line);
            while (_lines.Count > Keep) _lines.Dequeue();
        }
    }

    public string Text()
    {
        lock (_lock)
            return _lines.Count == 0 ? "(sin salida en stderr)" : string.Join("\n    ", _lines);
    }
}

internal static class Program
{
    private static readonly StderrTail DecErr = new();
    private static readonly StderrTail EncErr = new();

    private static int Main(string[] args)
    {
        bool hwdec = args.Contains("--hwdec");
        string[] pos = args.Where(a => a != "--hwdec").ToArray();
        if (pos.Length != 2)
        {
            Console.Error.WriteLine("FAIL uso: ffpipe <entrada> <salida.mp4> [--hwdec]");
            return 1;
        }

        string input = Path.GetFullPath(pos[0]);
        string output = Path.GetFullPath(pos[1]);
        Process? dec = null;
        Process? enc = null;
        var sw = Stopwatch.StartNew();

        try
        {
            var (w, h, rate) = Probe(input);
            dec = StartFfmpeg(DecoderArgs(input, hwdec), DecErr, redirectOut: true);
            dec.StandardInput.Close(); // el decodificador no debe leer del teclado
            enc = StartFfmpeg(EncoderArgs(input, output, w, h, rate), EncErr, redirectOut: false);

            long frames = Copy(dec, enc, w, h);

            enc.StandardInput.Close(); // fin de flujo para el codificador
            dec.WaitForExit();
            enc.WaitForExit();

            if (dec.ExitCode != 0) throw new PipeException($"decodificador termino con codigo {dec.ExitCode}");
            if (enc.ExitCode != 0) throw new PipeException($"codificador termino con codigo {enc.ExitCode}");
            if (frames == 0) throw new PipeException("0 fotogramas leidos de la entrada");

            sw.Stop();
            double secs = sw.Elapsed.TotalSeconds;
            double fps = frames / secs;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"OK frames={frames} seconds={secs:F2} fps={fps:F2}"));
            return 0;
        }
        catch (Exception ex)
        {
            Kill(dec);
            Kill(enc);
            try { if (File.Exists(output)) File.Delete(output); } catch (IOException) { }
            Console.Error.WriteLine("FAIL " + ex.Message);
            Console.Error.WriteLine("  stderr decodificador (ultimas lineas):");
            Console.Error.WriteLine("    " + DecErr.Text());
            Console.Error.WriteLine("  stderr codificador (ultimas lineas):");
            Console.Error.WriteLine("    " + EncErr.Text());
            return 1;
        }
    }

    // ffprobe -> ancho, alto y r_frame_rate como "num/den".
    private static (int w, int h, string rate) Probe(string input)
    {
        var psi = new ProcessStartInfo("ffprobe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in new[]
        {
            "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=width,height,r_frame_rate", "-of", "json", input,
        })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new PipeException("no se pudo iniciar ffprobe");
        Task<string> errTask = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        string err = errTask.Result.Trim();
        if (p.ExitCode != 0)
            throw new PipeException($"ffprobe fallo con codigo {p.ExitCode}: {err}");

        using var doc = JsonDocument.Parse(stdout);
        var streams = doc.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() == 0)
            throw new PipeException("ffprobe no encontro pista de video en la entrada");

        var st = streams[0];
        int w = st.GetProperty("width").GetInt32();
        int h = st.GetProperty("height").GetInt32();
        string rate = st.GetProperty("r_frame_rate").GetString() ?? "";
        var parts = rate.Split('/');
        if (w <= 0 || h <= 0 || parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int num) || num <= 0
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int den) || den <= 0)
            throw new PipeException($"ffprobe devolvio dimensiones o fps no validos: {w}x{h} r_frame_rate={rate}");

        return (w, h, rate);
    }

    private static List<string> DecoderArgs(string input, bool hwdec)
    {
        var a = new List<string> { "-v", "error" };
        if (hwdec) a.AddRange(new[] { "-hwaccel", "cuda" });
        a.AddRange(new[] { "-i", input, "-map", "0:v:0", "-f", "rawvideo", "-pix_fmt", "bgra", "-" });
        return a;
    }

    private static List<string> EncoderArgs(string input, string output, int w, int h, string rate)
    {
        return new List<string>
        {
            "-v", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "bgra",
            "-s", $"{w}x{h}", "-r", rate, "-i", "-",
            "-i", input,
            "-map", "0:v", "-map", "1:a?",
            "-c:v", "hevc_nvenc", "-pix_fmt", "yuv420p",
            "-c:a", "copy",
            output,
        };
    }

    private static Process StartFfmpeg(List<string> args, StderrTail tail, bool redirectOut)
    {
        var psi = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = redirectOut,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var p = new Process { StartInfo = psi };
        // stderr se consume de forma asincrona durante toda la ejecucion: evita el bloqueo por bufer lleno.
        p.ErrorDataReceived += (_, e) => tail.Add(e.Data);
        if (!p.Start()) throw new PipeException("no se pudo iniciar ffmpeg");
        p.BeginErrorReadLine();
        return p;
    }

    // Lee del decodificador acumulando lecturas parciales hasta un fotograma completo y lo escribe al codificador.
    private static long Copy(Process dec, Process enc, int w, int h)
    {
        int frameSize = checked(w * h * 4);
        byte[] buf = new byte[frameSize];
        Stream src = dec.StandardOutput.BaseStream;
        Stream dst = enc.StandardInput.BaseStream;
        long frames = 0;

        while (true)
        {
            int got = 0;
            while (got < frameSize)
            {
                int n = src.Read(buf, got, frameSize - got);
                if (n == 0) break;
                got += n;
            }

            if (got == 0) break; // fin de flujo limpio
            if (got < frameSize)
                throw new PipeException($"fin de flujo con fotograma incompleto: {got} de {frameSize} bytes (fotograma {frames})");

            try
            {
                dst.Write(buf, 0, frameSize);
            }
            catch (IOException ex)
            {
                throw new PipeException($"el codificador cerro su entrada tras {frames} fotogramas: {ex.Message}");
            }
            frames++;
        }

        try { dst.Flush(); }
        catch (IOException ex)
        {
            throw new PipeException($"el codificador cerro su entrada al vaciar: {ex.Message}");
        }
        return frames;
    }

    private static void Kill(Process? p)
    {
        try
        {
            if (p is not null && !p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
    }
}
