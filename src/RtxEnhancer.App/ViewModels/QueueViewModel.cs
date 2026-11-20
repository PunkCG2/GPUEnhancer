using System.Windows.Input;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.ViewModels;

// The queue: the rows, their selection, the batch folder, "Aplicar a todos", the linear run and the batch progress.
// Everything is guarded by the gate shared with the rows (QueueHost.Gate). Notifications go through the context
// captured when this object is created.
public sealed class QueueViewModel : ObservableObject, IAsyncDisposable
{
    private readonly QueueHost _host;
    private readonly IOutputPlanner _planner;
    private readonly ISettingsStore _settings;
    private readonly IShell _shell;
    private readonly ObservedList<QueueItemViewModel> _items;

    private readonly RelayCommand _processCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _removeSelectedCommand;
    private readonly RelayCommand _removeFinishedCommand;
    private readonly RelayCommand _applyToAllCommand;
    private readonly RelayCommand _openFolderCommand;

    private QueueItemViewModel? _selected;
    private string _batchFolder;
    private string? _batchFolderError;
    private bool _openFolderWhenDone;
    private bool _isBusy;
    private CancellationTokenSource? _processCts;
    private QueueItemViewModel? _current;
    private string? _remainingText;
    private int _runDone;
    private int _runFailed;
    private int _runCancelled;
    private string? _messageText;
    private bool _messageIsError;

    public QueueViewModel(IEnhancerService service, IOutputPlanner planner, ISettingsStore settings,
        IShell shell, TimeSpan previewDebounce)
    {
        _planner = planner;
        _settings = settings;
        _shell = shell;
        _host = new QueueHost(service, CapturedContext, previewDebounce);
        _items = new ObservedList<QueueItemViewModel>(Dispatch);

        AppSettings saved = settings.Load();
        _batchFolder = string.IsNullOrWhiteSpace(saved.BatchFolder) ? shell.DefaultBatchFolder : saved.BatchFolder;
        _openFolderWhenDone = saved.OpenFolderWhenDone;
        _batchFolderError = planner.ValidateBatchFolder(_batchFolder);

        _processCommand = new RelayCommand(_ => _ = StartProcess(), _ => CanProcess);
        _cancelCommand = new RelayCommand(_ => Cancel(), _ => IsBusy);
        _removeSelectedCommand = new RelayCommand(_ => RemoveSelected(), _ => CanRemoveSelected);
        _removeFinishedCommand = new RelayCommand(_ => RemoveFinished(), _ => HasFinishedRows);
        _applyToAllCommand = new RelayCommand(_ => ApplyToAll(), _ => CanApplyToAll);
        _openFolderCommand = new RelayCommand(_ => _shell.OpenFolder(BatchFolder), _ => true);

        ProcessCommand = _processCommand;
        CancelCommand = _cancelCommand;
        RemoveSelectedCommand = _removeSelectedCommand;
        RemoveFinishedCommand = _removeFinishedCommand;
        ApplyToAllCommand = _applyToAllCommand;
        OpenFolderCommand = _openFolderCommand;
    }

    // ---------- Startup ----------

    public async Task InitializeAsync()
    {
        try
        {
            var info = await _host.Service.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_host.Gate)
            {
                _host.Startup = info;
                RefreshAll();
            }
        }
        catch (Exception ex)
        {
            lock (_host.Gate)
            {
                _host.StartupError = ex.Message;
                RefreshAll();
            }
        }
    }

    public string GpuStatusText
    {
        get
        {
            lock (_host.Gate)
            {
                if (_host.StartupError is not null)
                {
                    return string.Empty;
                }
                if (_host.Startup is null)
                {
                    return UiText.Starting;
                }
                var parts = new List<string>
                {
                    _host.Startup.GpuName,
                    _host.Startup.VsrAvailable ? "VSR" : UiText.NoVsrShort,
                    _host.Startup.FrucAvailable ? "FRUC" : UiText.NoFrucShort,
                };
                return string.Join(" · ", parts);
            }
        }
    }

    public string? StartupError
    {
        get
        {
            lock (_host.Gate)
            {
                return _host.StartupError;
            }
        }
    }

    public bool IsReady
    {
        get
        {
            lock (_host.Gate)
            {
                return _host.Startup is not null && _host.StartupError is null;
            }
        }
    }

    // ---------- Rows ----------

    public IReadOnlyList<QueueItemViewModel> Items => _items;

    public bool HasItems => _items.Count > 0;

    public QueueItemViewModel? Selected
    {
        get
        {
            lock (_host.Gate)
            {
                return _selected;
            }
        }
        set
        {
            lock (_host.Gate)
            {
                if (value is not null && !_items.Contains(value))
                {
                    return;
                }
                SetSelection(value);
                Refresh();
            }
        }
    }

    // Adds the files (and the files directly inside the folders) given, in order, at the end of the queue.
    // Each row is probed; the returned task completes when all of them are probed.
    public async Task AddAsync(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        IReadOnlyList<string> files = _shell.ExpandPaths(paths);
        var added = new List<QueueItemViewModel>(files.Count);
        lock (_host.Gate)
        {
            if (_host.Disposed)
            {
                return;
            }
            foreach (string path in files)
            {
                var item = new QueueItemViewModel(_host, path);
                _items.Add(item);
                added.Add(item);
            }
            if (_selected is null && added.Count > 0)
            {
                SetSelection(added[0]);
            }
            Refresh();
        }

        if (added.Count > 0)
        {
            await Task.WhenAll(added.Select(i => i.ProbeTask)).ConfigureAwait(false);
            // Probing changes what can run (Process, Remove, Apply): the buttons must ask again.
            lock (_host.Gate)
            {
                Refresh();
            }
        }
    }

    public ICommand RemoveSelectedCommand { get; }

    public ICommand RemoveFinishedCommand { get; }

    public ICommand ApplyToAllCommand { get; }

    public string ApplyToAllText
    {
        get
        {
            lock (_host.Gate)
            {
                return _selected?.Media?.Kind switch
                {
                    MediaKind.Video => UiText.ApplyToAllVideos,
                    MediaKind.Image => UiText.ApplyToAllImages,
                    _ => UiText.ApplyToAllGeneric,
                };
            }
        }
    }

    // ---------- Batch folder and settings ----------

    public string BatchFolder
    {
        get
        {
            lock (_host.Gate)
            {
                return _batchFolder;
            }
        }
        set
        {
            lock (_host.Gate)
            {
                string folder = value ?? string.Empty;
                if (!SetProperty(ref _batchFolder, folder))
                {
                    return;
                }
                SetProperty(ref _batchFolderError, _planner.ValidateBatchFolder(folder), nameof(BatchFolderError));
                SaveSettings();
                Refresh();
            }
        }
    }

    public string? BatchFolderError
    {
        get
        {
            lock (_host.Gate)
            {
                return _batchFolderError;
            }
        }
    }

    public bool OpenFolderWhenDone
    {
        get
        {
            lock (_host.Gate)
            {
                return _openFolderWhenDone;
            }
        }
        set
        {
            lock (_host.Gate)
            {
                if (SetProperty(ref _openFolderWhenDone, value))
                {
                    SaveSettings();
                }
            }
        }
    }

    public ICommand OpenFolderCommand { get; }

    // ---------- Run ----------

    public ICommand ProcessCommand { get; }

    public ICommand CancelCommand { get; }

    public bool CanProcess
    {
        get
        {
            lock (_host.Gate)
            {
                return CannotProcessReasonNow() is null;
            }
        }
    }

    public string? CannotProcessReason
    {
        get
        {
            lock (_host.Gate)
            {
                return CannotProcessReasonNow();
            }
        }
    }

    public bool IsBusy
    {
        get
        {
            lock (_host.Gate)
            {
                return _isBusy;
            }
        }
    }

    // (finished rows of this run + fraction of the row in progress) / rows of this run.
    public double BatchProgressFraction
    {
        get
        {
            lock (_host.Gate)
            {
                if (!_isBusy)
                {
                    return 0;
                }
                int count = RunCount();
                if (count == 0)
                {
                    return 0;
                }
                double current = _current?.ProgressFraction ?? 0;
                return (RunFinishedCount() + current) / count;
            }
        }
    }

    // "Archivo 2 de 4 · quedan 03:10": the remaining time is the one of the row in progress.
    public string BatchProgressText
    {
        get
        {
            lock (_host.Gate)
            {
                if (!_isBusy)
                {
                    return string.Empty;
                }
                int index = RunFinishedCount() + (_current is null ? 0 : 1);
                return UiText.BatchProgress(index, RunCount(), _remainingText ?? UiText.UnknownClock);
            }
        }
    }

    public string? MessageText
    {
        get
        {
            lock (_host.Gate)
            {
                return _messageText;
            }
        }
    }

    public bool MessageIsError
    {
        get
        {
            lock (_host.Gate)
            {
                return _messageIsError;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] pending;
        lock (_host.Gate)
        {
            if (_host.Disposed)
            {
                return;
            }
            _host.Disposed = true;
            _processCts?.Cancel();
            foreach (QueueItemViewModel item in _items)
            {
                item.Stop();
            }
            pending = _host.TakeBackground();
        }

        try
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Background work reports its own errors; disposal only waits for it to stop.
        }
        await _host.Service.DisposeAsync().ConfigureAwait(false);
    }

    // ---------- Commands ----------

    private void RemoveSelected()
    {
        lock (_host.Gate)
        {
            QueueItemViewModel? item = _selected;
            if (item is null || item.State == QueueItemState.Processing)
            {
                return;
            }
            RemoveWhere(row => ReferenceEquals(row, item));
            Refresh();
        }
    }

    private void RemoveFinished()
    {
        lock (_host.Gate)
        {
            RemoveWhere(IsFinished);
            Refresh();
        }
    }

    private void ApplyToAll()
    {
        lock (_host.Gate)
        {
            if (!CanApplyToAllNow() || _selected is not { } source)
            {
                return;
            }
            foreach (QueueItemViewModel target in _items)
            {
                if (ReferenceEquals(target, source) || target.State != QueueItemState.Queued || target.Media?.Kind != source.Media?.Kind)
                {
                    continue;
                }
                target.ApplySettingsFrom(source);
            }
            Refresh();
        }
    }

    private Task StartProcess()
    {
        CancellationToken token;
        lock (_host.Gate)
        {
            if (_host.Disposed || CannotProcessReasonNow() is not null)
            {
                return Task.CompletedTask;
            }
            var cts = new CancellationTokenSource();
            _processCts = cts;
            token = cts.Token;
            _isBusy = true;
            _host.Busy = true;
            _current = null;
            _remainingText = null;
            _runDone = 0;
            _runFailed = 0;
            _runCancelled = 0;
            SetMessage(null, false);
            foreach (QueueItemViewModel item in _items)
            {
                item.CancelPreviewForRun();
            }
            RefreshAll();
        }

        Task run = RunAsync(token);
        lock (_host.Gate)
        {
            _host.Track(run);
        }
        return run;
    }

    private void Cancel()
    {
        lock (_host.Gate)
        {
            _processCts?.Cancel();
        }
    }

    // The linear run: rows Queued, top to bottom, including the rows added during the run. A failing row does not
    // stop the run. Cancelling stops it at the row in progress.
    private async Task RunAsync(CancellationToken token)
    {
        var reserved = new List<string>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                QueueItemViewModel? next;
                Task[] probing;
                JobRequest? request = null;
                lock (_host.Gate)
                {
                    next = _items.FirstOrDefault(i => i.State == QueueItemState.Queued);
                    probing = next is null
                        ? _items.Where(i => i.State == QueueItemState.Probing).Select(i => i.ProbeTask).ToArray()
                        : Array.Empty<Task>();
                    if (next is not null)
                    {
                        request = PlanNext(next, reserved);
                    }
                }

                if (next is null)
                {
                    // Rows still being probed may become Queued: wait for them, then look again.
                    if (probing.Length == 0)
                    {
                        break;
                    }
                    await Task.WhenAll(probing).ConfigureAwait(false);
                    continue;
                }
                if (request is null)
                {
                    continue;   // the row could not be planned; it is already Failed
                }

                await ProcessRowAsync(next, request, token).ConfigureAwait(false);
            }
        }
        finally
        {
            FinishRun(token);
        }
    }

    private async Task ProcessRowAsync(QueueItemViewModel row, JobRequest request, CancellationToken token)
    {
        ProcessResult? result = null;
        string? failure = null;
        bool cancelled = false;
        try
        {
            result = await _host.Service.ProcessAsync(
                request,
                new InlineProgress(info => OnProgress(row, info)),
                token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        lock (_host.Gate)
        {
            _current = null;
            _remainingText = null;
            if (result is not null)
            {
                row.CompleteProcessing(result);
                _runDone++;
            }
            else if (cancelled)
            {
                row.CancelProcessing();
                _runCancelled++;
            }
            else
            {
                row.FailProcessing(failure ?? UiText.UnknownError);
                _runFailed++;
            }
            RaiseBatchProgress();
            Refresh();
        }
    }

    // Caller holds the gate. Fixes the final name of the row (never one reserved in this run or an input path) and
    // starts it. Returns null, with the row Failed, when the name cannot be resolved.
    private JobRequest? PlanNext(QueueItemViewModel row, List<string> reserved)
    {
        try
        {
            string[] inputs = _items.Select(i => i.InputPath).ToArray();
            string output = _planner.Resolve(_batchFolder, row.Kind, row.OutputName, reserved, inputs);
            reserved.Add(output);
            JobRequest request = row.StartProcessing(output);
            _current = row;
            Refresh();
            return request;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            row.FailProcessing(ex.Message);
            _runFailed++;
            Refresh();
            return null;
        }
    }

    private void OnProgress(QueueItemViewModel row, ProgressInfo info)
    {
        lock (_host.Gate)
        {
            if (!ReferenceEquals(_current, row))
            {
                return;
            }
            row.ReportProgress(info);
            _remainingText = QueueItemViewModel.RemainingClock(info);
            RaiseBatchProgress();
        }
    }

    private void FinishRun(CancellationToken token)
    {
        string folder;
        bool openFolder;
        lock (_host.Gate)
        {
            _isBusy = false;
            _host.Busy = false;
            _processCts = null;
            _current = null;
            _remainingText = null;
            SetMessage(UiText.RunFinished(_runDone, _runFailed, _runCancelled), _runFailed > 0);
            openFolder = !token.IsCancellationRequested && _runDone > 0 && _openFolderWhenDone && !_host.Disposed;
            folder = _batchFolder;
            RefreshAll();
        }

        if (openFolder)
        {
            try
            {
                _shell.OpenFolder(folder);
            }
            catch (Exception ex)
            {
                lock (_host.Gate)
                {
                    SetMessage(ex.Message, true);
                }
            }
        }
    }

    // ---------- Rules (caller holds the gate) ----------

    private string? CannotProcessReasonNow()
    {
        if (_host.StartupError is not null)
        {
            return UiText.NotReady(_host.StartupError);
        }
        if (_host.Startup is null)
        {
            return UiText.Starting;
        }
        if (_items.Count == 0)
        {
            return UiText.QueueEmpty;
        }
        if (_isBusy)
        {
            return UiText.Busy;
        }
        if (_batchFolderError is not null)
        {
            return _batchFolderError;
        }
        var queued = _items.Where(i => i.State == QueueItemState.Queued).ToArray();
        if (queued.Length == 0)
        {
            return UiText.QueueNoneQueued;
        }
        foreach (QueueItemViewModel row in queued)
        {
            if (row.InvalidReason is { } reason)
            {
                return UiText.RowNotValid(row.DisplayName, reason);
            }
        }
        return null;
    }

    private bool CanRemoveSelected
    {
        get
        {
            lock (_host.Gate)
            {
                return _selected is { } item && item.State != QueueItemState.Processing;
            }
        }
    }

    private bool HasFinishedRows
    {
        get
        {
            lock (_host.Gate)
            {
                return _items.Any(IsFinished);
            }
        }
    }

    private bool CanApplyToAll
    {
        get
        {
            lock (_host.Gate)
            {
                return CanApplyToAllNow();
            }
        }
    }

    private bool CanApplyToAllNow() =>
        _selected is { } source && source.IsEditable && source.OptionsValid;

    private static bool IsFinished(QueueItemViewModel row) =>
        row.State is QueueItemState.Done or QueueItemState.Failed or QueueItemState.Cancelled or QueueItemState.Unsupported;

    // Removes the rows that match, except the one being processed. The selection moves to the next row (or the
    // previous one when the last row goes).
    private void RemoveWhere(Func<QueueItemViewModel, bool> predicate)
    {
        QueueItemViewModel[] snapshot = _items.ToArray();
        int selectedIndex = _selected is null ? -1 : Array.IndexOf(snapshot, _selected);
        var removeIndexes = new List<int>();
        bool selectedRemoved = false;
        int keptBeforeSelected = 0;
        for (int i = 0; i < snapshot.Length; i++)
        {
            QueueItemViewModel row = snapshot[i];
            if (row.State != QueueItemState.Processing && predicate(row))
            {
                removeIndexes.Add(i);
                selectedRemoved |= i == selectedIndex;
            }
            else if (i < selectedIndex)
            {
                keptBeforeSelected++;
            }
        }
        if (removeIndexes.Count == 0)
        {
            return;
        }

        foreach (int index in removeIndexes.AsEnumerable().Reverse())
        {
            _items.RemoveAt(index);
            snapshot[index].Stop();
        }
        if (selectedRemoved)
        {
            QueueItemViewModel? next = _items.Count == 0 ? null : _items[Math.Min(keptBeforeSelected, _items.Count - 1)];
            SetSelection(next);
        }
    }

    // Caller holds the gate.
    private void SetSelection(QueueItemViewModel? item)
    {
        if (ReferenceEquals(_selected, item))
        {
            return;
        }
        QueueItemViewModel? previous = _selected;
        _selected = item;
        previous?.SetSelected(false);
        item?.SetSelected(true);
        OnPropertyChanged(nameof(Selected));
    }

    private int RunFinishedCount() => _runDone + _runFailed + _runCancelled;

    // Rows of this run: the finished ones, the one in progress and the ones still Queued (which are to come).
    private int RunCount() => RunFinishedCount() + (_current is null ? 0 : 1) +
        _items.Count(i => i.State == QueueItemState.Queued);

    private void SetMessage(string? text, bool isError)
    {
        SetProperty(ref _messageText, text, nameof(MessageText));
        SetProperty(ref _messageIsError, isError, nameof(MessageIsError));
    }

    private void SaveSettings()
    {
        _settings.Save(new AppSettings(_batchFolder, _openFolderWhenDone));
    }

    // Caller holds the gate. Every row is refreshed, because the run changes what previews may do.
    private void RefreshAll()
    {
        Refresh();
        foreach (QueueItemViewModel item in _items)
        {
            item.RefreshState();
        }
    }

    private void RaiseBatchProgress()
    {
        OnPropertyChanged(nameof(BatchProgressFraction));
        OnPropertyChanged(nameof(BatchProgressText));
    }

    // Caller holds the gate.
    private void Refresh()
    {
        OnAllPropertiesChanged();
        // Through the captured context: the window's buttons react to CanExecuteChanged on the thread that raises it.
        Dispatch(() =>
        {
            _processCommand.RaiseCanExecuteChanged();
            _cancelCommand.RaiseCanExecuteChanged();
            _removeSelectedCommand.RaiseCanExecuteChanged();
            _removeFinishedCommand.RaiseCanExecuteChanged();
            _applyToAllCommand.RaiseCanExecuteChanged();
        });
    }

    // Forwards progress reports of the service to a callback.
    private sealed class InlineProgress(Action<ProgressInfo> report) : IProgress<ProgressInfo>
    {
        public void Report(ProgressInfo value) => report(value);
    }
}
