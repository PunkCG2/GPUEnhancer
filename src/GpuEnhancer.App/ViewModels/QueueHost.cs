using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;

namespace GpuEnhancer.App.ViewModels;

// State shared by the queue and its rows. One gate guards all of it: the queue and every row take the same lock,
// so a state change of the queue and of its rows is always seen together.
internal sealed class QueueHost(IEnhancerService service, SynchronizationContext? context, TimeSpan previewDebounce,
    Localizer localizer, GpuWorkGate gpu)
{
    private readonly List<Task> _background = new();

    public object Gate { get; } = new();

    public IEnhancerService Service { get; } = service;

    // The GPU gate shared with the editor: the rows wait while an edit export runs.
    public GpuWorkGate Gpu { get; } = gpu;

    // Every text of the queue and of its rows comes from here; it is shared with the queue.
    public Localizer Localizer { get; } = localizer;

    public SynchronizationContext? Context { get; } = context;

    public TimeSpan PreviewDebounce { get; } = previewDebounce;

    public StartupInfo? Startup { get; set; }

    public string? StartupError { get; set; }

    // Whether the service offers the AV1 encoder. The queue sets it after the startup and after an ffmpeg download; the
    // rows list AV1 only while it is true.
    public bool Av1Available { get; set; }

    public bool Busy { get; set; }

    public bool Disposed { get; set; }

    // Raised (caller holds Gate) when RecheckGenerative finds that the generative method changed. The queue refreshes its rows.
    public Action? GenerativeChanged { get; set; }

    // Caller holds Gate. Asks the service again whether the generative method can be used, and updates Startup when
    // that changed. A failed job or preview calls this, since a model that cannot be opened is only known then.
    public void RecheckGenerative()
    {
        if (Startup is not { } startup)
        {
            return;
        }
        (bool available, string? reason) = Service.GenerativeStatus();
        if (available == startup.GenerativeAvailable && reason == startup.GenerativeReason)
        {
            return;
        }
        Startup = startup with { GenerativeAvailable = available, GenerativeReason = available ? null : reason };
        GenerativeChanged?.Invoke();
    }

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
