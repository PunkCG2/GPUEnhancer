using System.Globalization;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class LanguageDetectorTests
{
    [Theory]
    [InlineData("es-ES")]
    [InlineData("es-MX")]
    [InlineData("es-419")]
    public void Spanish_variants_map_to_spanish(string culture)
    {
        Assert.Equal(AppLanguage.Es, LanguageDetector.FromCulture(new CultureInfo(culture)));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("en-GB")]
    public void English_variants_map_to_english(string culture)
    {
        Assert.Equal(AppLanguage.En, LanguageDetector.FromCulture(new CultureInfo(culture)));
    }

    [Theory]
    [InlineData("pt-BR")]
    [InlineData("pt-PT")]
    public void Portuguese_variants_map_to_brazilian_portuguese(string culture)
    {
        Assert.Equal(AppLanguage.PtBr, LanguageDetector.FromCulture(new CultureInfo(culture)));
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("de-DE")]
    [InlineData("ja-JP")]
    public void Other_languages_fall_back_to_english(string culture)
    {
        Assert.Equal(AppLanguage.En, LanguageDetector.FromCulture(new CultureInfo(culture)));
    }

    [Fact]
    public void Invariant_culture_falls_back_to_english()
    {
        Assert.Equal(AppLanguage.En, LanguageDetector.FromCulture(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("es", AppLanguage.Es)]
    [InlineData("en", AppLanguage.En)]
    [InlineData("pt-BR", AppLanguage.PtBr)]
    [InlineData("ES", AppLanguage.Es)]
    [InlineData("pt-br", AppLanguage.PtBr)]
    public void Parse_accepts_codes_in_any_case(string code, AppLanguage expected)
    {
        Assert.Equal(expected, LanguageDetector.Parse(code));
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("xx")]
    public void Parse_rejects_unknown_codes(string code)
    {
        Assert.Null(LanguageDetector.Parse(code));
    }

    [Fact]
    public void Parse_null_is_null()
    {
        Assert.Null(LanguageDetector.Parse(null));
    }

    [Fact]
    public void Code_roundtrips_through_parse()
    {
        foreach (AppLanguage language in Localizer.All)
        {
            Assert.Equal(language, LanguageDetector.Parse(LanguageDetector.Code(language)));
        }

        Assert.Equal("es", LanguageDetector.Code(AppLanguage.Es));
        Assert.Equal("en", LanguageDetector.Code(AppLanguage.En));
        Assert.Equal("pt-BR", LanguageDetector.Code(AppLanguage.PtBr));
    }
}
