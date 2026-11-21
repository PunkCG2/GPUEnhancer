// Optimisation spike, second pass: where the time of the generative path goes, and what model variants would save.
// Usage: opt2 <variants folder> <product model folder> <width> <height> [frames]
// Variants (made by make_variant.py): f32, fp16, f32_u8, fp16_u8, f32_pool_u8, fp16_pool_u8.
using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using RtxEnhancer.Engine;

// first <model.onnx> <width> <height>: what a one-shot process pays: opening the model and its first two runs.
if (args[0] == "first")
{
    int w = int.Parse(args[2]), h = int.Parse(args[3]);
    var total = Stopwatch.StartNew();
    using var o = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
    o.AppendExecutionProvider_DML(0);
    using var s = new InferenceSession(args[1], o);
    double open = total.Elapsed.TotalMilliseconds;
    var feed = new[] { NamedOnnxValue.CreateFromTensor(s.InputMetadata.Keys.Single(), new DenseTensor<float>(new float[3 * w * h], [1, 3, h, w])) };
    var one = Stopwatch.StartNew();
    using (var r = s.Run(feed)) { }
    double firstRun = one.Elapsed.TotalMilliseconds;
    one.Restart();
    using (var r = s.Run(feed)) { }
    Console.WriteLine($"{Path.GetFileName(args[1]),-40} {w}x{h}: open {open,5:0} ms, first run {firstRun,5:0} ms, second run {one.Elapsed.TotalMilliseconds,5:0} ms");
    return 0;
}

string variants = args[0], productModels = args[1];
int width = int.Parse(args[2]), height = int.Parse(args[3]);
int frames = args.Length > 4 ? int.Parse(args[4]) : 20;

// A smooth picture with some noise: closer to real content than pure noise for the numeric comparison.
var data = new float[3 * width * height];
var random = new Random(1);
for (int c = 0; c < 3; c++)
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            data[(c * height + y) * width + x] = Math.Clamp(
                0.5f + 0.4f * MathF.Sin(x * 0.02f + c) * MathF.Cos(y * 0.03f) + 0.05f * ((float)random.NextDouble() - 0.5f), 0f, 1f);

Console.WriteLine($"== {width}x{height}, {frames} frames ==");
byte[]? reference4x = null, reference2x = null;
foreach (string name in new[] { "f32", "fp16", "f32_u8", "fp16_u8", "f32_pool_u8", "fp16_pool_u8" })
{
    using var options = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
    options.AppendExecutionProvider_DML(0);
    var load = Stopwatch.StartNew();
    using var session = new InferenceSession(Path.Combine(variants, name + ".onnx"), options);
    double loadMs = load.Elapsed.TotalMilliseconds;
    var input = new[] { NamedOnnxValue.CreateFromTensor("image", new DenseTensor<float>(data, [1, 3, height, width])) };
    bool bytes = name.Contains("u8");

    for (int i = 0; i < 3; i++) { using var warm = session.Run(input); }
    var times = new List<double>();
    byte[] last = [];
    for (int i = 0; i < frames; i++)
    {
        var one = Stopwatch.StartNew();
        using var results = session.Run(input);
        long touched = bytes
            ? ((DenseTensor<byte>)results[0].AsTensor<byte>()).Buffer.Span[0]
            : (long)((DenseTensor<float>)results[0].AsTensor<float>()).Buffer.Span[0];
        times.Add(one.Elapsed.TotalMilliseconds);
        if (i == frames - 1)
        {
            if (bytes) last = ((DenseTensor<byte>)results[0].AsTensor<byte>()).Buffer.ToArray();
            else
            {
                ReadOnlySpan<float> f = ((DenseTensor<float>)results[0].AsTensor<float>()).Buffer.Span;
                last = new byte[f.Length];
                for (int k = 0; k < f.Length; k++) last[k] = (byte)(Math.Clamp(f[k], 0f, 1f) * 255f + 0.5f);
            }
        }
    }
    times.Sort();
    double median = times[times.Count / 2];

    // Numeric check against the float model (4x), or against its 2x2 mean (pool variants).
    string check = "";
    bool pooled = name.Contains("pool");
    if (name == "f32")
    {
        reference4x = last;
        int w4 = width * 4, h4 = height * 4, w2 = width * 2, h2 = height * 2;
        reference2x = new byte[3 * w2 * h2];
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < h2; y++)
                for (int x = 0; x < w2; x++)
                {
                    int s = (c * h4 + y * 2) * w4 + x * 2;
                    reference2x[(c * h2 + y) * w2 + x] = (byte)((last[s] + last[s + 1] + last[s + w4] + last[s + w4 + 1] + 2) / 4);
                }
    }
    else
    {
        byte[] reference = pooled ? reference2x! : reference4x!;
        if (reference.Length != last.Length) check = $" SIZE MISMATCH {last.Length} vs {reference.Length}";
        else
        {
            long sum = 0; int max = 0;
            for (int k = 0; k < last.Length; k++) { int d = Math.Abs(last[k] - reference[k]); sum += d; if (d > max) max = d; }
            check = $" diff vs f32: mean {sum / (double)last.Length:0.000}, max {max} (of 255)";
        }
    }
    Console.WriteLine($"{name,-14} load {loadMs,5:0} ms  median {median,7:0.0} ms  min {times[0],7:0.0}  = {1000 / median,6:0.0} fps{check}");
}

// The product path as it is today: NV12 in, NV12 out, conversions and reduction on the CPU.
foreach (int factor in new[] { 4, 2 })
{
    int outW = width * factor, outH = height * factor;
    using IVsr up = GenerativeUpscaler.Create(productModels, width, height, outW, outH, PixelFormat.Nv12, new ColorSpace(ColorMatrix.Bt709, false));
    byte[] src = new byte[width * height * 3 / 2];
    random.NextBytes(src);
    byte[] dst = new byte[outW * outH * 3 / 2];
    for (int i = 0; i < 3; i++) up.Process(src, dst);
    var times = new List<double>();
    for (int i = 0; i < frames; i++)
    {
        var one = Stopwatch.StartNew();
        up.Process(src, dst);
        times.Add(one.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    Console.WriteLine($"product NV12 {factor}x  median {times[times.Count / 2],7:0.0} ms  min {times[0],7:0.0}  = {1000 / times[times.Count / 2],6:0.0} fps");
}
return 0;
