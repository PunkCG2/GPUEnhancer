namespace GpuEnhancer.App.ViewModels;

// One choice in a group of options (scale, FPS, codec...). Enabled state, reason and visibility are
// decided by the queue row (QueueItemViewModel).
public sealed class OptionViewModel<T> : ObservableObject
{
    private bool _isEnabled = true;
    private string? _disabledReason;
    private bool _isVisible = true;

    private readonly Func<string> _label;
    private readonly Func<string>? _tip;

    public OptionViewModel(T value, string label)
        : this(value, () => label)
    {
    }

    // The label is read on every use, so that it follows the language.
    // tip, when given, explains what the option does; it is read on every use too.
    public OptionViewModel(T value, Func<string> label, Func<string>? tip = null)
    {
        Value = value;
        _label = label;
        _tip = tip;
    }

    public T Value { get; }

    public string Label => _label();

    // What the option does and what it costs, or null when it has no explanation.
    public string? Tip => _tip?.Invoke();

    // The text shown when the pointer rests on the option: why it cannot be chosen, or else what it does.
    public string? ToolTipText => DisabledReason ?? Tip;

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
        internal set
        {
            if (SetProperty(ref _disabledReason, value))
            {
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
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
