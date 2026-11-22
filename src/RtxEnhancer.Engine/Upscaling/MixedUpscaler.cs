using System.Numerics;
using System.Runtime.ExceptionServices;

namespace RtxEnhancer.Engine;

/// The mixed method: every frame goes through the native VSR and through the generative model, and the two results
/// are blended byte by byte: result = (generative * w + vsr * (256 - w) + 128) >> 8, w = round(intensity * 256 / 100).
/// The intensity is the share of the generative result: 10 gives 10 %, 90 gives 90 %.
internal static class MixedUpscaler
{
    public const int DefaultIntensity = 50;

    /// The intensities the method allows: 10, 20, ..., 90.
    public static bool IsValidIntensity(int intensity) => intensity is >= 10 and <= 90 && intensity % 10 == 0;

    /// Takes ownership of both upscalers (disposes them). They must have the same sizes and format.
    public static IVsr Create(IVsr vsr, IVsr generative, int outputBytes, int intensity)
    {
        try
        {
            if (!IsValidIntensity(intensity))
                throw new ArgumentOutOfRangeException(nameof(intensity), "La intensidad debe ser 10, 20, …, 90.");
            return new MixedVsr(vsr, generative, outputBytes, intensity);
        }
        catch
        {
            // The caller gave both upscalers away: nothing else will dispose them.
            vsr.Dispose();
            generative.Dispose();
            throw;
        }
    }

    // The weight of the generative result in 256ths.
    private static int Weight(int intensity) => (int)Math.Round(intensity * 256 / 100.0, MidpointRounding.AwayFromZero);

    /// result = (generative * w + vsr * (256 - w) + 128) >> 8, w = round(intensity * 256 / 100). The largest sum is
    /// 255 * 256 + 128, which fits in 16 bits: the vector code widens the bytes to 16-bit lanes and narrows the result back.
    /// A scalar loop does the bytes that do not fill a vector.
    internal static void Mix(ReadOnlySpan<byte> generative, ReadOnlySpan<byte> vsr, Span<byte> result, int intensity)
    {
        if (vsr.Length != generative.Length || result.Length != generative.Length)
            throw new ArgumentException("Los búferes de la mezcla deben tener el mismo tamaño.");

        int w = Weight(intensity);
        int i = 0;
        if (Vector.IsHardwareAccelerated && generative.Length >= Vector<byte>.Count)
        {
            var weightGenerative = new Vector<ushort>((ushort)w);
            var weightVsr = new Vector<ushort>((ushort)(256 - w));
            var half = new Vector<ushort>(128);
            int last = generative.Length - Vector<byte>.Count;
            for (; i <= last; i += Vector<byte>.Count)
            {
                var g = new Vector<byte>(generative.Slice(i));
                var v = new Vector<byte>(vsr.Slice(i));
                Vector.Widen(g, out Vector<ushort> gLow, out Vector<ushort> gHigh);
                Vector.Widen(v, out Vector<ushort> vLow, out Vector<ushort> vHigh);
                Vector<ushort> low = (gLow * weightGenerative + vLow * weightVsr + half) >> 8;
                Vector<ushort> high = (gHigh * weightGenerative + vHigh * weightVsr + half) >> 8;
                Vector.Narrow(low, high).CopyTo(result.Slice(i));
            }
        }

        for (; i < generative.Length; i++)
            result[i] = (byte)((generative[i] * w + vsr[i] * (256 - w) + 128) >> 8);
    }

    /// The mixed upscaler. The VSR runs on a helper thread of its own, started with the upscaler and ended by Dispose;
    /// the generative upscaler runs on the calling thread. One frame at a time, as the other upscalers.
    internal sealed class MixedVsr : IVsr
    {
        private readonly IVsr _vsr, _generative;
        private readonly int _intensity;
        // The upscalers write into these, not into the caller's span: the helper cannot be given a span.
        private readonly byte[] _generativeOut, _vsrOut;
        private readonly SemaphoreSlim _frameReady = new(0), _helperDone = new(0);
        private readonly Thread _helper;
        private byte[] _input = [];        // copy of the frame for the helper, filled before it is signalled
        private Exception? _helperError;   // written by the helper before it releases _helperDone
        private volatile bool _stopping;
        private bool _disposed;

        public MixedVsr(IVsr vsr, IVsr generative, int outputBytes, int intensity)
        {
            _vsr = vsr;
            _generative = generative;
            _intensity = intensity;
            _generativeOut = new byte[outputBytes];
            _vsrOut = new byte[outputBytes];
            // A thread of its own: the thread pool is shared by the rest of the process, and a frame must not wait for it.
            _helper = new Thread(HelperLoop) { IsBackground = true, Name = "Mixed upscaler VSR" };
            _helper.Start();
        }

        /// True while the helper thread runs (false after Dispose).
        internal bool HelperAlive => _helper.IsAlive;

        public void Process(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (rgbaOut.Length != _generativeOut.Length)
                throw new ArgumentException("El búfer de salida no tiene el tamaño esperado.", nameof(rgbaOut));

            if (_input.Length != rgbaIn.Length) _input = new byte[rgbaIn.Length];
            rgbaIn.CopyTo(_input);
            _helperError = null;
            _frameReady.Release();

            Exception? generativeError = null;
            try
            {
                _generative.Process(rgbaIn, _generativeOut);
            }
            catch (Exception ex)
            {
                generativeError = ex;
            }

            // Always wait, also after an error here: the helper still reads _input and writes _vsrOut until it is done.
            _helperDone.Wait();

            if (generativeError is not null) ExceptionDispatchInfo.Capture(generativeError).Throw();
            if (_helperError is not null) ExceptionDispatchInfo.Capture(_helperError).Throw();

            Mix(_generativeOut, _vsrOut, rgbaOut, _intensity);
        }

        private void HelperLoop()
        {
            while (true)
            {
                _frameReady.Wait();
                if (_stopping) return;

                try
                {
                    _vsr.Process(_input, _vsrOut);
                }
                catch (Exception ex)
                {
                    _helperError = ex;
                }
                _helperDone.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // Ends the loop; nothing is in flight, because Process waits for the helper before it returns.
            _stopping = true;
            _frameReady.Release();
            _helper.Join();

            _vsr.Dispose();
            _generative.Dispose();
        }
    }
}
