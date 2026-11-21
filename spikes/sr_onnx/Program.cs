// Risk spike: a small generative super-resolution model (realesr-general-x4v3, ONNX) next to VSR.
// Usage: sr_onnx <model.onnx> <input image> <output.png> [cpu]
// The model takes a fixed 128x128 RGB tile and gives 512x512. The picture is cut into overlapping tiles; only the
// centre of each result is kept, so the tile borders do not show. ffmpeg reads and writes the picture.
using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

const int Tile = 128;      // model input
const int Scale = 4;       // model factor
const int Margin = 8;      // input pixels dropped at each tile edge (the context the centre needs)
const int Step = Tile - 2 * Margin;

// bench <model.onnx> <width> <height> [frames]: whole-frame inference speed with a free-size model (no ffmpeg).
// full <model.onnx> <input image> <output.png>: one whole-frame pass on a real picture, to check the result.
if (args.Length >= 4 && args[0] == "bench")
{
    return Bench(args[1], int.Parse(args[2]), int.Parse(args[3]), args.Length > 4 ? int.Parse(args[4]) : 30);
}
if (args.Length >= 4 && args[0] == "full")
{
    return Full(args[1], args[2], args[3]);
}
// video <model.onnx> <input video> <output.mp4> <start seconds> <duration seconds>: a segment, frame by frame.
if (args.Length >= 6 && args[0] == "video")
{
    return Video(args[1], args[2], args[3], args[4], args[5]);
}

if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: sr_onnx <model.onnx> <input image> <output.png> [cpu]");
    return 2;
}
string modelPath = args[0], inputPath = args[1], outputPath = args[2];
bool cpu = args.Length > 3 && args[3] == "cpu";

var total = Stopwatch.StartNew();
(int width, int height) = Probe(inputPath);
byte[] rgb = Run("ffmpeg", ["-v", "error", "-i", inputPath, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], null);
if (rgb.Length != width * height * 3) throw new InvalidOperationException($"decoded {rgb.Length} bytes, expected {width * height * 3}");
double decodeMs = total.Elapsed.TotalMilliseconds;

var load = Stopwatch.StartNew();
using var options = new SessionOptions();
if (!cpu)
{
    // DirectML needs these two settings.
    options.EnableMemoryPattern = false;
    options.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
    options.AppendExecutionProvider_DML(0);
}
using var session = new InferenceSession(modelPath, options);
string inputName = session.InputMetadata.Keys.Single();
double loadMs = load.Elapsed.TotalMilliseconds;

int outW = width * Scale, outH = height * Scale;
byte[] output = new byte[outW * outH * 3];
var tensor = new DenseTensor<float>([1, 3, Tile, Tile]);
int tiles = 0;
var infer = Stopwatch.StartNew();
double firstMs = 0;
for (int ty = 0; ty < height; ty += Step)
{
    for (int tx = 0; tx < width; tx += Step)
    {
        // The tile covers [tx - Margin, tx - Margin + Tile). Pixels outside the picture repeat the edge.
        for (int y = 0; y < Tile; y++)
        {
            int sy = Math.Clamp(ty - Margin + y, 0, height - 1);
            for (int x = 0; x < Tile; x++)
            {
                int sx = Math.Clamp(tx - Margin + x, 0, width - 1);
                int s = (sy * width + sx) * 3;
                tensor[0, 0, y, x] = rgb[s] / 255f;
                tensor[0, 1, y, x] = rgb[s + 1] / 255f;
                tensor[0, 2, y, x] = rgb[s + 2] / 255f;
            }
        }

        using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        ReadOnlySpan<float> o = results[0].AsTensor<float>().ToDenseTensor().Buffer.Span;
        int plane = Tile * Scale * Tile * Scale;
        int rowLen = Tile * Scale;

        // Keep the centre: output pixels [Margin*Scale, (Margin+Step)*Scale) of the tile, clipped to the picture.
        int keepW = Math.Min(Step, width - tx) * Scale, keepH = Math.Min(Step, height - ty) * Scale;
        for (int y = 0; y < keepH; y++)
        {
            int oy = Margin * Scale + y;
            int d = ((ty * Scale + y) * outW + tx * Scale) * 3;
            for (int x = 0; x < keepW; x++)
            {
                int i = oy * rowLen + Margin * Scale + x;
                output[d++] = ToByte(o[i]);
                output[d++] = ToByte(o[plane + i]);
                output[d++] = ToByte(o[2 * plane + i]);
            }
        }
        tiles++;
        if (tiles == 1) firstMs = infer.Elapsed.TotalMilliseconds;
    }
}
double inferMs = infer.Elapsed.TotalMilliseconds;

var encode = Stopwatch.StartNew();
Run("ffmpeg", ["-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{outW}x{outH}", "-i", "-",
    "-frames:v", "1", "-update", "1", outputPath], output);
Console.WriteLine($"{Path.GetFileName(inputPath)}: {width}x{height} -> {outW}x{outH}  provider={(cpu ? "cpu" : "directml")}  tiles={tiles}");
Console.WriteLine($"  decode {decodeMs:0} ms | load model {loadMs:0} ms | inference {inferMs:0} ms (first tile {firstMs:0} ms, then {(inferMs - firstMs) / Math.Max(1, tiles - 1):0.0} ms per tile) | encode {encode.Elapsed.TotalMilliseconds:0} ms | total {total.Elapsed.TotalMilliseconds:0} ms");
return 0;

static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

static InferenceSession Open(string modelPath)
{
    var options = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
    options.AppendExecutionProvider_DML(0);
    return new InferenceSession(modelPath, options);
}

static int Bench(string modelPath, int width, int height, int frames)
{
    var load = Stopwatch.StartNew();
    using InferenceSession session = Open(modelPath);
    string inputName = session.InputMetadata.Keys.Single();
    double loadMs = load.Elapsed.TotalMilliseconds;

    // A frame of noise: the speed of this network does not depend on the content.
    var data = new float[3 * width * height];
    var random = new Random(1);
    for (int i = 0; i < data.Length; i++) data[i] = (float)random.NextDouble();
    var tensor = new DenseTensor<float>(data, [1, 3, height, width]);
    var input = new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) };

    var first = Stopwatch.StartNew();
    using (var warm = session.Run(input)) { }
    double firstMs = first.Elapsed.TotalMilliseconds;

    var times = new List<double>();
    for (int i = 0; i < frames; i++)
    {
        var one = Stopwatch.StartNew();
        using var results = session.Run(input);
        // Touch the output: the result must really be in system memory, as a video pipeline needs it.
        _ = results[0].AsTensor<float>().Length;
        times.Add(one.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    double median = times[times.Count / 2];
    Console.WriteLine($"{width}x{height} -> {width * 4}x{height * 4}: load {loadMs:0} ms, first frame {firstMs:0} ms, median {median:0.0} ms per frame = {1000 / median:0.0} fps (min {times[0]:0.0}, max {times[^1]:0.0}, {frames} frames)");
    return 0;
}

static int Video(string modelPath, string inputPath, string outputPath, string start, string duration)
{
    (int width, int height) = Probe(inputPath);
    byte[] rateText = Run("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=r_frame_rate", "-of", "csv=p=0", inputPath], null);
    string rate = System.Text.Encoding.ASCII.GetString(rateText).Trim().Split('\n')[0].Trim();
    int outW = width * 4, outH = height * 4;

    using InferenceSession session = Open(modelPath);
    string inputName = session.InputMetadata.Keys.Single();

    Process decoder = Start("ffmpeg", ["-v", "error", "-ss", start, "-t", duration, "-i", inputPath, "-map", "0:v:0",
        "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]);
    decoder.StandardInput.Close();
    Process encoder = Start("ffmpeg", ["-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{outW}x{outH}", "-r", rate,
        "-i", "-", "-c:v", "hevc_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", "20", "-b:v", "0", "-pix_fmt", "yuv420p", "-tag:v", "hvc1", outputPath]);
    _ = encoder.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
    _ = encoder.StandardError.ReadToEndAsync();
    _ = decoder.StandardError.ReadToEndAsync();

    int plane = width * height, outPlane = outW * outH;
    byte[] frame = new byte[plane * 3];
    byte[] result = new byte[outPlane * 3];
    float[] data = new float[plane * 3];
    var tensor = new DenseTensor<float>(data, [1, 3, height, width]);
    var input = new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) };
    Stream source = decoder.StandardOutput.BaseStream, sink = encoder.StandardInput.BaseStream;
    int frames = 0;
    double inferMs = 0;
    var clock = Stopwatch.StartNew();
    while (true)
    {
        int got = 0;
        while (got < frame.Length)
        {
            int n = source.Read(frame, got, frame.Length - got);
            if (n == 0) break;
            got += n;
        }
        if (got < frame.Length) break;
        for (int i = 0; i < plane; i++)
        {
            data[i] = frame[i * 3] / 255f;
            data[plane + i] = frame[i * 3 + 1] / 255f;
            data[2 * plane + i] = frame[i * 3 + 2] / 255f;
        }
        var one = Stopwatch.StartNew();
        using var results = session.Run(input);
        ReadOnlySpan<float> o = ((DenseTensor<float>)results[0].AsTensor<float>()).Buffer.Span;
        inferMs += one.Elapsed.TotalMilliseconds;
        for (int i = 0; i < outPlane; i++)
        {
            result[i * 3] = ToByte(o[i]);
            result[i * 3 + 1] = ToByte(o[outPlane + i]);
            result[i * 3 + 2] = ToByte(o[2 * outPlane + i]);
        }
        sink.Write(result, 0, result.Length);
        frames++;
    }
    encoder.StandardInput.Close();
    encoder.WaitForExit();
    decoder.WaitForExit();
    double seconds = clock.Elapsed.TotalSeconds;
    Console.WriteLine($"{width}x{height} -> {outW}x{outH}: {frames} frames in {seconds:0.00} s = {frames / seconds:0.0} fps end to end (inference alone {inferMs / Math.Max(1, frames):0.0} ms per frame)");
    return encoder.ExitCode;
}

static Process Start(string exe, string[] arguments)
{
    var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    foreach (string a in arguments) psi.ArgumentList.Add(a);
    return Process.Start(psi)!;
}

static int Full(string modelPath, string inputPath, string outputPath)
{
    (int width, int height) = Probe(inputPath);
    byte[] rgb = Run("ffmpeg", ["-v", "error", "-i", inputPath, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], null);
    using InferenceSession session = Open(modelPath);
    string inputName = session.InputMetadata.Keys.Single();
    var data = new float[3 * width * height];
    int plane = width * height;
    for (int i = 0; i < plane; i++)
    {
        data[i] = rgb[i * 3] / 255f;
        data[plane + i] = rgb[i * 3 + 1] / 255f;
        data[2 * plane + i] = rgb[i * 3 + 2] / 255f;
    }
    var clock = Stopwatch.StartNew();
    using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, new DenseTensor<float>(data, [1, 3, height, width]))]);
    double ms = clock.Elapsed.TotalMilliseconds;
    DenseTensor<float> dense = results[0].AsTensor<float>().ToDenseTensor();
    int outW = dense.Dimensions[3], outH = dense.Dimensions[2];
    ReadOnlySpan<float> o = dense.Buffer.Span;
    int outPlane = outW * outH;
    byte[] output = new byte[outPlane * 3];
    for (int i = 0; i < outPlane; i++)
    {
        output[i * 3] = ToByte(o[i]);
        output[i * 3 + 1] = ToByte(o[outPlane + i]);
        output[i * 3 + 2] = ToByte(o[2 * outPlane + i]);
    }
    Run("ffmpeg", ["-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{outW}x{outH}", "-i", "-",
        "-frames:v", "1", "-update", "1", outputPath], output);
    Console.WriteLine($"{Path.GetFileName(inputPath)}: {width}x{height} -> {outW}x{outH} in one pass, inference {ms:0} ms (includes first-run cost)");
    return 0;
}

static (int, int) Probe(string path)
{
    byte[] text = Run("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=p=0:s=x", path], null);
    string[] parts = System.Text.Encoding.ASCII.GetString(text).Trim().Split('\n')[0].Trim().Split('x');
    return (int.Parse(parts[0]), int.Parse(parts[1]));
}

static byte[] Run(string exe, string[] arguments, byte[]? stdin)
{
    var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
    foreach (string a in arguments) psi.ArgumentList.Add(a);
    using Process p = Process.Start(psi)!;
    Task<string> err = p.StandardError.ReadToEndAsync();
    Task feed = Task.Run(() =>
    {
        try { if (stdin is not null) p.StandardInput.BaseStream.Write(stdin, 0, stdin.Length); }
        catch (IOException) { }
        finally { try { p.StandardInput.Close(); } catch (IOException) { } }
    });
    using var ms = new MemoryStream();
    p.StandardOutput.BaseStream.CopyTo(ms);
    p.WaitForExit();
    feed.Wait();
    if (p.ExitCode != 0) throw new InvalidOperationException($"{exe} exit {p.ExitCode}: {err.Result}");
    return ms.ToArray();
}
