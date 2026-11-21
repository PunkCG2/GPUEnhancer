namespace RtxEnhancer.App.ViewModels;

// One choice in a group of options (scale, FPS, codec...). Enabled state, reason and visibility are
// decided by the queue row (QueueItemViewModel).
public sealed class OptionViewModel<T> : ObservableObject
{
    private bool _isEnabled = true;
    private string? _disabledReason;
    private bool _isVisible = true;

    private readonly Func<string> _label;

    public OptionViewModel(T value, string label)
        : this(value, () => label)
    {
    }

    // The label is read on every use, so that it follows the language.
    public OptionViewModel(T value, Func<string> label)
    {
        Value = value;
        _label = label;
    }

    public T Value { get; }

    public string Label => _label();

    // Caller holds the queue's gate. Called when the language changes.
    internal void RelabelAll() => OnAllPropertiesChanged();

    public bool IsEnabled
    {
        get => _isEnabled;
        internal set => SetProperty(ref _isEnabled, value);
    }

    public string? DisabledReason
    {
        get => _disabledReason;
        internal set => SetProperty(ref _disabledReason, value);
    }

    public bool IsVisible
    {
        get => _isVisible;
        internal set => SetProperty(ref _isVisible, value);
    }

    internal void Update(bool enabled, string? reason, bool visible)
    {
        IsEnabled = enabled;
        DisabledReason = enabled ? null : reason;
        IsVisible = visible;
    }
}
