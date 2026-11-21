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
