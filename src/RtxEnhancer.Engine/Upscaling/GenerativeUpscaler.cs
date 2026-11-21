using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace RtxEnhancer.Engine;

/// Generative super-resolution (realesr-general-x4v3) through ONNX Runtime with DirectML. The model always enlarges
/// 4x; another requested size is reduced with an area average. The result is an IVsr, so the pipelines use it the
/// same way as the native VSR.
public static class GenerativeUpscaler
{
    public const int Factor = 4;
    public const int MaxInputSide = 2048;
    public const string ModelFolderName = "models";
    public const string ModelFileName = "real_esrgan_general_x4v3.onnx";
    public const string ModelDataFileName = "real_esrgan_general_x4v3.data";

    /// Largest output side for this method: the 4x result of the largest allowed input.
    internal const int MaxOutputSide = 8192;

    // One session per model file for the whole process. Opening it costs about 0.4 s and it is shared by all jobs.
    // Sessions are never disposed: they live until the process ends.
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, LoadedModel> Models = new(StringComparer.OrdinalIgnoreCase);

    /// <AppContext.BaseDirectory>\models: where the application keeps the model.
    public static string DefaultModelDirectory => Path.Combine(AppContext.BaseDirectory, ModelFolderName);

    /// True when both model files are in the folder. reason is empty when available, otherwise the message to show.
    public static bool IsAvailable(string modelDirectory, out string reason)
    {
        if (File.Exists(Path.Combine(modelDirectory, ModelFileName)) &&
            File.Exists(Path.Combine(modelDirectory, ModelDataFileName)))
        {
            reason = "";
            return true;
        }

        reason = EngineText.Format("Err_GenerativeModelMissing", modelDirectory);
        return false;
    }

    /// Throws EngineException when a frame of this size is too large for the model.
    internal static void CheckInputSize(int inWidth, int inHeight)
    {
        if (inWidth > MaxInputSide || inHeight > MaxInputSide)
            throw new EngineException(EngineText.Format("Err_GenerativeInputTooLarge", inWidth, inHeight, MaxInputSide));
    }

    /// An upscaler for frames of inWidth x inHeight producing outWidth x outHeight. Frames use the given format on both
    /// sides; colorSpace applies to NV12. Throws EngineException when the model is missing or the input is too large.
    public static IVsr Create(string modelDirectory, int inWidth, int inHeight, int outWidth, int outHeight,
        PixelFormat format, ColorSpace colorSpace)
    {
        if (inWidth < 1 || inHeight < 1 || outWidth < 1 || outHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(outWidth), "Las dimensiones deben ser positivas.");
        if (format == PixelFormat.Nv12 && (inWidth % 2 != 0 || inHeight % 2 != 0 || outWidth % 2 != 0 || outHeight % 2 != 0))
            throw new ArgumentException("NV12 necesita lados pares.");

        CheckInputSize(inWidth, inHeight);
        if (!IsAvailable(modelDirectory, out string reason))
            throw new EngineException(reason);

        LoadedModel model = LoadModel(modelDirectory);
        return new Upscaler(model, inWidth, inHeight, outWidth, outHeight, format, colorSpace);
    }

    private static LoadedModel LoadModel(string modelDirectory)
    {
        string path = Path.GetFullPath(Path.Combine(modelDirectory, ModelFileName));
        lock (CacheLock)
        {
            if (Models.TryGetValue(path, out LoadedModel? cached))
                return cached;

            try
            {
                // DirectML needs these session options.
                using var options = new SessionOptions
                {
                    EnableMemoryPattern = false,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                };
                options.AppendExecutionProvider_DML(0);

                var session = new InferenceSession(path, options);
                var loaded = new LoadedModel(session, session.InputMetadata.Keys.Single(), new object());
                Models[path] = loaded;
                return loaded;
            }
            catch (OnnxRuntimeException ex)
            {
                throw EngineException.WithDetail("Err_GenerativeFailed", ex.Message, " ");
            }
        }
    }

    // RunLock: DirectML crashes when two threads run the same session at once (the engine tests showed an access
    // violation), so the runs of one model are serialised. Each upscaler's own buffers need no lock.
    private sealed record LoadedModel(InferenceSession Session, string InputName, object RunLock);

    /// One upscaler for fixed sizes. It owns its buffers and is used by one thread at a time; the session is shared.
    private sealed class Upscaler : IVsr
    {
        private readonly LoadedModel _model;
        private readonly int _inWidth, _inHeight, _outWidth, _outHeight;
        private readonly PixelFormat _format;
        private readonly ColorSpace _colorSpace;
        private readonly bool _exact;                  // the model output already has the requested size
        private readonly float[] _input;               // planar RGB of the frame, 0..1
        private readonly DenseTensor<float> _tensor;   // views _input
        private readonly AreaResampler.Weights? _horizontal, _vertical;
        private readonly float[]? _temp, _resampled;
        private bool _disposed;

        public Upscaler(LoadedModel model, int inWidth, int inHeight, int outWidth, int outHeight,
            PixelFormat format, ColorSpace colorSpace)
        {
            _model = model;
            _inWidth = inWidth;
            _inHeight = inHeight;
            _outWidth = outWidth;
            _outHeight = outHeight;
            _format = format;
            _colorSpace = colorSpace;
            _exact = outWidth == Factor * inWidth && outHeight == Factor * inHeight;

            _input = new float[3 * inWidth * inHeight];
            _tensor = new DenseTensor<float>(_input, [1, 3, inHeight, inWidth]);

            if (!_exact)
            {
                // Weights are computed once here; the model's 4x planes are reduced with them for every frame.
                _horizontal = AreaResampler.Create(Factor * inWidth, outWidth);
                _vertical = AreaResampler.Create(Factor * inHeight, outHeight);
                _temp = new float[Factor * inHeight * outWidth];
                _resampled = new float[3 * outWidth * outHeight];
            }
        }

        public void Process(ReadOnlySpan<byte> input, Span<byte> output)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (input.Length != FrameLayout.ByteCount(_format, _inWidth, _inHeight))
                throw new ArgumentException("El fotograma de entrada no tiene el tamaño esperado.", nameof(input));
            if (output.Length != FrameLayout.ByteCount(_format, _outWidth, _outHeight))
                throw new ArgumentException("El búfer de salida no tiene el tamaño esperado.", nameof(output));

            if (_format == PixelFormat.Nv12)
                FrameConvert.Nv12ToRgbPlanar(input, _inWidth, _inHeight, _colorSpace, _input);
            else
                FrameConvert.RgbaToRgbPlanar(input, _inWidth, _inHeight, _input);

            try
            {
                // The result stays alive until the end of this block: its buffer is read below.
                lock (_model.RunLock)
                {
                    using var results = _model.Session.Run([NamedOnnxValue.CreateFromTensor(_model.InputName, _tensor)]);
                    // The runtime already gives a dense tensor: converting it again would copy the whole 4x frame.
                    Tensor<float> tensor = results[0].AsTensor<float>();
                    DenseTensor<float> dense = tensor as DenseTensor<float> ?? tensor.ToDenseTensor();
                    if (dense.Dimensions.Length != 4 || dense.Dimensions[2] != Factor * _inHeight || dense.Dimensions[3] != Factor * _inWidth)
                        throw EngineException.WithDetail("Err_GenerativeFailed",
                            $"Dimensiones de salida inesperadas: {string.Join("x", dense.Dimensions.ToArray())}", " ");

                    ReadOnlySpan<float> planar = dense.Buffer.Span;
                    if (!_exact)
                    {
                        // The resampler works on one plane: R, G and B are reduced one after another.
                        int srcPlane = Factor * _inWidth * Factor * _inHeight, dstPlane = _outWidth * _outHeight;
                        for (int p = 0; p < 3; p++)
                        {
                            AreaResampler.Resample(planar.Slice(p * srcPlane, srcPlane), Factor * _inWidth,
                                Factor * _inHeight, _horizontal!, _vertical!, _temp!,
                                _resampled!.AsSpan(p * dstPlane, dstPlane));
                        }
                        planar = _resampled!;
                    }

                    if (_format == PixelFormat.Nv12)
                        FrameConvert.RgbPlanarToNv12(planar, _outWidth, _outHeight, _colorSpace, output);
                    else
                        FrameConvert.RgbPlanarToRgba(planar, _outWidth, _outHeight, output);
                }
            }
            catch (OnnxRuntimeException ex)
            {
                throw EngineException.WithDetail("Err_GenerativeFailed", ex.Message, " ");
            }
        }

        public void Dispose()
        {
            // The session is shared and stays open; only this instance's buffers are released.
            _disposed = true;
        }
    }
}
