namespace GpuEnhancer.Engine;

/// Error of the engine. Message is shown to the user, in the language of EngineText.
public sealed class EngineException : Exception
{
    public EngineException(string message) : this(message, null)
    {
    }

    /// technicalDetail is raw text (ffmpeg stderr, a core message). It is shown apart from Message in English and
    /// Brazilian Portuguese; in Spanish it is already part of Message, so it is null there.
    public EngineException(string message, string? technicalDetail) : base(message)
    {
        TechnicalDetail = technicalDetail;
    }

    /// Raw technical text kept apart from Message, or null.
    public string? TechnicalDetail { get; }

    /// Message from a catalogue phrase plus raw detail. In Spanish the detail is appended to the phrase after
    /// separator, exactly as the original texts were written. In the other languages it goes to TechnicalDetail.
    internal static EngineException WithDetail(string key, string? detail, string separator, params object?[] args)
    {
        string phrase = EngineText.Format(key, args);
        if (EngineText.Language != EngineLanguage.Es)
            return new EngineException(phrase, detail);
        return new EngineException(detail is null ? phrase : phrase + separator + detail);
    }

    /// A failure a helper process reported with its own text. In Spanish that text is the message, as it always was;
    /// in the other languages the message is the catalogue phrase and the helper's text is the technical detail.
    internal static EngineException FromHelper(string key, string helperText) =>
        EngineText.Language == EngineLanguage.Es
            ? new EngineException(helperText)
            : new EngineException(EngineText.Get(key), helperText);
}
