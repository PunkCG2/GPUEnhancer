using System.Globalization;

namespace GpuEnhancer.Engine;

/// Languages of the messages the engine shows to the user. Spanish is the default.
public enum EngineLanguage { Es = 0, En = 1, PtBr = 2 }

/// Catalogue of the engine messages in Spanish, English and Brazilian Portuguese. The three tables have the same
/// keys (EngineText.Es.cs, EngineText.En.cs, EngineText.PtBr.cs). Keys are PascalCase with a prefix; the Spanish
/// values are the texts the engine always showed, character for character.
public static partial class EngineText
{
    private static int _language = (int)EngineLanguage.Es;

    /// Language of every message built from now on. Process-wide; default Spanish.
    public static EngineLanguage Language
    {
        get => (EngineLanguage)Volatile.Read(ref _language);
        set => Volatile.Write(ref _language, (int)value);
    }

    /// All keys of the catalogue.
    public static IReadOnlyCollection<string> Keys => Spanish.Keys;

    /// The text of a key in the current language.
    public static string Get(string key) => GetFor(Language, key);

    /// The text of a key in a given language. Throws KeyNotFoundException for an unknown key.
    public static string GetFor(EngineLanguage language, string key)
    {
        if (!TableOf(language).TryGetValue(key, out string? text))
            throw new KeyNotFoundException($"Clave de texto desconocida: {key}");
        return text;
    }

    /// The text of a key in the current language, with {0}, {1}... replaced. Numbers passed as arguments are
    /// formatted with the culture of the language.
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureOf(Language), Get(key), args);

    /// A decimal number inside a message. Spanish keeps the point, as the engine always wrote it; Brazilian
    /// Portuguese uses the comma; English uses the point.
    internal static string DecimalFor(EngineLanguage language, double value, string format) =>
        value.ToString(format, language == EngineLanguage.PtBr ? CultureOf(language) : CultureInfo.InvariantCulture);

    internal static IReadOnlyCollection<string> KeysFor(EngineLanguage language) => TableOf(language).Keys;

    private static Dictionary<string, string> TableOf(EngineLanguage language) => language switch
    {
        EngineLanguage.Es => Spanish,
        EngineLanguage.En => English,
        EngineLanguage.PtBr => PortugueseBr,
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };

    // Cached, read-only cultures: no user overrides of the Windows number format, and no allocation per message.
    private static readonly CultureInfo SpanishCulture = CultureInfo.GetCultureInfo("es-ES");
    private static readonly CultureInfo EnglishCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo PortugueseBrCulture = CultureInfo.GetCultureInfo("pt-BR");

    internal static CultureInfo CultureOf(EngineLanguage language) => language switch
    {
        EngineLanguage.Es => SpanishCulture,
        EngineLanguage.En => EnglishCulture,
        EngineLanguage.PtBr => PortugueseBrCulture,
        _ => throw new ArgumentOutOfRangeException(nameof(language)),
    };
}
