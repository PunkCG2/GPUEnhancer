using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// State shared by the queue and its rows. One gate guards all of it: the queue and every row take the same lock,
// so a state change of the queue and of its rows is always seen together.
internal sealed class QueueHost(IEnhancerService service, SynchronizationContext? context, TimeSpan previewDebounce,
    Localizer localizer)
{
    private readonly List<Task> _background = new();

    public object Gate { get; } = new();

    public IEnhancerService Service { get; } = service;

    // Every text of the queue and of its rows comes from here; it is shared with the queue.
    public Localizer Localizer { get; } = localizer;

    public SynchronizationContext? Context { get; } = context;

    public TimeSpan PreviewDebounce { get; } = previewDebounce;

    public StartupInfo? Startup { get; set; }

    public string? StartupError { get; set; }

    public bool Busy { get; set; }

    public bool Disposed { get; set; }

    // Caller holds Gate.
    public void Track(Task task)
    {
        _background.RemoveAll(t => t.IsCompleted);
        _background.Add(task);
    }

    // Caller holds Gate. Returns the tasks that disposal has to wait for.
    public Task[] TakeBackground()
    {
        _background.RemoveAll(t => t.IsCompleted);
        return _background.ToArray();
    }
}
