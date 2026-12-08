using System.Globalization;

namespace GpuEnhancer.App.Logic;

/// <summary>Maps Windows UI cultures and stored language codes to the app languages.</summary>
public static class LanguageDetector
{
    /// <summary>Any Spanish is Spanish, any Portuguese is Brazilian Portuguese, any other culture is English.</summary>
    public static AppLanguage FromCulture(CultureInfo uiCulture)
    {
        ArgumentNullException.ThrowIfNull(uiCulture);

        return uiCulture.TwoLetterISOLanguageName switch
        {
            "es" => AppLanguage.Es,
            "pt" => AppLanguage.PtBr,
            _ => AppLanguage.En,
        };
    }

    /// <summary>"es", "en" or "pt-BR" (case-insensitive); anything else gives null.</summary>
    public static AppLanguage? Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string trimmed = code.Trim();
        if (trimmed.Equals("es", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.Es;
        }

        if (trimmed.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.En;
        }

        if (trimmed.Equals("pt-BR", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.PtBr;
        }

        return null;
    }

    /// <summary>The code stored in the settings file.</summary>
    public static string Code(AppLanguage language) => language switch
    {
        AppLanguage.Es => "es",
        AppLanguage.En => "en",
        AppLanguage.PtBr => "pt-BR",
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };
}
