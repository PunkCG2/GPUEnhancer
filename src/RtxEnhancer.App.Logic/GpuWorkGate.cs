namespace RtxEnhancer.App.Logic;

// The GPU runs one job at a time for the whole application: either the Enhance queue or one export of the editor.
// The queue sets QueueRunning for the length of its run; an export cannot begin while it is set. An export that
// began first is waited for: the queue awaits WaitForEditIdleAsync before it plans each item. Thread-safe; Changed is
// raised outside the lock, and only when a state really changes.
public sealed class GpuWorkGate
{
    private readonly object _gate = new();
    private TaskCompletionSource? _editDone;   // completed by EndEdit; set while an export runs
    private bool _queueRunning;
    private bool _editExporting;

    public event EventHandler? Changed;

    public bool QueueRunning
    {
        get { lock (_gate) return _queueRunning; }
    }

    public bool EditExporting
    {
        get { lock (_gate) return _editExporting; }
    }

    public void SetQueueRunning(bool running)
    {
        bool changed;
        lock (_gate)
        {
            changed = _queueRunning != running;
            _queueRunning = running;
        }
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // Starts an export. False while the queue runs or another export is in progress.
    public bool TryBeginEdit()
    {
        lock (_gate)
        {
            if (_queueRunning || _editExporting)
            {
                return false;
            }
            _editExporting = true;
            _editDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    // Ends the export started by TryBeginEdit. Does nothing when no export runs.
    public void EndEdit()
    {
        TaskCompletionSource? done;
        lock (_gate)
        {
            if (!_editExporting)
            {
                return;
            }
            _editExporting = false;
            done = _editDone;
            _editDone = null;
        }
        done?.TrySetResult();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Completes at once when no export runs; otherwise when the running export ends. Cancelling the token ends the
    // wait with OperationCanceledException.
    public Task WaitForEditIdleAsync(CancellationToken cancel)
    {
        Task? done;
        lock (_gate)
        {
            done = _editDone?.Task;
        }
        return done is null ? Task.CompletedTask : done.WaitAsync(cancel);
    }
}
