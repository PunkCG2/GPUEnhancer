using System.Diagnostics;
using System.Globalization;

namespace RtxEnhancer.Engine;

public sealed class ImageProcessor(ICore core)
{
    private const byte Opaque = 255;

    // Held while a picture uses the GPU. Process-wide: the limit it protects is of the process, not of one core.
    private static readonly object GpuStep = new();

    /// Safe to call from several threads at once with the same core.
    public ImageResult Process(ImageJob job, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancel.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();

        CoreCapabilities caps = core.Capabilities;
        string inputFull = Path.GetFullPath(job.InputPath);
        string outputFull = Path.GetFullPath(job.OutputPath);

        // 1. Validate before touching any file.
        Validate(job, caps, inputFull, outputFull);

        // 2. Probe and decode. The caller's properties are used when given: the file is not probed again.
        ImageInfo info = job.Info ?? ImageIo.Probe(inputFull, cancel);
        // The generative model has an input limit; it is checked before the picture is decoded.
        if (job.Method is UpscaleMethod.Generative or UpscaleMethod.Mixed)
            GenerativeUpscaler.CheckInputSize(info.Width, info.Height);
        // The profile is kept so colour-managed viewers show the same colours (no conversion is made).
        byte[]? icc = IccProfile.Read(inputFull, info.Format);
        RgbaImage source = ImageIo.Decode(inputFull, info, cancel);
        ImageFormat format = job.OutputFormat ?? info.Format;

        // 3. Output size from the limits of the method (no even rounding for images).
        (float maxScale, int maxDimension) = Upscalers.Limits(job.Method, caps);
        (int outWidth, int outHeight) = SizeCalculator.Compute(info.Width, info.Height, job.Scale,
            maxScale, maxDimension, requireEven: false);

        // 4. Upscaling on the colour channels: the native VSR or the generative model.
        cancel.ThrowIfCancellationRequested();
        byte[] pixels = new byte[(long)outWidth * outHeight * 4];
        // Several pictures may be processed at once: reading and writing run side by side, this step one at a time.
        // NGX allows a single VSR instance per process, and the GPU gains nothing from two at once (measured).
        lock (GpuStep)
        {
            cancel.ThrowIfCancellationRequested();
            using IVsr vsr = Upscalers.Create(core, job.Method, job.ModelDirectory, info.Width, info.Height,
                outWidth, outHeight, job.Quality, PixelFormat.Rgba8, new ColorSpace(ColorMatrix.Bt709, FullRange: false),
                job.MixIntensity);
            vsr.Process(source.Pixels, pixels);
        }

        // 5. Alpha: scaled apart by ffmpeg when the input has real transparency; opaque otherwise.
        //    An RGBA input whose alpha bytes are all 255 is opaque too: no alpha plane is scaled or kept.
        //    The alpha written by the core is undefined and always replaced here.
        bool hasAlpha = info.HasAlpha && !AllOpaque(source.Pixels);
        if (hasAlpha)
        {
            byte[] alphaIn = ExtractAlpha(source.Pixels);
            byte[] alphaOut = ScaleAlpha(alphaIn, info.Width, info.Height, outWidth, outHeight, cancel);
            for (int i = 0; i < alphaOut.Length; i++)
                pixels[i * 4 + 3] = alphaOut[i];
        }
        else
        {
            for (int i = 3; i < pixels.Length; i += 4)
                pixels[i] = Opaque;
        }

        // 6. JPG has no alpha: composite over white first so transparent areas do not turn black.
        if (format == ImageFormat.Jpg && hasAlpha)
            FlattenOverWhite(pixels);

        // 7. Encode. Nothing is written until the encoder finishes successfully.
        cancel.ThrowIfCancellationRequested();
        var result = new RgbaImage(outWidth, outHeight, pixels);
        ImageIo.Encode(outputFull, result, format, job.Compression,
            keepAlpha: hasAlpha && format != ImageFormat.Jpg, cancel, job.FastPng, job.Lossless, icc);

        clock.Stop();
        return new ImageResult(outputFull, outWidth, outHeight, clock.Elapsed);
    }

    private void Validate(ImageJob job, CoreCapabilities caps, string inputFull, string outputFull)
    {
        if (!File.Exists(inputFull))
            throw new EngineException(EngineText.Format("Err_ImageInputNotFound", inputFull));

        if (string.Equals(inputFull, outputFull, StringComparison.OrdinalIgnoreCase))
            throw new EngineException(EngineText.Get("Err_SameAsInput"));

        if (!job.Overwrite && File.Exists(outputFull))
            throw new EngineException(EngineText.Format("Err_OutputExists", outputFull));

        string? outputFolder = Path.GetDirectoryName(outputFull);
        if (outputFolder is null || !Directory.Exists(outputFolder))
            throw new EngineException(EngineText.Format("Err_OutputFolderMissing", outputFolder));

        // Mixed runs both methods: it needs the VSR and the generative model.
        if (job.Method is UpscaleMethod.Vsr or UpscaleMethod.Mixed)
        {
            if (!caps.VsrAvailable)
                throw new EngineException(EngineText.Get("Err_VsrUnavailable"));

            if (job.Quality < caps.VsrQualityMin || job.Quality > caps.VsrQualityMax)
                throw new EngineException(EngineText.Format("Err_QualityRange", caps.VsrQualityMin, caps.VsrQualityMax));
        }

        if (job.Method == UpscaleMethod.Mixed && !MixedUpscaler.IsValidIntensity(job.MixIntensity))
            throw new EngineException(EngineText.Get("Err_MixIntensityRange"));

        if (job.Method is UpscaleMethod.Generative or UpscaleMethod.Mixed
            && !GenerativeUpscaler.IsAvailable(Upscalers.ModelDirectory(job.ModelDirectory), out string reason))
        {
            throw new EngineException(reason);
        }

        if (job.Compression < 1 || job.Compression > 100)
            throw new EngineException(EngineText.Get("Err_CompressionRange"));
    }

    // True when every alpha byte of the RGBA pixels is 255: such a picture has no transparency to keep.
    private static bool AllOpaque(byte[] rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] != Opaque) return false;
        }
        return true;
    }

    private static byte[] ExtractAlpha(byte[] rgba)
    {
        byte[] alpha = new byte[rgba.Length / 4];
        for (int i = 0; i < alpha.Length; i++)
            alpha[i] = rgba[i * 4 + 3];
        return alpha;
    }

    private static byte[] ScaleAlpha(byte[] alphaIn, int inWidth, int inHeight, int outWidth, int outHeight,
        CancellationToken cancel)
    {
        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");
        CultureInfo inv = CultureInfo.InvariantCulture;
        byte[] alphaOut = new byte[(long)outWidth * outHeight];
        FfmpegRunner.Run(ffmpeg, new[]
        {
            "-v", "error",
            "-f", "rawvideo", "-pix_fmt", "gray",
            "-s", string.Create(inv, $"{inWidth}x{inHeight}"),
            "-i", "-",
            "-vf", string.Create(inv, $"scale={outWidth}:{outHeight}:flags=bicubic"),
            "-f", "rawvideo", "-pix_fmt", "gray", "-",
        }, cancel,
            writeStdin: s => s.Write(alphaIn, 0, alphaIn.Length),
            readStdout: s => FfmpegRunner.ReadExactly(s, alphaOut));
        return alphaOut;
    }

    private static void FlattenOverWhite(byte[] rgba)
    {
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            if (a == Opaque) continue;
            for (int c = 0; c < 3; c++)
            {
                // Premultiplied-style blend against white: c * a + 255 * (255 - a), rounded.
                rgba[i + c] = (byte)((rgba[i + c] * a + 255 * (255 - a) + 127) / 255);
            }
        }
    }
}
