// Optimisation spike, second pass: do GPU stages overlap when run from several threads, and where does the time
// of one picture go. Called from Program.cs (modes "par" and "img").
using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using RtxEnhancer.Engine;

internal static class ParallelSpike
{
    private static byte[] SmoothNv12(int width, int height, int shift)
    {
        int plane = width * height;
        var nv12 = new byte[plane * 3 / 2];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                nv12[y * width + x] = (byte)(40 + 150 * (0.5 + 0.5 * Math.Sin((x + shift) * 0.03) * Math.Cos(y * 0.02)));
        Array.Fill(nv12, (byte)128, plane, plane / 2);
        return nv12;
    }

    // Runs every body on its own thread, all started together; returns the wall time in ms.
    private static double Together(params Action[] bodies)
    {
        using var start = new ManualResetEventSlim();
        Thread[] threads = bodies.Select(b => new Thread(() => { start.Wait(); b(); })).ToArray();
        foreach (Thread t in threads) t.Start();
        var clock = Stopwatch.StartNew();
        start.Set();
        foreach (Thread t in threads) t.Join();
        return clock.Elapsed.TotalMilliseconds;
    }

    private static InferenceSession OpenDml(string path)
    {
        using var options = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        options.AppendExecutionProvider_DML(0);
        return new InferenceSession(path, options);
    }

    public static int Parallelism(string productModels, int width, int height, int frames)
    {
        var colorSpace = new ColorSpace(ColorMatrix.Bt709, false);
        byte[] a = SmoothNv12(width, height, 0);
        int outW = width * 2, outH = height * 2;
        Console.WriteLine($"== parallel {width}x{height} -> {outW}x{outH}, {frames} frames ==");
        using var core = new NativeCore();

        // --- VSR on 1 to 4 threads, one instance each ---
        byte[] reference = new byte[outW * outH * 3 / 2];
        double oneVsr;
        using (IVsr vsr = core.CreateVsr(width, height, outW, outH, 4, PixelFormat.Nv12, colorSpace))
        {
            for (int i = 0; i < 5; i++) vsr.Process(a, reference);
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++) vsr.Process(a, reference);
            oneVsr = clock.Elapsed.TotalMilliseconds;
            Console.WriteLine($"VSR 1 thread:  {oneVsr / frames,6:0.00} ms per frame = {frames * 1000 / oneVsr,6:0.0} fps");
        }
        foreach (int threads in new[] { 2, 3, 4 })
        {
            var created = new List<IVsr>();
            try
            {
                for (int t = 0; t < threads; t++)
                    created.Add(core.CreateVsr(width, height, outW, outH, 4, PixelFormat.Nv12, colorSpace));
            }
            catch (EngineException ex)
            {
                Console.WriteLine($"VSR {threads} instances in one process: not possible: {ex.Message}");
                foreach (IVsr v in created) v.Dispose();
                break;
            }
            IVsr[] instances = created.ToArray();
            byte[][] outputs = instances.Select(_ => new byte[reference.Length]).ToArray();
            for (int t = 0; t < threads; t++)
                for (int i = 0; i < 5; i++) instances[t].Process(a, outputs[t]);
            double ms = Together(Enumerable.Range(0, threads).Select(t => (Action)(() =>
            {
                for (int i = 0; i < frames; i++) instances[t].Process(a, outputs[t]);
            })).ToArray());
            bool same = outputs.All(o => o.AsSpan().SequenceEqual(reference));
            double fps = threads * frames * 1000 / ms;
            Console.WriteLine($"VSR {threads} threads: {fps,6:0.0} fps in total ({fps / (frames * 1000 / oneVsr):0.00}x), results equal to 1 thread: {same}");
            foreach (IVsr v in instances) v.Dispose();
        }

        // --- VSR and FRUC: one after the other against together. FRUC at the input size, then at the output size ---
        foreach ((int fw, int fh, string label) in new[]
            { (width, height, "FRUC at input size (interpolate first)"), (outW, outH, "FRUC at output size (upscale first)") })
        {
            byte[] fa = SmoothNv12(fw, fh, 0), fb = SmoothNv12(fw, fh, 6);
            using IVsr vsr = core.CreateVsr(width, height, outW, outH, 4, PixelFormat.Nv12, colorSpace);
            using var fruc = new InProcessFrameInterpolator(core, fw, fh, PixelFormat.Nv12, colorSpace);
            var scratch = new byte[reference.Length];
            double[] half = [0.5];
            fruc.Push(fa, []);
            void RunVsr() { for (int i = 0; i < frames; i++) vsr.Process(a, scratch); }
            void RunFruc() { for (int i = 0; i < frames; i++) fruc.Push(i % 2 == 0 ? fb : fa, half); }
            for (int i = 0; i < 5; i++) { vsr.Process(a, scratch); fruc.Push(i % 2 == 0 ? fb : fa, half); }
            var clock = Stopwatch.StartNew();
            RunVsr();
            double vsrMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            RunFruc();
            double frucMs = clock.Elapsed.TotalMilliseconds;
            Console.WriteLine($"{label}: VSR {vsrMs / frames:0.00} ms, FRUC {frucMs / frames:0.00} ms; one after the other {(vsrMs + frucMs) / frames:0.00} ms");
            // FRUC must stay on the thread that created it: on another thread NvOFFRUCProcess returns status 16
            // (measured here). So VSR goes to a second thread and FRUC runs on this one.
            var other = new Thread(RunVsr);
            clock.Restart();
            other.Start();
            RunFruc();
            other.Join();
            double both = clock.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   together (VSR on a second thread): {both / frames:0.00} ms per pair ({(vsrMs + frucMs) / both:0.00}x)");
        }

        // --- Generative: one session against two sessions on two threads ---
        string file = Path.Combine(productModels, "real_esrgan_general_x4v3_fp16_2x_nv12.onnx");
        float[] yuvWeight = [46.6f, 156.6f, 15.8f, -25.7f, -86.3f, 112f, 112f, -101.7f, -10.3f];
        NamedOnnxValue[] Feed() =>
        [
            NamedOnnxValue.CreateFromTensor("image", new DenseTensor<float>(new float[3 * width * height], [1, 3, height, width])),
            NamedOnnxValue.CreateFromTensor("yuv_weight", new DenseTensor<float>(yuvWeight, [3, 3, 1, 1])),
            NamedOnnxValue.CreateFromTensor("yuv_bias", new DenseTensor<float>(new[] { 16.5f, 128.5f, 128.5f }, [3])),
        ];
        int n = Math.Max(10, frames / 6);
        using InferenceSession s1 = OpenDml(file), s2 = OpenDml(file);
        NamedOnnxValue[] f1 = Feed(), f2 = Feed();
        for (int i = 0; i < 3; i++) { using var r1 = s1.Run(f1); using var r2 = s2.Run(f2); }
        var genClock = Stopwatch.StartNew();
        for (int i = 0; i < n; i++) { using var r = s1.Run(f1); }
        double one = genClock.Elapsed.TotalMilliseconds;
        double two = Together(() => { for (int i = 0; i < n; i++) { using var r = s1.Run(f1); } },
                              () => { for (int i = 0; i < n; i++) { using var r = s2.Run(f2); } });
        Console.WriteLine($"Generative 2x: 1 session {n * 1000 / one:0.0} fps; 2 sessions on 2 threads {2 * n * 1000 / two:0.0} fps in total ({2 * one / two:0.00}x)");

        // Generative and FRUC at the output size (the product order for generative).
        using var genFruc = new InProcessFrameInterpolator(core, outW, outH, PixelFormat.Nv12, colorSpace);
        byte[] ga = SmoothNv12(outW, outH, 0), gb = SmoothNv12(outW, outH, 6);
        double[] mid = [0.5];
        genFruc.Push(ga, []);
        for (int i = 0; i < 3; i++) genFruc.Push(i % 2 == 0 ? gb : ga, mid);
        genClock.Restart();
        for (int i = 0; i < n; i++) genFruc.Push(i % 2 == 0 ? gb : ga, mid);
        double genFrucMs = genClock.Elapsed.TotalMilliseconds;
        // FRUC stays on this thread (it fails on another one); the model runs on a second thread.
        var model = new Thread(() => { for (int i = 0; i < n; i++) { using var r = s1.Run(f1); } });
        genClock.Restart();
        model.Start();
        for (int i = 0; i < n; i++) genFruc.Push(i % 2 == 0 ? gb : ga, mid);
        model.Join();
        double pair = genClock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"Generative + FRUC at output size: {one / n:0.0} ms + {genFrucMs / n:0.0} ms one after the other = {(one + genFrucMs) / n:0.0} ms; together {pair / n:0.0} ms per pair ({(one + genFrucMs) / pair:0.00}x)");
        return 0;
    }

    /// One VSR loop, for running several processes at once. Waits for the start time so the loops overlap.
    public static int VsrLoop(int width, int height, int frames, long startTicks)
    {
        var colorSpace = new ColorSpace(ColorMatrix.Bt709, false);
        byte[] a = SmoothNv12(width, height, 0);
        var output = new byte[width * 2 * height * 2 * 3 / 2];
        using var core = new NativeCore();
        using IVsr vsr = core.CreateVsr(width, height, width * 2, height * 2, 4, PixelFormat.Nv12, colorSpace);
        for (int i = 0; i < 5; i++) vsr.Process(a, output);
        while (DateTime.UtcNow.Ticks < startTicks) Thread.Sleep(1);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++) vsr.Process(a, output);
        Console.WriteLine($"VSRLOOP {frames * 1000 / clock.Elapsed.TotalMilliseconds:0.0}");
        return 0;
    }

    /// A batch of pictures: reading and writing on several threads, the GPU step one at a time.
    public static int ImageBatch(string productModels, string outputFolder, string file, int jobs, bool generative, bool gpu2 = true)
    {
        Directory.CreateDirectory(outputFolder);
        using var core = new NativeCore();
        var colorSpace = new ColorSpace(ColorMatrix.Bt709, false);
        var gpu = new object();
        bool useGpu = gpu2;
        void One(int index)
        {
            ImageInfo info = ImageIo.Probe(file);
            RgbaImage source = ImageIo.Decode(file, info);
            int outW = info.Width * 2, outH = info.Height * 2;
            var pixels = new byte[outW * outH * 4];
            if (useGpu) lock (gpu)
            {
                using IVsr vsr = generative
                    ? GenerativeUpscaler.Create(productModels, info.Width, info.Height, outW, outH, PixelFormat.Rgba8, colorSpace)
                    : core.CreateVsr(info.Width, info.Height, outW, outH, 4, PixelFormat.Rgba8, colorSpace);
                vsr.Process(source.Pixels, pixels);
            }
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            string target = Path.Combine(outputFolder, $"batch{index}.png");
            ImageIo.Encode(target, new RgbaImage(outW, outH, pixels), ImageFormat.Png, 92, keepAlpha: false);
            File.Delete(target);
        }
        One(0);
        double baseline = 0;
        foreach (int workers in new[] { 1, 2, 4, 6, 8, 12, 16 })
        {
            var clock = Stopwatch.StartNew();
            Parallel.For(0, jobs, new ParallelOptions { MaxDegreeOfParallelism = workers }, One);
            double ms = clock.Elapsed.TotalMilliseconds;
            if (workers == 1) baseline = ms;
            Console.WriteLine($"{(!useGpu ? "read and write only" : generative ? "generative" : "VSR")} {jobs} pictures, {workers,2} at a time: {ms / 1000:0.00} s = {ms / jobs:0} ms per picture ({baseline / ms:0.00}x)");
        }
        return 0;
    }

    /// What it costs to find out what a file is: the two ffprobe calls the application makes, and a process start.
    public static int Probes(string[] files)
    {
        ImageIo.Probe(files[0]);
        var clock = Stopwatch.StartNew();
        foreach (string f in files) MediaProbe.Detect(f);
        double detect = clock.Elapsed.TotalMilliseconds / files.Length;
        clock.Restart();
        foreach (string f in files) ImageIo.Probe(f);
        double probe = clock.Elapsed.TotalMilliseconds / files.Length;
        string ffprobe = FfmpegLocator.Find("ffprobe.exe");
        clock.Restart();
        foreach (string f in files)
        {
            using var p = Process.Start(new ProcessStartInfo(ffprobe, "-version") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
        }
        double start = clock.Elapsed.TotalMilliseconds / files.Length;
        Console.WriteLine($"per file, {files.Length} files one after another: tell picture from video {detect:0} ms, read its properties {probe:0} ms; starting ffprobe alone ('-version') {start:0} ms");
        foreach (int workers in new[] { 4, 8, 16 })
        {
            clock.Restart();
            Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = workers }, f => { MediaProbe.Detect(f); ImageIo.Probe(f); });
            Console.WriteLine($"   both calls, {workers,2} files at a time: {clock.Elapsed.TotalMilliseconds / files.Length:0.0} ms per file");
        }
        return 0;
    }

    public static int Images(string productModels, string outputFolder, string[] files)
    {
        Directory.CreateDirectory(outputFolder);
        using var core = new NativeCore();
        var colorSpace = new ColorSpace(ColorMatrix.Bt709, false);
        foreach (string file in files)
        {
            var clock = Stopwatch.StartNew();
            ImageInfo info = ImageIo.Probe(file);
            double probe = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            RgbaImage source = ImageIo.Decode(file, info);
            double decode = clock.Elapsed.TotalMilliseconds;
            int outW = info.Width * 2, outH = info.Height * 2;
            var pixels = new byte[outW * outH * 4];
            Console.WriteLine($"{Path.GetFileName(file)} {info.Width}x{info.Height} -> {outW}x{outH}: probe {probe:0} ms, decode {decode:0} ms");
            foreach (UpscaleMethod method in new[] { UpscaleMethod.Vsr, UpscaleMethod.Generative })
            {
                if (method == UpscaleMethod.Generative && Math.Max(info.Width, info.Height) > GenerativeUpscaler.MaxInputSide) continue;
                double create = 0, process = 0;
                for (int pass = 0; pass < 2; pass++)   // the second pass is what a queue pays after its first picture
                {
                    clock.Restart();
                    using IVsr vsr = method == UpscaleMethod.Vsr
                        ? core.CreateVsr(info.Width, info.Height, outW, outH, 4, PixelFormat.Rgba8, colorSpace)
                        : GenerativeUpscaler.Create(productModels, info.Width, info.Height, outW, outH, PixelFormat.Rgba8, colorSpace);
                    create = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    vsr.Process(source.Pixels, pixels);
                    process = clock.Elapsed.TotalMilliseconds;
                }
                Console.WriteLine($"   {method,-10} create {create,5:0} ms, upscale {process,5:0} ms");
            }
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var result = new RgbaImage(outW, outH, pixels);
            foreach ((ImageFormat format, string ext) in new[] { (ImageFormat.Png, ".png"), (ImageFormat.Jpg, ".jpg"), (ImageFormat.WebP, ".webp") })
            {
                string target = Path.Combine(outputFolder, "img" + ext);
                clock.Restart();
                ImageIo.Encode(target, result, format, 92, keepAlpha: false);
                Console.WriteLine($"   encode {format,-4} {clock.Elapsed.TotalMilliseconds,6:0} ms ({new FileInfo(target).Length / 1024} KB)");
                File.Delete(target);
            }
        }
        return 0;
    }
}
