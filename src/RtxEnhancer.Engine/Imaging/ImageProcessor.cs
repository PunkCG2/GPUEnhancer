using System.Diagnostics;
using System.Globalization;

namespace RtxEnhancer.Engine;

public sealed class ImageProcessor(ICore core)
{
    private const byte Opaque = 255;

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

        // 2. Probe and decode.
        ImageInfo info = ImageIo.Probe(inputFull, cancel);
        RgbaImage source = ImageIo.Decode(inputFull, info, cancel);
        ImageFormat format = job.OutputFormat ?? info.Format;

        // 3. Output size from the core's limits (no even rounding for images).
        (int outWidth, int outHeight) = SizeCalculator.Compute(info.Width, info.Height, job.Scale,
            caps.VsrMaxScale, caps.MaxDimension, requireEven: false);

        // 4. VSR on the colour channels.
        cancel.ThrowIfCancellationRequested();
        byte[] pixels = new byte[(long)outWidth * outHeight * 4];
        using (IVsr vsr = core.CreateVsr(info.Width, info.Height, outWidth, outHeight, job.Quality))
        {
            vsr.Process(source.Pixels, pixels);
        }

        // 5. Alpha: scaled apart by ffmpeg when the input has alpha; opaque otherwise.
        //    The alpha written by the core is undefined and always replaced here.
        if (info.HasAlpha)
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
        if (format == ImageFormat.Jpg && info.HasAlpha)
            FlattenOverWhite(pixels);

        // 7. Encode. Nothing is written until the encoder finishes successfully.
        cancel.ThrowIfCancellationRequested();
        var result = new RgbaImage(outWidth, outHeight, pixels);
        ImageIo.Encode(outputFull, result, format, job.Compression,
            keepAlpha: info.HasAlpha && format != ImageFormat.Jpg, cancel);

        clock.Stop();
        return new ImageResult(outputFull, outWidth, outHeight, clock.Elapsed);
    }

    private void Validate(ImageJob job, CoreCapabilities caps, string inputFull, string outputFull)
    {
        if (!File.Exists(inputFull))
            throw new EngineException($"No existe la imagen de entrada: {inputFull}");

        if (string.Equals(inputFull, outputFull, StringComparison.OrdinalIgnoreCase))
            throw new EngineException("La salida no puede ser el mismo archivo que la entrada.");

        if (!job.Overwrite && File.Exists(outputFull))
            throw new EngineException(
                $"Ya existe el archivo de salida: {outputFull}. Use la opción de sobrescribir para reemplazarlo.");

        string? outputFolder = Path.GetDirectoryName(outputFull);
        if (outputFolder is null || !Directory.Exists(outputFolder))
            throw new EngineException($"La carpeta de salida no existe: {outputFolder}");

        if (!caps.VsrAvailable)
            throw new EngineException("El superescalado VSR no está disponible en esta GPU o con este controlador.");

        if (job.Quality < caps.VsrQualityMin || job.Quality > caps.VsrQualityMax)
            throw new EngineException(
                $"La calidad debe estar entre {caps.VsrQualityMin} y {caps.VsrQualityMax}.");

        if (job.Compression < 1 || job.Compression > 100)
            throw new EngineException("La compresión debe estar entre 1 y 100.");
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
