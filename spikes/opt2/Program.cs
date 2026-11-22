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

// gaps <variants folder> <product model folder> <width> <height> [frames]: what is still done on the CPU, against
// model variants that do it on the GPU (made by make_gap_variants.py). BT.709, limited range.
if (args[0] == "gaps")
{
    return Gaps(args[1], args[2], int.Parse(args[3]), int.Parse(args[4]), args.Length > 5 ? int.Parse(args[5]) : 20);
}

// par <product model folder> <width> <height> [frames]: do GPU stages overlap when run from several threads?
if (args[0] == "blend")
{
    // blend <models folder> <width> <height> <factor> [frames]
    return BlendSpike.Run(args[1], int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), args.Length > 5 ? int.Parse(args[5]) : 100);
}

if (args[0] == "par")
{
    return ParallelSpike.Parallelism(args[1], int.Parse(args[2]), int.Parse(args[3]), args.Length > 4 ? int.Parse(args[4]) : 120);
}
// vsrloop <width> <height> <frames> <start ticks>: one VSR loop, to run several processes at once.
if (args[0] == "vsrloop")
{
    return ParallelSpike.VsrLoop(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]), long.Parse(args[4]));
}
// imgbatch <product model folder> <output folder> <image> <jobs> <vsr|gen>: a batch with several pictures at a time.
if (args[0] == "imgbatch")
{
    return ParallelSpike.ImageBatch(args[1], args[2], args[3], int.Parse(args[4]), args[5] == "gen", args[5] != "none");
}
// probes <folder>: the cost of finding out what each file is.
if (args[0] == "probes")
{
    return ParallelSpike.Probes(Directory.GetFiles(args[1]));
}
// img <product model folder> <output folder> <image>...: where the time of one picture goes.
if (args[0] == "img")
{
    return ParallelSpike.Images(args[1], args[2], args[3..]);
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

static double Median(int frames, Action body)
{
    for (int i = 0; i < 3; i++) body();
    var times = new List<double>();
    for (int i = 0; i < frames; i++)
    {
        var one = Stopwatch.StartNew();
        body();
        times.Add(one.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    return times[times.Count / 2];
}

static InferenceSession OpenDml(string path)
{
    using var options = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
    options.AppendExecutionProvider_DML(0);
    return new InferenceSession(path, options);
}

static (double Luma, double Chroma) MeanDifference(byte[] a, byte[] b, int plane)
{
    double luma = 0, chroma = 0;
    for (int i = 0; i < plane; i++) luma += Math.Abs(a[i] - b[i]);
    for (int i = plane; i < a.Length; i++) chroma += Math.Abs(a[i] - b[i]);
    return (luma / plane, chroma / (a.Length - plane));
}

static int Gaps(string variants, string productModels, int width, int height, int frames)
{
    var colorSpace = new ColorSpace(ColorMatrix.Bt709, false);
    const float kr = 0.2126f, kb = 0.0722f, kg = 1 - kr - kb;
    // RGB 0..1 -> codes (the same numbers as the engine's FrameConvert.YuvCoefficients).
    float cbS = 224f / (2 * (1 - kb)), crS = 224f / (2 * (1 - kr));
    float[] yuvWeight = [219 * kr, 219 * kg, 219 * kb, -cbS * kr, -cbS * kg, cbS * (1 - kb), crS * (1 - kr), -crS * kg, -crS * kb];
    float[] yuvBias = [16.5f, 128.5f, 128.5f];
    // Codes (Y, Cb, Cr) -> RGB 0..1 (the same arithmetic as the engine's Nv12ToRgbPlanar).
    float ls = 1f / 219f, cs = 1f / 224f, crToR = 2 * (1 - kr) * cs, cbToB = 2 * (1 - kb) * cs;
    float gCb = -kb * cbToB / kg, gCr = -kr * crToR / kg;
    float[] rgbWeight = [ls, 0, crToR, ls, gCb, gCr, ls, cbToB, 0];
    float[] rgbBias = [-16 * ls - 128 * crToR, -16 * ls - 128 * (gCb + gCr), -16 * ls - 128 * cbToB];

    // A smooth NV12 frame with colour.
    int plane = width * height;
    var nv12 = new byte[plane * 3 / 2];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            nv12[y * width + x] = (byte)(40 + 150 * (0.5 + 0.5 * Math.Sin(x * 0.03) * Math.Cos(y * 0.02)));
    for (int cy = 0; cy < height / 2; cy++)
        for (int cx = 0; cx < width / 2; cx++)
        {
            nv12[plane + cy * width + cx * 2] = (byte)(128 + 40 * Math.Sin(cx * 0.05));
            nv12[plane + cy * width + cx * 2 + 1] = (byte)(128 + 40 * Math.Cos(cy * 0.04));
        }

    Console.WriteLine($"== gaps {width}x{height}, {frames} frames ==");
    var product = new Dictionary<int, byte[]>();
    var productMs = new Dictionary<int, double>();
    foreach (int factor in new[] { 2, 3, 4 })
    {
        int outW = width * factor, outH = height * factor;
        using IVsr up = GenerativeUpscaler.Create(productModels, width, height, outW, outH, PixelFormat.Nv12, colorSpace);
        var dst = new byte[outW * outH * 3 / 2];
        productMs[factor] = Median(frames, () => up.Process(nv12, dst));
        product[factor] = dst;
        Console.WriteLine($"product {factor}x                         {productMs[factor],7:0.0} ms");
    }

    var yuvFeed = new[]
    {
        NamedOnnxValue.CreateFromTensor("yuv_weight", new DenseTensor<float>(yuvWeight, [3, 3, 1, 1])),
        NamedOnnxValue.CreateFromTensor("yuv_bias", new DenseTensor<float>(yuvBias, [3])),
    };
    var floats = new float[3 * plane];   // content does not change the speed
    NamedOnnxValue image = NamedOnnxValue.CreateFromTensor("image", new DenseTensor<float>(floats, [1, 3, height, width]));

    // Gap 1: the input conversion. Model alone with a ready float picture, then with the conversion on the GPU.
    foreach ((int factor, string file, string variant) in new[]
        { (2, "real_esrgan_general_x4v3_fp16_2x_nv12.onnx", "nv12in_2x.onnx"), (4, "real_esrgan_general_x4v3_fp16_nv12.onnx", "nv12in_4x.onnx") })
    {
        int outW = width * factor, outH = height * factor;
        var dst = new byte[outW * outH * 3 / 2];
        void Collect(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
        {
            ((DenseTensor<byte>)results.First(r => r.Name == "luma").AsTensor<byte>()).Buffer.Span.CopyTo(dst);
            ((DenseTensor<byte>)results.First(r => r.Name == "chroma").AsTensor<byte>()).Buffer.Span.CopyTo(dst.AsSpan(outW * outH));
        }

        using (InferenceSession session = OpenDml(Path.Combine(productModels, file)))
        {
            NamedOnnxValue[] feed = [image, .. yuvFeed];
            double ms = Median(frames, () => { using var r = session.Run(feed); Collect(r); });
            Console.WriteLine($"model {factor}x, float picture ready        {ms,7:0.0} ms   -> CPU input conversion in the product: {productMs[factor] - ms,5:0.0} ms");
        }

        using (InferenceSession session = OpenDml(Path.Combine(variants, variant)))
        {
            var luma = new byte[plane];
            var chroma = new byte[plane / 2];
            NamedOnnxValue[] feed =
            [
                NamedOnnxValue.CreateFromTensor("luma_in", new DenseTensor<byte>(luma, [1, 1, height, width])),
                NamedOnnxValue.CreateFromTensor("chroma_in", new DenseTensor<byte>(chroma, [1, height / 2, width / 2, 2])),
                NamedOnnxValue.CreateFromTensor("rgb_weight", new DenseTensor<float>(rgbWeight, [3, 3, 1, 1])),
                NamedOnnxValue.CreateFromTensor("rgb_bias", new DenseTensor<float>(rgbBias, [3])),
                .. yuvFeed,
            ];
            double ms = Median(frames, () =>
            {
                nv12.AsSpan(0, plane).CopyTo(luma);
                nv12.AsSpan(plane).CopyTo(chroma);
                using var r = session.Run(feed);
                Collect(r);
            });
            (double dl, double dc) = MeanDifference(dst, product[factor], outW * outH);
            Console.WriteLine($"model {factor}x, NV12 in on the GPU (whole)   {ms,7:0.0} ms   vs product {productMs[factor],5:0.0} ms; mean difference luma {dl:0.00}, chroma {dc:0.00}");
        }
    }

    // Gap 2: a size between 2x and 4x (3x). Product: RGB model + reduction and conversion on the CPU.
    try
    {
        using InferenceSession session = OpenDml(Path.Combine(variants, "resize_4x.onnx"));
        int outW = width * 3, outH = height * 3;
        var dst = new byte[outW * outH * 3 / 2];
        NamedOnnxValue[] feed =
        [
            image,
            NamedOnnxValue.CreateFromTensor("out_size", new DenseTensor<long>(new long[] { 1, 3, outH, outW }, [4])),
            .. yuvFeed,
        ];
        double ms = Median(frames, () =>
        {
            using var r = session.Run(feed);
            ((DenseTensor<byte>)r.First(x => x.Name == "luma").AsTensor<byte>()).Buffer.Span.CopyTo(dst);
            ((DenseTensor<byte>)r.First(x => x.Name == "chroma").AsTensor<byte>()).Buffer.Span.CopyTo(dst.AsSpan(outW * outH));
        });
        Console.WriteLine($"model 3x, reduced on the GPU, float ready {ms,7:0.0} ms   vs product 3x {productMs[3],5:0.0} ms (which includes the CPU input conversion)");

        // Same picture through both, to compare the results: the float picture the product would build from nv12.
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float luma = nv12[y * width + x], cb = nv12[plane + (y / 2) * width + (x & ~1)], cr = nv12[plane + (y / 2) * width + (x & ~1) + 1];
                for (int c = 0; c < 3; c++)
                    floats[c * plane + y * width + x] = Math.Clamp(
                        rgbWeight[3 * c] * luma + rgbWeight[3 * c + 1] * cb + rgbWeight[3 * c + 2] * cr + rgbBias[c], 0f, 1f);
            }
        using (var r = session.Run(feed))
        {
            ((DenseTensor<byte>)r.First(x => x.Name == "luma").AsTensor<byte>()).Buffer.Span.CopyTo(dst);
            ((DenseTensor<byte>)r.First(x => x.Name == "chroma").AsTensor<byte>()).Buffer.Span.CopyTo(dst.AsSpan(outW * outH));
        }
        (double dl, double dc) = MeanDifference(dst, product[3], outW * outH);
        int worst = 0;
        for (int i = 0; i < outW * outH; i++) worst = Math.Max(worst, Math.Abs(dst[i] - product[3][i]));
        Console.WriteLine($"   3x GPU against product 3x: mean difference luma {dl:0.00}, chroma {dc:0.00}; largest luma difference {worst}");
    }
    catch (OnnxRuntimeException ex)
    {
        Console.WriteLine("3x on the GPU failed: " + ex.Message.Split('\n')[0]);
    }
    return 0;
}
