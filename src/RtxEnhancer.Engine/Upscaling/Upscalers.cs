namespace RtxEnhancer.Engine;

/// Chooses the upscaler of a job: the native VSR or the generative model. The pipelines call this where they used to
/// call core.CreateVsr, and take their size limits from here.
internal static class Upscalers
{
    /// The upscaler for frames of inWidth x inHeight to outWidth x outHeight. Mixed blends both methods with
    /// mixIntensity (MixedUpscaler); the other methods ignore it.
    public static IVsr Create(ICore core, UpscaleMethod method, string? modelDirectory,
        int inWidth, int inHeight, int outWidth, int outHeight, int quality, PixelFormat format, ColorSpace colorSpace,
        int mixIntensity = MixedUpscaler.DefaultIntensity)
    {
        return method switch
        {
            UpscaleMethod.Vsr => core.CreateVsr(inWidth, inHeight, outWidth, outHeight, quality, format, colorSpace),
            UpscaleMethod.Generative => GenerativeUpscaler.Create(ModelDirectory(modelDirectory),
                inWidth, inHeight, outWidth, outHeight, format, colorSpace),
            UpscaleMethod.Mixed => CreateMixed(core, modelDirectory, inWidth, inHeight, outWidth, outHeight, quality,
                format, colorSpace, mixIntensity),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
    }

    private static IVsr CreateMixed(ICore core, string? modelDirectory, int inWidth, int inHeight, int outWidth,
        int outHeight, int quality, PixelFormat format, ColorSpace colorSpace, int mixIntensity)
    {
        IVsr vsr = core.CreateVsr(inWidth, inHeight, outWidth, outHeight, quality, format, colorSpace);
        IVsr generative;
        try
        {
            generative = GenerativeUpscaler.Create(ModelDirectory(modelDirectory),
                inWidth, inHeight, outWidth, outHeight, format, colorSpace);
        }
        catch
        {
            vsr.Dispose();
            throw;
        }
        int outputBytes = FrameLayout.ByteCount(format, outWidth, outHeight);
        return MixedUpscaler.Create(vsr, generative, outputBytes, mixIntensity);
    }

    /// The model folder of a job: its own, or the default one next to the application.
    public static string ModelDirectory(string? modelDirectory) =>
        modelDirectory ?? GenerativeUpscaler.DefaultModelDirectory;

    /// Largest scale and largest output side of a method. The generative model is always 4x and has its own limit.
    /// Mixed needs both methods, so it takes the smaller of each.
    public static (float MaxScale, int MaxDimension) Limits(UpscaleMethod method, CoreCapabilities caps) =>
        method switch
        {
            UpscaleMethod.Generative => (GenerativeUpscaler.Factor, GenerativeUpscaler.MaxOutputSide),
            UpscaleMethod.Mixed => (Math.Min(caps.VsrMaxScale, GenerativeUpscaler.Factor),
                Math.Min(caps.MaxDimension, GenerativeUpscaler.MaxOutputSide)),
            _ => (caps.VsrMaxScale, caps.MaxDimension),
        };
}
