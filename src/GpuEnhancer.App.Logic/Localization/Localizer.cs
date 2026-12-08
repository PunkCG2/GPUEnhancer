using System.Globalization;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("GpuEnhancer.App.Logic.Tests")]

namespace GpuEnhancer.App.Logic;

/// <summary>Texts of the window by key, in the selected language. Numbers use the language's culture.</summary>
public sealed class Localizer
{
    private AppLanguage _language;

    public Localizer(AppLanguage initial)
    {
        _language = Validate(initial);
    }

    /// <summary>Raised when the language really changes.</summary>
    public event EventHandler? Changed;

    public AppLanguage Language
    {
        get => _language;
        set
        {
            Validate(value);
            if (value == _language)
            {
                return;
            }

            _language = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public CultureInfo Culture => CultureOf(_language);

    /// <summary>Text of the key in the current language, with its {n} placeholders still unfilled.</summary>
    public string this[string key] => GetFor(_language, key);

    /// <summary>Text of the key in the current language with the arguments inserted; numbers use <see cref="Culture"/>.</summary>
    public string Format(string key, params object?[] args) => string.Format(Culture, this[key], args);

    public static IReadOnlyList<AppLanguage> All { get; } = [AppLanguage.Es, AppLanguage.En, AppLanguage.PtBr];

    public static IReadOnlyCollection<string> Keys { get; } = Strings.EsValues.Keys.ToArray();

    public static string NativeName(AppLanguage language) => Validate(language) switch
    {
        AppLanguage.Es => "Español",
        AppLanguage.En => "English",
        _ => "Português (Brasil)",
    };

    /// <summary>Text of the key in a given language, whatever the current one is.</summary>
    public static string GetFor(AppLanguage language, string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (TableFor(language).TryGetValue(key, out string? text))
        {
            return text;
        }

        throw new KeyNotFoundException($"Unknown text key: {key}");
    }

    internal static IReadOnlyDictionary<string, string> TableFor(AppLanguage language) => Validate(language) switch
    {
        AppLanguage.Es => Strings.EsValues,
        AppLanguage.En => Strings.EnValues,
        _ => Strings.PtBrValues,
    };

    private static CultureInfo CultureOf(AppLanguage language) => Validate(language) switch
    {
        AppLanguage.Es => CultureInfo.GetCultureInfo("es-ES"),
        AppLanguage.En => CultureInfo.GetCultureInfo("en-US"),
        _ => CultureInfo.GetCultureInfo("pt-BR"),
    };

    private static AppLanguage Validate(AppLanguage language)
    {
        if (!Enum.IsDefined(language))
        {
            throw new ArgumentOutOfRangeException(nameof(language));
        }

        return language;
    }
}
