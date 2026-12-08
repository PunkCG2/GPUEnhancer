using System.Globalization;
using System.Windows.Input;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using Engine = GpuEnhancer.Engine;

namespace GpuEnhancer.App.ViewModels;

// The queue: the rows, their selection, the batch folder, "Aplicar a todos", the linear run and the batch progress.
// Everything is guarded by the gate shared with the rows (QueueHost.Gate). Notifications go through the context
// captured when this object is created.
public sealed class QueueViewModel : ObservableObject, IAsyncDisposable
{
    private readonly QueueHost _host;
    private readonly IOutputPlanner _planner;
    private readonly ISettingsStore _settings;
    private readonly IShell _shell;
    private readonly Localizer _localizer;
    private readonly GpuWorkGate _gpu;   // shared with the editor; the run holds it while the queue runs
    private readonly ObservedList<QueueItemViewModel> _items;
    private readonly IReadOnlyList<LanguageOption> _languages = Localizer.All
        .Select(language => new LanguageOption(language, Localizer.NativeName(language), ShortLanguageName(language)))
        .ToArray();
    private string? _languageCode;     // the code stored in the settings (null: none chosen yet)

    private readonly RelayCommand _processCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _removeSelectedCommand;
    private readonly RelayCommand _removeFinishedCommand;
    private readonly RelayCommand _removeAllCommand;
    private readonly RelayCommand _applyToAllCommand;
    private readonly RelayCommand _downloadFfmpegCommand;

    // The ffmpeg download: the panel, and the token of the download that runs (null when none does).
    private readonly DownloadViewModel _download;
    private CancellationTokenSource? _downloadCts;

    private QueueItemViewModel? _selected;
    private string _batchFolder;
    private string? _batchFolderError;
    private IReadOnlyList<string> _recentBatchFolders;
    private bool _openFolderWhenDone;
    private bool _isBusy;
    // The run waits for an edit export that holds the GPU: the batch text says so while it lasts.
    private bool _waitingForEdit;
    // Whether an edit export was running at the last change of the GPU gate.
    private bool _editWasExporting;
    private CancellationTokenSource? _processCts;
    // The rows in progress: one video, or up to IEnhancerService.MaxParallelImages pictures.
    private readonly List<QueueItemViewModel> _active = [];
    private string? _remainingText;
    private int _runDone;
    private int _runFailed;
    private int _runCancelled;

    // The message of the queue is kept as a key and its arguments (read again in each language), or as the raw text
    // of the service, which stays as it was written.
    private string? _messageKey;
    private object?[] _messageArgs = Array.Empty<object?>();
    private string? _messageRaw;
    private bool _messageIsError;

    // The queue, its language and its settings. The initial language: the one forced by the caller (--lang), else
    // the one stored in the settings when it is valid, else the one of the given UI culture (never the machine's).
    // gate: the GPU gate shared with the editor; null = a gate of this queue alone.
    public QueueViewModel(IEnhancerService service, IOutputPlanner planner, ISettingsStore settings,
        IShell shell, TimeSpan previewDebounce, Localizer localizer, CultureInfo uiCulture, AppLanguage? forcedLanguage = null,
        GpuWorkGate? gate = null)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(uiCulture);
        _planner = planner;
        _settings = settings;
        _shell = shell;
        _localizer = localizer;
        _gpu = gate ?? new GpuWorkGate();
        _host = new QueueHost(service, CapturedContext, previewDebounce, localizer, _gpu);
        _host.GenerativeChanged = OnGenerativeChanged;
        _gpu.Changed += OnGpuChanged;
        _items = new ObservedList<QueueItemViewModel>(Dispatch);
        _download = new DownloadViewModel(CapturedContext, localizer, _host.Gate, service.FfmpegDownloadSource,
            CancelDownload, RetryDownload, CloseDownload);

        AppSettings saved = settings.Load();
        AppLanguage? storedLanguage = LanguageDetector.Parse(saved.Language);
        _languageCode = storedLanguage is { } stored ? LanguageDetector.Code(stored) : null;
        localizer.Language = forcedLanguage ?? storedLanguage ?? LanguageDetector.FromCulture(uiCulture);
        localizer.Changed += OnLanguageChanged;

        _batchFolder = string.IsNullOrWhiteSpace(saved.BatchFolder) ? shell.DefaultBatchFolder : saved.BatchFolder;
        _openFolderWhenDone = saved.OpenFolderWhenDone;
        _batchFolderError = planner.ValidateBatchFolder(_batchFolder);
        _recentBatchFolders = RecentFolders.Add(saved.RecentBatchFolders, null);

        _processCommand = new RelayCommand(_ => _ = StartProcess(), _ => CanProcess);
        _cancelCommand = new RelayCommand(_ => Cancel(), _ => IsBusy);
        _removeSelectedCommand = new RelayCommand(_ => RemoveSelected(), _ => CanRemoveSelected);
        _removeFinishedCommand = new RelayCommand(_ => RemoveFinished(), _ => HasFinishedRows);
        _removeAllCommand = new RelayCommand(_ => RemoveAll(), _ => CanRemoveAll);
        _applyToAllCommand = new RelayCommand(_ => ApplyToAll(), _ => CanApplyToAll);
        _downloadFfmpegCommand = new RelayCommand(_ => DownloadFfmpeg(), _ => CanDownloadFfmpeg);

        ProcessCommand = _processCommand;
        CancelCommand = _cancelCommand;
        RemoveSelectedCommand = _removeSelectedCommand;
        RemoveFinishedCommand = _removeFinishedCommand;
        RemoveAllCommand = _removeAllCommand;
        ApplyToAllCommand = _applyToAllCommand;
        DownloadFfmpegCommand = _downloadFfmpegCommand;
    }

    // Queue created with the Spanish texts (no forced language, nothing stored): for callers that do not show a window.
    public QueueViewModel(IEnhancerService service, IOutputPlanner planner, ISettingsStore settings,
        IShell shell, TimeSpan previewDebounce)
        : this(service, planner, settings, shell, previewDebounce, new Localizer(AppLanguage.Es),
            CultureInfo.GetCultureInfo("es-ES"), AppLanguage.Es)
    {
    }

    // The localizer of the texts; shared with the rows.
    public Localizer Localizer => _localizer;

    // Whether the service has AV1 encoding. The Edit tab offers AV1 under the same rule as the queue rows.
    public bool Av1Available => _host.Av1Available;

    // ---------- Language ----------

    // The three languages, each with its own name. Read-only.
    public IReadOnlyList<LanguageOption> Languages => _languages;

    // Changing the language changes only the texts: no setting, selection, state, run or preview changes. The choice
    // is saved once, unless it is the language already in use.
    public LanguageOption SelectedLanguage
    {
        get
        {
            lock (_host.Gate)
            {
                return _languages.Single(option => option.Language == _localizer.Language);
            }
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.Language == _localizer.Language)
            {
                return;
            }
            _localizer.Language = value.Language;
            lock (_host.Gate)
            {
                _languageCode = LanguageDetector.Code(value.Language);
                SaveSettings();
            }
        }
    }

    // Localizer.Changed: every text is read again, in the queue and in all the rows.
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        lock (_host.Gate)
        {
            foreach (QueueItemViewModel item in _items)
            {
                item.RefreshLanguage();
            }
            _download.RefreshLanguage();
            // The reason of the batch folder is a text of the planner: it is read again in the new language.
            ValidateBatchFolderNow();
            RefreshAll();
            RaiseBatchProgress();
        }
    }

    // GpuWorkGate.Changed, raised outside the gate's lock: an edit export started or ended. The rows read the new state.
    // When an export ends, the picture previews that waited for it are asked for again.
    private void OnGpuChanged(object? sender, EventArgs e)
    {
        lock (_host.Gate)
        {
            if (_host.Disposed)
            {
                return;
            }
            bool exporting = _gpu.EditExporting;
            bool exportEnded = _editWasExporting && !exporting;
            _editWasExporting = exporting;
            if (exportEnded)
            {
                foreach (QueueItemViewModel item in _items)
                {
                    item.ResumeImagePreview();
                }
            }
            RefreshAll();
        }
    }

    // Caller holds the gate. The batch folder is checked again with the planner: the folder may have been made or
    // connected since the last check, and the reason is read in the current language.
    private void ValidateBatchFolderNow()
    {
        SetProperty(ref _batchFolderError, _planner.ValidateBatchFolder(_batchFolder), nameof(BatchFolderError));
    }

    // Called when the window is activated: a folder on a drive or a share may have been connected (or lost) since the
    // last check, and Process depends on that. Nothing is refreshed when the reason stays the same.
    public void RevalidateBatchFolder()
    {
        lock (_host.Gate)
        {
            if (_host.Disposed || _isBusy)
            {
                return;
            }
            string? before = _batchFolderError;
            ValidateBatchFolderNow();
            if (before != _batchFolderError)
            {
                RefreshAll();
            }
        }
    }

    // The run waits for an edit export that holds the GPU. The batch text says so while the wait lasts.
    // Returns false when the run is cancelled meanwhile.
    private async Task<bool> WaitForEditExportAsync(CancellationToken token)
    {
        lock (_host.Gate)
        {
            SetWaitingForEdit(_gpu.EditExporting);
        }
        try
        {
            await _gpu.WaitForEditIdleAsync(token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            lock (_host.Gate)
            {
                SetWaitingForEdit(false);
            }
        }
    }

    // Caller holds the gate.
    private void SetWaitingForEdit(bool waiting)
    {
        if (_waitingForEdit == waiting)
        {
            return;
        }
        _waitingForEdit = waiting;
        RaiseBatchProgress();
    }

    // ---------- Startup ----------

    // downloadMissingFfmpeg: false for the command line, which never downloads (a missing ffmpeg is an error there).
    public async Task InitializeAsync(bool downloadMissingFfmpeg = true)
    {
        try
        {
            var info = await _host.Service.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
            lock (_host.Gate)
            {
                _host.Startup = info;
                RefreshAll();
                foreach (QueueItemViewModel item in _items)
                {
                    item.ResumeImagePreview();
                }
                // Without ffmpeg the download starts at once: the panel covers the window until it is done or failed.
                if (info.FfmpegMissing && downloadMissingFfmpeg)
                {
                    StartFfmpegDownload();
                }
            }
            await ProbeAv1Async().ConfigureAwait(false);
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

    // Background thread, no gate held. The AV1 encoder is probed after each startup and each download, so the rows
    // list AV1 only when the service has it. The probe runs after the startup is published: the window is not held back
    // by it. Av1AvailableAsync never throws.
    private async Task ProbeAv1Async()
    {
        bool available = await _host.Service.Av1AvailableAsync(CancellationToken.None).ConfigureAwait(false);
        lock (_host.Gate)
        {
            _host.Av1Available = available;
            RefreshAll();
        }
        // The Edit tab listens to this name (App.xaml.cs) and rebuilds its codec choices.
        OnPropertyChanged(nameof(Av1Available));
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
                    return _localizer["Header_Starting"];
                }
                var parts = new List<string>
                {
                    ShortGpuName(_host.Startup.GpuName),
                    _host.Startup.VsrAvailable ? "VSR" : _localizer["Option_NoVsr"],
                    _host.Startup.FrucAvailable ? "FRUC" : _localizer["Option_NoFruc"],
                };
                if (_host.Startup.FfmpegMissing)
                {
                    parts.Add(_localizer["Header_FfmpegMissing"]);
                }
                return string.Join(_localizer["Queue_Separator"], parts);
            }
        }
    }

    // The card name without the maker: every supported card is from NVIDIA, so the word only takes room.
    internal static string ShortGpuName(string name)
    {
        const string maker = "NVIDIA";
        string trimmed = name.Trim();
        return trimmed.StartsWith(maker, StringComparison.OrdinalIgnoreCase) && trimmed.Length > maker.Length
            ? trimmed[maker.Length..].TrimStart()
            : trimmed;
    }

    // Two letters for the closed language selector: ES, EN, PT.
    private static string ShortLanguageName(AppLanguage language) =>
        LanguageDetector.Code(language)[..2].ToUpperInvariant();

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

    // ---------- ffmpeg download ----------

    // The panel that covers the window while ffmpeg is downloaded.
    public DownloadViewModel Download => _download;

    // The rest of the window is enabled only while the panel is not shown.
    public bool ContentEnabled
    {
        get
        {
            lock (_host.Gate)
            {
                return !IsDownloadShown;
            }
        }
    }

    // The header button: ffmpeg is missing and no download is running or waiting to be closed.
    public bool CanDownloadFfmpeg
    {
        get
        {
            lock (_host.Gate)
            {
                return CanDownloadFfmpegNow;
            }
        }
    }

    public ICommand DownloadFfmpegCommand { get; }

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

    // Removes every row, finished or not, except the one being processed.
    public ICommand RemoveAllCommand { get; }

    public ICommand ApplyToAllCommand { get; }

    public string ApplyToAllText
    {
        get
        {
            lock (_host.Gate)
            {
                return _selected?.Media?.Kind switch
                {
                    MediaKind.Video => _localizer["Settings_ApplyToAllVideos"],
                    MediaKind.Image => _localizer["Settings_ApplyToAllImages"],
                    _ => _localizer["Settings_ApplyToAll"],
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
                bool changed = SetProperty(ref _batchFolder, folder);
                // Checked even when the folder is the same: it may have been made or connected since the last check.
                ValidateBatchFolderNow();
                if (changed)
                {
                    SaveSettings();
                }
                Refresh();
            }
        }
    }

    // The batch folders of the latest runs, most recent first: the choices of the batch folder box.
    public IReadOnlyList<string> RecentBatchFolders
    {
        get
        {
            lock (_host.Gate)
            {
                return _recentBatchFolders;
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

    // (finished rows of this run + fractions of the rows in progress) / rows of this run.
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
                double current = _active.Sum(row => row.ProgressFraction);
                return (RunFinishedCount() + current) / count;
            }
        }
    }

    // "Archivo 2 de 4 · quedan 03:10": the remaining time is the one of the row in progress. With several pictures
    // in progress the number is the last of them.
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
                if (_waitingForEdit)
                {
                    return _localizer["Queue_WaitingForEdit"];
                }
                int index = RunFinishedCount() + _active.Count;
                return _localizer.Format("Msg_BatchProgress", index, RunCount(),
                    _remainingText ?? _localizer["Preview_UnknownClock"]);
            }
        }
    }

    public string? MessageText
    {
        get
        {
            lock (_host.Gate)
            {
                return _messageKey is null ? _messageRaw : _localizer.Format(_messageKey, _messageArgs);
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
            _localizer.Changed -= OnLanguageChanged;
            _gpu.Changed -= OnGpuChanged;
            _processCts?.Cancel();
            _downloadCts?.Cancel();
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

    private void RemoveAll()
    {
        lock (_host.Gate)
        {
            RemoveWhere(_ => true);
            Refresh();
        }
    }

    private bool CanRemoveAll
    {
        get
        {
            lock (_host.Gate)
            {
                return !IsDownloadShown && _items.Any(row => row.State != QueueItemState.Processing);
            }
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
            if (_host.Disposed)
            {
                return Task.CompletedTask;
            }
            // The batch folder is checked again: it may have been made or connected since the last check.
            ValidateBatchFolderNow();
            if (CannotProcessReasonNow() is not null)
            {
                return Task.CompletedTask;
            }
            // The folder of a run that starts is remembered.
            _recentBatchFolders = RecentFolders.Add(_recentBatchFolders, _batchFolder);
            OnPropertyChanged(nameof(RecentBatchFolders));
            SaveSettings();

            var cts = new CancellationTokenSource();
            _processCts = cts;
            token = cts.Token;
            _isBusy = true;
            _host.Busy = true;
            _active.Clear();
            _remainingText = null;
            _runDone = 0;
            _runFailed = 0;
            _runCancelled = 0;
            ClearMessage();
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

    // The run: rows Queued, top to bottom, including the rows added during the run. A failing row does not stop the
    // run. Cancelling stops it at the rows in progress. A video runs alone. Pictures run several at once, up to
    // IEnhancerService.MaxParallelImages: a picture starts while the rows in progress are pictures and there is room;
    // a video waits for them to finish. Output names are still fixed in row order.
    private const int AddedRowPollMs = 100;

    private async Task RunAsync(CancellationToken token)
    {
        var reserved = new List<string>();
        var running = new List<Task>();   // the pictures in progress
        int room = Math.Max(1, _host.Service.MaxParallelImages);
        _gpu.SetQueueRunning(true);
        try
        {
            while (!token.IsCancellationRequested)
            {
                running.RemoveAll(task => task.IsCompleted);

                // An edit export that already holds the GPU ends first: nothing is planned or started meanwhile.
                if (!await WaitForEditExportAsync(token).ConfigureAwait(false))
                {
                    break;
                }

                QueueItemViewModel? next;
                Task[] probing;
                JobRequest? request = null;
                bool image = false;
                bool mustWait = false;
                lock (_host.Gate)
                {
                    next = _items.FirstOrDefault(i => i.State == QueueItemState.Queued);
                    probing = next is null
                        ? _items.Where(i => i.State == QueueItemState.Probing).Select(i => i.ProbeTask).ToArray()
                        : Array.Empty<Task>();
                    if (next is not null)
                    {
                        image = next.Kind == MediaKind.Image;
                        mustWait = running.Count > 0 && (!image || running.Count >= room);
                        if (!mustWait)
                        {
                            request = PlanNext(next, reserved);
                        }
                    }
                }

                if (next is null)
                {
                    // Rows still being probed may become Queued, and rows may be added while pictures finish:
                    // wait for the first of either, then look again.
                    if (probing.Length == 0 && running.Count == 0)
                    {
                        break;
                    }
                    Task wake = Task.WhenAny(running.Concat(probing));
                    if (running.Count > 0)
                    {
                        // While pictures run there may be room for a row added now: nothing announces it, so look
                        // again shortly. (With nothing running, a new row is found when its probe ends.)
                        wake = Task.WhenAny(wake, Task.Delay(AddedRowPollMs, CancellationToken.None));
                    }
                    await wake.ConfigureAwait(false);
                    continue;
                }
                if (mustWait)
                {
                    await Task.WhenAny(running).ConfigureAwait(false);
                    continue;
                }
                if (request is null)
                {
                    continue;   // the row could not be planned; it is already Failed
                }

                Task work = ProcessRowAsync(next, request, token);
                if (image && room > 1)
                {
                    running.Add(work);
                }
                else
                {
                    await work.ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // Rows in progress end by themselves, cancelled or not: ProcessRowAsync never throws.
            await Task.WhenAll(running).ConfigureAwait(false);
            _gpu.SetQueueRunning(false);
            FinishRun(token);
        }
    }

    private async Task ProcessRowAsync(QueueItemViewModel row, JobRequest request, CancellationToken token)
    {
        ProcessResult? result = null;
        string? failure = null;
        bool cancelled = false;
        string? detail = null;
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
            detail = (ex as ServiceException)?.TechnicalDetail;
        }

        lock (_host.Gate)
        {
            _active.Remove(row);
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
                // failure is null only when the row has no text of its own: the row then shows the unknown error.
                row.FailProcessing(failure, detail);
                _runFailed++;
                // The failure may be a model that cannot be opened: the generative method is asked about again.
                _host.RecheckGenerative();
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
            _active.Add(row);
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
            if (!_active.Contains(row))
            {
                return;
            }
            row.ReportProgress(info);
            _remainingText = row.RemainingClock(info);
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
            _active.Clear();
            _remainingText = null;
            SetMessageKey(_runCancelled > 0 ? "Msg_RunFinishedCancelled" : "Msg_RunFinished", _runFailed > 0,
                _runDone, _runFailed, _runCancelled);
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
                    SetRawMessage(ex.Message, true);
                }
            }
        }
    }

    // ---------- ffmpeg download ----------

    // The header button: starts a download when one can start.
    private void DownloadFfmpeg()
    {
        lock (_host.Gate)
        {
            if (CanDownloadFfmpegNow)
            {
                StartFfmpegDownload();
            }
        }
    }

    // The panel's Cancel. The download stops at its next read; the panel then shows the cancelled state.
    private void CancelDownload()
    {
        lock (_host.Gate)
        {
            _downloadCts?.Cancel();
        }
    }

    // The panel's Retry: a new download, after a failure or a cancellation.
    private void RetryDownload()
    {
        lock (_host.Gate)
        {
            if (_download.State == DownloadState.Failed)
            {
                StartFfmpegDownload();
            }
        }
    }

    // The panel's Close: the panel goes; the header keeps the missing state and its download button.
    private void CloseDownload()
    {
        lock (_host.Gate)
        {
            if (_download.State != DownloadState.Failed)
            {
                return;
            }
            _download.Hide();
            Refresh();
        }
    }

    // Caller holds the gate. The panel shows at once and the download runs on a background thread.
    private void StartFfmpegDownload()
    {
        if (_host.Disposed || _downloadCts is not null)
        {
            return;
        }
        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        _download.Start();
        Refresh();
        _host.Track(RunDownloadAsync(cts));
    }

    // Background thread. Every progress report takes the gate itself; the state changes are made under it.
    private async Task RunDownloadAsync(CancellationTokenSource cts)
    {
        try
        {
            await _host.Service.DownloadFfmpegAsync(new InlineDownloadProgress(ReportDownload), cts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            FailDownload(cts, "Msg_DownloadCancelled", null);
            return;
        }
        catch (Exception ex)
        {
            FailDownload(cts, null, ex.Message);
            return;
        }

        // Downloaded: the startup runs again (the same core; the check of ffmpeg reads the new copy).
        StartupInfo? info = null;
        string? startupError = null;
        try
        {
            info = await _host.Service.InitializeAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            startupError = ex.Message;
        }

        lock (_host.Gate)
        {
            _downloadCts = null;
            cts.Dispose();
            if (info is not null)
            {
                _host.Startup = info;
                if (!_host.Disposed)
                {
                    // Rows that were Unsupported while ffmpeg was missing are probed again.
                    foreach (QueueItemViewModel item in _items.Where(i => i.State == QueueItemState.Unsupported).ToArray())
                    {
                        item.Reprobe();
                    }
                    foreach (QueueItemViewModel item in _items)
                    {
                        item.ResumeImagePreview();
                    }
                }
            }
            else
            {
                _host.StartupError = startupError;
            }
            _download.Hide();
            RefreshAll();
        }

        if (info is not null)
        {
            await ProbeAv1Async().ConfigureAwait(false);
        }
    }

    private void ReportDownload(Engine.DownloadProgress report)
    {
        lock (_host.Gate)
        {
            _download.ReportProgress(report.ReceivedBytes, report.TotalBytes);
        }
    }

    // The panel shows the failure (a message key, or the raw text of the service). The token is released.
    private void FailDownload(CancellationTokenSource cts, string? key, string? raw)
    {
        lock (_host.Gate)
        {
            _downloadCts = null;
            cts.Dispose();
            _download.Fail(key, raw);
            Refresh();
        }
    }

    // ---------- Rules (caller holds the gate) ----------

    private string? CannotProcessReasonNow()
    {
        if (_host.StartupError is not null)
        {
            return _localizer.Format("Msg_NotReady", _host.StartupError);
        }
        if (_host.Startup is null)
        {
            return _localizer["Header_Starting"];
        }
        if (_host.Startup.FfmpegMissing)
        {
            return _localizer["Msg_FfmpegMissing"];
        }
        if (_items.Count == 0)
        {
            return _localizer["Msg_QueueEmpty"];
        }
        if (_isBusy)
        {
            return _localizer["Msg_Busy"];
        }
        if (_batchFolderError is not null)
        {
            return _batchFolderError;
        }
        var queued = _items.Where(i => i.State == QueueItemState.Queued).ToArray();
        if (queued.Length == 0)
        {
            return _localizer["Msg_QueueNoneQueued"];
        }
        foreach (QueueItemViewModel row in queued)
        {
            if (row.InvalidReason is { } reason)
            {
                return _localizer.Format("Msg_RowNotValid", row.DisplayName, reason);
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
                return _selected is { } item && item.State != QueueItemState.Processing && !IsDownloadShown;
            }
        }
    }

    private bool HasFinishedRows
    {
        get
        {
            lock (_host.Gate)
            {
                return !IsDownloadShown && _items.Any(IsFinished);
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
        _selected is { } source && source.IsEditable && source.OptionsValid && !IsDownloadShown;

    // Caller holds the gate. The panel of the download is shown: the rest of the queue waits for it.
    private bool IsDownloadShown => _download.IsVisible;

    // Caller holds the gate. ffmpeg is missing, and no download is running or waiting to be closed.
    private bool CanDownloadFfmpegNow =>
        _host.Startup is { FfmpegMissing: true } && !_host.Disposed && !IsDownloadShown && !_isBusy;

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

    // Rows of this run: the finished ones, the ones in progress and the ones still Queued (which are to come).
    private int RunCount() => RunFinishedCount() + _active.Count +
        _items.Count(i => i.State == QueueItemState.Queued);

    // Caller holds the gate. A message of the app: its key and arguments are read again when the language changes.
    private void SetMessageKey(string key, bool isError, params object?[] args)
    {
        _messageKey = key;
        _messageArgs = args;
        _messageRaw = null;
        SetProperty(ref _messageIsError, isError, nameof(MessageIsError));
        OnPropertyChanged(nameof(MessageText));
    }

    // Caller holds the gate. A text of the service (or a message of the shell): kept as it was written.
    private void SetRawMessage(string? text, bool isError)
    {
        _messageKey = null;
        _messageArgs = Array.Empty<object?>();
        _messageRaw = text;
        SetProperty(ref _messageIsError, isError, nameof(MessageIsError));
        OnPropertyChanged(nameof(MessageText));
    }

    // Caller holds the gate.
    private void ClearMessage() => SetRawMessage(null, false);

    // Caller holds the gate. Settings written are the batch folder, "open when done" and the language stored.
    private void SaveSettings()
    {
        _settings.Save(new AppSettings(_batchFolder, _openFolderWhenDone, _languageCode, _recentBatchFolders));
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

    // Caller holds the gate. The generative method stopped being usable (or came back): every row reads it again, and a
    // row that had it selected goes back to VSR with the notice of "Aplicar a todos".
    private void OnGenerativeChanged()
    {
        foreach (QueueItemViewModel item in _items)
        {
            item.GenerativeChanged();
        }
        RefreshAll();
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
            _removeAllCommand.RaiseCanExecuteChanged();
            _applyToAllCommand.RaiseCanExecuteChanged();
            _downloadFfmpegCommand.RaiseCanExecuteChanged();
        });
    }

    // Forwards progress reports of the service to a callback.
    private sealed class InlineProgress(Action<ProgressInfo> report) : IProgress<ProgressInfo>
    {
        public void Report(ProgressInfo value) => report(value);
    }

    // Forwards the progress reports of the ffmpeg download to a callback.
    private sealed class InlineDownloadProgress(Action<Engine.DownloadProgress> report) : IProgress<Engine.DownloadProgress>
    {
        public void Report(Engine.DownloadProgress value) => report(value);
    }
}
