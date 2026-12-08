using System.ComponentModel;
using GpuEnhancer.App.Logic;

namespace GpuEnhancer.App.Localization;

// The WPF side of the localizer. A text in the XAML is a binding to the indexer of this source:
//   Text="{Binding Path=[Queue_Add], Source={x:Static loc:Loc.Source}}"
// When the language changes, the source raises "Item[]" and every such binding reads its text again. The language
// is changed on the UI thread (the language selector), so the notification is raised there too.
// (A custom markup extension returning the Binding was tried first: WPF then assigned the Binding object as a plain
// value and the window failed to load.)
public sealed class LocSource : INotifyPropertyChanged
{
    private readonly Localizer _localizer;

    public LocSource(Localizer localizer)
    {
        _localizer = localizer;
        _localizer.Changed += OnChanged;
    }

    public Localizer Localizer => _localizer;

    public string this[string key] => _localizer[key];

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnChanged(object? sender, EventArgs e) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}

// The localizer the window reads. Set once per window, before its XAML is loaded.
public static class Loc
{
    private static LocSource? _source;

    // The source the XAML bindings read (x:Static). Set by Use.
    public static LocSource Source => _source ?? throw new InvalidOperationException("Loc.Use has not been called.");

    public static Localizer Localizer => Source.Localizer;

    public static void Use(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        _source = new LocSource(localizer);
    }
}
