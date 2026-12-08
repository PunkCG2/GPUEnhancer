namespace GpuEnhancer.Engine;

public sealed record ImageJob(string InputPath, string OutputPath, ScaleRequest Scale, int Quality,
    ImageFormat? OutputFormat = null,   // null = same as input
    int Compression = 92,               // 1..100, JPG and WebP only
    bool Overwrite = false,
    bool FastPng = false,               // PNG written with light compression: larger file, written and read faster (previews)
    UpscaleMethod Method = UpscaleMethod.Vsr,
    string? ModelDirectory = null,      // Generative only: folder of the model; null = the default folder
    bool Lossless = false,              // WebP only: lossless encoding, Compression is not used
    int MixIntensity = 50,              // Mixed only: 10, 20, ..., 90, the share of the generative result
    ImageInfo? Info = null);            // the properties of InputPath, as ImageIo.Probe gives them; null = probe here

public sealed record ImageResult(string OutputPath, int Width, int Height, TimeSpan Elapsed);
