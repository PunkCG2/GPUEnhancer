using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public class QualityPresetsTests
{
    [Theory]
    [InlineData(QualityPreset.Fast, UpscaleMethod.Vsr)]
    [InlineData(QualityPreset.Balanced, UpscaleMethod.Mixed)]
    [InlineData(QualityPreset.Quality, UpscaleMethod.Generative)]
    public void Every_preset_uses_quality_4_and_its_method(QualityPreset preset, UpscaleMethod method)
    {
        var settings = QualityPresets.Settings(preset);
        Assert.Equal(method, settings.Method);
        Assert.Equal(4, settings.Quality);
        Assert.Equal(50, settings.MixIntensity);
    }

    [Fact]
    public void Every_preset_matches_its_own_settings()
    {
        foreach (var preset in Enum.GetValues<QualityPreset>())
        {
            var s = QualityPresets.Settings(preset);
            Assert.Equal(preset, QualityPresets.Match(s.Method, s.Quality, s.MixIntensity));
        }
    }

    [Fact]
    public void Only_the_settings_the_method_reads_count()
    {
        // VSR ignores the intensity; the generative model ignores both.
        Assert.Equal(QualityPreset.Fast, QualityPresets.Match(UpscaleMethod.Vsr, 4, 10));
        Assert.Equal(QualityPreset.Quality, QualityPresets.Match(UpscaleMethod.Generative, 1, 90));
        Assert.Null(QualityPresets.Match(UpscaleMethod.Vsr, 3, 50));
        Assert.Null(QualityPresets.Match(UpscaleMethod.Mixed, 4, 60));
        Assert.Null(QualityPresets.Match(UpscaleMethod.Mixed, 3, 50));
    }

    [Theory]
    [InlineData("fast", QualityPreset.Fast)]
    [InlineData("Balanced", QualityPreset.Balanced)]
    [InlineData(" QUALITY ", QualityPreset.Quality)]
    public void Parses_the_three_names(string text, QualityPreset expected)
    {
        Assert.True(QualityPresets.TryParse(text, out var preset));
        Assert.Equal(expected, preset);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("max")]
    public void Rejects_other_names(string? text) => Assert.False(QualityPresets.TryParse(text, out _));
}
