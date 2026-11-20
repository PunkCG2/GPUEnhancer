namespace RtxEnhancer.App.ViewModels;

// One choice in a group of options (scale, FPS, codec...). Enabled state, reason and visibility are
// decided by the queue row (QueueItemViewModel).
public sealed class OptionViewModel<T> : ObservableObject
{
    private bool _isEnabled = true;
    private string? _disabledReason;
    private bool _isVisible = true;

    public OptionViewModel(T value, string label)
    {
        Value = value;
        Label = label;
    }

    public T Value { get; }

    public string Label { get; }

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
