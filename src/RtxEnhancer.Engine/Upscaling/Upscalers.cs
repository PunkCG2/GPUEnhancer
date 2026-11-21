namespace RtxEnhancer.Engine;

/// Chooses the upscaler of a job: the native VSR or the generative model. The pipelines call this where they used to
/// call core.CreateVsr, and take their size limits from here.
internal static class Upscalers
{
    /// The upscaler for frames of inWidth x inHeight to outWidth x outHeight.
    public static IVsr Create(ICore core, UpscaleMethod method, string? modelDirectory,
        int inWidth, int inHeight, int outWidth, int outHeight, int quality, PixelFormat format, ColorSpace colorSpace)
    {
        return method switch
        {
            UpscaleMethod.Vsr => core.CreateVsr(inWidth, inHeight, outWidth, outHeight, quality, format, colorSpace),
            UpscaleMethod.Generative => GenerativeUpscaler.Create(ModelDirectory(modelDirectory),
                inWidth, inHeight, outWidth, outHeight, format, colorSpace),
            _ => throw new ArgumentOutOfRangeException(nameof(method)),
        };
    }

    /// The model folder of a job: its own, or the default one next to the application.
    public static string ModelDirectory(string? modelDirectory) =>
        modelDirectory ?? GenerativeUpscaler.DefaultModelDirectory;

    /// Largest scale and largest output side of a method. The generative model is always 4x and has its own limit.
    public static (float MaxScale, int MaxDimension) Limits(UpscaleMethod method, CoreCapabilities caps) =>
        method == UpscaleMethod.Generative
            ? (GenerativeUpscaler.Factor, GenerativeUpscaler.MaxOutputSide)
            : (caps.VsrMaxScale, caps.MaxDimension);
}
