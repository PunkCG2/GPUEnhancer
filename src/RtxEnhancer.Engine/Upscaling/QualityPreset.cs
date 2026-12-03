namespace RtxEnhancer.Engine;

/// A named set of the image-quality settings of an upscale: method, VSR quality level and mixed intensity. Nothing
/// else (scale, FPS, HDR, codec, export quality) belongs to a preset. Measured on 2026-12-03
/// (docs/presets-velocidad-conclusiones.md): Fast runs 3.4x real time at 1080p to 2x; Balanced and Quality both 0.2x.
public enum QualityPreset { Fast = 0, Balanced = 1, Quality = 2 }

/// The settings a preset stands for.
public readonly record struct QualityPresetSettings(UpscaleMethod Method, int Quality, int MixIntensity);

public static class QualityPresets
{
    /// VSR quality level of every preset: the levels differ by less than 2 % in speed from 720p up.
    public const int Quality = 4;

    /// Generative share of the Balanced preset.
    public const int BalancedIntensity = 50;

    public static QualityPresetSettings Settings(QualityPreset preset) => preset switch
    {
        QualityPreset.Fast => new(UpscaleMethod.Vsr, Quality, BalancedIntensity),
        QualityPreset.Balanced => new(UpscaleMethod.Mixed, Quality, BalancedIntensity),
        QualityPreset.Quality => new(UpscaleMethod.Generative, Quality, BalancedIntensity),
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    /// The preset that the settings match, or null when they match none. Only the settings the method reads count:
    /// VSR reads the quality, Mixed the quality and the intensity, Generative neither.
    public static QualityPreset? Match(UpscaleMethod method, int quality, int mixIntensity) => method switch
    {
        UpscaleMethod.Vsr when quality == Quality => QualityPreset.Fast,
        UpscaleMethod.Mixed when quality == Quality && mixIntensity == BalancedIntensity => QualityPreset.Balanced,
        UpscaleMethod.Generative => QualityPreset.Quality,
        _ => null,
    };

    /// Parses fast, balanced or quality, case ignored.
    public static bool TryParse(string? text, out QualityPreset preset)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "fast":
                preset = QualityPreset.Fast;
                return true;
            case "balanced":
                preset = QualityPreset.Balanced;
                return true;
            case "quality":
                preset = QualityPreset.Quality;
                return true;
            default:
                preset = default;
                return false;
        }
    }
}
