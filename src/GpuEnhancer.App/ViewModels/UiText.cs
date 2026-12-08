using GpuEnhancer.App.Logic;

namespace GpuEnhancer.App.ViewModels;

// Spanish reference values of some texts, read from the catalogue (never written here). The view models use the
// Localizer of the queue; these names exist for the tests, which assert the Spanish texts.
public static class UiText
{
    public static string Busy => Localizer.GetFor(AppLanguage.Es, "Msg_Busy");
    public static string PreviewBlockedByRun => Localizer.GetFor(AppLanguage.Es, "Msg_PreviewBlockedByRun");
    public static string QueueEmpty => Localizer.GetFor(AppLanguage.Es, "Msg_QueueEmpty");
    public static string QueueNoneQueued => Localizer.GetFor(AppLanguage.Es, "Msg_QueueNoneQueued");
    public static string ApplyToAllVideos => Localizer.GetFor(AppLanguage.Es, "Settings_ApplyToAllVideos");
    public static string ApplyToAllImages => Localizer.GetFor(AppLanguage.Es, "Settings_ApplyToAllImages");
}

// The language choice shown in the selector: the language and its own name.
public sealed record LanguageOption(AppLanguage Language, string NativeName, string ShortName);
