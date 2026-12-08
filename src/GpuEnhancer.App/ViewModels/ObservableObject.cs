using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GpuEnhancer.App.ViewModels;

// Base for view models. PropertyChanged is raised through the synchronization context that was
// current when the object was created (for WPF, the UI thread); without one, it is raised directly.
public abstract class ObservableObject : INotifyPropertyChanged
{
    private readonly SynchronizationContext? _context;

    protected ObservableObject()
        : this(SynchronizationContext.Current)
    {
    }

    // For objects created on behalf of another view model: they share its captured context.
    protected ObservableObject(SynchronizationContext? context)
    {
        _context = context;
    }

    // The context every notification of this object goes through.
    protected SynchronizationContext? CapturedContext => _context;

    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        string name = propertyName ?? string.Empty;
        Dispatch(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));
    }

    // Tells the bindings that every property may have changed.
    protected void OnAllPropertiesChanged() =>
        Dispatch(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)));

    protected void Dispatch(Action action)
    {
        var context = _context;
        if (context is null || ReferenceEquals(SynchronizationContext.Current, context))
        {
            action();
        }
        else
        {
            context.Post(static state => ((Action)state!)(), action);
        }
    }
}
