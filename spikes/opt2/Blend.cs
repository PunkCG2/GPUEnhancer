// Spike: what does it cost to run VSR as well as the generative model on every frame and mix the two results?
// Called from Program.cs (mode "blend"). Frames are synthetic NV12; no ffmpeg is involved, so the numbers are the
// upscaling alone.
using System.Diagnostics;
using System.Numerics;
using GpuEnhancer.Engine;

internal static class BlendSpike
{
    public static int Run(string productModels, int width, int height, int factor, int frames)
    {
        var colorSpace = new ColorSpace(ColorMatrix.Bt709, false);
        int outW = width * factor, outH = height * factor;
        int plane = width * height;
        var input = new byte[plane * 3 / 2];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                input[y * width + x] = (byte)(40 + 150 * (0.5 + 0.5 * Math.Sin(x * 0.03) * Math.Cos(y * 0.02)));
        Array.Fill(input, (byte)128, plane, plane / 2);
        var fromGen = new byte[outW * outH * 3 / 2];
        var fromVsr = new byte[outW * outH * 3 / 2];
        var mixed = new byte[outW * outH * 3 / 2];

        Console.WriteLine($"== blend {width}x{height} -> {outW}x{outH} ({factor}x), {frames} frames ==");
        using var core = new NativeCore();
        using IVsr vsr = core.CreateVsr(width, height, outW, outH, 4, PixelFormat.Nv12, colorSpace);
        using IVsr gen = GenerativeUpscaler.Create(productModels, width, height, outW, outH, PixelFormat.Nv12, colorSpace);
        for (int i = 0; i < 5; i++) { vsr.Process(input, fromVsr); gen.Process(input, fromGen); }

        double Time(Action body)
        {
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++) body();
            return clock.Elapsed.TotalMilliseconds / frames;
        }

        double genOnly = Time(() => gen.Process(input, fromGen));
        double vsrOnly = Time(() => vsr.Process(input, fromVsr));
        double mixOnly = Time(() => Mix(fromGen, fromVsr, mixed, 128));
        double sequential = Time(() =>
        {
            gen.Process(input, fromGen);
            vsr.Process(input, fromVsr);
            Mix(fromGen, fromVsr, mixed, 128);
        });
        // Both upscalers at once, each on its own thread, then the mix.
        double together = Time(() =>
        {
            var other = new Thread(() => vsr.Process(input, fromVsr));
            other.Start();
            gen.Process(input, fromGen);
            other.Join();
            Mix(fromGen, fromVsr, mixed, 128);
        });

        void Line(string name, double ms) =>
            Console.WriteLine($"{name,-34} {ms,7:0.00} ms = {1000 / ms,6:0.0} fps  ({genOnly / ms:0.00}x of generative alone)");
        Line("generative alone", genOnly);
        Line("VSR alone", vsrOnly);
        Line("mix on the CPU alone", mixOnly);
        Line("generative + VSR + mix, in turn", sequential);
        Line("generative + VSR at once + mix", together);
        return 0;
    }

    // out = (a * weight + b * (256 - weight)) / 256, sixteen or thirty-two bytes at a time.
    private static void Mix(byte[] a, byte[] b, byte[] result, int weight)
    {
        int i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var wa = new Vector<ushort>((ushort)weight);
            var wb = new Vector<ushort>((ushort)(256 - weight));
            int step = Vector<byte>.Count;
            for (; i <= a.Length - step; i += step)
            {
                Vector.Widen(new Vector<byte>(a, i), out Vector<ushort> aLow, out Vector<ushort> aHigh);
                Vector.Widen(new Vector<byte>(b, i), out Vector<ushort> bLow, out Vector<ushort> bHigh);
                Vector<ushort> low = Vector.ShiftRightLogical(aLow * wa + bLow * wb, 8);
                Vector<ushort> high = Vector.ShiftRightLogical(aHigh * wa + bHigh * wb, 8);
                Vector.Narrow(low, high).CopyTo(result, i);
            }
        }
        for (; i < a.Length; i++)
            result[i] = (byte)((a[i] * weight + b[i] * (256 - weight)) >> 8);
    }
}
