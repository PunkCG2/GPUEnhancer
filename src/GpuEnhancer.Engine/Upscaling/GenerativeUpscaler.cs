using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GpuEnhancer.Engine;

/// Generative super-resolution (realesr-general-x4v3) through ONNX Runtime with DirectML. The network always
/// enlarges 4x. The model files (made by tools\make_onnx_fast.py) come in pairs: one gives the 4x picture, the other
/// averages it to 2x on the GPU. All compute in half precision and give bytes, which is about twice as fast as the
/// float model: most of a frame's time was the copy of the 4x float picture from the GPU. One pair gives RGB; the
/// other converts to NV12 on the GPU too, and is used for NV12 frames whose requested size is exactly 2x or 4x. A
/// fifth file serves NV12 frames of any other size: it reduces the 4x picture on the GPU before converting. A
/// picture (RGBA) of a size that is neither 2x nor 4x is reduced on the CPU from the smallest RGB result that covers
/// it, with an area average. The result is an IVsr, so the pipelines use it the same way as the native VSR.
public static class GenerativeUpscaler
{
    public const int Factor = 4;
    public const int MaxInputSide = 2048;
    public const string ModelFolderName = "models";
    /// The model whose result is 4 times the input.
    public const string ModelFileName = "real_esrgan_general_x4v3_fp16.onnx";
    /// The same model followed by a 2x2 average: its result is 2 times the input.
    public const string Model2xFileName = "real_esrgan_general_x4v3_fp16_2x.onnx";
    /// The 4x and 2x models with the conversion to NV12 inside.
    public const string ModelNv12FileName = "real_esrgan_general_x4v3_fp16_nv12.onnx";
    public const string Model2xNv12FileName = "real_esrgan_general_x4v3_fp16_2x_nv12.onnx";
    /// The 4x model that also reduces its picture to a requested size on the GPU, with NV12 out.
    public const string ModelNv12AnyFileName = "real_esrgan_general_x4v3_fp16_nv12_any.onnx";

    /// Largest output side for this method: the 4x result of the largest allowed input.
    public const int MaxOutputSide = 8192;

    // One session per model file for the whole process. Opening it costs about 0.4 s and it is shared by all jobs.
    // Sessions are never disposed: they live until the process ends.
    private static readonly object CacheLock = new();
    // DirectML crashes when two threads run the same session at once (the engine tests showed an access violation).
    // Every run of every model is serialised: the GPU is the limit, so nothing is lost. Each upscaler's own buffers
    // need no lock.
    private static readonly object RunLock = new();
    private static readonly Dictionary<string, LoadedModel> Models = new(StringComparer.OrdinalIgnoreCase);

    /// <AppContext.BaseDirectory>\models: where the application keeps the model.
    public static string DefaultModelDirectory => Path.Combine(AppContext.BaseDirectory, ModelFolderName);

    /// True when the model and the libraries are in place and the model has not failed to open. reason is empty when
    /// available, otherwise the message to show.
    public static bool IsAvailable(string modelDirectory, out string reason) =>
        GenerativeComponents.Check(modelDirectory, AppContext.BaseDirectory, out reason);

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

        int factor = ModelFactor(inWidth, inHeight, outWidth, outHeight);
        bool exact = outWidth == factor * inWidth && outHeight == factor * inHeight;
        // NV12 frames get NV12 from the GPU: at exactly 2x or 4x from the model of that factor, at any other size from
        // the one that reduces its 4x picture there too. Pictures (RGBA) use the RGB models, reduced on the CPU.
        bool direct = format == PixelFormat.Nv12;
        bool anySize = direct && !exact;
        string file = anySize ? ModelNv12AnyFileName
            : direct ? (factor == 2 ? Model2xNv12FileName : ModelNv12FileName)
            : (factor == 2 ? Model2xFileName : ModelFileName);
        LoadedModel model = LoadModel(modelDirectory, file);
        return new Upscaler(model, anySize ? Factor : factor, direct, anySize, inWidth, inHeight, outWidth, outHeight,
            format, colorSpace);
    }

    /// Factor of the model used for these sizes: 2 when the 2x result covers the requested size, otherwise 4.
    internal static int ModelFactor(int inWidth, int inHeight, int outWidth, int outHeight) =>
        outWidth <= 2 * inWidth && outHeight <= 2 * inHeight ? 2 : Factor;

    private static readonly Lazy<int> DmlDevice = new(QueryDmlDeviceId);

    /// DirectML device_id of the NVIDIA GPU. DirectML numbers the adapters in DXGI EnumAdapters1 order, the order the
    /// native core uses to pick its adapter. Adapter 0 can be an integrated GPU on a laptop, so it is not used when the
    /// NVIDIA index is known. 0 when the native core cannot tell (no NVIDIA adapter or no native library).
    internal static int DmlDeviceId() => DmlDevice.Value;

    private static int QueryDmlDeviceId()
    {
        try
        {
            int index = NativeMethods.gpuenh_nvidia_adapter_index();
            return index >= 0 ? index : 0;
        }
        catch (DllNotFoundException)
        {
            return 0;
        }
        catch (EntryPointNotFoundException)
        {
            return 0;
        }
    }

    private static LoadedModel LoadModel(string modelDirectory, string fileName)
    {
        string path = Path.GetFullPath(Path.Combine(modelDirectory, fileName));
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
                options.AppendExecutionProvider_DML(DmlDeviceId());

                var session = new InferenceSession(path, options);
                var loaded = new LoadedModel(session);
                Models[path] = loaded;
                return loaded;
            }
            catch (OnnxRuntimeException ex)
            {
                // A bad file is remembered, so that IsAvailable reports the model as unusable from now on. Other failures
                // (out of memory, a device error) may go away, so the next attempt opens the model again.
                if (GenerativeComponents.IsPermanentOpenFailure(ex.Message))
                    GenerativeComponents.ReportOpenFailure(modelDirectory, ex.Message);
                throw EngineException.WithDetail("Err_GenerativeFailed", ex.Message, " ");
            }
        }
    }

    private sealed record LoadedModel(InferenceSession Session);

    // Names fixed by tools\make_onnx_fast.py.
    private const string ImageInput = "image", WeightInput = "yuv_weight", BiasInput = "yuv_bias", SizeInput = "out_size";
    private const string LumaOutput = "luma", ChromaOutput = "chroma";

    /// One upscaler for fixed sizes. It owns its buffers and is used by one thread at a time; the session is shared.
    private sealed class Upscaler : IVsr
    {
        private readonly LoadedModel _model;
        private readonly int _inWidth, _inHeight, _outWidth, _outHeight;
        private readonly int _modelWidth, _modelHeight;   // size of the model's result
        private readonly PixelFormat _format;
        private readonly ColorSpace _colorSpace;
        private readonly bool _exact;                  // the model output already has the requested size
        private readonly bool _direct;                 // the model gives NV12 itself
        private readonly float[] _input;               // planar RGB of the frame, 0..1
        private readonly NamedOnnxValue[] _feed;       // the picture (views _input); when direct, the colour matrix and size
        private readonly AreaResampler.Weights? _horizontal, _vertical;
        private readonly float[]? _temp;
        private readonly byte[]? _resampled;
        private bool _disposed;

        public Upscaler(LoadedModel model, int factor, bool direct, bool anySize, int inWidth, int inHeight,
            int outWidth, int outHeight, PixelFormat format, ColorSpace colorSpace)
        {
            _model = model;
            _direct = direct;
            _inWidth = inWidth;
            _inHeight = inHeight;
            _outWidth = outWidth;
            _outHeight = outHeight;
            _modelWidth = factor * inWidth;
            _modelHeight = factor * inHeight;
            _format = format;
            _colorSpace = colorSpace;
            _exact = outWidth == _modelWidth && outHeight == _modelHeight;

            _input = new float[3 * inWidth * inHeight];
            NamedOnnxValue image = NamedOnnxValue.CreateFromTensor(ImageInput,
                new DenseTensor<float>(_input, [1, 3, inHeight, inWidth]));
            if (direct)
            {
                (float[] weight, float[] bias) = FrameConvert.YuvCoefficients(colorSpace);
                _feed =
                [
                    image,
                    NamedOnnxValue.CreateFromTensor(WeightInput, new DenseTensor<float>(weight, [3, 3, 1, 1])),
                    NamedOnnxValue.CreateFromTensor(BiasInput, new DenseTensor<float>(bias, [3])),
                ];
                if (anySize)
                {
                    // The size the model reduces its 4x picture to: batch, channels, height, width.
                    long[] size = [1, 3, outHeight, outWidth];
                    _feed = [.. _feed, NamedOnnxValue.CreateFromTensor(SizeInput, new DenseTensor<long>(size, [4]))];
                }
            }
            else
            {
                _feed = [image];
            }

            if (!direct && !_exact)
            {
                // Weights are computed once here; the model's planes are reduced with them for every frame.
                _horizontal = AreaResampler.Create(_modelWidth, outWidth);
                _vertical = AreaResampler.Create(_modelHeight, outHeight);
                _temp = new float[_modelHeight * outWidth];
                _resampled = new byte[3 * outWidth * outHeight];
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
                lock (RunLock)
                {
                    using var results = _model.Session.Run(_feed);
                    if (_direct)
                    {
                        // Luma and interleaved chroma arrive as NV12 stores them: two copies fill the frame.
                        ReadOnlySpan<byte> luma = Plane(results, LumaOutput, _outWidth * _outHeight);
                        ReadOnlySpan<byte> chroma = Plane(results, ChromaOutput, _outWidth * _outHeight / 2);
                        luma.CopyTo(output);
                        chroma.CopyTo(output[luma.Length..]);
                        return;
                    }

                    // The runtime already gives a dense tensor: converting it again would copy the whole frame.
                    Tensor<byte> tensor = results[0].AsTensor<byte>();
                    DenseTensor<byte> dense = tensor as DenseTensor<byte> ?? tensor.ToDenseTensor();
                    if (dense.Dimensions.Length != 4 || dense.Dimensions[1] != 3 || dense.Dimensions[2] != _modelHeight
                        || dense.Dimensions[3] != _modelWidth)
                        throw EngineException.WithDetail("Err_GenerativeFailed",
                            $"Dimensiones de salida inesperadas: {string.Join("x", dense.Dimensions.ToArray())}", " ");

                    ReadOnlySpan<byte> planar = dense.Buffer.Span;
                    if (!_exact)
                    {
                        // The resampler works on one plane: R, G and B are reduced one after another.
                        int srcPlane = _modelWidth * _modelHeight, dstPlane = _outWidth * _outHeight;
                        for (int p = 0; p < 3; p++)
                        {
                            AreaResampler.Resample(planar.Slice(p * srcPlane, srcPlane), _modelWidth, _modelHeight,
                                _horizontal!, _vertical!, _temp!, _resampled!.AsSpan(p * dstPlane, dstPlane));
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

        // The bytes of one output of the NV12 model, checked against the size the frame needs.
        private static ReadOnlySpan<byte> Plane(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results,
            string name, int expected)
        {
            Tensor<byte> tensor = results.First(r => r.Name == name).AsTensor<byte>();
            DenseTensor<byte> dense = tensor as DenseTensor<byte> ?? tensor.ToDenseTensor();
            if (dense.Buffer.Length != expected)
                throw EngineException.WithDetail("Err_GenerativeFailed",
                    $"Dimensiones de salida inesperadas ({name}): {string.Join("x", dense.Dimensions.ToArray())}", " ");
            return dense.Buffer.Span;
        }

        public void Dispose()
        {
            // The session is shared and stays open; only this instance's buffers are released.
            _disposed = true;
        }
    }
}
